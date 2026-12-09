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
    // (categoria, idioma) -> pasta que sera usada de verdade.
    Dictionary<(string, string), string> into = [];

    public override void Shown()
    {
        if (!Loading) _ = Refresh();
    }

    Task Refresh() => Load(async ct => await Task.Run(() =>
    {
        var (all, reason, moves) = Read();
        var names = new Dictionary<(string, string), string>();
        foreach (var category in moves.Select(m => m.Category).Distinct())
            foreach (var language in Loc.Languages) names[(category, language)] = Organizer.FolderName(folder!, category, language);
        return (all, reason, moves, names);
    }, ct), r => (batches, blocked, plan, into) = r);

    (List<Batch>, string?, IReadOnlyList<PlannedMove>) Read()
    {
        var all = Data.Batches().Where(b => b.Kind == BatchKind.Organize && (b.Count > 0 || b.State == BatchState.Suspect)).ToList();
        if (folder is null) return (all, null, []);
        try
        {
            var rules = Data.Rules();
            return Organizer.Blocked(Data.Env, rules, folder) is { } reason ? (all, reason, []) : (all, null, Organizer.Plan(Data.Env, rules, folder));
        }
        catch (InvalidOperationException e) { return (all, e.Message, []); }
    }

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
        Ui.Tab("or.plan", Loc.T("or.plan"), "or", !history, () => Switch(false), "Modo"),
        Ui.Tab("or.history", Loc.T("or.history", Loc.Number(batches.Count)), "or", history, () => Switch(true), "Modo"),
    ];

    Button Picker(string? style = null) => Ui.Button("or.choose", Loc.T("or.choose"), () => { _ = Pick(); }, style);

    protected override IEnumerable<UIElement> Escape() => [Picker()];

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
            current.SelectedIndex = 0;
            return current;
        }
        if (folder is null) return Ui.Empty(Loc.T("or.empty"), Picker("Primario"));
        if (blocked is not null) return Ui.Empty(Loc.T("or.blocked", Loc.Reason(blocked)), Picker("Primario"));
        if (plan.Count == 0) return Ui.Empty(Loc.T("or.nothing", folder), Picker("Primario"));
        var where = Ui.MonoLine(folder, Ui.Small, "Texto2", FontWeights.Medium);
        where.Margin = new(0, 0, 0, 8);
        list = Ui.List(Loc.T("or.plan"), plan.Select(m => new Row
        {
            Title = Path.GetFileName(m.From),
            Detail = into[(m.Category, Loc.Language)],
            Value = Loc.Bytes(m.Size),
            SortValue = m.Size,
        }).ToList(), new Cols("col.name", detail: ("col.folder", 192), value: ("col.size", 120)));
        return Ui.Fill(where.Dock(Dock.Top), list);
    }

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
