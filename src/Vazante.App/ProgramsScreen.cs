using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

internal sealed class ProgramsScreen(Shell shell) : Screen(shell)
{
    public override string Id => "programs";

    IReadOnlyList<InstalledProgram>? programs;
    string filter = "";
    InstalledProgram? waiting;
    CancellationTokenSource? stop;

    public override void Shown()
    {
        if (programs is null && !Loading) _ = Refresh();
    }

    Task Refresh() => Load(_ => Data.Programs(), p => programs = p);

    ListBox? list;
    Button? uninstall;

    Button Again(string? style = null) => Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); }, style);

    protected override IEnumerable<UIElement> Toolbar()
    {
        if (programs is not { Count: > 0 }) yield break;
        yield return Ui.Search(Loc.T("pg.search"), filter, text =>
        {
            filter = text;
            if (list is not null) list.Items.Filter = Matches;
        });
        yield return Again();
        yield return uninstall = Ui.Button("pg.uninstall", Loc.T("pg.uninstall"), () => { _ = Uninstall(); }, "Primario");
        uninstall.Offer(false);
        if (waiting is not null) yield return Ui.Button("pg.stop", Loc.T("pg.stop"), () => stop?.Cancel());
    }

    bool Matches(object row) => ((Row)row).Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase);

    InstalledProgram? Chosen => (list?.SelectedItem as Row)?.Tag as InstalledProgram;

    protected override UIElement Body()
    {
        list = null;
        if (programs is null || programs.Count == 0) return Ui.Empty(Loc.T("pg.empty"), Again("Primario"));
        list = Ui.List(Loc.T("nav.programs"), programs.Select(p => new Row
        {
            Title = p.Name,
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
        // No modo de teste nao se desinstala nada.
        list.SelectionChanged += (_, _) => uninstall!.Offer(
            Data.Sandbox is null && waiting is null && !Shell.Busy && !string.IsNullOrWhiteSpace(Chosen?.UninstallString));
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
        try
        {
            var result = await new Uninstaller(Data.Env, KnownLocations.StartProcess).RunAsync(program, stop.Token);
            if (result.Outcome == UninstallOutcome.Finished)
            {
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
    }

    public override void Dispose()
    {
        stop?.Cancel();
        stop?.Dispose();
        stop = null;
        base.Dispose();
    }
}
