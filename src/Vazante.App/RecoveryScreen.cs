using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

internal sealed class RecoveryScreen(Shell shell) : Screen(shell)
{
    public override string Id => "recovery";

    RecoverySession? session;
    internal IReadOnlyList<DeletedFile>? found;
    IReadOnlyList<Disk> volumes = [];
    bool volumesRead;
    string filter = "";
    Recoverability? stateFilter;

    public override void Shown()
    {
        if (Shell.Mode == StartMode.Recovery && !volumesRead && !Loading) _ = ReadVolumes();
    }

    Task ReadVolumes() => Load(ct => Task.Run(Data.Disks, ct), disks =>
    {
        volumesRead = true;
        volumes = disks.Where(d => d.Format == "NTFS").ToList();
    });

    ListBox? list;
    Button? toggle, recover;

    Button[] Volumes(string? style = null) => volumes
        .Select(disk => Ui.Button("scan." + disk.Root, Loc.T("rc.scan", disk.Root), () => { _ = Scan(disk.Root[0]); }, style, !Shell.Busy)).ToArray();

    protected override IEnumerable<UIElement> Tabs()
    {
        if (Shell.Mode != StartMode.Recovery || found is not { Count: > 0 }) yield break;
        yield return Ui.Tab("rc.f.all", Loc.T("filter.all"), "rcf", stateFilter is null, () => SetState(null), "Modo");
        yield return Ui.Tab("rc.f.good", Loc.T("rc.good"), "rcf", stateFilter == Recoverability.Good, () => SetState(Recoverability.Good), "Modo");
        yield return Ui.Tab("rc.f.partial", Loc.T("rc.partialstate"), "rcf", stateFilter == Recoverability.Partial, () => SetState(Recoverability.Partial), "Modo");
        yield return Ui.Tab("rc.f.lost", Loc.T("rc.lost"), "rcf", stateFilter == Recoverability.Lost, () => SetState(Recoverability.Lost), "Modo");
    }

    void SetState(Recoverability? next)
    {
        if (stateFilter == next) return;
        stateFilter = next;
        if (list is not null) list.Items.Filter = Matches;
    }

    protected override IEnumerable<UIElement> Toolbar()
    {
        // Antes da primeira varredura os botoes ficam no proprio estado vazio.
        if (Shell.Mode != StartMode.Recovery || found is null) yield break;
        foreach (var button in Volumes()) yield return button;
        if (found.Count == 0) yield break;
        yield return Ui.Search(Loc.T("rc.search"), filter, text =>
        {
            filter = text;
            if (list is not null) list.Items.Filter = Matches;
        });
        yield return toggle = Ui.Button("rc.toggle", Loc.T("sel.all"), ToggleAll);
        yield return recover = Ui.Button("rc.recover", Loc.T("rc.recover", Loc.Number(0)), () => { _ = Recover(); }, "Primario");
        recover.Offer(false);
    }

    void ToggleAll()
    {
        if (list is null) return;
        if (list.SelectedItems.Count == list.Items.Count) list.UnselectAll();
        else list.SelectAll();
    }

    bool Matches(object item)
    {
        if (item is not Row { Tag: DeletedFile f } row) return false;
        if (stateFilter is { } st && f.State != st) return false;
        return string.IsNullOrWhiteSpace(filter)
            || row.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || row.Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
    }

    protected override UIElement Body()
    {
        list = null;
        if (Shell.Mode != StartMode.Recovery) return Closed();
        if (found is null)
            return volumesRead && volumes.Count == 0
                ? Ui.Empty(Loc.T("rc.nontfs"), Ui.Button("refresh", Loc.T("refresh"), () => { _ = ReadVolumes(); }, "Primario"))
                : Ui.Empty(Loc.T("rc.choose"), Volumes(volumes.Count == 1 ? "Primario" : null)); // entre unidades iguais, nenhuma e a principal
        if (found.Count == 0) return Ui.Empty(Loc.T("rc.none"));
        list = Ui.List(Loc.T("nav.recovery"), found.Select(f => new Row
        {
            Title = f.Name,
            Detail = f.Folder,
            Info = State(f.State),
            InfoForeground = Ui.Brush(f.State switch { Recoverability.Good => "RecGood", Recoverability.Partial => "RecPartial", _ => "RecBad" }),
            InfoWeight = FontWeights.SemiBold,
            Value = Loc.Bytes(f.Size),
            SortInfo = (long)f.State,
            SortValue = f.Size,
            Tag = f,
        }).ToList(), new Cols("col.name", detail: ("col.folder", 0), info: ("col.state", 144), value: ("col.size", 120), checks: true));
        list.Items.Filter = Matches;
        var current = list;
        current.SelectionChanged += (_, _) =>
        {
            recover!.Content = Loc.T("rc.recover", Loc.Number(current.SelectedItems.Count));
            System.Windows.Automation.AutomationProperties.SetName(recover, (string)recover.Content);
            recover.Offer(current.SelectedItems.Count > 0 && !Shell.Busy);
            if (toggle is not null)
            {
                var label = Loc.T(current.Items.Count > 0 && current.SelectedItems.Count == current.Items.Count ? "sel.none" : "sel.all");
                toggle.Content = label;
                System.Windows.Automation.AutomationProperties.SetName(toggle, label);
            }
        };
        return current;
    }

