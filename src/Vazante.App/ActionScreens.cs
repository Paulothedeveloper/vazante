using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

// Telas que mudam o disco: Limpeza, Organizar, Programas, Lixeira, Recuperacao.

internal static class BatchRows
{
    public static Row Row(Batch b) => new()
    {
        Title = Date(b.Id),
        Detail = b.OrphanDir ?? CommonFolder(b.Items.Select(i => i.Move.Origem)) ?? b.Id,
        Value = b.State == BatchState.Orphan ? "" : Loc.Bytes(b.Bytes),
        Extra = b.State == BatchState.Orphan ? Loc.T("state.Orphan") : $"{Loc.T("state." + b.State)}, {Loc.T("files", Loc.Number(b.Count))}",
        Tag = b,
    };

    /// <summary>Pasta que contem todos os arquivos do lote: e o que se decide restaurar, nao o primeiro arquivo.</summary>
    internal static string? CommonFolder(IEnumerable<string> files)
    {
        string? common = null;
        foreach (var file in files)
        {
            var folder = System.IO.Path.GetDirectoryName(file) ?? file;
            common ??= folder;
            while (!PathUtil.IsInside(folder, common))
            {
                if (System.IO.Path.GetDirectoryName(common) is not { } up) return folder; // unidades diferentes
                common = up;
            }
        }
        return common;
    }

    static string Date(string id) =>
        id.Length >= 15 && DateTime.TryParseExact(id[..15], "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var utc)
            ? Loc.Date(utc) : id;

    public static bool Actionable(Batch? b) => b is { State: not (BatchState.Suspect or BatchState.Orphan), Count: > 0 };
}

internal sealed class CleanupScreen(Shell shell) : Screen(shell)
{
    public override string Id => "cleanup";

    IReadOnlyList<CachePreview> caches = [];
    IReadOnlyList<Batch> batches = [];
    bool quarantine;
    // Redesenhar (aviso dispensado, idioma, aba, reanalise) nao pode remarcar o que o usuario tirou.
    readonly HashSet<string> unchecked_ = [];

    // Reanalisa a cada visita: a confirmacao mostra quantidade e tamanho, que nao podem ser de horas atras.
    public override void Shown()
    {
        if (!Loading) _ = Refresh();
    }

    Task Refresh() => Load(async ct =>
    {
        var found = await Data.Caches(ct);
        var all = await Task.Run(Data.Batches, ct);
        return (found, all);
    }, r =>
    {
        caches = r.found.Where(p => p.Files.Count > 0).OrderByDescending(p => p.Bytes).ToList();
        batches = r.all.Where(b => b.Kind == BatchKind.Quarantine && b.State is not (BatchState.Restored or BatchState.Deleted or BatchState.Empty)).ToList();
    });

    static string Name(CacheDef def) => Strings.All.ContainsKey("cache." + def.Id) ? Loc.T("cache." + def.Id) : def.Name;

    ListBox? list;

    protected override IEnumerable<UIElement> Toolbar()
    {
        yield return Ui.Tab("cl.caches", Loc.T("cl.caches"), "cl", !quarantine, () => Switch(false));
        var tab = Ui.Tab("cl.quarantine", Loc.T("cl.quarantine", Loc.Number(batches.Count)), "cl", quarantine, () => Switch(true));
        tab.Margin = new(0, 0, 16, 8);
        yield return tab;
        if (!quarantine)
        {
            yield return Ui.Button("analyze", Loc.T("analyze"), () => { Notice = null; _ = Refresh(); });
            yield return move = Ui.Button("cl.move", Loc.T("cl.move", Loc.Bytes(0)), () => { _ = Quarantine(); }, "Primario", false);
            yield break;
        }
        yield return restore = Ui.Button("cl.restore", Loc.T("cl.restore"), () => { _ = Restore(); }, enabled: false);
        yield return delete = Ui.Button("cl.delete", Loc.T("cl.delete"), () => { _ = Delete(); }, "Perigo", false);
        yield return open = Ui.Button("cl.open", Loc.T("cl.open"), Explore, enabled: false);
    }

    Button? move, restore, delete, open;

    void Switch(bool value)
    {
        quarantine = value;
        Shell.Dispatcher.BeginInvoke(Swap);
    }

    List<CachePreview> Chosen => list?.Selected<CachePreview>().ToList() ?? [];
    Batch? Batch => (list?.SelectedItem as Row)?.Tag as Batch;

