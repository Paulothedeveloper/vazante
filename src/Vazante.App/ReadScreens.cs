using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Vazante.Core;

namespace Vazante.App;

// Telas somente leitura: Visao geral, Armazenamento, Desempenho, Atividade.

internal sealed class OverviewScreen(Shell shell) : Screen(shell)
{
    public override string Id => "overview";

    sealed record Snapshot(IReadOnlyList<Disk> Disks, long? Caches, long? Recycle, long? Quarantine);
    Snapshot? data;

    public override void Shown()
    {
        if (Loading) return;
        Notice = null; // o aviso aqui e so da leitura anterior
        _ = Refresh();
    }

    Task Refresh() => Load(async ct =>
    {
        var disks = await Task.Run(Data.Disks, ct);
        // Uma parte que falha nao derruba a tela: aparece como "parcial".
        async Task<long?> Part(Func<Task<long>> read)
        {
            try { return await read(); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                CrashLog.Write(Data.Env, e);
                Notice = new(() => Loc.T("error", Loc.Reason(Describe(e))), Failed: true);
                return null;
            }
        }
        var caches = await Part(async () => (await Data.Caches(ct)).Sum(p => p.Bytes));
        var recycle = await Part(async () => (await Data.Recycled(ct)).Sum(i => i.Size));
        var quarantine = await Part(() => Task.Run(() => Data.Batches().Where(b => b.Kind == BatchKind.Quarantine).Sum(b => b.Bytes), ct));
        return new Snapshot(disks, caches, recycle, quarantine);
    }, s => data = s);

    protected override IEnumerable<UIElement> Toolbar() => [Ui.Button("refresh", Loc.T("refresh"), () => { Notice = null; _ = Refresh(); })];

    protected override UIElement Body()
    {
        if (data is null || data.Disks.Count == 0) return Ui.Empty(Loc.T("ov.empty"));
        var stack = new StackPanel();
        stack.Children.Add(Heading(Loc.T("ov.disks")));
        var disks = new WrapPanel();
        foreach (var d in data.Disks)
        {
            var used = d.Total > 0 ? 1 - (double)d.Free / d.Total : 0;
            var name = d.Label.Length > 0 ? $"{d.Root} {d.Label}" : d.Root;
            var free = Loc.T("ov.free", Loc.Bytes(d.Free), Loc.Bytes(d.Total));
            var column = new StackPanel { Width = 152, Margin = new(0, 0, 24, 16) };
            column.Children.Add(new Tide(used, $"{name}, {free}", Shell.Animate));
            column.Children.Add(Ui.Line(name, weight: FontWeights.Medium));
            column.Children.Add(Ui.Wrap(free, 12, "Texto2"));
            disks.Children.Add(column);
        }
        stack.Children.Add(disks);
        stack.Children.Add(Heading(Loc.T("ov.canfree")));
        stack.Children.Add(Free(Loc.T("ov.caches"), data.Caches, "cleanup"));
        stack.Children.Add(Free(Loc.T("ov.recycle"), data.Recycle, "recycle"));
        stack.Children.Add(Free(Loc.T("ov.quarantine"), data.Quarantine, "cleanup"));
        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    }

    static TextBlock Heading(string text)
    {
        var heading = Ui.Line(text, 15, weight: FontWeights.SemiBold);
        heading.Margin = new(0, 4, 0, 8);
        return heading;
    }

    UIElement Free(string label, long? bytes, string area)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = new GridLength(120) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(200) });
        var name = Ui.Line(label);
        name.VerticalAlignment = VerticalAlignment.Center;
        var value = Ui.Line(bytes is null ? "-" : Loc.Bytes(bytes.Value), weight: FontWeights.SemiBold);
        value.TextAlignment = TextAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        var go = Ui.Button($"go.{area}", Loc.T("ov.go", Loc.T("nav." + area)), () => Shell.Go(area));
        go.HorizontalAlignment = HorizontalAlignment.Right;
        go.Margin = new(0);
        go.MinWidth = 184;
        Grid.SetColumn(value, 1);
        Grid.SetColumn(go, 2);
        row.Children.Add(name);
        row.Children.Add(value);
        row.Children.Add(go);
        return new Border { BorderBrush = Ui.Brush("Linha"), BorderThickness = new(0, 1, 0, 0), Padding = new(0, 8, 12, 8), Child = row };
    }
}

