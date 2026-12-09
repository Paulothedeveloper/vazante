using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Vazante.App;

/// <param name="Color">Chave do tema para o fundo; null desenha o bloco Livre com linhas horizontais de agua (nunca agrupado).</param>
internal sealed record Tile(string Id, string Name, long Bytes, string? Color, string Ink, Action? Click = null);

/// <summary>
/// Mapa de blocos Atlas de Mares. Retangulos contiguos (sem vao), area estritamente proporcional aos bytes,
/// fronteiras compartilhadas encaixadas em DIP inteiros. >=144x62 mostra nome + bytes; >=104x36 mostra so nome;
/// abaixo disso usa tooltip e nome de automacao, agrupando miudos em Menores.
/// </summary>
internal sealed class Treemap : Panel
{
    readonly List<Tile> tiles;
    readonly Dictionary<string, Button> blocks = [];
    Rect[] area = [];

    public Treemap(IEnumerable<Tile> source, string name)
    {
        AutomationProperties.SetName(this, name);
        tiles = source.Where(t => t.Bytes > 0).OrderByDescending(t => t.Bytes).ToList();
    }

    // Tres niveis prontos (nome + bytes, so nome, mudo): evita reabrir o layout durante Measure.
    Button Block(Tile tile, string? members, int level)
    {
        var key = tile.Id + tile.Bytes + "/" + level;
        if (blocks.TryGetValue(key, out var made)) return made;
        var size = Loc.Bytes(tile.Bytes);

        UIElement? body = null;
        if (level < 2)
        {
            var box = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            box.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var label = Ui.Line(tile.Name, Ui.Small, null, FontWeights.SemiBold);
            box.Children.Add(label);
            if (level == 0)
            {
                box.RowDefinitions.Add(new() { Height = GridLength.Auto });
                var value = Ui.MonoLine(size, Ui.Small, null, FontWeights.Medium);
                value.Margin = new(0, 4, 0, 0);
                Grid.SetRow(value, 1);
                box.Children.Add(value);
            }
            // Texto sobre textura do bloco Livre usa placa opaca na cor-base LivreFundo.
            body = tile.Color is null
                ? new Border
                {
                    Background = Ui.Brush("LivreFundo"),
                    CornerRadius = new(4),
                    Padding = new(8, 4, 8, 4),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = box,
                }
                : box;
        }

        var tip = $"{tile.Name}: {size}" + (members is null ? "" : "\n" + members);
        var button = new Button
        {
            Style = Ui.Style(tile.Color is null ? "BlocoLivre" : "Bloco"),
            Foreground = Ui.Brush(tile.Ink),
            Padding = level == 0 ? new(10, 8, 10, 8) : level == 1 ? new(8, 6, 8, 6) : new(0),
            Content = body,
            ToolTip = tip,
            Tag = tile.Bytes,
        };
        if (tile.Color is not null) button.Background = Ui.Brush(tile.Color);
        AutomationProperties.SetAutomationId(button, tile.Id);
        AutomationProperties.SetName(button, tip);
        button.ToolTipOpening += (_, e) => e.Handled = members is null && level == 0;
        if (tile.Click is { } click) button.Click += (_, _) => click();
        return blocks[key] = button;
    }

    // Os "count" menores (exceto Livre) somados exatamente em Menores.
    List<(Tile Tile, string? Members)> Grouped(int count)
    {
        var small = tiles.Where(t => t.Color is not null).TakeLast(count).ToList();
        var list = tiles.Where(t => !small.Contains(t)).Select(t => (t, (string?)null)).ToList();
        if (small.Count > 0)
            list.Add((new Tile("map.small", Loc.T("map.small"), small.Sum(t => t.Bytes), "CatSmall", "CatInkOnDark",
                (small.FirstOrDefault(t => t.Id != "map.other") ?? small[0]).Click),
                string.Join("\n", small.Select(t => t.Name + ": " + Loc.Bytes(t.Bytes)))));
        return [.. list.OrderByDescending(x => x.Item1.Bytes)];
    }

    protected override Size MeasureOverride(Size available)
    {
        var size = new Size(double.IsInfinity(available.Width) ? 0 : available.Width, double.IsInfinity(available.Height) ? 0 : available.Height);
        var groupable = tiles.Count(t => t.Color is not null);
        // O menor agrupamento em que todo bloco solto se le. O grupo pode ficar mudo: nao engole bloco legivel.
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
            if (area[i].Width >= 144 && area[i].Height >= 62 && Fits(i)) continue;
            Swap(i, tile, members, 1);
            if (area[i].Width >= 104 && area[i].Height >= 36 && Fits(i)) continue;
            Swap(i, tile, members, 2);
            mute |= members is null && tile.Color is not null;
        }
        // O que daria menos de um pixel nao e desenhado.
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
        return area[i].Width >= block.DesiredSize.Width + 2 && area[i].Height >= block.DesiredSize.Height + 2;
    }

    protected override Size ArrangeOverride(Size size)
    {
        for (var i = 0; i < Children.Count; i++) Children[i].Arrange(area[i]);
        return size;
    }

    /// <summary>Retangulos contiguos com fronteiras compartilhadas ajustadas em DIP inteiros sem sobreposicao.</summary>
    static Rect[] Layout(double[] bytes, Size size)
    {
        var cell = new Rect[bytes.Length];
        if (bytes.Length == 0 || size.Width < 1 || size.Height < 1) return cell;
        var root = new Rect(0, 0, Math.Floor(size.Width), Math.Floor(size.Height));
        Split(bytes, cell, 0, bytes.Length, root);
        return cell;
    }

    static void Split(double[] bytes, Rect[] area, int from, int count, Rect space)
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
        var share = total > 0 ? half / total : 0.5;
        var wide = space.Width >= space.Height;
        if (wide)
        {
            var cut = Math.Round(space.X + space.Width * share);
            cut = Math.Clamp(cut, space.X, space.Right);
            Split(bytes, area, from, first, new Rect(space.X, space.Y, cut - space.X, space.Height));
            Split(bytes, area, from + first, count - first, new Rect(cut, space.Y, space.Right - cut, space.Height));
        }
        else
        {
            var cut = Math.Round(space.Y + space.Height * share);
            cut = Math.Clamp(cut, space.Y, space.Bottom);
            Split(bytes, area, from, first, new Rect(space.X, space.Y, space.Width, cut - space.Y));
            Split(bytes, area, from + first, count - first, new Rect(space.X, cut, space.Width, space.Bottom - cut));
        }
    }
}
