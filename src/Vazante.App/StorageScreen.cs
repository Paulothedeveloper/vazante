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
    const int MaxDirectFiles = 400;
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
    readonly Stack<string> backHistory = new();
    readonly Stack<string> forwardHistory = new();
    DirNode? node;
    string view = "st.tree";
    string filter = "";
    FileImportance? safetyFilter;
    Category? categoryFilter;
    IconViewSize iconSize = IconViewSize.Compact;
    bool showHiddenFiles;
    bool prefsLoaded;
    bool editingAddress;
    IReadOnlyList<string>? roots;
    IReadOnlyList<Disk> disks = [];

    internal void ApplySavedPrefs()
    {
        var prefs = Settings.LoadPrefs(Data.Env);
        iconSize = prefs.DefaultIconSize;
        showHiddenFiles = prefs.ShowHiddenFiles;
        prefsLoaded = true;
        if (Shell.Current == this && !Loading) Render();
    }

    public override void Shown()
    {
        if (!prefsLoaded)
        {
            var prefs = Settings.LoadPrefs(Data.Env);
            iconSize = prefs.DefaultIconSize;
            showHiddenFiles = prefs.ShowHiddenFiles;
            prefsLoaded = true;
        }
        if (roots is null) _ = LoadRoots();
    }

    async Task LoadRoots()
    {
        (roots, disks) = await Task.Run(() => (Data.Roots(), Data.Disks()));
        if (Shell.Current == this && !Loading) Render();
    }

    public Task Scan(string path) => ScanInternal(path, recordBack: false);

    Task ScanInternal(string path, bool recordBack)
    {
        if (recordBack && node is not null && !PathUtil.Normalize(node.Path).Equals(PathUtil.Normalize(path), StringComparison.OrdinalIgnoreCase))
        {
            backHistory.Push(node.Path);
            forwardHistory.Clear();
        }
        editingAddress = false;
        return Load(ct =>
        {
            var progress = new Progress<ScanProgress>(p => SetProgress(() => Loc.T("scanning", Loc.Number(p.Files), Loc.Bytes(p.Bytes))));
            return SystemInfo.ScanAsync(path, 500, Depth, progress, ct);
        }, Apply, abandon: false);
    }

    /// <summary>Mostra uma analise pronta (a da Visao geral ou a pedida aqui).</summary>
    public void Show(ScanResult r)
    {
        Abandon();
        backHistory.Clear();
        forwardHistory.Clear();
        editingAddress = false;
        categoryFilter = null;
        Apply(r);
        Redraw();
    }

    /// <summary>Abre direto no destino real do bloco clicado na Visao geral (pasta ou categoria filtrada).</summary>
    public void ShowCategory(ScanResult r, Category? category, bool unread = false)
    {
        Abandon();
        backHistory.Clear();
        forwardHistory.Clear();
        editingAddress = false;
        categoryFilter = null;
        Apply(r);

        if (unread)
        {
            view = "st.tree";
            if (r.Unreadable > 0) Notice = new(() => Loc.T("st.unread.notice", Loc.Number(r.Unreadable)));
            Redraw();
            return;
        }

        if (category == Category.Other)
        {
            view = "st.other";
            Redraw();
            return;
        }

        if (category is Category.System or Category.Programs or Category.Games)
        {
            view = "st.tree";
            var match = FindLargestCategoryFolder(r.Root, category.Value);
            if (match is not null && TryFindNode(r.Root, PathUtil.Normalize(match.Path), out var trail) && trail.Count > 1)
            {
                parents.Clear();
                for (var i = 0; i < trail.Count - 1; i++) parents.Push(trail[i]);
                node = trail[^1];
            }
            Redraw();
            return;
        }

        if (category is Category.Videos or Category.Images or Category.Documents or Category.Audio or Category.Archives)
        {
            view = "st.largest";
            categoryFilter = category;
            Redraw();
            return;
        }

        if (view == "st.other") view = "st.tree";
        Redraw();
    }

    static DirNode? FindLargestCategoryFolder(DirNode root, Category target)
    {
        DirNode? best = null;
        void Walk(DirNode cur, int depth, Category? inherited)
        {
            foreach (var child in cur.Children)
            {
                var cat = Categorize.Folder(child.Name, cur.Name, depth == 0, inherited);
                if (cat == target && (best is null || child.Bytes > best.Bytes)) best = child;
                if (depth < 3) Walk(child, depth + 1, cat ?? inherited);
            }
        }
        Walk(root, 0, null);
        return best;
    }

    /// <summary>Bloco "Outros" do mapa abre a aba dos tipos; os demais voltam a uma das outras.</summary>
    public void Prefer(bool other)
    {
        categoryFilter = null;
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
        if (await Shell.PickFolder() is { } folder) await ScanInternal(folder, recordBack: true);
    }

    ListBox? list;
    Button? enter, gotoBtn, up, backBtn, forwardBtn, open, moveBtn, quarantine, deleteBtn, details, safetyBtn, copyBtn;
    TextBlock? summaryTextBlock;

    // De onde: unidades, acesso rapido e pasta na mesma linha.
    protected override IEnumerable<UIElement> Chooser()
    {
        foreach (var item in Drives()) yield return item;
        if (Data.Sandbox is null && BuildQuickAccessMenu() is { } quick) yield return quick;
        if (Listing) yield return Folder();
    }

    Button? BuildQuickAccessMenu()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var entries = new (string Key, string Path)[]
        {
            ("pick.q.desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            ("pick.q.downloads", Path.Combine(profile, "Downloads")),
            ("pick.q.documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            ("pick.q.pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            ("pick.q.videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
        }.Where(e => !string.IsNullOrWhiteSpace(e.Path) && Directory.Exists(e.Path)).ToList();
        if (entries.Count == 0) return null;
        var menu = new ContextMenu();
        foreach (var (key, path) in entries)
            menu.Items.Add(Ui.MenuAction(Loc.T(key), () => { _ = ScanInternal(path, recordBack: true); }));
        Button? btn = null;
        btn = Ui.Button("st.quick", Loc.T("pick.quick"), () =>
        {
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        });
        btn.ContextMenu = menu;
        return btn;
    }

    bool Listing => result is not null && node is not null && result.Root.Files > 0;

    protected override IEnumerable<UIElement> Escape() => Listing ? [] : [Folder()];

    IEnumerable<UIElement> Drives() => (roots ?? []).Select(root =>
    {
        var disk = disks.FirstOrDefault(d => d.Root == root);
        var shown = result is not null && PathUtil.Normalize(result.Root.Path).Equals(PathUtil.Normalize(root), StringComparison.OrdinalIgnoreCase);
        return Ui.DiskPill("scan." + root, disk is null ? Short(root) : Ui.DiskLabel(disk), disk, "stdisk", shown,
            () => Shell.Dispatcher.BeginInvoke(() => { _ = ScanInternal(root, recordBack: true); }));
    });

    // Abas de visualizacao + filtro de importancia + seletor de tamanho de icone (Lista / Medio / Grande).
    protected override IEnumerable<UIElement> Tabs()
    {
        if (result is null) yield break;
        foreach (var id in new[] { "st.tree", "st.largest", "st.other" })
            yield return Ui.Tab(id, Loc.T(id), "st", view == id, () => Switch(id), "Modo");
        if (!Listing || Error is not null) yield break;
        if (categoryFilter is { } activeCat)
        {
            var catKey = "kind." + activeCat.ToString().ToLowerInvariant();
            yield return Ui.Button("st.catclear", Loc.T("st.cat.clear", Loc.T(catKey)), () => { categoryFilter = null; Render(); });
        }
        yield return safetyBtn = BuildSafetyMenu();
        yield return Ui.BuildViewSizeMenu("st.viewsize", iconSize, SetIconSize);
    }

    // Busca, atualizar e acoes contextuais (suportam selecao simples e multipla) em faixa propria.
    protected override IEnumerable<UIElement> Toolbar()
    {
        if (result is null || !Listing || Error is not null) yield break;
        var box = Ui.Search(Loc.T("filter.list"), filter, text =>
        {
            filter = text;
            if (list is not null) list.Items.Filter = Matches;
        });
        box.Width = 180;
        yield return box;
        yield return Ui.Button("refresh", Loc.T("refresh"), () => { _ = ScanInternal(node?.Path ?? result.Root.Path, recordBack: false); });
        yield return details = Ui.Button("st.details", Loc.T("st.details"), () => { _ = ShowDetails(); });
        details.Offer(false);
        if (view == "st.other")
        {
            yield return gotoBtn = Ui.Button("st.goto", Loc.T("st.goto"), GoToTypeFolder);
            gotoBtn.Offer(false);
            yield return open = Ui.Button("st.open", Loc.T("st.open"), Explore);
            open.Offer(false);
            yield return quarantine = Ui.Button("st.quarantine", Loc.T("st.quarantine"), () => { _ = QuarantineSelected(); });
            quarantine.Offer(false);
            yield return deleteBtn = Ui.Button("st.delete", Loc.T("ctx.delete"), () => { _ = DeleteSelectedAsync(); }, "Perigo");
            deleteBtn.Offer(false);
        }
        else if (view == "st.largest")
        {
            yield return open = Ui.Button("st.open", Loc.T("st.open"), Explore);
            open.Offer(false);
            yield return moveBtn = Ui.Button("st.move", Loc.T("ctx.move"), () => { _ = MoveSelectedAsync(); });
            moveBtn.Offer(false);
            yield return quarantine = Ui.Button("st.quarantine", Loc.T("st.quarantine"), () => { _ = QuarantineSelected(); });
            quarantine.Offer(false);
            yield return deleteBtn = Ui.Button("st.delete", Loc.T("ctx.delete"), () => { _ = DeleteSelectedAsync(); }, "Perigo");
            deleteBtn.Offer(false);
        }
        else
        {
            yield return enter = Ui.Button("st.enter", Loc.T("st.enter"), Enter);
            enter.Offer(false);
            yield return open = Ui.Button("st.open", Loc.T("st.open"), Explore);
            open.Offer(false);
            yield return moveBtn = Ui.Button("st.move", Loc.T("ctx.move"), () => { _ = MoveSelectedAsync(); });
            moveBtn.Offer(false);
            yield return quarantine = Ui.Button("st.quarantine", Loc.T("st.quarantine"), () => { _ = QuarantineSelected(); });
            quarantine.Offer(false);
            yield return deleteBtn = Ui.Button("st.delete", Loc.T("ctx.delete"), () => { _ = DeleteSelectedAsync(); }, "Perigo");
            deleteBtn.Offer(false);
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

    internal void SetIconSize(IconViewSize next)
    {
        if (iconSize == next) return;
        iconSize = next;
        Render();
    }

    Button Folder(string? style = null) => Ui.Button("st.folder", Loc.T("st.folder"), () => { _ = Pick(); }, style);

    static string Short(string root) => root.Length <= 3 ? root : Path.GetFileName(PathUtil.Normalize(root));

    void Switch(string value)
    {
        view = value;
        editingAddress = false;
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

    string? ActivePath() => list?.SelectedItem switch
    {
        Row { Tag: FileEntry file } => file.Path,
        Row { Tag: DirNode dir } => dir.Path,
        Row { Tag: TypeTotal type } when !string.IsNullOrWhiteSpace(type.Largest) => type.Largest,
        _ => node?.Path ?? result?.Root.Path,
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
        if (categoryFilter is { } wantedCat && view == "st.largest" && r.Tag is FileEntry fe)
        {
            var fileCat = Categorize.File(Path.GetFileName(fe.Path), false);
            if (fileCat != wantedCat) return false;
        }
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
        if (list?.SelectedItem is Row { Tag: TypeTotal type }) Ui.ExploreSelect(Data, type.Largest, isDirectory: false);
        else if (list?.SelectedItem is Row { Tag: FileEntry file }) Ui.ExploreSelect(Data, file.Path, isDirectory: false);
        else if (list?.SelectedItem is Row { Tag: DirNode dir }) Ui.ExploreSelect(Data, dir.Path, isDirectory: true);
    }

    void CopyPath(string? specific = null)
    {
        if (specific is null)
        {
            var multi = SelectedFileSystemItems();
            if (multi.Count > 1)
            {
                var joined = string.Join(Environment.NewLine, multi.Select(m => m.Path));
                if (Ui.TryCopyText(joined))
                {
                    Notice = new(() => Loc.T("copy.multi", Loc.Number(multi.Count)));
                    Render();
                }
                return;
            }
        }
        var path = specific ?? ActivePath();
        if (string.IsNullOrWhiteSpace(path)) return;
        if (Ui.TryCopyText(path))
        {
            Notice = new(() => Loc.T("copy.done", path));
            Render();
        }
    }

    bool CanGoUp => parents.Count > 0 || (Data.Sandbox is null && node is not null && Directory.GetParent(PathUtil.Normalize(node.Path)) is not null);

    void GoUp()
    {
        if (node is null) return;
        editingAddress = false;
        if (parents.Count > 0)
        {
            backHistory.Push(node.Path);
            forwardHistory.Clear();
            node = parents.Pop();
            Render();
            Shell.Focus("list");
            return;
        }
        if (Data.Sandbox is null && Directory.GetParent(PathUtil.Normalize(node.Path)) is { } parent)
            _ = ScanInternal(parent.FullName, recordBack: true);
    }

    void GoBack()
    {
        if (backHistory.Count == 0 || node is null) return;
        var target = backHistory.Pop();
        forwardHistory.Push(node.Path);
        NavigateToPath(target, recordHistory: false);
    }

    void GoForward()
    {
        if (forwardHistory.Count == 0 || node is null) return;
        var target = forwardHistory.Pop();
        backHistory.Push(node.Path);
        NavigateToPath(target, recordHistory: false);
    }

    void NavigateFromAddress(string raw)
    {
        editingAddress = false;
        var cleaned = raw.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(cleaned)) { Render(); return; }
        if (Data.Sandbox is not null && !PathUtil.IsInside(cleaned, Data.Sandbox))
        {
            Notice = new(() => Loc.T("st.path.notfound", cleaned), Failed: true);
            Render();
            return;
        }
        if (File.Exists(cleaned)) cleaned = Path.GetDirectoryName(cleaned) ?? cleaned;
        if (!Directory.Exists(cleaned))
        {
            Notice = new(() => Loc.T("st.path.notfound", cleaned), Failed: true);
            Render();
            return;
        }
        Notice = null;
        NavigateToPath(cleaned, recordHistory: true);
    }

    void NavigateToPath(string targetPath, bool recordHistory)
    {
        var normTarget = PathUtil.Normalize(targetPath);
        if (node is not null && PathUtil.Normalize(node.Path).Equals(normTarget, StringComparison.OrdinalIgnoreCase))
        {
            Render();
            return;
        }
        // Tenta localizar dentro da arvore ja escaneada para navegar instantaneamente (0 ms).
        if (result is not null && TryFindNode(result.Root, normTarget, out var trail))
        {
            if (recordHistory && node is not null)
            {
                backHistory.Push(node.Path);
                forwardHistory.Clear();
            }
            parents.Clear();
            for (var i = 0; i < trail.Count - 1; i++) parents.Push(trail[i]);
            node = trail[^1];
            view = "st.tree";
            Render();
            Shell.Focus("list");
            return;
        }
        _ = ScanInternal(normTarget, recordBack: recordHistory);
    }

    static bool TryFindNode(DirNode root, string normTarget, out List<DirNode> trail)
    {
        trail = [];
        bool Walk(DirNode cur, List<DirNode> acc)
        {
            acc.Add(cur);
            if (PathUtil.Normalize(cur.Path).Equals(normTarget, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (var child in cur.Children)
                if (Walk(child, acc)) return true;
            acc.RemoveAt(acc.Count - 1);
            return false;
        }
        return Walk(root, trail);
    }

    internal async Task ShowDetails()
    {
        if (list?.SelectedItem is not Row { Tag: { } tag } || AdviceOf(tag) is not { } advice) return;
        var (title, path, stats, isFolder, knownBytes) = tag switch
        {
            DirNode dir => (dir.Name, dir.Path, Loc.T("st.det.stats", Loc.Bytes(dir.Bytes), Loc.T("files", Loc.Number(dir.Files))), true, (long?)dir.Bytes),
            FileEntry file => (Path.GetFileName(file.Path), file.Path, Loc.T("st.det.stats", Loc.Bytes(file.Size), Loc.Date(file.ModifiedUtc)), false, (long?)file.Size),
            TypeTotal type => (type.Extension switch { null => Loc.T("st.moretypes"), "" => Loc.T("st.noext"), var e => e },
                type.Largest, Loc.T("st.det.stats", Loc.Bytes(type.Bytes), Loc.T("files", Loc.Number(type.Files))), false, (long?)type.Bytes),
            _ => ("", "", "", false, (long?)null),
        };
        if (string.IsNullOrEmpty(title)) return;
        var extra = await Task.Run(() => StorageAdvisor.InspectDetails(path, isFolder));
        await Shell.Info(() => title, () => BuildDetails(path, stats, advice, extra, isFolder, knownBytes));
    }

    UIElement BuildDetails(string path, string stats, StorageAdvice advice, ItemDetails extra, bool isFolder, long? knownBytes)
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
        stack.Children.Add(new Border
        {
            Background = Ui.Brush("Fundo"),
            BorderBrush = Ui.Brush(color == "Texto2" ? "BordaControle" : color),
            BorderThickness = new(1),
            CornerRadius = new(8),
            Padding = new(12),
            Margin = new(0, 0, 0, 12),
            Child = verdictStack,
        });

        if (!string.IsNullOrWhiteSpace(path))
        {
            var pathLine = Ui.Wrap(Loc.T("st.det.path", path), Ui.Small, "Texto2");
            pathLine.FontFamily = Ui.Mono;
            pathLine.Margin = new(0, 0, 0, 6);
            stack.Children.Add(pathLine);

            var copyModal = Ui.Button("st.det.copy", Loc.T("copy.path"), () => Ui.TryCopyText(path));
            copyModal.HorizontalAlignment = HorizontalAlignment.Left;
            copyModal.Margin = new(0, 0, 0, 10);
            stack.Children.Add(copyModal);
        }

        var exact = extra.ExactBytes ?? knownBytes;
        if (exact is { } b)
        {
            var bytesLine = Ui.Wrap(Loc.T("st.det.bytes", Loc.Bytes(b), Loc.Number(b)), Ui.Small, "Texto");
            bytesLine.FontFamily = Ui.Mono;
            bytesLine.Margin = new(0, 0, 0, 6);
            stack.Children.Add(bytesLine);
        }
        else
        {
            var statsLine = Ui.Wrap(stats, Ui.Small, "Texto");
            statsLine.FontFamily = Ui.Mono;
            statsLine.Margin = new(0, 0, 0, 6);
            stack.Children.Add(statsLine);
        }

        if (isFolder && extra.DirectSubdirs is { } sd && extra.DirectFiles is { } df)
        {
            var contentLine = Ui.Wrap(Loc.T("st.det.content", Loc.Number(sd), Loc.Number(df)), Ui.Small, "Texto2");
            contentLine.FontFamily = Ui.Mono;
            contentLine.Margin = new(0, 0, 0, 6);
            stack.Children.Add(contentLine);
        }

        if (extra.CreatedUtc is { } cr && extra.ModifiedUtc is { } md)
        {
            var dateLine = Ui.Wrap(Loc.T("st.det.dates", Loc.Date(cr), Loc.Date(md)), Ui.Small, "Texto2");
            dateLine.FontFamily = Ui.Mono;
            dateLine.Margin = new(0, 0, 0, 6);
            stack.Children.Add(dateLine);
        }

        var attrList = new List<string>();
        if ((extra.Attributes & FileAttributes.ReadOnly) != 0) attrList.Add(Loc.T("attr.ro"));
        if ((extra.Attributes & FileAttributes.Hidden) != 0) attrList.Add(Loc.T("attr.hidden"));
        if ((extra.Attributes & FileAttributes.System) != 0) attrList.Add(Loc.T("attr.system"));
        if ((extra.Attributes & FileAttributes.Compressed) != 0) attrList.Add(Loc.T("attr.compressed"));
        if (attrList.Count > 0)
        {
            var attrLine = Ui.Wrap(Loc.T("st.det.attrs", string.Join(", ", attrList)), Ui.Small, "Texto2");
            attrLine.Margin = new(0, 0, 0, 6);
            stack.Children.Add(attrLine);
        }

        var binParts = new[] { extra.Description, extra.ProductName, extra.CompanyName, extra.FileVersion }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (binParts.Count > 0)
        {
            var binLine = Ui.Wrap(Loc.T("st.det.bin", string.Join(" · ", binParts)), Ui.Small, "Texto");
            binLine.Margin = new(0, 0, 0, 8);
            stack.Children.Add(binLine);
        }

        var nextKey = isFolder
            ? (advice.Importance == FileImportance.CriticalSystem ? "st.det.blocked" : "st.det.folderhint")
            : (advice.CanDirectQuarantine ? "st.det.canq" : "st.det.blocked");
        stack.Children.Add(Ui.Wrap(Loc.T(nextKey), Ui.Small, "Texto2"));
        return stack;
    }

    async Task QuarantineSelected()
    {
        if (result is null || Shell.Busy) return;
        var items = SelectedFileSystemItems();
        if (items.Count == 0) return;

        var eligible = items.Where(i => CanDirectQuarantineItem(i.Path, i.IsDir)).ToList();
        if (eligible.Count == 0)
        {
            Notice = new(() => Loc.T("error", Loc.Reason("pasta protegida")), Failed: true);
            Render();
            return;
        }

        var files = new List<FileEntry>();
        foreach (var it in eligible)
        {
            if (!it.IsDir)
            {
                if (File.Exists(it.Path))
                {
                    var fi = new FileInfo(it.Path);
                    files.Add(new(it.Path, fi.Length, fi.LastWriteTimeUtc));
                }
            }
            else if (Directory.Exists(it.Path))
            {
                files.AddRange(await Task.Run(() => Meter.Files(it.Path).ToList()));
            }
        }
        if (files.Count == 0) return;

        var totalBytes = Meter.Total(files);
        string title, body;
        if (eligible.Count == 1 && !eligible[0].IsDir)
        {
            var name = Path.GetFileName(eligible[0].Path);
            var advice = StorageAdvisor.Evaluate(eligible[0].Path, isDirectory: false, AllowSandboxOverride);
            var note = Loc.T("st.quarantine.note", ImportanceLabel(advice.Importance), Loc.T("st.why." + advice.Reason));
            title = Loc.T("st.quarantine.title", name);
            body = Loc.T("st.quarantine.body", name, Loc.Bytes(totalBytes)) + "\n\n" + note;
        }
        else
        {
            title = Loc.T("st.qmulti.title", Loc.Number(eligible.Count));
            body = Loc.T("st.qmulti.body", Loc.Number(eligible.Count), Loc.Number(files.Count), Loc.Bytes(totalBytes));
        }

        var disk = await DiskNote(files);
        if (!await Shell.Confirm(() => title, () => Ui.Wrap(body + disk()), "cl.confirm.go")) return;
        await Operate(files.Count, (p, ct) => new Batches(Data.Env).QuarantineAsync(files, p, ct), Summary);
        await ScanInternal(node?.Path ?? result.Root.Path, recordBack: false);
    }

    void GoToTypeFolder()
    {
        if (list?.SelectedItem is not Row { Tag: TypeTotal type } || string.IsNullOrWhiteSpace(type.Largest)) return;
        var dir = Path.GetDirectoryName(type.Largest);
        if (string.IsNullOrWhiteSpace(dir)) return;
        NavigateToPath(dir, recordHistory: true);
    }

    List<(string Path, bool IsDir, long Bytes)> SelectedFileSystemItems()
    {
        var items = new List<(string, bool, long)>();
        if (list is null) return items;
        foreach (var obj in list.SelectedItems)
        {
            if (obj is Row { Tag: FileEntry file }) items.Add((file.Path, false, file.Size));
            else if (obj is Row { Tag: DirNode dir }) items.Add((dir.Path, true, dir.Bytes));
            else if (obj is Row { Tag: TypeTotal type } && !string.IsNullOrWhiteSpace(type.Largest))
            {
                long sz = 0;
                try { if (File.Exists(type.Largest)) sz = new FileInfo(type.Largest).Length; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                items.Add((type.Largest, false, sz));
            }
        }
        return items;
    }

    (string Path, bool IsDir)? SelectedFileSystemItem()
    {
        var items = SelectedFileSystemItems();
        return items.Count == 1 ? (items[0].Path, items[0].IsDir) : null;
    }

    bool CanModifyPath(string path, bool isDir)
    {
        if (Shell.Busy) return false;
        if (Data.Sandbox is not null) return true;
        if (KnownLocations.IsProtectedSystemPath(path)) return false;
        return StorageAdvisor.Evaluate(path, isDir).Importance != FileImportance.CriticalSystem;
    }

    bool CanDirectQuarantineItem(string path, bool isDir)
    {
        if (Shell.Busy) return false;
        if (Data.Sandbox is not null) return true;
        if (KnownLocations.IsProtectedSystemPath(path)) return false;
        var adv = StorageAdvisor.Evaluate(path, isDir);
        return adv.Importance != FileImportance.CriticalSystem && (isDir || adv.CanDirectQuarantine);
    }

    bool CanAdminDeletePath(string path) =>
        !Shell.Busy && (Data.Sandbox is not null || !FileOps.IsFatalSystemPath(path));

    static string FileOpErrorText(FileOpError err) => Loc.T("fop.err." + err);

    internal async Task MoveSelectedAsync()
    {
        var items = SelectedFileSystemItems();
        if (items.Count == 0 || result is null || Shell.Busy) return;
        var allowed = items.Where(i => CanModifyPath(i.Path, i.IsDir)).ToList();
        if (allowed.Count == 0)
        {
            Notice = new(() => FileOpErrorText(FileOpError.Protected), Failed: true);
            Render();
            return;
        }
        var dest = await Shell.PickFolder();
        if (string.IsNullOrWhiteSpace(dest)) return;

        var done = 0;
        var failed = new List<(string Path, FileOpError Err)>();
        foreach (var it in allowed)
        {
            var res = await Data.MoveItem(it.Path, dest, CancellationToken.None);
            if (res.Ok) done++;
            else failed.Add((it.Path, res.Error));
        }
        if (failed.Count == 0)
        {
            Notice = done == 1
                ? new(() => Loc.T("ctx.moved", Path.GetFileName(allowed[0].Path), dest))
                : new(() => Loc.T("ctx.moved.multi", Loc.Number(done), dest));
        }
        else
        {
            Notice = new(() => Loc.T("ctx.batch.partial", Loc.Number(done), Loc.Number(failed.Count)),
                () => failed.Select(f => new Row { Title = f.Path, Extra = FileOpErrorText(f.Err) }).ToList(),
                Failed: done == 0);
        }
        await ScanInternal(node?.Path ?? result.Root.Path, recordBack: false);
    }

    internal async Task RenameSelectedAsync()
    {
        if (SelectedFileSystemItem() is not { } target || result is null || Shell.Busy) return;
        if (!CanModifyPath(target.Path, target.IsDir))
        {
            Notice = new(() => FileOpErrorText(FileOpError.Protected), Failed: true);
            Render();
            return;
        }
        var currentName = Path.GetFileName(target.Path);
        var nextName = await Shell.PromptText(() => Loc.T("ctx.rename.title"), () => Loc.T("ctx.rename.body", currentName), currentName, "ctx.rename.go");
        if (string.IsNullOrWhiteSpace(nextName)) return;
        var res = await Data.RenameItem(target.Path, nextName, CancellationToken.None);
        if (res.Ok)
        {
            Notice = new(() => Loc.T("ctx.renamed", currentName, nextName.Trim()));
            await ScanInternal(node?.Path ?? result.Root.Path, recordBack: false);
        }
        else
        {
            Notice = new(() => FileOpErrorText(res.Error), Failed: true);
            Render();
        }
    }

    internal async Task DeleteSelectedAsync()
    {
        var items = SelectedFileSystemItems();
        if (items.Count == 0 || result is null || Shell.Busy) return;

        var normalItems = items.Where(i => CanModifyPath(i.Path, i.IsDir)).ToList();
        var adminOnlyItems = items.Where(i => !CanModifyPath(i.Path, i.IsDir) && CanAdminDeletePath(i.Path)).ToList();
        var fatalItems = items.Where(i => !CanAdminDeletePath(i.Path)).ToList();

        // Se todos os itens selecionados exigem Administrador (ex.: Program Files / ProgramData / AppData), ir direto ao fluxo UAC
        if (normalItems.Count == 0 && adminOnlyItems.Count > 0)
        {
            await AdminDeleteSelectedAsync(adminOnlyItems);
            return;
        }
        if (normalItems.Count == 0)
        {
            var isDriverStore = fatalItems.Any(i => i.Path.Contains(@"\DriverStore\FileRepository", StringComparison.OrdinalIgnoreCase));
            Notice = new(() => Loc.T(isDriverStore ? "fop.err.DriverStore" : "fop.err.Protected"), Failed: true);
            Render();
            return;
        }

        // Confirmacao segura (1 item ou lote)
        if (normalItems.Count == 1)
        {
            var target = normalItems[0];
            var name = Path.GetFileName(target.Path);
            var advice = StorageAdvisor.Evaluate(target.Path, target.IsDir, AllowSandboxOverride);
            var confirm = Settings.LoadPrefs(Data.Env).ConfirmRecycle || advice.Importance == FileImportance.AppOrProgram;
            if (confirm)
            {
                var note = Loc.T("st.quarantine.note", ImportanceLabel(advice.Importance), Loc.T("st.why." + advice.Reason));
                var ok = await Shell.Confirm(
                    () => Loc.T("ctx.delete.title", name),
                    () => Ui.Wrap(Loc.T("ctx.delete.body", name) + "\n\n" + note),
                    "ctx.delete.go",
                    danger: true);
                if (!ok) return;
            }
        }
        else
        {
            var totalBytes = normalItems.Sum(i => i.Bytes);
            var ok = await Shell.Confirm(
                () => Loc.T("ctx.delmulti.title", Loc.Number(normalItems.Count)),
                () => Ui.Wrap(Loc.T("ctx.delmulti.body", Loc.Number(normalItems.Count), Loc.Bytes(totalBytes))),
                "ctx.delete.go",
                danger: true);
            if (!ok) return;
        }

        var done = 0;
        var failed = new List<(string Path, FileOpError Err)>();
        var retryAdmin = new List<(string Path, bool IsDir, long Bytes)>(adminOnlyItems);
        foreach (var it in normalItems)
        {
            var res = await Data.RecycleItem(it.Path, CancellationToken.None);
            if (res.Ok) done++;
            else
            {
                failed.Add((it.Path, res.Error));
                if (res.Error is FileOpError.AccessDenied or FileOpError.InUse && CanAdminDeletePath(it.Path))
                    retryAdmin.Add(it);
            }
        }

        if (failed.Count == 0 && adminOnlyItems.Count == 0)
        {
            Notice = done == 1
                ? new(() => Loc.T("ctx.deleted", Path.GetFileName(normalItems[0].Path)))
                : new(() => Loc.T("ctx.deleted.multi", Loc.Number(done)));
        }
        else
        {
            Notice = new(
                () => Loc.T("ctx.batch.partial", Loc.Number(done), Loc.Number(failed.Count + adminOnlyItems.Count)),
                () => failed.Select(f => new Row { Title = f.Path, Extra = FileOpErrorText(f.Err) })
                    .Concat(adminOnlyItems.Select(a => new Row { Title = a.Path, Extra = Loc.T("pg.tag.admin") })).ToList(),
                Failed: done == 0,
                ActionLabel: retryAdmin.Count > 0 && Data.Sandbox is null ? () => Loc.T("pg.deep.retryadmin") : null,
                Action: retryAdmin.Count > 0 && Data.Sandbox is null ? () => { _ = AdminDeleteSelectedAsync(retryAdmin); } : null,
                ActionId: "st.retryadmin");
        }
        await ScanInternal(node?.Path ?? result.Root.Path, recordBack: false);
    }

    internal async Task AdminDeleteSelectedAsync(List<(string Path, bool IsDir, long Bytes)>? explicitItems = null)
    {
        var items = (explicitItems ?? SelectedFileSystemItems()).Where(i => CanAdminDeletePath(i.Path)).ToList();
        if (items.Count == 0 || result is null || Shell.Busy)
        {
            var raw = explicitItems ?? SelectedFileSystemItems();
            var isDriverStore = raw.Any(i => i.Path.Contains(@"\DriverStore\FileRepository", StringComparison.OrdinalIgnoreCase));
            Notice = new(() => Loc.T(isDriverStore ? "fop.err.DriverStore" : "fop.err.Protected"), Failed: true);
            Render();
            return;
        }
        var totalBytes = items.Sum(i => i.Bytes);
        var preview = string.Join("\n", items.Take(6).Select(i => i.Path)) + (items.Count > 6 ? $"\n(+{items.Count - 6})" : "");
        var ok = await Shell.Confirm(
            () => Loc.T("st.admindel.title", Loc.Number(items.Count)),
            () => Ui.Wrap(Loc.T("st.admindel.body", Loc.Number(items.Count), Loc.Bytes(totalBytes)) + "\n\n" + preview),
            "st.admindel.go",
            danger: true);
        if (!ok) return;

        var paths = items.Select(i => i.Path).ToList();
        var res = await Data.AdminDeleteItems(paths, true, CancellationToken.None);
        if (res.Skipped == 0 && res.Failed.Count == 0)
        {
            Notice = new(() => Loc.T("st.admindel.done", Loc.Number(res.Done), Loc.Bytes(res.Bytes)));
        }
        else
        {
            Notice = new(
                () => Loc.T("ctx.batch.partial", Loc.Number(res.Done), Loc.Number(res.Skipped)),
                () => res.Failed.Select(f => new Row { Title = f.Path, Extra = FileOpErrorText(f.Error) }).ToList(),
                Failed: res.Done == 0);
        }
        await ScanInternal(node?.Path ?? result.Root.Path, recordBack: false);
    }

    internal ContextMenu? BuildContextMenu(Row? row)
    {
        if (row?.Tag is null || Shell.Busy) return null;
        var menu = new ContextMenu();
        var selected = SelectedFileSystemItems();

        // Multi-selecao (2+ pastas/arquivos marcados com Ctrl/Shift/Ctrl+A)
        if (selected.Count > 1 && row.Tag is DirNode or FileEntry)
        {
            var anyMod = selected.Any(i => CanModifyPath(i.Path, i.IsDir));
            var anyQ = selected.Any(i => CanDirectQuarantineItem(i.Path, i.IsDir));
            var anyAdmin = selected.Any(i => CanAdminDeletePath(i.Path));
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.move.multi", Loc.Number(selected.Count)), () => { _ = MoveSelectedAsync(); }, enabled: anyMod));
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.quarantine.multi", Loc.Number(selected.Count)), () => { _ = QuarantineSelected(); }, enabled: anyQ));
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.delete.multi", Loc.Number(selected.Count)), () => { _ = DeleteSelectedAsync(); }, enabled: anyMod || anyAdmin, danger: true));
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.admindel.multi", Loc.Number(selected.Count)), () => { _ = AdminDeleteSelectedAsync(); }, enabled: anyAdmin, danger: true));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.MenuAction(Loc.T("copy.paths"), () => CopyPath()));
            menu.Items.Add(Ui.MenuAction(Loc.T("sel.all"), () => list?.SelectAll()));
            return menu;
        }

        if (row.Tag is DirNode dir)
        {
            var canMod = CanModifyPath(dir.Path, isDir: true);
            var canQ = CanDirectQuarantineItem(dir.Path, isDir: true);
            var canAdmin = CanAdminDeletePath(dir.Path);
            menu.Items.Add(Ui.MenuAction(Loc.T("st.enter"), Enter));
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.explorer"), () => Ui.ExploreSelect(Data, dir.Path, isDirectory: true), enabled: Data.Sandbox is null));
            menu.Items.Add(Ui.MenuAction(Loc.T("copy.path"), () => CopyPath(dir.Path)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.move"), () => { _ = MoveSelectedAsync(); }, enabled: canMod));
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.rename"), () => { _ = RenameSelectedAsync(); }, enabled: canMod));
            menu.Items.Add(Ui.MenuAction(Loc.T("st.quarantine"), () => { _ = QuarantineSelected(); }, enabled: canQ));
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.delete"), () => { _ = DeleteSelectedAsync(); }, enabled: canMod || canAdmin, danger: true));
            if (canAdmin && !canMod)
                menu.Items.Add(Ui.MenuAction(Loc.T("ctx.admindel"), () => { _ = AdminDeleteSelectedAsync(); }, danger: true));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.MenuAction(Loc.T("sel.all"), () => list?.SelectAll()));
            menu.Items.Add(Ui.MenuAction(Loc.T("st.details"), () => { _ = ShowDetails(); }));
            return menu;
        }
        if (row.Tag is FileEntry file)
        {
            var canMod = CanModifyPath(file.Path, isDir: false);
            var canQ = CanDirectQuarantineItem(file.Path, isDir: false);
            var canAdmin = CanAdminDeletePath(file.Path);
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.explorer"), () => Ui.ExploreSelect(Data, file.Path, isDirectory: false), enabled: Data.Sandbox is null));
            menu.Items.Add(Ui.MenuAction(Loc.T("copy.path"), () => CopyPath(file.Path)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.move"), () => { _ = MoveSelectedAsync(); }, enabled: canMod));
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.rename"), () => { _ = RenameSelectedAsync(); }, enabled: canMod));
            menu.Items.Add(Ui.MenuAction(Loc.T("st.quarantine"), () => { _ = QuarantineSelected(); }, enabled: canQ));
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.delete"), () => { _ = DeleteSelectedAsync(); }, enabled: canMod || canAdmin, danger: true));
            if (canAdmin && !canMod)
                menu.Items.Add(Ui.MenuAction(Loc.T("ctx.admindel"), () => { _ = AdminDeleteSelectedAsync(); }, danger: true));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.MenuAction(Loc.T("sel.all"), () => list?.SelectAll()));
            menu.Items.Add(Ui.MenuAction(Loc.T("st.details"), () => { _ = ShowDetails(); }));
            return menu;
        }
        if (row.Tag is TypeTotal type)
        {
            var hasFile = !string.IsNullOrWhiteSpace(type.Largest);
            var canMod = hasFile && CanModifyPath(type.Largest, isDir: false);
            var canQ = hasFile && CanDirectQuarantineItem(type.Largest, isDir: false);
            var canAdmin = hasFile && CanAdminDeletePath(type.Largest);
            menu.Items.Add(Ui.MenuAction(Loc.T("st.goto"), GoToTypeFolder, enabled: hasFile));
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.explorer"), () => Ui.ExploreSelect(Data, type.Largest, isDirectory: false), enabled: Data.Sandbox is null && hasFile));
            menu.Items.Add(Ui.MenuAction(Loc.T("copy.path"), () => CopyPath(type.Largest), enabled: hasFile));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.MenuAction(Loc.T("st.quarantine"), () => { _ = QuarantineSelected(); }, enabled: canQ));
            menu.Items.Add(Ui.MenuAction(Loc.T("ctx.delete"), () => { _ = DeleteSelectedAsync(); }, enabled: canMod || canAdmin, danger: true));
            if (canAdmin && !canMod)
                menu.Items.Add(Ui.MenuAction(Loc.T("ctx.admindel"), () => { _ = AdminDeleteSelectedAsync(); }, danger: true));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.MenuAction(Loc.T("st.details"), () => { _ = ShowDetails(); }));
            return menu;
        }
        return null;
    }

    void Enter()
    {
        if (list?.SelectedItem is Row { Tag: FileEntry })
        {
            _ = ShowDetails();
            return;
        }
        if (list?.SelectedItem is not Row { Tag: DirNode child }) return;
        editingAddress = false;
        // O motor guarda so os primeiros niveis: abaixo deles, analisa a pasta de novo.
        if (child.Children.Count == 0 && parents.Count + 1 >= Depth)
        {
            _ = ScanInternal(child.Path, recordBack: true);
            return;
        }
        backHistory.Push(node!.Path);
        forwardHistory.Clear();
        parents.Push(node!);
        node = child;
        Render();
        Shell.Focus("list");
    }

    /// <summary>Barra estilo Windows Explorer: Voltar, Avancar, Subir, caminho clicavel/editavel e Copiar caminho.</summary>
    UIElement ExplorerBar(string? customSummary = null)
    {
        var bar = new DockPanel { Margin = new(0, 0, 0, 8) };

        var navBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        backBtn = Ui.IconButton("st.back", "Icon.back", Loc.T("nav.back"), GoBack, backHistory.Count > 0 && !Shell.Busy);
        forwardBtn = Ui.IconButton("st.forward", "Icon.forward", Loc.T("nav.forward"), GoForward, forwardHistory.Count > 0 && !Shell.Busy);
        up = Ui.IconButton("st.up", "Icon.up", Loc.T("st.up"), GoUp, CanGoUp && !Shell.Busy);
        navBtns.Children.Add(backBtn);
        navBtns.Children.Add(forwardBtn);
        navBtns.Children.Add(up);
        bar.Children.Add(navBtns.Dock(Dock.Left));

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 0, 0) };
        var editBtn = Ui.IconButton("st.editpath", "Icon.edit", Loc.T("nav.editpath"), () =>
        {
            editingAddress = !editingAddress;
            Render();
            if (editingAddress) Shell.Focus("st.address");
        }, !Shell.Busy);
        copyBtn = Ui.Button("st.copy", Loc.T("copy.path"), () => CopyPath(), enabled: !Shell.Busy);
        copyBtn.MinHeight = 36;
        copyBtn.Margin = new(2, 0, 0, 0);
        rightBtns.Children.Add(editBtn);
        rightBtns.Children.Add(copyBtn);
        bar.Children.Add(rightBtns.Dock(Dock.Right));

        var currentPath = node!.Path;
        if (editingAddress)
        {
            var box = new TextBox { Text = currentPath, Style = Ui.Style("Endereco"), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(box, "st.address");
            AutomationProperties.SetName(box, Loc.T("nav.editpath"));
            box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { NavigateFromAddress(box.Text); e.Handled = true; }
                else if (e.Key == Key.Escape) { editingAddress = false; Render(); e.Handled = true; }
            };
            bar.Children.Add(box);
        }
        else
        {
            var address = new Border
            {
                Background = Ui.Brush("Painel"),
                BorderBrush = Ui.Brush("Borda"),
                BorderThickness = new(1),
                CornerRadius = new(10),
                Padding = new(10, 2, 12, 2),
                MinHeight = 38,
                VerticalAlignment = VerticalAlignment.Center,
            };
            address.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2)
                {
                    editingAddress = true;
                    Render();
                    Shell.Focus("st.address");
                }
            };
            address.Child = BuildAddressContent(customSummary);
            bar.Children.Add(address);
        }
        return bar;
    }

    UIElement BuildAddressContent(string? customSummary)
    {
        var summaryText = customSummary ?? $"({Loc.Bytes(node!.Bytes)}, {Loc.T("files", Loc.Number(node.Files))})";
        var meta = summaryTextBlock = Ui.MonoLine(summaryText, Ui.Small, "Texto2", FontWeights.Medium);
        meta.VerticalAlignment = VerticalAlignment.Center;
        meta.Margin = new(8, 0, 0, 0);

        if (parents.Count == 0 || view != "st.tree")
        {
            var pathLine = Ui.MonoLine(view == "st.tree" ? node!.Path : result!.Root.Path, Ui.Small, "Texto", FontWeights.Medium);
            pathLine.VerticalAlignment = VerticalAlignment.Center;
            return Ui.Fill(meta.Dock(Dock.Right), pathLine);
        }

        var trail = parents.Reverse().ToList();
        var crumbs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var start = Math.Max(0, trail.Count - 2);
        if (start > 0)
        {
            var rootTarget = trail[0];
            var rootDepth = trail.Count;
            var rootBtn = CrumbButton("st.crumb.0", string.IsNullOrEmpty(rootTarget.Name) ? rootTarget.Path : rootTarget.Name, () => PopTo(rootDepth));
            crumbs.Children.Add(rootBtn);
            crumbs.Children.Add(CrumbSep());
            var dots = Ui.Line("…", Ui.Small, "Texto2", FontWeights.SemiBold);
            dots.VerticalAlignment = VerticalAlignment.Center;
            dots.Margin = new(2, 0, 2, 0);
            crumbs.Children.Add(dots);
            crumbs.Children.Add(CrumbSep());
        }
        for (var i = start; i < trail.Count; i++)
        {
            var depth = trail.Count - i;
            var target = trail[i];
            var label = string.IsNullOrEmpty(target.Name) ? target.Path : target.Name;
            crumbs.Children.Add(CrumbButton("st.crumb." + i, label, () => PopTo(depth)));
            crumbs.Children.Add(CrumbSep());
        }
        var here = Ui.Line(node!.Name, Ui.Small, "Texto", FontWeights.SemiBold);
        here.VerticalAlignment = VerticalAlignment.Center;
        here.Margin = new(4, 0, 0, 0);
        return Ui.Fill(crumbs.Dock(Dock.Left), meta.Dock(Dock.Right), here);
    }

    Button CrumbButton(string id, string label, Action click)
    {
        var btn = Ui.Button(id, label, click, "Crumb");
        var text = Ui.Line(label, Ui.Small, null, FontWeights.SemiBold);
        text.MaxWidth = 140;
        btn.Content = text;
        return btn;
    }

    static UIElement CrumbSep()
    {
        var sep = Ui.Icon("Icon.crumb", 12, 1.8);
        sep.Stroke = Ui.Brush("Texto2");
        sep.Margin = new(1, 0, 1, 0);
        return sep;
    }

    void PopTo(int depth)
    {
        if (node is not null)
        {
            backHistory.Push(node.Path);
            forwardHistory.Clear();
        }
        for (var k = 0; k < depth; k++) node = parents.Pop();
        Render();
        Shell.Focus("list");
    }

    List<FileEntry> DirectFilesOf(string dirPath)
    {
        var files = new List<FileEntry>();
        try
        {
            var di = new DirectoryInfo(dirPath);
            if (!di.Exists) return files;
            var skip = showHiddenFiles ? FileAttributes.None : FileAttributes.Hidden | FileAttributes.System;
            var opts = new EnumerationOptions { AttributesToSkip = skip, IgnoreInaccessible = true };
            foreach (var f in di.EnumerateFiles("*", opts))
            {
                if (Meter.IsLink(f)) continue;
                try { files.Add(new(f.FullName, f.Length, f.LastWriteTimeUtc)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return files.OrderByDescending(f => f.Size).ToList();
    }

    void UpdateSelectionToolbar()
    {
        var items = SelectedFileSystemItems();
        var count = items.Count;
        var single = count == 1 ? items[0] : default;
        var anyMod = items.Any(i => CanModifyPath(i.Path, i.IsDir));
        var anyQ = items.Any(i => CanDirectQuarantineItem(i.Path, i.IsDir));
        var anyAdmin = items.Any(i => CanAdminDeletePath(i.Path));

        details?.Offer(count == 1 && !Shell.Busy);
        enter?.Offer(count == 1 && single.IsDir && !Shell.Busy);
        open?.Offer(count == 1 && Data.Sandbox is null && !Shell.Busy);
        if (moveBtn is not null)
        {
            var lbl = count > 1 ? Loc.T("st.move.n", Loc.Number(count)) : Loc.T("ctx.move");
            moveBtn.Content = lbl;
            AutomationProperties.SetName(moveBtn, lbl);
            moveBtn.Offer(anyMod && !Shell.Busy);
        }
        if (quarantine is not null)
        {
            var lbl = count > 1 ? Loc.T("st.quarantine.n", Loc.Number(count)) : Loc.T("st.quarantine");
            quarantine.Content = lbl;
            AutomationProperties.SetName(quarantine, lbl);
            quarantine.Offer(anyQ && !Shell.Busy);
        }
        if (deleteBtn is not null)
        {
            var lbl = count > 1 ? Loc.T("st.delete.n", Loc.Number(count)) : Loc.T("ctx.delete");
            deleteBtn.Content = lbl;
            AutomationProperties.SetName(deleteBtn, lbl);
            deleteBtn.Offer((anyMod || anyAdmin) && !Shell.Busy);
        }
        if (summaryTextBlock is not null && node is not null)
        {
            summaryTextBlock.Text = count > 1
                ? Loc.T("st.sel.summary", Loc.Number(count), Loc.Bytes(items.Sum(i => i.Bytes)))
                : $"({Loc.Bytes(node.Bytes)}, {Loc.T("files", Loc.Number(node.Files))})";
            summaryTextBlock.ToolTip = summaryTextBlock.Text;
        }
    }

    void AttachNavigationKeys(ListBox target)
    {
        Ui.AttachContextMenu(target, BuildContextMenu);
        target.KeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Left) { GoBack(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Right) { GoForward(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Up) { GoUp(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.L) { editingAddress = true; Render(); Shell.Focus("st.address"); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C) { CopyPath(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A && target.SelectionMode == SelectionMode.Extended) { target.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.F2 && SelectedFileSystemItem() is not null) { _ = RenameSelectedAsync(); e.Handled = true; }
            else if (e.Key == Key.Delete && SelectedFileSystemItems().Count > 0) { _ = DeleteSelectedAsync(); e.Handled = true; }
        };
    }

    protected override UIElement Body()
    {
        list = null;
        if (result is null || node is null) return Ui.Empty(Loc.T("st.empty"), Folder("Primario"));
        if (result.Root.Files == 0) return Ui.Empty(Loc.T("st.nothing"), Folder("Primario"));

        if (view == "st.other") return Types();

        if (view == "st.largest")
        {
            var (bw, bh) = Ui.IconDimensions(iconSize, wideBadge: true);
            list = Ui.List(Loc.T("st.largest"), result.Largest.Select(f =>
            {
                var advice = StorageAdvisor.Evaluate(f.Path, isDirectory: false, AllowSandboxOverride);
                return new Row
                {
                    Title = Path.GetFileName(f.Path),
                    Icon = FileIcons.ForFile(f.Path),
                    IconWidth = bw,
                    IconHeight = bh,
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
            }).ToList(), new Cols("col.name", detail: ("col.folder", 0), info: ("col.safety", 148), extra: ("col.modified", 144), value: ("col.size", 112)), multiSelect: true);
            Ui.ApplyIconView(list, iconSize);
            list.Items.Filter = Matches;
            var largestList = list;
            largestList.SelectionChanged += (_, _) => UpdateSelectionToolbar();
            largestList.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left && largestList.SelectedItem is Row { Tag: FileEntry }) _ = ShowDetails(); };
            AttachNavigationKeys(largestList);
            return Ui.Fill(ExplorerBar().Dock(Dock.Top), list);
        }

        // Vista Pastas estilo Explorer: subpastas primeiro (icone de pasta) e arquivos soltos logo abaixo (selo de extensao).
        var directFiles = DirectFilesOf(node.Path);
        var hasMixed = directFiles.Count > 0;
        var (iw, ih) = Ui.IconDimensions(iconSize, wideBadge: hasMixed);
        var rows = node.Children.Select(c =>
        {
            var advice = StorageAdvisor.Evaluate(c.Path, isDirectory: true, AllowSandboxOverride);
            return new Row
            {
                Title = c.Name,
                Icon = FileIcons.Folder(wideSlot: hasMixed),
                IconWidth = iw,
                IconHeight = ih,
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

        foreach (var f in directFiles.Take(MaxDirectFiles))
        {
            var advice = StorageAdvisor.Evaluate(f.Path, isDirectory: false, AllowSandboxOverride);
            rows.Add(new Row
            {
                Title = Path.GetFileName(f.Path),
                Icon = FileIcons.ForFile(f.Path),
                IconWidth = iw,
                IconHeight = ih,
                Detail = Loc.T("st.short." + advice.Reason),
                Info = ImportanceLabel(advice.Importance),
                InfoForeground = Ui.Brush(ImportanceColor(advice.Importance)),
                InfoWeight = FontWeights.SemiBold,
                SortInfo = (long)advice.Importance,
                Extra = Loc.Date(f.ModifiedUtc),
                Value = Loc.Bytes(f.Size),
                SortExtra = f.ModifiedUtc.Ticks,
                SortValue = f.Size,
                Tag = f,
            });
        }
        if (directFiles.Count > MaxDirectFiles)
        {
            var rest = directFiles.Skip(MaxDirectFiles).ToList();
            rows.Add(new Row
            {
                Title = Loc.T("st.loose"),
                Icon = FileIcons.LooseFiles(),
                IconWidth = iw,
                IconHeight = ih,
                Extra = Loc.Number(rest.Count),
                Value = Loc.Bytes(rest.Sum(x => x.Size)),
                SortExtra = rest.Count,
                SortValue = rest.Sum(x => x.Size),
            });
        }

        list = Ui.List(Loc.T("st.tree"), rows, new Cols("col.folder", detail: ("col.what", 0), info: ("col.safety", 148), extra: ("col.files", 112), value: ("col.size", 112)), multiSelect: true);
        Ui.ApplyIconView(list, iconSize);
        list.Items.Filter = Matches;
        var current = list;
        current.SelectionChanged += (_, _) => UpdateSelectionToolbar();
        current.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left) Enter(); };
        current.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Enter(); e.Handled = true; }
            else if (e.Key == Key.Back && CanGoUp) { GoUp(); e.Handled = true; }
        };
        AttachNavigationKeys(current);
        return Ui.Fill(ExplorerBar().Dock(Dock.Top), current);
    }

    UIElement Types()
    {
        var types = result!.Others;
        if (types.Count == 0) return Ui.Empty(Loc.T("st.noother"), Ui.Button("st.see", Loc.T("st.tree"), () => Switch("st.tree"), "Primario"));
        var summary = $"({Loc.T("kind.other")}: {Loc.Bytes(types.Sum(t => t.Bytes))}, {Loc.T("files", Loc.Number(types.Sum(t => t.Files)))})";
        var (bw, bh) = Ui.IconDimensions(iconSize, wideBadge: true);
        var current = list = Ui.List(Loc.T("st.other"), types.Select(t =>
        {
            var advice = StorageAdvisor.EvaluateType(t, AllowSandboxOverride);
            return new Row
            {
                Title = t.Extension switch { null => Loc.T("st.moretypes"), "" => Loc.T("st.noext"), var e => e },
                Icon = FileIcons.ForExtension(t.Extension),
                IconWidth = bw,
                IconHeight = bh,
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
        Ui.ApplyIconView(current, iconSize);
        current.Items.Filter = Matches;
        current.SelectionChanged += (_, _) =>
        {
            var type = (current.SelectedItem as Row)?.Tag as TypeTotal;
            var hasRow = type is not null;
            var hasFile = hasRow && !string.IsNullOrWhiteSpace(type!.Largest);
            details?.Offer(hasRow && !Shell.Busy);
            gotoBtn?.Offer(hasFile && !Shell.Busy);
            open?.Offer(hasFile && Data.Sandbox is null && !Shell.Busy);
            quarantine?.Offer(hasFile && CanDirectQuarantineItem(type!.Largest, isDir: false));
            deleteBtn?.Offer(hasFile && (CanModifyPath(type!.Largest, isDir: false) || CanAdminDeletePath(type!.Largest)));
        };
        current.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left && current.SelectedItem is Row { Tag: TypeTotal }) _ = ShowDetails(); };
        AttachNavigationKeys(current);
        return Ui.Fill(ExplorerBar(summary).Dock(Dock.Top), current);
    }
}
