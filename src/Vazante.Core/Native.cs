using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vazante.Core;

/// <summary>Identidade de um arquivo no disco: serial do volume + fileId.</summary>
public readonly record struct FileId(uint Volume, ulong Index);

/// <summary>Um link apareceu onde deveria haver pasta ou arquivo comum.</summary>
public sealed class LinkException() : IOException("link no caminho de destino");

public static class Native
{
    const uint ReadAttributes = 0x80, GenericRead = 0x80000000, BackupSemantics = 0x02000000, OpenReparse = 0x00200000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr sa, FileMode mode, uint flags, IntPtr template);

    [StructLayout(LayoutKind.Sequential)]
    struct HandleInfo
    {
        public uint Attributes, CreatedLo, CreatedHi, AccessedLo, AccessedHi, WrittenLo, WrittenHi,
            VolumeSerial, SizeHi, SizeLo, Links, IndexHi, IndexLo;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle h, out HandleInfo info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, [Out] char[] path, uint size, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileExW(string from, string to, uint flags);

    static string Long(string path)
    {
        var full = Path.GetFullPath(path);
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? full : @"\\?\" + full;
    }

    static SafeFileHandle OpenMeta(string path, uint extra) =>
        CreateFileW(Long(path), ReadAttributes, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, BackupSemantics | extra, IntPtr.Zero);

    /// <summary>Identidade do item em si (um link nao e seguido). Null se nao abrir.</summary>
    public static FileId? Identify(string path)
    {
        using var h = OpenMeta(path, OpenReparse);
        if (h.IsInvalid || !GetFileInformationByHandle(h, out var i)) return null;
        return new FileId(i.VolumeSerial, ((ulong)i.IndexHi << 32) | i.IndexLo);
    }

    /// <summary>Caminho real (junctions, subst e nomes 8.3 resolvidos).</summary>
    public static string FinalPath(string path)
    {
        using var h = OpenMeta(path, 0);
        return (h.IsInvalid ? null : FinalPathOf(h)) ?? Path.GetFullPath(path);
    }

    static string? FinalPathOf(SafeFileHandle h)
    {
        var buffer = ArrayPool<char>.Shared.Rent(1024);
        try
        {
            var len = GetFinalPathNameByHandleW(h, buffer, (uint)buffer.Length, 0);
            if (len == 0) return null;
            if (len >= buffer.Length)
            {
                ArrayPool<char>.Shared.Return(buffer);
                buffer = ArrayPool<char>.Shared.Rent((int)len + 1);
                len = GetFinalPathNameByHandleW(h, buffer, (uint)buffer.Length, 0);
                if (len == 0 || len >= buffer.Length) return null;
            }
            ReadOnlySpan<char> span = buffer.AsSpan(0, (int)len);
            if (span.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return string.Concat(@"\\", span[8..]);
            return span.StartsWith(@"\\?\", StringComparison.Ordinal) ? new string(span[4..]) : new string(span);
        }
        finally { ArrayPool<char>.Shared.Return(buffer); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle h, int infoClass, ref byte info, uint size);

    static IOException LastError(string call)
    {
        var error = Marshal.GetLastWin32Error();
        return new IOException($"{call} {error}", unchecked((int)0x80070000) | error);
    }

    /// <summary>
    /// Abre a pasta sem FILE_SHARE_DELETE: enquanto o handle viver ela nao pode ser renomeada nem trocada por
    /// um junction. Recusa se for link ou se o handle foi parar em outro caminho (link num nivel acima).
    /// </summary>
    public static SafeFileHandle PinDirectory(string path)
    {
        const uint listDirectory = 1;
        var h = CreateFileW(Long(path), listDirectory | ReadAttributes, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, BackupSemantics | OpenReparse, IntPtr.Zero);
        if (h.IsInvalid) throw LastError("CreateFile");
        const FileAttributes kind = FileAttributes.ReparsePoint | FileAttributes.Directory;
        if (GetFileInformationByHandle(h, out var info) && ((FileAttributes)info.Attributes & kind) == FileAttributes.Directory && LandedOn(h, path)) return h;
        h.Dispose();
        throw new LinkException();
    }

    /// <summary>
    /// CreateNew e depois confere, pelo proprio handle, onde o arquivo foi parar. Se algum link desviou o
    /// caminho, o arquivo (ainda vazio) e apagado pelo handle e nada e escrito.
    /// </summary>
    public static FileStream CreateNewVerified(string path)
    {
        const uint genericWrite = 0x40000000, delete = 0x00010000, normal = 0x80;
        var h = CreateFileW(Long(path), genericWrite | delete | ReadAttributes, FileShare.None, IntPtr.Zero, FileMode.CreateNew, normal | OpenReparse, IntPtr.Zero);
        if (h.IsInvalid) throw LastError("CreateFile");
        if (LandedOn(h, path)) return new FileStream(h, FileAccess.Write);
        DeleteOnClose(h);
        h.Dispose();
        throw new LinkException();
    }

    static bool LandedOn(SafeFileHandle h, string path) =>
        FinalPathOf(h) is { } real && PathUtil.Normalize(real).Equals(PathUtil.Normalize(path), StringComparison.OrdinalIgnoreCase);

    const uint DeleteAccess = 0x00010000;

    /// <summary>
    /// Algum programa tem o arquivo ou a pasta aberta (inclusive executavel rodando ou pasta atual de um processo)?
    /// So abre e fecha o item; nao altera nada.
    /// </summary>
    public static bool InUse(string path, bool isDirectory)
    {
        const uint writeData = 2;
        const int accessDenied = 5;
        var error = Probe(DeleteAccess | (isDirectory ? 0 : writeData));
        // Somente leitura recusa escrita: tenta de novo so com o direito de mover.
        if (error == accessDenied && !isDirectory) error = Probe(DeleteAccess);
        return error is 32 or 33;

        int Probe(uint access)
        {
            using var h = CreateFileW(Long(path), access, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, BackupSemantics | OpenReparse, IntPtr.Zero);
            return h.IsInvalid ? Marshal.GetLastWin32Error() : 0;
        }
    }

    /// <summary>Segura o arquivo durante a copia: ninguem escreve nele, e quem ja o usa faz a abertura falhar (em uso).</summary>
    internal static SafeFileHandle HoldForMove(string path)
    {
        var h = CreateFileW(Long(path), GenericRead | DeleteAccess, FileShare.Read | FileShare.Delete, IntPtr.Zero, FileMode.Open, OpenReparse, IntPtr.Zero);
        return h.IsInvalid ? throw LastError("CreateFile") : h;
    }

    /// <summary>Grava no disco o conteudo de um arquivo recem-copiado, mesmo somente leitura.</summary>
    internal static void FlushToDisk(string path)
    {
        var info = new FileInfo(path);
        var attributes = info.Attributes;
        PathUtil.ClearReadOnly(info);
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read, 1)) f.Flush(true);
        if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes);
    }

    /// <summary>Apaga o arquivo aberto sem voltar a resolver o caminho.</summary>
    public static void DeleteOnClose(SafeFileHandle h)
    {
        byte yes = 1;
        SetFileInformationByHandle(h, 4 /* FileDispositionInfo */, ref yes, 1);
    }

    /// <summary>Rename atomico. Sem COPY_ALLOWED e sem REPLACE: nunca copia entre volumes nem sobrescreve.</summary>
    public static void Move(string from, string to)
    {
        if (MoveFileExW(Long(from), Long(to), 0)) return;
        var error = Marshal.GetLastWin32Error();
        throw new IOException($"MoveFileEx {error}", unchecked((int)0x80070000) | error);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DeviceIoControl(SafeFileHandle hDevice, uint ioControlCode, IntPtr inBuf, uint inSize, out long outLength, uint outSize, out uint returned, IntPtr overlapped);

    /// <summary>Volume bruto, somente leitura (funciona inclusive em unidades RAW e cartoes SD). Exige admin.</summary>
    public static (Stream Stream, long Length) OpenVolumeReadOnlyWithLength(char letter)
    {
        const uint ioctlDiskGetLengthInfo = 0x0007405C;
        var h = CreateFileW($@"\\.\{letter}:", GenericRead, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            h.Dispose();
            throw new IOException($"CreateFile {error}", unchecked((int)0x80070000) | error);
        }
        long length = DeviceIoControl(h, ioctlDiskGetLengthInfo, IntPtr.Zero, 0, out var len, 8, out _, IntPtr.Zero) && len > 0 ? len : 0;
        if (length <= 0)
        {
            try
            {
                var di = new DriveInfo(letter + @":\");
                if (di.IsReady && di.TotalSize > 0) length = di.TotalSize;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return (new FileStream(h, FileAccess.Read, 1), length);
    }

    /// <summary>Disco fisico bruto (\\.\PhysicalDriveN) para cartoes SD / SSDs externos sem particao ou sem letra. Exige admin.</summary>
    public static (Stream Stream, long Length) OpenPhysicalDriveReadOnlyWithLength(int diskNumber)
    {
        const uint ioctlDiskGetLengthInfo = 0x0007405C;
        var h = CreateFileW($@"\\.\PhysicalDrive{diskNumber}", GenericRead, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            h.Dispose();
            throw new IOException($"CreateFile {error}", unchecked((int)0x80070000) | error);
        }
        long length = DeviceIoControl(h, ioctlDiskGetLengthInfo, IntPtr.Zero, 0, out var len, 8, out _, IntPtr.Zero) && len > 0 ? len : 0;
        return (new FileStream(h, FileAccess.Read, 1), length);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DeviceIoControl(SafeFileHandle hDevice, uint ioControlCode, byte[] inBuf, uint inSize, byte[] outBuf, uint outSize, out uint returned, IntPtr overlapped);

    /// <summary>Consulta o numero do disco fisico (PhysicalDriveN) dono de uma letra montada (ex.: K: -> 2).</summary>
    public static int? TryGetPhysicalDiskNumber(char letter)
    {
        const uint ioctlStorageGetDeviceNumber = 0x002D1080;
        using var h = CreateFileW($@"\\.\{letter}:", ReadAttributes, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var outBuf = new byte[12];
        if (!DeviceIoControl(h, ioctlStorageGetDeviceNumber, [], 0, outBuf, (uint)outBuf.Length, out var ret, IntPtr.Zero) || ret < 8)
            return null;
        return BitConverter.ToInt32(outBuf, 4);
    }

    /// <summary>Consulta se um PhysicalDriveN e removivel/USB/SD e seu modelo, somente leitura.</summary>
    public static (bool IsExternalOrRemovable, string Label)? TryDescribePhysicalDrive(int diskNumber)
    {
        const uint ioctlStorageQueryProperty = 0x002D1400;
        using var h = CreateFileW($@"\\.\PhysicalDrive{diskNumber}", ReadAttributes, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var query = new byte[12]; // PropertyId=0 (StorageDeviceProperty), QueryType=0 (PropertyStandardQuery)
        var outBuf = new byte[512];
        if (!DeviceIoControl(h, ioctlStorageQueryProperty, query, (uint)query.Length, outBuf, (uint)outBuf.Length, out var ret, IntPtr.Zero) || ret < 36)
            return null;
        var removable = outBuf[10] != 0; // RemovableMedia; o byte 11 e CommandQueueing, ligado em todo NVMe
        var prodOff = BitConverter.ToInt32(outBuf, 16);
        var busType = outBuf[28]; // 7=USB, 12=SD, 13=MMC
        var isExt = removable || busType is 7 or 12 or 13;
        var model = "";
        if (prodOff > 0 && prodOff < ret)
        {
            var end = Array.IndexOf(outBuf, (byte)0, prodOff, (int)ret - prodOff);
            model = System.Text.Encoding.ASCII.GetString(outBuf, prodOff, end > prodOff ? end - prodOff : (int)ret - prodOff).Trim();
        }
        return (isExt, model);
    }

    /// <summary>Volume bruto, somente leitura. Exige admin.</summary>
    public static Stream OpenVolumeReadOnly(char letter) => OpenVolumeReadOnlyWithLength(letter).Stream;

    [StructLayout(LayoutKind.Sequential)]
    internal struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("shell32.dll")]
    static extern int SHUpdateRecycleBinIcon();

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    /// <summary>Avisa o Explorer e o Desktop que a Lixeira mudou (atualiza o icone imediatamente).</summary>
    public static void NotifyRecycleBinChanged()
    {
        try
        {
            _ = SHUpdateRecycleBinIcon();
            SHChangeNotify(0x00001000 /* SHCNE_UPDATEDIR */, 0x0000 /* SHCNF_IDLIST */, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception) { }
    }

    /// <summary>Codigo estavel de motivo (a UI traduz).</summary>
    public static string Reason(Exception e) => e is UnauthorizedAccessException ? "acesso negado" : (e.HResult & 0xFFFF) switch
    {
        2 or 3 => "nao encontrado",
        5 => "acesso negado",
        17 => "outro volume",
        32 or 33 => "em uso",
        80 or 183 => "conflito",
        39 or 112 => "disco cheio",
        206 => "caminho longo demais",
        var code => "erro " + code,
    };
}
