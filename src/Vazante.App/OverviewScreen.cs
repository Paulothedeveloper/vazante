using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Vazante.Core;

namespace Vazante.App;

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
