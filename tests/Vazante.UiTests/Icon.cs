using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>
/// Gera o .ico, o splash e o kit de marca 2.0 (Cartografo Industrial) a partir do mesmo vetor do XAML:
/// --icon src\Vazante.App\vazante.ico   |   --brand pasta-do-kit
/// </summary>
static class Icon
{
    static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
    static Geometry Shape(string key) => (Geometry)Application.Current.Resources[key];
    static Typeface Heavy => new((FontFamily)Application.Current.Resources["Fonte"], FontStyles.Normal, FontWeights.ExtraBold, FontStretches.Normal);

    public static void Write(string path)
    {
        int[] sizes = [16, 24, 32, 48, 64, 128, 256];
        var images = sizes.Select(Mark).ToList();
        using (var file = new BinaryWriter(File.Create(path)))
        {
            file.Write((short)0);
            file.Write((short)1);
            file.Write((short)sizes.Length);
            var offset = 6 + 16 * sizes.Length;
            for (var i = 0; i < sizes.Length; i++)
            {
                file.Write((byte)(sizes[i] % 256));
                file.Write((byte)(sizes[i] % 256));
                file.Write((short)0);
                file.Write((short)1);
                file.Write((short)32);
                file.Write(images[i].Length);
                file.Write(offset);
                offset += images[i].Length;
            }
            foreach (var image in images) file.Write(image);
        }
        File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "splash.png"), Splash());
    }

    /// <summary>Ate 32 px: duas barras chanfradas. Acima disso: as tres barras em degrau de vazante.</summary>
    static byte[] Mark(int size) => Png(size, size, dc =>
    {
        var radius = Math.Max(1.0, size * 0.08);
        var border = size >= 32 ? new Pen(Brush("Borda"), Math.Max(1.0, size / 32.0)) : null;
        var inset = border is null ? 0 : border.Thickness / 2;
        dc.DrawRoundedRectangle(Brush("Painel"), border, new Rect(inset, inset, size - inset * 2, size - inset * 2), radius, radius);
        var small = size <= 32;
        dc.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
        dc.PushTransform(new MatrixTransform(0.76, 0, 0, 0.76, 3.84, 3.84));
        dc.DrawGeometry(Brush("Ambar"), null, Shape(small ? "LogoPequeno" : "Logo"));
    });

    static byte[] Splash() => Png(480, 280, dc =>
    {
        dc.DrawRectangle(Brush("Fundo"), new Pen(Brush("Borda"), 1), new Rect(0.5, 0.5, 479, 279));
        dc.PushTransform(new MatrixTransform(2.8, 0, 0, 2.8, 195.2, 54));
        dc.DrawGeometry(Brush("Ambar"), null, Shape("Logo"));
        dc.Pop();
        var name = Text("Vazante", 48, Brush("Texto"));
        dc.DrawText(name, new Point((480 - name.Width) / 2, 168));
    });

    static FormattedText Text(string text, double size, Brush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Heavy, size, brush, 1);

    static byte[] Png(int width, int height, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) draw(dc);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    // ---- kit de marca ----

    static string Hex(string key)
    {
        var c = ((SolidColorBrush)Brush(key)).Color;
        return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    public static void Brand(string folder)
    {
        var logo = Path.Combine(folder, "02_Logo-e-Logotipo");
        var icons = Path.Combine(folder, "05_Icones-e-Favicons");
        var word = PathGeometry.CreateFromGeometry(Text("Vazante", 40, Brushes.Black).BuildGeometry(new Point(0, 0)));
        var box = word.Bounds;
        var letters = word.ToString(CultureInfo.InvariantCulture);
        if (letters.StartsWith('F')) letters = letters[2..];
        const string bars = "M2,5 H30 L26,10.5 H2 Z M2,13.25 H22 L18,18.75 H2 Z M2,21.5 H14 L10,27 H2 Z";

        static string Symbol(string color, string at) =>
            $"""<g transform="{at}"><path fill="{color}" d="{bars}"/></g>""";
        string Word(string color, double x, double y) =>
            FormattableString.Invariant($"""<path transform="translate({x - box.X:0.##} {y - box.Y:0.##})" fill="{color}" fill-rule="nonzero" d="{letters}"/>""");
        void Svg(string path, double width, double height, string? background, string body)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var back = background is null ? "" : FormattableString.Invariant($"""<rect width="{width:0.##}" height="{height:0.##}" fill="{background}"/>""");
            File.WriteAllText(path, FormattableString.Invariant($"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {width:0.##} {height:0.##}" role="img" aria-label="Vazante">{back}{body}</svg>""") + "\n");
        }

        (string Folder, string? Back, string Mark, string Name)[] versions =
        [
            ("", null, Hex("Ambar"), Hex("Ambar")),
            ("Versoes/Fundo-Escuro", Hex("Fundo"), Hex("Ambar"), Hex("Texto")),
            ("Versoes/Fundo-Claro", "#F5F6F7", "#B83B08", "#0D1117"),
            ("Versoes/Monocromatico", null, "#000000", "#000000"),
        ];
        foreach (var v in versions)
        {
            var to = Path.Combine(logo, v.Folder);
            Svg(Path.Combine(to, "simbolo.svg"), 48, 48, v.Back, Symbol(v.Mark, "translate(8 8)"));
            var w = box.Width;
            Svg(Path.Combine(to, "logotipo-horizontal.svg"), 8 + 48 + 12 + w + 12, 56, v.Back,
                Symbol(v.Mark, "translate(8 7) scale(1.35)") + Word(v.Name, 68, (56 - box.Height) / 2));
            var side = Math.Max(w, 64) + 32;
            Svg(Path.Combine(to, "logotipo-vertical.svg"), side, 84 + box.Height + 16, v.Back,
                Symbol(v.Mark, FormattableString.Invariant($"translate({(side - 64) / 2:0.##} 10) scale(2)")) + Word(v.Name, (side - w) / 2, 84));
        }

        Directory.CreateDirectory(icons);
        Write(Path.Combine(icons, "vazante.ico"));
        File.Delete(Path.Combine(icons, "splash.png"));
        int[] sizes = [16, 24, 32, 48, 64, 128, 256];
        foreach (var size in sizes) File.WriteAllBytes(Path.Combine(icons, $"icone-{size}.png"), Mark(size));
        File.WriteAllBytes(Path.Combine(icons, "folha-de-conferencia.png"), Png(660, 280, dc =>
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 660, 280));
            double x = 12;
            foreach (var size in sizes)
            {
                var image = BitmapFrame.Create(new MemoryStream(Mark(size)));
                dc.DrawImage(image, new Rect(x, 12, size, size));
                x += size + 12;
            }
        }));
    }
}
