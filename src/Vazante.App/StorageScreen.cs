using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Vazante.Core;

namespace Vazante.App;

internal sealed class StorageScreen(Shell shell) : Screen(shell)
{
    const int Depth = 4;
    public override string Id => "storage";

    static readonly (FileImportance? Value, string Key)[] SafetyOptions =
    [
        (null, "filter.all"),
        (FileImportance.SafeToClean, "st.imp.SafeToClean"),
        (FileImportance.ReviewPersonal, "st.imp.ReviewPersonal"),
        (FileImportance.AppOrProgram, "st.imp.AppOrProgram"),
        (FileImportance.CriticalSystem, "st.imp.CriticalSystem"),
    ];

    ScanResult? result;
    readonly Stack<DirNode> parents = new();
    DirNode? node;
    string view = "st.tree";
    string filter = "";
    FileImportance? safetyFilter;
    IReadOnlyList<string>? roots;
    IReadOnlyList<Disk> disks = [];

    public override void Shown()
    {
        if (roots is null) _ = LoadRoots();
    }

    async Task LoadRoots()
    {
        (roots, disks) = await Task.Run(() => (Data.Roots(), Data.Disks()));
        if (Shell.Current == this && !Loading) Render();
    }

    public Task Scan(string path) => Load(ct =>
    {
        var progress = new Progress<ScanProgress>(p => SetProgress(() => Loc.T("scanning", Loc.Number(p.Files), Loc.Bytes(p.Bytes))));
        return SystemInfo.ScanAsync(path, 500, Depth, progress, ct);
    }, Apply, abandon: false);

    /// <summary>Mostra uma analise pronta (a da Visao geral ou a pedida aqui).</summary>
    public void Show(ScanResult r)
    {
        Abandon();
        Apply(r);
        Redraw();
    }

    /// <summary>Bloco "Outros" do mapa abre a aba dos tipos; os demais voltam a uma das outras.</summary>
    public void Prefer(bool other)
    {
        if (other) view = "st.other";
        else if (view == "st.other") view = "st.tree";
        Redraw();
    }

    void Apply(ScanResult r)
    {
        result = r;
        node = r.Root;
        parents.Clear();
        Notice = r.Cancelled ? new(() => Loc.T("st.partial")) : null;
    }

    async Task Pick()
    {
        if (await Shell.PickFolder() is { } folder) await Scan(folder);
    }

    ListBox? list;
    Button? enter, up, open, quarantine, details, safetyBtn;

    // De onde: unidades e pasta na mesma linha.
    protected override IEnumerable<UIElement> Chooser()
    {
        foreach (var item in Drives()) yield return item;
        if (Listing) yield return Folder();
    }

    bool Listing => result is not null && node is not null && result.Root.Files > 0;

    protected override IEnumerable<UIElement> Escape() => Listing ? [] : [Folder()];

    IEnumerable<UIElement> Drives() => (roots ?? []).Select(root =>
    {
        var disk = disks.FirstOrDefault(d => d.Root == root);
        var shown = result is not null && PathUtil.Normalize(result.Root.Path).Equals(PathUtil.Normalize(root), StringComparison.OrdinalIgnoreCase);
        return Ui.DiskPill("scan." + root, disk is null ? Short(root) : Ui.DiskLabel(disk), disk, "stdisk", shown,
            () => Shell.Dispatcher.BeginInvoke(() => { _ = Scan(root); }));
    });

    // Abas de visualizacao (Pastas, Maiores arquivos, Outros por tipo) + filtro de importancia.
    protected override IEnumerable<UIElement> Tabs()
    {
        if (result is null) yield break;
        foreach (var id in new[] { "st.tree", "st.largest", "st.other" })
            yield return Ui.Tab(id, Loc.T(id), "st", view == id, () => Switch(id), "Modo");
        if (!Listing || Error is not null) yield break;
        yield return safetyBtn = BuildSafetyMenu();
    }

