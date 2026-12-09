using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

internal sealed class PerformanceScreen(Shell shell) : Screen(shell)
{
    public override string Id => "performance";

    (MemoryInfo Memory, IReadOnlyList<ProcessInfo> Processes)? data;

    public override void Shown() { if (!Loading) _ = Refresh(); }

    Task Refresh() => Load(ct => Task.Run(() => (Data.Memory(), Data.Processes()), ct), d => data = d);

    Button Again(string? style = null) => Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); }, style);

    bool Any => data is { Processes.Count: > 0 };
    protected override IEnumerable<UIElement> Toolbar() => Any ? [Again()] : [];

    protected override UIElement Body()
    {
        if (data is not { } d || d.Processes.Count == 0) return Ui.Empty(Loc.T("pf.empty"), Again("Primario"));
        var used = d.Memory.Total - d.Memory.Available;
        var label = Loc.T("pf.memory", Loc.Bytes(used), Loc.Bytes(d.Memory.Total), d.Memory.LoadPercent);
        var caption = Ui.Line(label, Ui.Small, "Texto2");
        caption.Margin = new(0, 0, 0, 8);
        var list = Ui.List(Loc.T("nav.performance"), d.Processes.Select(p => new Row
        {
            Title = p.Name,
            Info = p.Id.ToString(),
            Value = Loc.Bytes(p.WorkingSet),
            SortInfo = p.Id,
            SortValue = p.WorkingSet,
        }).ToList(), new Cols("col.process", info: ("col.pid", 120), value: ("col.memory", 136)));
        return Ui.Fill(caption.Dock(Dock.Top), list);
    }
}
