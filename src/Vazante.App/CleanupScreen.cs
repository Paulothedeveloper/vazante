using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Vazante.Core;

namespace Vazante.App;

internal sealed class CleanupScreen(Shell shell) : Screen(shell)
{
    const int MaxInspectRows = 500;
    public override string Id => "cleanup";
    protected override string? Description => Loc.T("desc.cleanup");

    static readonly (CleanupCategory? Value, string Key)[] CategoryOptions =
    [
        (null, "filter.all"),
        (CleanupCategory.BrowsersAndSites, "cl.cat.BrowsersAndSites"),
        (CleanupCategory.AppsAndSoftware, "cl.cat.AppsAndSoftware"),
        (CleanupCategory.GamesAndGpu, "cl.cat.GamesAndGpu"),
        (CleanupCategory.SystemAndLogs, "cl.cat.SystemAndLogs"),
        (CleanupCategory.DevTools, "cl.cat.DevTools"),
    ];

    IReadOnlyList<CachePreview> caches = [];
    IReadOnlyList<Batch> batches = [];
    IReadOnlyList<RegBackupRecord> regBackups = [];
    bool quarantine;
    bool syncing;
    string filter = "";
    CleanupCategory? categoryFilter;
    // Redesenhar (aviso dispensado, idioma, aba, reanalise) nao pode remarcar o que o usuario tirou.
    readonly HashSet<string> unchecked_ = [];
    readonly HashSet<string> checkedReview_ = [];

    // Reanalisa a cada visita: a confirmacao mostra quantidade e tamanho, que nao podem ser de horas atras.
    public override void Shown()
    {
        if (!Loading) _ = Refresh();
    }

    Task Refresh() => Load(async ct =>
    {
        var found = await Data.Caches(ct);
        var all = await Task.Run(Data.Batches, ct);
        var regs = await Task.Run(Data.RegBackups, ct);
        return (found, all, regs);
    }, r =>
    {
        caches = r.found.Where(p => p.Files.Count > 0).OrderByDescending(p => p.Bytes).ToList();
        batches = r.all.Where(b => b.Kind == BatchKind.Quarantine && b.State is not (BatchState.Restored or BatchState.Deleted or BatchState.Empty)).ToList();
        regBackups = r.regs;
    });

