using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Vazante.App;

/// <summary>Tamanho de exibicao de icones estilo Windows Explorer (Lista compacta, Medio, Grade de icones grandes).</summary>
internal enum IconViewSize { Compact, Medium, Large }

/// <summary>Linha de qualquer tabela (classe, para a selecao ser por referencia). Colunas na ordem dos campos.</summary>
internal sealed class Row : INotifyPropertyChanged
{
    string val = "";
    long? sortVal;

    public event PropertyChangedEventHandler? PropertyChanged;

    public required string Title { get; init; }
    public ImageSource? Icon { get; init; }
    public double IconWidth { get; init; } = 22;
    public double IconHeight { get; init; } = 22;
    public Visibility IconVis => Icon is null ? Visibility.Collapsed : Visibility.Visible;
    public string Detail { get; init; } = "";
    public string Info { get; init; } = "";
    public string Extra { get; init; } = "";
    public string Value
    {
        get => val;
        init => val = value;
    }
    public object? Tag { get; init; }
    public Brush InfoForeground { get; init; } = Ui.Brush("Texto2");
    public FontWeight InfoWeight { get; init; } = FontWeights.Normal;
    public FontFamily InfoFont { get; init; } = Ui.Sans;
    public long? SortInfo { get; init; }
    public long? SortExtra { get; init; }
    public long? SortValue
    {
        get => sortVal;
        init => sortVal = value;
    }

    internal void SetValue(string text, long? sort = null)
    {
        if (val == text && sortVal == sort) return;
        val = text;
        sortVal = sort;
        PropertyChanged?.Invoke(this, new(nameof(Value)));
    }

    /// <summary>Nome de automacao do item.</summary>
    public override string ToString() => string.Join(", ", new[] { Title, Named(0, Detail), Named(1, Info), Named(2, Extra), Named(3, Value) }.Where(s => s.Length > 0));
    /// <summary>Cabecalhos da tabela: o leitor de tela nao ouve numero solto.</summary>
    internal string[]? Heads { get; set; }
    string Named(int column, string value) => value.Length == 0 || Heads is null || Heads[column].Length == 0 ? value : Heads[column] + " " + value;
}

/// <summary>Colunas de uma tabela: chave do cabecalho e largura (0 = divide a sobra). Suporta redimensionamento arrastavel estilo Windows Explorer.</summary>
internal sealed class Cols : INotifyPropertyChanged
{
    const double MinColPx = 64, MaxColPx = 560, MinStar = 0.25;

    readonly string? title;
    readonly (string Key, double Width) detail, info, extra, value;
    readonly bool checks;
    readonly bool detailStarMode;
    double titleStar = 1.0, detailStar = 1.0;
    double detailPx, infoPx, extraPx, valuePx;
    ListBox? list;
    int sortColumn = -1;
    bool descending;

