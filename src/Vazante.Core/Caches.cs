namespace Vazante.Core;

/// <param name="MinAge">So entra o que nao foi alterado ha pelo menos isso (ex.: %TEMP% em uso).</param>
public sealed record CacheDef(string Id, string Name, string Dir, TimeSpan MinAge = default);

public sealed record CachePreview(CacheDef Def, IReadOnlyList<FileEntry> Files, long Bytes);

public static class Caches
{
    /// <summary>A lista devolvida e exatamente o que vai para a quarentena.</summary>
    public static Task<IReadOnlyList<CachePreview>> AnalyzeAsync(IEnumerable<CacheDef> defs, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<CachePreview>>(() => defs.Select(def =>
        {
            var limit = DateTime.UtcNow - def.MinAge;
            var files = Meter.Files(def.Dir, ct).Where(f => def.MinAge == default || f.ModifiedUtc <= limit).ToList();
            return new CachePreview(def, files, Meter.Total(files));
        }).ToList(), ct);
}
