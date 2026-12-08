using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vazante.App;

/// <summary>Mede a arvore visual: cortado, sobreposto, fora da janela, truncado sem dica, alvo, fonte, nome, contraste.</summary>
static class Measure
{
    const double Slack = 0.75;
    public static int Elements;

    sealed record Leaf(FrameworkElement Element, Rect Box);

    public static List<string> Check(FrameworkElement root)
    {
        var findings = new List<string>();
        var leaves = new List<Leaf>();
        var before = Elements;
        var window = new Rect(root.RenderSize);
        // Com dialogo aberto, o que esta atras fica desligado e coberto: mede-se a camada de cima.
        var primaries = 0;
        Walk(root);
        Overlaps(leaves, findings);
        // Zero elementos e tela vazia ou medidor cego, nunca aprovacao.
        if (Elements == before) findings.Add("nada medido");
        if (primaries > 1) findings.Add($"{primaries} botoes primarios na mesma vista");
        return findings;

        void Walk(DependencyObject node)
        {
            if (node is UIElement { Visibility: not Visibility.Visible }) return;
            if (node is ScrollBar) return;
            if (node is Grid { IsEnabled: false }) return;
            if (node is FrameworkElement e) Inspect(e);
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i));
        }

        void Inspect(FrameworkElement e)
        {
            var interactive = e is ButtonBase or TextBox or ListBoxItem && e is not RepeatButton;
            var drawn = e is Treemap or ProgressBar;
            var text = e is TextBlock { Text.Length: > 0 };

            if (e is ListBox list) Lists(list, findings);
            if (e is ScrollViewer scroller && !InTextBox(e) && e.TemplatedParent is not TextBox)
            {
                if (scroller.ScrollableHeight > 0 && scroller.ActualHeight < 80) findings.Add($"rolagem espremida ({scroller.ActualHeight:0}px)");
                if (scroller.ScrollableWidth > Slack) findings.Add($"rolagem horizontal ({scroller.ScrollableWidth:0}px)");
            }

            if (!interactive && !drawn && !text) return;
            Elements++;
            var name = Describe(e);
            if (e is Button { IsEnabled: true } b && ReferenceEquals(b.Style, Application.Current.Resources["Primario"])) primaries++;
            if (e.ActualWidth < 1 || e.ActualHeight < 1)
            {
                findings.Add("sumiu (tamanho zero): " + name);
                return;
            }

            var box = Bounds(e, root);
            for (DependencyObject? a = e; a is not null && a != root; a = VisualTreeHelper.GetParent(a))
            {
                if (a is ScrollContentPresenter scroll)
                {
                    var view = Bounds(scroll, root);
                    if (!InTextBox(e))
                    {
                        if (box.Left < view.Left - Slack || box.Right > view.Right + Slack) findings.Add("cortado na horizontal: " + name);
                        if (scroll.TemplatedParent is ScrollViewer { ScrollableHeight: <= 0 } && (box.Top < view.Top - Slack || box.Bottom > view.Bottom + Slack))
                            findings.Add("cortado na vertical: " + name);
                    }
                    box.Intersect(view);
                    if (box.IsEmpty) return; // rolado para fora: alcancavel pela rolagem
                }
                else if (a is FrameworkElement f && System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(f) is { } clip && !InTextBox(e))
                {
                    var area = f.TransformToAncestor(root).TransformBounds(clip.Bounds);
                    if (box.Left < area.Left - Slack || box.Top < area.Top - Slack || box.Right > area.Right + Slack || box.Bottom > area.Bottom + Slack)
                    {
                        findings.Add($"cortado por {f.GetType().Name}: {name} {box} fora de {area}");
                        break;
                    }
                }
            }
            if (box.Left < -Slack || box.Top < -Slack || box.Right > window.Right + Slack || box.Bottom > window.Bottom + Slack)
                findings.Add($"fora da janela: {name} {box}");

            if (e is TextBlock t && !InTextBox(e)) Text(t, name, findings);
            if (interactive)
            {
                if (e.ActualWidth < 32 - Slack || e.ActualHeight < 32 - Slack) findings.Add($"alvo menor que 32: {name} {e.ActualWidth:0}x{e.ActualHeight:0}");
                if (e is not ListBoxItem && string.IsNullOrWhiteSpace(UIElementAutomationPeer.CreatePeerForElement(e)?.GetName()))
                    findings.Add("sem nome de automacao: " + name);
            }
            if (e is Treemap && string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(e)))
                findings.Add("sem nome de automacao: " + name);

            leaves.Add(new(e, box));
        }
    }

    public static bool Visible(FrameworkElement e, Visual root)
    {
        var box = Bounds(e, root);
        for (var a = VisualTreeHelper.GetParent(e); a is not null && a != root; a = VisualTreeHelper.GetParent(a))
        {
            if (a is not ScrollContentPresenter scroll) continue;
            box.Intersect(Bounds(scroll, root));
            if (box.IsEmpty || box.Height < 1) return false;
        }
        return true;
    }

    static bool InTextBox(DependencyObject e)
    {
        for (var a = VisualTreeHelper.GetParent(e); a is not null; a = VisualTreeHelper.GetParent(a))
            if (a is TextBox) return true;
        return false;
    }

    static void Lists(ListBox list, List<string> findings)
    {
        if (list.Items.Count == 0) return;
        var needed = Math.Min(list.Items.Count, 2) * (list.ItemContainerStyle == Application.Current.Resources["Curta"] ? 32 : 40);
        if (list.ActualHeight < needed - Slack) findings.Add($"lista espremida: {list.ActualHeight:0}px para {list.Items.Count} itens");
        var peer = UIElementAutomationPeer.CreatePeerForElement(list);
        peer.ResetChildrenCache();
        if (list.Items.Count < 100 && peer.GetChildren()?.Any(c => string.IsNullOrWhiteSpace(c.GetName())) == true) findings.Add("item de lista sem nome de automacao");
    }

    static void Text(TextBlock t, string name, List<string> findings)
    {
        if (t.FontSize < 16) findings.Add($"texto menor que 16: {name}");
        if (t.Text.Contains('\u2014') || t.Text.Contains('\u2013')) findings.Add("travessao: " + name);
        if (t.Text.Contains("??")) findings.Add("chave sem traducao: " + name);

        var full = new FormattedText(t.Text, Loc.Culture, t.FlowDirection, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch),
            t.FontSize, Brushes.White, null, TextOptions.GetTextFormattingMode(t), VisualTreeHelper.GetDpi(t).PixelsPerDip);
        bool truncated;
        if (t.TextWrapping == TextWrapping.NoWrap) truncated = full.WidthIncludingTrailingWhitespace > t.ActualWidth + 1.5;
        else
        {
            full.MaxTextWidth = Math.Max(t.ActualWidth, 1);
            truncated = full.Height > t.ActualHeight + 4;
        }
        if (truncated && t.TextTrimming == TextTrimming.None) findings.Add($"texto cortado: {name} ({full.Width:0} em {t.ActualWidth:0})");
        else if (truncated && !HasTip(t)) findings.Add("truncado sem dica: " + name);

        if (!t.IsEnabled || t.Foreground is not SolidColorBrush fg) return;
        for (DependencyObject? a = t; a is not null; a = VisualTreeHelper.GetParent(a))
        {
            var bg = a switch { Border b => b.Background, Panel p => p.Background, Window w => w.Background, _ => null };
            if (bg is not SolidColorBrush { Color.A: 255, Opacity: >= 1 } solid) continue;
            var ratio = Contrast(fg.Color, solid.Color);
            if (ratio < 4.5) findings.Add($"contraste {ratio:0.0}: {name} {fg.Color} sobre {solid.Color}");
            break;
        }
    }

    public static double Contrast(Color a, Color b)
    {
        static double Channel(byte v)
        {
            var c = v / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        static double Light(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (x, y) = (Light(a), Light(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    static bool HasTip(DependencyObject e)
    {
        for (DependencyObject? a = e; a is not null; a = VisualTreeHelper.GetParent(a))
            if (a is FrameworkElement { ToolTip: not null }) return true;
        return false;
    }

    static void Overlaps(List<Leaf> leaves, List<string> findings)
    {
        for (var i = 0; i < leaves.Count; i++)
            for (var j = i + 1; j < leaves.Count; j++)
            {
                var (a, b) = (leaves[i], leaves[j]);
                if (a.Element.IsAncestorOf(b.Element) || b.Element.IsAncestorOf(a.Element)) continue;
                var common = Rect.Intersect(a.Box, b.Box);
                if (!common.IsEmpty && common.Width > 1 && common.Height > 1)
                    findings.Add($"sobreposto: {Describe(a.Element)} x {Describe(b.Element)} ({common.Width:0}x{common.Height:0})");
            }
    }

    public static Rect Bounds(FrameworkElement e, Visual root) => e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize));

    static string Describe(FrameworkElement e)
    {
        var text = e switch
        {
            TextBlock t => t.Text,
            ContentControl { Content: string s } => s,
            _ => System.Windows.Automation.AutomationProperties.GetName(e),
        };
        text ??= "";
        return $"{e.GetType().Name} \"{(text.Length > 40 ? text[..40] + "..." : text)}\"";
    }

    public static void Png(FrameworkElement content, string path)
    {
        var size = content.RenderSize;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle((Brush)Application.Current.Resources["Fundo"], null, new Rect(size));
            var brush = new VisualBrush(content) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size) };
            dc.DrawRectangle(brush, null, new Rect(size));
        }
        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
