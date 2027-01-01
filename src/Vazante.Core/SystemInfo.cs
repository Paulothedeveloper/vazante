using System.Diagnostics;

namespace Vazante.Core;

public sealed record Disk(string Root, string Label, string Format, DriveType Type, long Total, long Free);

public sealed record MemoryInfo(long Total, long Available, int LoadPercent);

public sealed record ProcessInfo(
    int Id, string Name, long WorkingSet,
    string? Description = null, string? ExecutablePath = null, string? Publisher = null,
    int Threads = 0, double CpuSeconds = 0, DateTime? StartedUtc = null,
    string? WindowTitle = null, bool IsSystem = false, bool IsSelf = false,
    string Priority = "Normal", bool Elevated = false);

public sealed class DirNode(string name, string path, DirNode? parent)
{
    public string Name { get; } = name;
    public string Path { get; } = path;
    public long Bytes { get; internal set; }
    public long Files { get; internal set; }
    public List<DirNode> Children { get; } = [];
    internal DirNode? Parent { get; } = parent;
}

/// <summary>Um tipo dentro de <see cref="Category.Other"/>. Extensao "" = sem extensao; null = a soma dos demais.</summary>
public sealed record TypeTotal(string? Extension, long Bytes, long Files, string Largest);

/// <param name="Categories">Bytes por <see cref="Category"/>; a soma e o total varrido (Root.Bytes).</param>
/// <param name="Unreadable">Pastas que nao puderam ser lidas (o conteudo delas nao esta em nenhum total).</param>
/// <param name="Others">Os bytes de <see cref="Category.Other"/> por extensao, maiores primeiro; a soma e exata.</param>
public sealed record ScanResult(DirNode Root, IReadOnlyList<FileEntry> Largest, bool Cancelled, IReadOnlyList<long> Categories, int Unreadable, IReadOnlyList<TypeTotal> Others);

public sealed record ScanProgress(long Files, long Bytes);

