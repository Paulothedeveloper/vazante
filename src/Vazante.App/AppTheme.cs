using System.Windows;
using System.Windows.Media;

namespace Vazante.App;

/// <summary>Temas oficiais do Vazante (todos verificados em sRGB >= 4,5:1 WCAG AA).</summary>
internal enum AppThemeId
{
    Dark,
    Light,
    Ocean,
    Paper,
    Slate,
}

/// <summary>Paletas do sistema Atlas de Mares e variacoes oficiais do software.</summary>
internal static class AppTheme
{
    public static AppThemeId Current { get; private set; } = AppThemeId.Dark;
    public static bool IsLight => Current is AppThemeId.Light or AppThemeId.Paper;
    public static event Action? Changed;

    public static readonly AppThemeId[] All = [AppThemeId.Dark, AppThemeId.Light, AppThemeId.Ocean, AppThemeId.Paper, AppThemeId.Slate];

    static readonly (string Key, string Dark, string Light)[] BasePalette =
    [
        ("Fundo",            "#121720", "#F1F3F7"),
        ("Painel",           "#1B222E", "#FFFFFF"),
        ("Realce",           "#272F3E", "#E3E8F1"),
        ("Musgo",            "#415970", "#D9E5EF"),
        ("Borda",            "#394456", "#BBC4D2"),
        ("BordaControle",    "#8594A9", "#556579"),
        ("Scrim",            "#A6000000", "#990D1420"),
        ("Texto",            "#F4F6FA", "#151D2A"),
        ("Texto2",           "#B9C4D3", "#465365"),
        ("Ambar",            "#FDA3BE", "#94234A"),
        ("Tinta",            "#24111A", "#FFFFFF"),
        ("Cobre",            "#7C4453", "#F0D0D5"),
        ("Vermelho",         "#B22139", "#A81935"),
        ("SobrePerigo",      "#FFFFFF", "#FFFFFF"),
        ("CorFoco",          "#FDA3BE", "#94234A"),
        ("CapacidadeTrilho", "#374559", "#CED7E5"),
        ("CapacidadeUso",    "#FDA3BE", "#94234A"),
        ("LivreFundo",       "#283449", "#E9EEF6"),
        ("LivreLinha",       "#647389", "#A0AEC1"),
        ("CatInkOnDark",     "#FFFFFF", "#101820"),
        ("CatInkOnLight",    "#101820", "#101820"),
        ("CatSystem",        "#384863", "#D2DBF0"),
        ("CatPrograms",      "#415970", "#D9E5EF"),
        ("CatGames",         "#614970", "#EBDDF2"),
        ("CatVideos",        "#9DC7D7", "#AAD6E4"),
        ("CatImages",        "#A8D8BE", "#BCE3C8"),
        ("CatDocuments",     "#D5BF94", "#F1D9A7"),
        ("CatAudio",         "#CBB5E4", "#E2CDF0"),
        ("CatArchives",      "#7C4453", "#F0D0D5"),
        ("CatOther",         "#404C53", "#D6DFE2"),
        ("CatSmall",         "#545568", "#DDE0EF"),
        ("CatUnread",        "#D6AA8F", "#F5D7C3"),
        ("RecGood",          "#93DEAC", "#18603B"),
        ("RecPartial",       "#F9D186", "#745000"),
        ("RecBad",           "#FF9BAA", "#A81935"),
    ];

    static readonly Dictionary<string, string> OceanOverrides = new()
    {
        ["Fundo"] = "#0D1821",
        ["Painel"] = "#142330",
        ["Realce"] = "#1E3345",
        ["Musgo"] = "#2C4C63",
        ["Borda"] = "#2D4559",
        ["BordaControle"] = "#7B97AD",
        ["Texto"] = "#EEF5FA",
        ["Texto2"] = "#AEC6D8",
        ["Ambar"] = "#7CD6E3",
        ["Tinta"] = "#0B1A22",
        ["CorFoco"] = "#7CD6E3",
        ["CapacidadeTrilho"] = "#263F52",
        ["CapacidadeUso"] = "#7CD6E3",
        ["LivreFundo"] = "#192C3D",
        ["LivreLinha"] = "#56758C",
    };