    // Busca, atualizar e acoes contextuais (incluindo "Posso apagar?") em faixa propria sem espremer as abas.
    protected override IEnumerable<UIElement> Toolbar()
    {
        if (result is null || !Listing || Error is not null) yield break;
        var box = Ui.Search(Loc.T("filter.list"), filter, text =>
        {
            filter = text;
            if (list is not null) list.Items.Filter = Matches;
        });
        box.Width = 200;
        yield return box;
        yield return Ui.Button("refresh", Loc.T("refresh"), () => { _ = Scan(result.Root.Path); });
        yield return details = Ui.Button("st.details", Loc.T("st.details"), () => { _ = ShowDetails(); });
        details.Offer(false);
        if (view == "st.other")
        {
            yield return open = Ui.Button("st.open", Loc.T("st.open"), Explore);
            open.Offer(false);
        }
        else if (view == "st.largest")
        {
            yield return open = Ui.Button("st.open", Loc.T("st.open"), Explore);
            open.Offer(false);
            yield return quarantine = Ui.Button("st.quarantine", Loc.T("st.quarantine"), () => { _ = QuarantineLargest(); });
            quarantine.Offer(false);
        }
        else
        {
            yield return up = Ui.Button("st.up", Loc.T("st.up"), () => { node = parents.Pop(); Render(); });
            up.Offer(parents.Count > 0);
            yield return enter = Ui.Button("st.enter", Loc.T("st.enter"), Enter);
            enter.Offer(false);
            yield return open = Ui.Button("st.open", Loc.T("st.open"), Explore);
            open.Offer(false);
        }
    }

    Button BuildSafetyMenu()
    {
        var menu = new ContextMenu();
        foreach (var (val, key) in SafetyOptions)
        {
            var item = new MenuItem { Header = Loc.T(key), Tag = val };
            item.Click += (_, _) => SetSafetyFilter(val);
            menu.Items.Add(item);
        }
        Button? btn = null;
        btn = Ui.Button("st.safety", SafetyButtonLabel(), () =>
        {
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        });
        btn.Margin = new(12, 0, 8, 8);
        btn.ContextMenu = menu;
        return btn;
    }

    string SafetyButtonLabel()
    {
        var key = SafetyOptions.FirstOrDefault(o => o.Value == safetyFilter).Key ?? "filter.all";
        return Loc.T("st.safety", Loc.T(key));
    }

    internal void SetSafetyFilter(FileImportance? next)
    {
        if (safetyFilter == next) return;
        safetyFilter = next;
        if (safetyBtn is not null)
        {
            var label = SafetyButtonLabel();
            safetyBtn.Content = label;
            AutomationProperties.SetName(safetyBtn, label);
        }
        if (list is not null) list.Items.Filter = Matches;
    }

    Button Folder(string? style = null) => Ui.Button("st.folder", Loc.T("st.folder"), () => { _ = Pick(); }, style);

    static string Short(string root) => root.Length <= 3 ? root : Path.GetFileName(PathUtil.Normalize(root));

    void Switch(string value)
    {
        view = value;
        Shell.Dispatcher.BeginInvoke(Swap);
    }

    bool AllowSandboxOverride => Data.Sandbox is not null;

    StorageAdvice? AdviceOf(object? tag) => tag switch
    {
        DirNode dir => StorageAdvisor.Evaluate(dir.Path, isDirectory: true, AllowSandboxOverride),
        FileEntry file => StorageAdvisor.Evaluate(file.Path, isDirectory: false, AllowSandboxOverride),
        TypeTotal type => StorageAdvisor.EvaluateType(type, AllowSandboxOverride),
        _ => null,
    };

    static string ImportanceLabel(FileImportance imp) => Loc.T("st.imp." + imp);

    static string ImportanceColor(FileImportance imp) => imp switch
    {
        FileImportance.CriticalSystem => "RecBad",
        FileImportance.AppOrProgram => "RecPartial",
        FileImportance.SafeToClean => "RecGood",
        _ => "Texto2",
    };

    bool Matches(object item)
    {
        if (item is not Row r) return false;
        if (safetyFilter is { } wanted)
        {
            var advice = AdviceOf(r.Tag);
            if (advice is null || advice.Importance != wanted) return false;
        }
        return string.IsNullOrWhiteSpace(filter)
            || r.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || r.Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || r.Info.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
    }

    void Explore()
    {
        if (list?.SelectedItem is Row { Tag: TypeTotal type }) Ui.Explore(Data, Path.GetDirectoryName(type.Largest));
        else if (list?.SelectedItem is Row { Tag: FileEntry file }) Ui.Explore(Data, Path.GetDirectoryName(file.Path));
        else if (list?.SelectedItem is Row { Tag: DirNode dir }) Ui.Explore(Data, dir.Path);
    }

