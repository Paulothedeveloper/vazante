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

/// <summary>Dialogos proprios do app (confirmar, avisar, escolher pasta).</summary>
internal sealed partial class Shell
{
    // ---- dialogos ----

    public bool DialogOpen => dialog is not null;

    void ShowOverlay(UIElement content)
    {
        var opening = overlay.Visibility != Visibility.Visible || !overlay.IsHitTestVisible;
        overlay.BeginAnimation(OpacityProperty, null);
        overlay.IsHitTestVisible = true;
        overlay.Children.Clear();
        overlay.Children.Add(new Rectangle { Fill = Ui.Brush("Scrim") });
        overlay.Children.Add(content);
        overlay.Visibility = Visibility.Visible;
        if (opening)
        {
            Ui.Enter(overlay, Animate, 0);
            Ui.Enter(content, Animate, 12);
        }
        body.IsEnabled = banner.IsEnabled = false;
        this.language.Visibility = Visibility.Hidden;
        this.theme.Visibility = Visibility.Hidden;
    }

    Task<bool> Open(Func<UIElement> build, string focus)
    {
        if (dialog is not null) return Task.FromResult(false);
        var content = build(); // antes de marcar o dialogo: se falhar, o app nao fica travado
        var answer = dialog = new TaskCompletionSource<bool>();
        var before = Keyboard.FocusedElement as FrameworkElement;
        dialogBuilder = build;
        ShowOverlay(content);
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
        body.IsEnabled = banner.IsEnabled = true;
        language.Visibility = Visibility.Visible;
        theme.Visibility = Visibility.Visible;
        Dismiss();
        answer?.TrySetResult(value);
    }