    void Update()
    {
        if (!quarantine && move is not null)
        {
            var chosen = Chosen;
            move.Content = Loc.T("cl.move", Loc.Bytes(chosen.Sum(c => c.Bytes)));
            System.Windows.Automation.AutomationProperties.SetName(move, (string)move.Content);
            move.IsEnabled = chosen.Count > 0 && !Shell.Busy;
        }
        else if (restore is not null)
        {
            restore.IsEnabled = delete!.IsEnabled = BatchRows.Actionable(Batch) && !Shell.Busy;
            // Explorer fica desligado no modo de teste, como qualquer outro processo externo.
            open!.IsEnabled = Folder(Batch) is not null && Data.Sandbox is null;
        }
    }

    protected override UIElement Body()
    {
        UIElement body;
        if (!quarantine)
        {
            list = caches.Count == 0 ? null : Ui.List(Loc.T("cl.caches"), caches.Select(p => new Row
            {
                Title = Name(p.Def),
                Detail = p.Def.Dir,
                Value = Loc.Bytes(p.Bytes),
                Extra = Loc.T("files", Loc.Number(p.Files.Count)),
                Tag = p,
            }).ToList(), checks: true);
            if (list is not null)
            {
                var shown = list;
                foreach (var row in shown.Items.Cast<Row>())
                    if (!unchecked_.Contains(((CachePreview)row.Tag!).Def.Id)) shown.SelectedItems.Add(row);
                shown.SelectionChanged += (_, e) =>
                {
                    foreach (Row row in e.RemovedItems) unchecked_.Add(((CachePreview)row.Tag!).Def.Id);
                    foreach (Row row in e.AddedItems) unchecked_.Remove(((CachePreview)row.Tag!).Def.Id);
                };
            }
            body = list ?? Ui.Empty(Loc.T("cl.empty"));
        }
        else
        {
            list = batches.Count == 0 ? null : Ui.List(Loc.T("nav.cleanup"), batches.Select(BatchRows.Row).ToList());
            body = list ?? Ui.Empty(Loc.T("cl.noquarantine"));
        }
        if (list is not null) list.SelectionChanged += (_, _) => Update();
        Update();
        return body;
    }

    async Task Quarantine()
    {
        var files = Chosen.SelectMany(p => p.Files).ToList();
        if (files.Count == 0) return;
        var bytes = Meter.Total(files);
        if (!await Shell.Confirm(() => Loc.T("cl.confirm.title"), () => Ui.Wrap(Loc.T("cl.confirm.body", Loc.Number(files.Count), Loc.Bytes(bytes))), "cl.confirm.go")) return;
        await Operate(files.Count, (p, ct) => new Batches(Data.Env).QuarantineAsync(files, p, ct), Summary);
        await Refresh();
    }

    async Task Restore()
    {
        if (Batch is not { } b) return;
        if (!await Shell.Confirm(() => Loc.T("cl.restore.title"), () => Ui.Wrap(Loc.T("cl.restore.body", Loc.Number(b.Count), Loc.Bytes(b.Bytes))), "cl.restore")) return;
        await Operate(b.Count, (p, ct) => new Batches(Data.Env).UndoAsync(b.Id, p, ct), Summary);
        await Refresh();
    }

    async Task Delete()
    {
        if (Batch is not { } b) return;
        var (count, bytes) = (b.Count, b.Bytes);
        if (!await Shell.Confirm(() => Loc.T("cl.delete.title"), () => Ui.Wrap(Loc.T("cl.delete.body", Loc.Number(count), Loc.Bytes(bytes))), "delete", danger: true)) return;
        await Operate(count, (p, ct) => new Batches(Data.Env).DeleteAsync(b.Id, count, bytes, p, ct), Summary);
        await Refresh();
    }

    /// <summary>So para lotes sem acoes (orfao ou suspeito): a pasta continua acessivel pelo Explorer.</summary>
    static string? Folder(Batch? b) => b switch
    {
        { State: BatchState.Orphan } => b.OrphanDir,
        { State: BatchState.Suspect, Items.Count: > 0 } => Path.GetDirectoryName(b.Items[0].Move.Destino),
        _ => null,
    };

    void Explore()
    {
        if (Data.Sandbox is null && Folder(Batch) is { } dir)
            Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{dir}\"");
    }
}

internal sealed class OrganizeScreen(Shell shell) : Screen(shell)
{
    public override string Id => "organize";

    string? folder;
    string? blocked;
    IReadOnlyList<PlannedMove> plan = [];
    IReadOnlyList<Batch> batches = [];
    bool history;

