using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Vazante.Core;

public enum UpdateStatus { UpToDate, Available, Failed }

public enum UpdateError { None, Http, Network, Parse, InvalidUrl, HashMismatch, ZipUnsafe, MissingExe, Extract }

public sealed record ReleaseInfo(
    string Version,
    string ReleaseUrl,
    string? ZipUrl,
    string? ChecksumsUrl,
    string Notes);

public sealed record UpdateCheckResult(
    UpdateStatus Status,
    string CurrentVersion,
    ReleaseInfo? Release = null,
    UpdateError Error = UpdateError.None);

public sealed record StagedUpdate(bool Ok, string? StagedExePath = null, string? StagingDir = null, UpdateError Error = UpdateError.None);

/// <summary>
/// Verificacao e download de atualizacoes do Vazante via GitHub Releases (somente quando o usuario clicar).
/// Valida dominio HTTPS oficial, confere SHA-256 contra SHA256SUMS.txt e bloqueia Zip Slip na extracao.
/// </summary>
public static class AppUpdater
{
    public const string RepoOwner = "Paulothedeveloper";
    public const string RepoName = "vazante";
    public const string LatestApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    static readonly string[] AllowedDownloadHosts =
    [
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com",
    ];

    static HttpClient CreateClient(string currentVersion)
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Vazante/{currentVersion}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    /// <summary>Consulta a ultima release publicada no GitHub (somente sob demanda do usuario).</summary>
    public static async Task<UpdateCheckResult> CheckLatestAsync(string currentVersion, CancellationToken ct = default)
    {
        try
        {
            using var client = CreateClient(currentVersion);
            using var resp = await client.GetAsync(LatestApiUrl, ct);
            if (!resp.IsSuccessStatusCode)
                return new(UpdateStatus.Failed, currentVersion, Error: UpdateError.Http);
            var json = await resp.Content.ReadAsStringAsync(ct);
            return ParseReleaseJson(json, currentVersion);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            return new(UpdateStatus.Failed, currentVersion, Error: UpdateError.Network);
        }
    }

    /// <summary>Analisa o JSON da API do GitHub Releases e compara versoes (testavel 100% offline).</summary>
    public static UpdateCheckResult ParseReleaseJson(string json, string currentVersion)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("tag_name", out var tagEl) || tagEl.GetString() is not { Length: > 0 } rawTag)
                return new(UpdateStatus.Failed, currentVersion, Error: UpdateError.Parse);

            var latestStr = NormalizeVersion(rawTag);
            var currentStr = NormalizeVersion(currentVersion);
            if (!Version.TryParse(latestStr, out var latestVer) || !Version.TryParse(currentStr, out var currentVer))
                return new(UpdateStatus.Failed, currentVersion, Error: UpdateError.Parse);

            var htmlUrl = root.TryGetProperty("html_url", out var urlEl) && IsAllowedUrl(urlEl.GetString())
                ? urlEl.GetString()!
                : ReleasesPageUrl;
            var notes = root.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? "").Trim() : "";

            string? zipUrl = null;
            string? sumsUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var dl = asset.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() : null;
                    if (!IsAllowedUrl(dl)) continue;
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && name.StartsWith("Vazante-", StringComparison.OrdinalIgnoreCase))
                        zipUrl = dl;
                    else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                        sumsUrl = dl;
                }
            }

            var info = new ReleaseInfo(latestVer.ToString(3), htmlUrl, zipUrl, sumsUrl, notes);
            return latestVer > currentVer
                ? new(UpdateStatus.Available, currentVer.ToString(3), info)
                : new(UpdateStatus.UpToDate, currentVer.ToString(3), info);
        }
        catch (JsonException)
        {
            return new(UpdateStatus.Failed, currentVersion, Error: UpdateError.Parse);
        }
    }

    /// <summary>Baixa o ZIP oficial, confere SHA-256 (quando disponivel) e extrai com protecao contra Zip Slip.</summary>
    public static async Task<StagedUpdate> DownloadAndStageAsync(ReleaseInfo release, string currentVersion, CancellationToken ct = default)
    {
        if (!IsAllowedUrl(release.ZipUrl))
            return new(false, Error: UpdateError.InvalidUrl);

        var staging = Path.Combine(Path.GetTempPath(), $"Vazante-Update-{release.Version}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        var zipPath = Path.Combine(staging, "update.zip");
        var extractDir = Path.Combine(staging, "app");
        try
        {
            using var client = CreateClient(currentVersion);
            using (var resp = await client.GetAsync(release.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (!resp.IsSuccessStatusCode) return Fail(staging, UpdateError.Http);
                await using var input = await resp.Content.ReadAsStreamAsync(ct);
                await using var output = File.Create(zipPath);
                await input.CopyToAsync(output, ct);
            }

            if (IsAllowedUrl(release.ChecksumsUrl))
            {
                var sumsText = await client.GetStringAsync(release.ChecksumsUrl, ct);
                var expected = ParseSha256ForZip(sumsText);
                if (expected is null || !VerifySha256(zipPath, expected))
                    return Fail(staging, UpdateError.HashMismatch);
            }

            return ExtractSafe(zipPath, extractDir, staging);
        }
        catch (OperationCanceledException)
        {
            TryDelete(staging);
            throw;
        }
        catch (Exception)
        {
            return Fail(staging, UpdateError.Network);
        }
    }

    /// <summary>Extrai o ZIP garantindo que nenhum caminho escape da pasta de destino (anti Zip Slip).</summary>
    public static StagedUpdate ExtractSafe(string zipPath, string extractDir, string stagingDir)
    {
        try
        {
            Directory.CreateDirectory(extractDir);
            var rootNorm = PathUtil.Normalize(extractDir);
            using var archive = ZipFile.OpenRead(zipPath);
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                var dest = Path.GetFullPath(Path.Combine(rootNorm, entry.FullName));
                if (!PathUtil.IsInside(dest, rootNorm))
                    return Fail(stagingDir, UpdateError.ZipUnsafe);
                var parent = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                entry.ExtractToFile(dest, overwrite: true);
            }

            var exe = Path.Combine(rootNorm, "Vazante.exe");
            if (!File.Exists(exe))
                return Fail(stagingDir, UpdateError.MissingExe);
            return new(true, exe, stagingDir);
        }
        catch (Exception)
        {
            return Fail(stagingDir, UpdateError.Extract);
        }
    }

    public static bool IsAllowedUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return false;
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!AllowedDownloadHosts.Any(h => uri.Host.Equals(h, StringComparison.OrdinalIgnoreCase))) return false;
        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            return uri.AbsolutePath.StartsWith($"/{RepoOwner}/{RepoName}/", StringComparison.OrdinalIgnoreCase);
        return true;
    }

    public static string? ParseSha256ForZip(string sumsText)
    {
        foreach (var rawLine in sumsText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Length == 64 && parts[1].EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return parts[0].ToLowerInvariant();
        }
        return null;
    }

    public static bool VerifySha256(string filePath, string expectedHex)
    {
        using var fs = File.OpenRead(filePath);
        var actual = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        return actual.Equals(expectedHex.Trim().ToLowerInvariant(), StringComparison.Ordinal);
    }

    static string NormalizeVersion(string raw)
    {
        var clean = raw.Trim().TrimStart('v', 'V');
        var cut = clean.IndexOfAny(['+', '-']);
        if (cut > 0) clean = clean[..cut];
        return clean;
    }

    static StagedUpdate Fail(string stagingDir, UpdateError error)
    {
        TryDelete(stagingDir);
        return new(false, Error: error);
    }

    static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception) { }
    }
}
