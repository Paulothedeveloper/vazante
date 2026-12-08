using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Vazante.App;

/// <summary>Linha de qualquer tabela (classe, para a selecao ser por referencia). Colunas na ordem dos campos.</summary>
internal sealed class Row
{
    public required string Title { get; init; }
    public string Detail { get; init; } = "";
    public string Info { get; init; } = "";
    public string Extra { get; init; } = "";
    public string Value { get; init; } = "";
    public object? Tag { get; init; }
    /// <summary>Nome de automacao do item.</summary>
    public override string ToString() => string.Join(", ", new[] { Title, Named(0, Detail), Named(1, Info), Named(2, Extra), Named(3, Value) }.Where(s => s.Length > 0));
    /// <summary>Cabecalhos da tabela: o leitor de tela nao ouve numero solto.</summary>
    internal string[]? Heads { get; set; }
    string Named(int column, string value) => value.Length == 0 || Heads is null || Heads[column].Length == 0 ? value : Heads[column] + " " + value;
}

/// <summary>Colunas de uma tabela: chave do cabecalho e largura (0 = divide a sobra). Sem chave, a coluna nao existe.</summary>
internal sealed class Cols(string? title = null, (string Key, double Width) detail = default, (string Key, double Width) info = default,
    (string Key, double Width) extra = default, (string Key, double Width) value = default, bool checks = false)
{
    static string Head(string? key) => key is null ? "" : Loc.T(key);
    static GridLength Width((string Key, double Width) c) => c.Key is null ? new(0) : c.Width == 0 ? new(1, GridUnitType.Star) : new(c.Width);

    public string TitleHead => Head(title);
    public string DetailHead => Head(detail.Key);
    public string InfoHead => Head(info.Key);
    public string ExtraHead => Head(extra.Key);
    public string ValueHead => Head(value.Key);
    public GridLength DetailWidth => Width(detail);
    public GridLength InfoWidth => Width(info);
    public GridLength ExtraWidth => Width(extra);
    public GridLength ValueWidth => Width(value);
    public bool Checks => checks;
    public Visibility Header => title is null ? Visibility.Collapsed : Visibility.Visible;
    // Recuo igual ao das linhas (e da caixa de marcar), com a calha da rolagem a direita.
    public Thickness HeaderMargin => new(checks ? 52 : 12, 0, 32, 4);
}

internal static class Ui
{
    /// <summary>Escala tipografica. Nada abaixo de <see cref="Small"/>.</summary>
    public const double Small = 16, Body = 17, Lead = 19, Block = 26, Title = 38;

    // A dica que so repete o texto visivel nao abre: ela existe para o que foi cortado.
    static Ui() => EventManager.RegisterClassHandler(typeof(TextBlock), FrameworkElement.ToolTipOpeningEvent,
        new ToolTipEventHandler((s, e) => { if (s is TextBlock t && t.ToolTip as string == t.Text && !Trimmed(t)) e.Handled = true; }));

