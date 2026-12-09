using System.Windows;
using System.Windows.Media;

namespace Vazante.App;

/// <summary>Paletas Escuro (padrao) e Claro do sistema Cartografo Industrial (todos >= 4,8:1).</summary>
internal static class AppTheme
{
    public static bool IsLight { get; private set; }
    public static event Action? Changed;

    static readonly (string Key, string Dark, string Light)[] Palette =
    [
        ("Fundo",        "#0F1114", "#F5F6F7"),
        ("Painel",       "#171A1F", "#EAECEF"),
        ("Realce",       "#232830", "#DCE0E5"),
        ("Musgo",        "#2E3540", "#C7D0DC"),
        ("Borda",        "#3A424F", "#B4BDC9"),
        ("Texto",        "#F4F6F8", "#0D1117"),
        ("Texto2",       "#A9B3C1", "#424B57"),
        ("Ambar",        "#FF6B1A", "#B83B08"),
        ("Cobre",        "#D98A6C", "#9A3412"),
        ("Vermelho",     "#D91E2A", "#B91C1C"),
        ("SobrePerigo",  "#FFFFFF", "#FFFFFF"),
        ("Tinta",        "#0B0D10", "#FFFFFF"),
        ("Scrim",        "#DC050608", "#A60D1117"),
        ("CatVideos",    "#FF7A2F", "#B83B08"),
        ("CatGames",     "#58A6FF", "#1D4ED8"),
        ("CatPrograms",  "#E5E7EB", "#1E293B"),
        ("CatSystem",    "#9CA3AF", "#475569"),
        ("CatImages",    "#F2C94C", "#854D0E"),
        ("CatAudio",     "#5EC2A6", "#0F766E"),
        ("CatDocuments", "#C4CEDB", "#334155"),
        ("CatArchives",  "#D98A6C", "#9A3412"),
        ("CatOther",     "#323842", "#CFD6DF"),
        ("CatSmall",     "#232830", "#DCE2EA"),
        ("CatUnread",    "#1B1F26", "#E7EBF0"),
        ("RecGood",      "#4ADE80", "#15633A"),
        ("RecPartial",   "#F2C94C", "#9A4A08"),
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
        map["HachuraLivre"] = BuildHatch(light ? "#7094A0B0" : "#663A424F");
        return map;
    }

    static DrawingBrush BuildHatch(string strokeHex)
    {
        var pen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(strokeHex)), 1);
        pen.Freeze();
        var group = new GeometryGroup();
        group.Children.Add(new LineGeometry(new Point(0, 10), new Point(10, 0)));
        group.Children.Add(new LineGeometry(new Point(-2, 2), new Point(2, -2)));
        group.Children.Add(new LineGeometry(new Point(8, 12), new Point(12, 8)));
        group.Freeze();
        var drawing = new GeometryDrawing(null, pen, group);
        drawing.Freeze();
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 10, 10),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 10, 10),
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