    static string State(Recoverability state) => Loc.T(state switch
    {
        Recoverability.Good => "rc.good",
        Recoverability.Partial => "rc.partialstate",
        _ => "rc.lost",
    });

    /// <summary>Fora da instancia elevada: so o pedido de elevacao (ou o aviso, sem relancar).</summary>
    UIElement Closed()
    {
        var stack = new StackPanel { MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
        var text = Ui.Wrap(Loc.T(Shell.Mode switch
        {
            StartMode.ElevationFailed => "rc.failed",
            StartMode.ElevatedWarning => "rc.warning",
            _ => "rc.intro",
        }));
        text.Margin = new(0, 0, 0, 16);
        stack.Children.Add(text);
        if (Shell.Mode == StartMode.Normal)
        {
            var button = Ui.Button("rc.elevate", Loc.T("rc.elevate"), () => { _ = Elevate(); }, "Primario", Data.Sandbox is null);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            stack.Children.Add(button);
        }
        return stack;
    }

    /// <summary>Confirmacao antes do UAC. A instalacao e por usuario: avisa quando a pasta pode ser alterada sem admin.</summary>
    internal Task<bool> ConfirmElevation(string appFolder)
    {
        var writable = Startup.IsWritable(appFolder);
        return Shell.Confirm(() => Loc.T("rc.elevate.title"),
            () => Ui.Wrap(Loc.T("rc.intro") + (writable ? "\n\n" + Loc.T("rc.writable") : "")), "rc.elevate");
    }

    async Task Elevate()
    {
        if (Data.Sandbox is not null || Startup.ElevationRequest(Environment.ProcessPath!, Shell.Args) is not { } request) return;
        if (!await ConfirmElevation(AppContext.BaseDirectory)) return;
        try
        {
            using var process = Process.Start(request);
            Notice = null;
        }
        catch (Win32Exception) { Notice = new(() => Loc.T("rc.denied"), Failed: true); }
        Render();
    }

    async Task Scan(char letter)
    {
        if (!await Shell.Confirm(() => Loc.T("rc.trim.title", letter + ":"), () => Ui.Wrap(Loc.T("rc.trim.body")), "rc.trim.go")) return;
        Notice = null;
        found = null;
        session?.Dispose();
        session = null;
        await Load(ct =>
        {
            session ??= Data.OpenRecovery(letter);
            var progress = new Progress<long>(n => SetProgress(() => Loc.T("rc.reading", Loc.Number(n))));
            return session.ScanAsync(progress, ct);
        }, r => found = r, abandon: false);
    }

    async Task Recover()
    {
        var chosen = list?.Selected<DeletedFile>().ToList() ?? [];
        if (chosen.Count == 0 || session is not { } open || await Shell.PickFolder() is not { } destination) return;
        // Recusado ou com erro: continua na lista.
        if (open.Refuse(destination) is { } refused)
        {
            Notice = new(() => Loc.T("rc.refused", Loc.Reason(refused)), Failed: true);
            Render();
            return;
        }
        await Operate(chosen.Count, (p, ct) => open.RecoverAsync(chosen, destination, p, ct), Report);
    }

    internal static Notice Report(RecoverResult r)
    {
        // Sem pasta, o destino foi recusado. Com pasta, o que ja foi gravado tem de aparecer.
        if (r.Folder is null && r.Error is { } refused) return new(() => Loc.T("rc.refused", Loc.Reason(refused)), Failed: true);
        var written = r.Files.Count(f => f.Path is not null);
        var partial = r.Files.Count(f => f.Path is not null && f.Outcome == Recoverability.Partial);
        var lost = r.Files.Count - written;
        return new(() => (r.Cancelled ? Loc.T("cancelled") + " " : r.Error is { } error ? Loc.T("rc.stopped", Loc.Reason(error)) + " " : "")
                + Loc.T("rc.result", Loc.Number(written), Loc.Number(partial), Loc.Number(lost), r.Folder ?? "-"),
            () => r.Files.Where(f => f.Outcome != Recoverability.Good)
                .Select(f => new Row { Title = f.Source.Name, Extra = f.Reason is { } reason ? Loc.Reason(reason) : State(f.Outcome) }).ToList(),
            r.Error is not null);
    }

    public override void Dispose()
    {
        session?.Dispose();
        session = null;
        base.Dispose();
    }
}
