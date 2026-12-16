using System.Runtime.InteropServices;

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
}