    public Cols(string? title = null, (string Key, double Width) detail = default, (string Key, double Width) info = default,
        (string Key, double Width) extra = default, (string Key, double Width) value = default, bool checks = false)
    {
        (this.title, this.detail, this.info, this.extra, this.value, this.checks) = (title, detail, info, extra, value, checks);
        detailStarMode = detail.Key is not null && detail.Width == 0;
        detailPx = detail.Width;
        infoPx = info.Width;
        extraPx = extra.Width;
        valuePx = value.Width;
        SortCommand = new SortCmd(Sort);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ICommand SortCommand { get; }

    static string Head(string? key) => key is null ? "" : Loc.T(key);
    static Visibility Vis(string? key) => key is null ? Visibility.Collapsed : Visibility.Visible;
    static string SortName(string? key) => key is null ? "" : Loc.T("sort.by", Head(key));
    Visibility SortVis(int index) => sortColumn == index ? Visibility.Visible : Visibility.Collapsed;
    Geometry? SortGeo(int index) => sortColumn == index ? (Geometry)Application.Current.Resources[descending ? "Icon.sortDesc" : "Icon.sortAsc"] : null;

    internal string RawDetailHead => Head(detail.Key);
    internal string RawInfoHead => Head(info.Key);
    internal string RawExtraHead => Head(extra.Key);
    internal string RawValueHead => Head(value.Key);

    public string TitleHead => Head(title);
    public string DetailHead => Head(detail.Key);
    public string InfoHead => Head(info.Key);
    public string ExtraHead => Head(extra.Key);
    public string ValueHead => Head(value.Key);
    public Visibility TitleSortVis => SortVis(0);
    public Visibility DetailSortVis => SortVis(1);
    public Visibility InfoSortVis => SortVis(2);
    public Visibility ExtraSortVis => SortVis(3);
    public Visibility ValueSortVis => SortVis(4);
    public Geometry? TitleSortGeo => SortGeo(0);
    public Geometry? DetailSortGeo => SortGeo(1);
    public Geometry? InfoSortGeo => SortGeo(2);
    public Geometry? ExtraSortGeo => SortGeo(3);
    public Geometry? ValueSortGeo => SortGeo(4);
    public string TitleSortName => SortName(title);
    public string DetailSortName => SortName(detail.Key);
    public string InfoSortName => SortName(info.Key);
    public string ExtraSortName => SortName(extra.Key);
    public string ValueSortName => SortName(value.Key);
    public Visibility TitleVis => Vis(title);
    public Visibility DetailVis => Vis(detail.Key);
    public Visibility InfoVis => Vis(info.Key);
    public Visibility ExtraVis => Vis(extra.Key);
    public Visibility ValueVis => Vis(value.Key);
    public GridLength TitleWidth => new(titleStar, GridUnitType.Star);
    public GridLength DetailWidth => detail.Key is null ? new(0) : detailStarMode ? new(detailStar, GridUnitType.Star) : new(detailPx);
    public GridLength InfoWidth => info.Key is null ? new(0) : new(infoPx);
    public GridLength ExtraWidth => extra.Key is null ? new(0) : new(extraPx);
    public GridLength ValueWidth => value.Key is null ? new(0) : new(valuePx);
    public Visibility Split0Vis => title is not null && (detail.Key is not null || info.Key is not null || extra.Key is not null || value.Key is not null) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility Split1Vis => detail.Key is not null && (info.Key is not null || extra.Key is not null || value.Key is not null) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility Split2Vis => info.Key is not null && (extra.Key is not null || value.Key is not null) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility Split3Vis => extra.Key is not null && value.Key is not null ? Visibility.Visible : Visibility.Collapsed;
    public bool Checks => checks;
    public Visibility Header => title is null ? Visibility.Collapsed : Visibility.Visible;
    // Recuo igual ao das linhas (e da caixa de marcar), com a calha da rolagem a direita.
    public Thickness HeaderMargin => new(checks ? 52 : 12, 0, 32, 8);

    internal void Attach(ListBox target) => list = target;

    bool HasCol(int col) => col switch
    {
        0 => title is not null,
        1 => detail.Key is not null,
        2 => info.Key is not null,
        3 => extra.Key is not null,
        4 => value.Key is not null,
        _ => false,
    };

    double FixedTotal() => (detail.Key is not null && !detailStarMode ? detailPx : 0)
        + (info.Key is not null ? infoPx : 0)
        + (extra.Key is not null ? extraPx : 0)
        + (value.Key is not null ? valuePx : 0);

    double GetPx(int col) => col switch { 1 => detailPx, 2 => infoPx, 3 => extraPx, 4 => valuePx, _ => 0 };

    void SetPx(int col, double px)
    {
        switch (col)
        {
            case 1: detailPx = px; break;
            case 2: infoPx = px; break;
            case 3: extraPx = px; break;
            case 4: valuePx = px; break;
        }
    }

    internal void ResizeColumn(int leftCol, double delta, double headerWidth)
    {
        if (Math.Abs(delta) < 0.2) return;
        var rightCol = -1;
        for (var c = leftCol + 1; c <= 4; c++)
            if (HasCol(c)) { rightCol = c; break; }
        if (rightCol < 0) return;

        var totalW = Math.Max(320, headerWidth);
        if (leftCol == 0 && rightCol == 1 && detailStarMode)
        {
            var starTotal = titleStar + detailStar;
            var avail = Math.Max(180, totalW - FixedTotal());
            var dStar = (delta / avail) * starTotal;
            var nextTitle = Math.Clamp(titleStar + dStar, MinStar, starTotal - MinStar);
            titleStar = nextTitle;
            detailStar = starTotal - nextTitle;
        }
        else if (leftCol == 0 || (leftCol == 1 && detailStarMode))
        {
            // Coluna esquerda e elastica (Star) e direita e fixa: arrastar para direita encolhe a direita e alarga a esquerda.
            var curRight = GetPx(rightCol);
            var maxRight = Math.Min(MaxColPx, Math.Max(MinColPx, totalW - FixedTotal() + curRight - 140));
            SetPx(rightCol, Math.Clamp(curRight - delta, MinColPx, maxRight));
        }
        else
        {
            // Ambas fixas: transfere largura entre vizinhas mantendo a soma total constante.
            var curLeft = GetPx(leftCol);
            var curRight = GetPx(rightCol);
            var nextLeft = Math.Clamp(curLeft + delta, MinColPx, Math.Min(MaxColPx, curLeft + curRight - MinColPx));
            var applied = nextLeft - curLeft;
            SetPx(leftCol, nextLeft);
            SetPx(rightCol, Math.Clamp(curRight - applied, MinColPx, MaxColPx));
        }
        NotifyWidths();
    }

    internal void ResetWidths()
    {
        titleStar = 1.0;
        detailStar = 1.0;
        detailPx = detail.Width;
        infoPx = info.Width;
        extraPx = extra.Width;
        valuePx = value.Width;
        NotifyWidths();
    }

    void NotifyWidths()
    {
        foreach (var prop in new[] { nameof(TitleWidth), nameof(DetailWidth), nameof(InfoWidth), nameof(ExtraWidth), nameof(ValueWidth) })
            PropertyChanged?.Invoke(this, new(prop));
    }

    void Sort(int column)
    {
        if (list is null) return;
        if (sortColumn == column) descending = !descending;
        else { sortColumn = column; descending = column >= 2; }
        if (CollectionViewSource.GetDefaultView(list.ItemsSource) is ListCollectionView view)
            view.CustomSort = new RowComparer(sortColumn, descending);
        foreach (var prop in new[]
        {
            nameof(TitleSortVis), nameof(DetailSortVis), nameof(InfoSortVis), nameof(ExtraSortVis), nameof(ValueSortVis),
            nameof(TitleSortGeo), nameof(DetailSortGeo), nameof(InfoSortGeo), nameof(ExtraSortGeo), nameof(ValueSortGeo),
        })
            PropertyChanged?.Invoke(this, new(prop));
    }

    sealed class SortCmd(Action<int> run) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) { if (int.TryParse(parameter?.ToString(), out var c)) run(c); }
    }

    sealed class RowComparer(int column, bool desc) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is not Row a || y is not Row b) return 0;
            var cmp = column switch
            {
                0 => StringComparer.CurrentCultureIgnoreCase.Compare(a.Title, b.Title),
                1 => StringComparer.CurrentCultureIgnoreCase.Compare(a.Detail, b.Detail),
                2 => a.SortInfo is { } ai && b.SortInfo is { } bi ? ai.CompareTo(bi) : StringComparer.CurrentCultureIgnoreCase.Compare(a.Info, b.Info),
                3 => a.SortExtra is { } ae && b.SortExtra is { } be ? ae.CompareTo(be) : StringComparer.CurrentCultureIgnoreCase.Compare(a.Extra, b.Extra),
                4 => a.SortValue is { } av && b.SortValue is { } bv ? av.CompareTo(bv) : StringComparer.CurrentCultureIgnoreCase.Compare(a.Value, b.Value),
                _ => 0,
            };
            return desc ? -cmp : cmp;
        }
    }
}

