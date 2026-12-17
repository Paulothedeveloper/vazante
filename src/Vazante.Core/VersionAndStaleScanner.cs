using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vazante.Core;

public enum StaleFindingKind
{
    DuplicateProject,
    DuplicateInstaller,
    StaleBuildArtifact,
    StaleFile,
}

public sealed record StaleFinding(
    StaleFindingKind Kind,
    string Path,
    bool IsDirectory,
    string Name,
    long Bytes,
    int Files,
    DateTime ModifiedUtc,
    string? NewerSiblingPath,
    string? NewerSiblingName,
    DateTime? NewerSiblingUtc,
    string GroupKey);

public sealed record StaleScanOptions(
    int StaleDays = 60,
    long MinStaleFileBytes = 20L << 20,
    long MinBuildBytes = 10L << 20,
    int MaxDepth = 6,
    long MinInstallerBytes = 512L << 10);

public sealed record StaleScanProgress(int ScannedDirs, int FindingsCount, long ReclaimableBytes);

/// <summary>
/// Motor somente leitura para encontrar:
/// 1) Versoes duplicadas e backups de projetos de software/IA (ex.: app-backup, app-old, app-v1 vs app-v2, copias de pasta ou mesmo package.json/.sln);
/// 2) Versoes antigas duplicadas de instaladores e pacotes (.exe/.msi/.zip/.apk/.7z);
/// 3) Pastas de build/dependencias pesadas em projetos inativos (node_modules, bin, obj, target, .next, dist, .venv);
/// 4) Arquivos antigos e pesados desatualizados.
/// Nunca entra em pastas criticas do sistema nem segue junctions/atalhos simbolicos.
/// </summary>
public static partial class VersionAndStaleScanner
{
    static readonly HashSet<string> ProjectMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "package.json", "cargo.toml", "pyproject.toml", "requirements.txt", "go.mod",
        "pom.xml", "build.gradle", "build.gradle.kts", "pubspec.yaml", "cmakelists.txt",
        "composer.json", "gemfile", "dockerfile", "tauri.conf.json", "next.config.js",
        "next.config.mjs", "next.config.ts", "vite.config.ts", "vite.config.js",
    };

    static readonly HashSet<string> ProjectMarkerExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".sln", ".csproj", ".fsproj", ".vbproj", ".xcodeproj", ".uproject",
    };

    static readonly HashSet<string> BuildDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "target", ".next", ".nuxt", "dist", "build",
        "__pycache__", ".venv", "venv", ".gradle", ".parcel-cache", ".turbo",
    };

    static readonly HashSet<string> SkipTraverseDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".vs", ".idea", "node_modules", "bin", "obj", "target",
        ".venv", "venv", "__pycache__", "$recycle.bin", "system volume information",
        "windows", "program files", "program files (x86)", "programdata", "appdata",
        "windowsapps", Env.QuarantineName,
    };

    static readonly HashSet<string> InstallerAndArchiveExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".appx", ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".apk", ".dmg", ".iso",
    };

    static readonly HashSet<string> StaleJunkExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bak", ".old", ".orig", ".tmp", ".temp", ".dmp", ".log", ".zip", ".7z", ".rar", ".iso", ".exe", ".msi", ".apk",
    };

    // Detecta sufixos comuns criados por IAs e devs para backup/copia/versao antiga.
    [GeneratedRegex(@"(?:[\s._-]*(?:backup|bkp|bak|old|antigo|antiga|arquivo[\s._-]*antigo|copy|copia|c[oó]pia|legacy|deprecated|archive|archived|prev|previous|orig|original|temp|tmp|draft|velho|velha|antes|before|broken|quebrado|test[\s._-]*copy))+$", RegexOptions.IgnoreCase)]
    private static partial Regex BackupSuffixRegex();

    [GeneratedRegex(@"^(?:backup|bkp|old|antigo|_arquivo[\s._-]*antigo|copy[\s._-]*of|c[oó]pia[\s._-]*de)[\s._-]+", RegexOptions.IgnoreCase)]
    private static partial Regex BackupPrefixRegex();

    [GeneratedRegex(@"[\s._-]*\(\d+\)$")]
    private static partial Regex CopyNumberSuffixRegex();

    [GeneratedRegex(@"[\s._-]*(?:v|ver|version|release|rev|r)?[\s._-]*(\d+(?:\.\d+){1,3})(?:[\s._-]*(?:win|x64|x86|arm64|amd64|setup|installer|portable|final|beta|alpha|rc\d*))*$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionTailRegex();

    [GeneratedRegex(@"[\s._-]*(?:20\d{2}[-_.]?(?:0[1-9]|1[0-2])[-_.]?(?:0[1-9]|[12]\d|3[01]))(?:[-_.]?\d{4,6})?$")]
    private static partial Regex DateTailRegex();

    [GeneratedRegex(@"[\s._-]+")]
    private static partial Regex MultiSepRegex();

    sealed record ProjectCandidate(
        string Path,
        string Name,
        string BaseKey,
        string? InternalId,
        bool ExplicitBackupName,
        Version? ParsedVersion,
        DateTime LastActivityUtc,
        long Bytes,
        int Files);

    sealed record InstallerCandidate(
        string Path,
        string Name,
        string StemKey,
        Version? ParsedVersion,
        bool HasCopyNumber,
        DateTime ModifiedUtc,
        long Bytes);

    /// <summary>Analisa uma pasta raiz em busca de projetos duplicados/backups de IA, instaladores antigos, builds inativos e arquivos antigos.</summary>
    public static Task<IReadOnlyList<StaleFinding>> ScanAsync(
        string rootPath,
        StaleScanOptions? options = null,
        IProgress<StaleScanProgress>? progress = null,
        CancellationToken ct = default) => Task.Run<IReadOnlyList<StaleFinding>>(() =>
    {
        options ??= new StaleScanOptions();
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath)) return [];
        var rootNorm = PathUtil.Normalize(rootPath);
        var rootIsProtected = KnownLocations.IsProtectedSystemPath(rootNorm);
        var nowUtc = DateTime.UtcNow;
        var staleCutoff = nowUtc.AddDays(-Math.Max(1, options.StaleDays));

        var projects = new List<ProjectCandidate>();
        var projectPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var installers = new List<InstallerCandidate>();
        var staleFiles = new List<StaleFinding>();
        var findings = new List<StaleFinding>();
        var seenFindingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scannedDirs = 0;

        void Walk(string dir, int depth)
        {
            ct.ThrowIfCancellationRequested();
            if (depth > options.MaxDepth) return;
            if (IsReparse(dir)) return;

            scannedDirs++;
            if (scannedDirs % 25 == 0)
                progress?.Report(new(scannedDirs, findings.Count, findings.Sum(f => f.Bytes)));

            var dirInfo = new DirectoryInfo(dir);
            FileInfo[] files;
            DirectoryInfo[] subdirs;
            try
            {
                files = dirInfo.GetFiles();
                subdirs = dirInfo.GetDirectories();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;
            }

            // Analisa arquivos diretos (instaladores duplicados e arquivos antigos)
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                if ((f.Attributes & (FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;

                var ext = f.Extension;
                if (InstallerAndArchiveExts.Contains(ext) && f.Length >= options.MinInstallerBytes)
                {
                    var stem = Path.GetFileNameWithoutExtension(f.Name);
                    var (normKey, ver, hasCopy) = ParseVersionedName(stem);
                    if ((ver is not null || hasCopy) && normKey.Length >= 3)
                    {
                        installers.Add(new(
                            PathUtil.Normalize(f.FullName),
                            f.Name,
                            normKey + ext.ToLowerInvariant(),
                            ver,
                            hasCopy,
                            f.LastWriteTimeUtc,
                            f.Length));
                    }
                }

                var minBytes = StaleJunkExts.Contains(ext) ? Math.Min(options.MinStaleFileBytes, 5L << 20) : options.MinStaleFileBytes;
                if (f.Length >= minBytes && f.LastWriteTimeUtc < staleCutoff)
                {
                    var normFile = PathUtil.Normalize(f.FullName);
                    staleFiles.Add(new(
                        StaleFindingKind.StaleFile,
                        normFile,
                        IsDirectory: false,
                        f.Name,
                        f.Length,
                        1,
                        f.LastWriteTimeUtc,
                        null, null, null,
                        Path.GetExtension(f.Name).ToLowerInvariant()));
                }
            }

            // Checa se a pasta atual (quando depth > 0) e um projeto ou backup explicito de projeto
            if (depth > 0)
            {
                var (baseKey, ver, explicitBackup) = AnalyzeFolderName(dirInfo.Name);
                var isProject = IsProjectDirectory(files, subdirs);
                if (isProject || explicitBackup || ver is not null)
                {
                    var internalId = isProject ? TryReadProjectIdentity(dir, files) : null;
                    var (bytes, fileCount, latestCodeUtc) = MeasureProjectSummary(dir, dirInfo.LastWriteTimeUtc, ct);
                    var normDir = PathUtil.Normalize(dir);
                    if ((bytes > 0 || fileCount > 0) && projectPaths.Add(normDir))
                    {
                        projects.Add(new(
                            normDir,
                            dirInfo.Name,
                            baseKey,
                            internalId,
                            explicitBackup,
                            ver,
                            latestCodeUtc,
                            bytes,
                            fileCount));
                    }

                    // Se esta pasta e backup explicito (ex.: App-backup), inclui tambem eventual irma limpa (ex.: App)
                    // mesmo sem package.json/.git, para mostrar claramente qual versao recente esta sendo mantida.
                    if ((explicitBackup || ver is not null) && baseKey.Length >= 3 && dirInfo.Parent is { } parentDir)
                    {
                        try
                        {
                            foreach (var sib in parentDir.EnumerateDirectories())
                            {
                                var sibNorm = PathUtil.Normalize(sib.FullName);
                                if (string.Equals(sibNorm, normDir, StringComparison.OrdinalIgnoreCase)) continue;
                                if (IsReparse(sibNorm) || SkipTraverseDirs.Contains(sib.Name)) continue;
                                var (sBase, sVer, sBak) = AnalyzeFolderName(sib.Name);
                                if (!string.Equals(sBase, baseKey, StringComparison.OrdinalIgnoreCase)) continue;
                                if (!projectPaths.Add(sibNorm)) continue;
                                var (sb, sf, sl) = MeasureProjectSummary(sibNorm, sib.LastWriteTimeUtc, ct);
                                if (sb > 0 || sf > 0)
                                    projects.Add(new(sibNorm, sib.Name, sBase, TryReadProjectIdentity(sibNorm, sib.GetFiles()), sBak, sVer, sl, sb, sf));
                            }
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    }

                    // Se for projeto inativo, tambem detecta pastas de build pesadas (node_modules, bin, obj, target, dist...)
                    if (isProject && latestCodeUtc < nowUtc.AddDays(-Math.Min(options.StaleDays, 14)))
                    {
                        foreach (var sub in subdirs)
                        {
                            if (!BuildDirs.Contains(sub.Name) || IsReparse(sub.FullName)) continue;
                            var (bBytes, bFiles, _) = MeasureDirectoryQuick(sub.FullName, ct);
                            if (bBytes >= options.MinBuildBytes)
                            {
                                var normBuild = PathUtil.Normalize(sub.FullName);
                                if (seenFindingPaths.Add(normBuild))
                                {
                                    findings.Add(new(
                                        StaleFindingKind.StaleBuildArtifact,
                                        normBuild,
                                        IsDirectory: true,
                                        $"{dirInfo.Name}\\{sub.Name}",
                                        bBytes,
                                        bFiles,
                                        latestCodeUtc,
                                        PathUtil.Normalize(dir),
                                        dirInfo.Name,
                                        latestCodeUtc,
                                        "build:" + sub.Name.ToLowerInvariant()));
                                }
                            }
                        }
                    }

                    // Nao desce dentro de um projeto ja classificado como backup explicito para evitar duplicar alertas internos.
                    if (explicitBackup) return;
                }
            }

            foreach (var sub in subdirs)
            {
                ct.ThrowIfCancellationRequested();
                if ((sub.Attributes & (FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                if (SkipTraverseDirs.Contains(sub.Name)) continue;
                if (!rootIsProtected && KnownLocations.IsProtectedSystemPath(sub.FullName)) continue;
                Walk(sub.FullName, depth + 1);
            }
        }

        Walk(rootNorm, 0);

        // 1. Agrupa projetos duplicados (por identidade interna package.json/.sln OU por nome-base normalizado)
        EmitDuplicateProjects(projects, findings, seenFindingPaths);

        // 2. Agrupa instaladores/pacotes repetidos em versoes diferentes (mantem o mais novo)
        EmitDuplicateInstallers(installers, findings, seenFindingPaths);

        // 3. Emite arquivos antigos genericos que nao ja foram classificados como instalador duplicado
        foreach (var sf in staleFiles)
            if (seenFindingPaths.Add(sf.Path))
                findings.Add(sf);

        // Remove alertas de StaleFile que ja pertencem a um DuplicateProject ou StaleBuildArtifact detectado
        var dirFindings = findings.Where(f => f.IsDirectory).Select(f => f.Path).ToList();
        var clean = findings.Where(f => f.IsDirectory || !dirFindings.Any(d => PathUtil.IsInside(f.Path, d)))
            .OrderBy(f => f.Kind)
            .ThenByDescending(f => f.Bytes)
            .ToList();

        progress?.Report(new(scannedDirs, clean.Count, clean.Sum(f => f.Bytes)));
        return clean;
    }, ct);

    static void EmitDuplicateProjects(List<ProjectCandidate> projects, List<StaleFinding> findings, HashSet<string> seen)
    {
        if (projects.Count == 0) return;

        // Union-Find: dois projetos pertencem a mesma familia se compartilham InternalId (package.json/.sln)
        // OU o mesmo BaseKey normalizado (ex.: AppStudio e AppStudio-backup, mesmo que so um tenha package.json).
        var parent = Enumerable.Range(0, projects.Count).ToArray();
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        void Union(int a, int b) { var ra = Find(a); var rb = Find(b); if (ra != rb) parent[rb] = ra; }

        var byId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < projects.Count; i++)
        {
            var p = projects[i];
            if (!string.IsNullOrWhiteSpace(p.InternalId))
            {
                if (byId.TryGetValue(p.InternalId, out var prev)) Union(prev, i);
                else byId[p.InternalId] = i;
            }
            if (p.BaseKey.Length >= 3)
            {
                if (byName.TryGetValue(p.BaseKey, out var prev)) Union(prev, i);
                else byName[p.BaseKey] = i;
            }
        }

        var groups = new Dictionary<int, List<ProjectCandidate>>();
        for (var i = 0; i < projects.Count; i++)
        {
            var r = Find(i);
            if (!groups.TryGetValue(r, out var list)) groups[r] = list = [];
            list.Add(projects[i]);
        }

        foreach (var (_, list) in groups)
        {
            var key = list.Select(x => x.InternalId).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))
                ?? list[0].BaseKey;
            // Remove subpastas contidas dentro de outro candidato do mesmo grupo (ex.: repo/codigo vs repo)
            var dedup = list.Where(c => !list.Any(other => !ReferenceEquals(other, c) && PathUtil.IsInside(c.Path, other.Path))).ToList();
            if (dedup.Count == 1)
            {
                // Mesmo sozinha, uma pasta explicitamente nomeada "-backup", "_ARQUIVO-ANTIGO", ".old" e marcada para revisao.
                var only = dedup[0];
                if (only.ExplicitBackupName && seen.Add(only.Path))
                {
                    findings.Add(new(
                        StaleFindingKind.DuplicateProject,
                        only.Path,
                        IsDirectory: true,
                        only.Name,
                        only.Bytes,
                        only.Files,
                        only.LastActivityUtc,
                        null, null, null,
                        key));
                }
                continue;
            }

            // Elege a versao principal/mais nova que SEMPRE fica intacta:
            // 1) Sem sufixo explicito de backup (-backup, -old, -copy, data);
            // 2) Se ambos tem SemVer (v1 vs v2), vence a maior versao;
            // 3) Caso contrario, vence a pasta com atividade de codigo mais recente (e, em empate, o nome limpo sem sufixo).
            var ordered = dedup.ToList();
            ordered.Sort((a, b) =>
            {
                var bakCmp = (a.ExplicitBackupName ? 1 : 0).CompareTo(b.ExplicitBackupName ? 1 : 0);
                if (bakCmp != 0) return bakCmp;
                if (a.ParsedVersion is not null && b.ParsedVersion is not null)
                {
                    var verCmp = b.ParsedVersion.CompareTo(a.ParsedVersion);
                    if (verCmp != 0) return verCmp;
                }
                var timeDiff = (b.LastActivityUtc - a.LastActivityUtc).TotalMinutes;
                if (Math.Abs(timeDiff) > 5) return timeDiff > 0 ? 1 : -1;
                var cleanCmp = (a.ParsedVersion is null ? 0 : 1).CompareTo(b.ParsedVersion is null ? 0 : 1);
                if (cleanCmp != 0) return cleanCmp;
                return b.LastActivityUtc.CompareTo(a.LastActivityUtc);
            });

            var keeper = ordered[0];
            foreach (var old in ordered.Skip(1))
            {
                if (!seen.Add(old.Path)) continue;
                findings.Add(new(
                    StaleFindingKind.DuplicateProject,
                    old.Path,
                    IsDirectory: true,
                    old.Name,
                    old.Bytes,
                    old.Files,
                    old.LastActivityUtc,
                    keeper.Path,
                    keeper.Name,
                    keeper.LastActivityUtc,
                    key));
            }
        }
    }

    static void EmitDuplicateInstallers(List<InstallerCandidate> installers, List<StaleFinding> findings, HashSet<string> seen)
    {
        foreach (var group in installers.GroupBy(i => i.StemKey, StringComparer.OrdinalIgnoreCase))
        {
            var items = group.ToList();
            if (items.Count < 2) continue;

            var ordered = items
                .OrderBy(i => i.HasCopyNumber ? 1 : 0)
                .ThenByDescending(i => i.ParsedVersion ?? new Version(0, 0))
                .ThenByDescending(i => i.ModifiedUtc)
                .ToList();

            var keeper = ordered[0];
            foreach (var old in ordered.Skip(1))
            {
                if (!seen.Add(old.Path)) continue;
                findings.Add(new(
                    StaleFindingKind.DuplicateInstaller,
                    old.Path,
                    IsDirectory: false,
                    old.Name,
                    old.Bytes,
                    1,
                    old.ModifiedUtc,
                    keeper.Path,
                    keeper.Name,
                    keeper.ModifiedUtc,
                    group.Key));
            }
        }
    }

    internal static (string BaseKey, Version? ParsedVersion, bool ExplicitBackup) AnalyzeFolderName(string name)
    {
        var work = name.Trim();
        var explicitBackup = false;

        if (BackupPrefixRegex().IsMatch(work))
        {
            work = BackupPrefixRegex().Replace(work, "").Trim();
            explicitBackup = true;
        }
        if (CopyNumberSuffixRegex().IsMatch(work))
        {
            work = CopyNumberSuffixRegex().Replace(work, "").Trim();
            explicitBackup = true;
        }
        if (BackupSuffixRegex().IsMatch(work))
        {
            work = BackupSuffixRegex().Replace(work, "").Trim();
            explicitBackup = true;
        }
        if (DateTailRegex().IsMatch(work))
        {
            work = DateTailRegex().Replace(work, "").Trim();
            explicitBackup = true;
        }
        if (BackupSuffixRegex().IsMatch(work))
        {
            work = BackupSuffixRegex().Replace(work, "").Trim();
            explicitBackup = true;
        }

        Version? parsed = null;
        var vm = VersionTailRegex().Match(work);
        if (vm.Success && Version.TryParse(NormalizeVer(vm.Groups[1].Value), out var v))
        {
            parsed = v;
            work = work[..vm.Index].Trim();
        }
        else if (Regex.IsMatch(work, @"[\s._-]+v(\d+)$", RegexOptions.IgnoreCase))
        {
            var m = Regex.Match(work, @"[\s._-]+v(\d+)$", RegexOptions.IgnoreCase);
            if (int.TryParse(m.Groups[1].Value, out var major))
            {
                parsed = new Version(major, 0);
                work = work[..m.Index].Trim();
            }
        }

        var key = MultiSepRegex().Replace(work, "-").Trim('-').ToLowerInvariant();
        return (key, parsed, explicitBackup);
    }

    internal static (string StemKey, Version? ParsedVersion, bool HasCopyNumber) ParseVersionedName(string stem)
    {
        var work = stem.Trim();
        var hasCopy = false;
        if (CopyNumberSuffixRegex().IsMatch(work))
        {
            work = CopyNumberSuffixRegex().Replace(work, "").Trim();
            hasCopy = true;
        }
        Version? parsed = null;
        var vm = VersionTailRegex().Match(work);
        if (vm.Success && Version.TryParse(NormalizeVer(vm.Groups[1].Value), out var v))
        {
            parsed = v;
            work = work[..vm.Index].Trim();
        }
        var key = MultiSepRegex().Replace(work, "-").Trim('-').ToLowerInvariant();
        return (key, parsed, hasCopy);
    }

    static string NormalizeVer(string raw) => raw.Contains('.') ? raw : raw + ".0";

    static bool IsProjectDirectory(FileInfo[] files, DirectoryInfo[] subdirs)
    {
        if (subdirs.Any(d => d.Name.Equals(".git", StringComparison.OrdinalIgnoreCase))) return true;
        foreach (var f in files)
        {
            if (ProjectMarkers.Contains(f.Name)) return true;
            if (ProjectMarkerExts.Contains(f.Extension)) return true;
        }
        return false;
    }

    static string? TryReadProjectIdentity(string dir, FileInfo[] files)
    {
        var pkg = files.FirstOrDefault(f => f.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase) && f.Length is > 4 and < 256 * 1024);
        if (pkg is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(pkg.FullName));
                if (doc.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                {
                    var name = n.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(name) && name.Length >= 3) return "pkg:" + name.ToLowerInvariant();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        }

        var sln = files.FirstOrDefault(f => f.Extension.Equals(".sln", StringComparison.OrdinalIgnoreCase));
        if (sln is not null) return "sln:" + Path.GetFileNameWithoutExtension(sln.Name).ToLowerInvariant();

        var csproj = files.FirstOrDefault(f => f.Extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase));
        if (csproj is not null) return "csproj:" + Path.GetFileNameWithoutExtension(csproj.Name).ToLowerInvariant();

        var cargo = files.FirstOrDefault(f => f.Name.Equals("Cargo.toml", StringComparison.OrdinalIgnoreCase) && f.Length < 128 * 1024);
        if (cargo is not null)
        {
            try
            {
                var m = Regex.Match(File.ReadAllText(cargo.FullName), @"^\s*name\s*=\s*""([^""]+)""", RegexOptions.Multiline);
                if (m.Success && m.Groups[1].Value.Length >= 3) return "cargo:" + m.Groups[1].Value.ToLowerInvariant();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        return null;
    }

    static (long Bytes, int Files, DateTime LatestUtc) MeasureProjectSummary(string dir, DateTime fallbackUtc, CancellationToken ct) =>
        MeasureDirectoryQuick(dir, ct, fallbackUtc);

    static (long Bytes, int Files, DateTime LatestUtc) MeasureDirectoryQuick(string dir, CancellationToken ct, DateTime? fallbackUtc = null)
    {
        const int maxFiles = 25_000;
        long bytes = 0;
        int count = 0;
        var latest = fallbackUtc ?? DateTime.MinValue;
        try
        {
            var opts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opts))
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    bytes += f.Length;
                    // Ignora timestamps de node_modules/bin/obj ao medir a ultima atividade real do projeto.
                    var inHeavy = f.FullName.Contains(@"\node_modules\", StringComparison.OrdinalIgnoreCase)
                        || f.FullName.Contains(@"\.git\", StringComparison.OrdinalIgnoreCase);
                    if (!inHeavy && f.LastWriteTimeUtc > latest) latest = f.LastWriteTimeUtc;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (++count >= maxFiles) break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (bytes, count, latest == DateTime.MinValue ? DateTime.UtcNow : latest);
    }

    static bool IsReparse(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }
}
