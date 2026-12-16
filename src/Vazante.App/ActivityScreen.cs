using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Vazante.Core;

namespace Vazante.App;

internal sealed class ActivityScreen(Shell shell) : Screen(shell)
{
    public override string Id => "activity";

    IReadOnlyList<ActivityRecord>? data;
    IReadOnlyList<Batch> batches = [];
    string areaFilter = "";
    string filter = "";
    IconViewSize iconSize = Settings.LoadPrefs(shell.Data.Env).DefaultIconSize;
    ListBox? list;
    TextBlock? summary;
    Button? detailsBtn, gotoBtn;

    internal void ApplySavedPrefs()
    {
        var next = Settings.LoadPrefs(Data.Env).DefaultIconSize;
        if (iconSize == next) return;
        iconSize = next;
        if (Shell.Current == this) Render();
    }

    internal void SetIconSize(IconViewSize next)
    {
        if (iconSize == next) return;
        iconSize = next;
        Render();
    }

    public override void Shown() { if (!Loading) _ = Refresh(); }

    Task Refresh() => Load(ct => Task.Run(() => (Data.Activity(), Data.Batches()), ct), r =>
    {
        data = r.Item1;
        batches = r.Item2;
    });

    protected override IEnumerable<UIElement> Tabs()
    {
        if (data is not { Count: > 0 }) yield break;
        yield return Ui.Tab("ac.f.all", Loc.T("filter.all"), "acf", areaFilter == "", () => SetArea(""), "Modo");
        yield return Ui.Tab("ac.f.lote", Loc.T("area.lote"), "acf", areaFilter == "lote", () => SetArea("lote"), "Modo");
        yield return Ui.Tab("ac.f.lixeira", Loc.T("area.lixeira"), "acf", areaFilter == "lixeira", () => SetArea("lixeira"), "Modo");
        yield return Ui.Tab("ac.f.programas", Loc.T("area.programas"), "acf", areaFilter == "programas", () => SetArea("programas"), "Modo");
        yield return Ui.Tab("ac.f.recuperacao", Loc.T("area.recuperacao"), "acf", areaFilter == "recuperacao", () => SetArea("recuperacao"), "Modo");
        yield return Ui.Tab("ac.f.desempenho", Loc.T("area.desempenho"), "acf", areaFilter == "desempenho", () => SetArea("desempenho"), "Modo");
        yield return Ui.BuildViewSizeMenu("ac.view", iconSize, SetIconSize);
    }

    void SetArea(string next)
    {
        if (areaFilter == next) return;
        areaFilter = next;
        ApplyFilter();
    }

