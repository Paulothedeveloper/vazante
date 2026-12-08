using System.IO;
using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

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
