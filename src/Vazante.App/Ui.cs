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
