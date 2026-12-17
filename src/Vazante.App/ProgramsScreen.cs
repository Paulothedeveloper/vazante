using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Vazante.Core;

namespace Vazante.App;

/// <summary>
/// Programas instalados com icones nativos escalaveis (Lista/Medio/Grande), barra de caminho com copiar/abrir,
/// modal de detalhes, filtros por aba/texto e desinstalacao profunda estilo Geek Uninstaller.
/// </summary>
internal sealed class ProgramsScreen(Shell shell) : Screen(shell)
{
    const long LargeBytes = 100L << 20;
    public override string Id => "programs";

    IReadOnlyList<InstalledProgram>? programs;
    string filter = "";
    string mode = "all";
    IconViewSize iconSize = IconViewSize.Compact;
    bool prefsLoaded;
    InstalledProgram? waiting;
    CancellationTokenSource? stop;

    internal void ApplySavedPrefs()
    {
        iconSize = Settings.LoadPrefs(Data.Env).DefaultIconSize;
        prefsLoaded = true;
        if (Shell.Current == this && !Loading) Render();
    }

    public override void Shown()
    {
        if (!prefsLoaded)
        {
            iconSize = Settings.LoadPrefs(Data.Env).DefaultIconSize;
            prefsLoaded = true;
        }
        if (programs is null && !Loading) _ = Refresh();
    }

    Task Refresh() => Load(_ => Data.Programs(), p => programs = p);

    ListBox? list;
    Button? uninstall, deep, forceBtn, detailsBtn, copyBtn, openBtn;
    TextBlock? pathText;

    Button Again(string? style = null) => Ui.Button("refresh", Loc.T("refresh"), () => { _ = Refresh(); }, style);

