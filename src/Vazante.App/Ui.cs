using System.Globalization;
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
    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>Uma linha; se nao couber, reticencias e o texto inteiro na dica.</summary>
    public static TextBlock Line(string text, double size = 13, string color = "Texto", FontWeight? weight = null) => new()
    {
        Text = text,
        ToolTip = text,
        TextTrimming = TextTrimming.CharacterEllipsis,
        FontSize = size,
        Foreground = Brush(color),
        FontWeight = weight ?? FontWeights.Normal,
    };

    public static TextBlock Wrap(string text, double size = 13, string color = "Texto") => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        FontSize = size,
        Foreground = Brush(color),
    };

    public static Button Button(string id, string text, Action click, string? style = null, bool enabled = true)
    {
        var button = new Button { Content = text, IsEnabled = enabled };
        if (style is not null) button.Style = (Style)Application.Current.Resources[style];
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    public static RadioButton Tab(string id, string text, string group, bool selected, Action select, string style = "Aba")
    {
        var tab = new RadioButton { Content = text, GroupName = group, IsChecked = selected, Style = (Style)Application.Current.Resources[style] };
        AutomationProperties.SetAutomationId(tab, id);
        AutomationProperties.SetName(tab, text);
        // Mesma margem dos botoes, senao a aba fica em outra linha de base na barra.
        if (style == "Aba") tab.Margin = new(0, 0, 0, 8);
        tab.Checked += (_, _) => select();
        return tab;
    }

    public static ListBox List(string name, IReadOnlyList<Row> rows, bool checks = false)
    {
        var list = new ListBox { ItemsSource = rows.ToList(), SelectionMode = checks ? SelectionMode.Multiple : SelectionMode.Single };
        if (checks) list.ItemContainerStyle = (Style)Application.Current.Resources["Marcavel"];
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

    /// <summary>Estado vazio.</summary>
    public static UIElement Empty(string text)
    {
        var panel = new StackPanel { Margin = new(0, 24, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 480 };
        panel.Children.Add(new Path
        {
            Data = (Geometry)Application.Current.Resources["Logo"],
            Stroke = Brush("Linha"),
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 48,
            Height = 48,
            Stretch = Stretch.Uniform,
            Margin = new(0, 0, 0, 12),
        });
        var message = Wrap(text, color: "Texto2");
        message.TextAlignment = TextAlignment.Center;
        panel.Children.Add(message);
        return panel;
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

    public static FormattedText Text(Visual visual, string text, Brush brush, double size = 12) => new(text, Loc.Culture, FlowDirection.LeftToRight,
        new Typeface((FontFamily)Application.Current.Resources["Plex"], FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
        size, brush, VisualTreeHelper.GetDpi(visual).PixelsPerDip);
}

/// <summary>Nivel d'agua contra uma regua de profundidade.</summary>
internal sealed class Tide : FrameworkElement
{
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(double), typeof(Tide), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Level { get => (double)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }

    public Tide(double level, string name, bool animate)
    {
        Width = 152;
        Height = 180;
        var target = Math.Clamp(level, 0, 1);
        Level = target;
        if (animate) BeginAnimation(LevelProperty, new DoubleAnimation(0, target, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        AutomationProperties.SetName(this, name);
    }

    protected override void OnRender(DrawingContext dc)
    {
        const double ruler = 36;
        var muted = Ui.Brush("Texto2");
        var line = new Pen(Ui.Brush("Linha"), 1);
        var body = new Rect(ruler, 8, ActualWidth - ruler, ActualHeight - 16);
        dc.DrawRectangle(Ui.Brush("Superficie"), null, body);
        for (var i = 0; i <= 10; i++)
        {
            var y = body.Bottom - body.Height * i / 10;
            var major = i % 5 == 0;
            dc.DrawLine(line, new(ruler - (major ? 8 : 4), y), new(ruler, y));
            if (!major) continue;
            var label = Ui.Text(this, (i * 10).ToString(Loc.Culture), muted);
            dc.DrawText(label, new(ruler - 10 - label.Width, y - label.Height / 2));
        }
        var top = body.Bottom - body.Height * Level;
        var water = Ui.Brush("Mare").Clone();
        water.Opacity = 0.28;
        dc.DrawRectangle(water, null, new(body.Left, top, body.Width, body.Bottom - top));
        dc.DrawLine(new Pen(Ui.Brush("Mare"), 2), new(body.Left, top), new(body.Right, top));
        var percent = Ui.Text(this, Level.ToString("P0", Loc.Culture), Ui.Brush("Texto"), 20);
        // O numero fica acima da linha d'agua; perto do topo, passa para baixo dela.
        var at = top - percent.Height - 4;
        dc.DrawText(percent, new(body.Left + (body.Width - percent.Width) / 2, at < body.Top ? top + 4 : at));
    }
}

/// <summary>Mapa de ocupacao (so visual: a lista ao lado e a forma de navegar).</summary>
internal sealed class TideMap : FrameworkElement
{
    static readonly Brush[] Depths = new[] { "#115E59", "#134E4A", "#155E75", "#164E63", "#1E40AF", "#1E3A8A" }
        .Select(c => (Brush)new BrushConverter().ConvertFromString(c)!).ToArray();

    readonly List<(string Name, long Bytes)> items;
    readonly List<(Rect Area, string Tip)> tiles = [];

    public TideMap(IEnumerable<(string, long)> items, string name)
    {
        this.items = items.Where(i => i.Item2 > 0).OrderByDescending(i => i.Item2).Take(40).ToList();
        Height = 132;
        ToolTip = name;
        AutomationProperties.SetName(this, name);
    }

    protected override void OnRender(DrawingContext dc)
    {
        tiles.Clear();
        if (items.Count == 0 || ActualWidth < 1 || ActualHeight < 1) return;
        var next = 0;
        Split(0, items.Count, new Rect(0, 0, ActualWidth, ActualHeight));

        // Divide ao meio pelo tamanho, cortando sempre o lado mais comprido.
        void Split(int from, int count, Rect area)
        {
            if (count == 1)
            {
                var (name, bytes) = items[from];
                var label = name + "  " + Loc.Bytes(bytes);
                tiles.Add((area, label));
                dc.DrawRectangle(Depths[next++ % Depths.Length], new Pen(Ui.Brush("Fundo"), 2), area);
                if (area.Width < 64 || area.Height < 24) return;
                var text = Ui.Text(this, label, Ui.Brush("Texto"));
                text.MaxTextWidth = area.Width - 12;
                text.MaxLineCount = 1;
                text.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(text, new(area.X + 6, area.Y + 4));
                return;
            }
            long total = 0, half = 0;
            for (var i = from; i < from + count; i++) total += items[i].Bytes;
            var first = 0;
            while (first < count - 1 && (first == 0 || half + items[from + first].Bytes <= total / 2)) half += items[from + first++].Bytes;
            var share = (double)half / total;
            var wide = area.Width >= area.Height;
            var a = wide ? new Rect(area.X, area.Y, area.Width * share, area.Height) : new Rect(area.X, area.Y, area.Width, area.Height * share);
            var b = wide ? new Rect(area.X + a.Width, area.Y, area.Width - a.Width, area.Height) : new Rect(area.X, area.Y + a.Height, area.Width, area.Height - a.Height);
            Split(from, first, a);
            Split(from + first, count - first, b);
        }
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        var tip = tiles.FirstOrDefault(t => t.Area.Contains(p)).Tip;
        if (tip is not null) ToolTip = tip;
    }
}
