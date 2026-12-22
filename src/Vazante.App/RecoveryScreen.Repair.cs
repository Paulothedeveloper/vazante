using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Vazante.Core;

namespace Vazante.App;

internal sealed partial class RecoveryScreen
{
    bool repairMode;
    internal IReadOnlyList<FileDiagnosis>? repairItems;
    string? repairReferencePath;
    bool repairOnlyBad;
    string repairSearch = "";
    ListBox? repairList;
    TextBlock? repairSummary;
    Button? repairRunBtn, repairRefBtn;
    ContentControl? repairAsideHost;
    FileDiagnosis? inspectedRepair;

    internal void SetRepairMode(bool on)
    {
        if (repairMode == on) return;
        repairMode = on;
        Notice = null;
        Swap();
    }

    IEnumerable<UIElement> RepairTabs()
    {
        if (repairItems is not { Count: > 0 }) yield break;
        yield return Ui.Tab("rc.rep.f.all", Loc.T("filter.all"), "rcrep", !repairOnlyBad, () => { repairOnlyBad = false; ApplyRepairFilter(); }, "Modo");
        yield return Ui.Tab("rc.rep.f.bad", Loc.T("rc.rep.onlybad"), "rcrep", repairOnlyBad, () => { repairOnlyBad = true; ApplyRepairFilter(); }, "Modo");
    }

    static readonly HashSet<string> RepairSupportedExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mov", ".m4v", ".3gp", ".jpg", ".jpeg", ".png", ".wav", ".pdf" };
    static readonly HashSet<string> RefVideoExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mov", ".m4v", ".3gp" };

    IEnumerable<UIElement> RepairToolbar()
    {
        if (repairItems is not { Count: > 0 }) yield break;
        yield return Ui.Button("rc.rep.folder", Loc.T("rc.rep.folder"), () => { _ = PickRepairFolderAsync(); }, enabled: !Shell.Busy);
        yield return Ui.Button("rc.rep.pick", Loc.T("rc.rep.pick"), () => { _ = PickRepairFileAsync(); }, enabled: !Shell.Busy);
        yield return repairRefBtn = BuildRepairRefMenu();
        var box = Ui.Search(Loc.T("rc.search"), repairSearch, text => { repairSearch = text; ApplyRepairFilter(); });
        box.Width = 200;
        yield return box;
        yield return repairRunBtn = Ui.Button("rc.rep.run", Loc.T("rc.rep.run", Loc.Number(0)), () => { _ = RunRepairSelectedAsync(); }, "Primario");
        repairRunBtn.Offer(false);
    }

    Button BuildRepairRefMenu()
    {
        var menu = new ContextMenu();
        var autoItem = new MenuItem { Header = Loc.T("rc.rep.ref.clear") };
        autoItem.Click += (_, _) =>
        {
            repairReferencePath = null;
            UpdateRepairRefButton();
            RefreshRepairInspector(inspectedRepair);
        };
        var pickItem = new MenuItem { Header = Loc.T("rc.rep.ref.pick") };
        pickItem.Click += (_, _) => { _ = PickReferenceVideoAsync(); };
        menu.Items.Add(autoItem);
        menu.Items.Add(pickItem);

        Button? btn = null;
        btn = Ui.Button("rc.rep.ref", RepairRefLabel(), () =>
        {
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        }, enabled: !Shell.Busy);
        btn.ContextMenu = menu;
        return btn;
    }

    string RepairRefLabel()
    {
        if (string.IsNullOrWhiteSpace(repairReferencePath))
            return Loc.T("rc.rep.ref", Loc.T("rc.rep.ref.auto"));
        var name = Path.GetFileName(repairReferencePath);
        if (name.Length > 24) name = name[..21] + "...";
        return Loc.T("rc.rep.ref", name);
    }

    void UpdateRepairRefButton()
    {
        if (repairRefBtn is null) return;
        var lbl = RepairRefLabel();
        repairRefBtn.Content = lbl;
        AutomationProperties.SetName(repairRefBtn, lbl);
    }

    async Task PickReferenceVideoAsync()
    {
        if (await Shell.PickFile(Loc.T("rc.rep.ref.pick"), RefVideoExts) is not { } picked) return;
        repairReferencePath = picked;
        UpdateRepairRefButton();
        RefreshRepairInspector(inspectedRepair);
    }