    protected override IEnumerable<UIElement> Tabs()
    {
        if (programs is not { Count: > 0 }) yield break;
        yield return Ui.Tab("pg.f.all", Loc.T("filter.all"), "pgf", mode == "all", () => SetMode("all"), "Modo");
        yield return Ui.Tab("pg.f.uninst", Loc.T("pg.f.uninst"), "pgf", mode == "uninst", () => SetMode("uninst"), "Modo");
        yield return Ui.Tab("pg.f.large", Loc.T("pg.f.large"), "pgf", mode == "large", () => SetMode("large"), "Modo");
        var sizeBtn = Ui.BuildViewSizeMenu("pg.viewsize", iconSize, SetIconSize);
        sizeBtn.Margin = new(12, 0, 8, 8);
        yield return sizeBtn;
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

    internal void SetIconSize(IconViewSize next)
    {
        if (iconSize == next) return;
        iconSize = next;
        Render();
    }

    protected override IEnumerable<UIElement> Toolbar()
    {
        if (programs is not { Count: > 0 }) yield break;
        var box = Ui.Search(Loc.T("pg.search"), filter, text =>
        {
            filter = text;
            if (list is not null)
            {
                list.Items.Filter = Matches;
                UpdateActions();
            }
        });
        box.Width = 210;
        yield return box;
        yield return Again();
        yield return detailsBtn = Ui.Button("pg.details", Loc.T("pg.details"), () => { _ = ShowDetails(); });
        detailsBtn.Offer(false);
        yield return uninstall = Ui.Button("pg.uninstall", Loc.T("pg.uninstall"), () => { _ = Uninstall(); }, "Primario");
        uninstall.Offer(false);
        yield return deep = Ui.Button("pg.deep", Loc.T("pg.deep"), () => { _ = DeepScanAndClean(Chosen); });
        deep.Offer(false);
        yield return forceBtn = Ui.Button("pg.force", Loc.T("pg.force"), () => { _ = DeepScanAndClean(Chosen, forceRemoval: true); }, "Perigo");
        forceBtn.Offer(false);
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

    /// <summary>Resolve a pasta real de instalacao (InstallLocation ou pasta do executavel de desinstalacao/icone).</summary>
    internal static string? ResolveFolder(InstalledProgram p)
    {
        if (!string.IsNullOrWhiteSpace(p.InstallLocation))
        {
            var loc = p.InstallLocation.Trim().Trim('"');
            if (loc.Length >= 3) return loc;
        }
        if (!string.IsNullOrWhiteSpace(p.UninstallString)
            && Programs.Split(p.UninstallString, File.Exists) is { } cmd
            && !Path.GetFileName(cmd.Exe).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
        {
            var dir = Path.GetDirectoryName(cmd.Exe);
            if (!string.IsNullOrWhiteSpace(dir)) return dir;
        }
        if (!string.IsNullOrWhiteSpace(p.DisplayIcon))
        {
            var raw = p.DisplayIcon.Trim().Trim('"');
            var comma = raw.LastIndexOf(',');
            if (comma > 2) raw = raw[..comma].Trim().Trim('"');
            var dir = Path.GetDirectoryName(raw);
            if (!string.IsNullOrWhiteSpace(dir) && dir.Length >= 3) return dir;
        }
        return null;
    }

    void UpdateActions()
    {
        var chosen = Chosen;
        var hasUninstaller = chosen is not null && !string.IsNullOrWhiteSpace(chosen.UninstallString);
        var canUninstall = Data.Sandbox is null && waiting is null && !Shell.Busy && hasUninstaller;
        var canDeep = chosen is not null && waiting is null && !Shell.Busy;
        var folder = chosen is null ? null : ResolveFolder(chosen);

        detailsBtn?.Offer(chosen is not null && !Shell.Busy);
        uninstall?.Offer(canUninstall);
        if (deep is not null)
        {
            deep.Offer(canDeep);
            deep.Style = canDeep && !canUninstall ? Ui.Style("Primario") : (Style)Application.Current.Resources[typeof(Button)];
        }
        forceBtn?.Offer(canDeep && Data.Sandbox is null);
        copyBtn?.Offer(chosen is not null && (folder is not null || !string.IsNullOrWhiteSpace(chosen.RegistryKey)) && !Shell.Busy);
        openBtn?.Offer(folder is not null && Data.Sandbox is null && !Shell.Busy && Directory.Exists(folder));
        if (pathText is not null)
        {
            var shown = chosen is null ? Loc.T("pg.path.none")
                : folder ?? Loc.T("pg.path.unknown");
            pathText.Text = shown;
            pathText.ToolTip = shown;
            pathText.Foreground = Ui.Brush(folder is not null ? "Texto" : "Texto2");
        }
    }

    void CopyPath(string? specific = null)
    {
        var text = specific ?? (Chosen is { } p ? (ResolveFolder(p) ?? p.RegistryKey) : null);
        if (string.IsNullOrWhiteSpace(text)) return;
        if (Ui.TryCopyText(text))
        {
            Notice = new(() => Loc.T("copy.done", text));
            Render();
        }
    }

    void OpenFolder()
    {
        if (Chosen is not { } p || ResolveFolder(p) is not { } folder) return;
        Ui.Explore(Data, folder);
    }

    internal async Task ShowDetails()
    {
        if (Chosen is not { } p) return;
        await Shell.Info(() => p.Name, () => BuildDetails(p));
    }

    UIElement BuildDetails(InstalledProgram p)
    {
        var stack = new StackPanel();
        var folder = ResolveFolder(p);

        var head = new DockPanel { Margin = new(0, 0, 0, 12) };
        var ico = new Image
        {
            Source = ProgramIcons.For(p, Data.Sandbox is null),
            Width = 48,
            Height = 48,
            Margin = new(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapScalingMode(ico, BitmapScalingMode.HighQuality);
        head.Children.Add(ico.Dock(Dock.Left));

        var headText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrWhiteSpace(p.Publisher))
        {
            var pub = Ui.Wrap(Loc.T("pg.det.pub", p.Publisher), Ui.Small, "Texto");
            pub.FontWeight = FontWeights.SemiBold;
            pub.Margin = new(0, 0, 0, 4);
            headText.Children.Add(pub);
        }
        var ver = string.IsNullOrWhiteSpace(p.Version) ? "-" : p.Version;
        var sz = p.Bytes is { } b ? Loc.Bytes(b) : "-";
        var meta = Ui.Wrap(Loc.T("pg.det.ver", ver, sz), Ui.Small, "Texto2");
        meta.FontFamily = Ui.Mono;
        headText.Children.Add(meta);
        head.Children.Add(headText);
        stack.Children.Add(head);

        var installLine = Ui.Wrap(Loc.T("pg.det.install", folder ?? Loc.T("pg.path.unknown")), Ui.Small, "Texto");
        installLine.FontFamily = Ui.Mono;
        installLine.Margin = new(0, 0, 0, 8);
        stack.Children.Add(installLine);

        if (folder is not null)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 10) };
            var cp = Ui.Button("pg.det.copy", Loc.T("copy.path"), () => Ui.TryCopyText(folder));
            actions.Children.Add(cp);
            if (Data.Sandbox is null && Directory.Exists(folder))
                actions.Children.Add(Ui.Button("pg.det.open", Loc.T("pg.open"), () => Ui.Explore(Data, folder)));
            stack.Children.Add(actions);
        }

        if (!string.IsNullOrWhiteSpace(p.UninstallString))
        {
            var cmdLine = Ui.Wrap(Loc.T("pg.det.cmd", p.UninstallString), Ui.Small, "Texto2");
            cmdLine.FontFamily = Ui.Mono;
            cmdLine.Margin = new(0, 0, 0, 8);
            stack.Children.Add(cmdLine);
        }

        if (!string.IsNullOrWhiteSpace(p.RegistryKey))
        {
            var regLine = Ui.Wrap(Loc.T("pg.det.reg", p.RegistryKey), Ui.Small, "Texto2");
            regLine.FontFamily = Ui.Mono;
            stack.Children.Add(regLine);
        }
        return stack;
    }

    UIElement PathBar()
    {
        var bar = new DockPanel { Margin = new(0, 0, 0, 8) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 0, 0) };
        copyBtn = Ui.Button("pg.copy", Loc.T("copy.path"), () => CopyPath(), enabled: false);
        copyBtn.MinHeight = 36;
        copyBtn.Margin = new(0, 0, 6, 0);
        openBtn = Ui.Button("pg.open", Loc.T("pg.open"), OpenFolder, enabled: false);
        openBtn.MinHeight = 36;
        openBtn.Margin = new(0);
        right.Children.Add(copyBtn);
        right.Children.Add(openBtn);
        bar.Children.Add(right.Dock(Dock.Right));

        pathText = Ui.MonoLine(Loc.T("pg.path.none"), Ui.Small, "Texto2", FontWeights.Medium);
        pathText.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(new Border
        {
            Background = Ui.Brush("Painel"),
            BorderBrush = Ui.Brush("Borda"),
            BorderThickness = new(1),
            CornerRadius = new(10),
            Padding = new(12, 4, 12, 4),
            MinHeight = 38,
            VerticalAlignment = VerticalAlignment.Center,
            Child = pathText,
        });
        return bar;
    }

