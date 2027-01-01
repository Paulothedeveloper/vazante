using System.Collections.Concurrent;

namespace Vazante.Core;

public enum CleanupCategory
{
    BrowsersAndSites,
    AppsAndSoftware,
    GamesAndGpu,
    SystemAndLogs,
    DevTools,
}

public enum CleanupRisk
{
    Safe,
    Review,
}

/// <param name="MinAge">So entra o que nao foi alterado ha pelo menos isso (ex.: %TEMP% em uso).</param>
public sealed record CacheDef(
    string Id,
    string Name,
    string Dir,
    TimeSpan MinAge = default,
    CleanupCategory Category = CleanupCategory.SystemAndLogs,
    CleanupRisk Risk = CleanupRisk.Safe,
    string? AppName = null);

/// <summary>Pasta (ou arquivo solto na raiz do cache) que a limpeza nao leva, e por que.</summary>
public sealed record CacheSkip(string Path, string Reason, int Files, long Bytes);

public sealed record CachePreview(CacheDef Def, IReadOnlyList<FileEntry> Files, long Bytes)
{
    public IReadOnlyList<CacheSkip> Skipped { get; init; } = [];
}

public static class Caches
{
    public const string GitRepo = "repositorio git";
    public const string InUse = "em uso";

    /// <summary>A lista devolvida e exatamente o que vai para a quarentena.</summary>
    public static Task<IReadOnlyList<CachePreview>> AnalyzeAsync(IEnumerable<CacheDef> defs, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<CachePreview>>(() => defs.Select(def => Scan(def, ct)).ToList(), ct);

    /// <summary>
    /// Move o que a previa mostrou, depois de conferir de novo: entre a previa e a confirmacao uma pasta pode ter virado
    /// repositorio ou entrado em uso. Nada que nao estava na previa e movido.
    /// </summary>
    public static async Task<OpResult> QuarantineAsync(Env env, IReadOnlyList<CachePreview> previews, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        IReadOnlyList<CachePreview> now;
        try { now = await AnalyzeAsync(previews.Select(p => p.Def), ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return new("", 0, 0, [], Cancelled: true); }
        var allowed = now.SelectMany(p => p.Files).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = previews.SelectMany(p => p.Files).Where(f => allowed.Contains(f.Path)).ToList();
        var result = await new Batches(env).QuarantineAsync(files, progress, ct).ConfigureAwait(false);
        return result with { Skipped = [.. now.SelectMany(p => p.Skipped).Select(s => new Skip(s.Path, s.Reason)), .. result.Skipped] };
    }

    sealed class Folder(string path, Folder? parent)
    {
        public string Path => path;
        /// <summary>.git e pasta no repositorio e arquivo no worktree ou submodulo.</summary>
        public volatile string? Reason;
        /// <summary>Tem arquivo em algum nivel: pasta vazia nao tem o que levar, nem precisa ser conferida.</summary>
        public bool HasFiles { get; private set; }

        public void MarkFiles()
        {
            for (var f = this; f is { HasFiles: false }; f = f.Up) f.HasFiles = true;
        }

        Folder? Up => parent;

        /// <summary>A pasta mais alta que barra esta (ou ela mesma).</summary>
        public Folder? Blocked => parent?.Blocked ?? (Reason is null ? null : this);
    }

    static CachePreview Scan(CacheDef def, CancellationToken ct)
    {
        var limit = DateTime.UtcNow - def.MinAge;
        var root = new Folder(def.Dir, null);
        var folders = new List<Folder>();
        var found = new List<(FileEntry File, Folder In)>();
        foreach (var (item, parent) in Meter.Walk(def.Dir, root, Enter, ct, link: Git))
        {
            Git(item, parent);
            if (item is not FileInfo f) continue;
            found.Add((Meter.Entry(f), parent));
            parent.MarkFiles();
        }

        // Arquivo aberto barra a pasta em que esta. Na raiz barra so ele: o %TEMP% sempre tem algo aberto.
        var loose = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var options = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) };
        Parallel.ForEach(folders, options, d =>
        {
            if (d.HasFiles && d.Blocked is null && Native.InUse(d.Path, isDirectory: true)) d.Reason = InUse;
        });
        Parallel.ForEach(found, options, x =>
        {
            if (x.In.Blocked is not null || !Native.InUse(x.File.Path, isDirectory: false)) return;
            if (x.In == root) loose[x.File.Path] = true;
            else x.In.Reason = InUse;
        });

        var files = new List<FileEntry>();
        var skips = new List<CacheSkip>();
        var blocked = new Dictionary<Folder, (int Files, long Bytes)>();
        foreach (var (file, folder) in found)
        {
            if (folder.Blocked is { } by)
            {
                var (n, bytes) = blocked.GetValueOrDefault(by);
                blocked[by] = (n + 1, bytes + file.Size);
            }
            else if (def.MinAge != default && file.ModifiedUtc > limit) continue;
            else if (loose.ContainsKey(file.Path)) skips.Add(new(file.Path, InUse, 1, file.Size));
            else files.Add(file);
        }
        skips.AddRange(blocked.Select(b => new CacheSkip(b.Key.Path, b.Key.Reason!, b.Value.Files, b.Value.Bytes)));
        return new(def, files, Meter.Total(files)) { Skipped = skips.OrderByDescending(s => s.Bytes).ToList() };

        static void Git(FileSystemInfo item, Folder parent)
        {
            if (item.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)) parent.Reason = GitRepo;
        }

        Folder Enter(DirectoryInfo d, Folder p)
        {
            var folder = new Folder(d.FullName, p);
            folders.Add(folder);
            return folder;
        }
    }
}
