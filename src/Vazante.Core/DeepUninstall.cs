using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Vazante.Core;

public enum LeftoverKind { Folder, Shortcut, RegistryKey, RegistryValue }

public sealed record LeftoverItem(
    LeftoverKind Kind,
    string Path,
    string? ValueName,
    long Bytes,
    int Files,
    bool RequiresAdmin = false,
    bool IsWindowsProtected = false,
    IReadOnlyList<string>? LockingProcesses = null);

public sealed record DeepScanRoots(IReadOnlyList<string> SearchDirs, IReadOnlyList<string> ShortcutDirs, bool IncludeRegistry);

public sealed record DeepCleanResult(int Removed, int Skipped, long Bytes, IReadOnlyList<(string Path, string Reason)> Failed, string? RegBackupId = null);

public sealed record ElevatedCleanPlan(string ProgramName, string? AllowedUninstallKey, bool CloseLockingProcesses, IReadOnlyList<LeftoverItem> Items);

/// <summary>
/// Varredura e limpeza profunda de sobras apos desinstalacao (estilo Geek Uninstaller),
/// preservando 100% da seguranca do Vazante: arquivos vao para a quarentena reversivel,
/// nunca toca pastas de sistema/links e restringe exclusao de registro a allowlist estrita.
/// </summary>
public static partial class DeepUninstall
{
    static readonly HashSet<string> BlockedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "windows", "microsoft", "system", "system32", "syswow64", "common", "common files",
        "temp", "tmp", "cache", "caches", "data", "users", "public", "default", "all users",
        "program files", "program files (x86)", "programdata", "appdata", "local", "roaming",
        "locallow", "drivers", "windowsapps", "packages", "classes", "policies", "clients",
        "registeredapplications", "wow6432node", "vazante", "intel", "amd", "nvidia", "google",
        "adobe", "apple", "mozilla", "oracle", "valve", "steam", "epic games",
    };

    static readonly string[] ProtectedSystemRoots = BuildProtectedRoots();

    static string[] BuildProtectedRoots()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.SystemDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            profile,
            Path.Combine(profile, "AppData"),
            Path.Combine(profile, "Documents"),
            Path.Combine(profile, "Desktop"),
            Path.Combine(profile, "Downloads"),
            Path.Combine(profile, "Pictures"),
            Path.Combine(profile, "Videos"),
            Path.Combine(profile, "Music"),
        }
        .Where(p => !string.IsNullOrWhiteSpace(p))
        .Select(PathUtil.Normalize)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();
    }

    [GeneratedRegex(@"\s*(\((x64|x86|64-bit|32-bit)\)|v?\d+(\.\d+)+.*$)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionSuffix();

    /// <summary>Extrai nomes limpos do app (>= 4 caracteres, nunca genericos/sistema).</summary>
    internal static IReadOnlyList<string> TargetNames(InstalledProgram program)
    {
        var raw = program.Name.Trim();
        var cleaned = VersionSuffix().Replace(raw, "").Trim();
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in new[] { raw, cleaned })
        {
            if (candidate.Length >= 4 && !BlockedNames.Contains(candidate)) set.Add(candidate);
        }
        return [.. set];
    }

    static bool IsSafeFolderTarget(string path, IReadOnlyList<string> searchRoots, bool explicitInstallDir = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string full;
        try { full = PathUtil.Normalize(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        if (Path.GetDirectoryName(full) is null) return false;
        if (IsReparse(full)) return false;
        // Nunca remover uma pasta protegida do Windows nem uma raiz de busca inteira.
        foreach (var p in ProtectedSystemRoots)
            if (full.Equals(p, StringComparison.OrdinalIgnoreCase)) return false;
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(win) && PathUtil.IsInside(full, PathUtil.Normalize(win))) return false;
        foreach (var root in searchRoots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var normRoot = PathUtil.Normalize(root);
            if (full.Equals(normRoot, StringComparison.OrdinalIgnoreCase)) return false;
        }
        var leaf = Path.GetFileName(full);
        var minLen = explicitInstallDir ? 2 : 4;
        if (string.IsNullOrWhiteSpace(leaf) || leaf.Length < minLen || BlockedNames.Contains(leaf)) return false;
        return true;
    }

    /// <summary>Resolve a pasta raiz de instalacao a partir de InstallLocation, UninstallString ou DisplayIcon.</summary>
    internal static IReadOnlyList<string> ResolveInstallDirs(InstalledProgram program)
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddCand(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var clean = raw.Trim().Trim('"');
            if (clean.Length < 3 || !Directory.Exists(clean)) return;
            var norm = PathUtil.Normalize(clean);
            if (seen.Add(norm)) dirs.Add(norm);
        }

        AddCand(program.InstallLocation);
        if (!string.IsNullOrWhiteSpace(program.UninstallString)
            && Programs.Split(program.UninstallString, File.Exists) is { } cmd
            && !Path.GetFileName(cmd.Exe).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
        {
            AddCand(Path.GetDirectoryName(cmd.Exe));
        }
        if (!string.IsNullOrWhiteSpace(program.DisplayIcon))
        {
            var raw = program.DisplayIcon.Trim().Trim('"');
            var comma = raw.LastIndexOf(',');
            if (comma > 2) raw = raw[..comma].Trim().Trim('"');
            AddCand(Path.GetDirectoryName(raw));
        }
        return dirs;
    }

    /// <summary>Varredura somente leitura de pastas, atalhos e chaves de registro orfas do programa.</summary>
    public static Task<IReadOnlyList<LeftoverItem>> ScanAsync(InstalledProgram program, DeepScanRoots roots, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<LeftoverItem>>(() =>
        {
            var found = new List<LeftoverItem>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var targets = TargetNames(program);
            var publisher = program.Publisher?.Trim();
            if (publisher is { Length: < 3 }) publisher = null;

            void AddFolder(string dir, bool explicitInstallDir = false)
            {
                ct.ThrowIfCancellationRequested();
                if (!Directory.Exists(dir) || !IsSafeFolderTarget(dir, roots.SearchDirs, explicitInstallDir)) return;
                var norm = PathUtil.Normalize(dir);
                if (!seenPaths.Add(norm)) return;
                var files = Meter.Files(norm, ct).ToList();
                var needsAdmin = NeedsAdminForFolder(norm);
                var winProtected = IsWindowsProtectedFolder(norm);
                var locking = FindLockingProcesses(norm);
                found.Add(new(LeftoverKind.Folder, norm, null, Meter.Total(files), files.Count, needsAdmin, winProtected, locking));
            }

            // 1. Pasta raiz de instalacao (InstallLocation, UninstallString ou DisplayIcon — inclusive nomes curtos como GBA/VLC/OBS)
            foreach (var installDir in ResolveInstallDirs(program))
                AddFolder(installDir, explicitInstallDir: true);

            // 2. Subpastas exatas <App> ou <Publisher>\<App> nas raizes de busca
            foreach (var root in roots.SearchDirs)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
                foreach (var target in targets)
                {
                    AddFolder(Path.Combine(root, target));
                    if (publisher is not null) AddFolder(Path.Combine(root, publisher, target));
                }
            }

            // 3. Atalhos orfaos (.lnk) no Menu Iniciar / Area de Trabalho
            foreach (var dir in roots.ShortcutDirs)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                foreach (var target in targets) AddFolder(Path.Combine(dir, target));
                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.TopDirectoryOnly))
                    {
                        ct.ThrowIfCancellationRequested();
                        var stem = Path.GetFileNameWithoutExtension(file);
                        if (!targets.Any(t => stem.Equals(t, StringComparison.OrdinalIgnoreCase))) continue;
                        var norm = PathUtil.Normalize(file);
                        if (!seenPaths.Add(norm) || IsReparse(norm)) continue;
                        var len = new FileInfo(norm).Length;
                        found.Add(new(LeftoverKind.Shortcut, norm, null, len, 1));
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }

            // 4. Sobras de registro (somente leitura na varredura)
            if (roots.IncludeRegistry) ScanRegistry(program, targets, publisher, found, seenPaths, ct);

            return found.OrderBy(i => i.Kind).ThenByDescending(i => i.Bytes).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }, ct);

    static void ScanRegistry(InstalledProgram program, IReadOnlyList<string> targets, string? publisher,
        List<LeftoverItem> found, HashSet<string> seen, CancellationToken ct)
    {
        void TryKey(RegistryHive hive, RegistryView view, string subPath)
        {
            ct.ThrowIfCancellationRequested();
            var displaySub = hive == RegistryHive.LocalMachine && view == RegistryView.Registry32 && subPath.StartsWith(@"SOFTWARE\", StringComparison.OrdinalIgnoreCase)
                ? @"SOFTWARE\WOW6432Node\" + subPath[9..]
                : subPath;
            var full = HiveName(hive) + "\\" + displaySub;
            if (!seen.Add(full) || !IsSafeRegistryKey(full, program.RegistryKey)) return;
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var k = baseKey.OpenSubKey(subPath);
                if (k is not null) found.Add(new(LeftoverKind.RegistryKey, full, null, 0, 1, RequiresAdmin: hive == RegistryHive.LocalMachine));
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { }
        }

        // Chave Uninstall orfa (se ainda existir apos desinstalacao / Force Removal)
        if (!string.IsNullOrWhiteSpace(program.RegistryKey) && ParseRegistryPath(program.RegistryKey) is { } uk)
            TryKey(uk.Hive, uk.View, uk.SubPath);

        foreach (var target in targets)
        {
            TryKey(RegistryHive.CurrentUser, RegistryView.Default, @"Software\" + target);
            TryKey(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\" + target);
            TryKey(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\" + target);
            if (publisher is not null && !BlockedNames.Contains(publisher))
            {
                TryKey(RegistryHive.CurrentUser, RegistryView.Default, $@"Software\{publisher}\{target}");
                TryKey(RegistryHive.LocalMachine, RegistryView.Registry64, $@"SOFTWARE\{publisher}\{target}");
            }
        }

        // Entradas Run apontando para InstallLocation do programa
        if (!string.IsNullOrWhiteSpace(program.InstallLocation))
        {
            var install = PathUtil.Normalize(program.InstallLocation);
            try
            {
                using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (run is not null)
                {
                    foreach (var valName in run.GetValueNames())
                    {
                        if (run.GetValue(valName) is string cmd && cmd.Contains(install, StringComparison.OrdinalIgnoreCase))
                        {
                            var id = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run::" + valName;
                            if (seen.Add(id)) found.Add(new(LeftoverKind.RegistryValue, @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", valName, 0, 1));
                        }
                    }
                }
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { }
        }
    }

    public static bool IsSafeRegistryKey(string fullPath, string? allowedUninstallKey = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        if (allowedUninstallKey is not null && fullPath.Equals(allowedUninstallKey, StringComparison.OrdinalIgnoreCase)
            && fullPath.Contains(@"\Microsoft\Windows\CurrentVersion\Uninstall\", StringComparison.OrdinalIgnoreCase))
            return true;
        var parsed = ParseRegistryPath(fullPath);
        if (parsed is null) return false;
        var parts = parsed.Value.SubPath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        if (!parts[0].Equals("Software", StringComparison.OrdinalIgnoreCase)) return false;
        // Nunca apagar chaves raiz da Microsoft/Windows/Vazante.
        var leaf = parts[^1];
        if (leaf.Length < 4 || BlockedNames.Contains(leaf)) return false;
        if (parts[1].Equals("Microsoft", StringComparison.OrdinalIgnoreCase) || parts[1].Equals("Windows", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    static string HiveName(RegistryHive hive) => hive == RegistryHive.LocalMachine ? "HKEY_LOCAL_MACHINE" : "HKEY_CURRENT_USER";

    internal static (RegistryHive Hive, RegistryView View, string SubPath)? ParseRegistryPath(string full)
    {
        if (full.StartsWith(@"HKEY_CURRENT_USER\", StringComparison.OrdinalIgnoreCase))
            return (RegistryHive.CurrentUser, RegistryView.Default, full[18..]);
        if (full.StartsWith(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\", StringComparison.OrdinalIgnoreCase))
            return (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\" + full[40..]);
        if (full.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase))
            return (RegistryHive.LocalMachine, RegistryView.Registry64, full[19..]);
        return null;
    }

    /// <summary>
    /// Remove somente as sobras confirmadas: arquivos/atalhos vao para a Quarentena reversivel;
    /// pastas vazias e chaves/valores de registro na allowlist sao removidos com seguranca.
    /// </summary>
    public static async Task<DeepCleanResult> CleanAsync(Env env, InstalledProgram program, IReadOnlyList<LeftoverItem> items,
        IProgress<int>? progress = null, CancellationToken ct = default)
    {
        env.RefuseElevated();
        if (items.Count == 0) return new(0, 0, 0, []);

        var removed = 0;
        var skipped = 0;
        long bytes = 0;
        var failed = new List<(string Path, string Reason)>();
        var step = 0;

        // 1. Arquivos de pastas e atalhos vao para a quarentena do Vazante (100% reversivel!).
        var fileItems = items.Where(i => i.Kind is LeftoverKind.Folder or LeftoverKind.Shortcut).ToList();
        var entries = new List<FileEntry>();
        foreach (var item in fileItems)
        {
            ct.ThrowIfCancellationRequested();
            if (item.Kind == LeftoverKind.Shortcut && File.Exists(item.Path) && !IsReparse(item.Path))
            {
                var info = new FileInfo(item.Path);
                entries.Add(new(item.Path, info.Length, info.LastWriteTimeUtc));
            }
            else if (item.Kind == LeftoverKind.Folder && Directory.Exists(item.Path) && !IsReparse(item.Path))
            {
                entries.AddRange(Meter.Files(item.Path, ct));
            }
        }

        string? batchId = null;
        if (entries.Count > 0)
        {
            var q = await new Batches(env).QuarantineAsync(entries, null, ct).ConfigureAwait(false);
            batchId = q.BatchId;
            removed += q.Done;
            bytes += q.Bytes;
            foreach (var f in q.Skipped) { skipped++; failed.Add((f.Path, f.Reason)); }
        }

        // Remove diretorios vazios apos a quarentena (nunca apaga diretorio com arquivo restante nem link).
        foreach (var item in fileItems)
        {
            ct.ThrowIfCancellationRequested();
            if (item.Kind == LeftoverKind.Folder && Directory.Exists(item.Path) && !IsReparse(item.Path))
            {
                TryDeleteEmptyTree(item.Path);
                if (!Directory.Exists(item.Path) && item.Files == 0) removed++;
            }
            progress?.Report(++step);
        }

        // 2. Registro: backup automatico (.reg + .json) antes da exclusao cirurgica sob allowlist + lock operacional.
        var regItems = items.Where(i => i.Kind is LeftoverKind.RegistryKey or LeftoverKind.RegistryValue).ToList();
        string? regBackupId = null;
        if (regItems.Count > 0)
        {
            using (OpLock.Acquire(env.LockName))
            {
                regBackupId = RegBackup.Capture(env, program, batchId, regItems)?.Id;
                foreach (var item in regItems)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (item.Kind == LeftoverKind.RegistryKey)
                        {
                            if (!IsSafeRegistryKey(item.Path, program.RegistryKey) || ParseRegistryPath(item.Path) is not { } parsed)
                            {
                                skipped++;
                                failed.Add((item.Path, "pasta protegida"));
                            }
                            else
                            {
                                using var baseKey = RegistryKey.OpenBaseKey(parsed.Hive, parsed.View);
                                baseKey.DeleteSubKeyTree(parsed.SubPath, throwOnMissingSubKey: false);
                                removed++;
                            }
                        }
                        else if (item.Kind == LeftoverKind.RegistryValue && !string.IsNullOrEmpty(item.ValueName)
                            && item.Path.Equals(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", StringComparison.OrdinalIgnoreCase))
                        {
                            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
                            run?.DeleteValue(item.ValueName, throwOnMissingValue: false);
                            removed++;
                        }
                    }
                    catch (Exception e) when (e is UnauthorizedAccessException or SecurityException)
                    {
                        skipped++;
                        failed.Add((item.Path, "acesso negado"));
                    }
                    catch (IOException e)
                    {
                        skipped++;
                        failed.Add((item.Path, Native.Reason(e)));
                    }
                    progress?.Report(++step);
                }
            }
        }

        env.Activity.Add(new(DateTime.UtcNow, "programas", "limpeza profunda: " + program.Name, removed, skipped, bytes, null));
        return new(removed, skipped, bytes, failed, regBackupId);
    }

    public const string ElevatedCleanArg = "--limpar-sobras";

    /// <summary>Detecta se a pasta exige Administrador (Program Files, ProgramData ou sem escrita para o usuario atual).</summary>
    public static bool NeedsAdminForFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var norm = PathUtil.Normalize(path);
        string[] adminRoots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        ];
        if (adminRoots.Where(r => !string.IsNullOrWhiteSpace(r)).Any(r => PathUtil.IsInside(norm, PathUtil.Normalize(r))))
            return true;
        return Directory.Exists(norm) && !Startup.IsWritable(norm);
    }

    /// <summary>Detecta pacotes protegidos pelo Windows/Appx (como Microsoft Edge/EdgeWebView/WindowsApps).</summary>
    public static bool IsWindowsProtectedFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var norm = PathUtil.Normalize(path);
        if (norm.Contains(@"\WindowsApps", StringComparison.OrdinalIgnoreCase)
            || norm.Contains(@"\Microsoft\Edge\Application", StringComparison.OrdinalIgnoreCase)
            || norm.Contains(@"\Microsoft\EdgeCore", StringComparison.OrdinalIgnoreCase)
            || norm.Contains(@"\Microsoft\EdgeWebView", StringComparison.OrdinalIgnoreCase))
            return true;
        try
        {
            return Directory.Exists(norm) && File.Exists(Path.Combine(norm, "AppxSignature.p7x"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Lista processos ativos cujo executavel esta dentro da pasta alvo.</summary>
    public static IReadOnlyList<string> FindLockingProcesses(string folderPath)
    {
        var norm = PathUtil.Normalize(folderPath);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == Environment.ProcessId || p.Id <= 4) continue;
                    var exe = ProcessControl.TryGetExecutablePath(p.Id);
                    if (exe is not null && PathUtil.IsInside(PathUtil.Normalize(exe), norm))
                        names.Add(p.ProcessName + ".exe");
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
                finally { p.Dispose(); }
            }
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
        return names.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Lanca o auxiliar elevado (UAC) para limpar sobras que exigem Administrador em Program Files / HKLM.</summary>
    public static async Task<DeepCleanResult> RunElevatedCleanAsync(string exePath, InstalledProgram program, IReadOnlyList<LeftoverItem> items,
        bool closeLockingProcesses, CancellationToken ct = default)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var planPath = Path.Combine(Path.GetTempPath(), $"vazante-plan-{id}.json");
        var resultPath = Path.Combine(Path.GetTempPath(), $"vazante-res-{id}.json");
        try
        {
            var plan = new ElevatedCleanPlan(program.Name, program.RegistryKey, closeLockingProcesses, items);
            await File.WriteAllTextAsync(planPath, JsonSerializer.Serialize(plan), ct).ConfigureAwait(false);
            var psi = new ProcessStartInfo(exePath, $"{ElevatedCleanArg} \"{planPath}\" \"{resultPath}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            using var proc = Process.Start(psi);
            if (proc is null) return new(0, items.Count, 0, [(program.Name, "acesso negado")]);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            if (!File.Exists(resultPath))
                return new(0, items.Count, 0, [(program.Name, "acesso negado")]);
            var json = await File.ReadAllTextAsync(resultPath, ct).ConfigureAwait(false);
            var dto = JsonSerializer.Deserialize<ElevatedResultDto>(json);
            if (dto is null) return new(0, items.Count, 0, [(program.Name, "acesso negado")]);
            return new(dto.Removed, dto.Skipped, dto.Bytes, dto.Failed.Select(f => (f.Path, f.Reason)).ToList());
        }
        catch (Win32Exception)
        {
            return new(0, items.Count, 0, [(program.Name, "acesso negado")]);
        }
        finally
        {
            try { if (File.Exists(planPath)) File.Delete(planPath); } catch (IOException) { }
            try { if (File.Exists(resultPath)) File.Delete(resultPath); } catch (IOException) { }
        }
    }

    sealed record ElevatedFailDto(string Path, string Reason);
    sealed record ElevatedResultDto(int Removed, int Skipped, long Bytes, List<ElevatedFailDto> Failed);

    /// <summary>
    /// Executado somente em processo elevado (--limpar-sobras). Revalida 100% dos caminhos contra a allowlist,
    /// nunca grava em %LOCALAPPDATA%\Vazante, encerra processos travando (exceto criticos) e limpa com seguranca.
    /// </summary>
    public static int ExecuteElevatedPlan(string planPath, string resultPath)
    {
        if (!Startup.IsElevated()) return 2;
        ElevatedCleanPlan? plan;
        try { plan = JsonSerializer.Deserialize<ElevatedCleanPlan>(File.ReadAllText(planPath)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return 1; }
        if (plan is null) return 1;

        var roots = KnownLocations.DeepScanRoots();
        var removed = 0;
        var skipped = 0;
        long bytes = 0;
        var failed = new List<ElevatedFailDto>();

        foreach (var item in plan.Items)
        {
            if (item.Kind == LeftoverKind.Folder)
            {
                if (!IsSafeFolderTarget(item.Path, roots.SearchDirs) || IsReparse(item.Path))
                {
                    skipped++;
                    failed.Add(new(item.Path, "pasta protegida"));
                    continue;
                }
                if (IsWindowsProtectedFolder(item.Path))
                {
                    skipped++;
                    failed.Add(new(item.Path, "pasta protegida"));
                    continue;
                }
                if (!Directory.Exists(item.Path)) continue;
                if (plan.CloseLockingProcesses) TryCloseLockingProcesses(item.Path);
                var files = Meter.Files(item.Path).ToList();
                foreach (var f in files)
                {
                    try
                    {
                        if (IsReparse(f.Path)) { skipped++; failed.Add(new(f.Path, "link")); continue; }
                        FileOps.ForceDeleteFile(f.Path);
                        removed++;
                        bytes += f.Size;
                    }
                    catch (UnauthorizedAccessException) { skipped++; failed.Add(new(f.Path, "acesso negado")); }
                    catch (IOException e) { skipped++; failed.Add(new(f.Path, Native.Reason(e))); }
                }
                TryDeleteEmptyTree(item.Path);
                if (!Directory.Exists(item.Path) && files.Count == 0) removed++;
            }
            else if (item.Kind == LeftoverKind.Shortcut)
            {
                if (!File.Exists(item.Path) || IsReparse(item.Path)) continue;
                try
                {
                    var len = new FileInfo(item.Path).Length;
                    File.Delete(item.Path);
                    removed++;
                    bytes += len;
                }
                catch (UnauthorizedAccessException) { skipped++; failed.Add(new(item.Path, "acesso negado")); }
                catch (IOException e) { skipped++; failed.Add(new(item.Path, Native.Reason(e))); }
            }
            else if (item.Kind == LeftoverKind.RegistryKey)
            {
                if (!IsSafeRegistryKey(item.Path, plan.AllowedUninstallKey) || ParseRegistryPath(item.Path) is not { } parsed)
                {
                    skipped++;
                    failed.Add(new(item.Path, "pasta protegida"));
                    continue;
                }
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(parsed.Hive, parsed.View);
                    baseKey.DeleteSubKeyTree(parsed.SubPath, throwOnMissingSubKey: false);
                    removed++;
                }
                catch (Exception e) when (e is UnauthorizedAccessException or SecurityException) { skipped++; failed.Add(new(item.Path, "acesso negado")); }
                catch (IOException e) { skipped++; failed.Add(new(item.Path, Native.Reason(e))); }
            }
        }

        try
        {
            var dto = new ElevatedResultDto(removed, skipped, bytes, failed);
            File.WriteAllText(resultPath, JsonSerializer.Serialize(dto));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 1; }
        return 0;
    }

    static void TryCloseLockingProcesses(string folderPath)
    {
        var norm = PathUtil.Normalize(folderPath);
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == Environment.ProcessId || ProcessControl.IsCriticalSystemName(p.ProcessName, p.Id)) continue;
                    var exe = ProcessControl.TryGetExecutablePath(p.Id);
                    if (exe is null || !PathUtil.IsInside(PathUtil.Normalize(exe), norm)) continue;
                    if (p.MainWindowHandle != IntPtr.Zero)
                    {
                        p.CloseMainWindow();
                        if (p.WaitForExit(1200)) continue;
                    }
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(2000);
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
                finally { p.Dispose(); }
            }
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
    }

    static bool IsReparse(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    static void TryDeleteEmptyTree(string dir)
    {
        if (IsReparse(dir)) return;
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir)) TryDeleteEmptyTree(sub);
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir, recursive: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