internal static class Ui
{
    /// <summary>Escala tipografica Atlas de Mares. Nada abaixo de 16 DIP.</summary>
    public const double Small = 16, Body = 16, Lead = 18, Block = 20, Title = 26;

    // A dica que so repete o texto visivel nao abre: ela existe para o que foi cortado.
    // Divisores de coluna no cabecalho da tabela (DivisorColuna) redimensionam ao arrastar e restauram no duplo clique.
    static Ui()
    {
        EventManager.RegisterClassHandler(typeof(TextBlock), FrameworkElement.ToolTipOpeningEvent,
            new ToolTipEventHandler((s, e) => { if (s is TextBlock t && t.ToolTip as string == t.Text && !Trimmed(t)) e.Handled = true; }));
        EventManager.RegisterClassHandler(typeof(Thumb), Thumb.DragDeltaEvent,
            new DragDeltaEventHandler((s, e) =>
            {
                if (s is not Thumb thumb || thumb.Tag is not string raw || !int.TryParse(raw, out var col)) return;
                if (FindColsHost(thumb) is not { } host) return;
                host.Cols.ResizeColumn(col, e.HorizontalChange, host.HeaderWidth);
            }));
        EventManager.RegisterClassHandler(typeof(Thumb), Control.MouseDoubleClickEvent,
            new MouseButtonEventHandler((s, ev) =>
            {
                if (s is not Thumb thumb || thumb.Tag is not string raw || !int.TryParse(raw, out _)) return;
                if (FindColsHost(thumb) is not { } host) return;
                host.Cols.ResetWidths();
            }));
        // Rolagem controlada em pixels (~1 linha por clique da rodinha) em todas as listas.
        EventManager.RegisterClassHandler(typeof(ListBox), UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler((s, e) =>
            {
                if (e.Handled || s is not ListBox lb || FindScrollViewer(lb) is not { ScrollableHeight: > 0 } sv) return;
                var delta = -e.Delta * 0.34;
                var next = Math.Clamp(sv.VerticalOffset + delta, 0, sv.ScrollableHeight);
                if (Math.Abs(next - sv.VerticalOffset) > 0.1)
                {
                    sv.ScrollToVerticalOffset(next);
                    e.Handled = true;
                }
            }));
    }