    public override void Shown()
    {
        if (!Loading) _ = Refresh();
    }

    Task Refresh() => Load(async ct => await Task.Run(() =>
    {
        var all = Data.Batches().Where(b => b.Kind == BatchKind.Organize && (b.Count > 0 || b.State == BatchState.Suspect)).ToList();
        if (folder is null) return (all, (string?)null, (IReadOnlyList<PlannedMove>)[]);
        try
        {
            var rules = Data.Rules();
            return Organizer.Blocked(Data.Env, rules, folder) is { } reason ? (all, reason, []) : (all, null, Organizer.Plan(Data.Env, rules, folder));
        }
        catch (InvalidOperationException e) { return (all, e.Message, []); }
    }, ct), r => (batches, blocked, plan) = r);

    public Task Choose(string path)
    {
        folder = path;
        Forget();
        (blocked, plan) = (null, []);
        history = false;
        Notice = null;
        return Refresh();
    }

    async Task Pick()
    {
        if (await Shell.PickFolder() is { } picked) await Choose(picked);
    }

    ListBox? list;
    Button? undo;

    protected override IEnumerable<UIElement> Toolbar()
    {
        yield return Ui.Tab("or.plan", Loc.T("or.plan"), "or", !history, () => Switch(false));
        var tab = Ui.Tab("or.history", Loc.T("or.history", Loc.Number(batches.Count)), "or", history, () => Switch(true));
        tab.Margin = new(0, 0, 16, 8);
        yield return tab;
        if (history)
        {
            yield return undo = Ui.Button("or.undo", Loc.T("or.undo"), () => { _ = Undo(); }, enabled: false);
            yield break;
        }
        yield return Ui.Button("or.choose", Loc.T("or.choose"), () => { _ = Pick(); });
        yield return Ui.Button("or.move", Loc.T("or.move", Loc.Number(plan.Count)), () => { _ = Move(); }, "Primario", plan.Count > 0 && !Shell.Busy);
    }

    void Switch(bool value)
    {
        history = value;
        Shell.Dispatcher.BeginInvoke(Swap);
    }

    protected override UIElement Body()
    {
        if (history)
        {
            if (batches.Count == 0) return Ui.Empty(Loc.T("or.nohistory"));
            list = Ui.List(Loc.T("nav.organize"), batches.Select(BatchRows.Row).ToList());
            var current = list;
            current.SelectionChanged += (_, _) => undo!.IsEnabled = BatchRows.Actionable((current.SelectedItem as Row)?.Tag as Batch) && !Shell.Busy;
            return current;
        }
        if (folder is null) return Ui.Empty(Loc.T("or.empty"));
        if (blocked is not null) return Ui.Empty(Loc.T("or.blocked", Loc.Reason(blocked)));
        if (plan.Count == 0) return Ui.Empty(Loc.T("or.nothing", folder));
        var where = Ui.Line(folder, Ui.Small, "Texto2");
        where.Margin = new(0, 0, 0, 8);
        list = Ui.List(Loc.T("or.plan"), plan.Select(m => new Row
        {
            Title = Path.GetFileName(m.From),
            Value = Loc.Bytes(m.Size),
            Extra = Kind(m.Category),
        }).ToList());
        return Ui.Fill(where.Dock(Dock.Top), list);
    }

    // So a exibicao e traduzida: a subpasta criada no disco continua com o nome do motor.
    static string Kind(string folder) => folder switch
    {
        "Imagens" => Loc.T("kind.images"),
        "Videos" => Loc.T("kind.videos"),
        "Audio" => Loc.T("kind.audio"),
        "Documentos" => Loc.T("kind.documents"),
        "Compactados" => Loc.T("kind.archives"),
        "Instaladores" => Loc.T("kind.installers"),
        _ => folder,
    };

    async Task Move()
    {
        var (path, moves) = (folder!, plan);
        var bytes = moves.Sum(m => m.Size);
        if (!await Shell.Confirm(() => Loc.T("or.confirm.title"), () => Ui.Wrap(Loc.T("or.confirm.body", Loc.Number(moves.Count), Loc.Bytes(bytes), path)), "or.confirm.go")) return;
        await Operate(moves.Count, (p, ct) => new Batches(Data.Env).OrganizeAsync(path, moves, Data.Rules(), p, ct), Summary);
        await Refresh();
    }

