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
