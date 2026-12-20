using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Vazante.Core;

namespace Vazante.App;

/// <summary>Onde esta o peso (Atlas de Mares): mapa contiguo em largura total, barra de capacidade e dock "Da para liberar".</summary>
internal sealed class OverviewScreen(Shell shell) : Screen(shell)
{
    public override string Id => "overview";

    /// <summary>Cor do bloco e da tinta por categoria (Atlas de Mares); a ordem e a de <see cref="Category"/>.</summary>
    static readonly (string Key, string Color, string Ink)[] Kinds =
    [
        ("system",    "CatSystem",    "CatInkOnDark"),
        ("programs",  "CatPrograms",  "CatInkOnDark"),
        ("games",     "CatGames",     "CatInkOnDark"),
        ("videos",    "CatVideos",    "CatInkOnLight"),
        ("images",    "CatImages",    "CatInkOnLight"),
        ("documents", "CatDocuments", "CatInkOnLight"),
        ("audio",     "CatAudio",     "CatInkOnLight"),
        ("archives",  "CatArchives",  "CatInkOnDark"),
        ("other",     "CatOther",     "CatInkOnDark"),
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

    /// <summary>Clicar num bloco leva direto ao destino real da categoria em Armazenamento (nunca despeja sempre na raiz geral).</summary>
    void Inspect(string root, Category? category = null, bool unread = false)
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
        if (done is not null) storage.ShowCategory(done, category, unread);
        else
        {
            storage.Prefer(category == Category.Other);
            _ = storage.Scan(root);
        }
    }