/// <summary>Discos, memoria, processos e varredura de armazenamento: tudo somente leitura.</summary>
public static class SystemInfo
{
    public static IReadOnlyList<Disk> Disks()
    {
        var disks = new List<Disk>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try { if (d.IsReady) disks.Add(new(d.Name, d.VolumeLabel, d.DriveFormat, d.DriveType, d.TotalSize, d.AvailableFreeSpace)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return disks;
    }

    /// <summary>
    /// Outro disco fixo em NTFS com espaco para <paramref name="bytes"/> e folga de 10% (minimo 5 GB); o de mais espaco
    /// livre ganha. Null se nenhum serve.
    /// </summary>
    public static string? ChooseQuarantineDisk(IEnumerable<Disk> disks, string sourceRoot, long bytes, Func<Disk, bool> isInternal) =>
        disks.Where(d => d.Type == DriveType.Fixed
                && d.Format.Equals("NTFS", StringComparison.OrdinalIgnoreCase)
                && !PathUtil.Normalize(d.Root).Equals(PathUtil.Normalize(sourceRoot), StringComparison.OrdinalIgnoreCase)
                && d.Free - bytes >= Math.Max(5L << 30, d.Total / 10))
            .OrderByDescending(d => d.Free)
            .FirstOrDefault(isInternal)?.Root;

    /// <summary>HD USB tambem se diz "Fixed", e sumiria com a quarentena. (A unidade virtual do Google Drive cai pelo formato: e FAT32.)</summary>
    public static bool IsInternalDisk(Disk d) =>
        Native.TryGetPhysicalDiskNumber(d.Root[0]) is { } n && Native.TryDescribePhysicalDrive(n) is { IsExternalOrRemovable: false };

    /// <summary>Unidades para Recuperacao: inclui NTFS, exFAT, FAT32, FAT, RAW e discos fisicos USB/SD sem particao (PhysicalDriveN).</summary>
    public static IReadOnlyList<Disk> RecoveryDisks()
    {
        var disks = new List<Disk>();
        var mountedPhysical = new HashSet<int>();
        foreach (var d in DriveInfo.GetDrives())
        {
            if (d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
            if (Native.TryGetPhysicalDiskNumber(d.Name[0]) is { } pnum) mountedPhysical.Add(pnum);
            try
            {
                if (d.IsReady)
                {
                    var fmt = string.IsNullOrWhiteSpace(d.DriveFormat) ? "RAW" : d.DriveFormat;
                    disks.Add(new(d.Name, d.VolumeLabel, fmt, d.DriveType, d.TotalSize, d.AvailableFreeSpace));
                }
                else
                {
                    // Unidade RAW ou recem-corrompida: tenta consultar tamanho fisico via handle somente leitura.
                    var (s, len) = Native.OpenVolumeReadOnlyWithLength(d.Name[0]);
                    using (s)
                        if (len > 0) disks.Add(new(d.Name, "RAW", "RAW", d.DriveType, len, 0));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        // Detecta discos fisicos externos/SD/USB sem letra (tabela de particao apagada / espaco nao alocado).
        for (var i = 0; i < 16; i++)
        {
            if (mountedPhysical.Contains(i)) continue;
            try
            {
                var desc = Native.TryDescribePhysicalDrive(i);
                if (desc is not { IsExternalOrRemovable: true }) continue;
                var (s, len) = Native.OpenPhysicalDriveReadOnlyWithLength(i);
                using (s)
                {
                    if (len <= 0) continue;
                    var label = string.IsNullOrWhiteSpace(desc.Value.Label) ? $"PhysicalDrive{i}" : desc.Value.Label;
                    disks.Add(new($@"\\.\PhysicalDrive{i}", label, "RAW", DriveType.Removable, len, 0));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        return disks;
    }

    /// <summary>Detecta celulares/cameras conectados via protocolo MTP/PTP (WPD), de forma somente leitura e instantanea.</summary>
    public static IReadOnlyList<string> ConnectedMtpDevices()
    {
        var found = new List<string>();
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Portable Devices\Devices");
            if (key is null) return found;
            foreach (var sub in key.GetSubKeyNames())
            {
                using var sk = key.OpenSubKey(sub);
                var name = sk?.GetValue("FriendlyName") as string;
                if (!string.IsNullOrWhiteSpace(name) && !found.Contains(name, StringComparer.OrdinalIgnoreCase))
                    found.Add(name.Trim());
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return found;
    }

    public static MemoryInfo Memory()
    {
        var m = new Native.MemoryStatus { Length = 64 };
        if (!Native.GlobalMemoryStatusEx(ref m)) throw new System.ComponentModel.Win32Exception();
        return new((long)m.TotalPhys, (long)m.AvailPhys, (int)m.Load);
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string? Desc, string? Pub)> FileMetaCache = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<ProcessInfo> Processes()
    {
        var selfId = Environment.ProcessId;
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var list = new List<ProcessInfo>();
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try
                {
                    var id = p.Id;
                    var name = p.ProcessName;
                    var ws = p.WorkingSet64;
                    var path = ProcessControl.TryGetExecutablePath(id);
                    string? desc = null, pub = null;
                    if (!string.IsNullOrEmpty(path))
                    {
                        var meta = FileMetaCache.GetOrAdd(path, static f =>
                        {
                            try
                            {
                                var vi = FileVersionInfo.GetVersionInfo(f);
                                var d = string.IsNullOrWhiteSpace(vi.FileDescription) ? null : vi.FileDescription.Trim();
                                var c = string.IsNullOrWhiteSpace(vi.CompanyName) ? null : vi.CompanyName.Trim();
                                return (d, c);
                            }
                            catch (Exception) { return (null, null); }
                        });
                        desc = meta.Desc;
                        pub = meta.Pub;
                    }

                    int threads = 0;
                    double cpu = 0;
                    DateTime? started = null;
                    string? title = null;
                    string prio = "Normal";
                    bool elevated = false;
                    try { threads = p.Threads.Count; } catch (Exception) { }
                    try { title = string.IsNullOrWhiteSpace(p.MainWindowTitle) ? null : p.MainWindowTitle.Trim(); } catch (Exception) { }
                    try { cpu = p.TotalProcessorTime.TotalSeconds; } catch (Exception) { elevated = true; }
                    try { started = p.StartTime.ToUniversalTime(); } catch (Exception) { }
                    try { prio = p.PriorityClass.ToString(); } catch (Exception) { }

                    var inWin = !string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(winDir)
                        && PathUtil.IsInside(path, winDir);
                    var isSys = ProcessControl.IsCriticalSystemName(name, id) || (inWin && title is null);

                    list.Add(new(id, name, ws, desc, path, pub, threads, cpu, started, title, isSys, id == selfId, prio, elevated));
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        return list.OrderByDescending(p => p.WorkingSet).ToList();
    }

    /// <summary>Quantos tipos com extensao aparecem um a um; o resto vira uma linha so.</summary>
    public const int OtherTypes = 40;

    /// <summary>
    /// Memoria limitada: so os maiores arquivos e as pastas ate <paramref name="depth"/> niveis ficam
    /// guardados (o que esta abaixo soma no ancestral; a UI reanalisa a pasta para descer).
    /// </summary>
    public static Task<ScanResult> ScanAsync(string path, int top = 100, int depth = 4, IProgress<ScanProgress>? progress = null, CancellationToken ct = default) => Task.Run(() =>
    {
        var root = new DirNode(path, System.IO.Path.GetFullPath(path), null);
        var nodes = new List<DirNode> { root };
        var largest = new PriorityQueue<FileEntry, long>();
        long files = 0, bytes = 0;
        var cancelled = false;
        var categories = new long[Enum.GetValues<Category>().Length];
        var unreadable = 0;
        var others = new Dictionary<string, (long Bytes, long Files, long Size, string Largest)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // A categoria por caminho e decidida uma vez por pasta e herdada, inclusive abaixo de "depth".
            var walk = Meter.Walk(root.Path, (Node: root, Level: 0, Kind: (Category?)null, Top: true), (dir, s) =>
            {
                var kind = Categorize.Folder(dir.Name, dir.Parent?.Name, s.Top, s.Kind);
                if (s.Level >= depth) return (s.Node, s.Level, kind, false);
                var child = new DirNode(dir.Name, dir.FullName, s.Node);
                s.Node.Children.Add(child);
                nodes.Add(child);
                return (child, s.Level + 1, kind, false);
            }, ct, _ => unreadable++);
            foreach (var (item, state) in walk)
            {
                if (item is not FileInfo f) continue;
                var size = f.Length;
                var category = state.Kind ?? Categorize.File(f.Name, state.Top);
                categories[(int)category] += size;
                if (category == Category.Other)
                {
                    var extension = System.IO.Path.GetExtension(f.Name);
                    var bigger = !others.TryGetValue(extension, out var t) || size > t.Size;
                    others[extension] = (t.Bytes + size, t.Files + 1, bigger ? size : t.Size, bigger ? f.FullName : t.Largest);
                }
                state.Node.Bytes += size;
                state.Node.Files++;
                bytes += size;
                if (++files % 2000 == 0) progress?.Report(new(files, bytes));
                if (largest.Count < top) largest.Enqueue(Meter.Entry(f), size);
                else if (largest.TryPeek(out _, out var smallest) && size > smallest) largest.EnqueueDequeue(Meter.Entry(f), size);
            }
        }
        catch (OperationCanceledException) { cancelled = true; }

        // Filhos sempre vem depois do pai na lista.
        for (var i = nodes.Count - 1; i > 0; i--)
        {
            nodes[i].Parent!.Bytes += nodes[i].Bytes;
            nodes[i].Parent!.Files += nodes[i].Files;
        }
        foreach (var n in nodes) n.Children.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        progress?.Report(new(files, bytes));
        return new ScanResult(root, largest.UnorderedItems.Select(x => x.Element).OrderByDescending(f => f.Size).ToList(), cancelled, categories, unreadable, Rank(others));
    });

    static List<TypeTotal> Rank(Dictionary<string, (long Bytes, long Files, long Size, string Largest)> types)
    {
        var sorted = types.Select(t => (Key: t.Key.ToLowerInvariant(), t.Value)).OrderByDescending(t => t.Value.Bytes).ThenBy(t => t.Key, StringComparer.Ordinal).ToList();
        // Sem extensao sempre tem linha propria, mesmo fora do teto.
        var shown = sorted.Where(t => t.Key.Length > 0).Take(OtherTypes).Select(t => t.Key).Append("").ToHashSet();
        var rows = sorted.Where(t => shown.Contains(t.Key)).Select(t => new TypeTotal(t.Key, t.Value.Bytes, t.Value.Files, t.Value.Largest)).ToList();
        var rest = sorted.Where(t => !shown.Contains(t.Key)).Select(t => t.Value).ToList();
        if (rest.Count > 0) rows.Add(new(null, rest.Sum(r => r.Bytes), rest.Sum(r => r.Files), rest.MaxBy(r => r.Size).Largest));
        return rows;
    }
}
