using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vazante.Core;

public sealed record DiagnosticEntry(DateTime Utc, string Level, string Source, string Message, string? Detail = null);

/// <summary>
/// Log temporario de uso e problemas com auto-exclusao garantida (sem acumulo no SSD):
/// - Retencao maxima: 7 dias (arquivos mais antigos sao excluidos automaticamente).
/// - Teto rigido: 256 KB por arquivo e 1 MB no total da pasta diagnostico/.
/// - Higienizacao de privacidade: mascara caminhos locais/UNC, nome de usuario e nome da maquina.
/// - Leitura sob demanda (somente leitura, ultimos 64 KB) de erros/avisos recentes do DaVinci Resolve (ResolveDebug.txt)
///   sem copiar nem duplicar logs externos no disco.
/// </summary>
public sealed partial class DiagnosticLog(string dataDir, bool elevated)
{
    public const int DefaultMaxAgeDays = 7;
    public const long DefaultMaxFileBytes = 256L << 10;  // 256 KB por arquivo
    public const long DefaultMaxTotalBytes = 1L << 20;   // 1 MB total na pasta diagnostico/
    const int MaxMessageChars = 600;
    const int MaxDetailChars = 1200;
    const int DaVinciTailBytes = 64 << 10; // le apenas os ultimos 64 KB do ResolveDebug.txt
    const string LevelInfo = "info";
    const string LevelWarn = "warn";
    const string LevelError = "error";
    const string DefaultSource = "vazante";