    internal static bool Trimmed(TextBlock t)
    {
        var full = new FormattedText(t.Text, Loc.Culture, t.FlowDirection, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch),
            t.FontSize, Brushes.White, null, TextOptions.GetTextFormattingMode(t), VisualTreeHelper.GetDpi(t).PixelsPerDip);
        if (t.TextWrapping == TextWrapping.NoWrap) return full.WidthIncludingTrailingWhitespace > t.ActualWidth + 0.5;
        full.MaxTextWidth = Math.Max(t.ActualWidth, 1);
        return full.Height > t.ActualHeight + 0.5;
    }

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

    public static ListBox List(string name, IReadOnlyList<Row> rows, Cols columns)
    {
        string[] heads = [columns.DetailHead, columns.InfoHead, columns.ExtraHead, columns.ValueHead];
        foreach (var row in rows) row.Heads = heads;
        var list = new ListBox { ItemsSource = rows.ToList(), SelectionMode = columns.Checks ? SelectionMode.Multiple : SelectionMode.Single, Tag = columns };
        if (columns.Checks) list.ItemContainerStyle = Style("Marcavel");
        AutomationProperties.SetAutomationId(list, "list");
        AutomationProperties.SetName(list, name);
        return list;
    }

    /// <summary>Acao que so existe quando ha algo marcado.</summary>
    public static void Offer(this Button button, bool on)
    {
        button.IsEnabled = on;
        button.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Abre a pasta no Explorer; desligado no modo de teste.</summary>
    public static void Explore(Data data, string? folder)
    {
        if (data.Sandbox is null && folder is not null)
            System.Diagnostics.Process.Start(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{folder}\"");
    }

    public static string DiskLabel(Core.Disk d)
    {
        var name = d.Root.TrimEnd('\\');
        if (name.Length > 3) name = System.IO.Path.GetFileName(name);
        return d.Label.Length > 0 ? $"{name} {d.Label}" : name;
    }

    /// <summary>Pilula de unidade, a mesma na Visao geral e no Armazenamento.</summary>
    public static RadioButton DiskPill(string id, string label, Core.Disk? disk, string group, bool selected, Action select)
    {
        var pill = Tab(id, label.Length > 18 ? label[..17].TrimEnd() + "…" : label, group, selected, select);
        if (disk is not null) pill.ToolTip = $"{label}: {Loc.T("ov.free", Loc.Bytes(disk.Free), Loc.Bytes(disk.Total))}";
        return pill;
    }

    /// <summary>Um controle so para o idioma: mostra o atual e abre a lista. Os nomes ficam cada um no proprio idioma.</summary>
    public static Button Language(Action<string> pick)
    {
        string[] names = ["Português", "English", "Español", "Français", "Deutsch"];
        // Embaixo do botao: o padrao do ContextMenu e a posicao do ponteiro, que nada tem a ver com o teclado.
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        for (var i = 0; i < names.Length; i++)
        {
            var language = Loc.Languages[i];
            var item = new MenuItem { Header = names[i], Tag = language, IsCheckable = false };
            AutomationProperties.SetName(item, names[i]);
            item.Click += (_, _) => pick(language);
            menu.Items.Add(item);
        }
        Button? button = null;
        button = Button("lang", names[Array.IndexOf(Loc.Languages.ToArray(), Loc.Language)], () => { menu.PlacementTarget = button; menu.IsOpen = true; }, "Janela");
        AutomationProperties.SetName(button, Loc.T("lang") + ": " + button.Content);
        button.ContextMenu = menu;
        button.Width = double.NaN;
        button.Padding = new(12, 0, 12, 0);
        return button;
    }

    public static IEnumerable<T> Selected<T>(this ListBox list) => list.SelectedItems.Cast<Row>().Select(r => (T)r.Tag!);

    public static TextBox Search(string label, string value, Action<string> changed)
    {
        var box = new TextBox { Text = value, Width = 240, Margin = new(0, 0, 8, 8), Tag = label };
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

    /// <summary>Estado vazio: o simbolo, a frase e o que fazer.</summary>
    public static UIElement Empty(string text, params Button[] actions)
    {
        var panel = new StackPanel { Margin = new(0, 32, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 480 };
        var mark = Logo(64, "Musgo");
        mark.Margin = new(0, 0, 0, 16);
        panel.Children.Add(mark);
        var message = Wrap(text, Lead, "Texto2");
        message.TextAlignment = TextAlignment.Center;
        panel.Children.Add(message);
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 16, -8, 0) };
        foreach (var action in actions) row.Children.Add(action);
        panel.Children.Add(row);
        return panel;
    }

    /// <summary>Esqueleto da lista: mesmas caixas das linhas reais, sem texto.</summary>
    public static UIElement Skeleton(bool animate)
    {
        var stack = new StackPanel();
        for (var i = 0; i < 3; i++)
        {
            var row = new Border { Background = Brush("Painel"), CornerRadius = new(8), Height = 40, Margin = new(0, 0, 0, 4), Padding = new(12, 0, 12, 0) };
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
