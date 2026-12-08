using System.Text.Json;

namespace Vazante.Core;

/// <param name="Zones">Pastas da tarefa externa de organizacao.</param>
/// <param name="Forbidden">AppData, sistema, dados do app.</param>
public sealed record OrganizeRules(IReadOnlyList<string> Zones, IReadOnlyList<string> Forbidden);

/// <param name="Category">Categoria; o nome da subpasta sai de Organizer.FolderName na hora de mover.</param>
public sealed record PlannedMove(string From, string Category, long Size);

public static class Organizer
{
    internal static readonly Dictionary<string, string> ByExtension = new (string Name, string Extensions)[]
    {
        ("Imagens", "jpg jpeg png gif bmp webp heic tif tiff svg raw"),
        ("Videos", "mp4 mkv mov avi wmv webm m4v"),
        ("Audio", "mp3 wav flac m4a aac ogg wma"),
        ("Documentos", "pdf doc docx xls xlsx ppt pptx txt md csv odt ods odp rtf epub"),
        ("Compactados", "zip rar 7z tar gz"),
        ("Instaladores", "exe msi msix appx iso"),
    }.SelectMany(c => c.Extensions.Split(' ').Select(e => (Ext: "." + e, c.Name)))
     .ToDictionary(x => x.Ext, x => x.Name, StringComparer.OrdinalIgnoreCase);

    static readonly string[] Languages = ["pt-BR", "en", "es", "fr", "de"];

    // Categoria do plano (o nome antigo, sem acento) -> nome da pasta em cada idioma, na ordem de Languages.
    static readonly Dictionary<string, string[]> Folders = new()
    {
        ["Imagens"] = ["Imagens", "Images", "Imágenes", "Images", "Bilder"],
        ["Videos"] = ["Vídeos", "Videos", "Vídeos", "Vidéos", "Videos"],
        ["Audio"] = ["Áudio", "Audio", "Audio", "Audio", "Audio"],
        ["Documentos"] = ["Documentos", "Documents", "Documentos", "Documents", "Dokumente"],
        ["Compactados"] = ["Compactados", "Archives", "Comprimidos", "Archives", "Archive"],
        ["Instaladores"] = ["Instaladores", "Installers", "Instaladores", "Programmes d’installation", "Installationsdateien"],
    };

    /// <summary>
    /// A pasta da categoria que ja existir (a do idioma atual, depois pt-BR, en, es, fr, de e o nome antigo);
    /// senao, o nome no idioma atual. Link, oculta ou de sistema nao conta como existente.
    /// </summary>
    internal static string FolderName(string root, string category, string language)
    {
        if (!Folders.TryGetValue(category, out var names)) return category;
        var current = names[Math.Max(0, Array.IndexOf(Languages, language))];
        return names.Prepend(current).Append(category).FirstOrDefault(name =>
        {
            var path = Path.Combine(root, name);
            return Directory.Exists(path) && (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0;
        }) ?? current;
    }

    /// <summary>Motivo do bloqueio, ou null se a pasta pode ser organizada.</summary>
    public static string? Blocked(Env env, OrganizeRules rules, string folder, bool mustExist = true)
    {
        var full = PathUtil.Normalize(folder);
        var root = PathUtil.Normalize(env.VolumeRootOf(full));
        if (Path.GetDirectoryName(full) is null || full.Equals(root, StringComparison.OrdinalIgnoreCase)) return "raiz de volume";
        if (mustExist && !Directory.Exists(full)) return "nao encontrado";
        if (PathUtil.HasLink(full, root)) return "link";
        foreach (var path in new[] { full, Real(full) })
        {
            if (path.Split('\\', '/').Contains(Env.QuarantineName, StringComparer.OrdinalIgnoreCase)) return "quarentena";
            if (rules.Zones.Any(z => PathUtil.IsInside(path, z) || PathUtil.IsInside(path, Real(z)))) return "zona da tarefa";
            if (rules.Forbidden.Append(env.DataDir).Any(f => PathUtil.IsInside(path, f) || PathUtil.IsInside(path, Real(f)))) return "pasta protegida";
        }
        for (var p = full; p is not null && !p.Equals(root, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(p) is not null; p = Path.GetDirectoryName(p))
            if (Directory.Exists(p) && (File.GetAttributes(p) & (FileAttributes.Hidden | FileAttributes.System)) != 0) return "pasta oculta ou de sistema";
        return null;
    }

    static string Real(string path) => Directory.Exists(path) ? Native.FinalPath(path) : path;

    /// <summary>So arquivos soltos da pasta; nunca entra em subpastas. Extensao desconhecida fica onde esta.</summary>
    public static IReadOnlyList<PlannedMove> Plan(Env env, OrganizeRules rules, string folder)
    {
        if (Blocked(env, rules, folder) is { } reason) throw new InvalidOperationException(reason);
        const FileAttributes skip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint;
        return new DirectoryInfo(folder).EnumerateFiles()
            .Where(f => (f.Attributes & skip) == 0 && ByExtension.ContainsKey(f.Extension))
            .Select(f => new PlannedMove(f.FullName, ByExtension[f.Extension], f.Length))
            .OrderBy(m => m.From, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Le (somente leitura) inputs[].path, drive_root e destinations. Se nao der, usa a lista fixa.</summary>
    public static IReadOnlyList<string> LoadZones(string? configPath, IReadOnlyList<string> fallback)
    {
        if (configPath is null) return fallback;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
            var zones = new List<string>();
            var json = doc.RootElement;
            if (json.TryGetProperty("inputs", out var inputs))
                foreach (var input in inputs.EnumerateArray()) Collect(input.GetProperty("path"), zones);
            if (json.TryGetProperty("drive_root", out var drive)) Collect(drive, zones);
            if (json.TryGetProperty("destinations", out var destinations)) Collect(destinations, zones);
            return zones.Count > 0 ? zones : fallback;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return fallback;
        }
    }

    static void Collect(JsonElement e, List<string> zones)
    {
        if (e.ValueKind == JsonValueKind.String && Path.IsPathFullyQualified(e.GetString()!)) zones.Add(e.GetString()!);
        else if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) Collect(p.Value, zones);
        else if (e.ValueKind == JsonValueKind.Array) foreach (var i in e.EnumerateArray()) Collect(i, zones);
    }
}