    static readonly Dictionary<string, string> PaperOverrides = new()
    {
        ["Fundo"] = "#F5F1E8",
        ["Painel"] = "#FFFDF8",
        ["Realce"] = "#E9E2D4",
        ["Musgo"] = "#D6E3DC",
        ["Borda"] = "#CFC5B4",
        ["BordaControle"] = "#6E655B",
        ["Texto"] = "#1C1917",
        ["Texto2"] = "#4E4842",
        ["Ambar"] = "#1F5C4B",
        ["Tinta"] = "#FFFFFF",
        ["CorFoco"] = "#1F5C4B",
        ["CapacidadeTrilho"] = "#D6CEC0",
        ["CapacidadeUso"] = "#1F5C4B",
        ["LivreFundo"] = "#EDE7DA",
        ["LivreLinha"] = "#9E9484",
        ["RecGood"] = "#155B37",
        ["RecPartial"] = "#6F4C00",
        ["RecBad"] = "#A61D33",
        ["Vermelho"] = "#A61D33",
    };

    static readonly Dictionary<string, string> SlateOverrides = new()
    {
        ["Fundo"] = "#141517",
        ["Painel"] = "#1D1F23",
        ["Realce"] = "#2A2D33",
        ["Musgo"] = "#3E434D",
        ["Borda"] = "#3A3E47",
        ["BordaControle"] = "#8C93A0",
        ["Texto"] = "#F4F5F7",
        ["Texto2"] = "#BCC2CC",
        ["Ambar"] = "#F0B954",
        ["Tinta"] = "#1E1505",
        ["CorFoco"] = "#F0B954",
        ["CapacidadeTrilho"] = "#353942",
        ["CapacidadeUso"] = "#F0B954",
        ["LivreFundo"] = "#24272D",
        ["LivreLinha"] = "#636975",
    };

    static readonly Dictionary<AppThemeId, Dictionary<string, Brush>> Themes = new()
    {
        [AppThemeId.Dark] = Build(light: false, null),
        [AppThemeId.Light] = Build(light: true, null),
        [AppThemeId.Ocean] = Build(light: false, OceanOverrides),
        [AppThemeId.Paper] = Build(light: true, PaperOverrides),
        [AppThemeId.Slate] = Build(light: false, SlateOverrides),
    };

    public static (string Bg, string Panel, string Accent) Swatch(AppThemeId id)
    {
        var map = Themes[id];
        return (Hex(map["Fundo"]), Hex(map["Painel"]), Hex(map["Ambar"]));
    }

    static string Hex(Brush b) => b is SolidColorBrush s ? s.Color.ToString() : "#000000";

    static Dictionary<string, Brush> Build(bool light, Dictionary<string, string>? overrides)
    {
        var map = new Dictionary<string, Brush>(BasePalette.Length + 1);
        foreach (var (key, darkHex, lightHex) in BasePalette)
        {
            var hex = overrides is not null && overrides.TryGetValue(key, out var custom) ? custom : (light ? lightHex : darkHex);
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            map[key] = brush;
        }
        var lineHex = overrides is not null && overrides.TryGetValue("LivreLinha", out var lh) ? lh : (light ? "#A0AEC1" : "#647389");
        map["HachuraLivre"] = BuildWaterlines(lineHex);
        return map;
    }

    /// <summary>Linhas horizontais esparsas de 1 DIP em passo de 8 DIP (marcas deixadas pela agua no bloco Livre).</summary>
    static DrawingBrush BuildWaterlines(string strokeHex)
    {
        var pen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(strokeHex)), 1);
        pen.Freeze();
        var line = new LineGeometry(new Point(0, 4), new Point(8, 4));
        line.Freeze();
        var drawing = new GeometryDrawing(null, pen, line);
        drawing.Freeze();
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 8, 8),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 8, 8),
            ViewboxUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        return brush;
    }

    public static void Apply(bool light, bool notify = true) =>
        Apply(light ? AppThemeId.Light : AppThemeId.Dark, notify);

    public static void Apply(AppThemeId id, bool notify = true)
    {
        Current = id;
        var resources = Application.Current?.Resources;
        if (resources is not null)
        {
            var source = Themes[id];
            foreach (var (key, brush) in source) resources[key] = brush;
        }
        if (notify) Changed?.Invoke();
    }

    public static AppThemeId Parse(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "light" => AppThemeId.Light,
        "ocean" => AppThemeId.Ocean,
        "paper" => AppThemeId.Paper,
        "slate" => AppThemeId.Slate,
        _ => AppThemeId.Dark,
    };

    public static string Serialize(AppThemeId id) => id switch
    {
        AppThemeId.Light => "light",
        AppThemeId.Ocean => "ocean",
        AppThemeId.Paper => "paper",
        AppThemeId.Slate => "slate",
        _ => "dark",
    };
}
