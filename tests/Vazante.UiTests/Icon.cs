using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>Gera o .ico a partir do mesmo vetor do XAML (rodar uma vez: --icon caminho).</summary>
static class Icon
{
    public static void Write(string path)
    {
        int[] sizes = [16, 24, 32, 48, 64, 128, 256];
        var images = sizes.Select(Png).ToList();
        using var file = new BinaryWriter(File.Create(path));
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

    static byte[] Png(int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var radius = size * 0.2;
            dc.DrawRoundedRectangle((Brush)Application.Current.Resources["Fundo"], null, new Rect(0, 0, size, size), radius, radius);
            // Nos tamanhos pequenos o traco engrossa para nao sumir.
            var pen = new Pen((Brush)Application.Current.Resources["Mare"], size <= 24 ? 3 : 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.PushTransform(new ScaleTransform(size / 24.0, size / 24.0));
            dc.DrawGeometry(null, pen, (Geometry)Application.Current.Resources["Logo"]);
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
