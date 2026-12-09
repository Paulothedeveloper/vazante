using System.Windows;
using System.Windows.Media;

namespace Vazante.App;

/// <summary>Paletas Escuro (padrao) e Claro do sistema Atlas de Mares (todos os pares verificados em sRGB >= 4,5:1).</summary>
internal static class AppTheme
{
    public static bool IsLight { get; private set; }
    public static event Action? Changed;

    static readonly (string Key, string Dark, string Light)[] Palette =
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

    static readonly Dictionary<string, Brush> DarkBrushes = Build(light: false);
    static readonly Dictionary<string, Brush> LightBrushes = Build(light: true);

    static Dictionary<string, Brush> Build(bool light)
    {
        var map = new Dictionary<string, Brush>(Palette.Length + 1);
        foreach (var (key, darkHex, lightHex) in Palette)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? lightHex : darkHex));
            brush.Freeze();
            map[key] = brush;
        }
        map["HachuraLivre"] = BuildWaterlines(light ? "#A0AEC1" : "#647389");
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

    public static void Apply(bool light, bool notify = true)
    {
        IsLight = light;
        var resources = Application.Current?.Resources;
        if (resources is not null)
        {
            var source = light ? LightBrushes : DarkBrushes;
            foreach (var (key, brush) in source) resources[key] = brush;
        }
        if (notify) Changed?.Invoke();
    }
}
