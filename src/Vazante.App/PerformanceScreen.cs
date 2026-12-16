using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Vazante.Core;

namespace Vazante.App;

internal sealed class PerformanceScreen(Shell shell) : Screen(shell)
{
    public override string Id => "performance";

    const long HeavyBytes = 100L << 20;

    (MemoryInfo Memory, IReadOnlyList<ProcessInfo> Processes)? data;
    string filter = "";
    string tab = "all";
    IconViewSize iconSize = Settings.LoadPrefs(shell.Data.Env).DefaultIconSize;
    bool live;
    DispatcherTimer? timer;
    ListBox? list;
    Button? liveBtn, detailsBtn, killBtn, treeBtn, prioBtn, trimBtn, openBtn;

    internal void ApplySavedPrefs()
    {
        var next = Settings.LoadPrefs(Data.Env).DefaultIconSize;
        if (iconSize == next) return;
        iconSize = next;
        if (Shell.Current == this) Render();
    }

    internal void SetIconSize(IconViewSize next)
    {
        if (iconSize == next) return;
        iconSize = next;
        Render();
    }

    public override void Shown()
    {
        if (!Loading) _ = Refresh();
    }

    Task Refresh() => Load(ct => Task.Run(() => (Data.Memory(), Data.Processes()), ct), d => data = d);

    async Task SilentTick()
    {
        if (!live || Loading || Shell.Busy || Shell.DialogOpen || Shell.Current != this) return;
        var selectedPid = Selected?.Id;
        try
        {
            var next = await Task.Run(() => (Data.Memory(), Data.Processes()));
            if (!live || Shell.Current != this) return;
            data = next;
            Render();
            if (selectedPid is { } pid && list is not null)
                list.SelectedItem = list.Items.Cast<Row>().FirstOrDefault(r => r.Tag is ProcessInfo p && p.Id == pid);
        }
        catch (Exception) { }
    }

    void ToggleLive()
    {
        if (live) StopLive();
        else
        {
            live = true;
            timer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick -= OnTick;
            timer.Tick += OnTick;
            timer.Start();
        }
        if (liveBtn is not null)
        {
            var label = Loc.T(live ? "pf.pause" : "pf.live");
            liveBtn.Content = label;
            AutomationProperties.SetName(liveBtn, label);
        }
    }

    void OnTick(object? sender, EventArgs e) => _ = SilentTick();

    void StopLive()
    {
        live = false;
        timer?.Stop();
    }

