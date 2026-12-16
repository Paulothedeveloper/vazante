using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>
/// Gera o .ico, o splash e o kit de marca 4.0 (Array de Discos — pilha de 3 HDs) a partir dos vetores:
/// --icon src\Vazante.App\vazante.ico   |   --brand pasta-do-kit
/// </summary>
static class Icon
{
    static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
    static Typeface Heavy => new((FontFamily)Application.Current.Resources["Fonte"], FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    static readonly Brush ChassisFill = Frozen("#0D1724");
    static readonly Brush ChassisBorder = Frozen("#2D4A6B");
    static readonly Brush DriveBody = Frozen("#EAF2FA");
    static readonly Brush DriveBodyMid = Frozen("#D4E4F2");
    static readonly Brush DriveBodyLow = Frozen("#BBD2E8");
    static readonly Brush SlotCut = Frozen("#0D1724");
    static readonly Brush LedCyan = Frozen("#56D4EC");
    static readonly Brush LedMint = Frozen("#4CE0B3");

    static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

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

    /// <summary>Array de Discos 4.0: chassi escuro cobalto (legivel em taskbar clara e escura) com 3 HDs empilhados e LEDs ativos.</summary>
    static void DrawDriveStackBadge(DrawingContext dc, bool small)
    {
        var rim = new Pen(ChassisBorder, small ? 1.5 : 1.1);
        rim.Freeze();
        dc.DrawRoundedRectangle(ChassisFill, rim, new Rect(1.5, 1.5, 29, 29), 6.5, 6.5);

        if (small)
        {
            // Versao 16/24px: 3 barras nitidas de HD com LED colorido para leitura instantanea na barra de tarefas
            (double y, Brush body, double slotW, Brush led)[] bays =
            [
                (5.5, DriveBody, 9.5, LedCyan),
                (13.25, DriveBodyMid, 11.0, LedCyan),
                (21.0, DriveBodyLow, 7.5, LedMint),
            ];
            foreach (var (y, body, slotW, led) in bays)
            {
                dc.DrawRoundedRectangle(body, null, new Rect(5, y, 22, 5.5), 1.5, 1.5);
                dc.DrawRoundedRectangle(SlotCut, null, new Rect(7, y + 1.9, slotW, 1.7), 0.8, 0.8);
                dc.DrawEllipse(led, null, new Point(23.5, y + 2.75), 1.35, 1.35);
            }
            return;
        }

        // Versao >= 32px: 3 HDs empilhados com chanfro sutil, barra de capacidade graduada e LEDs de atividade
        (double y, Brush body, double slotW, Brush led)[] fullBays =
        [
            (5.4, DriveBody, 10.5, LedCyan),
            (13.1, DriveBodyMid, 12.2, LedCyan),
            (20.8, DriveBodyLow, 7.8, LedMint),
        ];
        foreach (var (y, body, slotW, led) in fullBays)
        {
            dc.DrawRoundedRectangle(body, null, new Rect(5.0, y, 22.0, 5.8), 1.7, 1.7);
            dc.DrawRoundedRectangle(SlotCut, null, new Rect(7.2, y + 2.0, slotW, 1.8), 0.9, 0.9);
            dc.DrawEllipse(SlotCut, null, new Point(23.6, y + 2.9), 1.7, 1.7);
            dc.DrawEllipse(led, null, new Point(23.6, y + 2.9), 1.15, 1.15);
        }
    }

    static byte[] Mark(int size) => Png(size, size, dc =>
    {
        dc.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
        DrawDriveStackBadge(dc, size <= 24);
    });

    static byte[] Splash() => Png(480, 280, dc =>
    {
        dc.DrawRectangle(Brush("Fundo"), new Pen(Brush("Borda"), 1), new Rect(0.5, 0.5, 479, 279));
        var name = Text("Vazante", 44, Brush("Texto"));
        var symbolSize = 68.0;
        var gap = 18.0;
        var totalW = symbolSize + gap + name.Width;
        var startX = (480 - totalW) / 2;
        dc.PushTransform(new MatrixTransform(symbolSize / 32.0, 0, 0, symbolSize / 32.0, startX, (280 - symbolSize) / 2));
        DrawDriveStackBadge(dc, small: false);
        dc.Pop();
        dc.DrawText(name, new Point(startX + symbolSize + gap, (280 - name.Height) / 2));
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

    // ---- kit de marca 4.0 (Array de Discos) ----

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

        const string markPath =
            "M5,3 H27 A2,2 0 0 1 29,5 V8 A2,2 0 0 1 27,10 H5 A2,2 0 0 1 3,8 V5 A2,2 0 0 1 5,3 Z " +
            "M6,5.5 H18 V7.5 H6 Z M23.25,6.5 A1.25,1.25 0 1 0 25.75,6.5 A1.25,1.25 0 1 0 23.25,6.5 Z " +
            "M5,12.5 H27 A2,2 0 0 1 29,14.5 V17.5 A2,2 0 0 1 27,19.5 H5 A2,2 0 0 1 3,17.5 V14.5 A2,2 0 0 1 5,12.5 Z " +
            "M6,15 H20 V17 H6 Z M23.25,16 A1.25,1.25 0 1 0 25.75,16 A1.25,1.25 0 1 0 23.25,16 Z " +
            "M5,22 H27 A2,2 0 0 1 29,24 V27 A2,2 0 0 1 27,29 H5 A2,2 0 0 1 3,27 V24 A2,2 0 0 1 5,22 Z " +
            "M6,24.5 H14.5 V26.5 H6 Z M23.25,25.5 A1.25,1.25 0 1 0 25.75,25.5 A1.25,1.25 0 1 0 23.25,25.5 Z";

        static string Symbol(string color, string at) =>
            $"""<g transform="{at}"><path fill="{color}" fill-rule="evenodd" d="{markPath}"/></g>""";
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
            ("", null, "#0B5EA8", "#101926"),
            ("Versoes/Fundo-Escuro", Hex("Fundo"), Hex("Ambar"), Hex("Texto")),
            ("Versoes/Fundo-Claro", "#EFF3F8", "#0B5EA8", "#101926"),
            ("Versoes/Monocromatico", null, "#000000", "#000000"),
        ];
        foreach (var v in versions)
        {
            var to = Path.Combine(logo, v.Folder);
            Svg(Path.Combine(to, "simbolo.svg"), 48, 48, v.Back, Symbol(v.Mark, "translate(8 8)"));
            var w = box.Width;
            Svg(Path.Combine(to, "logotipo-horizontal.svg"), 8 + 44 + 12 + w + 12, 56, v.Back,
                Symbol(v.Mark, "translate(8 6) scale(1.375)") + Word(v.Name, 64, (56 - box.Height) / 2));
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
