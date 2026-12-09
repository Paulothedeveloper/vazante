using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

/// <summary>
/// Programas instalados com icones nativos, filtros por aba/texto e desinstalacao profunda estilo Geek Uninstaller
/// (desinstalador oficial + varredura de sobras de pastas, atalhos e registro com revisao marcavel).
/// </summary>
internal sealed class ProgramsScreen(Shell shell) : Screen(shell)
{
    const long LargeBytes = 100L << 20;
    public override string Id => "programs";

    IReadOnlyList<InstalledProgram>? programs;
    string filter = "";
    string mode = "all";
    InstalledProgram? waiting;
    CancellationTokenSource? stop;

    public override void Shown()
    {
        if (programs is null && !Loading) _ = Refresh();
    }

    Task Refresh() => Load(_ => Data.Programs(), p => programs = p);

    ListBox? list;
    Button? uninstall, deep;

    Button Again(string? style = null) => Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); }, style);

    protected override IEnumerable<UIElement> Tabs()
    {
        if (programs is not { Count: > 0 }) yield break;
        yield return Ui.Tab("pg.f.all", Loc.T("filter.all"), "pgf", mode == "all", () => SetMode("all"), "Modo");
        yield return Ui.Tab("pg.f.uninst", Loc.T("pg.f.uninst"), "pgf", mode == "uninst", () => SetMode("uninst"), "Modo");
        yield return Ui.Tab("pg.f.large", Loc.T("pg.f.large"), "pgf", mode == "large", () => SetMode("large"), "Modo");
    }

    void SetMode(string next)
    {
        if (mode == next) return;
        mode = next;
        if (list is not null)
        {
            list.Items.Filter = Matches;
            UpdateActions();
        }
    }

    protected override IEnumerable<UIElement> Toolbar()
    {
        if (programs is not { Count: > 0 }) yield break;
        yield return Ui.Search(Loc.T("pg.search"), filter, text =>
        {
            filter = text;
            if (list is not null)
            {
                list.Items.Filter = Matches;
                UpdateActions();
            }
        });
        yield return Again();
        yield return uninstall = Ui.Button("pg.uninstall", Loc.T("pg.uninstall"), () => { _ = Uninstall(); }, "Primario");
        uninstall.Offer(false);
        yield return deep = Ui.Button("pg.deep", Loc.T("pg.deep"), () => { _ = DeepScanAndClean(Chosen); });
        deep.Offer(false);
        if (waiting is not null) yield return Ui.Button("pg.stop", Loc.T("pg.stop"), () => stop?.Cancel());
    }

    bool Matches(object item)
    {
        if (item is not Row { Tag: InstalledProgram p } row) return false;
        if (mode == "uninst" && string.IsNullOrWhiteSpace(p.UninstallString)) return false;
        if (mode == "large" && (p.Bytes ?? 0) < LargeBytes) return false;
        if (string.IsNullOrWhiteSpace(filter)) return true;
        return row.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || row.Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
    }

    InstalledProgram? Chosen => (list?.SelectedItem as Row)?.Tag as InstalledProgram;

    void UpdateActions()
    {
        var chosen = Chosen;
        var hasUninstaller = chosen is not null && !string.IsNullOrWhiteSpace(chosen.UninstallString);
        var canUninstall = Data.Sandbox is null && waiting is null && !Shell.Busy && hasUninstaller;
        var canDeep = chosen is not null && waiting is null && !Shell.Busy;
        uninstall?.Offer(canUninstall);
        if (deep is not null)
        {
            deep.Offer(canDeep);
            deep.Style = canDeep && !canUninstall ? Ui.Style("Primario") : (Style)Application.Current.Resources[typeof(Button)];
        }
    }

    protected override UIElement Body()
    {
        list = null;
        if (programs is null || programs.Count == 0) return Ui.Empty(Loc.T("pg.empty"), Again("Primario"));
        var allowDisk = Data.Sandbox is null;
        list = Ui.List(Loc.T("nav.programs"), programs.Select(p => new Row
        {
            Title = p.Name,
            Icon = ProgramIcons.For(p, allowDisk),
            Detail = string.IsNullOrWhiteSpace(p.UninstallString)
                ? string.Join(", ", new[] { Loc.T("pg.none"), p.Publisher }.Where(t => !string.IsNullOrWhiteSpace(t)))
                : p.Publisher ?? "",
            Info = p.Version ?? "",
            InfoFont = Ui.Mono,
            Value = p.Bytes is { } b ? Loc.Bytes(b) : "",
            SortValue = p.Bytes ?? -1,
            Tag = p,
        }).ToList(), new Cols("col.name", detail: ("col.publisher", 0), info: ("col.version", 144), value: ("col.size", 112)));
        list.Items.Filter = Matches;
        list.SelectionChanged += (_, _) => UpdateActions();
        UpdateActions();
        return list;
    }

    async Task Uninstall()
    {
        if (Data.Sandbox is not null || Chosen is not { } program) return;
        if (!await Shell.Confirm(() => Loc.T("pg.confirm.title"), () => Ui.Wrap(Loc.T("pg.confirm.body", program.Name)), "pg.confirm.go")) return;
        waiting = program;
        stop = new();
        Notice = new(() => Loc.T("pg.waiting", program.Name));
        Render();
        var finished = false;
        try
        {
            var result = await new Uninstaller(Data.Env, KnownLocations.StartProcess).RunAsync(program, stop.Token);
            if (result.Outcome == UninstallOutcome.Finished)
            {
                finished = true;
                programs = await Data.Programs();
                var still = programs.Any(p => p.RegistryKey == program.RegistryKey);
                Notice = new(() => Loc.T(still ? "pg.still" : "pg.removed", program.Name));
            }
            else Notice = result.Outcome switch
            {
                UninstallOutcome.Failed => new(() => Loc.T("pg.failed"), Failed: true),
                UninstallOutcome.NoUninstaller => new(() => Loc.T("pg.none"), Failed: true),
                _ => null,
            };
        }
        catch (BusyException) { Notice = new(() => Loc.T("busy"), Failed: true); }
        waiting = null;
        stop?.Dispose();
        stop = null;
        if (Shell.Current == this) Render();
        // Estilo Geek Uninstaller: apos o desinstalador oficial terminar, varre sobras automaticamente.
        if (finished && Shell.Current == this) await DeepScanAndClean(program, silentIfNone: true);
    }

    internal async Task DeepScanAndClean(InstalledProgram? program, bool silentIfNone = false)
    {
        if (program is null || Shell.Busy || waiting is not null) return;
        waiting = program;
        stop = new();
        Notice = new(() => Loc.T("pg.deep.scan", program.Name));
        Render();
        IReadOnlyList<LeftoverItem> leftovers = [];
        try
        {
            leftovers = await Data.ScanLeftovers(program, stop.Token);
        }
        catch (OperationCanceledException)
        {
            Notice = new(() => Loc.T("cancelled"));
            waiting = null;
            stop?.Dispose();
            stop = null;
            if (Shell.Current == this) Render();
            return;
        }
        catch (Exception e)
        {
            CrashLog.Write(Data.Env, e);
            Notice = new(() => Loc.T("error", Loc.Reason(Describe(e))), Failed: true);
            waiting = null;
            stop?.Dispose();
            stop = null;
            if (Shell.Current == this) Render();
            return;
        }
        waiting = null;
        stop?.Dispose();
        stop = null;

        if (leftovers.Count == 0)
        {
            if (!silentIfNone) Notice = new(() => Loc.T("pg.deep.none", program.Name));
            if (Shell.Current == this) Render();
            return;
        }

        if (Shell.Current == this) Render();
        var chosen = new List<LeftoverItem>(leftovers);
        var totalBytes = leftovers.Sum(i => i.Bytes);
        var confirmed = await Shell.Confirm(
            () => Loc.T("pg.deep.title", program.Name),
            () => BuildLeftoverReview(leftovers, totalBytes, chosen),
            "pg.deep.go",
            danger: true);
        if (!confirmed || chosen.Count == 0) return;

        await Operate(chosen.Count, (p, ct) => Data.CleanLeftovers(program, chosen, p, ct), r =>
        {
            if (r.Skipped == 0 && r.Failed.Count == 0)
                return r.RegBackupId is not null
                    ? new(() => Loc.T("pg.deep.done.reg", Loc.Number(r.Removed), Loc.Bytes(r.Bytes)))
                    : new(() => Loc.T("pg.deep.done", program.Name, Loc.Number(r.Removed), Loc.Bytes(r.Bytes)));
            return new(() => Loc.T("pg.deep.partial", program.Name, Loc.Number(r.Removed), Loc.Bytes(r.Bytes), Loc.Number(r.Skipped)),
                () => r.Failed.Select(f => new Row { Title = f.Path, Extra = Loc.Reason(f.Reason) }).ToList(), Failed: r.Removed == 0);
        });
        programs = await Data.Programs();
        if (Shell.Current == this) Render();
    }

    static UIElement BuildLeftoverReview(IReadOnlyList<LeftoverItem> items, long totalBytes, List<LeftoverItem> chosen)
    {
        var intro = Ui.Wrap(Loc.T("pg.deep.body", Loc.Number(items.Count), Loc.Bytes(totalBytes)), Ui.Small, "Texto2");
        intro.Margin = new(0, 0, 0, 12);
        var rows = items.Select(i => new Row
        {
            Title = i.ValueName is null ? i.Path : $"{i.Path}\\{i.ValueName}",
            Detail = Loc.T("pg.kind." + i.Kind),
            Value = i.Bytes > 0 ? Loc.Bytes(i.Bytes) : "",
            Tag = i,
        }).ToList();
        var picker = Ui.List(Loc.T("pg.deep"), rows, new Cols("col.folder", detail: ("col.state", 112), value: ("col.size", 96), checks: true));
        picker.Height = 200;
        picker.SelectAll();
        picker.SelectionChanged += (_, _) =>
        {
            chosen.Clear();
            chosen.AddRange(picker.Selected<LeftoverItem>());
        };
        var well = new Border
        {
            Background = Ui.Brush("Fundo"),
            BorderBrush = Ui.Brush("Borda"),
            BorderThickness = new(1),
            CornerRadius = new(8),
            Padding = new(4),
            Child = picker,
        };
        var stack = new StackPanel();
        stack.Children.Add(intro);
        stack.Children.Add(well);
        return stack;
    }

    public override void Dispose()
    {
        stop?.Cancel();
        stop?.Dispose();
        stop = null;
        base.Dispose();
    }
}
