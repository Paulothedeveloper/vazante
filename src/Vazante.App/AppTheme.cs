using System.Windows;
using System.Windows.Media;

namespace Vazante.App;

/// <summary>Temas oficiais do Vazante 4.0 (todos verificados em sRGB >= 4,5:1 WCAG AA).</summary>
internal enum AppThemeId
{
    Dark,
    Light,
    Ocean,
    Paper,
    Slate,
}

/// <summary>Paletas oficiais Vazante 4.0 (Obsidiana Cobalto + Claro Tecnico + 3 variacoes).</summary>
internal static class AppTheme
{
    public static AppThemeId Current { get; private set; } = AppThemeId.Dark;
    public static bool IsLight => Current is AppThemeId.Light or AppThemeId.Paper;
    public static event Action? Changed;

    public static readonly AppThemeId[] All = [AppThemeId.Dark, AppThemeId.Light, AppThemeId.Ocean, AppThemeId.Paper, AppThemeId.Slate];

    static readonly (string Key, string Dark, string Light)[] BasePalette =
    [
        ("Fundo",            "#0D131C", "#EFF3F8"),
        ("Painel",           "#151E2B", "#FFFFFF"),
        ("Realce",           "#1F2C3E", "#E0E8F2"),
        ("Musgo",            "#2C4966", "#D6E4F2"),
        ("Borda",            "#2B3B50", "#BCC9D8"),
        ("BordaControle",    "#7890AC", "#51657B"),
        ("Scrim",            "#A6000000", "#990D1420"),
        ("Texto",            "#F1F5FA", "#101926"),
        ("Texto2",           "#AFC0D4", "#435468"),
        ("Ambar",            "#56D4EC", "#0B5EA8"),
        ("Tinta",            "#081B24", "#FFFFFF"),
        ("Cobre",            "#3C5E7A", "#D3E3F4"),
        ("Vermelho",         "#B8203A", "#A81935"),
        ("SobrePerigo",      "#FFFFFF", "#FFFFFF"),
        ("CorFoco",          "#56D4EC", "#0B5EA8"),
        ("CapacidadeTrilho", "#2A3A4F", "#CBD6E4"),
        ("CapacidadeUso",    "#56D4EC", "#0B5EA8"),
        ("LivreFundo",       "#1C293B", "#E6EEF7"),
        ("LivreLinha",       "#536882", "#97A9BD"),
        ("CatInkOnDark",     "#FFFFFF", "#101820"),
        ("CatInkOnLight",    "#101820", "#101820"),
        ("CatSystem",        "#324866", "#CEDCF0"),
        ("CatPrograms",      "#3B5B78", "#D6E6F2"),
        ("CatGames",         "#594B78", "#E6DDF5"),
        ("CatVideos",        "#8AC7DC", "#A6D6E8"),
        ("CatImages",        "#98D9B8", "#B6E3CB"),
        ("CatDocuments",     "#D9C192", "#F1D9A7"),
        ("CatAudio",         "#C3B2E6", "#E0CDF2"),
        ("CatArchives",      "#7A485C", "#EED2DC"),
        ("CatOther",         "#3E4D57", "#D5DFE4"),
        ("CatSmall",         "#4E556B", "#DCE0EF"),
        ("CatUnread",        "#D6AA8F", "#F5D7C3"),
        ("RecGood",          "#6CE5A8", "#14603A"),
        ("RecPartial",       "#F9D186", "#745000"),
        ("RecBad",           "#FF96A4", "#A81935"),
    ];

    static readonly Dictionary<string, string> OceanOverrides = new()
    {
        ["Fundo"] = "#0B191C",
        ["Painel"] = "#122429",
        ["Realce"] = "#1C353C",
        ["Musgo"] = "#26525A",
        ["Borda"] = "#2B4A52",
        ["BordaControle"] = "#779CA6",
        ["Texto"] = "#EDF7F8",
        ["Texto2"] = "#A8C6CC",
        ["Ambar"] = "#4CE0B3",
        ["Tinta"] = "#071E17",
        ["CorFoco"] = "#4CE0B3",
        ["CapacidadeTrilho"] = "#234048",
        ["CapacidadeUso"] = "#4CE0B3",
        ["LivreFundo"] = "#162C32",
        ["LivreLinha"] = "#4F747D",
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
        var lineHex = overrides is not null && overrides.TryGetValue("LivreLinha", out var lh) ? lh : (light ? "#97A9BD" : "#536882");
        map["HachuraLivre"] = BuildWaterlines(lineHex);
        return map;
    }

    /// <summary>Linhas horizontais esparsas de 1 DIP em passo de 8 DIP (marcas de nivel no bloco Livre).</summary>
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
