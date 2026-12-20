using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Vazante.Core;

namespace Vazante.App;

/// <summary>
/// Icones vetoriais congelados para listas de pastas e arquivos:
/// pastas recebem icone de pasta nitido; arquivos recebem selo com a extensao na paleta Atlas de Mares.
/// </summary>
internal static class FileIcons
{
    public const double FolderWidth = 24;
    public const double BadgeWidth = 50;

    static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.Ordinal);
    static AppThemeId cachedTheme = (AppThemeId)(-1);

    static readonly HashSet<string> TempExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".temp", ".dmp", ".mdmp", ".hdmp", ".log", ".etl", ".chk", ".cache", ".crdownload", ".part", ".partial", ".old",
    };

    static readonly HashSet<string> ProgramAndCodeExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".msi", ".msix", ".appx", ".sys", ".drv", ".bat", ".cmd", ".ps1",
        ".cs", ".csproj", ".sln", ".ts", ".tsx", ".js", ".jsx", ".py", ".rs", ".go", ".java",
        ".c", ".cpp", ".h", ".json", ".yaml", ".yml", ".xml", ".sql", ".db", ".sqlite",
        ".vhdx", ".vhd", ".vmdk", ".iso", ".img", ".wim", ".qcow2",
    };

    static void SyncTheme()
    {
        if (cachedTheme == AppTheme.Current) return;
        Cache.Clear();
        cachedTheme = AppTheme.Current;
    }

    /// <summary>Icone vetorial de HD / unidade de disco para navegacao estilo Este Computador.</summary>
    public static ImageSource Drive()
    {
        SyncTheme();
        const string key = "drive:std";
        if (Cache.TryGetValue(key, out var cached)) return cached;

        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, FolderWidth, 22));
            var bodyFill = Ui.Brush("Realce");
            var stroke = new Pen(Ui.Brush("BordaControle"), 1.3);
            stroke.Freeze();
            dc.DrawRoundedRectangle(bodyFill, stroke, new Rect(2, 4, 20, 14), 3, 3);
            dc.DrawLine(stroke, new Point(2, 13), new Point(22, 13));
            dc.DrawRoundedRectangle(Ui.Brush("Ambar"), null, new Rect(16.5, 14.8, 3, 1.8), 0.8, 0.8);
            dc.DrawRoundedRectangle(Ui.Brush("Texto2"), null, new Rect(5, 15, 7, 1.4), 0.7, 0.7);
        }
        var img = new DrawingImage(group);
        img.Freeze();
        Cache[key] = img;
        return img;
    }

    /// <summary>Icone vetorial de pasta (24x22 em listas de pastas, ou 50x22 alinhado com selos em listas mistas).</summary>
    public static ImageSource Folder(bool wideSlot = false)
    {
        SyncTheme();
        var key = wideSlot ? "folder:wide" : "folder:std";
        if (Cache.TryGetValue(key, out var cached)) return cached;

        var width = wideSlot ? BadgeWidth : FolderWidth;
        var ox = (width - 24) / 2.0;
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            // Mantem o retangulo exato de 24x22 (ou 50x22) para o DrawingImage nao deformar no Image.
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, 22));
            var fill = AppTheme.IsLight ? Ui.Brush("CatDocuments") : Ui.Brush("CatDocuments");
            var stroke = new Pen(AppTheme.IsLight ? Ui.Brush("RecPartial") : Ui.Brush("CatInkOnLight"), 1.2)
            {
                LineJoin = PenLineJoin.Round,
            };
            stroke.Freeze();

            var body = Geometry.Parse(FormattableString.Invariant($"M {ox + 2:0.#},5.5 C {ox + 2:0.#},4.1 {ox + 3.1:0.#},3 {ox + 4.5:0.#},3 H {ox + 9.2:0.#} L {ox + 11.2:0.#},5.4 H {ox + 19.5:0.#} C {ox + 20.9:0.#},5.4 {ox + 22:0.#},6.5 {ox + 22:0.#},7.9 V 17 C {ox + 22:0.#},18.4 {ox + 20.9:0.#},19.5 {ox + 19.5:0.#},19.5 H {ox + 4.5:0.#} C {ox + 3.1:0.#},19.5 {ox + 2:0.#},18.4 {ox + 2:0.#},17 Z"));
            body.Freeze();
            dc.DrawGeometry(fill, stroke, body);

            var creasePen = new Pen(AppTheme.IsLight ? Ui.Brush("RecPartial") : Ui.Brush("CatInkOnLight"), 1.0)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            };
            creasePen.Freeze();
            dc.DrawLine(creasePen, new Point(ox + 2.5, 8.2), new Point(ox + 21.5, 8.2));
        }
        group.Freeze();
        var img = new DrawingImage(group);
        img.Freeze();
        return Cache[key] = img;
    }

    /// <summary>Icone vetorial discreto para a linha sintetica "Arquivos soltos desta pasta".</summary>
    public static ImageSource LooseFiles()
    {
        SyncTheme();
        const string key = "loose:std";
        if (Cache.TryGetValue(key, out var cached)) return cached;

        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, FolderWidth, 22));
            var pen = new Pen(Ui.Brush("Texto2"), 1.3) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            var doc = Geometry.Parse("M 6,3 H 14.5 L 18.5,7 V 19 H 6 Z M 14.5,3 V 7 H 18.5");
            doc.Freeze();
            dc.DrawGeometry(Ui.Brush("Realce"), pen, doc);
        }
        group.Freeze();
        var img = new DrawingImage(group);
        img.Freeze();
        return Cache[key] = img;
    }

    /// <summary>Icone vetorial quadrado 24x24 para cada area/acao no historico de Atividade.</summary>
    public static ImageSource ForActivity(string area, string action)
    {
        SyncTheme();
        var iconKey = area switch
        {
            "lixeira" => "Icon.recycle",
            "programas" => "Icon.programs",
            "recuperacao" => "Icon.recovery",
            "desempenho" => "Icon.performance",
            "lote" when action is "organizar" or "desfazer" => "Icon.organize",
            "lote" => "Icon.cleanup",
            _ => "Icon.storage",
        };
        var colorKey = area switch
        {
            "lixeira" => "CatArchives",
            "programas" => "CatPrograms",
            "recuperacao" => "RecGood",
            "desempenho" => "CatVideos",
            "lote" when action is "organizar" or "desfazer" => "CatDocuments",
            "lote" => "Ambar",
            _ => "Texto",
        };
        var key = "act:" + iconKey + ":" + colorKey;
        if (Cache.TryGetValue(key, out var cached)) return cached;

        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 24, 24));
            var border = new Pen(Ui.Brush("Borda"), 1);
            border.Freeze();
            dc.DrawRoundedRectangle(Ui.Brush("Realce"), border, new Rect(1, 1, 22, 22), 6, 6);

            if (Application.Current.Resources[iconKey] is Geometry geo)
            {
                var strokeBrush = colorKey is "CatArchives" or "CatPrograms" && !AppTheme.IsLight ? Ui.Brush("Texto") : Ui.Brush(colorKey);
                var pen = new Pen(strokeBrush, 1.55)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round,
                };
                pen.Freeze();
                dc.PushTransform(new TranslateTransform(4, 4));
                dc.PushTransform(new ScaleTransform(0.8, 0.8));
                dc.DrawGeometry(null, pen, geo);
                dc.Pop();
                dc.Pop();
            }
        }
        group.Freeze();
        var img = new DrawingImage(group);
        img.Freeze();
        return Cache[key] = img;
    }

    /// <summary>Selo vetorial 50x22 com a extensao do arquivo (ex.: MP4, PDF, EXE, VHDX, DMP).</summary>
    public static ImageSource ForFile(string pathOrName) => ForExtension(Path.GetExtension(pathOrName));

    /// <summary>Selo vetorial 50x22 a partir de uma extensao (null = demais tipos, "" = sem extensao).</summary>
    public static ImageSource ForExtension(string? rawExt)
    {
        SyncTheme();
        string label;
        string normalized;
        if (rawExt is null)
        {
            label = "···";
            normalized = "*";
        }
        else
        {
            var clean = rawExt.Trim().TrimStart('.');
            if (clean.Length == 0)
            {
                label = "FILE";
                normalized = "";
            }
            else
            {
                normalized = "." + clean.ToLowerInvariant();
                label = clean.ToUpperInvariant();
                if (label.Length > 5) label = label[..4] + ".";
            }
        }

        var key = "ext:" + normalized + "|" + label;
        if (Cache.TryGetValue(key, out var cached)) return cached;

        var (bg, border, fg) = BadgePalette(normalized);
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, BadgeWidth, 22));
            var pen = new Pen(border, 1);
            pen.Freeze();
            dc.DrawRoundedRectangle(bg, pen, new Rect(0.5, 1, BadgeWidth - 1, 20), 5, 5);

            var fontSize = label.Length switch
            {
                <= 3 => 11.5,
                4 => 10.5,
                _ => 9.5,
            };
            var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(Ui.Mono, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), fontSize, fg, 1);
            dc.DrawText(ft, new Point((BadgeWidth - ft.Width) / 2.0, (22 - ft.Height) / 2.0));
        }
        group.Freeze();
        var img = new DrawingImage(group);
        img.Freeze();
        return Cache[key] = img;
    }

    static (Brush Bg, Brush Border, Brush Fg) BadgePalette(string ext)
    {
        if (TempExts.Contains(ext))
            return (Ui.Brush("Realce"), Ui.Brush("RecGood"), Ui.Brush("RecGood"));

        return Categorize.File("a" + ext, top: false) switch
        {
            Category.Videos => (Ui.Brush("CatVideos"), Ui.Brush("CatVideos"), Ui.Brush("CatInkOnLight")),
            Category.Images => (Ui.Brush("CatImages"), Ui.Brush("CatImages"), Ui.Brush("CatInkOnLight")),
            Category.Documents => (Ui.Brush("CatDocuments"), Ui.Brush("CatDocuments"), Ui.Brush("CatInkOnLight")),
            Category.Audio => (Ui.Brush("CatAudio"), Ui.Brush("CatAudio"), Ui.Brush("CatInkOnLight")),
            Category.Archives => (Ui.Brush("CatArchives"), Ui.Brush("CatArchives"), Ui.Brush("CatInkOnDark")),
            _ when ProgramAndCodeExts.Contains(ext) => (Ui.Brush("CatPrograms"), Ui.Brush("CatPrograms"), Ui.Brush("CatInkOnDark")),
            _ => (Ui.Brush("Realce"), Ui.Brush("BordaControle"), Ui.Brush("Texto")),
        };
    }
}
