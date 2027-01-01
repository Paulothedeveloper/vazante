namespace Vazante.Core;

public readonly record struct FileEntry(string Path, long Size, DateTime ModifiedUtc);

/// <summary>Medidor unico: analise, previa, resumo e reanalise contam por aqui (soma de Length, sem links).</summary>
public static class Meter
{
    // O padrao do .NET pula ocultos e de sistema; aqui eles contam.
    static readonly EnumerationOptions Options = new() { AttributesToSkip = 0, IgnoreInaccessible = true };

    // Mesmo conjunto, mas a pasta sem permissao avisa em vez de parecer vazia.
    static readonly EnumerationOptions Strict = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    public static bool IsLink(FileSystemInfo i) => (i.Attributes & FileAttributes.ReparsePoint) != 0;

    /// <summary>
    /// Percorre sem seguir nem devolver links. <paramref name="enter"/> da o estado de cada subpasta;
    /// <paramref name="denied"/> recebe cada pasta que nao pode ser lida e <paramref name="link"/> cada link ignorado.
    /// </summary>
    public static IEnumerable<(FileSystemInfo Item, T Parent)> Walk<T>(string root, T rootState, Func<DirectoryInfo, T, T> enter, CancellationToken ct, Action<DirectoryInfo>? denied = null, Action<FileSystemInfo, T>? link = null)
    {
        var start = new DirectoryInfo(root);
        // A raiz de um volume pode vir marcada como reparse point (volume montado); as demais nao entram.
        if (!start.Exists || (start.Parent is not null && IsLink(start))) yield break;
        var stack = new Stack<(DirectoryInfo, T)>();
        stack.Push((start, rootState));
        while (stack.Count > 0)
        {
            var (dir, state) = stack.Pop();
            IEnumerator<FileSystemInfo>? e = null;
            try { e = dir.EnumerateFileSystemInfos("*", denied is null ? Options : Strict).GetEnumerator(); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { denied?.Invoke(dir); }
            if (e is null) continue;
            using (e)
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    try { if (!e.MoveNext()) break; }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException) { denied?.Invoke(dir); break; }
                    var item = e.Current;
                    if (IsLink(item)) { link?.Invoke(item, state); continue; }
                    yield return (item, state);
                    if (item is DirectoryInfo d) stack.Push((d, enter(d, state)));
                }
        }
    }

    public static IEnumerable<FileEntry> Files(string root, CancellationToken ct = default) =>
        Walk(root, 0, (_, s) => s, ct).Select(x => x.Item).OfType<FileInfo>().Select(Entry);

    internal static FileEntry Entry(FileInfo f) => new(f.FullName, f.Length, f.LastWriteTimeUtc);

    public static long Total(IEnumerable<FileEntry> files) => files.Sum(f => f.Size);
}

public static class PathUtil
{
    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>Igual ou abaixo de <paramref name="root"/>, respeitando o limite do separador.</summary>
    public static bool IsInside(string path, string root)
    {
        path = Normalize(path);
        root = Normalize(root);
        return path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Algum componente entre o caminho (inclusive) e a raiz (exclusive) e link/junction?</summary>
    public static bool HasLink(string path, string root)
    {
        var stop = Normalize(root);
        for (var p = Normalize(path); p is not null && !p.Equals(stop, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(p) is not null; p = Path.GetDirectoryName(p))
        {
            try { if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) return true; }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
        }
        return false;
    }

    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>"nome (2).ext" ate nao existir no disco nem no conjunto ja reservado.</summary>
    public static string Unique(string path, ISet<string>? reserved = null)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var result = path;
        for (var n = 2; Exists(result) || reserved?.Contains(result) == true; n++)
            result = Path.Combine(dir, $"{name} ({n}){ext}");
        reserved?.Add(result);
        return result;
    }

    /// <summary>
    /// Apaga uma arvore sem seguir links. O Delete(recursive) do .NET 8 lanca "acesso negado" ao encontrar um
    /// junction sem admin, entao cada link e removido como item (RemoveDirectory nao toca no alvo).
    /// </summary>
    internal static void DeleteTree(DirectoryInfo dir)
    {
        if (!Meter.IsLink(dir))
            foreach (var item in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).ToList())
            {
                if (item is DirectoryInfo child) DeleteTree(child);
                else
                {
                    ClearReadOnly(item);
                    item.Delete();
                }
            }
        ClearReadOnly(dir);
        dir.Delete(recursive: false);
    }

    internal static void ClearReadOnly(FileSystemInfo i)
    {
        if ((i.Attributes & FileAttributes.ReadOnly) != 0) i.Attributes &= ~FileAttributes.ReadOnly;
    }
}
