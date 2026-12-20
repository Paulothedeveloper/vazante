using System.IO;
using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

internal sealed class RecycleScreen(Shell shell) : Screen(shell)
{
    public override string Id => "recycle";

    IReadOnlyList<RecycleItem> items = [];
    string filter = "";

    public override void Shown()
    {
        if (!Loading) _ = Refresh();
    }

    Task Refresh() => Load(ct => Data.Recycled(ct), r => items = r);

    ListBox? list;
    Button? toggle, restore, delete;

    Button Again(string? style = null) => Ui.Button("refresh", Loc.T("refresh"), () => { Notice = null; _ = Refresh(); }, style);

    protected override IEnumerable<UIElement> Toolbar()
    {
        if (items.Count == 0) yield break;
        yield return Again();
        yield return toggle = Ui.Button("rb.toggle", Loc.T("sel.all"), ToggleAll);
        yield return Ui.Button("rb.empty_all", Loc.T("rb.empty_all"), () => { _ = Act(items, restoring: false); }, enabled: !Shell.Busy);
        var box = Ui.Search(Loc.T("filter.list"), filter, text => { filter = text; if (list is not null) list.Items.Filter = Matches; });
        box.Width = 200;
        yield return box;
        yield return restore = Ui.Button("rb.restore", Loc.T("rb.restore"), () => { _ = Act(Chosen, restoring: true); }, "Primario");
        yield return delete = Ui.Button("rb.delete", Loc.T("rb.delete"), () => { _ = Act(Chosen, restoring: false); }, "Perigo");
        restore.Offer(false);
        delete.Offer(false);
    }

    void ToggleAll()
    {
        if (list is null) return;
        if (list.SelectedItems.Count == list.Items.Count) list.UnselectAll();
        else list.SelectAll();
    }

    List<RecycleItem> Chosen => list?.Selected<RecycleItem>().ToList() ?? [];

    bool Matches(object item) => string.IsNullOrWhiteSpace(filter)
        || (item is Row r && (r.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || r.Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase)));

    protected override UIElement Body()
    {
        list = null;
        if (items.Count == 0) return Ui.Empty(Loc.T("rb.empty"), Again("Primario"));
        var summary = Ui.MonoLine(Loc.T("rb.summary", Loc.Bytes(items.Sum(i => i.Size)), Loc.Number(items.Count)), Ui.Small, "Texto2", FontWeights.Medium);
        summary.Margin = new(0, 0, 0, 8);
        list = Ui.List(Loc.T("nav.recycle"), items.Select(i => new Row
        {
            Title = Path.GetFileName(i.OriginalPath),
            Icon = i.IsDirectory ? FileIcons.Folder(wideSlot: true) : FileIcons.ForFile(i.OriginalPath),
            IconWidth = FileIcons.BadgeWidth,
            Detail = Path.GetDirectoryName(i.OriginalPath) ?? "",
            Extra = Loc.Date(i.DeletedUtc),
            Value = Loc.Bytes(i.Size),
            SortExtra = i.DeletedUtc.Ticks,
            SortValue = i.Size,
            Tag = i,
        }).ToList(), new Cols("col.name", detail: ("col.folder", 0), extra: ("col.deleted", 160), value: ("col.size", 120), checks: true));
        var shown = list;
        shown.Items.Filter = Matches;
        shown.SelectionChanged += (_, _) =>
        {
            var can = shown.SelectedItems.Count > 0 && !Shell.Busy;
            restore!.Offer(can);
            delete!.Offer(can);
            if (toggle is not null)
            {
                var label = Loc.T(shown.Items.Count > 0 && shown.SelectedItems.Count == shown.Items.Count ? "sel.none" : "sel.all");
                toggle.Content = label;
                System.Windows.Automation.AutomationProperties.SetName(toggle, label);
            }
        };
        Ui.AttachContextMenu(shown, row =>
        {
            if (row?.Tag is not RecycleItem rec || Shell.Busy) return null;
            var targets = Chosen.Count > 0 && Chosen.Contains(rec) ? Chosen : [rec];
            var menu = new ContextMenu();
            menu.Items.Add(Ui.MenuAction(Loc.T("rb.restore"), () => { _ = Act(targets, restoring: true); }));
            menu.Items.Add(Ui.MenuAction(Loc.T("copy.path"), () => Ui.TryCopyText(rec.OriginalPath)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.MenuAction(Loc.T("rb.delete"), () => { _ = Act(targets, restoring: false); }, danger: true));
            return menu;
        });
        return Ui.Fill(summary.Dock(Dock.Top), list);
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
