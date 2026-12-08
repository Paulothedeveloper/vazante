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

    protected override IEnumerable<UIElement> Toolbar() => [Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); })];

    protected override UIElement Body()
    {
        if (data is not { } d || d.Processes.Count == 0) return Ui.Empty(Loc.T("pf.empty"));
        var used = d.Memory.Total - d.Memory.Available;
        var label = Loc.T("pf.memory", Loc.Bytes(used), Loc.Bytes(d.Memory.Total), d.Memory.LoadPercent);
        var gauge = new StackPanel { Margin = new(0, 0, 0, 8) };
        var caption = Ui.Line(label, Ui.Small, "Texto2");
        caption.Margin = new(0, 0, 0, 8);
        gauge.Children.Add(caption);
        gauge.Children.Add(new Treemap(
        [
            new("pf.used", Loc.T("ov.used"), used, "Ambar", "Tinta"),
            new("pf.free", Loc.T("kind.free"), d.Memory.Available, null, "Texto"),
        ], label, compact: true) { Height = 72 });
        var top = Math.Max(d.Processes[0].WorkingSet, 1);
        var list = Ui.List(Loc.T("nav.performance"), d.Processes.Select(p => new Row
        {
            Title = p.Name,
            Value = Loc.Bytes(p.WorkingSet),
            Extra = "PID " + p.Id,
            Fraction = (double)p.WorkingSet / top,
        }).ToList());
        return Notice?.Details is null ? Ui.Fill(gauge.Dock(Dock.Top), list) : list;
    }
}
