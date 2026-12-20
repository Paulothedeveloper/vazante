using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace Vazante.Core;

public enum FileOpError
{
    None,
    Protected,
    NotFound,
    Link,
    InvalidName,
    AlreadyExists,
    SameLocation,
    IntoSelf,
    AccessDenied,
    InUse,
    IoError,
    OutsideSandbox,
}

public sealed record FileOpResult(bool Ok, string? ResultPath = null, FileOpError Error = FileOpError.None, long Bytes = 0);

public sealed record BatchFileOpResult(int Done, int Skipped, long Bytes, IReadOnlyList<(string Path, FileOpError Error)> Failed);

/// <summary>
/// Operacoes de arquivo estilo Windows Explorer (Mover, Renomear, Enviar para a Lixeira)
/// com bloqueio de caminhos protegidos do sistema, links/junctions e fronteira de sandbox.
/// </summary>
public static class FileOps
{
    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    const uint FoDelete = 0x0003;
    const ushort FofSilent = 0x0004;
    const ushort FofNoConfirmation = 0x0010;
    const ushort FofAllowUndo = 0x0040;
    const ushort FofNoErrorUi = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperationW(ref ShFileOpStruct lpFileOp);

    public static bool IsValidFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var trimmed = name.Trim();
        if (trimmed is "." or ".." || trimmed.EndsWith('.') || trimmed.EndsWith(' ')) return false;
        if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        var stem = Path.GetFileNameWithoutExtension(trimmed);
        if (ReservedNames.Contains(trimmed) || ReservedNames.Contains(stem)) return false;
        return true;
    }

    static bool IsReparse(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    static bool Outside(string path, string? sandboxRoot) =>
        !string.IsNullOrWhiteSpace(sandboxRoot) && !PathUtil.IsInside(PathUtil.Normalize(path), PathUtil.Normalize(sandboxRoot));

    static FileOpError MapIo(Exception e)
    {
        if (e is UnauthorizedAccessException) return FileOpError.AccessDenied;
        var code = e.HResult & 0xFFFF;
        return code switch
        {
            5 => FileOpError.AccessDenied,
            32 or 33 => FileOpError.InUse,
            2 or 3 => FileOpError.NotFound,
            _ => FileOpError.IoError,
        };
    }

    static long MeasureBytes(string path, bool isDir, CancellationToken ct)
    {
        try
        {
            if (!isDir) return new FileInfo(path).Length;
            return Meter.Total(Meter.Files(path, ct));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Move arquivo ou pasta para <paramref name="targetDir"/> com seguranca.</summary>
    public static Task<FileOpResult> MoveAsync(Env env, string sourcePath, string targetDir, string? sandboxRoot = null, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            env.RefuseElevated();
            if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(targetDir))
                return new FileOpResult(false, Error: FileOpError.NotFound);

            var src = PathUtil.Normalize(sourcePath);
            var dstDir = PathUtil.Normalize(targetDir);
            if (Outside(src, sandboxRoot) || Outside(dstDir, sandboxRoot))
                return new FileOpResult(false, Error: FileOpError.OutsideSandbox);

            var isFile = File.Exists(src);
            var isDir = !isFile && Directory.Exists(src);
            if (!isFile && !isDir) return new FileOpResult(false, Error: FileOpError.NotFound);
            if (!Directory.Exists(dstDir)) return new FileOpResult(false, Error: FileOpError.NotFound);

            if (sandboxRoot is null && (KnownLocations.IsProtectedSystemPath(src) || KnownLocations.IsProtectedSystemPath(dstDir)))
                return new FileOpResult(false, Error: FileOpError.Protected);

            if (IsReparse(src) || IsReparse(dstDir))
                return new FileOpResult(false, Error: FileOpError.Link);

            var parent = Path.GetDirectoryName(src);
            if (parent is not null && PathUtil.Normalize(parent).Equals(dstDir, StringComparison.OrdinalIgnoreCase))
                return new FileOpResult(false, Error: FileOpError.SameLocation);

            if (isDir && PathUtil.IsInside(dstDir, src))
                return new FileOpResult(false, Error: FileOpError.IntoSelf);

            var name = Path.GetFileName(src);
            if (string.IsNullOrWhiteSpace(name)) return new FileOpResult(false, Error: FileOpError.InvalidName);
            var dest = Path.Combine(dstDir, name);
            if (File.Exists(dest) || Directory.Exists(dest))
                return new FileOpResult(false, Error: FileOpError.AlreadyExists);

            var bytes = MeasureBytes(src, isDir, ct);
            using var opLock = OpLock.Acquire(env.LockName);
            try
            {
                var sameRoot = string.Equals(Path.GetPathRoot(src), Path.GetPathRoot(dest), StringComparison.OrdinalIgnoreCase);
                if (sameRoot)
                {
                    Native.Move(src, dest);
                }
                else if (isFile)
                {
                    File.Copy(src, dest, overwrite: false);
                    File.Delete(src);
                }
                else
                {
                    CopyDirectorySafe(src, dest, ct);
                    Directory.Delete(src, recursive: true);
                }
                env.Activity.Add(new(DateTime.UtcNow, "armazenamento", "mover", 1, 0, bytes, null));
                return new FileOpResult(true, dest, FileOpError.None, bytes);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new FileOpResult(false, Error: MapIo(e));
            }
        }, ct);

    static void CopyDirectorySafe(string src, string dst, CancellationToken ct)
    {
        Directory.CreateDirectory(dst);
        foreach (var file in Directory.EnumerateFiles(src))
        {
            ct.ThrowIfCancellationRequested();
            if (IsReparse(file)) continue;
            File.Copy(file, Path.Combine(dst, Path.GetFileName(file)), overwrite: false);
        }
        foreach (var sub in Directory.EnumerateDirectories(src))
        {
            ct.ThrowIfCancellationRequested();
            if (IsReparse(sub)) continue;
            CopyDirectorySafe(sub, Path.Combine(dst, Path.GetFileName(sub)), ct);
        }
    }

    /// <summary>Renomeia arquivo ou pasta na mesma pasta com validacao de nome e protecao de sistema.</summary>
    public static Task<FileOpResult> RenameAsync(Env env, string sourcePath, string newName, string? sandboxRoot = null, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            env.RefuseElevated();
            if (!IsValidFileName(newName)) return new FileOpResult(false, Error: FileOpError.InvalidName);
            var src = PathUtil.Normalize(sourcePath);
            if (Outside(src, sandboxRoot)) return new FileOpResult(false, Error: FileOpError.OutsideSandbox);

            var isFile = File.Exists(src);
            var isDir = !isFile && Directory.Exists(src);
            if (!isFile && !isDir) return new FileOpResult(false, Error: FileOpError.NotFound);
            if (sandboxRoot is null && KnownLocations.IsProtectedSystemPath(src))
                return new FileOpResult(false, Error: FileOpError.Protected);
            if (IsReparse(src)) return new FileOpResult(false, Error: FileOpError.Link);

            var parent = Path.GetDirectoryName(src);
            if (string.IsNullOrWhiteSpace(parent)) return new FileOpResult(false, Error: FileOpError.Protected);
            var cleanName = newName.Trim();
            var dest = Path.Combine(parent, cleanName);
            if (src.Equals(dest, StringComparison.Ordinal))
                return new FileOpResult(false, Error: FileOpError.SameLocation);

            var caseOnly = src.Equals(dest, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && (File.Exists(dest) || Directory.Exists(dest)))
                return new FileOpResult(false, Error: FileOpError.AlreadyExists);

            var bytes = MeasureBytes(src, isDir, ct);
            using var opLock = OpLock.Acquire(env.LockName);
            try
            {
                if (caseOnly)
                {
                    var tmp = Path.Combine(parent, ".vazante-ren-" + Guid.NewGuid().ToString("N")[..8]);
                    Native.Move(src, tmp);
                    Native.Move(tmp, dest);
                }
                else
                {
                    Native.Move(src, dest);
                }
                env.Activity.Add(new(DateTime.UtcNow, "armazenamento", "renomear", 1, 0, bytes, null));
                return new FileOpResult(true, dest, FileOpError.None, bytes);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new FileOpResult(false, Error: MapIo(e));
            }
        }, ct);

    /// <summary>Envia arquivo ou pasta para a Lixeira do Windows (no modo de teste, move para quarentena do sandbox).</summary>
    public static Task<FileOpResult> SendToRecycleBinAsync(Env env, string sourcePath, string? sandboxRoot = null, CancellationToken ct = default) =>
        Task.Run(async () =>
        {
            env.RefuseElevated();
            var src = PathUtil.Normalize(sourcePath);
            if (Outside(src, sandboxRoot)) return new FileOpResult(false, Error: FileOpError.OutsideSandbox);

            var isFile = File.Exists(src);
            var isDir = !isFile && Directory.Exists(src);
            if (!isFile && !isDir) return new FileOpResult(false, Error: FileOpError.NotFound);
            if (sandboxRoot is null && KnownLocations.IsProtectedSystemPath(src))
                return new FileOpResult(false, Error: FileOpError.Protected);
            if (IsReparse(src)) return new FileOpResult(false, Error: FileOpError.Link);

            var bytes = MeasureBytes(src, isDir, ct);
            if (sandboxRoot is not null)
            {
                var files = isFile
                    ? new List<FileEntry> { new(src, bytes, new FileInfo(src).LastWriteTimeUtc) }
                    : Meter.Files(src, ct).ToList();
                if (files.Count > 0)
                {
                    var q = await new Batches(env).QuarantineAsync(files, null, ct).ConfigureAwait(false);
                    if (isDir && Directory.Exists(src) && !Directory.EnumerateFileSystemEntries(src).Any())
                        Directory.Delete(src);
                    return q.Done > 0
                        ? new FileOpResult(true, src, FileOpError.None, q.Bytes)
                        : new FileOpResult(false, Error: FileOpError.IoError);
                }
                if (isDir && Directory.Exists(src)) Directory.Delete(src);
                return new FileOpResult(true, src, FileOpError.None, 0);
            }

            using var opLock = OpLock.Acquire(env.LockName);
            var op = new ShFileOpStruct
            {
                wFunc = FoDelete,
                pFrom = src + "\0\0",
                fFlags = FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi,
            };
            var rc = SHFileOperationW(ref op);
            if (rc == 0 && !op.fAnyOperationsAborted && !File.Exists(src) && !Directory.Exists(src))
            {
                env.Activity.Add(new(DateTime.UtcNow, "armazenamento", "lixeira", 1, 0, bytes, null));
                return new FileOpResult(true, src, FileOpError.None, bytes);
            }
            return new FileOpResult(false, Error: rc == 5 ? FileOpError.AccessDenied : rc is 32 or 33 ? FileOpError.InUse : FileOpError.IoError);
        }, ct);

    public const string ElevatedDeleteArg = "--excluir-admin";

    /// <summary>
    /// Caminhos fatais para o Windows que NUNCA podem ser apagados mesmo como Administrador (evita inutilizar o SO).
    /// Subpastas de Program Files, ProgramData, AppData, Windows\Temp e pastas de usuario sao permitidas mediante UAC explicito.
    /// </summary>
    public static bool IsFatalSystemPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        string norm;
        try { norm = PathUtil.Normalize(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return true; }

        // Nunca a raiz de uma unidade (ex.: C:\, D:\)
        if (Path.GetDirectoryName(norm) is null) return true;

        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(win))
        {
            var normWin = PathUtil.Normalize(win);
            if (norm.Equals(normWin, StringComparison.OrdinalIgnoreCase)) return true;
            // Dentro de C:\Windows, permite apenas subpastas dentro de Temp ou SoftwareDistribution\Download
            var winTemp = Path.Combine(normWin, "Temp");
            var winDl = Path.Combine(normWin, @"SoftwareDistribution\Download");
            if (PathUtil.IsInside(norm, normWin)
                && !(PathUtil.IsInside(norm, winTemp) && !norm.Equals(winTemp, StringComparison.OrdinalIgnoreCase))
                && !(PathUtil.IsInside(norm, winDl) && !norm.Equals(winDl, StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        // Nunca as raizes estruturais inteiras (mas subpastas especificas dentro delas podem ser apagadas via UAC)
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] exactRoots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            profile,
            Path.Combine(profile, "AppData"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Vazante"),
        ];
        foreach (var r in exactRoots)
        {
            if (string.IsNullOrWhiteSpace(r)) continue;
            if (norm.Equals(PathUtil.Normalize(r), StringComparison.OrdinalIgnoreCase)) return true;
        }
        var vazanteDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Vazante");
        if (PathUtil.IsInside(norm, PathUtil.Normalize(vazanteDir))) return true;

        var parts = norm.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            var top = parts[1];
            if (top.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)
                || top.Equals("Recovery", StringComparison.OrdinalIgnoreCase)
                || top.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
                || top.Equals("Boot", StringComparison.OrdinalIgnoreCase)
                || top.Equals("EFI", StringComparison.OrdinalIgnoreCase)
                || top.Equals(Env.QuarantineName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        if (parts.Length == 2)
        {
            var name = parts[1];
            if (name.Equals("pagefile.sys", StringComparison.OrdinalIgnoreCase)
                || name.Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase)
                || name.Equals("swapfile.sys", StringComparison.OrdinalIgnoreCase)
                || name.Equals("bootmgr", StringComparison.OrdinalIgnoreCase)
                || name.Equals("BOOTNXT", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    sealed record ElevatedDeletePlan(List<string> Paths, bool CloseLockingProcesses);
    sealed record ElevatedDeleteFailDto(string Path, FileOpError Error);
    sealed record ElevatedDeleteResultDto(int Done, int Skipped, long Bytes, List<ElevatedDeleteFailDto> Failed);

    /// <summary>Executa exclusao em lote elevada (UAC) para pastas/arquivos com acesso negado ou em Program Files/ProgramData/AppData.</summary>
    public static async Task<BatchFileOpResult> RunElevatedDeleteAsync(string exePath, IReadOnlyList<string> paths,
        bool closeLockingProcesses = true, CancellationToken ct = default)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var planPath = Path.Combine(Path.GetTempPath(), $"vazante-delplan-{id}.json");
        var resultPath = Path.Combine(Path.GetTempPath(), $"vazante-delres-{id}.json");
        try
        {
            var plan = new ElevatedDeletePlan(paths.ToList(), closeLockingProcesses);
            await File.WriteAllTextAsync(planPath, JsonSerializer.Serialize(plan), ct).ConfigureAwait(false);
            var psi = new ProcessStartInfo(exePath, $"{ElevatedDeleteArg} \"{planPath}\" \"{resultPath}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            using var proc = Process.Start(psi);
            if (proc is null)
                return new(0, paths.Count, 0, paths.Select(p => (p, FileOpError.AccessDenied)).ToList());
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            if (!File.Exists(resultPath))
                return new(0, paths.Count, 0, paths.Select(p => (p, FileOpError.AccessDenied)).ToList());
            var dto = JsonSerializer.Deserialize<ElevatedDeleteResultDto>(await File.ReadAllTextAsync(resultPath, ct).ConfigureAwait(false));
            if (dto is null)
                return new(0, paths.Count, 0, paths.Select(p => (p, FileOpError.IoError)).ToList());
            return new(dto.Done, dto.Skipped, dto.Bytes, dto.Failed.Select(f => (f.Path, f.Error)).ToList());
        }
        catch (Win32Exception)
        {
            return new(0, paths.Count, 0, paths.Select(p => (p, FileOpError.AccessDenied)).ToList());
        }
        finally
        {
            try { if (File.Exists(planPath)) File.Delete(planPath); } catch (IOException) { }
            try { if (File.Exists(resultPath)) File.Delete(resultPath); } catch (IOException) { }
        }
    }

    /// <summary>Executado apenas no auxiliar elevado (--excluir-admin). Revalida todos os caminhos, ajusta ACLs e limpa sem tocar %LOCALAPPDATA%\Vazante.</summary>
    public static int ExecuteElevatedDelete(string planPath, string resultPath)
    {
        if (!Startup.IsElevated()) return 2;
        ElevatedDeletePlan? plan;
        try { plan = JsonSerializer.Deserialize<ElevatedDeletePlan>(File.ReadAllText(planPath)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return 1; }
        if (plan is null) return 1;

        var done = 0;
        var skipped = 0;
        long bytes = 0;
        var failed = new List<ElevatedDeleteFailDto>();

        foreach (var raw in plan.Paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var norm = PathUtil.Normalize(raw);
            if (IsFatalSystemPath(norm))
            {
                skipped++;
                failed.Add(new(norm, FileOpError.Protected));
                continue;
            }
            var isFile = File.Exists(norm);
            var isDir = !isFile && Directory.Exists(norm);
            if (!isFile && !isDir)
            {
                skipped++;
                failed.Add(new(norm, FileOpError.NotFound));
                continue;
            }
            if (IsReparse(norm))
            {
                skipped++;
                failed.Add(new(norm, FileOpError.Link));
                continue;
            }

            var itemBytes = MeasureBytes(norm, isDir, CancellationToken.None);
            if (plan.CloseLockingProcesses && isDir) TryCloseProcessesIn(norm);

            try
            {
                if (isFile) ForceDeleteFile(norm);
                else ForceDeleteDirectory(norm);
                done++;
                bytes += itemBytes;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                skipped++;
                failed.Add(new(norm, MapIo(e)));
            }
        }

        try
        {
            File.WriteAllText(resultPath, JsonSerializer.Serialize(new ElevatedDeleteResultDto(done, skipped, bytes, failed)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 1; }
        return 0;
    }

    internal static void ForceDeleteFile(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0)
                File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch (UnauthorizedAccessException)
        {
            GrantAdminFullControl(path, isDir: false);
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }

    internal static void ForceDeleteDirectory(string dir)
    {
        if (IsReparse(dir)) return;
        try { GrantAdminFullControl(dir, isDir: true); } catch (Exception) { }
        foreach (var f in Directory.EnumerateFiles(dir))
        {
            if (IsReparse(f)) continue;
            ForceDeleteFile(f);
        }
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            if (IsReparse(sub)) continue;
            ForceDeleteDirectory(sub);
        }
        try
        {
            File.SetAttributes(dir, FileAttributes.Normal);
            Directory.Delete(dir, recursive: false);
        }
        catch (UnauthorizedAccessException)
        {
            GrantAdminFullControl(dir, isDir: true);
            File.SetAttributes(dir, FileAttributes.Normal);
            Directory.Delete(dir, recursive: false);
        }
    }

    internal static void GrantAdminFullControl(string path, bool isDir)
    {
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var rule = new FileSystemAccessRule(admins, FileSystemRights.FullControl, AccessControlType.Allow);
        if (isDir)
        {
            var di = new DirectoryInfo(path);
            var sec = di.GetAccessControl();
            sec.AddAccessRule(rule);
            di.SetAccessControl(sec);
        }
        else
        {
            var fi = new FileInfo(path);
            var sec = fi.GetAccessControl();
            sec.AddAccessRule(rule);
            fi.SetAccessControl(sec);
        }
    }

    static void TryCloseProcessesIn(string folderPath)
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
}
