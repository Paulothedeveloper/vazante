using System.Text;

namespace Vazante.Core;

public sealed record RecycleItem(string InfoPath, string DataPath, string OriginalPath, long Size, DateTime DeletedUtc, bool IsDirectory, FileId Id);

/// <summary>
/// Le os pares $I (metadados) / $R (conteudo) das pastas injetadas. Nunca esvazia a Lixeira inteira:
/// so apaga os itens recebidos, um a um.
/// </summary>
public sealed class RecycleBin(Env env, Func<IReadOnlyList<string>> rootsProvider)
{
    public RecycleBin(Env env, IReadOnlyList<string> roots) : this(env, () => roots) { }

    IReadOnlyList<string> CurrentRoots() => rootsProvider();

    public Task<IReadOnlyList<RecycleItem>> ListAsync(CancellationToken ct = default) => Task.Run<IReadOnlyList<RecycleItem>>(() =>
    {
        var items = new List<RecycleItem>();
        foreach (var root in CurrentRoots())
        {
            string[] infos;
            try { infos = Directory.GetFiles(root, "$I*"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var info in infos)
            {
                ct.ThrowIfCancellationRequested();
                var data = Path.Combine(root, "$R" + Path.GetFileName(info)[2..]);
                if (env.Identify(data) is not { } id || Parse(info) is not { } meta) continue;
                items.Add(new(info, data, meta.Path, meta.Size, meta.Deleted, Directory.Exists(data), id));
            }
        }
        return items.OrderByDescending(i => i.DeletedUtc).ToList();
    }, ct);

    /// <summary>Formato $I: versao, tamanho, FILETIME, [versao 2: comprimento], caminho UTF-16.</summary>
    static (string Path, long Size, DateTime Deleted)? Parse(string info)
    {
        try
        {
            if (new FileInfo(info).Length is < 28 or > 70_000) return null;
            var b = File.ReadAllBytes(info);
            var version = BitConverter.ToInt64(b, 0);
            var start = version == 2 ? 28 : 24;
            var length = version == 2 ? BitConverter.ToInt32(b, 24) * 2L : b.Length - 24;
            if (version is not (1 or 2) || length <= 0 || start + length > b.Length) return null;
            var path = Encoding.Unicode.GetString(b, start, (int)length).Split('\0')[0];
            if (!Path.IsPathFullyQualified(path)) return null;
            return (path, BitConverter.ToInt64(b, 8), DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 16)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public Task<OpResult> RestoreAsync(IReadOnlyList<RecycleItem> items, IProgress<int>? progress = null, CancellationToken ct = default) => Run("restaurar", items, progress, ct, item =>
    {
        if (PathUtil.Exists(item.OriginalPath)) return "conflito";
        Directory.CreateDirectory(Path.GetDirectoryName(item.OriginalPath)!);
        Native.Move(item.DataPath, item.OriginalPath);
        DeleteInfo(item.InfoPath);
        return null;
    });

    public Task<OpResult> DeleteAsync(IReadOnlyList<RecycleItem> confirmed, IProgress<int>? progress = null, CancellationToken ct = default) => Run("excluir", confirmed, progress, ct, item =>
    {
        if (item.IsDirectory) PathUtil.DeleteTree(new DirectoryInfo(item.DataPath));
        else
        {
            var file = new FileInfo(item.DataPath);
            PathUtil.ClearReadOnly(file);
            file.Delete();
        }
        DeleteInfo(item.InfoPath);
        return null;
    });

    static void DeleteInfo(string infoPath)
    {
        var info = new FileInfo(infoPath);
        if (!info.Exists) return;
        PathUtil.ClearReadOnly(info);
        info.Delete();
    }

    Task<OpResult> Run(string action, IReadOnlyList<RecycleItem> items, IProgress<int>? progress, CancellationToken ct, Func<RecycleItem, string?> act) => Task.Run(() =>
    {
        env.RefuseElevated();
        using var opLock = OpLock.Acquire(env.LockName);
        var roots = CurrentRoots();
        var done = 0;
        long bytes = 0;
        var skipped = new List<Skip>();
        var (seq, cancelled) = (0, false);
        foreach (var item in items)
        {
            if (cancelled = ct.IsCancellationRequested) break;
            progress?.Report(++seq);
            string? reason;
            try { reason = Check(item, roots) ?? act(item); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { reason = Native.Reason(e); }
            if (reason is null)
            {
                done++;
                bytes += item.Size;
            }
            else skipped.Add(new(item.OriginalPath, reason));
        }
        if (done > 0 && roots.Any(r => r.Contains("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)))
            Native.NotifyRecycleBinChanged();
        env.Activity.Add(new(DateTime.UtcNow, "lixeira", action, done, skipped.Count, bytes, null));
        return new OpResult("", done, bytes, skipped, Cancelled: cancelled);
    });

    string? Check(RecycleItem item, IReadOnlyList<string> roots)
    {
        var name = Path.GetFileName(item.DataPath);
        var dir = Path.GetDirectoryName(item.DataPath)!;
        var inBin = roots.Any(r => PathUtil.Normalize(r).Equals(PathUtil.Normalize(dir), StringComparison.OrdinalIgnoreCase));
        if (!inBin || !name.StartsWith("$R", StringComparison.Ordinal) || item.InfoPath != Path.Combine(dir, "$I" + name[2..])) return "fora da lixeira";
        if (env.Identify(item.DataPath) != item.Id) return "alterado";
        return (File.GetAttributes(item.DataPath) & FileAttributes.ReparsePoint) != 0 ? "link" : null;
    }
}