    protected override UIElement Body()
    {
        if (disks.Count == 0 || selected is null) return Ui.Empty(Loc.T("ov.empty"), Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); }, "Primario"));
        var disk = disks.First(d => d.Root == selected);

        var pills = new WrapPanel();
        foreach (var d in disks)
        {
            pills.Children.Add(Ui.DiskPill("disk." + d.Root, Ui.DiskLabel(d), d, "disk", d.Root == selected, () =>
            {
                selected = d.Root;
                Shell.Dispatcher.BeginInvoke(() =>
                {
                    if (!scans.ContainsKey(d.Root)) _ = Analyze(d.Root);
                    Swap();
                });
            }));
        }
        var chooser = new ScrollViewer { Content = pills, MaxHeight = 96, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

        var result = scans.GetValueOrDefault(selected);
        var busy = scanning == selected;
        var used = Math.Max(disk.Total - disk.Free, 0);
        var pct = disk.Total > 0 ? (int)Math.Round(used * 100.0 / disk.Total) : 0;

        var action = busy
            ? Ui.Button("ov.cancel", Loc.T("cancel"), () => scan?.Cancel())
            : Ui.Button("ov.scan", Loc.T("analyze"), () => { Notice = null; scans.Remove(disk.Root); _ = Measure(); _ = Analyze(disk.Root); });
        action.Margin = new(12, 0, 0, 8);
        action.VerticalAlignment = VerticalAlignment.Top;
        var headerRow = Ui.Fill(action.Dock(Dock.Right), chooser);

        var capText = Ui.MonoLine(Loc.T("ov.capacity", Loc.Bytes(used), Loc.Bytes(disk.Total), Loc.Bytes(disk.Free), pct), Ui.Small, "Texto", FontWeights.Medium);
        capText.Margin = new(0, 0, 0, 4);
        var capBar = new ProgressBar { Value = disk.Total > 0 ? (double)used / disk.Total : 0, Height = 8, Margin = new(0, 0, 0, 4) };
        System.Windows.Automation.AutomationProperties.SetName(capBar, capText.Text);

        var line = busy ? Progressing()
            : result is null ? Loc.T("ov.notscanned")
            : result.Cancelled ? Loc.T("ov.partial")
            : result.Unreadable > 0 ? Loc.T("ov.unreadable", Loc.Number(result.Unreadable))
            : Loc.T("ov.scanned", Loc.Number(result.Root.Files), Loc.Bytes(result.Categories.Sum()));
        status = Ui.MonoLine(line, Ui.Small, "Texto2", FontWeights.Medium);
        status.Margin = new(0, 0, 0, 8);

        var top = new StackPanel();
        top.Children.Add(headerRow);
        top.Children.Add(capText);
        top.Children.Add(capBar);
        top.Children.Add(status);
        if (busy)
        {
            var progress = new ProgressBar { IsIndeterminate = Shell.Animate, Margin = new(0, 0, 0, 8) };
            System.Windows.Automation.AutomationProperties.SetName(progress, Loc.T("loading"));
            top.Children.Add(progress);
        }

        void Click() => Inspect(disk.Root);
        var tiles = new List<Tile>();
        if (result is null || busy) tiles.Add(new("map.used", Loc.T("ov.used"), used, "Musgo", "CatInkOnDark", Click));
        else
        {
            for (var i = 0; i < Kinds.Length; i++)
            {
                var cat = (Category)i;
                tiles.Add(new("map." + Kinds[i].Key, Loc.T("kind." + Kinds[i].Key), result.Categories[i], Kinds[i].Color, Kinds[i].Ink,
                    () => Inspect(disk.Root, cat)));
            }
            // O que o disco diz que esta ocupado e a varredura nao somou aparece como tal.
            tiles.Add(new("map.unread", Loc.T(result.Cancelled ? "kind.pending" : "kind.unread"), used - result.Categories.Sum(), "CatUnread", "CatInkOnLight",
                () => Inspect(disk.Root, unread: true)));
        }
        tiles.Add(new("map.free", Loc.T("kind.free"), disk.Free, null, "CatInkOnDark", Click));
        var map = new Treemap(tiles, Loc.T("st.map", Ui.DiskLabel(disk)));
        var mapFrame = new Border
        {
            BorderBrush = Ui.Brush("Borda"),
            BorderThickness = new(1),
            CornerRadius = new(12),
            Padding = new(2),
            Background = Ui.Brush("Fundo"),
            SnapsToDevicePixels = true,
            Child = map,
        };
        // Aviso com detalhes ocupa o lugar dos controles e do dock: o mapa nao pode ficar espremido.
        return Notice?.Details is null ? Ui.Fill(top.Dock(Dock.Top), ReleaseDock().Dock(Dock.Bottom), mapFrame) : mapFrame;
    }

    /// <summary>Dock "Da para liberar" (Atlas de Mares): cabecalho com Total + Revisar limpeza, aviso e grade de fontes em 3 colunas.</summary>
    UIElement ReleaseDock()
    {
        long? Sum(Func<CachePreview, bool> match) => caches?.Where(match).Sum(p => p.Bytes);
        (string Key, long? Bytes, Action Open)[] all =
        [
            ("recycle", recycle, () => Shell.Go("recycle")),
            ("temp", Sum(p => p.Def.Category == CleanupCategory.SystemAndLogs), () => OpenCleanup(CleanupCategory.SystemAndLogs)),
            ("browsers", Sum(p => p.Def.Category == CleanupCategory.BrowsersAndSites), () => OpenCleanup(CleanupCategory.BrowsersAndSites)),
            ("shaders", Sum(p => p.Def.Category == CleanupCategory.GamesAndGpu), () => OpenCleanup(CleanupCategory.GamesAndGpu)),
            ("tools", Sum(p => p.Def.Category is CleanupCategory.AppsAndSoftware or CleanupCategory.DevTools), () => OpenCleanup(CleanupCategory.AppsAndSoftware)),
            ("quarantine", quarantine, OpenQuarantine),
        ];

        var total = (recycle ?? 0) + (quarantine ?? 0) + (caches?.Sum(p => p.Bytes) ?? 0);
        var title = Ui.Line(Loc.T("ov.canfree"), Ui.Small, "Texto", FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;

        var totalLabel = Ui.Line(Loc.T("ov.total") + ":", Ui.Small, "Texto2", FontWeights.Normal);
        totalLabel.VerticalAlignment = VerticalAlignment.Center;
        totalLabel.Margin = new(0, 0, 6, 0);
        var sum = Ui.MonoLine(measured ? Loc.Bytes(total) : Loc.T("ov.measuring"), Ui.Small, "Texto", FontWeights.Medium);
        sum.VerticalAlignment = VerticalAlignment.Center;
        sum.Margin = new(0, 0, 14, 0);

        var review = Ui.Button("ov.review", Loc.T("ov.review"), () => Shell.Go("cleanup"), "Primario");
        review.MinHeight = 40;
        review.Margin = new(0);

        var rightHead = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        rightHead.Children.Add(totalLabel);
        rightHead.Children.Add(sum);
        rightHead.Children.Add(review);

        var headRow = Ui.Fill(rightHead.Dock(Dock.Right), title);
        headRow.Margin = new(0, 0, 0, 4);

        var caveat = Ui.Wrap(Loc.T("ov.caveat"), Ui.Small, "Texto2");
        caveat.Margin = new(0, 0, 0, 8);

        var visible = all.Where(i => !measured || i.Bytes is null or > 0).ToList();
        UIElement itemsArea;
        if (visible.Count == 0)
        {
            itemsArea = Ui.Wrap(Loc.T("ov.nothing"), Ui.Small, "Texto2");
        }
        else
        {
            var gridItems = new UniformGrid { Columns = Math.Min(3, visible.Count), VerticalAlignment = VerticalAlignment.Top };
            foreach (var item in visible)
            {
                var value = item.Bytes is { } b ? Loc.Bytes(b) : Loc.T(measured ? "ov.unreadshort" : "ov.measuring");
                var name = Loc.T("free." + item.Key);
                var number = Ui.MonoLine(value, Ui.Small, "Texto", FontWeights.Medium);
                number.Margin = new(8, 0, 0, 0);
                var label = Ui.Line(name, Ui.Small, "Texto", FontWeights.Normal);
                var openAction = item.Open;
                var row = Ui.Button("free." + item.Key, name, openAction, "Item");
                row.Content = Ui.Fill(number.Dock(Dock.Right), label);
                row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                row.Margin = new(0, 0, 8, 6);
                System.Windows.Automation.AutomationProperties.SetName(row, $"{name}, {value}");
                gridItems.Children.Add(row);
            }
            itemsArea = gridItems;
        }

        var stack = new StackPanel();
        stack.Children.Add(headRow);
        stack.Children.Add(caveat);
        stack.Children.Add(itemsArea);

        return new Border
        {
            Background = Ui.Brush("Painel"),
            BorderBrush = Ui.Brush("Borda"),
            BorderThickness = new(1),
            CornerRadius = new(14),
            Padding = new(16, 12, 16, 8),
            Margin = new(0, 12, 0, 0),
            SnapsToDevicePixels = true,
            Child = stack,
        };
    }

    void OpenCleanup(CleanupCategory? cat)
    {
        Shell.Go("cleanup");
        if (Shell.Current is CleanupScreen cl) cl.OpenCategory(cat);
    }

    void OpenQuarantine()
    {
        Shell.Go("cleanup");
        if (Shell.Current is CleanupScreen cl) cl.OpenQuarantine();
    }

    public override void Dispose()
    {
        sides?.Cancel();
        sides?.Dispose();
        sides = null;
        scan?.Cancel();
        scan?.Dispose();
        scan = null;
        base.Dispose();
    }
}