    protected override UIElement Body()
    {
        list = null;
        pathText = null;
        copyBtn = null;
        openBtn = null;
        if (programs is null || programs.Count == 0) return Ui.Empty(Loc.T("pg.empty"), Again("Primario"));
        var allowDisk = Data.Sandbox is null;
        var (iw, ih) = Ui.IconDimensions(iconSize, wideBadge: false, squareApp: true);
        list = Ui.List(Loc.T("nav.programs"), programs.Select(p => new Row
        {
            Title = p.Name,
            Icon = ProgramIcons.For(p, allowDisk),
            IconWidth = iw,
            IconHeight = ih,
            Detail = string.IsNullOrWhiteSpace(p.UninstallString)
                ? string.Join(", ", new[] { Loc.T("pg.none"), p.Publisher }.Where(t => !string.IsNullOrWhiteSpace(t)))
                : p.Publisher ?? "",
            Info = p.Version ?? "",
            InfoFont = Ui.Mono,
            Value = p.Bytes is { } b ? Loc.Bytes(b) : "",
            SortValue = p.Bytes ?? -1,
            Tag = p,
        }).ToList(), new Cols("col.name", detail: ("col.publisher", 0), info: ("col.version", 144), value: ("col.size", 112)));
        Ui.ApplyIconView(list, iconSize);
        list.Items.Filter = Matches;
        list.SelectionChanged += (_, _) => UpdateActions();
        list.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left && Chosen is not null) _ = ShowDetails(); };
        list.KeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C) { CopyPath(); e.Handled = true; }
        };
        Ui.AttachContextMenu(list, BuildContextMenu);
        var bar = PathBar();
        UpdateActions();
        return Ui.Fill(bar.Dock(Dock.Top), list);
    }

    ContextMenu? BuildContextMenu(Row? row)
    {
        if (row?.Tag is not InstalledProgram p || Shell.Busy || waiting is not null) return null;
        var folder = ResolveFolder(p);
        var hasUninst = Data.Sandbox is null && !string.IsNullOrWhiteSpace(p.UninstallString);
        var menu = new ContextMenu();
        menu.Items.Add(Ui.MenuAction(Loc.T("pg.details"), () => { _ = ShowDetails(); }));
        menu.Items.Add(Ui.MenuAction(Loc.T("pg.open"), () => Ui.Explore(Data, folder), enabled: folder is not null && Data.Sandbox is null && Directory.Exists(folder)));
        menu.Items.Add(Ui.MenuAction(Loc.T("copy.path"), () => CopyPath(folder ?? p.RegistryKey), enabled: folder is not null || !string.IsNullOrWhiteSpace(p.RegistryKey)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.MenuAction(Loc.T("pg.uninstall"), () => { _ = Uninstall(); }, enabled: hasUninst));
        menu.Items.Add(Ui.MenuAction(Loc.T("pg.deep"), () => { _ = DeepScanAndClean(p); }));
        menu.Items.Add(Ui.MenuAction(Loc.T("pg.force"), () => { _ = DeepScanAndClean(p, forceRemoval: true); }, danger: true));
        return menu;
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
                UninstallOutcome.Failed => new(() => Loc.T("pg.failed.force", program.Name), Failed: true,
                    ActionLabel: () => Loc.T("pg.force"), Action: () => { _ = DeepScanAndClean(program, forceRemoval: true); }, ActionId: "pg.force.banner"),
                UninstallOutcome.NoUninstaller => new(() => Loc.T("pg.none.force", program.Name), Failed: true,
                    ActionLabel: () => Loc.T("pg.force"), Action: () => { _ = DeepScanAndClean(program, forceRemoval: true); }, ActionId: "pg.force.banner"),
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

    internal async Task DeepScanAndClean(InstalledProgram? program, bool silentIfNone = false, bool forceRemoval = false)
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
        var chosen = leftovers.Where(i => !i.IsWindowsProtected).ToList();
        var closeLocking = true;
        var totalBytes = leftovers.Sum(i => i.Bytes);
        var confirmed = await Shell.Confirm(
            () => Loc.T(forceRemoval ? "pg.force.title" : "pg.deep.title", program.Name),
            () => BuildLeftoverReview(leftovers, totalBytes, chosen, v => closeLocking = v, forceRemoval),
            forceRemoval ? "pg.force.go" : "pg.deep.go",
            danger: true);
        if (!confirmed || chosen.Count == 0) return;

        var needsAdmin = Data.Sandbox is null && chosen.Any(i => i.RequiresAdmin);
        if (needsAdmin)
        {
            await RunElevatedDeepClean(program, chosen, closeLocking);
            return;
        }

        await Operate(chosen.Count, (p, ct) => Data.CleanLeftovers(program, chosen, p, ct), r =>
            BuildDeepResultNotice(program, chosen, closeLocking, r));
        programs = await Data.Programs();
        if (Shell.Current == this) Render();
    }

    async Task RunElevatedDeepClean(InstalledProgram program, IReadOnlyList<LeftoverItem> chosen, bool closeLocking)
    {
        await Operate(chosen.Count, (_, ct) => Data.CleanLeftoversElevated(program, chosen, closeLocking, ct), r =>
            BuildDeepResultNotice(program, chosen, closeLocking, r, alreadyElevated: true));
        programs = await Data.Programs();
        if (Shell.Current == this) Render();
    }

    Notice BuildDeepResultNotice(InstalledProgram program, IReadOnlyList<LeftoverItem> chosen, bool closeLocking, DeepCleanResult r, bool alreadyElevated = false)
    {
        if (r.Skipped == 0 && r.Failed.Count == 0)
            return r.RegBackupId is not null
                ? new(() => Loc.T("pg.deep.done.reg", Loc.Number(r.Removed), Loc.Bytes(r.Bytes)))
                : new(() => Loc.T("pg.deep.done", program.Name, Loc.Number(r.Removed), Loc.Bytes(r.Bytes)));

        var hasAccessDenied = !alreadyElevated && Data.Sandbox is null
            && r.Failed.Any(f => string.Equals(f.Reason, "acesso negado", StringComparison.OrdinalIgnoreCase));
        var retryable = chosen.Where(i => !i.IsWindowsProtected).ToList();
        return new(
            () => Loc.T("pg.deep.partial", program.Name, Loc.Number(r.Removed), Loc.Bytes(r.Bytes), Loc.Number(r.Skipped)),
            () => r.Failed.Select(f => new Row { Title = f.Path, Extra = Loc.Reason(f.Reason) }).ToList(),
            Failed: r.Removed == 0,
            ActionLabel: hasAccessDenied && retryable.Count > 0 ? () => Loc.T("pg.deep.retryadmin") : null,
            Action: hasAccessDenied && retryable.Count > 0 ? () => { _ = RunElevatedDeepClean(program, retryable, closeLocking); } : null,
            ActionId: "pg.retryadmin");
    }

    static UIElement BuildLeftoverReview(IReadOnlyList<LeftoverItem> items, long totalBytes, List<LeftoverItem> chosen, Action<bool> onCloseLocking, bool forceRemoval = false)
    {
        var stack = new StackPanel();
        var intro = Ui.Wrap(Loc.T(forceRemoval ? "pg.force.body" : "pg.deep.body", Loc.Number(items.Count), Loc.Bytes(totalBytes)), Ui.Small, "Texto2");
        intro.Margin = new(0, 0, 0, 10);
        stack.Children.Add(intro);

        if (items.Any(i => i.IsWindowsProtected))
        {
            stack.Children.Add(new Border
            {
                Background = Ui.Brush("Fundo"),
                BorderBrush = Ui.Brush("RecPartial"),
                BorderThickness = new(1),
                CornerRadius = new(8),
                Padding = new(10),
                Margin = new(0, 0, 0, 10),
                Child = Ui.Wrap(Loc.T("pg.deep.winprot"), Ui.Small, "Texto"),
            });
        }
        else if (items.Any(i => i.RequiresAdmin))
        {
            stack.Children.Add(new Border
            {
                Background = Ui.Brush("Fundo"),
                BorderBrush = Ui.Brush("Ambar"),
                BorderThickness = new(1),
                CornerRadius = new(8),
                Padding = new(10),
                Margin = new(0, 0, 0, 10),
                Child = Ui.Wrap(Loc.T("pg.deep.adminhint"), Ui.Small, "Texto"),
            });
        }

        var rows = items.Select(i =>
        {
            var tags = new List<string> { Loc.T("pg.kind." + i.Kind) };
            if (i.IsWindowsProtected) tags.Add(Loc.T("pg.tag.winprot"));
            else if (i.RequiresAdmin) tags.Add(Loc.T("pg.tag.admin"));
            if (i.LockingProcesses is { Count: > 0 } procs) tags.Add(Loc.T("pg.tag.inuse", string.Join(", ", procs.Take(2))));
            return new Row
            {
                Title = i.ValueName is null ? i.Path : $"{i.Path}\\{i.ValueName}",
                Detail = string.Join(" · ", tags),
                Value = i.Bytes > 0 ? Loc.Bytes(i.Bytes) : "",
                Tag = i,
            };
        }).ToList();

        var picker = Ui.List(Loc.T("pg.deep"), rows, new Cols("col.folder", detail: ("col.state", 180), value: ("col.size", 96), checks: true));
        picker.Height = 200;
        foreach (var row in rows)
            if (row.Tag is LeftoverItem li && !li.IsWindowsProtected) picker.SelectedItems.Add(row);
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
        stack.Children.Add(well);

        var lockingAll = items.SelectMany(i => i.LockingProcesses ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (lockingAll.Count > 0)
        {
            var chk = new CheckBox
            {
                Content = Ui.Wrap(Loc.T("pg.deep.closelock", string.Join(", ", lockingAll.Take(3))), Ui.Small, "Texto"),
                IsChecked = true,
                Margin = new(0, 10, 0, 0),
            };
            chk.Checked += (_, _) => onCloseLocking(true);
            chk.Unchecked += (_, _) => onCloseLocking(false);
            stack.Children.Add(chk);
        }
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