    Button Again(string? style = null) => Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); }, style);

    bool Any => data is { Processes.Count: > 0 };

    protected override IEnumerable<UIElement> Tabs()
    {
        if (!Any) yield break;
        yield return Ui.Tab("pf.f.all", Loc.T("filter.all"), "pff", tab == "all", () => SetTab("all"), "Modo");
        yield return Ui.Tab("pf.f.apps", Loc.T("pf.f.apps"), "pff", tab == "apps", () => SetTab("apps"), "Modo");
        yield return Ui.Tab("pf.f.heavy", Loc.T("pf.f.heavy"), "pff", tab == "heavy", () => SetTab("heavy"), "Modo");
        yield return Ui.Tab("pf.f.system", Loc.T("pf.f.system"), "pff", tab == "system", () => SetTab("system"), "Modo");
        yield return Ui.BuildViewSizeMenu("pf.view", iconSize, SetIconSize);
    }

    void SetTab(string next)
    {
        if (tab == next) return;
        tab = next;
        if (list is not null) list.Items.Filter = Matches;
        Update();
    }

    protected override IEnumerable<UIElement> Toolbar()
    {
        if (!Any) yield break;
        var box = Ui.Search(Loc.T("pf.search"), filter, text => { filter = text; if (list is not null) list.Items.Filter = Matches; Update(); });
        box.Width = 220;
        yield return box;
        yield return Again();
        yield return liveBtn = Ui.Button("pf.live", Loc.T(live ? "pf.pause" : "pf.live"), ToggleLive);
        yield return detailsBtn = Ui.Button("pf.details", Loc.T("pf.details"), () => { _ = ShowDetails(); });
        yield return killBtn = Ui.Button("pf.kill", Loc.T("pf.kill"), () => { _ = KillSelected(false); }, "Perigo");
        yield return treeBtn = Ui.Button("pf.killtree", Loc.T("pf.killtree"), () => { _ = KillSelected(true); }, "Perigo");
        yield return prioBtn = BuildPriorityMenu();
        yield return trimBtn = Ui.Button("pf.trim", Loc.T("pf.trim"), TrimSelected);
        yield return openBtn = Ui.Button("pf.open", Loc.T("pf.open"), OpenFolder);
        Update();
    }

    Button BuildPriorityMenu()
    {
        var menu = new ContextMenu();
        (string Key, ProcessPriorityClass Value)[] options =
        [
            ("pf.prio.idle", ProcessPriorityClass.Idle),
            ("pf.prio.below", ProcessPriorityClass.BelowNormal),
            ("pf.prio.normal", ProcessPriorityClass.Normal),
            ("pf.prio.above", ProcessPriorityClass.AboveNormal),
        ];
        foreach (var (key, val) in options)
        {
            var item = new MenuItem { Header = Loc.T(key), Tag = val };
            item.Click += (_, _) => ApplyPriority(val, Loc.T(key));
            menu.Items.Add(item);
        }
        Button? btn = null;
        btn = Ui.Button("pf.prio", Loc.T("pf.prio"), () =>
        {
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        });
        btn.ContextMenu = menu;
        return btn;
    }

    ProcessInfo? Selected => (list?.SelectedItem as Row)?.Tag as ProcessInfo;

    IReadOnlyList<ProcessInfo> SelectedProcesses() =>
        list?.SelectedItems.OfType<Row>().Select(r => r.Tag).OfType<ProcessInfo>().ToList() ?? [];

    static bool IsActionable(ProcessInfo p) =>
        ProcessControl.Classify(p) is ProcessSafety.SafeUser or ProcessSafety.ElevatedOrProtected;

    void Update()
    {
        if (detailsBtn is null) return;
        var chosen = SelectedProcesses();
        var single = chosen.Count == 1 ? chosen[0] : null;
        var actionable = chosen.Where(IsActionable).ToList();
        var canAct = actionable.Count > 0 && !Shell.Busy && Data.Sandbox is null;

        detailsBtn.Offer(single is not null && !Shell.Busy);
        killBtn!.Offer(canAct);
        treeBtn!.Offer(single is not null && IsActionable(single) && !Shell.Busy && Data.Sandbox is null);
        prioBtn!.Offer(single is not null && IsActionable(single) && !Shell.Busy && Data.Sandbox is null);
        trimBtn!.Offer(chosen.Any(p => p.Id > 4) && !Shell.Busy && Data.Sandbox is null);
        openBtn!.Offer(single is { ExecutablePath.Length: > 0 } && Data.Sandbox is null && !Shell.Busy);
    }

    bool Matches(object item)
    {
        if (item is not Row { Tag: ProcessInfo p } row) return false;
        if (tab == "apps" && (p.IsSystem || ProcessControl.IsCriticalSystemName(p.Name, p.Id))) return false;
        if (tab == "heavy" && p.WorkingSet < HeavyBytes) return false;
        if (tab == "system" && !p.IsSystem && !ProcessControl.IsCriticalSystemName(p.Name, p.Id)) return false;
        return string.IsNullOrWhiteSpace(filter)
            || row.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || row.Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || row.Info.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || (p.Publisher is { } pub && pub.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            || (p.WindowTitle is { } wt && wt.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
    }

    static string ShortType(ProcessInfo p) => ProcessControl.Classify(p) switch
    {
        ProcessSafety.Self => Loc.T("pf.type.self"),
        ProcessSafety.CriticalSystem => Loc.T("pf.f.system"),
        ProcessSafety.ElevatedOrProtected => Loc.T("pf.type.admin"),
        _ => !string.IsNullOrWhiteSpace(p.WindowTitle) ? Loc.T("pf.type.app") : Loc.T("pf.type.bg"),
    };

    protected override UIElement Body()
    {
        list = null;
        if (data is not { } d || d.Processes.Count == 0) return Ui.Empty(Loc.T("pf.empty"), Again("Primario"));
        var used = d.Memory.Total - d.Memory.Available;
        var label = Loc.T("pf.memory", Loc.Bytes(used), Loc.Bytes(d.Memory.Total), d.Memory.LoadPercent);
        var caption = Ui.MonoLine(label, Ui.Small, "Texto", FontWeights.Medium);
        caption.Margin = new(0, 0, 0, 4);
        var bar = new ProgressBar { Value = Math.Clamp(d.Memory.LoadPercent / 100.0, 0, 1), Height = 8, Margin = new(0, 0, 0, 6) };
        AutomationProperties.SetName(bar, label);
        var heavyCount = d.Processes.Count(p => p.WorkingSet >= HeavyBytes);
        var sub = Ui.MonoLine(Loc.T("pf.summary", Loc.Number(d.Processes.Count), Loc.Number(heavyCount), Loc.Bytes(d.Memory.Available)), Ui.Small, "Texto2", FontWeights.Medium);
        sub.Margin = new(0, 0, 0, 10);

        var head = new StackPanel();
        head.Children.Add(caption);
        head.Children.Add(bar);
        head.Children.Add(sub);

        var (iw, ih) = Ui.IconDimensions(iconSize, false, squareApp: true);
        list = Ui.List(Loc.T("nav.performance"), d.Processes.Select(p => new Row
        {
            Title = p.Name,
            Icon = ProgramIcons.ForExecutable(p.Name, p.ExecutablePath, Data.Sandbox is null),
            IconWidth = iw,
            IconHeight = ih,
            Detail = ShortType(p),
            Info = p.Id.ToString(),
            InfoFont = Ui.Mono,
            Extra = $"{p.CpuSeconds.ToString("0.0", Loc.Culture)} s",
            Value = Loc.Bytes(p.WorkingSet),
            SortInfo = p.Id,
            SortExtra = (long)(p.CpuSeconds * 1000),
            SortValue = p.WorkingSet,
            Tag = p,
        }).ToList(), new Cols("col.process", detail: ("col.type", 156), info: ("col.pid", 88), extra: ("col.cpu", 96), value: ("col.memory", 124)), multiSelect: true);
        Ui.ApplyIconView(list, iconSize);
        list.Items.Filter = Matches;
        list.SelectionChanged += (_, _) => Update();
        list.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left && Selected is not null) _ = ShowDetails(); };
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && SelectedProcesses().Any(IsActionable) && Data.Sandbox is null && !Shell.Busy)
            {
                _ = KillSelected(false);
                e.Handled = true;
            }
        };
        Ui.AttachContextMenu(list, BuildContextMenu);
        Update();
        return Ui.Fill(head.Dock(Dock.Top), list);
    }

    internal ContextMenu? BuildContextMenu(Row? row)
    {
        var chosen = SelectedProcesses();
        if (chosen.Count == 0 && row?.Tag is ProcessInfo fallback) chosen = [fallback];
        if (chosen.Count == 0) return null;

        var menu = new ContextMenu();
        var single = chosen.Count == 1 ? chosen[0] : null;
        var actionable = chosen.Where(IsActionable).ToList();
        var canReal = !Shell.Busy && Data.Sandbox is null;

        if (single is not null)
        {
            menu.Items.Add(Ui.MenuAction(Loc.T("pf.details"), () => { _ = ShowDetails(); }, !Shell.Busy));
            if (!string.IsNullOrWhiteSpace(single.ExecutablePath))
            {
                menu.Items.Add(Ui.MenuAction(Loc.T("pf.open"), OpenFolder, canReal));
                menu.Items.Add(Ui.MenuAction(Loc.T("copy.path"), () => CopyPath(single.ExecutablePath)));
            }
            menu.Items.Add(new Separator());
        }

        var trimLabel = chosen.Count > 1 ? Loc.T("pf.trim.multi", Loc.Number(chosen.Count)) : Loc.T("pf.trim");
        menu.Items.Add(Ui.MenuAction(trimLabel, TrimSelected, canReal && chosen.Any(p => p.Id > 4)));

        if (single is not null && IsActionable(single))
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.MenuAction(Loc.T("pf.prio") + ": " + Loc.T("pf.prio.below"), () => ApplyPriority(ProcessPriorityClass.BelowNormal, Loc.T("pf.prio.below")), canReal));
            menu.Items.Add(Ui.MenuAction(Loc.T("pf.prio") + ": " + Loc.T("pf.prio.normal"), () => ApplyPriority(ProcessPriorityClass.Normal, Loc.T("pf.prio.normal")), canReal));
            menu.Items.Add(Ui.MenuAction(Loc.T("pf.prio") + ": " + Loc.T("pf.prio.above"), () => ApplyPriority(ProcessPriorityClass.AboveNormal, Loc.T("pf.prio.above")), canReal));
        }

        if (actionable.Count > 0)
        {
            menu.Items.Add(new Separator());
            var killLabel = actionable.Count > 1 ? Loc.T("pf.kill.multi", Loc.Number(actionable.Count)) : Loc.T("pf.kill");
            menu.Items.Add(Ui.MenuAction(killLabel, () => { _ = KillSelected(false); }, canReal, danger: true));
            if (single is not null && IsActionable(single))
                menu.Items.Add(Ui.MenuAction(Loc.T("pf.killtree"), () => { _ = KillSelected(true); }, canReal, danger: true));
        }

        return menu;
    }

    void CopyPath(string path)
    {
        if (Ui.TryCopyText(path))
        {
            Notice = new(() => Loc.T("copied"));
            Render();
        }
    }

    static string FormatDetail(ProcessInfo p)
    {
        var desc = p.Description ?? p.WindowTitle;
        if (!string.IsNullOrWhiteSpace(desc) && !string.IsNullOrWhiteSpace(p.Publisher) && !desc.Contains(p.Publisher, StringComparison.OrdinalIgnoreCase))
            return $"{desc} ({p.Publisher})";
        if (!string.IsNullOrWhiteSpace(desc)) return desc;
        if (!string.IsNullOrWhiteSpace(p.Publisher)) return p.Publisher;
        return p.IsSystem ? Loc.T("pf.f.system") : "";
    }

    internal async Task ShowDetails()
    {
        if (Selected is not { } p) return;
        await Shell.Info(() => $"{p.Name} (PID {p.Id})", () => BuildDetails(p));
    }

    static UIElement BuildDetails(ProcessInfo p)
    {
        var stack = new StackPanel();
        var what = FormatDetail(p);
        var whatLine = Ui.Wrap(Loc.T("pf.det.what", string.IsNullOrWhiteSpace(what) ? Loc.T("pf.det.unknown") : what));
        whatLine.Margin = new(0, 0, 0, 8);
        stack.Children.Add(whatLine);

        if (!string.IsNullOrWhiteSpace(p.WindowTitle))
        {
            var winLine = Ui.Wrap(Loc.T("pf.det.window", p.WindowTitle), Ui.Small, "Texto2");
            winLine.Margin = new(0, 0, 0, 8);
            stack.Children.Add(winLine);
        }

        if (!string.IsNullOrWhiteSpace(p.ExecutablePath))
        {
            var pathLine = Ui.Wrap(Loc.T("pf.det.path", p.ExecutablePath), Ui.Small, "Texto2");
            pathLine.FontFamily = Ui.Mono;
            pathLine.Margin = new(0, 0, 0, 8);
            stack.Children.Add(pathLine);
        }

        var stats = Ui.Wrap(Loc.T("pf.det.stats",
            p.Id.ToString(), Loc.Bytes(p.WorkingSet),
            $"{Loc.Number(p.Threads)} / {p.CpuSeconds.ToString("0.0", Loc.Culture)} s", p.Priority), Ui.Small, "Texto");
        stats.FontFamily = Ui.Mono;
        stats.Margin = new(0, 4, 0, 8);
        stack.Children.Add(stats);

        if (p.StartedUtc is { } started)
        {
            var stLine = Ui.Wrap(Loc.T("pf.det.started", Loc.Date(started)), Ui.Small, "Texto2");
            stLine.Margin = new(0, 0, 0, 12);
            stack.Children.Add(stLine);
        }

        var safety = ProcessControl.Classify(p);
        var (safeKey, safeColor) = safety switch
        {
            ProcessSafety.SafeUser => ("pf.safe.user", "RecGood"),
            ProcessSafety.ElevatedOrProtected => ("pf.safe.elevated", "RecPartial"),
            ProcessSafety.Self => ("pf.safe.self", "Texto2"),
            _ => ("pf.safe.system", "RecBad"),
        };
        var badge = new Border
        {
            Background = Ui.Brush("Fundo"),
            BorderBrush = Ui.Brush("BordaControle"),
            BorderThickness = new(1),
            CornerRadius = new(8),
            Padding = new(12),
            Child = Ui.Wrap(Loc.T(safeKey), Ui.Small, safeColor),
        };
        stack.Children.Add(badge);
        return stack;
    }

    internal async Task KillSelected(bool entireTree)
    {
        var targets = SelectedProcesses().Where(IsActionable).ToList();
        if (targets.Count == 0) return;

        if (targets.Count == 1)
        {
            var p = targets[0];
            var bodyKey = entireTree ? "pf.killtree.body" : "pf.kill.body";
            var ok = await Shell.Confirm(
                () => Loc.T("pf.kill.title", p.Name),
                () => Ui.Wrap(entireTree ? Loc.T(bodyKey, p.Name, p.Id.ToString()) : Loc.T(bodyKey, p.Name, p.Id.ToString(), Loc.Bytes(p.WorkingSet))),
                entireTree ? "pf.killtree" : "pf.kill",
                danger: true);
            if (!ok) return;

            var res = Data.KillProcess(p, entireTree);
            Notice = res.Ok
                ? new(() => Loc.T("pf.killed", p.Name, Loc.Bytes(res.BytesFreed)))
                : new(() => Loc.T("error", Loc.Reason(res.Reason ?? "acesso negado")), Failed: true);
            await Refresh();
            return;
        }

        var totalBytes = targets.Sum(t => t.WorkingSet);
        var okMulti = await Shell.Confirm(
            () => Loc.T("pf.kill.multi.title", Loc.Number(targets.Count)),
            () => Ui.Wrap(Loc.T("pf.kill.multi.body", Loc.Number(targets.Count), Loc.Bytes(totalBytes))),
            "pf.kill",
            danger: true);
        if (!okMulti) return;

        int closed = 0;
        long freed = 0;
        foreach (var p in targets)
        {
            var r = Data.KillProcess(p, false);
            if (r.Ok) { closed++; freed += r.BytesFreed; }
        }
        Notice = closed > 0
            ? new(() => Loc.T("pf.killed.multi", Loc.Number(closed), Loc.Bytes(freed)))
            : new(() => Loc.T("error", Loc.Reason("acesso negado")), Failed: true);
        await Refresh();
    }

    void ApplyPriority(ProcessPriorityClass prio, string label)
    {
        if (Selected is not { } p) return;
        var res = Data.SetProcessPriority(p, prio);
        Notice = res.Ok
            ? new(() => Loc.T("pf.prio.done", p.Name, label))
            : new(() => Loc.T("error", Loc.Reason(res.Reason ?? "acesso negado")), Failed: true);
        _ = Refresh();
    }

    void TrimSelected()
    {
        var targets = SelectedProcesses().Where(p => p.Id > 4).ToList();
        if (targets.Count == 0) return;
        if (targets.Count == 1)
        {
            var p = targets[0];
            var res = Data.TrimProcessRam(p);
            Notice = res.Ok
                ? new(() => Loc.T("pf.trimmed", p.Name, Loc.Bytes(res.BytesFreed)))
                : new(() => Loc.T("error", Loc.Reason(res.Reason ?? "acesso negado")), Failed: true);
            _ = Refresh();
            return;
        }
        int okCount = 0;
        long freed = 0;
        foreach (var p in targets)
        {
            var res = Data.TrimProcessRam(p);
            if (res.Ok) { okCount++; freed += res.BytesFreed; }
        }
        Notice = okCount > 0
            ? new(() => Loc.T("pf.trimmed.multi", Loc.Number(okCount), Loc.Bytes(freed)))
            : new(() => Loc.T("error", Loc.Reason("acesso negado")), Failed: true);
        _ = Refresh();
    }

    void OpenFolder()
    {
        if (Selected is not { ExecutablePath: { Length: > 0 } path } || Data.Sandbox is not null || !File.Exists(path)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch (Exception) { }
    }

    public override void Dispose()
    {
        StopLive();
        base.Dispose();
    }
}
