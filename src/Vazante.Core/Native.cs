using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Vazante.Core;

/// <summary>Identidade de um arquivo no disco: serial do volume + fileId.</summary>
public readonly record struct FileId(uint Volume, ulong Index);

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
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder path, uint size, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileExW(string from, string to, uint flags);

    static string Long(string path)
    {
        var full = Path.GetFullPath(path);
        return full.StartsWith(@"\\") ? full : @"\\?\" + full;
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
        var sb = new StringBuilder(32768);
        if (h.IsInvalid || GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0) == 0) return Path.GetFullPath(path);
        var s = sb.ToString();
        if (s.StartsWith(@"\\?\UNC\")) return @"\\" + s[8..];
        return s.StartsWith(@"\\?\") ? s[4..] : s;
    }

    /// <summary>Rename atomico. Sem COPY_ALLOWED e sem REPLACE: nunca copia entre volumes nem sobrescreve.</summary>
    public static void Move(string from, string to)
    {
        if (MoveFileExW(Long(from), Long(to), 0)) return;
        var error = Marshal.GetLastWin32Error();
        throw new IOException($"MoveFileEx {error}", unchecked((int)0x80070000) | error);
    }

    /// <summary>Volume bruto, somente leitura. Exige admin.</summary>
    public static Stream OpenVolumeReadOnly(char letter)
    {
        var h = CreateFileW($@"\\.\{letter}:", GenericRead, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            h.Dispose();
            throw new IOException($"CreateFile {error}", unchecked((int)0x80070000) | error);
        }
        return new FileStream(h, FileAccess.Read, 1);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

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
