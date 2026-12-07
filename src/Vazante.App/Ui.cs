using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Vazante.App;

/// <summary>Linha de qualquer lista (classe, para a selecao ser por referencia).</summary>
internal sealed class Row
{
    public required string Title { get; init; }
    public string Detail { get; init; } = "";
    public string Value { get; init; } = "";
    public string Extra { get; init; } = "";
    public double Fraction { get; init; } = -1;
    public object? Tag { get; init; }
    public bool HasDetail => Detail.Length > 0;
    public bool HasBar => Fraction >= 0;
    /// <summary>Nome de automacao do item.</summary>
    public override string ToString() => string.Join(", ", new[] { Title, Detail, Value, Extra }.Where(s => s.Length > 0));
}

internal static class Ui
{
    /// <summary>Escala tipografica. Nada abaixo de <see cref="Small"/>.</summary>
    public const double Small = 15, Body = 17, Lead = 19, Block = 26, Title = 38, Figure = 56;

    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    /// <summary>Uma linha; se nao couber, reticencias e o texto inteiro na dica.</summary>
    public static TextBlock Line(string text, double size = Body, string? color = "Texto", FontWeight? weight = null)
    {
        var line = new TextBlock { Text = text, ToolTip = text, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = size };
        if (color is not null) line.Foreground = Brush(color); // null: herda (blocos coloridos)
        if (weight is { } w) line.FontWeight = w;
        return line;
    }

