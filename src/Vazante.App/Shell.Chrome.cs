using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using Vazante.Core;
using Path = System.Windows.Shapes.Path;

namespace Vazante.App;

/// <summary>Barra de titulo, menu lateral, faixas de aviso e o ajuste da janela maximizada.</summary>
internal sealed partial class Shell
{
    static double SidebarWidth(double windowWidth) => windowWidth < 1152 ? 200 : windowWidth < 1440 ? 216 : 240;

    void UpdateSidebarWidth()
    {
        if (Mode != StartMode.Normal) return;
        var w = ActualWidth > 0 ? ActualWidth : Width;
        var target = SidebarWidth(w);
        if (Math.Abs(side.Width - target) > 0.5) side.Width = target;
    }

    static StackPanel Brand(double width)
    {
        var brand = new StackPanel { Orientation = Orientation.Horizontal };
        var mark = Ui.Logo(width);
        mark.Margin = new(0, 0, 8, 0);
        mark.VerticalAlignment = VerticalAlignment.Center;
        brand.Children.Add(mark);
        brand.Children.Add(new TextBlock { Text = "Vazante", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Ui.Brush("Texto"), VerticalAlignment = VerticalAlignment.Center });
        return brand;
    }

    UIElement TitleBar()
    {
        var bar = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (key, icon, click) in new (string, string, Action)[]
        {
            ("win.min", "M1,5 H9", () => SystemCommands.MinimizeWindow(this)),
            ("win.max", "M1,1 H9 V9 H1 Z", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized),
            ("win.close", "M1,1 L9,9 M9,1 L1,9", Close),
        })
        {
            var button = Ui.Button(key, "", click, "Janela");
            button.Content = Icon_(icon);
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            captions[key] = button;
            buttons.Children.Add(button);
        }
        bar.Children.Add(buttons.Dock(Dock.Right));
        WindowChrome.SetIsHitTestVisibleInChrome(language, true);
        WindowChrome.SetIsHitTestVisibleInChrome(theme, true);
        if (Mode == StartMode.Normal)
        {
            bar.Children.Add(language.Dock(Dock.Right));
            bar.Children.Add(theme.Dock(Dock.Right));
        }
        // Nas janelas sem menu (elevadas) a marca fica na barra de titulo.
        if (Mode != StartMode.Normal)
        {
            var brand = Brand(22);
            brand.Margin = new(24, 0, 0, 0);
            bar.Children.Add(brand);
        }
        else bar.Children.Add(new Border());
        return new Border
        {
            Background = Ui.Brush("Painel"),
            BorderBrush = Ui.Brush("Borda"),
            BorderThickness = new(0, 0, 0, 1),
            SnapsToDevicePixels = true,
            Child = bar,
        };
    }

    static Path Icon_(string data) => new() { Data = Geometry.Parse(data), Stroke = Ui.Brush("Texto"), StrokeThickness = 1.5, Width = 10, Height = 10 };

    /// <summary>Reconstroi o que tem texto ou cor (inicio, idioma e tema).</summary>
    void Rebuild()
    {
        Background = Ui.Brush("Fundo");
        Foreground = Ui.Brush("Texto");
        foreach (var (key, button) in captions)
        {
            AutomationProperties.SetName(button, Loc.T(key));
            button.ToolTip = Loc.T(key);
            if (button.Content is Path p) p.Stroke = Ui.Brush("Texto");
        }
        // Atualiza barra de titulo, trilho lateral e marca para acompanhar o tema.
        if (root.Children[0] is Border topChrome)
        {
            topChrome.Background = Ui.Brush("Painel");
            topChrome.BorderBrush = Ui.Brush("Borda");
            if (Mode != StartMode.Normal && topChrome.Child is DockPanel tdp && tdp.Children[^1] is StackPanel)
            {
                var brand = Brand(22);
                brand.Margin = new(24, 0, 0, 0);
                tdp.Children.RemoveAt(tdp.Children.Count - 1);
                tdp.Children.Add(brand);
            }
        }
        if (Mode == StartMode.Normal && side.Child is DockPanel dp && dp.Children[0] is StackPanel)
        {
            side.Background = Ui.Brush("Painel");
            side.BorderBrush = Ui.Brush("Borda");
            var mark = Brand(26);
            mark.Margin = new(16, 14, 12, 14);
            dp.Children.RemoveAt(0);
            dp.Children.Insert(0, mark.Dock(Dock.Top));
        }

        banner.Children.Clear();
        if (Data.Sandbox is not null)
            banner.Children.Add(Strip(Loc.T("sandbox"), "Ambar", "Tinta", null));
        if (alerts)
            banner.Children.Add(Strip(Loc.T("alerts"), "Painel", "Texto", () => { alerts = false; Rebuild(); }));

        rail.Children.Clear();
        theme.Content = Ui.ThemeToggle(ToggleTheme);
        language.Content = Ui.Language(SetLanguage);
        foreach (var area in Areas)
        {
            var tab = Ui.NavTab("nav." + area, area, Loc.T("nav." + area), Current.Id == area, () => Go(area));
            // Grupos separados por 12 DIP: ver, liberar, recuperar, acompanhar.
            if (area is "cleanup" or "recovery" or "performance") tab.Margin = new(8, 12, 8, 4);
            rail.Children.Add(tab);
        }

        Current.Render();
        host.Content = Current.View;
        if (dialogBuilder is not null) ShowOverlay(dialogBuilder());
    }

    static Border Strip(string text, string back, string ink, Action? dismiss)
    {
        var panel = new DockPanel();
        if (dismiss is not null)
        {
            var button = Ui.Button("dismiss", Loc.T("dismiss"), dismiss);
            button.Margin = new(8, 0, 0, 0);
            panel.Children.Add(button.Dock(Dock.Right));
        }
        var message = Ui.Wrap(text, Ui.Small, ink);
        message.FontWeight = FontWeights.SemiBold;
        message.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(message);
        return new Border { Background = Ui.Brush(back), CornerRadius = new(8), Margin = new(12, 8, 12, 4), Padding = new(12, 8, 12, 8), Child = panel };
    }

    // ---- maximizar sem cobrir a barra de tarefas ----

    [StructLayout(LayoutKind.Sequential)] struct Rect32 { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Rect32 Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect32 rect);

    /// <summary>
    /// Maximizada, o Windows deixa a moldura invisivel passar da area util (e por baixo da barra de tarefas):
    /// recua o conteudo exatamente essa sobra. Mede em vez de supor a largura da moldura.
    /// </summary>
    void FitMaximized()
    {
        const int nearest = 2;
        var window = new WindowInteropHelper(this).Handle;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (WindowState != WindowState.Maximized || !GetMonitorInfo(MonitorFromWindow(window, nearest), ref info) || !GetWindowRect(window, out var r))
        {
            root.Margin = default;
            return;
        }
        var dpi = VisualTreeHelper.GetDpi(this);
        root.Margin = new(Math.Max(0, info.Work.Left - r.Left) / dpi.DpiScaleX, Math.Max(0, info.Work.Top - r.Top) / dpi.DpiScaleY,
            Math.Max(0, r.Right - info.Work.Right) / dpi.DpiScaleX, Math.Max(0, r.Bottom - info.Work.Bottom) / dpi.DpiScaleY);
    }
}
