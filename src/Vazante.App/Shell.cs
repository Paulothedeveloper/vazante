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
    readonly StackPanel rail = new();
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
            new RecycleScreen(this), new RecoveryScreen(this), new PerformanceScreen(this), new ActivityScreen(this),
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
        var mark = Brand(32);
        mark.Margin = new(24, 0, 12, 16);
        var side = new Border { Width = 216, Child = Ui.Fill(mark.Dock(Dock.Top), rail) };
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
        Closed += (_, _) =>
        {
            Loc.Changed -= Rebuild;
            foreach (var s in Screens.Values.OfType<IDisposable>()) s.Dispose();
        };
        SizeChanged += (_, _) => FitMaximized();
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

        Rebuild();
    }

    static StackPanel Brand(double width)
    {
        var brand = new StackPanel { Orientation = Orientation.Horizontal };
        var mark = Ui.Logo(width);
        mark.Margin = new(0, 0, 8, 0);
        mark.VerticalAlignment = VerticalAlignment.Center;
        brand.Children.Add(mark);
        brand.Children.Add(new TextBlock { Text = "Vazante", FontSize = width * 0.72, FontWeight = FontWeights.ExtraBold, Foreground = Ui.Brush("Ambar"), VerticalAlignment = VerticalAlignment.Center });
        return brand;
    }

    UIElement TitleBar()
    {
        var bar = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (key, icon, click) in new (string, string, Action)[]
        {
            ("win.min", "M1,5 H9", () => SystemCommands.MinimizeWindow(this)),
            ("win.max", "M1,1 H9 V9 H1 Z", () => { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); }),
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
        if (Mode == StartMode.Normal) bar.Children.Add(language.Dock(Dock.Right));
        // Nas janelas sem menu (elevadas) a marca fica na barra de titulo.
        if (Mode != StartMode.Normal)
        {
            var brand = Brand(24);
            brand.Margin = new(24, 0, 0, 0);
            bar.Children.Add(brand);
        }
        else bar.Children.Add(new Border());
        return bar;
    }

    static Path Icon_(string data) => new() { Data = Geometry.Parse(data), Stroke = Ui.Brush("Texto"), StrokeThickness = 1.5, Width = 10, Height = 10 };

    /// <summary>Reconstroi o que tem texto (inicio e troca de idioma).</summary>
    void Rebuild()
    {
        foreach (var (key, button) in captions)
        {
            AutomationProperties.SetName(button, Loc.T(key));
            button.ToolTip = Loc.T(key);
        }

        banner.Children.Clear();
        if (Data.Sandbox is not null)
            banner.Children.Add(Strip(Loc.T("sandbox"), "Ambar", "Fundo", null));
        if (alerts)
            banner.Children.Add(Strip(Loc.T("alerts"), "Painel", "Texto", () => { alerts = false; Rebuild(); }));

        rail.Children.Clear();
        language.Content = Ui.Language(SetLanguage);
        foreach (var area in Areas)
        {
            var tab = Ui.Tab("nav." + area, Loc.T("nav." + area), "nav", Current.Id == area, () => Go(area), "Trilho");
            // Grupos separados so por espaco: ver, liberar, recuperar, acompanhar.
            if (area is "cleanup" or "recovery" or "performance") tab.Margin = new(12, 20, 12, 4);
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
        return new Border { Background = Ui.Brush(back), CornerRadius = new(8), Margin = new(12, 0, 12, 8), Padding = new(12, 8, 12, 8), Child = panel };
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

    public void Go(string area)
    {
        if (dialog is not null || (Mode != StartMode.Normal && area != "recovery")) return;
        var changed = Current.Id != area;
        Current = Screens[area];
        foreach (var tab in rail.Children.OfType<RadioButton>())
            if (AutomationProperties.GetAutomationId(tab) == "nav." + area && tab.IsChecked != true) tab.IsChecked = true;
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
        var text = Ui.Wrap(Loc.T("hint." + area), Ui.Small, "Tinta");
        text.VerticalAlignment = VerticalAlignment.Center;
        return new Border { Background = Ui.Brush("Folha"), CornerRadius = new(8), Padding = new(12, 8, 12, 8), Margin = new(0, 0, 0, 12), Child = Ui.Fill(ok.Dock(Dock.Right), text) };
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
    }

    public void Focus(string automationId) => Dispatcher.BeginInvoke(() => Find(root, automationId)?.Focus(), System.Windows.Threading.DispatcherPriority.Input);

    public static FrameworkElement? Find(DependencyObject from, string automationId)
    {
        if (from is FrameworkElement f && AutomationProperties.GetAutomationId(f) == automationId && f.IsVisible && f.IsEnabled) return f;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
            if (Find(VisualTreeHelper.GetChild(from, i), automationId) is { } found) return found;
        return null;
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