    protected override IEnumerable<UIElement> Toolbar()
    {
        if (data is not { Count: > 0 }) yield break;
        var box = Ui.Search(Loc.T("filter.list"), filter, text => { filter = text; ApplyFilter(); });
        box.Width = 220;
        yield return box;
        yield return Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); });
        yield return detailsBtn = Ui.Button("ac.details", Loc.T("ac.details"), () => { _ = ShowDetails(); });
        yield return gotoBtn = Ui.Button("ac.goto", Loc.T("ac.goto"), GoToArea);
        yield return Ui.Button("ac.export", Loc.T("ac.export"), () => { _ = ExportCsv(); });
        yield return Ui.Button("ac.clear", Loc.T("ac.clear"), () => { _ = ClearHistory(); }, "Perigo");
        UpdateSelection();
    }

    ActivityRecord? Selected => (list?.SelectedItem as Row)?.Tag as ActivityRecord;

    void ApplyFilter()
    {
        if (list is not null) list.Items.Filter = Matches;
        UpdateSummary();
        UpdateSelection();
    }

    void UpdateSummary()
    {
        if (summary is null || list is null) return;
        var visible = list.Items.Cast<Row>().Select(r => (ActivityRecord)r.Tag!).ToList();
        var text = Loc.T("ac.summary", Loc.Number(visible.Count), Loc.Number(visible.Sum(r => r.Done)), Loc.Bytes(visible.Sum(r => r.Bytes)));
        summary.Text = text;
        summary.ToolTip = text;
    }

    void UpdateSelection()
    {
        if (detailsBtn is null) return;
        var r = Selected;
        detailsBtn.Offer(r is not null && !Shell.Busy);
        gotoBtn!.Offer(r is not null && TargetArea(r) is not null && !Shell.Busy);
    }

    static string? TargetArea(ActivityRecord r) => r.Area switch
    {
        "lote" => r.Action is "organizar" or "desfazer" ? "organize" : "cleanup",
        "lixeira" => "recycle",
        "programas" => "programs",
        "recuperacao" => "recovery",
        "desempenho" => "performance",
        _ => null,
    };

    void GoToArea()
    {
        if (Selected is { } r && TargetArea(r) is { } area) Shell.Go(area);
    }

    bool Matches(object item)
    {
        if (item is not Row { Tag: ActivityRecord r } row) return false;
        if (areaFilter.Length > 0 && !r.Area.Equals(areaFilter, StringComparison.OrdinalIgnoreCase)) return false;
        return string.IsNullOrWhiteSpace(filter)
            || row.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || row.Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
    }

    static string FormatAction(ActivityRecord r)
    {
        const string uninstaller = "desinstalador: ";
        const string deep = "limpeza profunda: ";
        const string regRestore = "restaurar registro: ";
        const string kill = "encerrar processo: ";
        const string killTree = "encerrar arvore: ";
        const string prio = "prioridade: ";
        const string trimRam = "liberar ram: ";
        return r.Action.StartsWith(uninstaller, StringComparison.Ordinal) ? Loc.T("act.desinstalador", r.Action[uninstaller.Length..])
            : r.Action.StartsWith(deep, StringComparison.Ordinal) ? Loc.T("act.deep", r.Action[deep.Length..])
            : r.Action.StartsWith(regRestore, StringComparison.Ordinal) ? Loc.T("act.regrestore", r.Action[regRestore.Length..])
            : r.Action.StartsWith(kill, StringComparison.Ordinal) ? Loc.T("act.kill", r.Action[kill.Length..])
            : r.Action.StartsWith(killTree, StringComparison.Ordinal) ? Loc.T("act.killtree", r.Action[killTree.Length..])
            : r.Action.StartsWith(prio, StringComparison.Ordinal) ? Loc.T("act.prio", r.Action[prio.Length..])
            : r.Action.StartsWith(trimRam, StringComparison.Ordinal) ? Loc.T("act.trimram", r.Action[trimRam.Length..])
            : Loc.T("act." + r.Action);
    }

    protected override UIElement Body()
    {
        list = null;
        summary = null;
        if (data is null || data.Count == 0) return Ui.Empty(Loc.T("ac.empty"), Ui.Button("ov.review", Loc.T("ov.review"), () => Shell.Go("cleanup"), "Primario"), Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); }));
        var (iw, ih) = Ui.IconDimensions(iconSize, false, squareApp: true);
        list = Ui.List(Loc.T("nav.activity"), data.Select(r => new Row
        {
            Title = FormatAction(r),
            Icon = FileIcons.ForActivity(r.Area, r.Action),
            IconWidth = iw,
            IconHeight = ih,
            Detail = Loc.T("area." + r.Area),
            Info = Loc.Number(r.Done),
            InfoFont = Ui.Mono,
            Extra = Loc.Date(r.Utc),
            Value = r.Bytes > 0 ? Loc.Bytes(r.Bytes) : "",
            SortInfo = r.Done,
            SortExtra = r.Utc.Ticks,
            SortValue = r.Bytes,
            Tag = r,
        }).ToList(), new Cols("col.action", detail: ("col.area", 132), info: ("col.items", 92), extra: ("col.date", 164), value: ("col.size", 112)));
        Ui.ApplyIconView(list, iconSize);
        list.Items.Filter = Matches;
        list.SelectionChanged += (_, _) => UpdateSelection();
        list.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left && Selected is not null) _ = ShowDetails(); };
        Ui.AttachContextMenu(list, BuildContextMenu);

        summary = Ui.MonoLine("", Ui.Small, "Texto2", FontWeights.Medium);
        summary.Margin = new(0, 0, 0, 8);
        UpdateSummary();
        UpdateSelection();
        return Ui.Fill(summary.Dock(Dock.Top), list);
    }

    internal ContextMenu? BuildContextMenu(Row? row)
    {
        var menu = new ContextMenu();
        if (row?.Tag is ActivityRecord r)
        {
            menu.Items.Add(Ui.MenuAction(Loc.T("ac.details"), () => { _ = ShowDetails(); }, !Shell.Busy));
            if (TargetArea(r) is { } area)
                menu.Items.Add(Ui.MenuAction(Loc.T("ac.goto"), () => Shell.Go(area), !Shell.Busy));
            menu.Items.Add(Ui.MenuAction(Loc.T("ac.copy"), () => CopyRecord(r)));
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(Ui.MenuAction(Loc.T("ac.export"), () => { _ = ExportCsv(); }, list is { Items.Count: > 0 } && !Shell.Busy));
        menu.Items.Add(Ui.MenuAction(Loc.T("ac.clear"), () => { _ = ClearHistory(); }, data is { Count: > 0 } && !Shell.Busy, danger: true));
        return menu;
    }

    void CopyRecord(ActivityRecord r)
    {
        var line = $"{Loc.Date(r.Utc)} | {Loc.T("area." + r.Area)} | {FormatAction(r)} | {Loc.Number(r.Done)} | {(r.Bytes > 0 ? Loc.Bytes(r.Bytes) : "0 B")}";
        if (Ui.TryCopyText(line))
        {
            Notice = new(() => Loc.T("copied"));
            Render();
        }
    }

    internal async Task ShowDetails()
    {
        if (Selected is not { } r) return;
        await Shell.Info(() => FormatAction(r), () => BuildDetails(r));
    }

    UIElement BuildDetails(ActivityRecord r)
    {
        var stack = new StackPanel();
        var itemsText = Loc.Number(r.Done) + (r.Skipped > 0 ? ", " + Loc.T("ac.skipped", Loc.Number(r.Skipped)) : "");
        var meta = Ui.Wrap(Loc.T("ac.det.meta", Loc.T("area." + r.Area), Loc.Date(r.Utc), itemsText, r.Bytes > 0 ? Loc.Bytes(r.Bytes) : "0 B"), Ui.Small, "Texto");
        meta.FontFamily = Ui.Mono;
        meta.Margin = new(0, 0, 0, 12);
        stack.Children.Add(meta);

        if (!string.IsNullOrWhiteSpace(r.BatchId))
        {
            var batch = batches.FirstOrDefault(b => string.Equals(b.Id, r.BatchId, StringComparison.OrdinalIgnoreCase));
            var stateText = batch is null ? r.BatchId : Loc.T("state." + batch.State);
            var batchLine = Ui.Wrap(Loc.T("ac.det.batch", r.BatchId, stateText), Ui.Small, "Texto2");
            batchLine.Margin = new(0, 0, 0, 8);
            stack.Children.Add(batchLine);

            if (batch is { Items.Count: > 0 })
            {
                var box = new StackPanel();
                foreach (var it in batch.Items.Take(20))
                {
                    var line = Ui.MonoLine(it.Move.Origem, Ui.Small, "Texto");
                    line.Margin = new(0, 0, 0, 4);
                    box.Children.Add(line);
                }
                if (batch.Items.Count > 20)
                    box.Children.Add(Ui.Wrap(Loc.T("ac.det.more", Loc.Number(batch.Items.Count - 20)), Ui.Small, "Texto2"));

                stack.Children.Add(new Border
                {
                    Background = Ui.Brush("Fundo"),
                    BorderBrush = Ui.Brush("BordaControle"),
                    BorderThickness = new(1),
                    CornerRadius = new(8),
                    Padding = new(12),
                    Child = box,
                });
            }
        }
        return stack;
    }

    internal async Task ExportCsv()
    {
        if (list is null || list.Items.Count == 0) return;
        if (await Shell.PickFolder() is not { } folder) return;
        var visible = list.Items.Cast<Row>().Select(r => (ActivityRecord)r.Tag!).ToList();
        try
        {
            var file = Data.ExportActivityCsv(visible, folder);
            Notice = new(() => Loc.T("ac.exported", file));
        }
        catch (Exception e)
        {
            Notice = new(() => Loc.T("error", Loc.Reason(Describe(e))), Failed: true);
        }
        Render();
    }

    internal async Task ClearHistory()
    {
        if (!await Shell.Confirm(() => Loc.T("ac.clear.title"), () => Ui.Wrap(Loc.T("ac.clear.body")), "ac.clear", danger: true)) return;
        Data.ClearActivity();
        await Refresh();
    }
}