    List<RegBackupRecord> StandaloneRegs()
    {
        var batchIds = batches.Select(b => b.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return regBackups.Where(r => string.IsNullOrEmpty(r.BatchId) || !batchIds.Contains(r.BatchId)).ToList();
    }

    RegBackupRecord? LinkedReg(Batch b) =>
        regBackups.FirstOrDefault(r => string.Equals(r.BatchId, b.Id, StringComparison.OrdinalIgnoreCase));

    static string Name(CacheDef def) => Strings.All.ContainsKey("cache." + def.Id) ? Loc.T("cache." + def.Id) : def.Name;

    ListBox? list;
    Button? move, toggle, inspectBtn, catBtn, restore, delete, open;

    protected override IEnumerable<UIElement> Tabs()
    {
        yield return Ui.Tab("cl.caches", Loc.T("cl.caches"), "cl", !quarantine, () => Switch(false), "Modo");
        yield return Ui.Tab("cl.quarantine", Loc.T("cl.quarantine", Loc.Number(batches.Count + StandaloneRegs().Count)), "cl", quarantine, () => Switch(true), "Modo");
        if (!quarantine && caches.Count > 0)
            yield return catBtn = BuildCategoryMenu();
    }

    Button BuildCategoryMenu()
    {
        var menu = new ContextMenu();
        foreach (var (val, key) in CategoryOptions)
        {
            var count = val is null ? caches.Count : caches.Count(c => c.Def.Category == val);
            var bytes = val is null ? caches.Sum(c => c.Bytes) : caches.Where(c => c.Def.Category == val).Sum(c => c.Bytes);
            var label = val is null ? Loc.T(key) : $"{Loc.T(key)} ({Loc.Number(count)}, {Loc.Bytes(bytes)})";
            var item = new MenuItem { Header = label, Tag = val };
            item.Click += (_, _) => SetCategoryFilter(val);
            menu.Items.Add(item);
        }
        Button? btn = null;
        btn = Ui.Button("cl.catfilter", CategoryButtonLabel(), () =>
        {
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        });
        btn.Margin = new(12, 0, 8, 8);
        btn.ContextMenu = menu;
        return btn;
    }

    string CategoryButtonLabel()
    {
        var key = CategoryOptions.FirstOrDefault(o => o.Value == categoryFilter).Key ?? "filter.all";
        return Loc.T("cl.cat.btn", Loc.T(key));
    }

    internal void SetCategoryFilter(CleanupCategory? next)
    {
        if (categoryFilter == next) return;
        categoryFilter = next;
        Render();
    }

    internal void OpenCategory(CleanupCategory? cat)
    {
        quarantine = false;
        categoryFilter = cat;
        Render();
    }

    internal void OpenQuarantine()
    {
        quarantine = true;
        Render();
    }

    Button Analyze(string? style = null) => Ui.Button("analyze", Loc.T("analyze"), () => { Notice = null; _ = Refresh(); }, style);

    protected override IEnumerable<UIElement> Toolbar()
    {
        if (!quarantine)
        {
            if (caches.Count == 0) yield break;
            yield return move = Ui.Button("cl.move", Loc.T("cl.move", Loc.Bytes(0)), () => { _ = Quarantine(Chosen); }, "Primario");
            yield return inspectBtn = Ui.Button("cl.inspect", Loc.T("cl.inspect"), () => { _ = InspectFocusedAsync(); });
            inspectBtn.Offer(false);
            yield return toggle = Ui.Button("cl.toggle", Loc.T("sel.none"), ToggleAll);
            yield return Analyze();
            var box = Ui.Search(Loc.T("filter.list"), filter, text =>
            {
                filter = text;
                if (list is not null)
                {
                    syncing = true;
                    try { list.Items.Filter = Matches; }
                    finally { syncing = false; }
                    Update();
                }
            });
            box.Width = 200;
            yield return box;
            yield break;
        }
        if (batches.Count == 0 && StandaloneRegs().Count == 0) yield break;
        yield return restore = Ui.Button("cl.restore", Loc.T("cl.restore"), () => { _ = Restore(); });
        yield return delete = Ui.Button("cl.delete", Loc.T("cl.delete"), () => { _ = Delete(); }, "Perigo");
        yield return open = Ui.Button("cl.open", Loc.T("cl.open"), Explore);
        var qbox = Ui.Search(Loc.T("filter.list"), filter, text => { filter = text; if (list is not null) list.Items.Filter = Matches; });
        qbox.Width = 200;
        yield return qbox;
    }

    void ToggleAll()
    {
        if (list is null) return;
        if (list.SelectedItems.Count == list.Items.Count) list.UnselectAll();
        else list.SelectAll();
    }

    void Switch(bool value)
    {
        quarantine = value;
        Shell.Dispatcher.BeginInvoke(Swap);
    }

    bool Matches(object item)
    {
        if (item is not Row r) return false;
        if (!quarantine && categoryFilter is { } wanted && r.Tag is CachePreview cp && cp.Def.Category != wanted)
            return false;
        return string.IsNullOrWhiteSpace(filter)
            || r.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || r.Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || r.Info.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
    }

    List<CachePreview> Chosen => list?.Selected<CachePreview>().ToList() ?? [];
    CachePreview? FocusedCache => (list?.SelectedItem as Row)?.Tag as CachePreview;
    Batch? Batch => (list?.SelectedItem as Row)?.Tag as Batch;
    RegBackupRecord? SelectedReg => (list?.SelectedItem as Row)?.Tag as RegBackupRecord;

    bool ShouldSelectByDefault(CacheDef def) =>
        def.Risk == CleanupRisk.Safe ? !unchecked_.Contains(def.Id) : checkedReview_.Contains(def.Id);

    void Update()
    {
        if (!quarantine && move is not null)
        {
            var chosen = Chosen;
            move.Content = Loc.T("cl.move", Loc.Bytes(chosen.Sum(c => c.Bytes)));
            AutomationProperties.SetName(move, (string)move.Content);
            move.Offer(chosen.Count > 0 && !Shell.Busy);
            inspectBtn?.Offer((FocusedCache is not null || chosen.Count > 0 || list?.Items.Count > 0) && !Shell.Busy);
            if (toggle is not null && list is not null)
            {
                var label = Loc.T(list.Items.Count > 0 && chosen.Count == list.Items.Count ? "sel.none" : "sel.all");
                toggle.Content = label;
                AutomationProperties.SetName(toggle, label);
            }
        }
        else if (restore is not null)
        {
            var can = (BatchRows.Actionable(Batch) || SelectedReg is not null) && !Shell.Busy;
            restore.Offer(can);
            delete!.Offer(can);
            // Explorer fica desligado no modo de teste, como qualquer outro processo externo.
            open!.Offer(Folder(Batch) is not null && Data.Sandbox is null);
        }
    }

    string BuildSmartSummary()
    {
        var totalBytes = caches.Sum(c => c.Bytes);
        var parts = new List<string> { Loc.T("cl.smart.total", Loc.Bytes(totalBytes), Loc.Number(caches.Count)) };
        foreach (var cat in new[] { CleanupCategory.BrowsersAndSites, CleanupCategory.AppsAndSoftware, CleanupCategory.GamesAndGpu, CleanupCategory.SystemAndLogs, CleanupCategory.DevTools })
        {
            var b = caches.Where(c => c.Def.Category == cat).Sum(c => c.Bytes);
            if (b > 0) parts.Add($"{Loc.T("cl.cat." + cat)}: {Loc.Bytes(b)}");
        }
        return string.Join(" · ", parts);
    }

    internal async Task InspectFocusedAsync()
    {
        var target = FocusedCache ?? Chosen.FirstOrDefault() ?? (list is { Items.Count: > 0 } ? (list.Items[0] as Row)?.Tag as CachePreview : null);
        if (target is null) return;
        await InspectCacheAsync(target);
    }

    internal async Task InspectCacheAsync(CachePreview preview)
    {
        await Shell.InfoWide(() => Loc.T("cl.inspect.title", Name(preview.Def)), () => BuildInspector(preview));
    }

    UIElement BuildInspector(CachePreview preview)
    {
        var stack = new StackPanel();
        var riskColor = preview.Def.Risk == CleanupRisk.Safe ? "RecGood" : "RecPartial";
        var riskText = Ui.Wrap(Loc.T("cl.inspect.meta",
            Loc.T("cl.cat." + preview.Def.Category),
            Loc.T("cl.risk." + preview.Def.Risk),
            Loc.Number(preview.Files.Count),
            Loc.Bytes(preview.Bytes)), Ui.Small, riskColor);
        riskText.FontWeight = FontWeights.SemiBold;
        riskText.Margin = new(0, 0, 0, 6);
        stack.Children.Add(riskText);

        var dirLine = Ui.Wrap(preview.Def.Dir, Ui.Small, "Texto2");
        dirLine.FontFamily = Ui.Mono;
        dirLine.Margin = new(0, 0, 0, 8);
        stack.Children.Add(dirLine);

        var actions = new WrapPanel { Margin = new(0, 0, -8, 10) };
        actions.Children.Add(Ui.Button("cl.insp.copy", Loc.T("copy.path"), () => Ui.TryCopyText(preview.Def.Dir)));
        if (Data.Sandbox is null && Directory.Exists(preview.Def.Dir))
            actions.Children.Add(Ui.Button("cl.insp.open", Loc.T("st.open"), () => Ui.Explore(Data, preview.Def.Dir)));
        stack.Children.Add(actions);

        var ordered = preview.Files.OrderByDescending(f => f.Size).ToList();
        var shown = ordered.Take(MaxInspectRows).Select(f =>
        {
            var rel = Path.GetRelativePath(preview.Def.Dir, Path.GetDirectoryName(f.Path) ?? preview.Def.Dir);
            return new Row
            {
                Title = Path.GetFileName(f.Path),
                Icon = FileIcons.ForFile(f.Path),
                IconWidth = FileIcons.BadgeWidth,
                Detail = rel == "." ? Path.GetFileName(preview.Def.Dir) : rel,
                Extra = Loc.Date(f.ModifiedUtc),
                Value = Loc.Bytes(f.Size),
                SortExtra = f.ModifiedUtc.Ticks,
                SortValue = f.Size,
                Tag = f,
            };
        }).ToList();

        var fileList = Ui.List(Name(preview.Def), shown, new Cols("col.name", detail: ("col.folder", 0), extra: ("col.modified", 140), value: ("col.size", 104)));
        fileList.Height = 260;
        Ui.AttachContextMenu(fileList, row =>
        {
            if (row?.Tag is not FileEntry fe) return null;
            var menu = new ContextMenu();
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.explorer"), () => Ui.ExploreSelect(Data, fe.Path, isDirectory: false), enabled: Data.Sandbox is null));
            menu.Items.Add(Ui.MenuAction(Loc.T("copy.path"), () => Ui.TryCopyText(fe.Path)));
            return menu;
        });

        var well = new Border
        {
            Background = Ui.Brush("Fundo"),
            BorderBrush = Ui.Brush("Borda"),
            BorderThickness = new(1),
            CornerRadius = new(8),
            Padding = new(4),
            Child = fileList,
        };
        stack.Children.Add(well);

        if (ordered.Count > MaxInspectRows)
        {
            var note = Ui.Wrap(Loc.T("cl.inspect.more", Loc.Number(MaxInspectRows), Loc.Number(ordered.Count)), Ui.Small, "Texto2");
            note.Margin = new(0, 8, 0, 0);
            stack.Children.Add(note);
        }
        return stack;
    }

    protected override UIElement Body()
    {
        UIElement body;
        if (!quarantine)
        {
            list = caches.Count == 0 ? null : Ui.List(Loc.T("cl.caches"), caches.Select(p => new Row
            {
                Title = Name(p.Def),
                Icon = FileIcons.Folder(wideSlot: false),
                IconWidth = FileIcons.FolderWidth,
                Detail = $"{Loc.T("cl.cat." + p.Def.Category)} · {p.Def.Dir}",
                Info = Loc.T("cl.risk." + p.Def.Risk),
                InfoForeground = Ui.Brush(p.Def.Risk == CleanupRisk.Safe ? "RecGood" : "RecPartial"),
                InfoWeight = FontWeights.SemiBold,
                SortInfo = (long)p.Def.Risk,
                Extra = Loc.Number(p.Files.Count),
                Value = Loc.Bytes(p.Bytes),
                SortExtra = p.Files.Count,
                SortValue = p.Bytes,
                Tag = p,
            }).ToList(), new Cols("col.name", detail: ("col.folder", 0), info: ("col.safety", 136), extra: ("col.files", 96), value: ("col.size", 112), checks: true));

            if (list is not null)
            {
                var shown = list;
                syncing = true;
                try
                {
                    shown.Items.Filter = Matches;
                    foreach (var row in shown.Items.Cast<Row>())
                        if (ShouldSelectByDefault(((CachePreview)row.Tag!).Def)) shown.SelectedItems.Add(row);
                }
                finally { syncing = false; }
                shown.SelectionChanged += (_, e) =>
                {
                    if (syncing) return;
                    foreach (Row row in e.RemovedItems)
                    {
                        var def = ((CachePreview)row.Tag!).Def;
                        if (def.Risk == CleanupRisk.Safe) unchecked_.Add(def.Id);
                        else checkedReview_.Remove(def.Id);
                    }
                    foreach (Row row in e.AddedItems)
                    {
                        var def = ((CachePreview)row.Tag!).Def;
                        if (def.Risk == CleanupRisk.Safe) unchecked_.Remove(def.Id);
                        else checkedReview_.Add(def.Id);
                    }
                };
                shown.MouseDoubleClick += (_, e) =>
                {
                    if (e.ChangedButton == MouseButton.Left && shown.SelectedItem is Row { Tag: CachePreview cp })
                        _ = InspectCacheAsync(cp);
                };
                Ui.AttachContextMenu(shown, row =>
                {
                    if (row?.Tag is not CachePreview cp || Shell.Busy) return null;
                    var menu = new ContextMenu();
                    menu.Items.Add(Ui.MenuAction(Loc.T("cl.inspect"), () => { _ = InspectCacheAsync(cp); }));
                    menu.Items.Add(Ui.MenuAction(Loc.T("ctx.explorer"), () => Ui.Explore(Data, cp.Def.Dir), enabled: Data.Sandbox is null && Directory.Exists(cp.Def.Dir)));
                    menu.Items.Add(Ui.MenuAction(Loc.T("copy.path"), () => Ui.TryCopyText(cp.Def.Dir)));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(Ui.MenuAction(Loc.T("cl.clean.one"), () => { _ = Quarantine([cp]); }));
                    return menu;
                });

                var sum = Ui.MonoLine(BuildSmartSummary(), Ui.Small, "Texto2", FontWeights.Medium);
                sum.Margin = new(0, 0, 0, 8);
                body = Ui.Fill(sum.Dock(Dock.Top), list);
            }
            else
            {
                body = Ui.Empty(Loc.T("cl.empty"), Analyze("Primario"));
            }
        }
        else
        {
            var standaloneRegs = StandaloneRegs();
            var qRows = batches.Select(b =>
            {
                var r = BatchRows.Row(b);
                if (LinkedReg(b) is null) return r;
                return new Row
                {
                    Title = r.Title + Loc.T("cl.reg.suffix"),
                    Detail = r.Detail,
                    Info = r.Info,
                    InfoFont = r.InfoFont,
                    Extra = r.Extra,
                    Value = r.Value,
                    SortInfo = r.SortInfo,
                    SortExtra = r.SortExtra,
                    SortValue = r.SortValue,
                    Tag = b,
                };
            }).Concat(standaloneRegs.Select(reg => new Row
            {
                Title = Loc.T("cl.reg.title", reg.ProgramName),
                Detail = Loc.T("state.InQuarantine"),
                Info = Loc.Number(reg.Keys.Count),
                InfoFont = Ui.Mono,
                Extra = Loc.Date(reg.CreatedUtc),
                Value = "",
                SortInfo = reg.Keys.Count,
                SortExtra = reg.CreatedUtc.Ticks,
                SortValue = 0,
                Tag = reg,
            })).ToList();

            list = qRows.Count == 0 ? null : Ui.List(Loc.T("nav.cleanup"), qRows, BatchRows.Columns);
            if (list is null) body = Ui.Empty(Loc.T("cl.noquarantine"), Ui.Button("cl.see", Loc.T("cl.see"), () => Switch(false), "Primario"));
            else
            {
                Ui.AttachContextMenu(list, row =>
                {
                    if (row?.Tag is null || Shell.Busy) return null;
                    var menu = new ContextMenu();
                    var can = BatchRows.Actionable(Batch) || SelectedReg is not null;
                    menu.Items.Add(Ui.MenuAction(Loc.T("cl.restore"), () => { _ = Restore(); }, enabled: can));
                    if (Folder(Batch) is { } folder && Data.Sandbox is null)
                        menu.Items.Add(Ui.MenuAction(Loc.T("cl.open"), () => Ui.Explore(Data, folder)));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(Ui.MenuAction(Loc.T("cl.delete"), () => { _ = Delete(); }, enabled: can, danger: true));
                    return menu;
                });
                var sum = Ui.MonoLine(Loc.T("cl.qsummary", Loc.Bytes(batches.Sum(b => b.Bytes)), Loc.Number(qRows.Count)), Ui.Small, "Texto2", FontWeights.Medium);
                sum.Margin = new(0, 0, 0, 8);
                body = Ui.Fill(sum.Dock(Dock.Top), list);
            }
        }
        if (list is not null)
        {
            syncing = true;
            try { list.Items.Filter = Matches; }
            finally { syncing = false; }
            list.SelectionChanged += (_, _) => Update();
        }
        // Quarentena abre com o primeiro lote marcado: as acoes aparecem sem texto explicando.
        if (quarantine && list is not null) list.SelectedIndex = 0;
        Update();
        return body;
    }

    async Task Quarantine(IReadOnlyList<CachePreview> selected)
    {
        var files = selected.SelectMany(p => p.Files).ToList();
        if (files.Count == 0) return;
        var bytes = Meter.Total(files);
        if (!await Shell.Confirm(() => Loc.T("cl.confirm.title"), () => Ui.Wrap(Loc.T("cl.confirm.body", Loc.Number(files.Count), Loc.Bytes(bytes))), "cl.confirm.go")) return;
        await Operate(files.Count, (p, ct) => new Batches(Data.Env).QuarantineAsync(files, p, ct), Summary);
        await Refresh();
    }

    async Task Restore()
    {
        if (SelectedReg is { } reg)
        {
            if (!await Shell.Confirm(() => Loc.T("cl.restore.title"), () => Ui.Wrap(Loc.T("cl.reg.restore.body", Loc.Number(reg.Keys.Count), reg.ProgramName)), "cl.restore")) return;
            await Operate(reg.Keys.Count, (_, ct) => Data.RestoreRegBackup(reg.Id, ct), r =>
                new(() => Loc.T("cl.reg.restored", Loc.Number(r.Restored)),
                    () => r.Failed.Select(f => new Row { Title = f.Path, Extra = Loc.Reason(f.Reason) }).ToList(),
                    Failed: r.Restored == 0 && r.Skipped > 0));
            await Refresh();
            return;
        }
        if (Batch is not { } b) return;
        var linked = LinkedReg(b);
        var body = Loc.T("cl.restore.body", Loc.Number(b.Count), Loc.Bytes(b.Bytes))
            + (linked is not null ? "\n\n" + Loc.T("cl.reg.restore.body", Loc.Number(linked.Keys.Count), linked.ProgramName) : "");
        if (!await Shell.Confirm(() => Loc.T("cl.restore.title"), () => Ui.Wrap(body), "cl.restore")) return;
        await Operate(b.Count, async (p, ct) =>
        {
            var res = await new Batches(Data.Env).UndoAsync(b.Id, p, ct);
            if (linked is not null && !res.Cancelled) await Data.RestoreRegBackup(linked.Id, ct);
            return res;
        }, Summary);
        await Refresh();
    }

    async Task Delete()
    {
        if (SelectedReg is { } reg)
        {
            if (!await Shell.Confirm(() => Loc.T("cl.delete.title"), () => Ui.Wrap(Loc.T("cl.reg.delete.body", reg.ProgramName)), "delete", danger: true)) return;
            Data.DeleteRegBackup(reg.Id);
            await Refresh();
            return;
        }
        if (Batch is not { } b) return;
        var (count, bytes) = (b.Count, b.Bytes);
        if (!await Shell.Confirm(() => Loc.T("cl.delete.title"), () => Ui.Wrap(Loc.T("cl.delete.body", Loc.Number(count), Loc.Bytes(bytes)) + "\n\n" + BatchRows.Row(b).Title), "delete", danger: true)) return;
        await Operate(count, (p, ct) => new Batches(Data.Env).DeleteAsync(b.Id, count, bytes, p, ct), Summary);
        if (LinkedReg(b) is { } linked) Data.DeleteRegBackup(linked.Id);
        await Refresh();
    }

    /// <summary>So para lotes sem acoes (orfao ou suspeito): a pasta continua acessivel pelo Explorer.</summary>
    static string? Folder(Batch? b) => b switch
    {
        { State: BatchState.Orphan } => b.OrphanDir,
        { State: BatchState.Suspect, Items.Count: > 0 } => Path.GetDirectoryName(b.Items[0].Move.Destino),
        _ => null,
    };

    void Explore() => Ui.Explore(Data, Folder(Batch));
}
