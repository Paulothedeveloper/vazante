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
        var caption = Ui.MonoLine(label, Ui.Small, "Texto", FontWeights.Medium);
        caption.Margin = new(0, 0, 0, 4);
        var bar = new ProgressBar { Value = Math.Clamp(d.Memory.LoadPercent / 100.0, 0, 1), Height = 8, Margin = new(0, 0, 0, 10) };
        System.Windows.Automation.AutomationProperties.SetName(bar, label);
        var head = new StackPanel();
        head.Children.Add(caption);
        head.Children.Add(bar);
        var list = Ui.List(Loc.T("nav.performance"), d.Processes.Select(p => new Row
        {
            Title = p.Name,
            Info = p.Id.ToString(),
            InfoFont = Ui.Mono,
            Value = Loc.Bytes(p.WorkingSet),
            SortInfo = p.Id,
            SortValue = p.WorkingSet,
        }).ToList(), new Cols("col.process", info: ("col.pid", 120), value: ("col.memory", 136)));
        return Ui.Fill(head.Dock(Dock.Top), list);
    }
}
