using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Vazante.Core;

namespace Vazante.App;

internal sealed class CleanupScreen(Shell shell) : Screen(shell)
{
    enum CleanupTab { Caches, Versions, Quarantine }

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

    static readonly (StaleFindingKind? Value, string Key)[] StaleKindOptions =
    [
        (null, "filter.all"),
        (StaleFindingKind.DuplicateProject, "cl.ver.k.DuplicateProject"),
        (StaleFindingKind.DuplicateInstaller, "cl.ver.k.DuplicateInstaller"),
        (StaleFindingKind.StaleBuildArtifact, "cl.ver.k.StaleBuildArtifact"),
        (StaleFindingKind.StaleFile, "cl.ver.k.StaleFile"),
    ];

    static readonly int[] AgeDayOptions = [7, 30, 60, 90, 180];

    IReadOnlyList<CachePreview> caches = [];
    IReadOnlyList<CacheSkip> skipped = [];
    IReadOnlyList<Batch> batches = [];
    long quarantineBytes;
    IReadOnlyList<RegBackupRecord> regBackups = [];
    IReadOnlyList<StaleFinding>? staleFindings;
    string? staleRoot;
    StaleFindingKind? staleKindFilter;
    int staleDays = 60;
    CleanupTab activeTab = CleanupTab.Caches;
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
        var held = await Task.Run(() => Core.Batches.QuarantineBytes(all), ct);
        return (found, all, regs, held);
    }, r =>
    {
        skipped = r.found.SelectMany(p => p.Skipped).OrderByDescending(s => s.Bytes).ToList();
        quarantineBytes = r.held;
        caches = r.found.Where(p => p.Files.Count > 0).OrderByDescending(p => p.Bytes).ToList();
        batches = r.all.Where(b => b.Kind == BatchKind.Quarantine && b.State is not (BatchState.Restored or BatchState.Deleted or BatchState.Empty)).ToList();
        regBackups = r.regs;
    });

    internal Task ScanStaleFolderAsync(string folder)
    {
        staleRoot = PathUtil.Normalize(folder);
        Notice = null;
        return Load(ct =>
        {
            var opts = new StaleScanOptions(StaleDays: staleDays);
            var prog = new Progress<StaleScanProgress>(p => SetProgress(() =>
                Loc.T("cl.ver.scanning", Loc.Number(p.ScannedDirs), Loc.Number(p.FindingsCount), Loc.Bytes(p.ReclaimableBytes))));
            return Data.ScanStale(staleRoot, opts, prog, ct);
        }, res => staleFindings = res, abandon: false);
    }

    async Task PickStaleFolderAsync()
    {
        if (await Shell.PickFolder() is { } folder)
            await ScanStaleFolderAsync(folder);
    }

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
    Button? verMove, verDetails, verToggle, verKindBtn, verAgeBtn;

    protected override IEnumerable<UIElement> Tabs()
    {
        yield return Ui.Tab("cl.caches", Loc.T("cl.caches"), "cl", activeTab == CleanupTab.Caches, () => Switch(CleanupTab.Caches), "Modo");
        yield return Ui.Tab("cl.versions", Loc.T("cl.versions"), "cl", activeTab == CleanupTab.Versions, () => Switch(CleanupTab.Versions), "Modo");
        yield return Ui.Tab("cl.quarantine", Loc.T("cl.quarantine", Loc.Number(batches.Count + StandaloneRegs().Count)), "cl", activeTab == CleanupTab.Quarantine, () => Switch(CleanupTab.Quarantine), "Modo");
        if (activeTab == CleanupTab.Caches && caches.Count > 0)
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
            var item = new MenuItem { Header = label };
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

    Button BuildStaleKindMenu()
    {
        var menu = new ContextMenu();
        var items = staleFindings ?? [];
        foreach (var (val, key) in StaleKindOptions)
        {
            var count = val is null ? items.Count : items.Count(f => f.Kind == val);
            var label = val is null ? Loc.T(key) : $"{Loc.T(key)} ({Loc.Number(count)})";
            var item = new MenuItem { Header = label };
            item.Click += (_, _) =>
            {
                if (staleKindFilter == val) return;
                staleKindFilter = val;
                Render();
            };
            menu.Items.Add(item);
        }
        var curKey = StaleKindOptions.FirstOrDefault(o => o.Value == staleKindFilter).Key ?? "filter.all";
        Button? btn = null;
        btn = Ui.Button("cl.ver.kind", Loc.T("rc.type", Loc.T(curKey)), () =>
        {
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        });
        btn.ContextMenu = menu;
        return btn;
    }

    Button BuildStaleAgeMenu()
    {
        var menu = new ContextMenu();
        foreach (var days in AgeDayOptions)
        {
            var d = days;
            var item = new MenuItem { Header = Loc.T("cl.ver.days", Loc.Number(d)) };
            item.Click += (_, _) =>
            {
                if (staleDays == d) return;
                staleDays = d;
                if (staleRoot is not null) _ = ScanStaleFolderAsync(staleRoot);
                else Render();
            };
            menu.Items.Add(item);
        }
        Button? btn = null;
        btn = Ui.Button("cl.ver.age", Loc.T("cl.ver.age", Loc.Number(staleDays)), () =>
        {
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        });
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
        activeTab = CleanupTab.Caches;
        categoryFilter = cat;
        Render();
    }

    internal void OpenQuarantine()
    {
        activeTab = CleanupTab.Quarantine;
        Render();
    }

    Button Analyze(string? style = null) => Ui.Button("analyze", Loc.T("analyze"), () => { Notice = null; _ = Refresh(); }, style);

    protected override IEnumerable<UIElement> Toolbar()
    {
        if (activeTab == CleanupTab.Caches)
        {
            if (caches.Count == 0) yield break;
            yield return move = Ui.Button("cl.move", Loc.T("cl.move", Loc.Bytes(0)), () => { _ = Quarantine(Chosen); }, "Primario");
            yield return inspectBtn = Ui.Button("cl.inspect", Loc.T("cl.inspect"), () => { _ = InspectFocusedAsync(); });
            inspectBtn.Offer(false);
            if (SkippedButton() is { } skippedBtn) yield return skippedBtn;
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

        if (activeTab == CleanupTab.Versions)
        {
            if (staleRoot is null) yield break;
            yield return Ui.Button("cl.ver.pick", Loc.T("or.choose"), () => { _ = PickStaleFolderAsync(); }, enabled: !Shell.Busy);
            yield return verAgeBtn = BuildStaleAgeMenu();
            if (staleFindings is not { Count: > 0 })
            {
                yield return Ui.Button("cl.ver.rescan", Loc.T("refresh"), () => { _ = ScanStaleFolderAsync(staleRoot); }, enabled: !Shell.Busy);
                yield break;
            }
            yield return verKindBtn = BuildStaleKindMenu();
            var vbox = Ui.Search(Loc.T("filter.list"), filter, text =>
            {
                filter = text;
                if (list is not null) list.Items.Filter = Matches;
                Update();
            });
            vbox.Width = 190;
            yield return vbox;
            yield return verDetails = Ui.Button("cl.ver.details", Loc.T("cl.ver.compare"), () => { _ = InspectStaleFocusedAsync(); });
            verDetails.Offer(false);
            yield return verToggle = Ui.Button("cl.ver.toggle", Loc.T("sel.all"), ToggleAll);
            yield return verMove = Ui.Button("cl.ver.move", Loc.T("cl.move", Loc.Bytes(0)), () => { _ = QuarantineFindingsAsync(SelectedFindings); }, "Primario");
            verMove.Offer(false);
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

    Button? SkippedButton() => skipped.Count == 0 ? null
        : Ui.Button("cl.skipped", Loc.T("cl.skipped", Loc.Number(skipped.Count)), () => { _ = Shell.InfoWide(() => Loc.T("cl.skipped.title"), BuildSkipped); });

    UIElement BuildSkipped()
    {
        var stack = new StackPanel();
        var intro = Ui.Wrap(Loc.T("cl.skipped.body", Loc.Bytes(skipped.Sum(s => s.Bytes))), Ui.Small, "Texto2");
        intro.Margin = new(0, 0, 0, 8);
        stack.Children.Add(intro);
        var rows = skipped.Take(MaxInspectRows).Select(s => new Row
        {
            Title = s.Path,
            Extra = Loc.Reason(s.Reason),
            Value = Loc.Bytes(s.Bytes),
            SortValue = s.Bytes,
            Tag = s,
        }).ToList();
        var skips = Ui.List(Loc.T("cl.skipped.title"), rows, new Cols("col.folder", extra: ("col.reason", 148), value: ("col.size", 104)));
        skips.Height = 260;
        stack.Children.Add(skips);
        if (skipped.Count > MaxInspectRows)
        {
            var note = Ui.Wrap(Loc.T("cl.inspect.more", Loc.Number(MaxInspectRows), Loc.Number(skipped.Count)), Ui.Small, "Texto2");
            note.Margin = new(0, 8, 0, 0);
            stack.Children.Add(note);
        }
        return stack;
    }

    void ToggleAll()
    {
        if (list is null) return;
        if (list.SelectedItems.Count == list.Items.Count) list.UnselectAll();
        else list.SelectAll();
    }

    void Switch(CleanupTab next)
    {
        if (activeTab == next) return;
        activeTab = next;
        Shell.Dispatcher.BeginInvoke(Swap);
    }

    bool Matches(object item)
    {
        if (item is not Row r) return false;
        if (activeTab == CleanupTab.Caches && categoryFilter is { } wanted && r.Tag is CachePreview cp && cp.Def.Category != wanted)
            return false;
        if (activeTab == CleanupTab.Versions && staleKindFilter is { } wantedKind && r.Tag is StaleFinding sf && sf.Kind != wantedKind)
            return false;
        return string.IsNullOrWhiteSpace(filter)
            || r.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || r.Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || r.Info.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
    }

    List<CachePreview> Chosen => list?.Selected<CachePreview>().ToList() ?? [];
    CachePreview? FocusedCache => (list?.SelectedItem as Row)?.Tag as CachePreview;
    List<StaleFinding> SelectedFindings => list?.Selected<StaleFinding>().ToList() ?? [];
    StaleFinding? FocusedFinding => (list?.SelectedItem as Row)?.Tag as StaleFinding;
    Batch? Batch => (list?.SelectedItem as Row)?.Tag as Batch;
    RegBackupRecord? SelectedReg => (list?.SelectedItem as Row)?.Tag as RegBackupRecord;

    bool ShouldSelectByDefault(CacheDef def) =>
        def.Risk == CleanupRisk.Safe ? !unchecked_.Contains(def.Id) : checkedReview_.Contains(def.Id);

    void Update()
    {
        if (activeTab == CleanupTab.Caches && move is not null)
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
        else if (activeTab == CleanupTab.Versions && verMove is not null)
        {
            var chosen = SelectedFindings;
            verMove.Content = Loc.T("cl.move", Loc.Bytes(chosen.Sum(f => f.Bytes)));
            AutomationProperties.SetName(verMove, (string)verMove.Content);
            verMove.Offer(chosen.Count > 0 && !Shell.Busy);
            verDetails?.Offer((FocusedFinding is not null || chosen.Count == 1) && !Shell.Busy);
            if (verToggle is not null && list is not null)
            {
                var label = Loc.T(list.Items.Count > 0 && chosen.Count == list.Items.Count ? "sel.none" : "sel.all");
                verToggle.Content = label;
                AutomationProperties.SetName(verToggle, label);
            }
        }
        else if (activeTab == CleanupTab.Quarantine && restore is not null)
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

    string BuildStaleSummary(IReadOnlyList<StaleFinding> items)
    {
        var dupProj = items.Count(f => f.Kind == StaleFindingKind.DuplicateProject);
        var dupInst = items.Count(f => f.Kind == StaleFindingKind.DuplicateInstaller);
        var total = items.Sum(f => f.Bytes);
        return Loc.T("cl.ver.summary", Loc.Number(items.Count), Loc.Number(dupProj), Loc.Number(dupInst), Loc.Bytes(total));
    }

    List<Button> QuickStaleTargets()
    {
        var btns = new List<Button>
        {
            Ui.Button("cl.ver.pick", Loc.T("or.choose"), () => { _ = PickStaleFolderAsync(); }, "Primario"),
        };
        if (Data.Sandbox is not null) return btns;

        var candidates = new List<(string Id, string Label, string Path)>();
        string[] devKeywords = ["projetos", "projects", "repos", "workspace", "code", "dev"];
        try
        {
            var idx = 0;
            foreach (var d in DriveInfo.GetDrives().Where(x => x.IsReady && x.DriveType == DriveType.Fixed))
            {
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(d.RootDirectory.FullName))
                    {
                        var name = Path.GetFileName(dir);
                        if (string.IsNullOrEmpty(name) || name[0] is '.' or '$') continue;
                        if (devKeywords.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase)))
                        {
                            candidates.Add(($"cl.ver.q.dev{idx++}", name, dir));
                            if (candidates.Count >= 2) break;
                        }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (candidates.Count >= 2) break;
            }
        }
        catch (IOException) { }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        candidates.Add(("cl.ver.q.repos", "Repos", Path.Combine(profile, @"source\repos")));
        candidates.Add(("cl.ver.q.downloads", Loc.T("pick.q.downloads"), Path.Combine(profile, "Downloads")));
        candidates.Add(("cl.ver.q.documents", Loc.T("pick.q.documents"), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, lbl, p) in candidates)
        {
            if (btns.Count >= 4) break;
            if (string.IsNullOrWhiteSpace(p) || !Directory.Exists(p)) continue;
            var norm = PathUtil.Normalize(p);
            if (!seen.Add(norm)) continue;
            btns.Add(Ui.Button(id, Loc.T("cl.ver.scanbtn", lbl), () => { _ = ScanStaleFolderAsync(norm); }));
        }
        return btns;
    }

    string DescribeStaleReason(StaleFinding f)
    {
        if (f.NewerSiblingName is not null && f.NewerSiblingUtc is { } nUtc)
            return Loc.T("cl.ver.kept", f.NewerSiblingName, Loc.Date(nUtc));
        var days = Math.Max(0, (int)(DateTime.UtcNow - f.ModifiedUtc).TotalDays);
        var parent = staleRoot is not null ? Path.GetRelativePath(staleRoot, Path.GetDirectoryName(f.Path) ?? staleRoot) : Path.GetDirectoryName(f.Path) ?? "";
        if (parent == ".") parent = Path.GetFileName(staleRoot ?? "");
        return days > 0 ? Loc.T("cl.ver.olddays", Loc.Number(days), parent) : parent;
    }

    static string StaleKindColor(StaleFindingKind kind) => kind switch
    {
        StaleFindingKind.DuplicateProject => "RecPartial",
        StaleFindingKind.DuplicateInstaller => "RecGood",
        StaleFindingKind.StaleBuildArtifact => "RecGood",
        _ => "Texto2",
    };

    internal async Task InspectStaleFocusedAsync(StaleFinding? explicitItem = null)
    {
        var f = explicitItem ?? FocusedFinding ?? SelectedFindings.FirstOrDefault();
        if (f is null) return;
        await Shell.InfoWide(() => f.Name, () => BuildStaleComparison(f));
    }

    UIElement BuildStaleComparison(StaleFinding f)
    {
        var stack = new StackPanel();
        var badge = Ui.Wrap(Loc.T("cl.ver.k." + f.Kind) + " · " + Loc.Bytes(f.Bytes) + (f.IsDirectory ? $" ({Loc.Number(f.Files)})" : ""), Ui.Small, StaleKindColor(f.Kind));
        badge.FontWeight = FontWeights.SemiBold;
        badge.Margin = new(0, 0, 0, 10);
        stack.Children.Add(badge);

        var oldCard = new Border
        {
            Background = Ui.Brush("Fundo"),
            BorderBrush = Ui.Brush("Borda"),
            BorderThickness = new(1),
            CornerRadius = new(10),
            Padding = new(12),
            Margin = new(0, 0, 0, 10),
        };
        var oldStack = new StackPanel();
        var oldHead = Ui.Wrap(Loc.T("cl.ver.det.old", Loc.Date(f.ModifiedUtc)), Ui.Small, "Texto");
        oldHead.FontWeight = FontWeights.SemiBold;
        oldHead.Margin = new(0, 0, 0, 4);
        oldStack.Children.Add(oldHead);
        var oldPath = Ui.Wrap(f.Path, Ui.Small, "Texto2");
        oldPath.FontFamily = Ui.Mono;
        oldStack.Children.Add(oldPath);
        oldCard.Child = oldStack;
        stack.Children.Add(oldCard);

        if (f.NewerSiblingPath is not null && f.NewerSiblingName is not null)
        {
            var newCard = new Border
            {
                Background = Ui.Brush("Fundo"),
                BorderBrush = Ui.Brush("RecGood"),
                BorderThickness = new(1),
                CornerRadius = new(10),
                Padding = new(12),
                Margin = new(0, 0, 0, 10),
            };
            var newStack = new StackPanel();
            var dt = f.NewerSiblingUtc is { } u ? Loc.Date(u) : "";
            var newHead = Ui.Wrap(Loc.T("cl.ver.det.kept", f.NewerSiblingName, dt), Ui.Small, "RecGood");
            newHead.FontWeight = FontWeights.SemiBold;
            newHead.Margin = new(0, 0, 0, 4);
            newStack.Children.Add(newHead);
            var newPath = Ui.Wrap(f.NewerSiblingPath, Ui.Small, "Texto2");
            newPath.FontFamily = Ui.Mono;
            newStack.Children.Add(newPath);
            newCard.Child = newStack;
            stack.Children.Add(newCard);
        }

        var actions = new WrapPanel { Margin = new(0, 4, -8, 0) };
        actions.Children.Add(Ui.Button("cl.ver.det.copy", Loc.T("copy.path"), () => Ui.TryCopyText(f.Path)));
        if (Data.Sandbox is null && (Directory.Exists(f.Path) || File.Exists(f.Path)))
            actions.Children.Add(Ui.Button("cl.ver.det.open", Loc.T("ctx.explorer"), () => Ui.ExploreSelect(Data, f.Path, f.IsDirectory)));
        if (Data.Sandbox is null && f.NewerSiblingPath is not null && (Directory.Exists(f.NewerSiblingPath) || File.Exists(f.NewerSiblingPath)))
            actions.Children.Add(Ui.Button("cl.ver.det.openkept", Loc.T("cl.ver.openkept"), () => Ui.ExploreSelect(Data, f.NewerSiblingPath, f.IsDirectory)));
        stack.Children.Add(actions);
        return stack;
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
        if (activeTab == CleanupTab.Caches)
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
                body = Ui.Empty(Loc.T("cl.empty"), SkippedButton() is { } seeSkipped ? [Analyze("Primario"), seeSkipped] : [Analyze("Primario")]);
            }
        }
        else if (activeTab == CleanupTab.Versions)
        {
            if (staleRoot is null)
            {
                list = null;
                body = Ui.Empty(Loc.T("cl.ver.empty"), QuickStaleTargets().ToArray());
            }
            else if (staleFindings is not { Count: > 0 })
            {
                list = null;
                body = Ui.Empty(Loc.T("cl.ver.none", staleRoot), Ui.Button("cl.ver.pick2", Loc.T("or.choose"), () => { _ = PickStaleFolderAsync(); }, "Primario"));
            }
            else
            {
                list = Ui.List(Loc.T("cl.versions"), staleFindings.Select(f => new Row
                {
                    Title = f.Name,
                    Icon = f.IsDirectory ? FileIcons.Folder(wideSlot: true) : FileIcons.ForFile(f.Name),
                    IconWidth = FileIcons.BadgeWidth,
                    Detail = DescribeStaleReason(f),
                    Info = Loc.T("cl.ver.k." + f.Kind),
                    InfoForeground = Ui.Brush(StaleKindColor(f.Kind)),
                    InfoWeight = FontWeights.SemiBold,
                    SortInfo = (long)f.Kind,
                    Extra = Loc.Date(f.ModifiedUtc),
                    Value = Loc.Bytes(f.Bytes),
                    SortExtra = f.ModifiedUtc.Ticks,
                    SortValue = f.Bytes,
                    Tag = f,
                }).ToList(), new Cols("col.name", detail: ("cl.ver.col.reason", 0), info: ("col.type", 168), extra: ("col.modified", 156), value: ("col.size", 112), checks: true));

                var vlist = list;
                vlist.MouseDoubleClick += (_, e) =>
                {
                    if (e.ChangedButton == MouseButton.Left && vlist.SelectedItem is Row { Tag: StaleFinding sf })
                        _ = InspectStaleFocusedAsync(sf);
                };
                Ui.AttachContextMenu(vlist, row =>
                {
                    if (row?.Tag is not StaleFinding sf || Shell.Busy) return null;
                    var menu = new ContextMenu();
                    menu.Items.Add(Ui.MenuAction(Loc.T("cl.ver.compare"), () => { _ = InspectStaleFocusedAsync(sf); }));
                    menu.Items.Add(Ui.MenuAction(Loc.T("ctx.explorer"), () => Ui.ExploreSelect(Data, sf.Path, sf.IsDirectory), enabled: Data.Sandbox is null));
                    if (sf.NewerSiblingPath is not null)
                        menu.Items.Add(Ui.MenuAction(Loc.T("cl.ver.openkept"), () => Ui.ExploreSelect(Data, sf.NewerSiblingPath, sf.IsDirectory), enabled: Data.Sandbox is null));
                    menu.Items.Add(Ui.MenuAction(Loc.T("copy.path"), () => Ui.TryCopyText(sf.Path)));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(Ui.MenuAction(Loc.T("cl.ver.quarantine.one"), () => { _ = QuarantineFindingsAsync([sf]); }));
                    menu.Items.Add(Ui.MenuAction(Loc.T("ctx.delete"), () => { _ = RecycleFindingAsync(sf); }, danger: true));
                    return menu;
                });

                var sum = Ui.MonoLine($"{BuildStaleSummary(staleFindings)} · {staleRoot}", Ui.Small, "Texto2", FontWeights.Medium);
                sum.Margin = new(0, 0, 0, 8);
                body = Ui.Fill(sum.Dock(Dock.Top), list);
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
            if (list is null) body = Ui.Empty(Loc.T("cl.noquarantine"), Ui.Button("cl.see", Loc.T("cl.see"), () => Switch(CleanupTab.Caches), "Primario"));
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
                var sum = Ui.MonoLine(Loc.T("cl.qsummary", Loc.Bytes(quarantineBytes), Loc.Number(qRows.Count)), Ui.Small, "Texto2", FontWeights.Medium);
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
        if (activeTab == CleanupTab.Quarantine && list is not null) list.SelectedIndex = 0;
        Update();
        return body;
    }

    async Task QuarantineFindingsAsync(IReadOnlyList<StaleFinding> selected)
    {
        if (selected.Count == 0) return;
        var totalBytes = selected.Sum(f => f.Bytes);
        var disk = await DiskNote(selected.Select(f => new FileEntry(f.Path, f.Bytes, f.ModifiedUtc)).ToList());
        if (!await Shell.Confirm(
            () => Loc.T("cl.ver.q.title", Loc.Number(selected.Count)),
            () => Ui.Wrap(Loc.T("cl.ver.q.body", Loc.Number(selected.Count), Loc.Bytes(totalBytes)) + disk()),
            "cl.confirm.go")) return;

        var files = await Task.Run(() =>
        {
            var collected = new List<FileEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in selected)
            {
                if (f.IsDirectory && Directory.Exists(f.Path))
                {
                    foreach (var entry in Meter.Files(f.Path))
                        if (seen.Add(entry.Path)) collected.Add(entry);
                }
                else if (!f.IsDirectory && File.Exists(f.Path))
                {
                    var fi = new FileInfo(f.Path);
                    if (seen.Add(fi.FullName)) collected.Add(new FileEntry(fi.FullName, fi.Length, fi.LastWriteTimeUtc));
                }
            }
            return collected;
        });

        if (files.Count == 0)
        {
            Notice = new(() => Loc.T("cl.empty"));
            Render();
            return;
        }

        await Operate(files.Count, async (p, ct) =>
        {
            var res = await new Batches(Data.Env).QuarantineAsync(files, p, ct);
            foreach (var f in selected.Where(x => x.IsDirectory))
                TryRemoveEmptyTree(f.Path);
            return res;
        }, Summary);

        await Refresh();
        if (staleRoot is not null) await ScanStaleFolderAsync(staleRoot);
    }

    async Task RecycleFindingAsync(StaleFinding sf)
    {
        if (!await Shell.Confirm(() => Loc.T("ctx.delete.title", sf.Name), () => Ui.Wrap(Loc.T("ctx.delete.body", sf.Name)), "ctx.delete.go", danger: true)) return;
        var res = await Data.RecycleItem(sf.Path, CancellationToken.None);
        Notice = res.Ok
            ? new(() => Loc.T("ctx.deleted", sf.Name))
            : new(() => Loc.T("fop.err." + res.Error), Failed: true);
        if (staleRoot is not null) await ScanStaleFolderAsync(staleRoot);
        else Render();
    }

    static void TryRemoveEmptyTree(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (var sub in Directory.GetDirectories(root))
                TryRemoveEmptyTree(sub);
            if (!Directory.EnumerateFileSystemEntries(root).Any())
                Directory.Delete(root, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    async Task Quarantine(IReadOnlyList<CachePreview> selected)
    {
        var files = selected.SelectMany(p => p.Files).ToList();
        if (files.Count == 0) return;
        var bytes = Meter.Total(files);
        var disk = await DiskNote(files);
        if (!await Shell.Confirm(() => Loc.T("cl.confirm.title"), () => Ui.Wrap(Loc.T("cl.confirm.body", Loc.Number(files.Count), Loc.Bytes(bytes)) + disk()), "cl.confirm.go")) return;
        await Operate(files.Count, (p, ct) => Core.Caches.QuarantineAsync(Data.Env, selected, p, ct), Summary);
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
