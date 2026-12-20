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

/// <summary>Janela unica: barra de titulo propria, trilho, area da tela e camada de dialogos.</summary>
internal sealed partial class Shell : Window
{
    public static readonly string[] Areas = ["overview", "storage", "cleanup", "recycle", "organize", "programs", "recovery", "performance", "activity"];

    public Data Data { get; }
    public StartMode Mode { get; }
    public string[] Args { get; }
    public bool Animate { get; set; } = SystemParameters.ClientAreaAnimation;
    public Dictionary<string, Screen> Screens { get; }
    public Screen Current { get; private set; }

    /// <summary>Operacao destrutiva em andamento (a guarda real e o mutex do motor).</summary>
    public CancellationTokenSource? Operation { get; private set; }
    public bool Busy => Operation is not null;

    readonly Grid root = new();
    readonly Grid body = new();
    readonly Grid overlay = new() { Visibility = Visibility.Collapsed };
    readonly Border side = new();
    readonly StackPanel rail = new();
    readonly ContentControl sideFooter = new() { Focusable = false };
    readonly ContentControl settingsBtn = new() { Focusable = false };
    readonly ContentControl theme = new() { Focusable = false };
    readonly ContentControl language = new() { Focusable = false };
    readonly StackPanel banner = new();
    readonly ContentControl host = new() { Focusable = false };
    readonly Dictionary<string, Button> captions = [];
    TaskCompletionSource<bool>? dialog;
    Func<UIElement>? dialogBuilder;
    bool alerts, closing;