    internal async Task OpenFolderInRepairAsync(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        found = null;
        repairMode = true;
        repairSearch = "";
        repairOnlyBad = false;
        repairReferencePath = null;
        Notice = null;
        inspectedRepair = null;
        await Load(ct => Task.Run(() => CorruptedMediaRepairer.ScanFolder(folder, ct), ct), foundList =>
        {
            repairItems = foundList;
            if (foundList.Count == 0) Notice = new(() => Loc.T("rc.rep.none"));
        }, abandon: false);
    }

    async Task PickRepairFolderAsync()
    {
        if (await Shell.PickFolder() is not { } folder) return;
        Notice = null;
        inspectedRepair = null;
        await Load(ct => Task.Run(() => CorruptedMediaRepairer.ScanFolder(folder, ct), ct), foundList =>
        {
            repairItems = foundList;
            if (foundList.Count == 0) Notice = new(() => Loc.T("rc.rep.none"));
        }, abandon: false);
    }

    async Task PickRepairFileAsync()
    {
        if (await Shell.PickFile(Loc.T("rc.rep.pick"), RepairSupportedExts) is not { } picked) return;
        Notice = null;
        inspectedRepair = null;
        await Load(ct => Task.Run(() => (IReadOnlyList<FileDiagnosis>)[CorruptedMediaRepairer.Diagnose(picked)], ct), res =>
        {
            repairItems = res;
        }, abandon: false);
    }