internal sealed class StorageScreen(Shell shell) : Screen(shell)
{
    const int Depth = 4;
    public override string Id => "storage";

    ScanResult? result;
    readonly Stack<DirNode> parents = new();
    DirNode? node;
    bool largest;
    IReadOnlyList<string>? roots;

    public override void Shown()
    {
        if (roots is null) _ = LoadRoots();
    }

    async Task LoadRoots()
    {
        roots = await Task.Run(Data.Roots);
        if (Shell.Current == this && !Loading) Render();
    }

    public Task Scan(string path) => Load(ct =>
    {
        var progress = new Progress<ScanProgress>(p => SetProgress(() => Loc.T("scanning", Loc.Number(p.Files), Loc.Bytes(p.Bytes))));
        return SystemInfo.ScanAsync(path, 500, Depth, progress, ct);
    }, r =>
    {
        result = r;
        node = r.Root;
        parents.Clear();
        Notice = r.Cancelled ? new(() => Loc.T("st.partial")) : null;
    }, abandon: false);

    async Task Pick()
    {
        if (await Shell.PickFolder() is { } folder) await Scan(folder);
    }

    ListBox? list;
    Button? enter;

    protected override IEnumerable<UIElement> Toolbar()
    {
        foreach (var root in roots ?? [])
            yield return Ui.Button("scan." + root, Loc.T("st.scan", Short(root)), () => { _ = Scan(root); });
        yield return Ui.Button("st.folder", Loc.T("st.folder"), () => { _ = Pick(); });
        if (result is null) yield break;
        yield return Ui.Tab("st.tree", Loc.T("st.tree"), "st", !largest, () => Switch(false));
        var last = Ui.Tab("st.largest", Loc.T("st.largest"), "st", largest, () => Switch(true));
        last.Margin = new(0, 0, 16, 8); // o respiro fica depois da aba: se a barra quebrar, a linha nova nao entra recuada
        yield return last;
        if (largest) yield break;
        yield return Ui.Button("st.up", Loc.T("st.up"), () => { node = parents.Pop(); Render(); }, enabled: parents.Count > 0);
        yield return enter = Ui.Button("st.enter", Loc.T("st.enter"), Enter, enabled: false);
    }

    static string Short(string root) => root.Length <= 3 ? root : Path.GetFileName(PathUtil.Normalize(root));

    void Switch(bool value)
    {
        largest = value;
        Shell.Dispatcher.BeginInvoke(Render);
    }

    void Enter()
    {
        if (list?.SelectedItem is not Row { Tag: DirNode child }) return;
        // O motor guarda so os primeiros niveis: abaixo deles, analisa a pasta de novo.
        if (child.Children.Count == 0 && parents.Count + 1 >= Depth) { _ = Scan(child.Path); return; }
        parents.Push(node!);
        node = child;
        Render();
        Shell.Focus("list");
    }

