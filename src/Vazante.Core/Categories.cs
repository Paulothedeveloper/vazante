namespace Vazante.Core;

public enum Category { System, Programs, Games, Videos, Images, Documents, Audio, Archives, Other }

/// <summary>
/// Primeiro por caminho (Sistema, Programas, Jogos), depois por extensao; o resto e Outros. "No topo" quer
/// dizer logo abaixo da pasta varrida: a Visao geral varre a raiz da unidade.
/// </summary>
public static class Categorize
{
    static readonly HashSet<string> SystemTop = new(["Windows", "Windows.old", "$Windows.~BT", "System Volume Information", "Recovery"], StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> ProgramsTop = new(["Program Files", "Program Files (x86)", "ProgramData"], StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> GamesAnywhere = new(["steamapps", "SteamLibrary", "Epic Games", "XboxGames", "Riot Games", "GOG Games"], StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> GamesTop = new(["Games", "Jogos"], StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> SystemFiles = new(["pagefile.sys", "hiberfil.sys", "swapfile.sys"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Categoria que uma pasta impoe ao conteudo, ou null (decide pela extensao).</summary>
    public static Category? Folder(string name, string? parent, bool top, Category? inherited)
    {
        if (inherited == Category.System) return inherited;
        // Jogo dentro de Program Files continua sendo jogo.
        if (GamesAnywhere.Contains(name) || (top && GamesTop.Contains(name))) return Category.Games;
        if (inherited is not null) return inherited;
        if (top && SystemTop.Contains(name)) return Category.System;
        if (top && ProgramsTop.Contains(name)) return Category.Programs;
        return name.Equals("Programs", StringComparison.OrdinalIgnoreCase) && "Local".Equals(parent, StringComparison.OrdinalIgnoreCase) ? Category.Programs : null;
    }

    public static Category File(string name, bool top)
    {
        if (top && SystemFiles.Contains(name)) return Category.System;
        return Organizer.ByExtension.GetValueOrDefault(Path.GetExtension(name)) switch
        {
            "Videos" => Category.Videos,
            "Imagens" => Category.Images,
            "Documentos" => Category.Documents,
            "Audio" => Category.Audio,
            "Compactados" => Category.Archives,
            _ => Category.Other,
        };
    }
}