    async Task Undo()
    {
        if ((list?.SelectedItem as Row)?.Tag is not Batch b) return;
        if (!await Shell.Confirm(() => Loc.T("or.undo.title"), () => Ui.Wrap(Loc.T("or.undo.body", Loc.Number(b.Count), Loc.Bytes(b.Bytes))), "or.undo.go")) return;
        await Operate(b.Count, (p, ct) => new Batches(Data.Env).UndoAsync(b.Id, p, ct), Summary);
        await Refresh();
    }
}

internal sealed class ProgramsScreen(Shell shell) : Screen(shell)
{
    public override string Id => "programs";

    IReadOnlyList<InstalledProgram>? programs;
    string filter = "";
    InstalledProgram? waiting;
    CancellationTokenSource? stop;

    public override void Shown()
    {
        if (programs is null && !Loading) _ = Refresh();
    }

    Task Refresh() => Load(_ => Data.Programs(), p => programs = p);

    ListBox? list;
    Button? uninstall;

    protected override IEnumerable<UIElement> Toolbar()
    {
        yield return Ui.Search(Loc.T("pg.search"), filter, text =>
        {
            filter = text;
            if (list is not null) list.Items.Filter = Matches;
        });
        yield return Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); });
        yield return uninstall = Ui.Button("pg.uninstall", Loc.T("pg.uninstall"), () => { _ = Uninstall(); }, "Primario", false);
        if (waiting is not null) yield return Ui.Button("pg.stop", Loc.T("pg.stop"), () => stop?.Cancel());
    }

    bool Matches(object row) => ((Row)row).Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase);

    InstalledProgram? Chosen => (list?.SelectedItem as Row)?.Tag as InstalledProgram;

    protected override UIElement Body()
    {
        list = null;
        if (programs is null || programs.Count == 0) return Ui.Empty(Loc.T("pg.empty"));
        list = Ui.List(Loc.T("nav.programs"), programs.Select(p => new Row
        {
            Title = p.Name,
            Detail = string.IsNullOrWhiteSpace(p.UninstallString) ? Loc.T("pg.none") : p.Publisher ?? "",
            Value = p.Bytes is { } b ? Loc.Bytes(b) : "",
            Extra = p.Version ?? "",
            Tag = p,
        }).ToList());
        list.Items.Filter = Matches;
        // No modo de teste nao se desinstala nada.
        list.SelectionChanged += (_, _) => uninstall!.IsEnabled =
            Data.Sandbox is null && waiting is null && !Shell.Busy && !string.IsNullOrWhiteSpace(Chosen?.UninstallString);
        return list;
    }

    async Task Uninstall()
    {
        if (Data.Sandbox is not null || Chosen is not { } program) return;
        if (!await Shell.Confirm(() => Loc.T("pg.confirm.title"), () => Ui.Wrap(Loc.T("pg.confirm.body", program.Name)), "pg.confirm.go")) return;
        waiting = program;
        stop = new();
        Notice = new(() => Loc.T("pg.waiting", program.Name));
        Render();
        try
        {
            var result = await new Uninstaller(Data.Env, KnownLocations.StartProcess).RunAsync(program, stop.Token);
            if (result.Outcome == UninstallOutcome.Finished)
            {
                programs = await Data.Programs();
                var still = programs.Any(p => p.RegistryKey == program.RegistryKey);
                Notice = new(() => Loc.T(still ? "pg.still" : "pg.removed", program.Name));
            }
            else Notice = result.Outcome switch
            {
                UninstallOutcome.Failed => new(() => Loc.T("pg.failed"), Failed: true),
                UninstallOutcome.NoUninstaller => new(() => Loc.T("pg.none"), Failed: true),
                _ => null,
            };
        }
        catch (BusyException) { Notice = new(() => Loc.T("busy"), Failed: true); }
        waiting = null;
        if (Shell.Current == this) Render();
    }
}

internal sealed class RecycleScreen(Shell shell) : Screen(shell)
{
    public override string Id => "recycle";

    IReadOnlyList<RecycleItem> items = [];

    public override void Shown()
    {
        if (!Loading) _ = Refresh();
    }

    Task Refresh() => Load(ct => Data.Recycled(ct), r => items = r);

    ListBox? list;
    Button? restore, delete;

    protected override IEnumerable<UIElement> Toolbar()
    {
        yield return Ui.Button("refresh", Loc.T("refresh"), () => { Notice = null; _ = Refresh(); });
        yield return restore = Ui.Button("rb.restore", Loc.T("rb.restore"), () => { _ = Act(Chosen, restoring: true); }, "Primario", false);
        yield return delete = Ui.Button("rb.delete", Loc.T("rb.delete"), () => { _ = Act(Chosen, restoring: false); }, "Perigo", false);
        yield return Ui.Button("rb.empty_all", Loc.T("rb.empty_all"), () => { _ = Act(items, restoring: false); }, "Perigo", items.Count > 0 && !Shell.Busy);
    }