    internal async Task ShowDetails()
    {
        if (list?.SelectedItem is not Row { Tag: { } tag } || AdviceOf(tag) is not { } advice) return;
        var (title, path, stats, isFolder) = tag switch
        {
            DirNode dir => (dir.Name, dir.Path, Loc.T("st.det.stats", Loc.Bytes(dir.Bytes), Loc.T("files", Loc.Number(dir.Files))), true),
            FileEntry file => (Path.GetFileName(file.Path), file.Path, Loc.T("st.det.stats", Loc.Bytes(file.Size), Loc.Date(file.ModifiedUtc)), false),
            TypeTotal type => (type.Extension switch { null => Loc.T("st.moretypes"), "" => Loc.T("st.noext"), var e => e },
                type.Largest, Loc.T("st.det.stats", Loc.Bytes(type.Bytes), Loc.T("files", Loc.Number(type.Files))), false),
            _ => ("", "", "", false),
        };
        if (string.IsNullOrEmpty(title)) return;
        await Shell.Info(() => title, () => BuildDetails(path, stats, advice, isFolder));
    }

    static UIElement BuildDetails(string path, string stats, StorageAdvice advice, bool isFolder)
    {
        var stack = new StackPanel();
        var color = ImportanceColor(advice.Importance);
        var verdictTitle = Ui.Wrap(Loc.T("st.verdict." + advice.Importance), Ui.Body, color == "Texto2" ? "Texto" : color);
        verdictTitle.FontWeight = FontWeights.SemiBold;
        verdictTitle.Margin = new(0, 0, 0, 6);
        var reasonText = Ui.Wrap(Loc.T("st.why." + advice.Reason), Ui.Small, "Texto");
        var verdictStack = new StackPanel();
        verdictStack.Children.Add(verdictTitle);
        verdictStack.Children.Add(reasonText);
        var badge = new Border
        {
            Background = Ui.Brush("Fundo"),
            BorderBrush = Ui.Brush(color == "Texto2" ? "BordaControle" : color),
            BorderThickness = new(1),
            CornerRadius = new(8),
            Padding = new(12),
            Margin = new(0, 0, 0, 12),
            Child = verdictStack,
        };
        stack.Children.Add(badge);

        if (!string.IsNullOrWhiteSpace(path))
        {
            var pathLine = Ui.Wrap(Loc.T("st.det.path", path), Ui.Small, "Texto2");
            pathLine.FontFamily = Ui.Mono;
            pathLine.Margin = new(0, 0, 0, 8);
            stack.Children.Add(pathLine);
        }

        var statsLine = Ui.Wrap(stats, Ui.Small, "Texto");
        statsLine.FontFamily = Ui.Mono;
        statsLine.Margin = new(0, 0, 0, 10);
        stack.Children.Add(statsLine);

        var nextKey = isFolder
            ? (advice.Importance == FileImportance.CriticalSystem ? "st.det.blocked" : "st.det.folderhint")
            : (advice.CanDirectQuarantine ? "st.det.canq" : "st.det.blocked");
        stack.Children.Add(Ui.Wrap(Loc.T(nextKey), Ui.Small, "Texto2"));
        return stack;
    }

    async Task QuarantineLargest()
    {
        if (list?.SelectedItem is not Row { Tag: FileEntry file } || result is null) return;
        var advice = StorageAdvisor.Evaluate(file.Path, isDirectory: false, AllowSandboxOverride);
        if (Data.Sandbox is null && (!advice.CanDirectQuarantine || KnownLocations.IsProtectedSystemPath(file.Path)))
        {
            Notice = new(() => Loc.T("error", Loc.Reason("pasta protegida")), Failed: true);
            Render();
            return;
        }
        var name = Path.GetFileName(file.Path);
        var note = Loc.T("st.quarantine.note", ImportanceLabel(advice.Importance), Loc.T("st.why." + advice.Reason));
        if (!await Shell.Confirm(() => Loc.T("st.quarantine.title", name),
            () => Ui.Wrap(Loc.T("st.quarantine.body", name, Loc.Bytes(file.Size)) + "\n\n" + note), "cl.confirm.go")) return;
        await Operate(1, (p, ct) => new Batches(Data.Env).QuarantineAsync([file], p, ct), Summary);
        await Scan(result.Root.Path);
    }

    void Enter()
    {
        if (list?.SelectedItem is not Row { Tag: DirNode child }) return;
        // O motor guarda so os primeiros niveis: abaixo deles, analisa a pasta de novo.
        if (child.Children.Count == 0 && parents.Count + 1 >= Depth) { _ = Scan(child.Path); return; }
        parents.Push(node!);
        node = child;
        Render();
        Shell.Focus("list");
    }

