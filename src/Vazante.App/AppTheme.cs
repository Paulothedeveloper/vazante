using System.Windows;
using System.Windows.Media;

namespace Vazante.App;

/// <summary>Paletas Escuro (padrao) e Claro derivadas de Olive Garden Feast + Fiery Ocean (todos >= 4,5:1).</summary>
internal static class AppTheme
{
    public static bool IsLight { get; private set; }
    public static event Action? Changed;

    static readonly (string Key, string Dark, string Light)[] Palette =
    [
        ("Fundo",       "#1A2110", "#F6F2E4"),
        ("Painel",      "#283618", "#EAE3CD"),
        ("Realce",      "#3D4D22", "#DCD3B4"),
        ("Musgo",       "#606C38", "#B7C48B"),
        ("Borda",       "#4B5A2A", "#9AA86D"),
        ("Texto",       "#FEFAE0", "#1E2712"),
        ("Texto2",      "#C9CFAE", "#4A5433"),
        ("Ambar",       "#DDA15E", "#9A5212"),
        ("Cobre",       "#BC6C25", "#7E3B10"),
        ("Vermelho",    "#C1121F", "#B5121F"),
        ("SobrePerigo", "#FEFAE0", "#FEFAE0"),
        ("Tinta",       "#14190C", "#FEFAE0"),
        ("Salvia",      "#A3AD70", "#526030"),
        ("Areia",       "#EBCB9A", "#7D4814"),
        ("Folha",       "#D5DAB0", "#2E5E2E"),
        ("Capim",       "#89954F", "#4B6329"),
        ("Barro",       "#D08A45", "#91481B"),
    ];

    static readonly Dictionary<string, SolidColorBrush> DarkBrushes = Build(light: false);
    static readonly Dictionary<string, SolidColorBrush> LightBrushes = Build(light: true);

    static Dictionary<string, SolidColorBrush> Build(bool light)
    {
        var map = new Dictionary<string, SolidColorBrush>(Palette.Length);
        foreach (var (key, darkHex, lightHex) in Palette)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? lightHex : darkHex));
            brush.Freeze();
            map[key] = brush;
        }
        return map;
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
