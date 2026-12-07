using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Vazante.Core;

namespace Vazante.App;

// Telas somente leitura: Visao geral, Armazenamento, Desempenho, Atividade.

/// <summary>Onde esta o peso: mapa de blocos da unidade e, ao lado, o que da para liberar.</summary>
internal sealed class OverviewScreen(Shell shell) : Screen(shell)
{
    public override string Id => "overview";
    protected override string Title => Loc.T("ov.title");
    protected override string? Description => null;

    /// <summary>Cor do bloco e da tinta por categoria; a ordem e a de <see cref="Category"/>.</summary>
    static readonly (string Key, string Color, string Ink)[] Kinds =
    [
        ("system", "Texto", "Painel"), ("programs", "Musgo", "Texto"), ("games", "Cobre", "Tinta"),
        ("videos", "Ambar", "Tinta"), ("images", "Areia", "Tinta"), ("documents", "Folha", "Tinta"),
        ("audio", "Capim", "Tinta"), ("archives", "Barro", "Tinta"), ("other", "Salvia", "Tinta"),
    ];

    IReadOnlyList<Disk> disks = [];
    string? selected;
    IReadOnlyList<CachePreview>? caches;
    long? recycle, quarantine;
    bool measured, measuring;
    CancellationTokenSource? sides, scan;
    readonly Dictionary<string, ScanResult> scans = [];
    string? scanning;
    int changes;
    ScanProgress? seen;
    TextBlock? status;

    internal override bool Pending => measuring || scanning is not null;

    public override void Shown()
    {
        if (Loading) return;
        Notice = null; // o aviso aqui e so da leitura anterior
        _ = Refresh();
    }

    // As unidades aparecem na hora; o resto chega em segundo plano.
    Task Refresh() => Load(ct => Task.Run(Data.Disks, ct), found =>
    {
        disks = found;
        // Depois de uma operacao que mexeu no disco, o mapa antigo nao vale.
        if (changes != Shell.Changes)
        {
            scan?.Cancel(); // a analise em andamento contou o disco de antes
            scan = null;
            scanning = null;
            scans.Clear();
        }
        changes = Shell.Changes;
        if (!disks.Any(d => d.Root == selected)) selected = disks.Count > 0 ? disks[0].Root : null;
        _ = Measure();
        if (selected is { } root && !scans.ContainsKey(root)) _ = Analyze(root);
    });

