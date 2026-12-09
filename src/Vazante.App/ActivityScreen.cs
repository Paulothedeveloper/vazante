using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

internal sealed class ActivityScreen(Shell shell) : Screen(shell)
{
    public override string Id => "activity";

    IReadOnlyList<ActivityRecord>? data;
    string areaFilter = "";
    string filter = "";
    ListBox? list;

    public override void Shown() { if (!Loading) _ = Refresh(); }

    Task Refresh() => Load(ct => Task.Run(Data.Activity, ct), d => data = d);

    protected override IEnumerable<UIElement> Tabs()
    {
        if (data is not { Count: > 0 }) yield break;
        yield return Ui.Tab("ac.f.all", Loc.T("filter.all"), "acf", areaFilter == "", () => SetArea(""), "Modo");
        yield return Ui.Tab("ac.f.lote", Loc.T("area.lote"), "acf", areaFilter == "lote", () => SetArea("lote"), "Modo");
        yield return Ui.Tab("ac.f.lixeira", Loc.T("area.lixeira"), "acf", areaFilter == "lixeira", () => SetArea("lixeira"), "Modo");
        yield return Ui.Tab("ac.f.programas", Loc.T("area.programas"), "acf", areaFilter == "programas", () => SetArea("programas"), "Modo");
        yield return Ui.Tab("ac.f.recuperacao", Loc.T("area.recuperacao"), "acf", areaFilter == "recuperacao", () => SetArea("recuperacao"), "Modo");
    }

    void SetArea(string next)
    {
        if (areaFilter == next) return;
        areaFilter = next;
        if (list is not null) list.Items.Filter = Matches;
    }

    protected override IEnumerable<UIElement> Toolbar()
    {
        if (data is not { Count: > 0 }) yield break;
        var box = Ui.Search(Loc.T("filter.list"), filter, text => { filter = text; if (list is not null) list.Items.Filter = Matches; });
        box.Width = 220;
        yield return box;
        yield return Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); });
    }

    bool Matches(object item)
    {
        if (item is not Row { Tag: ActivityRecord r } row) return false;
        if (areaFilter.Length > 0 && !r.Area.Equals(areaFilter, StringComparison.OrdinalIgnoreCase)) return false;
        return string.IsNullOrWhiteSpace(filter)
            || row.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || row.Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
    }

    protected override UIElement Body()
    {
        list = null;
        if (data is null || data.Count == 0) return Ui.Empty(Loc.T("ac.empty"), Ui.Button("ov.review", Loc.T("ov.review"), () => Shell.Go("cleanup"), "Primario"), Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); }));
        const string uninstaller = "desinstalador: ";
        const string deep = "limpeza profunda: ";
        const string regRestore = "restaurar registro: ";
        list = Ui.List(Loc.T("nav.activity"), data.Select(r => new Row
        {
            Title = r.Action.StartsWith(uninstaller, StringComparison.Ordinal) ? Loc.T("act.desinstalador", r.Action[uninstaller.Length..])
                : r.Action.StartsWith(deep, StringComparison.Ordinal) ? Loc.T("act.deep", r.Action[deep.Length..])
                : r.Action.StartsWith(regRestore, StringComparison.Ordinal) ? Loc.T("act.regrestore", r.Action[regRestore.Length..])
                : Loc.T("act." + r.Action),
            Detail = Loc.T("area." + r.Area),
            // Zero nao e informacao: sem "0 pulados" nem "0 B".
            Info = Loc.Number(r.Done) + (r.Skipped > 0 ? ", " + Loc.T("ac.skipped", Loc.Number(r.Skipped)) : ""),
            InfoFont = Ui.Mono,
            Extra = Loc.Date(r.Utc),
            Value = r.Bytes > 0 ? Loc.Bytes(r.Bytes) : "",
            SortInfo = r.Done,
            SortExtra = r.Utc.Ticks,
            SortValue = r.Bytes,
            Tag = r,
        }).ToList(), new Cols("col.action", detail: ("col.area", 128), info: ("col.items", 152), extra: ("col.date", 160), value: ("col.size", 112)));
        list.Items.Filter = Matches;
        return list;
    }
}
