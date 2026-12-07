using System.Diagnostics;

namespace Vazante.Core;

public sealed record Disk(string Root, string Label, string Format, DriveType Type, long Total, long Free);

public sealed record MemoryInfo(long Total, long Available, int LoadPercent);

public sealed record ProcessInfo(int Id, string Name, long WorkingSet);

public sealed class DirNode(string name, string path, DirNode? parent)
{
    public string Name { get; } = name;
    public string Path { get; } = path;
    public long Bytes { get; internal set; }
    public long Files { get; internal set; }
    public List<DirNode> Children { get; } = [];
    internal DirNode? Parent { get; } = parent;
}

/// <param name="Categories">Bytes por <see cref="Category"/>; a soma e o total varrido (Root.Bytes).</param>
/// <param name="Unreadable">Pastas que nao puderam ser lidas (o conteudo delas nao esta em nenhum total).</param>
public sealed record ScanResult(DirNode Root, IReadOnlyList<FileEntry> Largest, bool Cancelled, IReadOnlyList<long> Categories, int Unreadable);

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

    public static MemoryInfo Memory()
    {
        var m = new Native.MemoryStatus { Length = 64 };
        if (!Native.GlobalMemoryStatusEx(ref m)) throw new System.ComponentModel.Win32Exception();
        return new((long)m.TotalPhys, (long)m.AvailPhys, (int)m.Load);
    }

    public static IReadOnlyList<ProcessInfo> Processes()
    {
        var list = new List<ProcessInfo>();
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try { list.Add(new(p.Id, p.ProcessName, p.WorkingSet64)); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        return list.OrderByDescending(p => p.WorkingSet).ToList();
    }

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
                categories[(int)(state.Kind ?? Categorize.File(f.Name, state.Top))] += size;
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
        return new ScanResult(root, largest.UnorderedItems.Select(x => x.Element).OrderByDescending(f => f.Size).ToList(), cancelled, categories, unreadable);
    });
}
