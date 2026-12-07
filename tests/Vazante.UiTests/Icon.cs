using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>
/// Gera o .ico, o splash e o kit de marca a partir do mesmo vetor do XAML:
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

    /// <summary>Ate 32 px: duas linhas grossas. Acima disso: as tres mares.</summary>
    static byte[] Mark(int size) => Png(size, size, dc =>
    {
        var radius = size * 0.2;
        dc.DrawRoundedRectangle(Brush("Painel"), null, new Rect(0, 0, size, size), radius, radius);
        var small = size <= 32;
        dc.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
        if (!small) dc.PushTransform(new MatrixTransform(0.82, 0, 0, 0.82, 2.9, 2.9));
        dc.DrawGeometry(null, Pen(Brush("Ambar"), small ? 5.5 : 4.2), Shape(small ? "LogoPequeno" : "Logo"));
    });

    static byte[] Splash() => Png(480, 280, dc =>
    {
        dc.DrawRectangle(Brush("Fundo"), null, new Rect(0, 0, 480, 280));
        dc.PushTransform(new MatrixTransform(3, 0, 0, 3, 192, 52));
        dc.DrawGeometry(null, Pen(Brush("Ambar"), 4.5), Shape("Logo"));
        dc.Pop();
        var name = Text("Vazante", 48, Brush("Ambar"));
        dc.DrawText(name, new Point((480 - name.Width) / 2, 172));
    });

    static Pen Pen(Brush brush, double width) => new(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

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
        var strokes = Shape("Logo").ToString(CultureInfo.InvariantCulture);
        string[] marks = ["M4 8q6-4 12 0t12 0", "M4 17q5-3 9 0t8 0", "M4 26q4-2.5 8 0"];

        string Symbol(string color, string at) =>
            $"""<g transform="{at}" fill="none" stroke="{color}" stroke-width="4.5" stroke-linecap="round"><path d="{marks[0]}"/><path d="{marks[1]}"/><path d="{marks[2]}"/></g>""";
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
            ("Versoes/Fundo-Claro", Hex("Texto"), Hex("Painel"), Hex("Painel")),
            ("Versoes/Monocromatico", null, "#000000", "#000000"),
        ];
        foreach (var v in versions)
        {
            var to = Path.Combine(logo, v.Folder);
            Svg(Path.Combine(to, "simbolo.svg"), 48, 48, v.Back, Symbol(v.Mark, "translate(8 7)"));
            var w = box.Width;
            Svg(Path.Combine(to, "logotipo-horizontal.svg"), 8 + 48 + 12 + w + 12, 56, v.Back,
                Symbol(v.Mark, "translate(8 7) scale(1.4)") + Word(v.Name, 68, (56 - box.Height) / 2));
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
