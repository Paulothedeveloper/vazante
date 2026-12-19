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
        this.settingsBtn.Visibility = Visibility.Hidden;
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
        settingsBtn.Visibility = Visibility.Visible;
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

    static Border Frame(string title, UIElement content, params Button[] buttons) => Frame(title, content, danger: false, width: 520, maxHeight: 560, buttons);

    static Border Frame(string title, UIElement content, bool danger, params Button[] buttons) => Frame(title, content, danger, width: 520, maxHeight: 560, buttons);

    static Border Frame(string title, UIElement content, bool danger, double width, params Button[] buttons) => Frame(title, content, danger, width, maxHeight: 560, buttons);

    static Border Frame(string title, UIElement content, bool danger, double width, double maxHeight, params Button[] buttons)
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
            BorderBrush = Ui.Brush(danger ? "Vermelho" : "Borda"),
            BorderThickness = new(danger ? 2 : 1),
            CornerRadius = new(16),
            Padding = new(24),
            Width = width,
            MaxHeight = maxHeight,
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

    /// <summary>Seletor de pasta estilo Windows Explorer (Acesso rapido, Unidades, Voltar/Avancar/Subir, caminho editavel, busca e Nova pasta).</summary>
    public async Task<string?> PickFolder()
    {
        var roots = Data.Roots().Select(PathUtil.Normalize).ToList();
        var disks = Data.Disks();
        string? at = roots.Count == 1 ? roots[0] : null;
        var back = new Stack<string?>();
        var forward = new Stack<string?>();
        var filterText = "";
        var editingPath = false;
        var creatingFolder = false;
        string? statusMsg = null;
        CancellationTokenSource? sizeCts = null;

        bool IsAllowed(string path)
        {
            var norm = PathUtil.Normalize(path);
            return roots.Any(r => PathUtil.IsInside(norm, r));
        }

        List<(string Label, string Path, string IconKey)> QuickLinks()
        {
            var links = new List<(string, string, string)>();
            if (Data.Sandbox is not null) return links;
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var (key, path) in new (string, string)[]
            {
                ("pick.q.desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
                ("pick.q.downloads", System.IO.Path.Combine(profile, "Downloads")),
                ("pick.q.documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
                ("pick.q.pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
                ("pick.q.videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
            })
            {
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path) && IsAllowed(path))
                    links.Add((Loc.T(key), PathUtil.Normalize(path), "Icon.organize"));
            }
            return links;
        }

        var ok = await Open(() =>
        {
            var w = ActualWidth > 0 ? ActualWidth : Width;
            var h = ActualHeight > 0 ? ActualHeight : Height;
            var dlgWidth = Math.Min(1080, Math.Max(760, w - 48));
            var dlgMaxHeight = Math.Min(700, Math.Max(460, h - 88));
            var listHeight = Math.Clamp(h - 300, 195, 420);

            var backBtn = Ui.IconButton("pick.back", "Icon.back", Loc.T("nav.back"), () => { }, enabled: false);
            var fwdBtn = Ui.IconButton("pick.forward", "Icon.forward", Loc.T("nav.forward"), () => { }, enabled: false);
            var upBtn = Ui.IconButton("pick.up", "Icon.up", Loc.T("pick.up"), () => { }, enabled: false);
            var editBtn = Ui.IconButton("pick.edit", "Icon.edit", Loc.T("nav.editpath"), () => { });
            var addressHost = new ContentControl { Focusable = false, VerticalAlignment = VerticalAlignment.Center };
            var searchBox = new TextBox { Width = 156, Margin = new(6, 0, 0, 0), Tag = Loc.T("pick.filter"), MinHeight = 36 };
            AutomationProperties.SetAutomationId(searchBox, "pick.search");
            AutomationProperties.SetName(searchBox, Loc.T("pick.filter"));

            var navLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            navLeft.Children.Add(backBtn);
            navLeft.Children.Add(fwdBtn);
            navLeft.Children.Add(upBtn);

            var navRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 0, 0) };
            navRight.Children.Add(editBtn);
            navRight.Children.Add(searchBox);

            var topBar = new DockPanel { Margin = new(0, 0, 0, 10) };
            topBar.Children.Add(navLeft.Dock(Dock.Left));
            topBar.Children.Add(navRight.Dock(Dock.Right));
            topBar.Children.Add(addressHost);

            var pickCols = new Cols("col.name", extra: ("col.modified", 172), value: ("col.size", 118));
            var list = new ListBox
            {
                Height = listHeight,
                Tag = pickCols,
            };
            pickCols.Attach(list);
            AutomationProperties.SetAutomationId(list, "list");
            AutomationProperties.SetName(list, Loc.T("pick.title"));

            var none = Ui.Wrap(Loc.T("pick.none"), Ui.Small, "Texto2");
            none.Margin = new(8, 8, 8, 4);
            none.Visibility = Visibility.Collapsed;

            var statusLine = Ui.MonoLine("", Ui.Small, "Texto2", FontWeights.Medium);
            statusLine.Margin = new(0, 8, 0, 0);

            var newFolderRow = new DockPanel { Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
            var newNameBox = new TextBox { MinHeight = 36, FontFamily = Ui.Mono, FontSize = Ui.Small, Tag = Loc.T("pick.new.hint") };
            AutomationProperties.SetAutomationId(newNameBox, "pick.newname");
            var createBtn = Ui.Button("pick.create", Loc.T("pick.create"), () => { });
            createBtn.Margin = new(8, 0, 0, 0);
            var cancelNewBtn = Ui.Button("pick.newcancel", Loc.T("cancel"), () => { creatingFolder = false; newFolderRow.Visibility = Visibility.Collapsed; });
            cancelNewBtn.Margin = new(6, 0, 0, 0);
            var newBtns = new StackPanel { Orientation = Orientation.Horizontal };
            newBtns.Children.Add(createBtn);
            newBtns.Children.Add(cancelNewBtn);
            newFolderRow.Children.Add(newBtns.Dock(Dock.Right));
            newFolderRow.Children.Add(newNameBox);

            var newFolderBtn = Ui.Button("pick.new", Loc.T("pick.new"), () => { });
            var openBtn = Ui.Button("pick.open", Loc.T("st.enter"), () => { });
            var use = Ui.Button("go", Loc.T("pick.here"), () =>
            {
                at = (list.SelectedItem as Row)?.Tag as string ?? at;
                Answer(true);
            }, "Primario");

            var sidebarPanel = new StackPanel { Margin = new(4) };
            sidebarPanel.SizeChanged += (_, _) =>
            {
                var wRow = Math.Max(110, sidebarPanel.ActualWidth - 24);
                foreach (var b in sidebarPanel.Children.OfType<Button>())
                    if (b.Content is DockPanel dp) dp.Width = wRow;
            };
            var sidebarScroll = new ScrollViewer
            {
                Content = sidebarPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Height = listHeight,
            };
            var sidebarBorder = new Border
            {
                Background = Ui.Brush("Fundo"),
                BorderBrush = Ui.Brush("Borda"),
                BorderThickness = new(1),
                CornerRadius = new(12),
                Margin = new(0),
                Child = sidebarScroll,
            };

            var quickLinks = QuickLinks();
            Action? showFn = null;

            void Navigate(string? next, bool recordHistory = true)
            {
                if (next is not null) next = PathUtil.Normalize(next);
                if (string.Equals(at, next, StringComparison.OrdinalIgnoreCase))
                {
                    editingPath = false;
                    showFn?.Invoke();
                    return;
                }
                if (recordHistory)
                {
                    back.Push(at);
                    forward.Clear();
                }
                at = next;
                editingPath = false;
                creatingFolder = false;
                newFolderRow.Visibility = Visibility.Collapsed;
                statusMsg = null;
                filterText = "";
                if (searchBox.Text.Length > 0) searchBox.Text = "";
                showFn?.Invoke();
            }

            void RebuildSidebar()
            {
                sidebarPanel.Children.Clear();

                Button NavBtn(string id, string label, string iconKey, bool active, Action onClick)
                {
                    var btn = Ui.Button(id, label, onClick, "Janela");
                    if (active) btn.Background = Ui.Brush("Realce");
                    var ico = Ui.Icon(iconKey, 15, 1.6);
                    ico.Margin = new(0, 0, 8, 0);
                    var txt = Ui.Line(label, Ui.Small, null, active ? FontWeights.SemiBold : FontWeights.Normal);
                    txt.VerticalAlignment = VerticalAlignment.Center;
                    var row = new DockPanel { Width = Math.Max(110, (sidebarPanel.ActualWidth > 0 ? sidebarPanel.ActualWidth : 176) - 24), LastChildFill = true };
                    row.Children.Add(ico.Dock(Dock.Left));
                    row.Children.Add(txt);
                    btn.Content = row;
                    btn.HorizontalAlignment = HorizontalAlignment.Stretch;
                    btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    btn.Width = double.NaN;
                    btn.Height = 36;
                    btn.MinHeight = 36;
                    btn.Padding = new(8, 2, 8, 2);
                    btn.Margin = new(0, 0, 0, 2);
                    return btn;
                }

                if (roots.Count > 1)
                    sidebarPanel.Children.Add(NavBtn("pick.nav.pc", Loc.T("pick.thispc"), "Icon.pc", at is null, () => Navigate(null)));

                if (quickLinks.Count > 0)
                {
                    var qHead = Ui.Line(Loc.T("pick.quick"), Ui.Small, "Texto2", FontWeights.SemiBold);
                    qHead.Margin = new(8, 6, 4, 4);
                    sidebarPanel.Children.Add(qHead);
                    for (var i = 0; i < quickLinks.Count; i++)
                    {
                        var (lbl, pth, ico) = quickLinks[i];
                        var active = at is not null && at.Equals(pth, StringComparison.OrdinalIgnoreCase);
                        sidebarPanel.Children.Add(NavBtn("pick.nav.q" + i, lbl, ico, active, () => Navigate(pth)));
                    }
                }

                var dHead = Ui.Line(Loc.T("pick.drives"), Ui.Small, "Texto2", FontWeights.SemiBold);
                dHead.Margin = new(8, 8, 4, 4);
                sidebarPanel.Children.Add(dHead);
                for (var i = 0; i < roots.Count; i++)
                {
                    var rootPath = roots[i];
                    var disk = disks.FirstOrDefault(d => PathUtil.Normalize(d.Root).Equals(rootPath, StringComparison.OrdinalIgnoreCase));
                    var label = disk is not null ? Ui.DiskLabel(disk) : (rootPath.Length <= 3 ? rootPath : System.IO.Path.GetFileName(rootPath));
                    var active = at is not null && at.Equals(rootPath, StringComparison.OrdinalIgnoreCase);
                    sidebarPanel.Children.Add(NavBtn("pick.nav.d" + i, label, "Icon.storage", active, () => Navigate(rootPath)));
                }
            }

            void RebuildAddress()
            {
                if (editingPath)
                {
                    var box = new TextBox
                    {
                        Text = at ?? "",
                        Style = Ui.Style("Endereco"),
                        VerticalAlignment = VerticalAlignment.Center,
                        Tag = Loc.T("pick.address.hint"),
                    };
                    AutomationProperties.SetAutomationId(box, "pick.address");
                    AutomationProperties.SetName(box, Loc.T("nav.editpath"));
                    box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
                    box.KeyDown += (_, e) =>
                    {
                        if (e.Key == Key.Enter)
                        {
                            var raw = box.Text.Trim().Trim('"');
                            if (string.IsNullOrWhiteSpace(raw) && roots.Count > 1) { Navigate(null); e.Handled = true; return; }
                            if (Directory.Exists(raw) && IsAllowed(raw)) { Navigate(raw); e.Handled = true; return; }
                            statusMsg = Loc.T("st.path.notfound", raw);
                            editingPath = false;
                            showFn?.Invoke();
                            e.Handled = true;
                        }
                        else if (e.Key == Key.Escape)
                        {
                            editingPath = false;
                            RebuildAddress();
                            e.Handled = true;
                        }
                    };
                    addressHost.Content = box;
                    return;
                }

                var border = new Border
                {
                    Background = Ui.Brush("Fundo"),
                    BorderBrush = Ui.Brush("Borda"),
                    BorderThickness = new(1),
                    CornerRadius = new(10),
                    Padding = new(10, 2, 10, 2),
                    MinHeight = 36,
                    ClipToBounds = true,
                    ToolTip = at ?? Loc.T("pick.thispc"),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                border.MouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount == 2) { editingPath = true; RebuildAddress(); }
                };

                if (at is null)
                {
                    var lbl = Ui.Line(Loc.T("pick.thispc"), Ui.Small, "Texto", FontWeights.SemiBold);
                    lbl.VerticalAlignment = VerticalAlignment.Center;
                    border.Child = lbl;
                }
                else
                {
                    var segments = new List<(string Label, string Path)>();
                    var cur = at;
                    while (!string.IsNullOrWhiteSpace(cur))
                    {
                        var norm = PathUtil.Normalize(cur);
                        var name = System.IO.Path.GetFileName(norm);
                        segments.Add((string.IsNullOrEmpty(name) ? norm : name, norm));
                        if (roots.Contains(norm, StringComparer.OrdinalIgnoreCase)) break;
                        cur = System.IO.Path.GetDirectoryName(norm);
                    }
                    segments.Reverse();

                    var crumbs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    var start = Math.Max(0, segments.Count - 2);
                    if (roots.Count > 1 && segments.Count <= 2)
                    {
                        var pcBtn = Ui.Button("pick.crumb.pc", Loc.T("pick.thispc"), () => Navigate(null), "Crumb");
                        pcBtn.Content = Ui.Line(Loc.T("pick.thispc"), Ui.Small, null, FontWeights.SemiBold);
                        crumbs.Children.Add(pcBtn);
                        crumbs.Children.Add(CrumbArrow());
                    }
                    else if (start > 0)
                    {
                        var rootSeg = segments[0];
                        var rootBtn = Ui.Button("pick.crumb.root", rootSeg.Label, () => Navigate(rootSeg.Path), "Crumb");
                        rootBtn.Content = Ui.Line(rootSeg.Label, Ui.Small, null, FontWeights.SemiBold);
                        crumbs.Children.Add(rootBtn);
                        crumbs.Children.Add(CrumbArrow());
                        if (start > 1)
                        {
                            var dots = Ui.Line("…", Ui.Small, "Texto2", FontWeights.SemiBold);
                            dots.VerticalAlignment = VerticalAlignment.Center;
                            crumbs.Children.Add(dots);
                            crumbs.Children.Add(CrumbArrow());
                        }
                    }
                    for (var i = start; i < segments.Count; i++)
                    {
                        var (segLabel, segPath) = segments[i];
                        if (i == segments.Count - 1)
                        {
                            var last = Ui.Line(segLabel, Ui.Small, "Texto", FontWeights.SemiBold);
                            last.VerticalAlignment = VerticalAlignment.Center;
                            last.Margin = new(4, 0, 0, 0);
                            last.MaxWidth = 240;
                            crumbs.Children.Add(last);
                        }
                        else
                        {
                            var btn = Ui.Button("pick.crumb." + i, segLabel, () => Navigate(segPath), "Crumb");
                            var txt = Ui.Line(segLabel, Ui.Small, null, FontWeights.SemiBold);
                            txt.MaxWidth = 140;
                            btn.Content = txt;
                            crumbs.Children.Add(btn);
                            crumbs.Children.Add(CrumbArrow());
                        }
                    }
                    border.Child = crumbs;
                }
                addressHost.Content = border;
            }

            void UpdateSelectionState()
            {
                var chosenPath = (list.SelectedItem as Row)?.Tag as string ?? at;
                use.IsEnabled = chosenPath is not null;
                openBtn.IsEnabled = list.SelectedItem is Row { Tag: string };
                newFolderBtn.IsEnabled = at is not null && Data.Sandbox is null && !KnownLocations.IsProtectedSystemPath(at);
                if (statusMsg is not null)
                {
                    statusLine.Text = statusMsg;
                    statusLine.Foreground = Ui.Brush("RecBad");
                }
                else
                {
                    statusLine.Text = chosenPath is not null ? Loc.T("pick.selected", chosenPath) : Loc.T("pick.thispc.hint");
                    statusLine.Foreground = Ui.Brush("Texto2");
                }
                statusLine.ToolTip = statusLine.Text;
            }

            async void Show()
            {
                sizeCts?.Cancel();
                sizeCts?.Dispose();
                sizeCts = new CancellationTokenSource();
                var ct = sizeCts.Token;

                var here = at;
                backBtn.IsEnabled = back.Count > 0;
                fwdBtn.IsEnabled = forward.Count > 0;
                upBtn.IsEnabled = here is not null && !(roots.Count == 1 && here.Equals(roots[0], StringComparison.OrdinalIgnoreCase));
                RebuildSidebar();
                RebuildAddress();

                List<Row> rows;
                if (here is null)
                {
                    rows = roots.Select(r =>
                    {
                        var disk = disks.FirstOrDefault(d => PathUtil.Normalize(d.Root).Equals(r, StringComparison.OrdinalIgnoreCase));
                        return new Row
                        {
                            Title = disk is not null ? Ui.DiskLabel(disk) : r,
                            Icon = FileIcons.Drive(),
                            IconWidth = FileIcons.FolderWidth,
                            Extra = disk?.Format ?? "",
                            Value = disk is not null ? Loc.T("pick.free", Loc.Bytes(disk.Free)) : "",
                            SortValue = disk?.Free ?? 0,
                            Tag = r,
                        };
                    }).ToList();
                }
                else
                {
                    var folders = await Task.Run(() => Subfolders(here), ct);
                    if (here != at || ct.IsCancellationRequested) return;
                    rows = folders.Select(f =>
                    {
                        DateTime? dt = null;
                        try { dt = Directory.GetLastWriteTimeUtc(f); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        return new Row
                        {
                            Title = System.IO.Path.GetFileName(f),
                            Icon = FileIcons.Folder(),
                            IconWidth = FileIcons.FolderWidth,
                            Extra = dt is { } d ? Loc.Date(d) : "",
                            SortExtra = dt?.Ticks ?? 0,
                            Value = "…",
                            Tag = f,
                        };
                    }).ToList();
                }

                list.ItemsSource = rows;
                list.Items.Filter = item => string.IsNullOrWhiteSpace(filterText)
                    || (item is Row r && r.Title.Contains(filterText, StringComparison.CurrentCultureIgnoreCase));
                none.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdateSelectionState();

                if (here is not null && rows.Count > 0)
                {
                    var batch = rows.ToList();
                    _ = Task.Run(() =>
                    {
                        foreach (var row in batch)
                        {
                            if (ct.IsCancellationRequested) break;
                            if (row.Tag is not string dirPath) continue;
                            var (bytes, capped) = MeasureFolderQuick(dirPath, ct);
                            if (ct.IsCancellationRequested) break;
                            var text = capped ? ">" + Loc.Bytes(bytes) : Loc.Bytes(bytes);
                            Dispatcher.BeginInvoke(() => { if (!ct.IsCancellationRequested) row.SetValue(text, bytes); });
                        }
                    }, ct);
                }
            }

            showFn = Show;

            void EnterSelected()
            {
                if (list.SelectedItem is Row { Tag: string next }) Navigate(next);
            }

            void GoUp()
            {
                if (at is null) return;
                if (roots.Contains(at, StringComparer.OrdinalIgnoreCase))
                {
                    if (roots.Count > 1) Navigate(null);
                    return;
                }
                var parent = System.IO.Path.GetDirectoryName(at);
                Navigate(parent is not null && IsAllowed(parent) ? parent : (roots.Count > 1 ? null : roots[0]));
            }

            void DoCreateFolder()
            {
                if (at is null) return;
                var name = newNameBox.Text.Trim();
                if (!FileOps.IsValidFileName(name))
                {
                    statusMsg = Loc.T("fop.err.InvalidName");
                    UpdateSelectionState();
                    return;
                }
                var full = System.IO.Path.Combine(at, name);
                if (Directory.Exists(full) || File.Exists(full))
                {
                    statusMsg = Loc.T("fop.err.AlreadyExists");
                    UpdateSelectionState();
                    return;
                }
                try
                {
                    Directory.CreateDirectory(full);
                    creatingFolder = false;
                    newFolderRow.Visibility = Visibility.Collapsed;
                    Navigate(full);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    statusMsg = Loc.T("fop.err.AccessDenied");
                    UpdateSelectionState();
                }
            }

            backBtn.Click += (_, _) => { if (back.Count > 0) { forward.Push(at); Navigate(back.Pop(), recordHistory: false); } };
            fwdBtn.Click += (_, _) => { if (forward.Count > 0) { back.Push(at); Navigate(forward.Pop(), recordHistory: false); } };
            upBtn.Click += (_, _) => GoUp();
            editBtn.Click += (_, _) => { editingPath = !editingPath; RebuildAddress(); };
            openBtn.Click += (_, _) => EnterSelected();
            newFolderBtn.Click += (_, _) =>
            {
                creatingFolder = !creatingFolder;
                newFolderRow.Visibility = creatingFolder ? Visibility.Visible : Visibility.Collapsed;
                if (creatingFolder) { newNameBox.Text = ""; newNameBox.Focus(); }
            };
            createBtn.Click += (_, _) => DoCreateFolder();
            newNameBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { DoCreateFolder(); e.Handled = true; }
                else if (e.Key == Key.Escape) { creatingFolder = false; newFolderRow.Visibility = Visibility.Collapsed; e.Handled = true; }
            };

            searchBox.TextChanged += (_, _) =>
            {
                filterText = searchBox.Text;
                list.Items.Filter = item => string.IsNullOrWhiteSpace(filterText)
                    || (item is Row r && r.Title.Contains(filterText, StringComparison.CurrentCultureIgnoreCase));
            };

            list.SelectionChanged += (_, _) => UpdateSelectionState();
            list.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left) EnterSelected(); };
            list.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { EnterSelected(); e.Handled = true; }
                else if (e.Key == Key.Back) { GoUp(); e.Handled = true; }
                else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Left && back.Count > 0) { forward.Push(at); Navigate(back.Pop(), recordHistory: false); e.Handled = true; }
                else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Right && forward.Count > 0) { back.Push(at); Navigate(forward.Pop(), recordHistory: false); e.Handled = true; }
                else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Up) { GoUp(); e.Handled = true; }
                else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.L) { editingPath = true; RebuildAddress(); e.Handled = true; }
            };
            Ui.AttachContextMenu(list, row =>
            {
                if (row?.Tag is not string targetPath) return null;
                var menu = new ContextMenu();
                menu.Items.Add(Ui.MenuAction(Loc.T("st.enter"), () => Navigate(targetPath)));
                menu.Items.Add(Ui.MenuAction(Loc.T("pick.here"), () => { at = targetPath; Answer(true); }));
                menu.Items.Add(new Separator());
                menu.Items.Add(Ui.MenuAction(Loc.T("copy.path"), () => Ui.TryCopyText(targetPath)));
                return menu;
            });

            Show();

            var rightWell = new Border
            {
                Background = Ui.Brush("Fundo"),
                BorderBrush = Ui.Brush("Borda"),
                BorderThickness = new(1),
                CornerRadius = new(12),
                Padding = new(4),
                Child = Ui.Fill(none.Dock(Dock.Bottom), list),
            };
            var split = new Grid();
            split.ColumnDefinitions.Add(new() { Width = new GridLength(188), MinWidth = 148, MaxWidth = 320 });
            split.ColumnDefinitions.Add(new() { Width = new GridLength(8) });
            split.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            split.Children.Add(sidebarBorder);

            var splitter = new GridSplitter
            {
                Width = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Stretch,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                ResizeDirection = GridResizeDirection.Columns,
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeWE,
                Focusable = false,
                IsTabStop = false,
            };
            Grid.SetColumn(splitter, 1);
            split.Children.Add(splitter);

            Grid.SetColumn(rightWell, 2);
            split.Children.Add(rightWell);

            var content = Ui.Fill(topBar.Dock(Dock.Top), newFolderRow.Dock(Dock.Bottom), statusLine.Dock(Dock.Bottom), split);
            return Frame(Loc.T("pick.title"), content, danger: false, width: dlgWidth, maxHeight: dlgMaxHeight, newFolderBtn, openBtn, Ui.Button("keep", Loc.T("cancel"), () => Answer(false)), use);
        }, "list");
        sizeCts?.Cancel();
        sizeCts?.Dispose();
        return ok ? at : null;
    }

    static (long Bytes, bool Capped) MeasureFolderQuick(string folder, CancellationToken ct)
    {
        const int maxFiles = 20_000;
        long total = 0;
        int seen = 0;
        try
        {
            var opts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", opts))
            {
                if (ct.IsCancellationRequested) break;
                try { total += file.Length; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (++seen >= maxFiles) return (total, true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (total, false);
    }

    static UIElement CrumbArrow()
    {
        var sep = Ui.Icon("Icon.crumb", 12, 1.8);
        sep.Stroke = Ui.Brush("Texto2");
        sep.Margin = new(1, 0, 1, 0);
        return sep;
    }

    /// <summary>Seletor de arquivo proprio no tema do Vazante (sem dialogo nativo do Windows).</summary>
    public async Task<string?> PickFile(string title, IReadOnlySet<string>? allowedExtensions = null)
    {
        var roots = Data.Roots().Select(PathUtil.Normalize).ToList();
        var disks = Data.Disks();
        string? at = roots.Count == 1 ? roots[0] : null;
        string? chosenFile = null;
        var filterText = "";

        bool IsAllowed(string path)
        {
            var norm = PathUtil.Normalize(path);
            return roots.Any(r => PathUtil.IsInside(norm, r));
        }

        bool MatchesExt(string file) =>
            allowedExtensions is null || allowedExtensions.Contains(System.IO.Path.GetExtension(file));

        var ok = await Open(() =>
        {
            var w = ActualWidth > 0 ? ActualWidth : Width;
            var h = ActualHeight > 0 ? ActualHeight : Height;
            var dlgWidth = Math.Min(960, Math.Max(720, w - 64));
            var dlgMaxHeight = Math.Min(680, Math.Max(460, h - 88));
            var listHeight = Math.Clamp(h - 300, 195, 400);

            var upBtn = Ui.IconButton("pickf.up", "Icon.up", Loc.T("pick.up"), () => { }, enabled: false);
            var pathLine = Ui.MonoLine("", Ui.Small, "Texto", FontWeights.Medium);
            pathLine.VerticalAlignment = VerticalAlignment.Center;
            pathLine.Margin = new(8, 0, 8, 0);
            var searchBox = new TextBox { Width = 170, Margin = new(6, 0, 0, 0), Tag = Loc.T("pick.filter"), MinHeight = 36 };
            AutomationProperties.SetAutomationId(searchBox, "pickf.search");

            var topBar = new DockPanel { Margin = new(0, 0, 0, 10) };
            topBar.Children.Add(upBtn.Dock(Dock.Left));
            topBar.Children.Add(searchBox.Dock(Dock.Right));
            topBar.Children.Add(pathLine);

            var cols = new Cols("col.name", extra: ("col.modified", 160), value: ("col.size", 110));
            var list = new ListBox { Height = listHeight, Tag = cols };
            cols.Attach(list);
            AutomationProperties.SetAutomationId(list, "list");
            AutomationProperties.SetName(list, title);

            var pickBtn = Ui.Button("go", Loc.T("ok"), () =>
            {
                if ((list.SelectedItem as Row)?.Tag is string p && File.Exists(p))
                {
                    chosenFile = p;
                    Answer(true);
                }
            }, "Primario", enabled: false);

            void Fill()
            {
                list.Items.Clear();
                chosenFile = null;
                pickBtn.IsEnabled = false;
                upBtn.IsEnabled = at is not null && roots.Count > 1 || (at is not null && !roots.Any(r => r.Equals(at, StringComparison.OrdinalIgnoreCase)));
                pathLine.Text = at ?? Loc.T("pick.thispc");

                if (at is null)
                {
                    foreach (var r in roots)
                    {
                        var disk = disks.FirstOrDefault(d => PathUtil.Normalize(d.Root).Equals(r, StringComparison.OrdinalIgnoreCase));
                        var lbl = disk is not null && !string.IsNullOrWhiteSpace(disk.Label) ? $"{r} ({disk.Label})" : r;
                        list.Items.Add(new Row { Title = lbl, Icon = FileIcons.Folder(), IconWidth = 22, IconHeight = 20, Value = disk is not null ? Loc.Bytes(disk.Total) : "", Tag = r });
                    }
                    return;
                }

                foreach (var dir in Subfolders(at))
                {
                    var name = System.IO.Path.GetFileName(dir);
                    if (filterText.Length > 0 && !name.Contains(filterText, StringComparison.CurrentCultureIgnoreCase)) continue;
                    list.Items.Add(new Row { Title = name, Icon = FileIcons.Folder(), IconWidth = 22, IconHeight = 20, Extra = "", Value = "", Tag = dir });
                }
                try
                {
                    var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint };
                    foreach (var file in Directory.EnumerateFiles(at, "*", opts).Order(StringComparer.CurrentCultureIgnoreCase))
                    {
                        if (!MatchesExt(file)) continue;
                        var name = System.IO.Path.GetFileName(file);
                        if (filterText.Length > 0 && !name.Contains(filterText, StringComparison.CurrentCultureIgnoreCase)) continue;
                        var fi = new FileInfo(file);
                        list.Items.Add(new Row
                        {
                            Title = name,
                            Icon = FileIcons.ForFile(name),
                            IconWidth = 24,
                            IconHeight = 20,
                            Extra = Loc.Date(fi.LastWriteTimeUtc),
                            Value = Loc.Bytes(fi.Length),
                            Tag = file,
                        });
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }

            upBtn.Click += (_, _) =>
            {
                if (at is null) return;
                if (roots.Any(r => r.Equals(at, StringComparison.OrdinalIgnoreCase)))
                    at = roots.Count > 1 ? null : at;
                else
                {
                    var parent = System.IO.Path.GetDirectoryName(at.TrimEnd('\\'));
                    at = !string.IsNullOrWhiteSpace(parent) && IsAllowed(parent) ? PathUtil.Normalize(parent) : (roots.Count > 1 ? null : roots[0]);
                }
                filterText = "";
                searchBox.Text = "";
                Fill();
            };

            searchBox.TextChanged += (_, _) => { filterText = searchBox.Text.Trim(); Fill(); };

            list.SelectionChanged += (_, _) =>
            {
                pickBtn.IsEnabled = (list.SelectedItem as Row)?.Tag is string p && File.Exists(p);
            };
            list.MouseDoubleClick += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Left || (list.SelectedItem as Row)?.Tag is not string p) return;
                if (Directory.Exists(p) && IsAllowed(p))
                {
                    at = PathUtil.Normalize(p);
                    filterText = "";
                    searchBox.Text = "";
                    Fill();
                }
                else if (File.Exists(p))
                {
                    chosenFile = p;
                    Answer(true);
                }
            };

            Fill();
            var content = Ui.Fill(topBar.Dock(Dock.Top), list);
            return Frame(title, content, danger: false, width: dlgWidth, maxHeight: dlgMaxHeight, Ui.Button("keep", Loc.T("cancel"), () => Answer(false)), pickBtn);
        }, "list");

        return ok ? chosenFile : null;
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
