using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Vazante.App;

/// <param name="Color">Chave do tema para o fundo; null desenha a hachura arquitetonica (livre, nunca agrupado).</param>
internal sealed record Tile(string Id, string Name, long Bytes, string? Color, string Ink, Action? Click = null);

/// <summary>
/// Mapa de blocos cartografico. A area visivel e proporcional aos bytes, sempre. Os miudos que nao cabem com o proprio
/// texto viram um bloco "Itens menores" com a soma; se nem assim couber, o bloco fica sem texto (so a dica).
/// </summary>
internal sealed class Treemap : Panel
{
    const double Gap = 3;
    readonly List<Tile> tiles;
    readonly double totalBytes;
    readonly Dictionary<string, Button> blocks = [];
    Rect[] area = [];

    public Treemap(IEnumerable<Tile> source, string name)
    {
        AutomationProperties.SetName(this, name);
        tiles = source.Where(t => t.Bytes > 0).OrderByDescending(t => t.Bytes).ToList();
        totalBytes = Math.Max(tiles.Sum(t => (double)t.Bytes), 1);
    }

    // Tres blocos prontos (texto normal + %, menor sem %, nenhum): mexer na fonte ou visibilidade durante a medida reabre o layout sem fim.
    Button Block(Tile tile, string? members, int level)
    {
        var key = tile.Id + tile.Bytes + "/" + level;
        if (blocks.TryGetValue(key, out var made)) return made;
        var size = Loc.Bytes(tile.Bytes);
        var pct = (int)Math.Round(tile.Bytes * 100.0 / totalBytes);
        var pctText = pct >= 1 ? $"{pct}%" : "<1%";

        var label = Ui.Line(tile.Name, level > 0 ? Ui.Small : Ui.Body, null, FontWeights.Bold);
        var value = Ui.MonoLine(size, level > 0 ? Ui.Small : Ui.Block, null, FontWeights.Bold);
        value.VerticalAlignment = VerticalAlignment.Bottom;
        label.VerticalAlignment = VerticalAlignment.Top;

        UIElement header;
        if (level == 0)
        {
            var share = Ui.MonoLine(pctText, Ui.Small, null, FontWeights.Bold);
            share.VerticalAlignment = VerticalAlignment.Top;
            share.Margin = new(10, 1, 0, 0);
            header = Ui.Fill(share.Dock(Dock.Right), label);
        }
        else header = label;

        var content = new Grid
        {
            HorizontalAlignment = level == 0 ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        if (level > 0) content.MaxWidth = 136;
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(header);
        Grid.SetRow(value, 1);
        content.Children.Add(value);

        var tip = $"{tile.Name}: {size} ({pctText})" + (members is null ? "" : "\n" + members);
        var button = new Button
        {
            Style = Ui.Style(tile.Color is null ? "BlocoLivre" : "Bloco"),
            Foreground = Ui.Brush(tile.Ink),
            // Sem texto, sem recheio: o bloco desenha exatamente o retangulo que os bytes dao.
            Padding = level == 0 ? new(10, 8, 10, 8) : level == 1 ? new(6, 4, 6, 4) : new(0),
            Content = level < 2 ? content : null,
            ToolTip = tip,
            Tag = tile.Bytes,
        };
        if (tile.Color is not null) button.Background = Ui.Brush(tile.Color);
        AutomationProperties.SetAutomationId(button, tile.Id);
        AutomationProperties.SetName(button, tip);
        // Com o texto a mostra, a dica so repetiria o que se le.
        button.ToolTipOpening += (_, e) => e.Handled = members is null && level < 2;
        if (tile.Click is { } click) button.Click += (_, _) => click();
        return blocks[key] = button;
    }

    // Os "count" menores (menos o livre) somados num bloco so.
    List<(Tile Tile, string? Members)> Grouped(int count)
    {
        var small = tiles.Where(t => t.Color is not null).TakeLast(count).ToList();
        var list = tiles.Where(t => !small.Contains(t)).Select(t => (t, (string?)null)).ToList();
        if (small.Count > 0)
            list.Add((new Tile("map.small", Loc.T("map.small"), small.Sum(t => t.Bytes), "CatSmall", "Texto", (small.FirstOrDefault(t => t.Id != "map.other") ?? small[0]).Click),
                string.Join("\n", small.Select(t => t.Name + ": " + Loc.Bytes(t.Bytes)))));
        return [.. list.OrderByDescending(x => x.Item1.Bytes)];
    }

    protected override Size MeasureOverride(Size available)
    {
        var size = new Size(double.IsInfinity(available.Width) ? 0 : available.Width, double.IsInfinity(available.Height) ? 0 : available.Height);
        var groupable = tiles.Count(t => t.Color is not null);
        // O menor agrupamento em que todo bloco solto se le. O grupo pode ficar mudo: nao se engole um bloco legivel por causa dele.
        for (var count = 0; Try(count, size) && count < groupable; count = Math.Max(count + 1, 2)) { }
        return size;
    }

    /// <summary>Monta o mapa com os "count" menores agrupados; diz se algum bloco solto ficou sem texto.</summary>
    bool Try(int count, Size size)
    {
        var shown = Grouped(count);
        Children.Clear();
        foreach (var (tile, members) in shown) Children.Add(Block(tile, members, 0));
        area = Layout(shown.Select(x => (double)x.Tile.Bytes).ToArray(), size);
        var mute = false;
        for (var i = 0; i < shown.Count; i++)
        {
            var (tile, members) = shown[i];
            if (Fits(i)) continue;
            Swap(i, tile, members, 1);
            if (Fits(i)) continue;
            Swap(i, tile, members, 2);
            mute |= members is null && tile.Color is not null;
        }
        // O que daria menos de um pixel nao e desenhado: um botao invisivel nao serve para ninguem.
        var drawn = area.Select((r, i) => r.Width >= 1 && r.Height >= 1 ? i : -1).Where(i => i >= 0).ToList();
        for (var i = Children.Count - 1; i >= 0; i--)
            if (!drawn.Contains(i)) Children.RemoveAt(i);
        area = [.. drawn.Select(i => area[i])];
        for (var i = 0; i < Children.Count; i++) Children[i].Measure(area[i].Size);
        return mute;
    }

    void Swap(int i, Tile tile, string? members, int level)
    {
        Children.RemoveAt(i);
        Children.Insert(i, Block(tile, members, level));
    }

    bool Fits(int i)
    {
        var block = Children[i];
        block.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        return area[i].Width >= block.DesiredSize.Width && area[i].Height >= block.DesiredSize.Height;
    }

    protected override Size ArrangeOverride(Size size)
    {
        for (var i = 0; i < Children.Count; i++) Children[i].Arrange(area[i]);
        return size;
    }

    /// <summary>Retangulos visiveis (ja sem o vao). O vao rouba mais dos blocos finos: o peso e corrigido ate a area bater.</summary>
    static Rect[] Layout(double[] bytes, Size size)
    {
        var weight = (double[])bytes.Clone();
        var cell = new Rect[bytes.Length];
        var seen = new Rect[bytes.Length];
        if (bytes.Length == 0) return seen;
        for (var pass = 0; pass < 60; pass++)
        {
            // Sobra de meio vao em cada lado: as bordas do mapa ficam alinhadas com o resto da tela.
            Split(bytes, weight, cell, 0, bytes.Length, new Rect(-Gap / 2, -Gap / 2, size.Width + Gap, size.Height + Gap));
            for (var i = 0; i < bytes.Length; i++)
                seen[i] = new Rect(cell[i].X + Gap / 2, cell[i].Y + Gap / 2, Math.Max(0, cell[i].Width - Gap), Math.Max(0, cell[i].Height - Gap));
            double total = seen.Sum(r => r.Width * r.Height), sum = bytes.Sum();
            for (var i = 0; i < bytes.Length; i++)
                weight[i] *= Math.Clamp(bytes[i] / sum * total / Math.Max(seen[i].Width * seen[i].Height, 1), 0.8, 1.25);
        }
        return seen;
    }

    // Divide ao meio, cortando o lado mais comprido. A particao segue os bytes (fica estavel); a posicao do corte, o peso.
    static void Split(double[] bytes, double[] weight, Rect[] area, int from, int count, Rect space)
    {
        if (count == 1)
        {
            area[from] = space;
            return;
        }
        double total = 0, half = 0;
        for (var i = from; i < from + count; i++) total += bytes[i];
        var first = 0;
        while (first < count - 1 && (first == 0 || half + bytes[from + first] <= total / 2)) half += bytes[from + first++];
        double near = 0, all = 0;
        for (var i = 0; i < count; i++)
        {
            all += weight[from + i];
            if (i < first) near += weight[from + i];
        }
        var share = near / all;
        var wide = space.Width >= space.Height;
        var a = wide ? new Rect(space.X, space.Y, space.Width * share, space.Height) : new Rect(space.X, space.Y, space.Width, space.Height * share);
        var b = wide ? new Rect(space.X + a.Width, space.Y, space.Width - a.Width, space.Height) : new Rect(space.X, space.Y + a.Height, space.Width, space.Height - a.Height);
        Split(bytes, weight, area, from, first, a);
        Split(bytes, weight, area, from + first, count - first, b);
    }
}