    static readonly object Gate = new();
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex(@"(?i)(\\\\[?.]\\)?([a-z]:|\\\\[^\\\r\n'""]+)\\((?![a-z]:[\\/])[^\r\n'""<>|*?:])*")]
    private static partial Regex PathPattern();

    [GeneratedRegex(@"(?i)\b(error|fatal|critical|warning|fail|failed|exception|crash|corrupt|cuda|opencl|gpu\s+memory|media\s+offline|decode\s+error|audio\s+error)\b")]
    private static partial Regex ExternalIssuePattern();

    public string DirPath => Path.Combine(dataDir, "diagnostico");

    public static string DefaultDaVinciLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Blackmagic Design", "DaVinci Resolve", "Support", "logs", "ResolveDebug.txt");

    /// <summary>Remove caminhos locais/UNC, nome de usuario e nome do computador antes de persistir ou exibir.</summary>
    public static string Scrub(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = PathPattern().Replace(text, "<caminho>");
        foreach (var personal in new[] { Environment.UserName, Environment.MachineName })
            if (personal.Length > 2) text = text.Replace(personal, "<nome>", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    static string Clip(string text, int max)
    {
        var clean = Scrub(text).Replace("\r", " ").Replace("\n", " ").Trim();
        return clean.Length <= max ? clean : clean[..(max - 3)] + "...";
    }

    /// <summary>Grava um evento temporario de uso ou problema e aplica rotacao/auto-exclusao.</summary>
    public void Write(
        string level,
        string source,
        string message,
        string? detail = null,
        DateTime? nowUtc = null,
        long maxFileBytes = DefaultMaxFileBytes,
        long maxTotalBytes = DefaultMaxTotalBytes,
        int maxAgeDays = DefaultMaxAgeDays)
    {
        if (elevated) return;
        try
        {
            var utc = nowUtc ?? DateTime.UtcNow;
            var entry = new DiagnosticEntry(
                utc,
                string.IsNullOrWhiteSpace(level) ? LevelInfo : level.Trim().ToLowerInvariant(),
                string.IsNullOrWhiteSpace(source) ? DefaultSource : source.Trim().ToLowerInvariant(),
                Clip(message, MaxMessageChars),
                string.IsNullOrWhiteSpace(detail) ? null : Clip(detail, MaxDetailChars));
            var line = JsonSerializer.Serialize(entry, Json) + "\n";

            lock (Gate)
            {
                Directory.CreateDirectory(DirPath);
                var current = Path.Combine(DirPath, $"diag-{utc:yyyy-MM-dd}.jsonl");
                if (File.Exists(current) && new FileInfo(current).Length + Encoding.UTF8.GetByteCount(line) > maxFileBytes)
                {
                    var rotated = Path.Combine(DirPath, $"diag-{utc:yyyy-MM-dd-HHmmssfff}.jsonl");
                    if (!File.Exists(rotated)) File.Move(current, rotated);
                    else File.Delete(current);
                }
                File.AppendAllText(current, line, Encoding.UTF8);
                PruneCore(utc, maxAgeDays, maxTotalBytes);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Auto-exclui arquivos mais velhos que maxAgeDays e corta os mais antigos acima de maxTotalBytes.</summary>
    public (int DeletedFiles, long FreedBytes) Prune(
        DateTime? nowUtc = null,
        int maxAgeDays = DefaultMaxAgeDays,
        long maxTotalBytes = DefaultMaxTotalBytes)
    {
        if (elevated) return (0, 0);
        try
        {
            lock (Gate)
            {
                return PruneCore(nowUtc ?? DateTime.UtcNow, maxAgeDays, maxTotalBytes);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (0, 0); }
    }

    (int DeletedFiles, long FreedBytes) PruneCore(DateTime nowUtc, int maxAgeDays, long maxTotalBytes)
    {
        if (!Directory.Exists(DirPath)) return (0, 0);
        int deleted = 0;
        long freed = 0;
        var cutoff = nowUtc.AddDays(-Math.Max(1, maxAgeDays));

        var files = new DirectoryInfo(DirPath)
            .GetFiles("diag-*.jsonl")
            .OrderBy(f => f.LastWriteTimeUtc)
            .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // 1. Auto-exclusao por idade (TTL)
        for (var i = files.Count - 1; i >= 0; i--)
        {
            var f = files[i];
            if (f.LastWriteTimeUtc < cutoff)
            {
                var len = f.Length;
                try { f.Delete(); deleted++; freed += len; files.RemoveAt(i); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }

        // 2. Auto-exclusao por teto total (max 1 MB por padrao)
        long total = files.Sum(f => f.Length);
        var idx = 0;
        while (total > maxTotalBytes && idx < files.Count - 1)
        {
            var f = files[idx++];
            var len = f.Length;
            try { f.Delete(); deleted++; freed += len; total -= len; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return (deleted, freed);
    }

    /// <summary>Espaco atual ocupado pela pasta diagnostico/.</summary>
    public (int Files, long Bytes) GetFootprint()
    {
        try
        {
            if (!Directory.Exists(DirPath)) return (0, 0);
            var files = new DirectoryInfo(DirPath).GetFiles("diag-*.jsonl");
            return (files.Length, files.Sum(f => f.Length));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (0, 0); }
    }

    /// <summary>Limpa imediatamente todos os arquivos de diagnostico temporario.</summary>
    public int Clear()
    {
        if (elevated) return 0;
        try
        {
            lock (Gate)
            {
                if (!Directory.Exists(DirPath)) return 0;
                var removed = 0;
                foreach (var f in new DirectoryInfo(DirPath).GetFiles("diag-*.jsonl"))
                {
                    try { f.Delete(); removed++; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
                return removed;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Le os registros mais recentes do Vazante e, opcionalmente, os erros/avisos recentes do DaVinci Resolve (somente leitura).</summary>
    public IReadOnlyList<DiagnosticEntry> ReadRecent(int max = 120, bool includeDaVinci = true, string? daVinciLogPath = null)
    {
        var items = new List<DiagnosticEntry>();
        try
        {
            if (Directory.Exists(DirPath))
            {
                var files = new DirectoryInfo(DirPath)
                    .GetFiles("diag-*.jsonl")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase);

                foreach (var f in files)
                {
                    var lines = File.ReadLines(f.FullName).Reverse();
                    foreach (var line in lines)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try
                        {
                            if (JsonSerializer.Deserialize<DiagnosticEntry>(line, Json) is { Message: not null } e)
                            {
                                items.Add(e);
                                if (items.Count >= max) break;
                            }
                        }
                        catch (JsonException) { }
                    }
                    if (items.Count >= max) break;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        if (includeDaVinci)
            items.AddRange(CollectDaVinciMessages(daVinciLogPath ?? DefaultDaVinciLogPath, maxLines: 40));

        return items.Take(max + 40).ToList();
    }

    /// <summary>
    /// Coleta somente-leitura das ultimas mensagens de erro/aviso do DaVinci Resolve (ResolveDebug.txt),
    /// lendo apenas a cauda de 64 KB sem copiar nem acumular nada no disco.
    /// </summary>
    public static IReadOnlyList<DiagnosticEntry> CollectDaVinciMessages(string? logPath = null, int maxLines = 40)
    {
        var path = string.IsNullOrWhiteSpace(logPath) ? DefaultDaVinciLogPath : logPath;
        if (!File.Exists(path)) return [];
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var start = Math.Max(0L, fs.Length - DaVinciTailBytes);
            fs.Position = start;
            using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            if (start > 0) sr.ReadLine(); // descarta primeira linha possivelmente cortada no meio
            var text = sr.ReadToEnd();
            var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var stamp = File.GetLastWriteTimeUtc(path);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var found = new List<DiagnosticEntry>();
            for (var i = lines.Length - 1; i >= 0 && found.Count < maxLines; i--)
            {
                var raw = lines[i].Trim();
                if (raw.Length < 6 || !ExternalIssuePattern().IsMatch(raw)) continue;
                var clean = Clip(raw, MaxMessageChars);
                if (!seen.Add(clean)) continue;
                var lvl = clean.Contains("error", StringComparison.OrdinalIgnoreCase)
                    || clean.Contains("fatal", StringComparison.OrdinalIgnoreCase)
                    || clean.Contains("crash", StringComparison.OrdinalIgnoreCase)
                    || clean.Contains("fail", StringComparison.OrdinalIgnoreCase)
                    ? LevelError
                    : LevelWarn;
                found.Add(new DiagnosticEntry(stamp, lvl, "davinci", clean));
            }
            return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Monta um relatorio compacto pronto para copiar e enviar para analise de problemas.</summary>
    public string BuildReportText(string appVersion, int max = 80, bool includeDaVinci = true, string? daVinciLogPath = null)
    {
        var (files, bytes) = GetFootprint();
        var entries = ReadRecent(max, includeDaVinci, daVinciLogPath);
        var sb = new StringBuilder();
        sb.AppendLine($"Vazante v{appVersion} | OS: {Environment.OSVersion} | Logs temp: {files} arq ({bytes / 1024.0:F1} KB / max 1024 KB, TTL 7d)");
        if (entries.Count == 0)
        {
            sb.AppendLine("(nenhum evento ou problema registrado ainda)");
            return sb.ToString();
        }
        foreach (var e in entries)
        {
            sb.Append('[').Append(e.Utc.ToString("yyyy-MM-dd HH:mm:ss")).Append("] [")
              .Append(e.Level.ToUpperInvariant()).Append("] [").Append(e.Source).Append("] ")
              .AppendLine(e.Message);
            if (!string.IsNullOrWhiteSpace(e.Detail))
                sb.Append("  ").AppendLine(e.Detail);
        }
        return sb.ToString();
    }
}
