using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Vazante.Core;

namespace Vazante.App;

internal sealed class StorageScreen(Shell shell) : Screen(shell)
{
    const int Depth = 4;
    public override string Id => "storage";

    ScanResult? result;
    readonly Stack<DirNode> parents = new();
    DirNode? node;
    string view = "st.tree";
    string filter = "";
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
    Button? enter, up, open, quarantine;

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

    // O que ver e o que fazer numa linha so: botoes escondidos nao deixam faixa vazia.
    protected override IEnumerable<UIElement> Tabs()
    {
        if (result is null) yield break;
        foreach (var id in new[] { "st.tree", "st.largest", "st.other" })
            yield return Ui.Tab(id, Loc.T(id), "st", view == id, () => Switch(id), "Modo");
        if (!Listing || Error is not null) yield break;
        var box = Ui.Search(Loc.T("filter.list"), filter, text =>
        {
            filter = text;
            if (list is not null) list.Items.Filter = Matches;
        });
        box.Width = 200;
        box.Margin = new(12, 0, 8, 8);
        yield return box;
        var again = Ui.Button("refresh", Loc.T("refresh"), () => { _ = Scan(result.Root.Path); });
        again.Margin = new(0, 0, 8, 8);
        again.VerticalAlignment = VerticalAlignment.Top;
        yield return again;
        if (view == "st.other")
        {
            yield return open = Ui.Button("st.open", Loc.T("st.open"), Explore);
            open.VerticalAlignment = VerticalAlignment.Top;
            open.Offer(false);
        }
        if (view == "st.largest")
        {
            yield return open = Ui.Button("st.open", Loc.T("st.open"), Explore);
            open.VerticalAlignment = VerticalAlignment.Top;
            open.Offer(false);
            yield return quarantine = Ui.Button("st.quarantine", Loc.T("st.quarantine"), () => { _ = QuarantineLargest(); });
            quarantine.VerticalAlignment = VerticalAlignment.Top;
            quarantine.Offer(false);
        }
        if (view != "st.tree") yield break;
        yield return up = Ui.Button("st.up", Loc.T("st.up"), () => { node = parents.Pop(); Render(); });
        up.VerticalAlignment = VerticalAlignment.Top;
        up.Offer(parents.Count > 0);
        yield return enter = Ui.Button("st.enter", Loc.T("st.enter"), Enter);
        enter.VerticalAlignment = VerticalAlignment.Top;
        enter.Offer(false);
        yield return open = Ui.Button("st.open", Loc.T("st.open"), Explore);
        open.VerticalAlignment = VerticalAlignment.Top;
        open.Offer(false);
    }

    Button Folder(string? style = null) => Ui.Button("st.folder", Loc.T("st.folder"), () => { _ = Pick(); }, style);

    static string Short(string root) => root.Length <= 3 ? root : Path.GetFileName(PathUtil.Normalize(root));

    void Switch(string value)
    {
        view = value;
        Shell.Dispatcher.BeginInvoke(Swap);
    }