    /// <summary>Saida animada do dialogo: some e so depois sai da arvore.</summary>
    void Dismiss()
    {
        var finished = false;
        System.Windows.Threading.DispatcherTimer? guard = null;
        void Gone()
        {
            if (finished) return;
            finished = true;
            guard?.Stop();
            if (dialog is not null) return; // outro dialogo abriu no meio da saida
            overlay.Visibility = Visibility.Collapsed;
            overlay.Children.Clear();
        }
        if (!Animate) { Gone(); return; }
        overlay.IsHitTestVisible = false;
        // A saida nao pode ser clicada nem receber teclado.
        foreach (var child in overlay.Children.OfType<UIElement>()) child.IsEnabled = false;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120)) { EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseIn } };
        fade.Completed += (_, _) => Gone();
        guard = new() { Interval = TimeSpan.FromMilliseconds(150) };
        guard.Tick += (_, _) => Gone();
        guard.Start();
        overlay.BeginAnimation(OpacityProperty, fade);
    }

    static Border Frame(string title, UIElement content, params Button[] buttons) => Frame(title, content, danger: false, width: 520, buttons);

    static Border Frame(string title, UIElement content, bool danger, params Button[] buttons) => Frame(title, content, danger, width: 520, buttons);

    static Border Frame(string title, UIElement content, bool danger, double width, params Button[] buttons)
    {
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 16, -8, -8) };
        foreach (var b in buttons) actions.Children.Add(b);
        var heading = Ui.Wrap(title, Ui.Block);
        heading.FontWeight = FontWeights.SemiBold;
        heading.Margin = new(0, 0, 0, 16);
        var panel = Ui.Fill(heading.Dock(Dock.Top), actions.Dock(Dock.Bottom), content);
        var frame = new Border
        {
            Background = Ui.Brush("Painel"),
            BorderBrush = Ui.Brush(danger ? "Vermelho" : "BordaControle"),
            BorderThickness = new(danger ? 2 : 1),
            CornerRadius = new(12),
            Padding = new(24),
            Width = width,
            MaxHeight = 520,
            Margin = new(16),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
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
        Frame(title(), Scroll(content()), danger,
            Ui.Button("keep", Loc.T("keep"), () => Answer(false)),
            Ui.Button("go", Loc.T(goKey), () => Answer(true), danger ? "Perigo" : "Primario")), "keep");

    public Task Info(Func<string> title, Func<string> text) => Open(() =>
        Frame(title(), Scroll(Ui.Wrap(text())), Ui.Button("keep", Loc.T("ok"), () => Answer(true), "Primario")), "keep");

    public Task Info(Func<string> title, Func<UIElement> content) => Open(() =>
        Frame(title(), Scroll(content()), Ui.Button("keep", Loc.T("ok"), () => Answer(true), "Primario")), "keep");

    public Task InfoWide(Func<string> title, Func<UIElement> content) => Open(() =>
        Frame(title(), Scroll(content()), danger: false, width: 680, Ui.Button("keep", Loc.T("ok"), () => Answer(true), "Primario")), "keep");

    /// <summary>Dialogo de entrada de texto (ex.: Renomear arquivo/pasta). Enter confirma, Esc cancela.</summary>
    public async Task<string?> PromptText(Func<string> title, Func<string> prompt, string initialValue, string goKey)
    {
        var current = initialValue;
        var ok = await Open(() =>
        {
            var stack = new StackPanel();
            var label = Ui.Wrap(prompt(), Ui.Small, "Texto2");
            label.Margin = new(0, 0, 0, 10);
            stack.Children.Add(label);
            var box = new TextBox
            {
                Text = current,
                FontFamily = Ui.Mono,
                FontSize = Ui.Small,
                Padding = new(10, 6, 10, 6),
                MinHeight = 40,
            };
            AutomationProperties.SetAutomationId(box, "prompt.input");
            AutomationProperties.SetName(box, title());
            box.TextChanged += (_, _) => current = box.Text;
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { current = box.Text; Answer(true); e.Handled = true; }
            };
            box.Loaded += (_, _) =>
            {
                var dot = current.LastIndexOf('.');
                box.Focus();
                if (dot > 0) box.Select(0, dot);
                else box.SelectAll();
            };
            stack.Children.Add(box);
            return Frame(title(), stack, danger: false, width: 520,
                Ui.Button("keep", Loc.T("cancel"), () => Answer(false)),
                Ui.Button("go", Loc.T(goKey), () => { current = box.Text; Answer(true); }, "Primario"));
        }, "prompt.input");
        return ok ? current : null;
    }

    /// <summary>Seletor de pasta proprio; nao sai das raizes dadas.</summary>
    public async Task<string?> PickFolder()
    {
        var roots = Data.Roots().Select(PathUtil.Normalize).ToList();
        string? at = roots.Count == 1 ? roots[0] : null;
        var ok = await Open(() =>
        {
            var path = Ui.MonoLine("", Ui.Small, "Texto2");
            var list = new ListBox { Height = 216, Tag = new Cols() };
            AutomationProperties.SetAutomationId(list, "list");
            AutomationProperties.SetName(list, Loc.T("pick.title"));
            var up = Ui.Button("pick.up", Loc.T("pick.up"), () => { });
            var use = Ui.Button("go", Loc.T("pick.here"), () => { at = (list.SelectedItem as Row)?.Tag as string ?? at; Answer(true); }, "Primario");
            // Pasta destacada e a que vale: "usar esta" nunca devolve a de cima por engano.
            list.SelectionChanged += (_, _) => use.IsEnabled = at is not null || list.SelectedItem is not null;
            var none = Ui.Wrap(Loc.T("pick.none"), Ui.Small, "Texto2");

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
            path.Margin = new(0, 0, 0, 8);
            // As linhas tem a cor do painel: dentro do dialogo elas assentam sobre o fundo.
            var well = new Border { Background = Ui.Brush("Fundo"), BorderBrush = Ui.Brush("Borda"), BorderThickness = new(1), CornerRadius = new(8), Padding = new(4), Child = list };
            var content = Ui.Fill(path.Dock(Dock.Top), none.Dock(Dock.Bottom), well);
            return Frame(Loc.T("pick.title"), content, danger: false, width: 560, up, Ui.Button("keep", Loc.T("cancel"), () => Answer(false)), use);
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
}