    UIElement RepairBody()
    {
        repairList = null;
        repairSummary = null;
        if (repairItems is not { Count: > 0 })
        {
            var stack = new StackPanel { MaxWidth = 600, HorizontalAlignment = HorizontalAlignment.Left };
            var intro = Ui.Wrap(Loc.T("rc.rep.intro"), color: "Texto2");
            intro.Margin = new(0, 0, 0, 18);
            stack.Children.Add(intro);

            var row = new WrapPanel();
            var primary = Ui.Button("rc.rep.folder.cta", Loc.T("rc.rep.folder"), () => { _ = PickRepairFolderAsync(); }, "Primario", !Shell.Busy);
            primary.Margin = new(0, 0, 10, 8);
            var pick = Ui.Button("rc.rep.pick.cta", Loc.T("rc.rep.pick"), () => { _ = PickRepairFileAsync(); }, enabled: !Shell.Busy);
            pick.Margin = new(0, 0, 0, 8);
            row.Children.Add(primary);
            row.Children.Add(pick);
            stack.Children.Add(row);
            return stack;
        }

        var (badgeW, badgeH) = Ui.IconDimensions(iconSize, true);
        repairList = Ui.List(Loc.T("rc.sec.repair"), repairItems.Select(d =>
        {
            var (statusText, statusColor) = DescribeRepairKind(d);
            return new Row
            {
                Title = Path.GetFileName(d.Path),
                Icon = FileIcons.ForFile(d.Path),
                IconWidth = badgeW,
                IconHeight = badgeH,
                Detail = Path.GetDirectoryName(d.Path) ?? "",
                Info = statusText,
                InfoForeground = Ui.Brush(statusColor),
                InfoWeight = FontWeights.SemiBold,
                Extra = d.Format,
                Value = Loc.Bytes(d.FileSize),
                SortInfo = (long)d.Kind,
                SortValue = d.FileSize,
                Tag = d,
            };
        }).ToList(), new Cols("col.name", detail: ("col.folder", 0), info: ("col.state", 180), extra: ("col.type", 96), value: ("col.size", 104), checks: true));

        repairList.Items.Filter = MatchesRepair;
        var cur = repairList;
        cur.SelectionChanged += (_, _) =>
        {
            var selected = cur.Selected<FileDiagnosis>().ToList();
            var single = selected.Count == 1 ? selected[0] : null;
            RefreshRepairInspector(single);
            var actionable = selected.Count(d => d.Repairable || (d.Kind == CorruptionKind.Healthy && d.Format == "MP4/MOV"));
            if (repairRunBtn is not null)
            {
                repairRunBtn.Content = Loc.T("rc.rep.run", Loc.Number(actionable));
                AutomationProperties.SetName(repairRunBtn, (string)repairRunBtn.Content);
                repairRunBtn.Offer(actionable > 0 && !Shell.Busy);
            }
        };
        cur.KeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A)
            {
                cur.SelectAll();
                e.Handled = true;
            }
        };
        Ui.AttachContextMenu(cur, BuildRepairContextMenu);

        repairSummary = Ui.MonoLine("", Ui.Small, "Texto2", FontWeights.Medium);
        repairSummary.Margin = new(0, 0, 0, 8);
        UpdateRepairSummary();

        return Ui.Fill(repairSummary.Dock(Dock.Top), cur);
    }

    UIElement? RepairAside()
    {
        repairAsideHost = null;
        if (repairItems is not { Count: > 0 }) return null;
        var w = Shell.ActualWidth > 0 ? Shell.ActualWidth : Shell.Width;
        if (w < 1160) return null;

        repairAsideHost = new ContentControl
        {
            Focusable = false,
            Margin = new(0, 10, 24, 16),
            Content = BuildRepairInspectorCard(inspectedRepair),
        };
        return repairAsideHost;
    }

    void RefreshRepairInspector(FileDiagnosis? single)
    {
        inspectedRepair = single;
        if (repairAsideHost is not null)
            repairAsideHost.Content = BuildRepairInspectorCard(single);
    }

    Border BuildRepairInspectorCard(FileDiagnosis? diag)
    {
        var body = new StackPanel();
        if (diag is null)
        {
            body.Children.Add(Ui.Wrap(Loc.T("rc.insp.empty"), Ui.Small, "Texto2"));
        }
        else
        {
            var title = Ui.Wrap(Path.GetFileName(diag.Path), Ui.Lead);
            title.FontWeight = FontWeights.SemiBold;
            title.Margin = new(0, 0, 0, 6);
            body.Children.Add(title);

            var (stText, stColor) = DescribeRepairKind(diag);
            var badge = Ui.MonoLine($"{stText} · {Loc.Bytes(diag.FileSize)}", Ui.Small, stColor, FontWeights.SemiBold);
            badge.Margin = new(0, 0, 0, 10);
            body.Children.Add(badge);

            var detail = Ui.Wrap(diag.Detail, Ui.Small, "Texto2");
            detail.Margin = new(0, 0, 0, 8);
            body.Children.Add(detail);

            if (diag.NeedsReference)
            {
                var refName = !string.IsNullOrWhiteSpace(repairReferencePath)
                    ? Path.GetFileName(repairReferencePath)
                    : Loc.T("rc.rep.ref.auto");
                var refLine = Ui.Wrap(Loc.T("rc.rep.insp.ref", refName), Ui.Small, "Texto2");
                refLine.Margin = new(0, 0, 0, 12);
                body.Children.Add(refLine);
            }

            if (diag.Repairable)
            {
                var b = Ui.Button("rc.rep.run1", Loc.T("rc.rep.run1"), () => { _ = RunRepairSelectedAsync(diag, onlyFallback: true); }, enabled: !Shell.Busy);
                b.HorizontalAlignment = HorizontalAlignment.Stretch;
                b.Margin = new(0);
                body.Children.Add(b);
            }
            else if (diag.Kind == CorruptionKind.Healthy && diag.Format == "MP4/MOV")
            {
                var bForce = Ui.Button("rc.rep.force1", Loc.T("rc.rep.force"), () => { _ = RunRepairSelectedAsync(diag, forceRebuild: true, onlyFallback: true); }, enabled: !Shell.Busy);
                bForce.HorizontalAlignment = HorizontalAlignment.Stretch;
                bForce.Margin = new(0, 0, 0, 8);
                body.Children.Add(bForce);

                var bRef = Ui.Button("rc.rep.useref", Loc.T("rc.rep.ref.use"), () =>
                {
                    repairReferencePath = diag.Path;
                    UpdateRepairRefButton();
                    RefreshRepairInspector(diag);
                });
                bRef.HorizontalAlignment = HorizontalAlignment.Stretch;
                bRef.Margin = new(0);
                body.Children.Add(bRef);
            }
        }
        return new Border
        {
            Background = Ui.Brush("Painel"),
            BorderBrush = Ui.Brush("Borda"),
            BorderThickness = new(1),
            CornerRadius = new(14),
            Padding = new(16),
            VerticalAlignment = VerticalAlignment.Top,
            SnapsToDevicePixels = true,
            Child = body,
        };
    }

    static bool IsRepairActionable(FileDiagnosis d) =>
        d.Repairable || (d.Kind == CorruptionKind.Healthy && d.Format == "MP4/MOV");

    internal ContextMenu BuildRepairContextMenu(Row? row)
    {
        var menu = new ContextMenu();
        var selected = repairList?.Selected<FileDiagnosis>().ToList() ?? [];
        var single = selected.Count == 1 ? selected[0] : row?.Tag as FileDiagnosis;
        var actionable = selected.Where(IsRepairActionable).ToList();
        if (actionable.Count == 0 && single is not null && IsRepairActionable(single)) actionable.Add(single);

        if (actionable.Count > 0)
            menu.Items.Add(Ui.MenuAction(Loc.T("rc.rep.run", Loc.Number(actionable.Count)), () => { _ = RunRepairSelectedAsync(single); }, !Shell.Busy));
        if (single is { Kind: CorruptionKind.Healthy, Format: "MP4/MOV" })
        {
            menu.Items.Add(Ui.MenuAction(Loc.T("rc.rep.force"), () => { _ = RunRepairSelectedAsync(single, forceRebuild: true, onlyFallback: true); }, !Shell.Busy));
            menu.Items.Add(Ui.MenuAction(Loc.T("rc.rep.ref.use"), () =>
            {
                repairReferencePath = single.Path;
                UpdateRepairRefButton();
                RefreshRepairInspector(single);
            }));
        }
        if (single is not null && Path.GetDirectoryName(single.Path) is { } dir && Directory.Exists(dir))
            menu.Items.Add(Ui.MenuAction(Loc.T("rc.rep.openfolder"), () => OpenFolderSafe(dir)));
        return menu;
    }

    bool MatchesRepair(object item)
    {
        if (item is not Row { Tag: FileDiagnosis d } row) return false;
        if (repairOnlyBad && d.Kind == CorruptionKind.Healthy) return false;
        return string.IsNullOrWhiteSpace(repairSearch)
            || row.Title.Contains(repairSearch, StringComparison.CurrentCultureIgnoreCase)
            || row.Detail.Contains(repairSearch, StringComparison.CurrentCultureIgnoreCase)
            || d.Detail.Contains(repairSearch, StringComparison.CurrentCultureIgnoreCase);
    }

    void ApplyRepairFilter()
    {
        if (repairList is not null) repairList.Items.Filter = MatchesRepair;
        UpdateRepairSummary();
    }

    void UpdateRepairSummary()
    {
        if (repairSummary is null || repairList is null) return;
        var vis = repairList.Items.Cast<Row>().Select(r => (FileDiagnosis)r.Tag!).ToList();
        var rep = vis.Count(d => d.Repairable);
        var ok = vis.Count(d => d.Kind == CorruptionKind.Healthy);
        var bytes = vis.Sum(d => d.FileSize);
        var txt = Loc.T("rc.rep.summary", Loc.Number(vis.Count), Loc.Number(rep), Loc.Number(ok), Loc.Bytes(bytes));
        repairSummary.Text = txt;
        repairSummary.ToolTip = txt;
    }

    static (string Text, string Color) DescribeRepairKind(FileDiagnosis d) => d.Kind switch
    {
        CorruptionKind.Healthy => (Loc.T("rc.rep.ok"), "RecGood"),
        CorruptionKind.MissingMoov => (Loc.T("rc.rep.missingmoov"), "RecPartial"),
        CorruptionKind.TruncatedContainer => (Loc.T("rc.rep.trunc"), "RecPartial"),
        CorruptionKind.MissingFooter => (Loc.T("rc.rep.footer"), "RecPartial"),
        CorruptionKind.BrokenHeader => (Loc.T("rc.rep.header"), "RecPartial"),
        _ => (Loc.T("rc.rep.unrec"), "RecBad"),
    };

    sealed record RepairBatchProgress(int Index, int Total, RepairProgress File);
    sealed record RepairBatchOutcome(IReadOnlyList<RepairResult> Results, bool Cancelled);

    static (string Text, double? Ratio) FormatRepairProgress(RepairBatchProgress bp, TimeSpan liveElapsed)
    {
        var p = bp.File;
        var elapsed = liveElapsed > p.Elapsed ? liveElapsed : p.Elapsed;
        double phaseRaw = p.TotalBytes > 0 ? Math.Clamp((double)p.BytesProcessed / p.TotalBytes, 0, 1) : 0;
        // Progresso estritamente monotonico por arquivo (Analise 0..30%, Gravacao 30..99%, Concluido 100%) e global no lote
        double fileRatio = p.Phase.StartsWith("Conclu", StringComparison.OrdinalIgnoreCase)
            ? 1.0
            : p.Phase.StartsWith("Gravando", StringComparison.OrdinalIgnoreCase)
                ? 0.30 + phaseRaw * 0.70
                : phaseRaw * 0.30;
        double globalRatio = bp.Total > 0 ? Math.Clamp((bp.Index - 1 + fileRatio) / bp.Total, 0, 1) : fileRatio;
        var pctStr = (globalRatio * 100.0).ToString("F2", System.Globalization.CultureInfo.CurrentCulture);
        var name = p.FileName.Length > 40 ? p.FileName[..37] + "..." : p.FileName;
        var line1 = Loc.T("rc.rep.prog1", Loc.Number(bp.Index), Loc.Number(bp.Total), name, pctStr);

        var speed = Loc.Bytes((long)Math.Max(0, p.BytesPerSecond)) + "/s";
        var timing = p.EstimatedRemaining is { } eta
            ? Loc.T("rc.live.time.eta", FormatDuration(elapsed), FormatDuration(eta))
            : Loc.T("rc.live.time", FormatDuration(elapsed));
        var framesInfo = p.VideoFramesFound > 0 ? $"{p.Phase} ({Loc.Number(p.VideoFramesFound)})" : p.Phase;
        var line2 = Loc.T("rc.rep.prog2", framesInfo, Loc.Bytes(p.BytesProcessed), Loc.Bytes(Math.Max(p.TotalBytes, p.BytesProcessed)), $"{speed} · {timing}");
        return (line1 + "\n" + line2, globalRatio);
    }

    async Task RunRepairSelectedAsync(FileDiagnosis? fallback = null, bool forceRebuild = false, bool onlyFallback = false)
    {
        var targets = new List<FileDiagnosis>();
        if (onlyFallback)
        {
            if (fallback is not null && IsRepairActionable(fallback)) targets.Add(fallback);
        }
        else
        {
            var selected = repairList?.Selected<FileDiagnosis>().ToList() ?? [];
            targets.AddRange(selected.Where(IsRepairActionable));
            if (targets.Count == 0 && fallback is not null && IsRepairActionable(fallback))
                targets.Add(fallback);
        }
        if (targets.Count == 0) return;

        var refPath = repairReferencePath;
        var initFile = new RepairProgress(Path.GetFileName(targets[0].Path), "...", 0, targets[0].FileSize, 0, 0, 0, TimeSpan.Zero, null);
        var init = new RepairBatchProgress(1, targets.Count, initFile);

        await OperateRich<RepairBatchOutcome, RepairBatchProgress>(
            targets.Count,
            () => FormatRepairProgress(init, TimeSpan.Zero).Text,
            async (countProg, detailProg, ct) =>
            {
                var results = new List<RepairResult>(targets.Count);
                for (var i = 0; i < targets.Count; i++)
                {
                    if (ct.IsCancellationRequested) break;
                    var item = targets[i];
                    var idx = i + 1;
                    var subProg = new Progress<RepairProgress>(fp => detailProg.Report(new(idx, targets.Count, fp)));
                    var forceThis = forceRebuild || item.Kind == CorruptionKind.Healthy;
                    var res = await CorruptedMediaRepairer.RepairFileAsync(item.Path, refPath, outputDirectory: null, subProg, ct, forceRebuild: forceThis);
                    if (!res.Success && !string.Equals(res.Error, "cancelado", StringComparison.OrdinalIgnoreCase))
                        Data.Env.Diag.Write("warn", "reparo", $"{res.Format}: {res.Error ?? res.Summary}");
                    results.Add(res);
                    countProg.Report(results.Count);
                    if (ct.IsCancellationRequested) break;
                }
                return new RepairBatchOutcome(results, ct.IsCancellationRequested);
            },
            FormatRepairProgress,
            outcome =>
            {
                var results = outcome.Results;
                var okList = results.Where(r => r.Success).ToList();
                var failCount = results.Count(r => !r.Success && !string.Equals(r.Error, "cancelado", StringComparison.OrdinalIgnoreCase));
                var firstOutDir = okList.Select(r => Path.GetDirectoryName(r.OutputPath)).FirstOrDefault(d => !string.IsNullOrEmpty(d));
                var extra = okList.Count == 1 ? okList[0].Summary : (firstOutDir ?? "");
                if (outcome.Cancelled && okList.Count == 0 && failCount == 0)
                    return new Notice(() => Loc.T("cancelled"));
                return new Notice(
                    () => (outcome.Cancelled ? Loc.T("cancelled") + " " : "") + Loc.T("rc.rep.done", Loc.Number(okList.Count), Loc.Number(failCount), extra),
                    Details: () => results.Select(r => new Row
                    {
                        Title = Path.GetFileName(r.OutputPath ?? r.SourcePath),
                        Extra = r.Success ? r.Summary : (r.Error ?? r.Summary),
                    }).ToList(),
                    Failed: !outcome.Cancelled && okList.Count == 0,
                    ActionLabel: firstOutDir is not null ? () => Loc.T("rc.rep.openfolder") : null,
                    Action: firstOutDir is not null ? () => OpenFolderSafe(firstOutDir) : null,
                    ActionId: "rc.rep.open");
            });
    }

    static void OpenFolderSafe(string dir)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true }); }
        catch (Exception) { }
    }
}