    bool Matches(object item) => string.IsNullOrWhiteSpace(filter)
        || (item is Row r && (r.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || r.Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase)));

    void Explore()
    {
        if (list?.SelectedItem is Row { Tag: TypeTotal type }) Ui.Explore(Data, Path.GetDirectoryName(type.Largest));
        else if (list?.SelectedItem is Row { Tag: FileEntry file }) Ui.Explore(Data, Path.GetDirectoryName(file.Path));
        else if (list?.SelectedItem is Row { Tag: DirNode dir }) Ui.Explore(Data, dir.Path);
    }

    async Task QuarantineLargest()
    {
        if (list?.SelectedItem is not Row { Tag: FileEntry file } || result is null) return;
        if (Data.Sandbox is null && KnownLocations.IsProtectedSystemPath(file.Path))
        {
            Notice = new(() => Loc.T("error", Loc.Reason("pasta protegida")), Failed: true);
            Render();
            return;
        }
        var name = Path.GetFileName(file.Path);
        if (!await Shell.Confirm(() => Loc.T("st.quarantine.title", name),
            () => Ui.Wrap(Loc.T("st.quarantine.body", name, Loc.Bytes(file.Size))), "cl.confirm.go")) return;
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
        if (result is null || node is null) return Ui.Empty(Loc.T("st.empty"), Folder("Primario"));
        if (result.Root.Files == 0) return Ui.Empty(Loc.T("st.nothing"), Folder("Primario"));
        var where = Ui.MonoLine($"{node.Path}  ({Loc.Bytes(node.Bytes)}, {Loc.T("files", Loc.Number(node.Files))})", Ui.Small, "Texto2");
        where.Margin = new(0, 0, 0, 8);

        if (view == "st.other") return Types(where);

        if (view == "st.largest")
        {
            list = Ui.List(Loc.T("st.largest"), result.Largest.Select(f => new Row
            {
                Title = Path.GetFileName(f.Path),
                Detail = Path.GetRelativePath(result.Root.Path, Path.GetDirectoryName(f.Path) ?? f.Path),
                Value = Loc.Bytes(f.Size),
                Extra = Loc.Date(f.ModifiedUtc),
                SortExtra = f.ModifiedUtc.Ticks,
                SortValue = f.Size,
                Tag = f,
            }).ToList(), new Cols("col.name", detail: ("col.folder", 0), extra: ("col.modified", 160), value: ("col.size", 116)));
            list.Items.Filter = Matches;
            var largestList = list;
            largestList.SelectionChanged += (_, _) =>
            {
                var file = (largestList.SelectedItem as Row)?.Tag as FileEntry?;
                open?.Offer(file is not null && Data.Sandbox is null && !Shell.Busy);
                var canQ = file is { } fe && !Shell.Busy && (Data.Sandbox is not null || !KnownLocations.IsProtectedSystemPath(fe.Path));
                quarantine?.Offer(canQ);
            };
            return Ui.Fill(where.Dock(Dock.Top), list);
        }

        var rows = node.Children.Select(c => new Row
        {
            Title = c.Name,
            Info = Loc.Number(c.Files),
            InfoFont = Ui.Mono,
            Value = Loc.Bytes(c.Bytes),
            SortInfo = c.Files,
            SortValue = c.Bytes,
            Tag = c,
        }).ToList();
        var loose = node.Bytes - node.Children.Sum(c => c.Bytes);
        var looseFiles = node.Files - node.Children.Sum(c => c.Files);
        if (looseFiles > 0)
            rows.Add(new Row { Title = Loc.T("st.loose"), Info = Loc.Number(looseFiles), InfoFont = Ui.Mono, Value = Loc.Bytes(loose), SortInfo = looseFiles, SortValue = loose });

        list = Ui.List(Loc.T("st.tree"), rows, new Cols("col.folder", info: ("col.files", 128), value: ("col.size", 120)));
        list.Items.Filter = Matches;
        var current = list;
        current.SelectionChanged += (_, _) =>
        {
            var isDir = current.SelectedItem is Row { Tag: DirNode };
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
        var current = list = Ui.List(Loc.T("st.other"), types.Select(t => new Row
        {
            Title = t.Extension switch { null => Loc.T("st.moretypes"), "" => Loc.T("st.noext"), var e => e },
            Detail = Path.GetFileName(t.Largest),
            Info = Loc.Number(t.Files),
            InfoFont = Ui.Mono,
            Value = Loc.Bytes(t.Bytes),
            SortInfo = t.Files,
            SortValue = t.Bytes,
            Tag = t,
        }).ToList(), new Cols("col.type", detail: ("col.largest", 0), info: ("col.files", 120), value: ("col.size", 112)));
        current.Items.Filter = Matches;
        // Explorer fica desligado no modo de teste, como na Limpeza.
        current.SelectionChanged += (_, _) => { open?.Offer(current.SelectedItem is Row && Data.Sandbox is null); };
        return Ui.Fill(where.Dock(Dock.Top), current);
    }
}
