using System.IO;
using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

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

    protected override IEnumerable<UIElement> Tabs() =>
    [
        Ui.Tab("or.plan", Loc.T("or.plan"), "or", !history, () => Switch(false)),
        Ui.Tab("or.history", Loc.T("or.history", Loc.Number(batches.Count)), "or", history, () => Switch(true)),
    ];

    Button Picker(string? style = null) => Ui.Button("or.choose", Loc.T("or.choose"), () => { _ = Pick(); }, style);

    protected override IEnumerable<UIElement> Toolbar()
    {
        if (history)
        {
            if (batches.Count == 0) yield break;
            yield return undo = Ui.Button("or.undo", Loc.T("or.undo"), () => { _ = Undo(); });
            undo.Offer(false);
            yield break;
        }
        if (folder is null || blocked is not null || plan.Count == 0) yield break;
        var move = Ui.Button("or.move", Loc.T("or.move", Loc.Number(plan.Count)), () => { _ = Move(); }, "Primario");
        move.Offer(!Shell.Busy);
        yield return move;
        yield return Picker();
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
            if (batches.Count == 0) return Ui.Empty(Loc.T("or.nohistory"), Ui.Button("or.see", Loc.T("or.see"), () => Switch(false), "Primario"));
            list = Ui.List(Loc.T("nav.organize"), batches.Select(BatchRows.Row).ToList(), BatchRows.Columns);
            var current = list;
            current.SelectionChanged += (_, _) => undo!.Offer(BatchRows.Actionable((current.SelectedItem as Row)?.Tag as Batch) && !Shell.Busy);
            return current;
        }
        if (folder is null) return Ui.Empty(Loc.T("or.empty"), Picker("Primario"));
        if (blocked is not null) return Ui.Empty(Loc.T("or.blocked", Loc.Reason(blocked)), Picker("Primario"));
        if (plan.Count == 0) return Ui.Empty(Loc.T("or.nothing", folder), Picker("Primario"));
        var where = Ui.Line(folder, Ui.Small, "Texto2");
        where.Margin = new(0, 0, 0, 8);
        list = Ui.List(Loc.T("or.plan"), plan.Select(m => new Row
        {
            Title = Path.GetFileName(m.From),
            Detail = Kind(m.Category),
            Value = Loc.Bytes(m.Size),
        }).ToList(), new Cols("col.name", detail: ("col.type", 192), value: ("col.size", 112)));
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
        await Operate(moves.Count, (p, ct) => new Batches(Data.Env).OrganizeAsync(path, moves, Data.Rules(), p, ct, Loc.Language), Summary);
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
