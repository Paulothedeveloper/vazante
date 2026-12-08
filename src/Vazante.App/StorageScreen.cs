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

    public override void Shown()
    {
        if (roots is null) _ = LoadRoots();
    }

    async Task LoadRoots()
    {
        roots = await Task.Run(Data.Roots);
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
    Button? enter;

    protected override IEnumerable<UIElement> Toolbar()
    {
        foreach (var root in roots ?? [])
            yield return Ui.Button("scan." + root, Loc.T("st.scan", Short(root)), () => { _ = Scan(root); });
        yield return Ui.Button("st.folder", Loc.T("st.folder"), () => { _ = Pick(); });
        if (result is null) yield break;
        yield return Ui.Tab("st.tree", Loc.T("st.tree"), "st", !largest, () => Switch(false));
        var last = Ui.Tab("st.largest", Loc.T("st.largest"), "st", largest, () => Switch(true));
        last.Margin = new(0, 0, 16, 8); // o respiro fica depois da aba: se a barra quebrar, a linha nova nao entra recuada
        yield return last;
        if (largest) yield break;
        yield return Ui.Button("st.up", Loc.T("st.up"), () => { node = parents.Pop(); Render(); }, enabled: parents.Count > 0);
        yield return enter = Ui.Button("st.enter", Loc.T("st.enter"), Enter, enabled: false);
    }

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
        if (result is null || node is null) return Ui.Empty(Loc.T("st.empty"));
        if (result.Root.Files == 0) return Ui.Empty(Loc.T("st.nothing"));
        var where = Ui.Line($"{node.Path}  ({Loc.Bytes(node.Bytes)}, {Loc.T("files", Loc.Number(node.Files))})", Ui.Small, "Texto2");
        where.Margin = new(0, 0, 0, 8);

        if (largest)
        {
            list = Ui.List(Loc.T("st.largest"), result.Largest.Select(f => new Row
            {
                Title = Path.GetFileName(f.Path),
                Detail = Path.GetDirectoryName(f.Path) ?? "",
                Value = Loc.Bytes(f.Size),
                Extra = Loc.Date(f.ModifiedUtc),
            }).ToList());
            return Ui.Fill(where.Dock(Dock.Top), list);
        }

        var total = Math.Max(node.Bytes, 1);
        var rows = node.Children.Select(c => new Row
        {
            Title = c.Name,
            Value = Loc.Bytes(c.Bytes),
            Extra = Loc.T("files", Loc.Number(c.Files)),
            Fraction = (double)c.Bytes / total,
            Tag = c,
        }).ToList();
        var loose = node.Bytes - node.Children.Sum(c => c.Bytes);
        var looseFiles = node.Files - node.Children.Sum(c => c.Files);
        if (looseFiles > 0)
            rows.Add(new Row { Title = Loc.T("st.loose"), Value = Loc.Bytes(loose), Extra = Loc.T("files", Loc.Number(looseFiles)), Fraction = (double)loose / total });

        list = Ui.List(Loc.T("st.tree"), rows);
        var map = Map(node, loose, list);
        var current = list;
        current.SelectionChanged += (_, _) => { if (enter is not null) enter.IsEnabled = current.SelectedItem is Row { Tag: DirNode }; };
        current.MouseDoubleClick += (_, _) => Enter();
        current.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Enter();
            else if (e.Key == Key.Back && parents.Count > 0) { node = parents.Pop(); Render(); Shell.Focus("list"); }
            else return;
            e.Handled = true;
        };
        // Aviso com detalhes ocupa o lugar do mapa: a lista nao pode ficar espremida.
        return Notice?.Details is null ? Ui.Fill(where.Dock(Dock.Top), map.Dock(Dock.Top), current) : Ui.Fill(where.Dock(Dock.Top), current);
    }

    static readonly (string Color, string Ink)[] Shades = [("Ambar", "Tinta"), ("Musgo", "Texto"), ("Cobre", "Tinta"), ("Salvia", "Tinta"), ("Areia", "Tinta"), ("Capim", "Tinta")];

    // As maiores pastas em blocos; clicar marca a linha da lista e entra na pasta.
    Treemap Map(DirNode folder, long loose, ListBox rows)
    {
        var biggest = folder.Children.OrderByDescending(c => c.Bytes).ToList();
        var tiles = biggest.Take(Shades.Length).Select((c, i) => new Tile("map." + i, c.Name, c.Bytes, Shades[i].Color, Shades[i].Ink, () =>
        {
            rows.SelectedItem = rows.Items.Cast<Row>().First(r => ReferenceEquals(r.Tag, c));
            Enter();
        })).ToList();
        tiles.Add(new("map.rest", Loc.T("st.rest"), biggest.Skip(Shades.Length).Sum(c => c.Bytes), "Realce", "Texto"));
        tiles.Add(new("map.loose", Loc.T("st.loose"), loose, "Borda", "Texto"));
        return new Treemap(tiles, Loc.T("st.map", folder.Name), compact: true) { Height = 132, Margin = new(0, 0, 0, 8) };
    }
}
