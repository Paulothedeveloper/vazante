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
internal sealed class Shell : Window
{
    public static readonly string[] Areas = ["overview", "storage", "cleanup", "organize", "programs", "recycle", "recovery", "performance", "activity"];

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
        FontFamily = (FontFamily)Application.Current.Resources["Plex"];
        FontSize = 13;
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
        var side = new Border { Background = Ui.Brush("Superficie"), Width = 208, Child = rail };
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
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new Path
        {
            Data = (Geometry)Application.Current.Resources["Logo"],
            Stroke = Ui.Brush("Mare"),
            StrokeThickness = 2.6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 18,
            Height = 16,
            Stretch = Stretch.Uniform,
            Margin = new(0, 0, 8, 0),
        });
        brand.Children.Add(new TextBlock { Text = "Vazante", FontWeight = FontWeights.SemiBold });
        bar.Children.Add(brand);
        return new Border { BorderBrush = Ui.Brush("Linha"), BorderThickness = new(0, 0, 0, 1), Child = bar };
    }

    static Path Icon_(string data) => new() { Data = Geometry.Parse(data), Stroke = Ui.Brush("Texto"), StrokeThickness = 1, Width = 10, Height = 10 };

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
            banner.Children.Add(Strip(Loc.T("sandbox"), "Mare", null));
        if (alerts)
            banner.Children.Add(Strip(Loc.T("alerts"), "Texto2", () => { alerts = false; Rebuild(); }));

        rail.Children.Clear();
        var bottom = new WrapPanel { Margin = new(12, 16, 8, 0) };
        AutomationProperties.SetName(bottom, Loc.T("lang"));
        foreach (var area in Areas)
            rail.Children.Add(Ui.Tab("nav." + area, Loc.T("nav." + area), "nav", Current.Id == area, () => Go(area), "Trilho"));
        foreach (var language in Loc.Languages)
        {
            var tab = Ui.Tab("lang." + language, language.Split('-')[0].ToUpperInvariant(), "lang", Loc.Language == language, () => SetLanguage(language));
            AutomationProperties.SetName(tab, Loc.T("lang") + ": " + language);
            tab.Width = 36;
            bottom.Children.Add(tab);
        }
        rail.Children.Add(bottom);

        Current.Render();
        host.Content = Current.View;
        if (dialogBuilder is not null) ShowOverlay(dialogBuilder());
    }

    static Border Strip(string text, string color, Action? dismiss)
    {
        var panel = new DockPanel();
        if (dismiss is not null)
        {
            var button = Ui.Button("dismiss", Loc.T("dismiss"), dismiss);
            button.Margin = new(8, 0, 0, 0);
            panel.Children.Add(button.Dock(Dock.Right));
        }
        var message = Ui.Wrap(text, 12, color);
        message.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(message);
        return new Border { BorderBrush = Ui.Brush("Linha"), BorderThickness = new(0, 0, 0, 1), Padding = new(16, 6, 16, 6), Child = panel };
    }

    void SetLanguage(string language)
    {
        if (Loc.Language == language) return;
        // Depois do clique terminar: a reconstrucao troca o proprio botao.
        Dispatcher.BeginInvoke(() =>
        {
            Loc.Set(language);
            Settings.SaveLanguage(Data.Env, language);
            Focus("lang." + language);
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
        if (changed && Animate)
        {
            var move = new TranslateTransform();
            host.RenderTransform = move;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            host.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        }
    }

    /// <summary>Chamado uma vez depois de aberta: reconcilia diarios e carrega a primeira tela.</summary>
    public async Task StartAsync()
    {
        Go(Current.Id);
        if (Mode != StartMode.Normal) return;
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

    public CancellationTokenSource? BeginOperation()
    {
        if (Operation is not null) return null;
        return Operation = new();
    }

    public void EndOperation()
    {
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

    // ---- dialogos ----

    public bool DialogOpen => dialog is not null;

    void ShowOverlay(UIElement content)
    {
        overlay.Children.Clear();
        overlay.Children.Add(new Rectangle { Fill = Ui.Brush("Fundo"), Opacity = 0.86 });
        overlay.Children.Add(content);
        overlay.Visibility = Visibility.Visible;
        body.IsEnabled = banner.IsEnabled = false;
    }

    Task<bool> Open(Func<UIElement> build, string focus)
    {
        if (dialog is not null) return Task.FromResult(false);
        var answer = dialog = new TaskCompletionSource<bool>();
        var before = Keyboard.FocusedElement as FrameworkElement;
        dialogBuilder = build;
        ShowOverlay(build());
        Focus(focus);
        var id = before is null ? "" : AutomationProperties.GetAutomationId(before);
        if (id.Length > 0) _ = answer.Task.ContinueWith(_ => Focus(id), TaskScheduler.FromCurrentSynchronizationContext());
        return answer.Task;
    }

    public void Answer(bool value)
    {
        var answer = dialog;
        dialog = null;
        dialogBuilder = null;
        overlay.Visibility = Visibility.Collapsed;
        overlay.Children.Clear();
        body.IsEnabled = banner.IsEnabled = true;
        answer?.TrySetResult(value);
    }

    static Border Frame(string title, UIElement content, params Button[] buttons)
    {
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 16, -8, -8) };
        foreach (var b in buttons) actions.Children.Add(b);
        var heading = Ui.Wrap(title, 18);
        heading.FontWeight = FontWeights.SemiBold;
        heading.Margin = new(0, 0, 0, 12);
        var panel = Ui.Fill(heading.Dock(Dock.Top), actions.Dock(Dock.Bottom), content);
        var frame = new Border
        {
            Background = Ui.Brush("Fundo"),
            BorderBrush = Ui.Brush("Linha"),
            BorderThickness = new(1),
            CornerRadius = new(4),
            Padding = new(24),
            Width = 560,
            MaxHeight = 480,
            Margin = new(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = panel,
        };
        KeyboardNavigation.SetTabNavigation(frame, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(frame, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(frame, KeyboardNavigationMode.Contained);
        AutomationProperties.SetName(frame, title);
        return frame;
    }

    static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

    /// <summary>Confirmacao. O foco inicial e sempre "Manter"; Esc tambem mantem.</summary>
    public Task<bool> Confirm(Func<string> title, Func<UIElement> content, string goKey, bool danger = false) => Open(() =>
        Frame(title(), Scroll(content()),
            Ui.Button("keep", Loc.T("keep"), () => Answer(false)),
            Ui.Button("go", Loc.T(goKey), () => Answer(true), danger ? "Perigo" : "Primario")), "keep");

    public Task Info(Func<string> title, Func<string> text) => Open(() =>
        Frame(title(), Scroll(Ui.Wrap(text())), Ui.Button("keep", Loc.T("ok"), () => Answer(true), "Primario")), "keep");

    /// <summary>Seletor de pasta proprio; nao sai das raizes dadas.</summary>
    public async Task<string?> PickFolder()
    {
        var roots = Data.Roots().Select(PathUtil.Normalize).ToList();
        string? at = roots.Count == 1 ? roots[0] : null;
        var ok = await Open(() =>
        {
            var path = Ui.Line("", 12, "Texto2");
            var list = new ListBox { Height = 240 };
            AutomationProperties.SetAutomationId(list, "list");
            AutomationProperties.SetName(list, Loc.T("pick.title"));
            var up = Ui.Button("pick.up", Loc.T("pick.up"), () => { });
            var use = Ui.Button("go", Loc.T("pick.here"), () => Answer(true), "Primario");
            var none = Ui.Wrap(Loc.T("pick.none"), 12, "Texto2");

            async void Show()
            {
                var here = at;
                path.Text = path.Tag as string ?? here ?? "";
                path.ToolTip = path.Text;
                up.IsEnabled = here is not null && !(roots.Count == 1 && here.Equals(roots[0], StringComparison.OrdinalIgnoreCase));
                use.IsEnabled = here is not null;
                var folders = here is null ? roots : await Task.Run(() => Subfolders(here));
                if (here != at) return;
                list.ItemsSource = folders.Select(f => new Row { Title = here is null ? f : System.IO.Path.GetFileName(f), Tag = f }).ToList();
                none.Visibility = folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            void Enter()
            {
                if (list.SelectedItem is not Row row) return;
                at = (string)row.Tag!;
                Show();
            }
            list.MouseDoubleClick += (_, _) => Enter();
            list.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Enter(); e.Handled = true; } };
            up.Click += (_, _) =>
            {
                at = at is null || roots.Contains(at, StringComparer.OrdinalIgnoreCase) ? null : System.IO.Path.GetDirectoryName(at);
                Show();
            };
            Show();
            var content = Ui.Fill(path.Dock(Dock.Top), none.Dock(Dock.Bottom), list);
            return Frame(Loc.T("pick.title"), content, up, Ui.Button("keep", Loc.T("cancel"), () => Answer(false)), use);
        }, "list");
        return ok ? at : null;
    }

    static List<string> Subfolders(string path)
    {
        try
        {
            var options = new EnumerationOptions { AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
            return Directory.EnumerateDirectories(path, "*", options).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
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