    List<RecycleItem> Chosen => list?.Selected<RecycleItem>().ToList() ?? [];

    protected override UIElement Body()
    {
        list = null;
        if (items.Count == 0) return Ui.Empty(Loc.T("rb.empty"));
        list = Ui.List(Loc.T("nav.recycle"), items.Select(i => new Row
        {
            Title = Path.GetFileName(i.OriginalPath),
            Detail = Path.GetDirectoryName(i.OriginalPath) ?? "",
            Value = Loc.Bytes(i.Size),
            Extra = Loc.Date(i.DeletedUtc),
            Tag = i,
        }).ToList(), checks: true);
        list.SelectionChanged += (_, _) => restore!.IsEnabled = delete!.IsEnabled = list.SelectedItems.Count > 0 && !Shell.Busy;
        return list;
    }

    /// <summary>Age somente sobre a lista confirmada; "esvaziar" e a lista inteira, item a item.</summary>
    async Task Act(IReadOnlyList<RecycleItem> chosen, bool restoring)
    {
        var confirmed = chosen.ToList();
        if (confirmed.Count == 0) return;
        var bytes = confirmed.Sum(i => i.Size);
        var key = restoring ? "rb.restore" : "rb.delete";
        if (!await Shell.Confirm(() => Loc.T(key + ".title"), () => Ui.Wrap(Loc.T(key + ".body", Loc.Number(confirmed.Count), Loc.Bytes(bytes))),
                restoring ? "cl.restore" : "delete", danger: !restoring)) return;
        await Operate(confirmed.Count, (p, ct) => restoring ? Data.Recycle.RestoreAsync(confirmed, p, ct) : Data.Recycle.DeleteAsync(confirmed, p, ct), Summary);
        await Refresh();
    }
}

internal sealed class RecoveryScreen(Shell shell) : Screen(shell), IDisposable
{
    public override string Id => "recovery";

    RecoverySession? session;
    internal IReadOnlyList<DeletedFile>? found;
    IReadOnlyList<Disk> volumes = [];
    bool volumesRead;
    string filter = "";

    public override void Shown()
    {
        if (Shell.Mode == StartMode.Recovery && !volumesRead && !Loading) _ = ReadVolumes();
    }

    Task ReadVolumes() => Load(ct => Task.Run(Data.Disks, ct), disks =>
    {
        volumesRead = true;
        volumes = disks.Where(d => d.Format == "NTFS").ToList();
    });

    ListBox? list;
    Button? recover;

    protected override IEnumerable<UIElement> Toolbar()
    {
        if (Shell.Mode != StartMode.Recovery) yield break;
        foreach (var disk in volumes)
            yield return Ui.Button("scan." + disk.Root, Loc.T("rc.scan", disk.Root), () => { _ = Scan(disk.Root[0]); }, enabled: !Shell.Busy);
        if (found is not { Count: > 0 }) yield break;
        yield return Ui.Search(Loc.T("rc.search"), filter, text =>
        {
            filter = text;
            if (list is not null) list.Items.Filter = Matches;
        });
        yield return recover = Ui.Button("rc.recover", Loc.T("rc.recover", Loc.Number(0)), () => { _ = Recover(); }, "Primario", false);
    }

