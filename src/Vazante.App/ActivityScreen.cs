using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

internal sealed class ActivityScreen(Shell shell) : Screen(shell)
{
    public override string Id => "activity";

    IReadOnlyList<ActivityRecord>? data;

    public override void Shown() { if (!Loading) _ = Refresh(); }

    Task Refresh() => Load(ct => Task.Run(Data.Activity, ct), d => data = d);

    protected override IEnumerable<UIElement> Toolbar() =>
        data is { Count: > 0 } ? [Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); })] : [];

    protected override UIElement Body()
    {
        if (data is null || data.Count == 0) return Ui.Empty(Loc.T("ac.empty"), Ui.Button("ov.review", Loc.T("ov.review"), () => Shell.Go("cleanup"), "Primario"), Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); }));
        const string uninstaller = "desinstalador: ";
        return Ui.List(Loc.T("nav.activity"), data.Select(r => new Row
        {
            Title = r.Action.StartsWith(uninstaller) ? Loc.T("act.desinstalador", r.Action[uninstaller.Length..]) : Loc.T("act." + r.Action),
            Detail = Loc.T("area." + r.Area),
            // Zero nao e informacao: sem "0 pulados" nem "0 B".
            Info = Loc.Number(r.Done) + (r.Skipped > 0 ? ", " + Loc.T("ac.skipped", Loc.Number(r.Skipped)) : ""),
            InfoFont = Ui.Mono,
            Extra = Loc.Date(r.Utc),
            Value = r.Bytes > 0 ? Loc.Bytes(r.Bytes) : "",
            SortInfo = r.Done,
            SortExtra = r.Utc.Ticks,
            SortValue = r.Bytes,
        }).ToList(), new Cols("col.action", detail: ("col.area", 128), info: ("col.items", 152), extra: ("col.date", 160), value: ("col.size", 112)));
    }
}