    protected override UIElement Body()
    {
        list = null;
        if (result is null || node is null) return Ui.Empty(Loc.T("st.empty"), Folder("Primario"));
        if (result.Root.Files == 0) return Ui.Empty(Loc.T("st.nothing"), Folder("Primario"));
        var where = Ui.MonoLine($"{node.Path}  ({Loc.Bytes(node.Bytes)}, {Loc.T("files", Loc.Number(node.Files))})", Ui.Small, "Texto2");
        where.Margin = new(0, 0, 0, 8);

        if (view == "st.other") return Types(where);

        if (view == "st.largest")
        {
            list = Ui.List(Loc.T("st.largest"), result.Largest.Select(f =>
            {
                var advice = StorageAdvisor.Evaluate(f.Path, isDirectory: false, AllowSandboxOverride);
                return new Row
                {
                    Title = Path.GetFileName(f.Path),
                    Icon = FileIcons.ForFile(f.Path),
                    IconWidth = FileIcons.BadgeWidth,
                    Detail = Path.GetRelativePath(result.Root.Path, Path.GetDirectoryName(f.Path) ?? f.Path),
                    Info = ImportanceLabel(advice.Importance),
                    InfoForeground = Ui.Brush(ImportanceColor(advice.Importance)),
                    InfoWeight = FontWeights.SemiBold,
                    SortInfo = (long)advice.Importance,
                    Extra = Loc.Date(f.ModifiedUtc),
                    Value = Loc.Bytes(f.Size),
                    SortExtra = f.ModifiedUtc.Ticks,
                    SortValue = f.Size,
                    Tag = f,
                };
            }).ToList(), new Cols("col.name", detail: ("col.folder", 0), info: ("col.safety", 148), extra: ("col.modified", 144), value: ("col.size", 112)));
            list.Items.Filter = Matches;
            var largestList = list;
            largestList.SelectionChanged += (_, _) =>
            {
                var file = (largestList.SelectedItem as Row)?.Tag as FileEntry?;
                details?.Offer(file is not null && !Shell.Busy);
                open?.Offer(file is not null && Data.Sandbox is null && !Shell.Busy);
                var canQ = file is { } fe && !Shell.Busy &&
                    (Data.Sandbox is not null || (StorageAdvisor.Evaluate(fe.Path, isDirectory: false).CanDirectQuarantine && !KnownLocations.IsProtectedSystemPath(fe.Path)));
                quarantine?.Offer(canQ);
            };
            largestList.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left && largestList.SelectedItem is Row { Tag: FileEntry }) _ = ShowDetails(); };
            return Ui.Fill(where.Dock(Dock.Top), list);
        }

        var rows = node.Children.Select(c =>
        {
            var advice = StorageAdvisor.Evaluate(c.Path, isDirectory: true, AllowSandboxOverride);
            return new Row
            {
                Title = c.Name,
                Icon = FileIcons.Folder(),
                IconWidth = FileIcons.FolderWidth,
                Detail = Loc.T("st.short." + advice.Reason),
                Info = ImportanceLabel(advice.Importance),
                InfoForeground = Ui.Brush(ImportanceColor(advice.Importance)),
                InfoWeight = FontWeights.SemiBold,
                SortInfo = (long)advice.Importance,
                Extra = Loc.Number(c.Files),
                Value = Loc.Bytes(c.Bytes),
                SortExtra = c.Files,
                SortValue = c.Bytes,
                Tag = c,
            };
        }).ToList();
        var loose = node.Bytes - node.Children.Sum(c => c.Bytes);
        var looseFiles = node.Files - node.Children.Sum(c => c.Files);
        if (looseFiles > 0)
            rows.Add(new Row { Title = Loc.T("st.loose"), Icon = FileIcons.LooseFiles(), IconWidth = FileIcons.FolderWidth, Extra = Loc.Number(looseFiles), Value = Loc.Bytes(loose), SortExtra = looseFiles, SortValue = loose });

        list = Ui.List(Loc.T("st.tree"), rows, new Cols("col.folder", detail: ("col.what", 0), info: ("col.safety", 148), extra: ("col.files", 96), value: ("col.size", 112)));
        list.Items.Filter = Matches;
        var current = list;
        current.SelectionChanged += (_, _) =>
        {
            var isDir = current.SelectedItem is Row { Tag: DirNode };
            details?.Offer(isDir && !Shell.Busy);
            enter?.Offer(isDir);
            open?.Offer(isDir && Data.Sandbox is null && !Shell.Busy);
        };
        current.MouseDoubleClick += (_, _) => Enter();
        current.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Enter();
            else if (e.Key == Key.Back && parents.Count > 0) { node = parents.Pop(); Render(); Shell.Focus("list"); }
            else return;
            e.Handled = true;
        };
        UIElement header = parents.Count > 0 ? Breadcrumb() : where;
        return Ui.Fill(header.Dock(Dock.Top), current);
    }

    UIElement Breadcrumb()
    {
        var trail = parents.Reverse().ToList();
        var bar = new WrapPanel { Margin = new(0, 0, 0, 8) };
        for (var i = 0; i < trail.Count; i++)
        {
            var depth = trail.Count - i;
            var target = trail[i];
            var label = string.IsNullOrEmpty(target.Name) ? target.Path : target.Name;
            var btn = Ui.Button("st.crumb." + i, label, () =>
            {
                for (var k = 0; k < depth; k++) node = parents.Pop();
                Render();
                Shell.Focus("list");
            }, "Crumb");
            var text = Ui.Line(label, Ui.Small, null, FontWeights.SemiBold);
            text.MaxWidth = 180;
            btn.Content = text;
            bar.Children.Add(btn);
            var sep = Ui.Icon("Icon.crumb", 12, 1.8);
            sep.Stroke = Ui.Brush("Texto2");
            sep.Margin = new(2, 0, 2, 0);
            bar.Children.Add(sep);
        }
        var here = Ui.Line(node!.Name, Ui.Small, "Texto", FontWeights.SemiBold);
        here.VerticalAlignment = VerticalAlignment.Center;
        here.Margin = new(4, 0, 8, 0);
        bar.Children.Add(here);
        var meta = Ui.MonoLine($"({Loc.Bytes(node.Bytes)}, {Loc.T("files", Loc.Number(node.Files))})", Ui.Small, "Texto2", FontWeights.Medium);
        meta.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(meta);
        return bar;
    }

    UIElement Types(TextBlock where)
    {
        var types = result!.Others;
        if (types.Count == 0) return Ui.Empty(Loc.T("st.noother"), Ui.Button("st.see", Loc.T("st.tree"), () => Switch("st.tree"), "Primario"));
        // Esta aba e sempre da analise inteira, nao da pasta em que a arvore esta.
        where.Text = $"{result.Root.Path}  ({Loc.T("kind.other")}: {Loc.Bytes(types.Sum(t => t.Bytes))}, {Loc.T("files", Loc.Number(types.Sum(t => t.Files)))})";
        where.ToolTip = where.Text;
        var current = list = Ui.List(Loc.T("st.other"), types.Select(t =>
        {
            var advice = StorageAdvisor.EvaluateType(t, AllowSandboxOverride);
            return new Row
            {
                Title = t.Extension switch { null => Loc.T("st.moretypes"), "" => Loc.T("st.noext"), var e => e },
                Icon = FileIcons.ForExtension(t.Extension),
                IconWidth = FileIcons.BadgeWidth,
                Detail = Path.GetFileName(t.Largest),
                Info = ImportanceLabel(advice.Importance),
                InfoForeground = Ui.Brush(ImportanceColor(advice.Importance)),
                InfoWeight = FontWeights.SemiBold,
                SortInfo = (long)advice.Importance,
                Extra = Loc.Number(t.Files),
                Value = Loc.Bytes(t.Bytes),
                SortExtra = t.Files,
                SortValue = t.Bytes,
                Tag = t,
            };
        }).ToList(), new Cols("col.type", detail: ("col.largest", 0), info: ("col.safety", 148), extra: ("col.files", 96), value: ("col.size", 112)));
        current.Items.Filter = Matches;
        // Explorer fica desligado no modo de teste, como na Limpeza.
        current.SelectionChanged += (_, _) =>
        {
            var hasRow = current.SelectedItem is Row { Tag: TypeTotal };
            details?.Offer(hasRow && !Shell.Busy);
            open?.Offer(hasRow && Data.Sandbox is null && !Shell.Busy);
        };
        current.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left && current.SelectedItem is Row { Tag: TypeTotal }) _ = ShowDetails(); };
        return Ui.Fill(where.Dock(Dock.Top), current);
    }
}