    protected override UIElement Body()
    {
        if (result is null || node is null) return Ui.Empty(Loc.T("st.empty"));
        if (result.Root.Files == 0) return Ui.Empty(Loc.T("st.nothing"));
        var where = Ui.Line($"{node.Path}  ({Loc.Bytes(node.Bytes)}, {Loc.T("files", Loc.Number(node.Files))})", 12, "Texto2");
        where.Margin = new(0, 0, 0, 8);

        if (largest)
        {
            list = Ui.List(Loc.T("st.largest"), result.Largest.Select(f => new Row
            {
                Title = Path.GetFileName(f.Path),
                Detail = Path.GetDirectoryName(f.Path) ?? "",
                Value = Loc.Bytes(f.Size),
                Extra = Loc.Date(f.ModifiedUtc),
            }).ToList());
            return Ui.Fill(where.Dock(Dock.Top), list);
        }

        var total = Math.Max(node.Bytes, 1);
        var rows = node.Children.Select(c => new Row
        {
            Title = c.Name,
            Value = Loc.Bytes(c.Bytes),
            Extra = Loc.T("files", Loc.Number(c.Files)),
            Fraction = (double)c.Bytes / total,
            Tag = c,
        }).ToList();
        var loose = node.Bytes - node.Children.Sum(c => c.Bytes);
        var looseFiles = node.Files - node.Children.Sum(c => c.Files);
        if (looseFiles > 0)
            rows.Add(new Row { Title = Loc.T("st.loose"), Value = Loc.Bytes(loose), Extra = Loc.T("files", Loc.Number(looseFiles)), Fraction = (double)loose / total });

        var map = new TideMap(node.Children.Select(c => (c.Name, c.Bytes)).Append((Loc.T("st.loose"), loose)), Loc.T("st.map", node.Name));
        map.Margin = new(0, 0, 0, 8);
        list = Ui.List(Loc.T("st.tree"), rows);
        var current = list;
        current.SelectionChanged += (_, _) => { if (enter is not null) enter.IsEnabled = current.SelectedItem is Row { Tag: DirNode }; };
        current.MouseDoubleClick += (_, _) => Enter();
        current.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Enter();
            else if (e.Key == Key.Back && parents.Count > 0) { node = parents.Pop(); Render(); Shell.Focus("list"); }
            else return;
            e.Handled = true;
        };
        return Ui.Fill(where.Dock(Dock.Top), map.Dock(Dock.Top), current);
    }
}

internal sealed class PerformanceScreen(Shell shell) : Screen(shell)
{
    public override string Id => "performance";

    (MemoryInfo Memory, IReadOnlyList<ProcessInfo> Processes)? data;

    public override void Shown() { if (!Loading) _ = Refresh(); }

    Task Refresh() => Load(ct => Task.Run(() => (Data.Memory(), Data.Processes()), ct), d => data = d);

    protected override IEnumerable<UIElement> Toolbar() => [Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); })];

    protected override UIElement Body()
    {
        if (data is not { } d || d.Processes.Count == 0) return Ui.Empty(Loc.T("pf.empty"));
        var used = d.Memory.Total - d.Memory.Available;
        var label = Loc.T("pf.memory", Loc.Bytes(used), Loc.Bytes(d.Memory.Total), d.Memory.LoadPercent);
        var gauge = new StackPanel { Width = 152, Margin = new(0, 0, 24, 0) };
        gauge.Children.Add(new Tide((double)used / Math.Max(d.Memory.Total, 1), label, Shell.Animate));
        gauge.Children.Add(Ui.Wrap(label, 12, "Texto2"));
        var top = Math.Max(d.Processes[0].WorkingSet, 1);
        var list = Ui.List(Loc.T("nav.performance"), d.Processes.Select(p => new Row
        {
            Title = p.Name,
            Value = Loc.Bytes(p.WorkingSet),
            Extra = "PID " + p.Id,
            Fraction = (double)p.WorkingSet / top,
        }).ToList());
        return Ui.Fill(gauge.Dock(Dock.Left), list);
    }
}

internal sealed class ActivityScreen(Shell shell) : Screen(shell)
{
    public override string Id => "activity";

    IReadOnlyList<ActivityRecord>? data;

    public override void Shown() { if (!Loading) _ = Refresh(); }

    Task Refresh() => Load(ct => Task.Run(Data.Activity, ct), d => data = d);

    protected override IEnumerable<UIElement> Toolbar() => [Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); })];

    protected override UIElement Body()
    {
        if (data is null || data.Count == 0) return Ui.Empty(Loc.T("ac.empty"));
        const string uninstaller = "desinstalador: ";
        return Ui.List(Loc.T("nav.activity"), data.Select(r => new Row
        {
            Title = r.Action.StartsWith(uninstaller) ? Loc.T("act.desinstalador", r.Action[uninstaller.Length..]) : Loc.T("act." + r.Action),
            Detail = $"{Loc.T("area." + r.Area)}: {Loc.T("ac.counts", Loc.Number(r.Done), Loc.Number(r.Skipped))}",
            Value = Loc.Bytes(r.Bytes),
            Extra = Loc.Date(r.Utc),
        }).ToList());
    }
}
