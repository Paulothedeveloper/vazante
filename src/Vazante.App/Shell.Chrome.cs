using System.Diagnostics;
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

    bool checkingUpdate;

    internal static string AppVersion => SetupWindow.Version;

    static StackPanel Brand(double width, bool withVersion = false)
    {
        var brand = new StackPanel { Orientation = Orientation.Horizontal };
        var mark = Ui.Logo(width);
        mark.Margin = new(0, 0, 8, 0);
        mark.VerticalAlignment = VerticalAlignment.Center;
        brand.Children.Add(mark);
        brand.Children.Add(new TextBlock { Text = "Vazante", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Ui.Brush("Texto"), VerticalAlignment = VerticalAlignment.Center });
        if (withVersion)
        {
            var ver = Ui.MonoLine("v" + AppVersion, Ui.Small, "Texto2", FontWeights.Medium);
            ver.Margin = new(10, 2, 0, 0);
            ver.VerticalAlignment = VerticalAlignment.Center;
            brand.Children.Add(ver);
        }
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
        WindowChrome.SetIsHitTestVisibleInChrome(settingsBtn, true);
        if (Mode is StartMode.Normal or StartMode.Recovery)
        {
            bar.Children.Add(language.Dock(Dock.Right));
            bar.Children.Add(theme.Dock(Dock.Right));
        }
        if (Mode == StartMode.Normal)
        {
            bar.Children.Add(settingsBtn.Dock(Dock.Right));
        }
        // Nas janelas sem menu (elevadas) a marca e versao ficam na barra de titulo.
        if (Mode != StartMode.Normal)
        {
            var brand = Brand(22, withVersion: true);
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
                var brand = Brand(22, withVersion: true);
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
        settingsBtn.Content = Ui.SettingsToggle(() => Go("settings"), Current.Id == "settings");
        theme.Content = Ui.ThemeToggle(ToggleTheme);
        language.Content = Ui.Language(SetLanguage);
        foreach (var area in Areas)
        {
            var tab = Ui.NavTab("nav." + area, area, Loc.T("nav." + area), Current.Id == area, () => Go(area));
            // Grupos separados por 12 DIP: ver, liberar, recuperar, acompanhar.
            if (area is "cleanup" or "recovery" or "performance") tab.Margin = new(8, 12, 8, 4);
            rail.Children.Add(tab);
        }
        sideFooter.Content = Mode == StartMode.Normal ? BuildSidebarFooter() : null;

        Current.Render();
        host.Content = Current.View;
        if (dialogBuilder is not null) ShowOverlay(dialogBuilder());
    }

    void UpdateSettingsButtonState()
    {
        if (Mode != StartMode.Normal) return;
        settingsBtn.Content = Ui.SettingsToggle(() => Go("settings"), Current.Id == "settings");
    }

    UIElement BuildSidebarFooter()
    {
        var stack = new StackPanel();
        var ver = Ui.MonoLine("v" + AppVersion, Ui.Small, "Texto2", FontWeights.Medium);
        AutomationProperties.SetAutomationId(ver, "app.version");
        ver.Margin = new(4, 0, 4, 6);
        stack.Children.Add(ver);

        var label = Loc.T(checkingUpdate ? "upd.checking" : "upd.btn");
        var btn = Ui.Button("app.update", label, () => { _ = CheckForUpdateAsync(); }, enabled: !checkingUpdate);
        var content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var ico = Ui.Icon("Icon.update", 16, 1.8);
        ico.Margin = new(0, 0, 6, 0);
        content.Children.Add(ico);
        var textBlock = Ui.Line(label, Ui.Small, null);
        textBlock.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(textBlock);
        btn.Content = content;
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.Margin = new(0);
        btn.Padding = new(10, 4, 10, 4);
        stack.Children.Add(btn);

        return new Border
        {
            BorderBrush = Ui.Brush("Borda"),
            BorderThickness = new(0, 1, 0, 0),
            Padding = new(12, 8, 12, 10),
            Child = stack,
        };
    }

    internal async Task CheckForUpdateAsync()
    {
        if (checkingUpdate || dialog is not null) return;
        if (Busy)
        {
            await Info(() => Loc.T("upd.title"), () => Loc.T("upd.busy"));
            return;
        }
        checkingUpdate = true;
        sideFooter.Content = BuildSidebarFooter();
        UpdateCheckResult check;
        try
        {
            check = await Data.CheckUpdate(AppVersion, CancellationToken.None);
        }
        catch (Exception)
        {
            check = new(UpdateStatus.Failed, AppVersion, Error: UpdateError.Network);
        }
        finally
        {
            checkingUpdate = false;
            sideFooter.Content = BuildSidebarFooter();
        }
        await ShowUpdateResultAsync(check);
    }

    async Task ShowUpdateResultAsync(UpdateCheckResult check)
    {
        var releaseUrl = check.Release?.ReleaseUrl ?? AppUpdater.ReleasesPageUrl;
        if (check.Status == UpdateStatus.UpToDate)
        {
            await Open(() =>
            {
                var stack = new StackPanel();
                var card = new Border
                {
                    Background = Ui.Brush("Fundo"),
                    BorderBrush = Ui.Brush("RecGood"),
                    BorderThickness = new(1),
                    CornerRadius = new(8),
                    Padding = new(12),
                    Child = Ui.Wrap(Loc.T("upd.uptodate", check.CurrentVersion), Ui.Body, "RecGood"),
                };
                stack.Children.Add(card);
                var buttons = new List<Button>();
                if (Data.Sandbox is null)
                    buttons.Add(Ui.Button("upd.github", Loc.T("upd.github"), () => OpenExternalUrl(releaseUrl)));
                buttons.Add(Ui.Button("keep", Loc.T("ok"), () => Answer(true), "Primario"));
                return Frame(Loc.T("upd.title"), Scroll(stack), buttons.ToArray());
            }, "keep");
            return;
        }

        if (check.Status == UpdateStatus.Failed || check.Release is not { } release)
        {
            var errKey = check.Error switch
            {
                UpdateError.HashMismatch => "upd.err.hash",
                UpdateError.Network or UpdateError.Http => "upd.err.network",
                _ => "upd.err.generic",
            };
            var retry = await Open(() =>
            {
                var buttons = new List<Button>
                {
                    Ui.Button("keep", Loc.T("ok"), () => Answer(false)),
                };
                if (Data.Sandbox is null)
                    buttons.Add(Ui.Button("upd.github", Loc.T("upd.github"), () => OpenExternalUrl(releaseUrl)));
                buttons.Add(Ui.Button("go", Loc.T("retry"), () => Answer(true), "Primario"));
                return Frame(Loc.T("upd.title"), Scroll(Ui.Wrap(Loc.T(errKey))), buttons.ToArray());
            }, "keep");
            if (retry) await CheckForUpdateAsync();
            return;
        }

        var canAutoInstall = !string.IsNullOrWhiteSpace(release.ZipUrl) && Data.Sandbox is null;
        var go = await Open(() =>
        {
            var stack = new StackPanel();
            var headline = Ui.Wrap(Loc.T("upd.available", release.Version), Ui.Lead, "Ambar");
            headline.FontWeight = FontWeights.SemiBold;
            headline.Margin = new(0, 0, 0, 6);
            stack.Children.Add(headline);

            var cmp = Ui.Wrap(Loc.T("upd.compare", check.CurrentVersion, release.Version), Ui.Small, "Texto");
            cmp.FontFamily = Ui.Mono;
            cmp.Margin = new(0, 0, 0, 10);
            stack.Children.Add(cmp);

            if (!string.IsNullOrWhiteSpace(release.Notes))
            {
                var trimmed = release.Notes.Length > 520 ? release.Notes[..520].TrimEnd() + "…" : release.Notes;
                stack.Children.Add(new Border
                {
                    Background = Ui.Brush("Fundo"),
                    BorderBrush = Ui.Brush("Borda"),
                    BorderThickness = new(1),
                    CornerRadius = new(8),
                    Padding = new(12),
                    Margin = new(0, 0, 0, 10),
                    Child = Ui.Wrap(trimmed, Ui.Small, "Texto"),
                });
            }

            stack.Children.Add(Ui.Wrap(Loc.T("upd.sha"), Ui.Small, "Texto2"));

            var buttons = new List<Button>
            {
                Ui.Button("keep", Loc.T("keep"), () => Answer(false)),
            };
            if (Data.Sandbox is null)
                buttons.Add(Ui.Button("upd.github", Loc.T("upd.github"), () => OpenExternalUrl(releaseUrl)));
            if (canAutoInstall)
                buttons.Add(Ui.Button("go", Loc.T("upd.install"), () => Answer(true), "Primario"));
            return Frame(Loc.T("upd.title"), Scroll(stack), buttons.ToArray());
        }, "keep");

        if (!go || !canAutoInstall) return;

        checkingUpdate = true;
        sideFooter.Content = BuildSidebarFooter();
        Current.Notice = new(() => Loc.T("upd.downloading"));
        Current.Render();
        StagedUpdate staged;
        try
        {
            staged = await Data.DownloadUpdate(release, AppVersion, CancellationToken.None);
        }
        finally
        {
            checkingUpdate = false;
            sideFooter.Content = BuildSidebarFooter();
        }

        if (!staged.Ok || string.IsNullOrWhiteSpace(staged.StagedExePath) || string.IsNullOrWhiteSpace(staged.StagingDir))
        {
            Current.Notice = null;
            Current.Render();
            await ShowUpdateResultAsync(new(UpdateStatus.Failed, AppVersion, release, staged.Error));
            return;
        }

        LaunchStagedInstallerAndExit(staged.StagedExePath, staged.StagingDir);
    }

    void LaunchStagedInstallerAndExit(string stagedExe, string stagingDir)
    {
        var installedExe = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Vazante", "Vazante.exe");
        var cmd = $"/d /c ping -n 3 127.0.0.1 >nul & \"{stagedExe}\" --install --silent & start \"\" \"{installedExe}\" & rd /s /q \"{stagingDir}\"";
        Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"), cmd)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = Environment.SystemDirectory,
        });
        Close();
    }

    internal static void OpenExternalUrl(string url)
    {
        if (!AppUpdater.IsAllowedUrl(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception) { }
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
