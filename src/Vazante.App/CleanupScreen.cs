using System.IO;
using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

internal sealed class CleanupScreen(Shell shell) : Screen(shell)
{
    public override string Id => "cleanup";
    protected override string? Description => Loc.T("desc.cleanup");

    IReadOnlyList<CachePreview> caches = [];
    IReadOnlyList<Batch> batches = [];
    IReadOnlyList<RegBackupRecord> regBackups = [];
    bool quarantine;
    string filter = "";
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
        var regs = await Task.Run(Data.RegBackups, ct);
        return (found, all, regs);
    }, r =>
    {
        caches = r.found.Where(p => p.Files.Count > 0).OrderByDescending(p => p.Bytes).ToList();
        batches = r.all.Where(b => b.Kind == BatchKind.Quarantine && b.State is not (BatchState.Restored or BatchState.Deleted or BatchState.Empty)).ToList();
        regBackups = r.regs;
    });

    List<RegBackupRecord> StandaloneRegs()
    {
        var batchIds = batches.Select(b => b.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return regBackups.Where(r => string.IsNullOrEmpty(r.BatchId) || !batchIds.Contains(r.BatchId)).ToList();
    }

    RegBackupRecord? LinkedReg(Batch b) =>
        regBackups.FirstOrDefault(r => string.Equals(r.BatchId, b.Id, StringComparison.OrdinalIgnoreCase));

    static string Name(CacheDef def) => Strings.All.ContainsKey("cache." + def.Id) ? Loc.T("cache." + def.Id) : def.Name;

    ListBox? list;

    protected override IEnumerable<UIElement> Tabs() =>
    [
        Ui.Tab("cl.caches", Loc.T("cl.caches"), "cl", !quarantine, () => Switch(false), "Modo"),
        Ui.Tab("cl.quarantine", Loc.T("cl.quarantine", Loc.Number(batches.Count + StandaloneRegs().Count)), "cl", quarantine, () => Switch(true), "Modo"),
    ];

    Button Analyze(string? style = null) => Ui.Button("analyze", Loc.T("analyze"), () => { Notice = null; _ = Refresh(); }, style);

    protected override IEnumerable<UIElement> Toolbar()
    {
        if (!quarantine)
        {
            if (caches.Count == 0) yield break;
            yield return move = Ui.Button("cl.move", Loc.T("cl.move", Loc.Bytes(0)), () => { _ = Quarantine(); }, "Primario");
            yield return toggle = Ui.Button("cl.toggle", Loc.T("sel.none"), ToggleAll);
            yield return Analyze();
            var box = Ui.Search(Loc.T("filter.list"), filter, text => { filter = text; if (list is not null) list.Items.Filter = Matches; });
            box.Width = 200;
            yield return box;
            yield break;
        }
        if (batches.Count == 0 && StandaloneRegs().Count == 0) yield break;
        yield return restore = Ui.Button("cl.restore", Loc.T("cl.restore"), () => { _ = Restore(); });
        yield return delete = Ui.Button("cl.delete", Loc.T("cl.delete"), () => { _ = Delete(); }, "Perigo");
        yield return open = Ui.Button("cl.open", Loc.T("cl.open"), Explore);
        var qbox = Ui.Search(Loc.T("filter.list"), filter, text => { filter = text; if (list is not null) list.Items.Filter = Matches; });
        qbox.Width = 200;
        yield return qbox;
    }

    Button? move, toggle, restore, delete, open;

    void ToggleAll()
    {
        if (list is null) return;
        if (list.SelectedItems.Count == list.Items.Count) list.UnselectAll();
        else list.SelectAll();
    }

    void Switch(bool value)
    {
        quarantine = value;
        Shell.Dispatcher.BeginInvoke(Swap);
    }

    bool Matches(object item) => string.IsNullOrWhiteSpace(filter)
        || (item is Row r && (r.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || r.Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase)));

    List<CachePreview> Chosen => list?.Selected<CachePreview>().ToList() ?? [];
    Batch? Batch => (list?.SelectedItem as Row)?.Tag as Batch;
    RegBackupRecord? SelectedReg => (list?.SelectedItem as Row)?.Tag as RegBackupRecord;

    void Update()
    {
        if (!quarantine && move is not null)
        {
            var chosen = Chosen;
            move.Content = Loc.T("cl.move", Loc.Bytes(chosen.Sum(c => c.Bytes)));
            System.Windows.Automation.AutomationProperties.SetName(move, (string)move.Content);
            move.Offer(chosen.Count > 0 && !Shell.Busy);
            if (toggle is not null && list is not null)
            {
                var label = Loc.T(list.Items.Count > 0 && chosen.Count == list.Items.Count ? "sel.none" : "sel.all");
                toggle.Content = label;
                System.Windows.Automation.AutomationProperties.SetName(toggle, label);
            }
        }
        else if (restore is not null)
        {
            var can = (BatchRows.Actionable(Batch) || SelectedReg is not null) && !Shell.Busy;
            restore.Offer(can);
            delete!.Offer(can);
            // Explorer fica desligado no modo de teste, como qualquer outro processo externo.
            open!.Offer(Folder(Batch) is not null && Data.Sandbox is null);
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
                Info = Loc.Number(p.Files.Count),
                InfoFont = Ui.Mono,
                Value = Loc.Bytes(p.Bytes),
                SortInfo = p.Files.Count,
                SortValue = p.Bytes,
                Tag = p,
            }).ToList(), new Cols("col.name", detail: ("col.folder", 0), info: ("col.files", 120), value: ("col.size", 120), checks: true));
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
            body = list ?? Ui.Empty(Loc.T("cl.empty"), Analyze("Primario"));
        }
        else
        {
            var standaloneRegs = StandaloneRegs();
            var qRows = batches.Select(b =>
            {
                var r = BatchRows.Row(b);
                if (LinkedReg(b) is null) return r;
                return new Row
                {
                    Title = r.Title + Loc.T("cl.reg.suffix"),
                    Detail = r.Detail,
                    Info = r.Info,
                    InfoFont = r.InfoFont,
                    Extra = r.Extra,
                    Value = r.Value,
                    SortInfo = r.SortInfo,
                    SortExtra = r.SortExtra,
                    SortValue = r.SortValue,
                    Tag = b,
                };
            }).Concat(standaloneRegs.Select(reg => new Row
            {
                Title = Loc.T("cl.reg.title", reg.ProgramName),
                Detail = Loc.T("state.InQuarantine"),
                Info = Loc.Number(reg.Keys.Count),
                InfoFont = Ui.Mono,
                Extra = Loc.Date(reg.CreatedUtc),
                Value = "",
                SortInfo = reg.Keys.Count,
                SortExtra = reg.CreatedUtc.Ticks,
                SortValue = 0,
                Tag = reg,
            })).ToList();

            list = qRows.Count == 0 ? null : Ui.List(Loc.T("nav.cleanup"), qRows, BatchRows.Columns);
            if (list is null) body = Ui.Empty(Loc.T("cl.noquarantine"), Ui.Button("cl.see", Loc.T("cl.see"), () => Switch(false), "Primario"));
            else
            {
                var sum = Ui.MonoLine(Loc.T("cl.qsummary", Loc.Bytes(batches.Sum(b => b.Bytes)), Loc.Number(qRows.Count)), Ui.Small, "Texto2", FontWeights.Medium);
                sum.Margin = new(0, 0, 0, 8);
                body = Ui.Fill(sum.Dock(Dock.Top), list);
            }
        }
        if (list is not null)
        {
            list.Items.Filter = Matches;
            list.SelectionChanged += (_, _) => Update();
        }
        // Quarentena abre com o primeiro lote marcado: as acoes aparecem sem texto explicando.
        if (quarantine && list is not null) list.SelectedIndex = 0;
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
        if (SelectedReg is { } reg)
        {
            if (!await Shell.Confirm(() => Loc.T("cl.restore.title"), () => Ui.Wrap(Loc.T("cl.reg.restore.body", Loc.Number(reg.Keys.Count), reg.ProgramName)), "cl.restore")) return;
            await Operate(reg.Keys.Count, (_, ct) => Data.RestoreRegBackup(reg.Id, ct), r =>
                new(() => Loc.T("cl.reg.restored", Loc.Number(r.Restored)),
                    () => r.Failed.Select(f => new Row { Title = f.Path, Extra = Loc.Reason(f.Reason) }).ToList(),
                    Failed: r.Restored == 0 && r.Skipped > 0));
            await Refresh();
            return;
        }
        if (Batch is not { } b) return;
        var linked = LinkedReg(b);
        var body = Loc.T("cl.restore.body", Loc.Number(b.Count), Loc.Bytes(b.Bytes))
            + (linked is not null ? "\n\n" + Loc.T("cl.reg.restore.body", Loc.Number(linked.Keys.Count), linked.ProgramName) : "");
        if (!await Shell.Confirm(() => Loc.T("cl.restore.title"), () => Ui.Wrap(body), "cl.restore")) return;
        await Operate(b.Count, async (p, ct) =>
        {
            var res = await new Batches(Data.Env).UndoAsync(b.Id, p, ct);
            if (linked is not null && !res.Cancelled) await Data.RestoreRegBackup(linked.Id, ct);
            return res;
        }, Summary);
        await Refresh();
    }

    async Task Delete()
    {
        if (SelectedReg is { } reg)
        {
            if (!await Shell.Confirm(() => Loc.T("cl.delete.title"), () => Ui.Wrap(Loc.T("cl.reg.delete.body", reg.ProgramName)), "delete", danger: true)) return;
            Data.DeleteRegBackup(reg.Id);
            await Refresh();
            return;
        }
        if (Batch is not { } b) return;
        var (count, bytes) = (b.Count, b.Bytes);
        if (!await Shell.Confirm(() => Loc.T("cl.delete.title"), () => Ui.Wrap(Loc.T("cl.delete.body", Loc.Number(count), Loc.Bytes(bytes)) + "\n\n" + BatchRows.Row(b).Title), "delete", danger: true)) return;
        await Operate(count, (p, ct) => new Batches(Data.Env).DeleteAsync(b.Id, count, bytes, p, ct), Summary);
        if (LinkedReg(b) is { } linked) Data.DeleteRegBackup(linked.Id);
        await Refresh();
    }

    /// <summary>So para lotes sem acoes (orfao ou suspeito): a pasta continua acessivel pelo Explorer.</summary>
    static string? Folder(Batch? b) => b switch
    {
        { State: BatchState.Orphan } => b.OrphanDir,
        { State: BatchState.Suspect, Items.Count: > 0 } => Path.GetDirectoryName(b.Items[0].Move.Destino),
        _ => null,
    };

    void Explore() => Ui.Explore(Data, Folder(Batch));
}