    public Shell(Data data, StartMode mode = StartMode.Normal, string[]? args = null)
    {
        Data = data;
        Mode = mode;
        Args = args ?? [];
        Screens = new Screen[]
        {
            new OverviewScreen(this), new StorageScreen(this), new CleanupScreen(this), new OrganizeScreen(this), new ProgramsScreen(this),
            new RecycleScreen(this), new RecoveryScreen(this), new PerformanceScreen(this), new ActivityScreen(this), new SettingsScreen(this),
        }.ToDictionary(s => s.Id);
        Current = Screens[mode == StartMode.Normal ? "overview" : "recovery"];

        Title = "Vazante";
        MinWidth = Math.Min(1024, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(640, SystemParameters.WorkArea.Height);
        Width = Math.Min(1280, SystemParameters.WorkArea.Width);
        Height = Math.Min(800, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Brush("Fundo");
        Foreground = Ui.Brush("Texto");
        FontFamily = (FontFamily)Application.Current.Resources["Fonte"];
        FontSize = Ui.Body;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        if (Application.GetResourceStream(new Uri("pack://application:,,,/Vazante;component/vazante.ico")) is { } icon) Icon = BitmapFrame.Create(icon.Stream);
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 40,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });

        root.RowDefinitions.Add(new() { Height = new GridLength(40) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(TitleBar());
        Grid.SetRow(banner, 1);
        root.Children.Add(banner);

        body.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var mark = Brand(26);
        mark.Margin = new(16, 14, 12, 14);
        var navScroll = new ScrollViewer
        {
            Content = rail,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
        side.Width = SidebarWidth(Width);
        side.Background = Ui.Brush("Painel");
        side.BorderBrush = Ui.Brush("Borda");
        side.BorderThickness = new(0, 0, 1, 0);
        side.SnapsToDevicePixels = true;
        side.Child = Ui.Fill(mark.Dock(Dock.Top), sideFooter.Dock(Dock.Bottom), navScroll);
        if (mode != StartMode.Normal) side.Visibility = Visibility.Collapsed;
        body.Children.Add(side);
        Grid.SetColumn(host, 1);
        body.Children.Add(host);
        Grid.SetRow(body, 2);
        root.Children.Add(body);
        Grid.SetRow(overlay, 2);
        root.Children.Add(overlay);
        Content = root;

        Loc.Changed += Rebuild;
        AppTheme.Changed += Rebuild;
        Closed += (_, _) =>
        {
            Loc.Changed -= Rebuild;
            AppTheme.Changed -= Rebuild;
            foreach (var s in Screens.Values.OfType<IDisposable>()) s.Dispose();
        };
        SizeChanged += (_, _) => { FitMaximized(); UpdateSidebarWidth(); };
        PreviewKeyDown += OnKey;
        Closing += async (_, e) =>
        {
            if (!Busy) return;
            // So fecha quando o item atual terminar (EndOperation): sair antes mataria o processo no meio do movimento.
            e.Cancel = true;
            if (closing || !await Confirm(() => Loc.T("close.title"), () => Ui.Wrap(Loc.T("close.body")), "close.go")) return;
            closing = true;
            if (Busy) Operation!.Cancel();
            else Close();
        };
        StateChanged += (_, _) => FitMaximized();
        StateChanged += (_, _) => captions["win.max"].Content = Icon_(WindowState == WindowState.Maximized ? "M3,1 H9 V7 M1,3 H7 V9 H1 Z" : "M1,1 H9 V9 H1 Z");
        SourceInitialized += (_, _) => ApplyRoundedWindowCorners();

        Rebuild();
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    void ApplyRoundedWindowCorners()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var pref = 2; // DWMWCP_ROUND (cantos arredondados nativos estilo macOS / Windows 11)
            _ = DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref pref, sizeof(int));
        }
        catch (Exception) { }
    }

    void SetLanguage(string language)
    {
        if (Loc.Language == language) return;
        // Depois do clique terminar: a reconstrucao troca o proprio botao.
        Dispatcher.BeginInvoke(() =>
        {
            Loc.Set(language);
            Settings.SaveLanguage(Data.Env, language);
            Focus("lang");
        });
    }

    internal void SelectLanguage(string language) => SetLanguage(language);

    internal void SelectTheme(AppThemeId themeId)
    {
        Dispatcher.BeginInvoke(() =>
        {
            AppTheme.Apply(themeId);
            Settings.SaveThemeId(Data.Env, themeId);
        });
    }

    internal void ApplyPrefsChanged()
    {
        if (Screens.TryGetValue("storage", out var st) && st is StorageScreen storage) storage.ApplySavedPrefs();
        if (Screens.TryGetValue("programs", out var pg) && pg is ProgramsScreen progs) progs.ApplySavedPrefs();
        if (Screens.TryGetValue("performance", out var pf) && pf is PerformanceScreen perf) perf.ApplySavedPrefs();
        if (Screens.TryGetValue("activity", out var ac) && ac is ActivityScreen act) act.ApplySavedPrefs();
        if (Screens.TryGetValue("recovery", out var rc) && rc is RecoveryScreen rec) rec.ApplySavedPrefs();
    }

    void ToggleTheme()
    {
        Dispatcher.BeginInvoke(() =>
        {
            var next = AppTheme.IsLight ? AppThemeId.Dark : AppThemeId.Light;
            AppTheme.Apply(next);
            Settings.SaveThemeId(Data.Env, next);
            Focus("theme");
        });
    }

    public void Go(string area)
    {
        if (dialog is not null || (Mode != StartMode.Normal && area != "recovery")) return;
        var changed = Current.Id != area;
        Current = Screens[area];
        foreach (var tab in rail.Children.OfType<RadioButton>())
        {
            var match = AutomationProperties.GetAutomationId(tab) == "nav." + area;
            if (tab.IsChecked != match) tab.IsChecked = match;
        }
        UpdateSettingsButtonState();
        Current.Render();
        host.Content = Current.View;
        Current.Shown();
        if (changed) Ui.Enter(host, Animate);
    }

    /// <summary>Chamado uma vez depois de aberta: reconcilia diarios e carrega a primeira tela.</summary>
    public async Task StartAsync()
    {
        Go(Current.Id);
        if (Mode != StartMode.Normal) return;
        if (Data.Onboarding && !Settings.HasLanguage(Data.Env)) await ChooseLanguage();
        try
        {
            if ((await new Batches(Data.Env).ReconcileAsync()).Count > 0)
            {
                alerts = true;
                Rebuild();
            }
        }
        catch (Exception e) when (e is BusyException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            CrashLog.Write(Data.Env, e);
        }
    }

    /// <summary>Primeira abertura: idioma antes de tudo. Os nomes ficam cada um no proprio idioma.</summary>
    public async Task ChooseLanguage()
    {
        string[] names = ["Português", "English", "Español", "Français", "Deutsch"];
        await Open(() =>
        {
            var list = new StackPanel();
            for (var i = 0; i < names.Length; i++)
            {
                var language = Loc.Languages[i];
                var button = Ui.Button("first." + language, names[i], () => { Answer(true); SetLanguage(language); Settings.SaveLanguage(Data.Env, language); },
                    Loc.Language == language ? "Primario" : null);
                button.Margin = new(0, 0, 0, 8);
                list.Children.Add(button);
            }
            return Frame("Escolha seu idioma · Choose your language", Scroll(list));
        }, "first." + Loc.Language);
        Settings.SaveLanguage(Data.Env, Loc.Language);
    }

    /// <summary>Dica de primeira visita a uma tela; some para sempre depois de "Entendi".</summary>
    public UIElement? Hint(string area)
    {
        if (!Data.Onboarding || Mode != StartMode.Normal || !Strings.All.ContainsKey("hint." + area) || Settings.HintSeen(Data.Env, area)) return null;
        var ok = Ui.Button("hint.ok", Loc.T("ok"), () => { Settings.SeeHint(Data.Env, area); Current.Render(); });
        ok.Margin = new(12, 0, 0, 0);
        var text = Ui.Wrap(Loc.T("hint." + area), Ui.Small, "Texto");
        text.VerticalAlignment = VerticalAlignment.Center;
        return new Border { Background = Ui.Brush("Painel"), BorderBrush = Ui.Brush("Ambar"), BorderThickness = new(1), CornerRadius = new(8), Padding = new(12, 8, 12, 8), Margin = new(0, 0, 0, 12), Child = Ui.Fill(ok.Dock(Dock.Right), text) };
    }

    /// <summary>Quantas operacoes que mudam o disco ja terminaram.</summary>
    public int Changes { get; private set; }

    public CancellationTokenSource? BeginOperation()
    {
        if (Operation is not null) return null;
        return Operation = new();
    }

    public void EndOperation()
    {
        Changes++;
        Operation = null;
        if (closing) Dispatcher.BeginInvoke(Close);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && dialog is not null)
        {
            Answer(false);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is >= Key.D1 and <= Key.D9)
        {
            Go(Areas[e.Key - Key.D1]);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.OemComma)
        {
            Go("settings");
            e.Handled = true;
        }
    }

    public void Focus(string automationId) => Dispatcher.BeginInvoke(() => Find(root, automationId)?.Focus(), System.Windows.Threading.DispatcherPriority.Input);

    public static FrameworkElement? Find(DependencyObject from, string automationId)
    {
        if (from is FrameworkElement f && AutomationProperties.GetAutomationId(f) == automationId && f.IsVisible && f.IsEnabled) return f;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
            if (Find(VisualTreeHelper.GetChild(from, i), automationId) is { } found) return found;
        return null;
    }
}