    bool Matches(object row) => ((Row)row).Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
        || ((Row)row).Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase);

    protected override UIElement Body()
    {
        list = null;
        if (Shell.Mode != StartMode.Recovery) return Closed();
        if (found is null) return Ui.Empty(Loc.T(volumesRead && volumes.Count == 0 ? "rc.nontfs" : "rc.choose"));
        if (found.Count == 0) return Ui.Empty(Loc.T("rc.none"));
        list = Ui.List(Loc.T("nav.recovery"), found.Select(f => new Row
        {
            Title = f.Name,
            Detail = f.Folder,
            Value = Loc.Bytes(f.Size),
            Extra = State(f.State),
            Tag = f,
        }).ToList(), checks: true);
        list.Items.Filter = Matches;
        var current = list;
        current.SelectionChanged += (_, _) =>
        {
            recover!.Content = Loc.T("rc.recover", Loc.Number(current.SelectedItems.Count));
            System.Windows.Automation.AutomationProperties.SetName(recover, (string)recover.Content);
            recover.IsEnabled = current.SelectedItems.Count > 0 && !Shell.Busy;
        };
        return current;
    }

    static string State(Recoverability state) => Loc.T(state switch
    {
        Recoverability.Good => "rc.good",
        Recoverability.Partial => "rc.partialstate",
        _ => "rc.lost",
    });

    /// <summary>Fora da instancia elevada: so o pedido de elevacao (ou o aviso, sem relancar).</summary>
    UIElement Closed()
    {
        var stack = new StackPanel { MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
        var text = Ui.Wrap(Loc.T(Shell.Mode switch
        {
            StartMode.ElevationFailed => "rc.failed",
            StartMode.ElevatedWarning => "rc.warning",
            _ => "rc.intro",
        }));
        text.Margin = new(0, 0, 0, 16);
        stack.Children.Add(text);
        if (Shell.Mode == StartMode.Normal)
        {
            var button = Ui.Button("rc.elevate", Loc.T("rc.elevate"), () => { _ = Elevate(); }, "Primario", Data.Sandbox is null);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            stack.Children.Add(button);
        }
        return stack;
    }

    /// <summary>Confirmacao antes do UAC. A instalacao e por usuario: avisa quando a pasta pode ser alterada sem admin.</summary>
    internal Task<bool> ConfirmElevation(string appFolder)
    {
        var writable = Startup.IsWritable(appFolder);
        return Shell.Confirm(() => Loc.T("rc.elevate.title"),
            () => Ui.Wrap(Loc.T("rc.intro") + (writable ? "\n\n" + Loc.T("rc.writable") : "")), "rc.elevate");
    }

    async Task Elevate()
    {
        if (Data.Sandbox is not null || Startup.ElevationRequest(Environment.ProcessPath!, Shell.Args) is not { } request) return;
        if (!await ConfirmElevation(AppContext.BaseDirectory)) return;
        try
        {
            using var process = Process.Start(request);
            Notice = null;
        }
        catch (Win32Exception) { Notice = new(() => Loc.T("rc.denied"), Failed: true); }
        Render();
    }

    async Task Scan(char letter)
    {
        if (!await Shell.Confirm(() => Loc.T("rc.trim.title", letter + ":"), () => Ui.Wrap(Loc.T("rc.trim.body")), "rc.trim.go")) return;
        Notice = null;
        found = null;
        session?.Dispose();
        session = null;
        await Load(ct =>
        {
            session ??= Data.OpenRecovery(letter);
            var progress = new Progress<long>(n => SetProgress(() => Loc.T("rc.reading", Loc.Number(n))));
            return session.ScanAsync(progress, ct);
        }, r => found = r, abandon: false);
    }

    async Task Recover()
    {
        var chosen = list?.Selected<DeletedFile>().ToList() ?? [];
        if (chosen.Count == 0 || session is not { } open || await Shell.PickFolder() is not { } destination) return;
        // Recusado ou com erro: continua na lista.
        if (open.Refuse(destination) is { } refused)
        {
            Notice = new(() => Loc.T("rc.refused", Loc.Reason(refused)), Failed: true);
            Render();
            return;
        }
        await Operate(chosen.Count, (p, ct) => open.RecoverAsync(chosen, destination, p, ct), Report);
    }

    internal static Notice Report(RecoverResult r)
    {
        // Sem pasta, o destino foi recusado. Com pasta, o que ja foi gravado tem de aparecer.
        if (r.Folder is null && r.Error is { } refused) return new(() => Loc.T("rc.refused", Loc.Reason(refused)), Failed: true);
        var written = r.Files.Count(f => f.Path is not null);
        var partial = r.Files.Count(f => f.Path is not null && f.Outcome == Recoverability.Partial);
        var lost = r.Files.Count - written;
        return new(() => (r.Cancelled ? Loc.T("cancelled") + " " : r.Error is { } error ? Loc.T("rc.stopped", Loc.Reason(error)) + " " : "")
                + Loc.T("rc.result", Loc.Number(written), Loc.Number(partial), Loc.Number(lost), r.Folder ?? "-"),
            () => r.Files.Where(f => f.Outcome != Recoverability.Good)
                .Select(f => new Row { Title = f.Source.Name, Extra = f.Reason is { } reason ? Loc.Reason(reason) : State(f.Outcome) }).ToList(),
            r.Error is not null);
    }

    public void Dispose() => session?.Dispose();
}