    async Task Measure()
    {
        sides?.Cancel();
        var mine = sides = new CancellationTokenSource();
        var ct = mine.Token;
        measuring = true;
        // Uma parte que falha nao derruba a tela: aparece como "nao lido".
        async Task Part(Func<Task> read, Action failed)
        {
            try { await read(); }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (ct.IsCancellationRequested) return;
                failed();
                CrashLog.Write(Data.Env, e);
                Notice = new(() => Loc.T("error", Loc.Reason(Describe(e))), Failed: true);
            }
        }
        await Part(async () => caches = await Data.Caches(ct), () => caches = null);
        await Part(async () => recycle = (await Data.Recycled(ct)).Sum(i => i.Size), () => recycle = null);
        await Part(async () => quarantine = await Task.Run(() => Data.Batches().Where(b => b.Kind == BatchKind.Quarantine).Sum(b => b.Bytes), ct), () => quarantine = null);
        if (sides != mine) return;
        measuring = false;
        measured = true;
        Redraw();
    }

    async Task Analyze(string root)
    {
        if (scanning == root) return;
        scan?.Cancel();
        var mine = scan = new CancellationTokenSource();
        scanning = root;
        seen = null;
        Redraw();
        try
        {
            var progress = new Progress<ScanProgress>(p =>
            {
                if (scan != mine || scanning is null) return;
                seen = p;
                if (status is not null) status.ToolTip = status.Text = Progressing();
            });
            var result = await Data.Scan(root, progress, mine.Token);
            if (scan == mine) scans[root] = result;
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (scan != mine) return;
            CrashLog.Write(Data.Env, e);
            Notice = new(() => Loc.T("error", Loc.Reason(Describe(e))), Failed: true);
        }
        if (scan != mine) return;
        scanning = null;
        Redraw();
    }

    string Progressing() => seen is null ? Loc.T("loading") : Loc.T("scanning", Loc.Number(seen.Files), Loc.Bytes(seen.Bytes));

    /// <summary>Clicar num bloco leva a Armazenamento, aproveitando a analise pronta.</summary>
    void Inspect(string root)
    {
        var done = scans.GetValueOrDefault(root);
        if (scanning == root)
        {
            scan?.Cancel();
            scan = null;
            scanning = null;
        }
        Shell.Go("storage");
        var storage = (StorageScreen)Shell.Current;
        if (done is not null) storage.Show(done);
        else _ = storage.Scan(root);
    }

    static string Label(Disk d)
    {
        var name = d.Root.TrimEnd('\\');
        if (name.Length > 3) name = System.IO.Path.GetFileName(name);
        return d.Label.Length > 0 ? $"{name} {d.Label}" : name;
    }

    protected override UIElement Body()
    {
        if (disks.Count == 0 || selected is null) return Ui.Empty(Loc.T("ov.empty"));
        var disk = disks.First(d => d.Root == selected);

        var pills = new WrapPanel();
        foreach (var d in disks)
        {
            var label = Label(d);
            var pill = Ui.Tab("disk." + d.Root, label.Length > 18 ? label[..17].TrimEnd() + "…" : label, "disk", d.Root == selected, () =>
            {
                selected = d.Root;
                Shell.Dispatcher.BeginInvoke(() =>
                {
                    if (!scans.ContainsKey(d.Root)) _ = Analyze(d.Root);
                    Swap();
                });
            });
            pill.ToolTip = $"{label}: {Loc.T("ov.free", Loc.Bytes(d.Free), Loc.Bytes(d.Total))}";
            pills.Children.Add(pill);
        }
        var chooser = new ScrollViewer { Content = pills, MaxHeight = 96, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

        var result = scans.GetValueOrDefault(selected);
        var busy = scanning == selected;
        var used = Math.Max(disk.Total - disk.Free, 0);

        var line = busy ? Progressing()
            : result is null ? Loc.T("ov.notscanned")
            : result.Cancelled ? Loc.T("ov.partial")
            : result.Unreadable > 0 ? Loc.T("ov.unreadable", Loc.Number(result.Unreadable))
            : Loc.T("ov.scanned", Loc.Number(result.Root.Files), Loc.Bytes(result.Categories.Sum()));
        status = Ui.Line(line, Ui.Small, "Texto2");
        status.VerticalAlignment = VerticalAlignment.Center;
        var action = busy
            ? Ui.Button("ov.cancel", Loc.T("cancel"), () => scan?.Cancel())
            : Ui.Button("ov.scan", Loc.T("analyze"), () => { Notice = null; scans.Remove(disk.Root); _ = Measure(); _ = Analyze(disk.Root); });
        action.Margin = new(12, 0, 0, 0);
        var bar = Ui.Fill(action.Dock(Dock.Right), status);
        bar.Margin = new(0, 0, 0, 8);
        var top = new StackPanel();
        top.Children.Add(chooser);
        top.Children.Add(bar);
        if (busy)
        {
            var progress = new ProgressBar { IsIndeterminate = Shell.Animate, Margin = new(0, 0, 0, 8) };
            System.Windows.Automation.AutomationProperties.SetName(progress, Loc.T("loading"));
            top.Children.Add(progress);
        }

        void Click() => Inspect(disk.Root);
        var tiles = new List<Tile>();
        if (result is null || busy) tiles.Add(new("map.used", Loc.T("ov.used"), used, "Musgo", "Texto", Click));
        else
        {
            for (var i = 0; i < Kinds.Length; i++)
                tiles.Add(new("map." + Kinds[i].Key, Loc.T("kind." + Kinds[i].Key), result.Categories[i], Kinds[i].Color, Kinds[i].Ink, Click));
            // O que o disco diz que esta ocupado e a varredura nao somou aparece como tal.
            tiles.Add(new("map.unread", Loc.T(result.Cancelled ? "kind.pending" : "kind.unread"), used - result.Categories.Sum(), "Borda", "Texto", Click));
        }
        tiles.Add(new("map.free", Loc.T("kind.free"), disk.Free, null, "Texto", Click));
        var map = new Treemap(tiles, Loc.T("st.map", Label(disk)));
        // Aviso com detalhes ocupa o lugar das unidades: o mapa nao pode ficar espremido.
        return Notice?.Details is null ? Ui.Fill(top.Dock(Dock.Top), map) : map;
    }

    protected override UIElement? Aside()
    {
        if (disks.Count == 0) return null;
        long? Sum(Func<string, bool> match) => caches?.Where(p => match(p.Def.Id)).Sum(p => p.Bytes);
        static bool Temp(string id) => id is "temp" or "crashdumps";
        static bool Browser(string id) => id.StartsWith("chrome-") || id.StartsWith("edge-");
        static bool Shader(string id) => id is "d3d" or "nvidia";
        (string Key, long? Bytes, string Area, string Color)[] all =
        [
            ("recycle", recycle, "recycle", "Ambar"),
            ("temp", Sum(Temp), "cleanup", "Cobre"),
            ("browsers", Sum(Browser), "cleanup", "Areia"),
            ("shaders", Sum(Shader), "cleanup", "Salvia"),
            ("tools", Sum(id => !Temp(id) && !Browser(id) && !Shader(id)), "cleanup", "Musgo"),
            ("quarantine", quarantine, "cleanup", "Texto"),
        ];

        var rows = new StackPanel();
        foreach (var item in all.Where(i => !measured || i.Bytes is null or > 0))
        {
            var value = item.Bytes is { } b ? Loc.Bytes(b) : Loc.T(measured ? "ov.unreadshort" : "ov.measuring");
            var name = Loc.T("free." + item.Key);
            var detail = Loc.T("free." + item.Key + ".detail");
            var swatch = new Border { Width = 20, Height = 20, CornerRadius = new(5), Background = Ui.Brush(item.Color), VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 2, 12, 0) };
            var number = Ui.Line(value, Ui.Body, "Texto", FontWeights.Bold);
            number.VerticalAlignment = VerticalAlignment.Top;
            number.Margin = new(12, 0, 0, 0);
            var words = new StackPanel();
            words.Children.Add(Ui.Fill(number.Dock(Dock.Right), Ui.Line(name, Ui.Body, "Texto", FontWeights.Bold)));
            words.Children.Add(Ui.Line(detail, Ui.Small, "Texto2"));
            var area = item.Area;
            var row = Ui.Button("free." + item.Key, name, () => Shell.Go(area), "Item");
            row.Content = Ui.Fill(swatch.Dock(Dock.Left), words);
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.Margin = new(0);
            System.Windows.Automation.AutomationProperties.SetName(row, $"{name}, {value}");
            rows.Children.Add(row);
        }
        if (rows.Children.Count == 0) rows.Children.Add(Ui.Wrap(Loc.T("ov.nothing"), Ui.Body, "Texto2"));

        var total = (recycle ?? 0) + (quarantine ?? 0) + (caches?.Sum(p => p.Bytes) ?? 0);
        var title = Ui.Line(Loc.T("ov.canfree"), Ui.Lead, "Texto", FontWeights.SemiBold);
        var figure = new Viewbox
        {
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = measured ? Loc.Bytes(total) : Loc.T("ov.measuring"), FontSize = Ui.Figure, FontWeight = FontWeights.ExtraBold, Foreground = Ui.Brush("Ambar") },
        };
        var caveat = Ui.Wrap(Loc.T("ov.caveat"), Ui.Small, "Texto2");
        caveat.Margin = new(0, 0, 0, 12);
        var head = new StackPanel();
        head.Children.Add(title);
        head.Children.Add(figure);
        head.Children.Add(caveat);

        var review = Ui.Button("ov.review", Loc.T("ov.review"), () => Shell.Go("cleanup"), "Primario");
        review.MinHeight = 56;
        review.FontSize = Ui.Lead;
        review.Margin = new(0, 12, 0, 0);

        var list = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        return new Border
        {
            Background = Ui.Brush("Painel"),
            CornerRadius = new(12, 0, 0, 0),
            Padding = new(24, 20, 24, 20),
            Child = Ui.Fill(head.Dock(Dock.Top), review.Dock(Dock.Bottom), list),
        };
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
    }, Apply, abandon: false);

    /// <summary>Mostra uma analise pronta (a da Visao geral ou a pedida aqui).</summary>
    public void Show(ScanResult r)
    {
        Abandon();
        Apply(r);
        Redraw();
    }

    void Apply(ScanResult r)
    {
        result = r;
        node = r.Root;
        parents.Clear();
        Notice = r.Cancelled ? new(() => Loc.T("st.partial")) : null;
    }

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
        Shell.Dispatcher.BeginInvoke(Swap);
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
        var where = Ui.Line($"{node.Path}  ({Loc.Bytes(node.Bytes)}, {Loc.T("files", Loc.Number(node.Files))})", Ui.Small, "Texto2");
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

        list = Ui.List(Loc.T("st.tree"), rows);
        var map = Map(node, loose, list);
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
        // Aviso com detalhes ocupa o lugar do mapa: a lista nao pode ficar espremida.
        return Notice?.Details is null ? Ui.Fill(where.Dock(Dock.Top), map.Dock(Dock.Top), current) : Ui.Fill(where.Dock(Dock.Top), current);
    }

    static readonly (string Color, string Ink)[] Shades = [("Ambar", "Tinta"), ("Musgo", "Texto"), ("Cobre", "Tinta"), ("Salvia", "Tinta"), ("Areia", "Tinta"), ("Capim", "Tinta")];

    // As maiores pastas em blocos; clicar marca a linha da lista e entra na pasta.
    Treemap Map(DirNode folder, long loose, ListBox rows)
    {
        var biggest = folder.Children.OrderByDescending(c => c.Bytes).ToList();
        var tiles = biggest.Take(Shades.Length).Select((c, i) => new Tile("map." + i, c.Name, c.Bytes, Shades[i].Color, Shades[i].Ink, () =>
        {
            rows.SelectedItem = rows.Items.Cast<Row>().First(r => ReferenceEquals(r.Tag, c));
            Enter();
        })).ToList();
        tiles.Add(new("map.rest", Loc.T("st.rest"), biggest.Skip(Shades.Length).Sum(c => c.Bytes), "Realce", "Texto"));
        tiles.Add(new("map.loose", Loc.T("st.loose"), loose, "Borda", "Texto"));
        return new Treemap(tiles, Loc.T("st.map", folder.Name), compact: true) { Height = 132, Margin = new(0, 0, 0, 8) };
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
        var gauge = new StackPanel { Margin = new(0, 0, 0, 8) };
        var caption = Ui.Line(label, Ui.Small, "Texto2");
        caption.Margin = new(0, 0, 0, 8);
        gauge.Children.Add(caption);
        gauge.Children.Add(new Treemap(
        [
            new("pf.used", Loc.T("ov.used"), used, "Ambar", "Tinta"),
            new("pf.free", Loc.T("kind.free"), d.Memory.Available, null, "Texto"),
        ], label, compact: true) { Height = 72 });
        var top = Math.Max(d.Processes[0].WorkingSet, 1);
        var list = Ui.List(Loc.T("nav.performance"), d.Processes.Select(p => new Row
        {
            Title = p.Name,
            Value = Loc.Bytes(p.WorkingSet),
            Extra = "PID " + p.Id,
            Fraction = (double)p.WorkingSet / top,
        }).ToList());
        return Notice?.Details is null ? Ui.Fill(gauge.Dock(Dock.Top), list) : list;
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
