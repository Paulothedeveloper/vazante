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
    bool largest;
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
    Button? enter, up;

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
        yield return Ui.Tab("st.tree", Loc.T("st.tree"), "st", !largest, () => Switch(false));
        yield return Ui.Tab("st.largest", Loc.T("st.largest"), "st", largest, () => Switch(true));
        if (!Listing || Error is not null) yield break;
        var again = Ui.Button("refresh", Loc.T("refresh"), () => { _ = Scan(result.Root.Path); });
        again.Margin = new(16, 0, 8, 0);
        again.VerticalAlignment = VerticalAlignment.Top;
        yield return again;
        if (largest) yield break;
        yield return up = Ui.Button("st.up", Loc.T("st.up"), () => { node = parents.Pop(); Render(); });
        up.VerticalAlignment = VerticalAlignment.Top;
        up.Offer(parents.Count > 0);
        yield return enter = Ui.Button("st.enter", Loc.T("st.enter"), Enter);
        enter.VerticalAlignment = VerticalAlignment.Top;
        enter.Offer(false);
    }

    Button Folder(string? style = null) => Ui.Button("st.folder", Loc.T("st.folder"), () => { _ = Pick(); }, style);

    static string Short(string root) => root.Length <= 3 ? root : Path.GetFileName(PathUtil.Normalize(root));

    void Switch(bool value)
    {
        largest = value;
        Shell.Dispatcher.BeginInvoke(Swap);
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
        var where = Ui.Line($"{node.Path}  ({Loc.Bytes(node.Bytes)}, {Loc.T("files", Loc.Number(node.Files))})", Ui.Small, "Texto2");
        where.Margin = new(0, 0, 0, 8);

        if (largest)
        {
            list = Ui.List(Loc.T("st.largest"), result.Largest.Select(f => new Row
            {
                Title = Path.GetFileName(f.Path),
                Detail = Path.GetRelativePath(result.Root.Path, Path.GetDirectoryName(f.Path) ?? f.Path),
                Value = Loc.Bytes(f.Size),
                Extra = Loc.Date(f.ModifiedUtc),
            }).ToList(), new Cols("col.name", detail: ("col.folder", 0), extra: ("col.modified", 152), value: ("col.size", 104)));
            return Ui.Fill(where.Dock(Dock.Top), list);
        }

        var rows = node.Children.Select(c => new Row
        {
            Title = c.Name,
            Info = Loc.Number(c.Files),
            Value = Loc.Bytes(c.Bytes),
            Tag = c,
        }).ToList();
        var loose = node.Bytes - node.Children.Sum(c => c.Bytes);
        var looseFiles = node.Files - node.Children.Sum(c => c.Files);
        if (looseFiles > 0)
            rows.Add(new Row { Title = Loc.T("st.loose"), Info = Loc.Number(looseFiles), Value = Loc.Bytes(loose) });

        list = Ui.List(Loc.T("st.tree"), rows, new Cols("col.folder", info: ("col.files", 120), value: ("col.size", 112)));
        var current = list;
        current.SelectionChanged += (_, _) => { enter?.Offer(current.SelectedItem is Row { Tag: DirNode }); };
        current.MouseDoubleClick += (_, _) => Enter();
        current.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Enter();
            else if (e.Key == Key.Back && parents.Count > 0) { node = parents.Pop(); Render(); Shell.Focus("list"); }
            else return;
            e.Handled = true;
        };
        return Ui.Fill(where.Dock(Dock.Top), current);
    }
}