    static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScrollViewer(child) is { } found) return found;
        }
        return null;
    }

    static (Cols Cols, double HeaderWidth)? FindColsHost(DependencyObject node)
    {
        double headerW = 0;
        for (var cur = VisualTreeHelper.GetParent(node); cur is not null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (headerW <= 0 && cur is Grid g && g.Name == "cabecalho") headerW = g.ActualWidth;
            if (cur is ListBox { Tag: Cols cols } lb) return (cols, headerW > 0 ? headerW : lb.ActualWidth);
        }
        return null;
    }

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
    public static FontFamily Sans => (FontFamily)Application.Current.Resources["Fonte"];
    public static FontFamily Mono => (FontFamily)Application.Current.Resources["FonteMono"];

    /// <summary>Uma linha; se nao couber, reticencias e o texto inteiro na dica.</summary>
    public static TextBlock Line(string text, double size = Body, string? color = "Texto", FontWeight? weight = null)
    {
        var line = new TextBlock { Text = text, ToolTip = text, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = size };
        if (color is not null) line.Foreground = Brush(color); // null: herda (blocos coloridos)
        if (weight is { } w) line.FontWeight = w;
        return line;
    }

    /// <summary>Uma linha em fonte monoespacada (bytes, contagens, percentuais, caminhos).</summary>
    public static TextBlock MonoLine(string text, double size = Small, string? color = "Texto", FontWeight? weight = null)
    {
        var line = Line(text, size, color, weight ?? FontWeights.Medium);
        line.FontFamily = Mono;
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
        if (style is "Aba" or "Modo") tab.Margin = new(0, 0, 8, 8);
        tab.Checked += (_, _) => select();
        return tab;
    }

    /// <summary>Icone vetorial linear herdando a cor do controle pai.</summary>
    public static Path Icon(string key, double size = 18, double stroke = 1.75)
    {
        var path = new Path
        {
            Data = (Geometry)Application.Current.Resources[key],
            StrokeThickness = stroke,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        path.SetBinding(Shape.StrokeProperty, new Binding("Foreground") { RelativeSource = new(RelativeSourceMode.FindAncestor, typeof(Control), 1) });
        return path;
    }

    /// <summary>Item do trilho lateral com icone linear via Tag (Content permanece string pura).</summary>
    public static RadioButton NavTab(string id, string area, string text, bool selected, Action select)
    {
        var tab = new RadioButton
        {
            Content = text,
            Tag = (Geometry)Application.Current.Resources["Icon." + area],
            GroupName = "nav",
            IsChecked = selected,
            Style = Style("Trilho"),
        };
        AutomationProperties.SetAutomationId(tab, id);
        AutomationProperties.SetName(tab, text);
        tab.Checked += (_, _) => select();
        return tab;
    }

    public static ListBox List(string name, IReadOnlyList<Row> rows, Cols columns, bool multiSelect = false)
    {
        string[] heads = [columns.RawDetailHead, columns.RawInfoHead, columns.RawExtraHead, columns.RawValueHead];
        foreach (var row in rows) row.Heads = heads;
        var mode = columns.Checks ? SelectionMode.Multiple : multiSelect ? SelectionMode.Extended : SelectionMode.Single;
        var list = new ListBox { ItemsSource = rows.ToList(), SelectionMode = mode, Tag = columns };
        columns.Attach(list);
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

    /// <summary>Abre o Explorer selecionando o arquivo ou abrindo a pasta; desligado no modo de teste.</summary>
    public static void ExploreSelect(Data data, string? path, bool isDirectory)
    {
        if (data.Sandbox is not null || string.IsNullOrWhiteSpace(path)) return;
        var exe = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var args = isDirectory ? $"\"{path}\"" : $"/select,\"{path}\"";
        System.Diagnostics.Process.Start(exe, args);
    }

    public static MenuItem MenuAction(string label, Action click, bool enabled = true, bool danger = false)
    {
        var item = new MenuItem { Header = label, IsEnabled = enabled };
        if (danger && enabled) item.Foreground = Brush("RecBad");
        AutomationProperties.SetName(item, label);
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>Seleciona a linha sob o ponteiro ao clicar com o botao direito e abre o menu de contexto estilo Explorer.</summary>
    public static void AttachContextMenu(ListBox list, Func<Row?, ContextMenu?> build)
    {
        list.PreviewMouseRightButtonDown += (_, e) =>
        {
            var dep = e.OriginalSource as DependencyObject;
            while (dep is not null && dep is not ListBoxItem)
                dep = VisualTreeHelper.GetParent(dep);
            if (dep is ListBoxItem item && item.DataContext is Row row)
            {
                if (list.SelectionMode == SelectionMode.Single) list.SelectedItem = row;
                else if (list.SelectionMode == SelectionMode.Extended)
                {
                    if (!list.SelectedItems.Contains(row))
                    {
                        list.SelectedItems.Clear();
                        list.SelectedItem = row;
                    }
                }
                else if (!list.SelectedItems.Contains(row)) list.SelectedItem = row;
                item.Focus();
            }
        };
        list.ContextMenuOpening += (_, e) =>
        {
            var row = list.SelectedItem as Row;
            var menu = build(row);
            if (menu is null || menu.Items.Count == 0)
            {
                list.ContextMenu = null;
                e.Handled = true;
                return;
            }
            list.ContextMenu = menu;
        };
    }

    public static string DiskLabel(Core.Disk d)
    {
        var name = d.Root.TrimEnd('\\');
        if (name.Length > 3) name = System.IO.Path.GetFileName(name);
        return d.Label.Length > 0 ? $"{name} {d.Label}" : name;
    }

    /// <summary>Seletor de unidade delineado com icone de disco, o mesmo na Visao geral e no Armazenamento.</summary>
    public static RadioButton DiskPill(string id, string label, Core.Disk? disk, string group, bool selected, Action select)
    {
        var text = label.Length > 18 ? label[..17].TrimEnd() + "…" : label;
        var pill = Tab(id, text, group, selected, select);
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var ico = Icon("Icon.storage", 15, 1.6);
        ico.Margin = new(0, 0, 8, 0);
        panel.Children.Add(ico);
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        pill.Content = panel;
        AutomationProperties.SetName(pill, label);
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
        var currentName = names[Array.IndexOf(Loc.Languages.ToArray(), Loc.Language)];
        button = Button("lang", currentName, () => { menu.PlacementTarget = button; menu.IsOpen = true; }, "Janela");
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new TextBlock { Text = currentName, VerticalAlignment = VerticalAlignment.Center });
        var chevron = Icon("Icon.chevron", 12, 1.8);
        chevron.Margin = new(6, 1, 0, 0);
        label.Children.Add(chevron);
        button.Content = label;
        AutomationProperties.SetName(button, Loc.T("lang") + ": " + currentName);
        button.ContextMenu = menu;
        button.Width = double.NaN;
        button.Padding = new(12, 0, 10, 0);
        return button;
    }

    /// <summary>Alterna entre tema escuro e claro na barra de titulo (40 DIP com nome acessivel e dica).</summary>
    public static Button ThemeToggle(Action toggle)
    {
        var next = Loc.T(AppTheme.IsLight ? "theme.dark" : "theme.light");
        var button = Button("theme", next, toggle, "Janela");
        button.Content = Icon(AppTheme.IsLight ? "Icon.moon" : "Icon.sun", 18, 1.6);
        var accessible = Loc.T("theme") + ": " + next;
        AutomationProperties.SetName(button, accessible);
        button.ToolTip = accessible;
        button.Width = 40;
        return button;
    }

    /// <summary>Botao de Configuracoes na barra de titulo (fora do trilho de navegacao principal).</summary>
    public static Button SettingsToggle(Action open, bool active)
    {
        var label = Loc.T("nav.settings");
        var button = Button("app.settings", label, open, "Janela");
        button.Content = Icon("Icon.settings", 18, 1.6);
        AutomationProperties.SetName(button, label);
        button.ToolTip = label;
        button.Width = 40;
        if (active)
        {
            button.Background = Brush("Realce");
            button.Foreground = Brush("Ambar");
        }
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

    public static Path Logo(double width, string color = "Ambar", string? geometry = null)
    {
        var small = geometry is null && width <= 24;
        return new()
        {
            Data = (Geometry)Application.Current.Resources[geometry ?? (small ? "LogoPequeno" : "Logo")],
            Fill = Brush(color),
            Width = width,
            Height = width,
            Stretch = Stretch.Uniform,
        };
    }

    /// <summary>Estado vazio: o simbolo, a frase e o que fazer.</summary>
    public static UIElement Empty(string text, params Button[] actions)
    {
        var panel = new StackPanel { Margin = new(0, 32, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 480 };
        var mark = Logo(64, "Borda");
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
            var row = new Border { Background = Brush("Painel"), CornerRadius = new(0), Height = 40, Margin = new(0, 0, 0, 4), Padding = new(12, 0, 12, 0) };
            row.Child = new Border { Background = Brush("Realce"), CornerRadius = new(1), Height = 12, Width = 280 - i * 56, HorizontalAlignment = HorizontalAlignment.Left };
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
        element.Opacity = 1;
        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    public static T Dock<T>(this T element, Dock side) where T : UIElement
    {
        DockPanel.SetDock(element, side);
        return element;
    }

    public static Button IconButton(string id, string iconKey, string label, Action click, bool enabled = true)
    {
        var btn = new Button
        {
            Content = Icon(iconKey, 16, 1.8),
            IsEnabled = enabled,
            Padding = new(8, 4, 8, 4),
            MinWidth = 38,
            MinHeight = 36,
            Margin = new(0, 0, 4, 0),
            ToolTip = label,
        };
        AutomationProperties.SetAutomationId(btn, id);
        AutomationProperties.SetName(btn, label);
        btn.Click += (_, _) => click();
        return btn;
    }

    public static (double Width, double Height) IconDimensions(IconViewSize size, bool wideBadge, bool squareApp = false) => (size, wideBadge, squareApp) switch
    {
        (IconViewSize.Compact, true, _) => (FileIcons.BadgeWidth, 22),
        (IconViewSize.Compact, false, true) => (22, 22),
        (IconViewSize.Compact, false, false) => (FileIcons.FolderWidth, 22),
        (IconViewSize.Medium, true, _) => (66, 30),
        (IconViewSize.Medium, false, true) => (34, 34),
        (IconViewSize.Medium, false, false) => (36, 32),
        (IconViewSize.Large, true, _) => (84, 38),
        (IconViewSize.Large, false, true) => (48, 48),
        _ => (52, 46),
    };

    public static void ApplyIconView(ListBox list, IconViewSize size)
    {
        if (size == IconViewSize.Large)
        {
            list.Style = Style("ListaGrade");
            list.ItemTemplate = (DataTemplate)Application.Current.Resources["CartaoGrade"];
            list.ItemContainerStyle = Style("ItemGrade");
        }
        else if (size == IconViewSize.Medium)
        {
            list.ItemContainerStyle = Style("LinhaMedia");
        }
    }

    public static Button BuildViewSizeMenu(string id, IconViewSize current, Action<IconViewSize> select)
    {
        var menu = new ContextMenu();
        foreach (var size in new[] { IconViewSize.Compact, IconViewSize.Medium, IconViewSize.Large })
        {
            var item = new MenuItem { Header = Loc.T("view." + size), Tag = size };
            item.Click += (_, _) => select(size);
            menu.Items.Add(item);
        }
        var label = Loc.T("view.size", Loc.T("view." + current));
        Button? btn = null;
        btn = Button(id, label, () =>
        {
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        });
        btn.ContextMenu = menu;
        return btn;
    }

    public static bool TryCopyText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            Clipboard.SetDataObject(text, true);
            return true;
        }
        catch (Exception) { return false; }
    }

    public static DockPanel Fill(params UIElement[] children)
    {
        var panel = new DockPanel();
        foreach (var c in children) panel.Children.Add(c);
        return panel;
    }
}