    public static TextBlock Wrap(string text, double size = Body, string color = "Texto") => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        FontSize = size,
        Foreground = Brush(color),
    };

    public static Button Button(string id, string text, Action click, string? style = null, bool enabled = true)
    {
        var button = new Button { Content = text, IsEnabled = enabled };
        if (style is not null) button.Style = Style(style);
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    public static RadioButton Tab(string id, string text, string group, bool selected, Action select, string style = "Aba")
    {
        var tab = new RadioButton { Content = text, GroupName = group, IsChecked = selected, Style = Style(style) };
        AutomationProperties.SetAutomationId(tab, id);
        AutomationProperties.SetName(tab, text);
        // Mesma margem dos botoes, senao a aba fica em outra linha de base na barra.
        if (style == "Aba") tab.Margin = new(0, 0, 8, 8);
        tab.Checked += (_, _) => select();
        return tab;
    }

    public static ListBox List(string name, IReadOnlyList<Row> rows, bool checks = false)
    {
        var list = new ListBox { ItemsSource = rows.ToList(), SelectionMode = checks ? SelectionMode.Multiple : SelectionMode.Single };
        if (checks) list.ItemContainerStyle = Style("Marcavel");
        AutomationProperties.SetAutomationId(list, "list");
        AutomationProperties.SetName(list, name);
        return list;
    }

    public static IEnumerable<T> Selected<T>(this ListBox list) => list.SelectedItems.Cast<Row>().Select(r => (T)r.Tag!);

    public static TextBox Search(string label, string value, Action<string> changed)
    {
        var box = new TextBox { Text = value, Width = 240, Margin = new(0, 0, 8, 8), ToolTip = label, Tag = label };
        AutomationProperties.SetAutomationId(box, "search");
        AutomationProperties.SetName(box, label);
        box.TextChanged += (_, _) => changed(box.Text);
        return box;
    }

    public static Path Logo(double width, string color = "Ambar", string geometry = "Logo") => new()
    {
        Data = (Geometry)Application.Current.Resources[geometry],
        Stroke = Brush(color),
        StrokeThickness = width * 0.15,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        Width = width,
        Height = width * 0.85,
        Stretch = Stretch.Uniform,
    };

    /// <summary>Estado vazio: o simbolo e a frase que diz o que fazer.</summary>
    public static UIElement Empty(string text)
    {
        var panel = new StackPanel { Margin = new(0, 32, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 480 };
        var mark = Logo(64, "Musgo");
        mark.Margin = new(0, 0, 0, 16);
        panel.Children.Add(mark);
        var message = Wrap(text, Lead, "Texto2");
        message.TextAlignment = TextAlignment.Center;
        panel.Children.Add(message);
        return panel;
    }

    /// <summary>Esqueleto da lista: mesmas caixas das linhas reais, sem texto.</summary>
    public static UIElement Skeleton(bool animate)
    {
        var stack = new StackPanel();
        for (var i = 0; i < 3; i++)
        {
            var row = new Border { Background = Brush("Painel"), CornerRadius = new(8), Height = 56, Margin = new(0, 0, 0, 4), Padding = new(16, 0, 16, 0) };
            row.Child = new Border { Background = Brush("Realce"), CornerRadius = new(4), Height = 12, Width = 280 - i * 56, HorizontalAlignment = HorizontalAlignment.Left };
            stack.Children.Add(row);
        }
        if (animate) stack.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.5, TimeSpan.FromMilliseconds(900)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
        return stack;
    }

    /// <summary>Entrada padrao (180 ms, ease-out). Sem animacao quando o Windows pede para reduzir.</summary>
    public static void Enter(UIElement element, bool animate, double from = 8)
    {
        if (!animate) return;
        var move = new TranslateTransform();
        element.RenderTransform = move;
        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
    }

    public static T Dock<T>(this T element, Dock side) where T : UIElement
    {
        DockPanel.SetDock(element, side);
        return element;
    }

    public static DockPanel Fill(params UIElement[] children)
    {
        var panel = new DockPanel();
        foreach (var c in children) panel.Children.Add(c);
        return panel;
    }
}

/// <param name="Color">Chave do tema para o fundo; null desenha o contorno tracejado (livre).</param>
internal sealed record Tile(string Id, string Name, long Bytes, string? Color, string Ink, Action? Click = null);

/// <summary>
/// Mapa de blocos: a area segue o tamanho. Bloco pequeno demais para o proprio texto ganha um piso, entao
/// o numero escrito e a medida exata e a area e a aproximacao.
/// </summary>
internal sealed class Treemap : Panel
{
    const double Gap = 6;
    readonly List<double> weights = [];

    public Treemap(IEnumerable<Tile> tiles, string name, bool compact = false)
    {
        AutomationProperties.SetName(this, name);
        foreach (var tile in tiles.Where(t => t.Bytes > 0).OrderByDescending(t => t.Bytes))
        {
            weights.Add(tile.Bytes);
            Children.Add(Block(tile, compact));
        }
    }

    static FrameworkElement Block(Tile tile, bool compact)
    {
        var size = Loc.Bytes(tile.Bytes);
        var label = Ui.Line(tile.Name, compact ? Ui.Small : Ui.Body, null, FontWeights.Bold);
        var value = Ui.Line(size, compact ? Ui.Body : Ui.Block, null, FontWeights.ExtraBold);
        value.VerticalAlignment = VerticalAlignment.Bottom;
        label.VerticalAlignment = VerticalAlignment.Top;
        var content = new Grid { MaxWidth = compact ? 120 : 128, HorizontalAlignment = HorizontalAlignment.Left };
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(label);
        Grid.SetRow(value, 1);
        content.Children.Add(value);

        var padding = new Thickness(compact ? 8 : 12);
        var tip = tile.Name + ": " + size;
        if (tile.Click is null)
        {
            var still = new Border
            {
                Background = tile.Color is null ? null : Ui.Brush(tile.Color),
                BorderBrush = Ui.Brush("Musgo"),
                BorderThickness = new(tile.Color is null ? 3 : 0),
                CornerRadius = new(8),
                Padding = padding,
                Child = content,
                ToolTip = tip,
            };
            System.Windows.Documents.TextElement.SetForeground(still, Ui.Brush(tile.Ink));
            return still;
        }
        var button = new Button
        {
            Style = Ui.Style(tile.Color is null ? "BlocoLivre" : "Bloco"),
            Foreground = Ui.Brush(tile.Ink),
            Padding = padding,
            Content = content,
            ToolTip = tip,
        };
        if (tile.Color is not null) button.Background = Ui.Brush(tile.Color);
        AutomationProperties.SetAutomationId(button, tile.Id);
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => tile.Click();
        return button;
    }

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement child in Children) child.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        return new(double.IsInfinity(available.Width) ? 0 : available.Width, double.IsInfinity(available.Height) ? 0 : available.Height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (Children.Count == 0) return size;
        var weight = weights.ToArray();
        var area = new Rect[weight.Length];
        for (var pass = 0; ; pass++)
        {
            // Sobra de meio Gap em cada lado: as bordas do mapa ficam alinhadas com o resto da tela.
            Split(weight, area, 0, weight.Length, new Rect(-Gap / 2, -Gap / 2, size.Width + Gap, size.Height + Gap));
            var fits = true;
            for (var i = 0; i < weight.Length; i++)
            {
                var need = Children[i].DesiredSize;
                if (area[i].Width - Gap >= need.Width && area[i].Height - Gap >= need.Height) continue;
                weight[i] *= 1.15;
                fits = false;
            }
            if (fits) break;
            // Quando o corte ao meio nao consegue dar a cada bloco o tamanho do texto, empilha em faixas.
            if (pass == 60) { Rows(size, area); break; }
        }
        for (var i = 0; i < Children.Count; i++)
        {
            var r = area[i];
            Children[i].Arrange(new Rect(r.X + Gap / 2, r.Y + Gap / 2, Math.Max(0, r.Width - Gap), Math.Max(0, r.Height - Gap)));
        }
        return size;
    }

    // Faixas em ordem de tamanho: altura e largura pelo peso, nunca menores que o texto.
    void Rows(Size size, Rect[] area)
    {
        var widest = Children.Cast<UIElement>().Max(c => c.DesiredSize.Width) + Gap;
        var perRow = Math.Clamp((int)((size.Width + Gap) / widest), 1, area.Length);
        var rows = Enumerable.Range(0, area.Length).Chunk(perRow).ToList();
        var heights = Share(rows.Select(r => r.Sum(i => weights[i])).ToArray(),
            rows.Select(r => r.Max(i => Children[i].DesiredSize.Height) + Gap).ToArray(), size.Height + Gap);
        var y = -Gap / 2;
        for (var r = 0; r < rows.Count; r++)
        {
            var widths = Share(rows[r].Select(i => weights[i]).ToArray(), rows[r].Select(i => Children[i].DesiredSize.Width + Gap).ToArray(), size.Width + Gap);
            var x = -Gap / 2;
            for (var k = 0; k < rows[r].Length; k++)
            {
                area[rows[r][k]] = new Rect(x, y, widths[k], heights[r]);
                x += widths[k];
            }
            y += heights[r];
        }
    }

    // Reparte "total" pelo peso; quem ficaria abaixo do minimo fica com o minimo.
    static double[] Share(double[] weight, double[] least, double total)
    {
        var result = new double[weight.Length];
        var floored = new bool[weight.Length];
        while (true)
        {
            var left = total - Enumerable.Range(0, weight.Length).Where(i => floored[i]).Sum(i => least[i]);
            var open = Enumerable.Range(0, weight.Length).Where(i => !floored[i]).Sum(i => weight[i]);
            var changed = false;
            for (var i = 0; i < weight.Length; i++)
            {
                result[i] = floored[i] ? least[i] : Math.Max(left, 0) * weight[i] / open;
                if (!floored[i] && result[i] < least[i]) floored[i] = changed = true;
            }
            if (!changed) return result;
        }
    }

    // Divide ao meio pelo peso, cortando sempre o lado mais comprido.
    static void Split(double[] weight, Rect[] area, int from, int count, Rect space)
    {
        if (count == 1)
        {
            area[from] = space;
            return;
        }
        double total = 0, half = 0;
        for (var i = from; i < from + count; i++) total += weight[i];
        var first = 0;
        while (first < count - 1 && (first == 0 || half + weight[from + first] <= total / 2)) half += weight[from + first++];
        var share = half / total;
        var wide = space.Width >= space.Height;
        var a = wide ? new Rect(space.X, space.Y, space.Width * share, space.Height) : new Rect(space.X, space.Y, space.Width, space.Height * share);
        var b = wide ? new Rect(space.X + a.Width, space.Y, space.Width - a.Width, space.Height) : new Rect(space.X, space.Y + a.Height, space.Width, space.Height - a.Height);
        Split(weight, area, from, first, a);
        Split(weight, area, from + first, count - first, b);
    }
}
