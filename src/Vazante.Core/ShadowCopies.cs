using System.Runtime.InteropServices;

namespace Vazante.Core;

public sealed record ShadowSnapshot(string Id, string RootPath, DateTime? CreatedUtc);

/// <summary>
/// Leitura somente leitura de Copias de Sombra do Windows (VSS / Versoes Anteriores).
/// Permite recuperar arquivos e pastas mesmo em SSDs onde o TRIM ja zerou o volume ativo.
/// </summary>
public static class ShadowCopies
{
    const int MaxFiles = 4096;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint QueryDosDeviceW(string? lpDeviceName, [Out] char[] lpTargetPath, uint ucchMax);

    /// <summary>Lista snapshots VSS existentes no Windows sem WMI/COM nem processo externo.</summary>
    public static IReadOnlyList<ShadowSnapshot> EnumerateWindows()
    {
        var size = 65536;
        char[] buf;
        uint len;
        while (true)
        {
            buf = new char[size];
            len = QueryDosDeviceW(null, buf, (uint)buf.Length);
            if (len > 0) break;
            if (Marshal.GetLastWin32Error() == 122 && size < 1 << 20) { size *= 2; continue; }
            return [];
        }

        var list = new List<ShadowSnapshot>();
        var start = 0;
        for (var i = 0; i < len; i++)
        {
            if (buf[i] != '\0') continue;
            if (i > start)
            {
                var name = new string(buf, start, i - start);
                if (name.StartsWith("HarddiskVolumeShadowCopy", StringComparison.OrdinalIgnoreCase))
                {
                    var root = @"\\?\GLOBALROOT\Device\" + name + @"\";
                    if (Directory.Exists(root))
                    {
                        DateTime? created = null;
                        try { created = Directory.GetCreationTimeUtc(root); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        list.Add(new(name, root, created));
                    }
                }
            }
            start = i + 1;
        }
        return list;
    }

    /// <summary>
    /// Compara pastas de usuario/programas dentro dos snapshots contra o volume ativo.
    /// Devolve apenas arquivos que existiam na copia de sombra e nao existem mais no volume ativo.
    /// </summary>
    public static IReadOnlyList<DeletedFile> ScanDeletedFromSnapshots(
        string liveRoot,
        IReadOnlyList<ShadowSnapshot> snapshots,
        IReadOnlyList<string>? relativeFolders = null,
        IProgress<long>? progress = null,
        CancellationToken ct = default)
    {
        var results = new List<DeletedFile>();
        var seenRelative = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = relativeFolders ?? DefaultRelativeFolders(liveRoot);
        long checkedCount = 0;

        foreach (var snap in snapshots)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(snap.RootPath)) continue;

            foreach (var rel in folders)
            {
                ct.ThrowIfCancellationRequested();
                var snapDir = string.IsNullOrEmpty(rel) ? snap.RootPath : Path.Combine(snap.RootPath, rel);
                if (!Directory.Exists(snapDir)) continue;

                foreach (var entry in Meter.Files(snapDir, ct))
                {
                    ct.ThrowIfCancellationRequested();
                    checkedCount++;
                    if ((checkedCount & 127) == 0) progress?.Report(checkedCount);

                    var relFile = Path.GetRelativePath(snap.RootPath, entry.Path);
                    var livePath = Path.Combine(liveRoot, relFile);
                    if (File.Exists(livePath)) continue;
                    if (!seenRelative.Add(relFile)) continue;

                    var relParent = Path.GetDirectoryName(relFile) ?? "";
                    var folder = string.IsNullOrEmpty(relParent)
                        ? @"_copia-de-sombra\" + snap.Id
                        : @"_copia-de-sombra\" + snap.Id + @"\" + relParent;

                    results.Add(new DeletedFile(
                        Record: -(results.Count + 1),
                        Name: Path.GetFileName(entry.Path),
                        Folder: folder,
                        Size: entry.Size,
                        Initialized: entry.Size,
                        ModifiedUtc: entry.ModifiedUtc,
                        Resident: null,
                        Runs: [],
                        State: Recoverability.Good,
                        TrimZeroed: false,
                        SourceKind: RecoverySource.ShadowCopy,
                        DirectPath: entry.Path));

                    if (results.Count >= MaxFiles) return results;
                }
            }
        }
        progress?.Report(checkedCount);
        return results;
    }

    static IReadOnlyList<string> DefaultRelativeFolders(string liveRoot)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(profile) && PathUtil.IsInside(profile, liveRoot))
        {
            var relProfile = Path.GetRelativePath(liveRoot, profile);
            foreach (var sub in new[] { "Desktop", "Documents", "Downloads", "Pictures", "Videos", "Music" })
                list.Add(Path.Combine(relProfile, sub));
        }
        else
        {
            // Unidade secundaria (D:\, E:\): varre a raiz do snapshot diretamente.
            list.Add("");
        }
        return list;
    }
}
