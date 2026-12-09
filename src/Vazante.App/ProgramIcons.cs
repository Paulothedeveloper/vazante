using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vazante.Core;

namespace Vazante.App;

/// <summary>
/// Extrai o icone real de cada programa instalado via Shell32 (sem System.Drawing) com cache congelado.
/// Quando nao ha arquivo de icone (ou no modo de teste), gera um monograma vetorial coerente com o tema.
/// </summary>
internal static class ProgramIcons
{
    const int CacheLimit = 512;
    static readonly Dictionary<string, ImageSource?> FileCache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, ImageSource> FallbackCache = new(StringComparer.Ordinal);
    static bool fallbackLight;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern uint ExtractIconExW(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool DestroyIcon(IntPtr handle);

    public static ImageSource ForExecutable(string name, string? exePath, bool allowDisk)
    {
        if (allowDisk && !string.IsNullOrWhiteSpace(exePath) && TryFromFile(exePath, 0) is { } icon) return icon;
        return Monogram(name);
    }

    public static ImageSource For(InstalledProgram program, bool allowDisk)
    {
        if (allowDisk)
        {
            if (TryFromDisplayIcon(program.DisplayIcon) is { } icon) return icon;
            if (!string.IsNullOrWhiteSpace(program.UninstallString)
                && Programs.Split(program.UninstallString, File.Exists) is { } cmd
                && !Path.GetFileName(cmd.Exe).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)
                && TryFromFile(cmd.Exe, 0) is { } exeIcon)
                return exeIcon;
        }
        return Monogram(program.Name);
    }

    static ImageSource? TryFromDisplayIcon(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim();
        var index = 0;
        string path;
        if (text.StartsWith('"'))
        {
            var close = text.IndexOf('"', 1);
            if (close < 2) return null;
            path = text[1..close].Trim();
            var rest = text[(close + 1)..].Trim();
            if (rest.StartsWith(',')) _ = int.TryParse(rest[1..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out index);
        }
        else
        {
            var comma = text.LastIndexOf(',');
            if (comma > 2 && int.TryParse(text[(comma + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                path = text[..comma].Trim();
                index = parsed;
            }
            else path = text;
        }
        path = Environment.ExpandEnvironmentVariables(path).Trim();
        return path.Length < 4 || !File.Exists(path) ? null : TryFromFile(path, index);
    }

    static ImageSource? TryFromFile(string path, int index)
    {
        var key = path + "|" + index;
        if (FileCache.TryGetValue(key, out var cached)) return cached;
        if (FileCache.Count >= CacheLimit) FileCache.Clear();

        ImageSource? loaded = null;
        try
        {
            if (path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) && index == 0)
            {
                using var stream = File.OpenRead(path);
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                frame.Freeze();
                loaded = frame;
            }
            else
            {
                var large = new IntPtr[1];
                var small = new IntPtr[1];
                var count = ExtractIconExW(path, index, large, small, 1);
                var handle = large[0] != IntPtr.Zero ? large[0] : small[0];
                try
                {
                    if (count > 0 && handle != IntPtr.Zero)
                    {
                        var bmp = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(24, 24));
                        bmp.Freeze();
                        loaded = bmp;
                    }
                }
                finally
                {
                    if (large[0] != IntPtr.Zero) DestroyIcon(large[0]);
                    if (small[0] != IntPtr.Zero) DestroyIcon(small[0]);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or COMException) { }

        return FileCache[key] = loaded;
    }

    static ImageSource Monogram(string name)
    {
        if (fallbackLight != AppTheme.IsLight)
        {
            FallbackCache.Clear();
            fallbackLight = AppTheme.IsLight;
        }
        var ch = name.Trim().FirstOrDefault(char.IsLetterOrDigit);
        var letter = ch == default ? "?" : char.ToUpper(ch, CultureInfo.CurrentCulture).ToString();
        if (FallbackCache.TryGetValue(letter, out var cached)) return cached;

        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            var pen = new Pen(Ui.Brush("Borda"), 1);
            pen.Freeze();
            dc.DrawRoundedRectangle(Ui.Brush("Realce"), pen, new Rect(0.5, 0.5, 23, 23), 5, 5);
            var ft = new FormattedText(letter, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(Ui.Sans, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 13, Ui.Brush("Texto"), 1);
            dc.DrawText(ft, new Point((24 - ft.Width) / 2, (24 - ft.Height) / 2));
        }
        group.Freeze();
        var img = new DrawingImage(group);
        img.Freeze();
        return FallbackCache[letter] = img;
    }
}
