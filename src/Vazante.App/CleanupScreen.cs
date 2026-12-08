using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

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
