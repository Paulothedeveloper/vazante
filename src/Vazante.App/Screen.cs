using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Vazante.Core;

namespace Vazante.App;

/// <summary>Resultado a mostrar acima do conteudo; os textos sao funcoes para acompanhar o idioma.</summary>
internal sealed record Notice(Func<string> Text, Func<IReadOnlyList<Row>>? Details = null, bool Failed = false,
    Func<string>? ActionLabel = null, Action? Action = null, string ActionId = "notice.action");

/// <summary>Base das telas: titulo, barra de acoes, aviso e os estados carregando / erro / vazio / conteudo.</summary>
internal abstract partial class Screen(Shell shell) : IDisposable
{
    protected readonly Shell Shell = shell;
    protected Data Data => Shell.Data;

    public abstract string Id { get; }
    public ContentControl View { get; } = new() { Focusable = false };
    public Notice? Notice { get; set; }
    public bool Loading { get; private set; }
    public Exception? Error { get; private set; }

    CancellationTokenSource? current;
    Func<Task>? retry;
    TextBlock? progressText;
    ProgressBar? progressBar;
    double? progressRatio;
    string cancelKey = "cancel";
    Func<string> progress = () => Loc.T("loading");

    /// <summary>A tela foi aberta.</summary>
    public virtual void Shown() { }

    /// <summary>Ha trabalho de fundo desta tela (o teste espera terminar).</summary>
    internal virtual bool Pending => false;

    protected virtual string Title => Loc.T("nav." + Id);
    /// <summary>So o que nao e obvio pelo titulo (o aviso da quarentena).</summary>
    protected virtual string? Description => null;
    /// <summary>Linhas acima do conteudo, nesta ordem: de onde (unidade), o que ver (abas), o que fazer (acoes).</summary>
    protected virtual IEnumerable<UIElement> Chooser() => [];
    protected virtual IEnumerable<UIElement> Tabs() => [];
    protected virtual IEnumerable<UIElement> Toolbar() => [];
    /// <summary>Saida de uma tela com erro: as acoes normais agiriam sobre dados de antes da falha.</summary>
    protected virtual IEnumerable<UIElement> Escape() => [];
    protected abstract UIElement Body();
    /// <summary>Painel a direita, na altura toda da tela.</summary>
    protected virtual UIElement? Aside() => null;

    // Revisita mostra o que ja tinha e rele em silencio; o esqueleto e so para a primeira carga.
    bool loaded, reading, wasBusy;
    string? keepFocus;
    Notice? shownNotice;
    UIElement? content;

    /// <summary>Larga a leitura em andamento: o resultado dela nao vale mais.</summary>
    protected void Abandon()
    {
        current?.Cancel();
        current?.Dispose();
        current = null;
        Loading = false;
    }

    public virtual void Dispose()
    {
        current?.Cancel();
        current?.Dispose();
        current = null;
    }

    /// <summary>Conteudo novo (outra pasta): a proxima leitura nao pode mostrar o antigo.</summary>
    protected void Forget() => loaded = false;

    /// <summary>Redesenha com entrada animada do conteudo (troca de aba).</summary>
    protected void Swap()
    {
        Render();
        if (content is not null) Ui.Enter(content, Shell.Animate);
    }

    public void Render()
    {
        var silent = Loading && reading && loaded;
        var busy = Loading && !silent;
        var focused = Keyboard.FocusedElement as FrameworkElement;
        var focusId = focused is not null && View.IsAncestorOf(focused) ? AutomationProperties.GetAutomationId(focused) : null;
        if (!string.IsNullOrEmpty(focusId)) keepFocus = focusId;
        else if (focused is not null && !ReferenceEquals(focused, Shell)) keepFocus = null;

        var heading = Ui.Line(Title, Ui.Title, weight: FontWeights.Bold);
        heading.Margin = new(0, 0, 0, 8);
        var panel = Ui.Fill(heading.Dock(Dock.Top));
        // Aviso com detalhes ocupa o lugar da descricao: a lista nao pode ficar espremida.
        if (Description is { } text && Notice?.Details is null)
        {
            var description = Ui.Wrap(text, color: "Texto2");
            description.Margin = new(0, 0, 0, 12);
            panel.Children.Add(description.Dock(Dock.Top));
        }
        if (!busy && Shell.Hint(Id) is { } hint) panel.Children.Add(hint.Dock(Dock.Top));

        if (!busy)
            foreach (var group in new[] { Chooser(), Tabs(), Error is null ? Toolbar() : Escape() })
            {
                var row = new WrapPanel { MinHeight = 48 };
                foreach (var item in group) row.Children.Add(item);
                if (row.Children.Count == 0) continue;
                panel.Children.Add(new ScrollViewer { Content = row, MaxHeight = 96, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, IsEnabled = !silent, Margin = new(0, 0, 0, 8) }.Dock(Dock.Top));
            }
        if (Notice is not null)
        {
            var banner = Banner(Notice);
            if (!ReferenceEquals(Notice, shownNotice)) Ui.Enter(banner, Shell.Animate);
            panel.Children.Add(banner.Dock(Dock.Top));
        }
        shownNotice = Notice;

        progressText = null;
        progressBar = null;
        content = busy ? LoadingView() : Error is not null ? ErrorView() : Body();
        content.IsEnabled = !silent;
        panel.Children.Add(content);
        panel.Margin = new(24, 10, 24, 16);

        UIElement view = panel;
        if (!busy && Error is null && Aside() is { } aside)
        {
            aside.IsEnabled = !silent;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new());
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(0.42, GridUnitType.Star), MinWidth = 300, MaxWidth = 340 });
            grid.Children.Add(panel);
            Grid.SetColumn(aside, 1);
            grid.Children.Add(aside);
            view = grid;
        }
        View.Content = view;
        if (wasBusy && !busy) Ui.Enter(content, Shell.Animate);
        wasBusy = busy;
        if (keepFocus is not null && !silent) Shell.Focus(busy ? "cancel" : keepFocus);
    }

    UIElement LoadingView()
    {
        var stack = new StackPanel();
        stack.Children.Add(Ui.Skeleton(Shell.Animate));
        progressText = Ui.Wrap(progress(), color: "Texto2");
        progressText.Margin = new(0, 12, 0, 0);
        stack.Children.Add(progressText);
        var bar = new ProgressBar
        {
            IsIndeterminate = progressRatio is null && Shell.Animate,
            Minimum = 0,
            Maximum = 1,
            Value = progressRatio ?? 0,
            Margin = new(0, 8, 0, 16),
        };
        progressBar = bar;
        AutomationProperties.SetName(bar, Loc.T("loading"));
        stack.Children.Add(bar);
        var cancel = Ui.Button("cancel", Loc.T(cancelKey), () => current?.Cancel());
        cancel.HorizontalAlignment = HorizontalAlignment.Left;
        stack.Children.Add(cancel);
        return stack;
    }

    UIElement ErrorView()
    {
        var stack = new StackPanel { Margin = new(0, 24, 0, 0), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
        var message = Ui.Wrap(Loc.T("error", Loc.Reason(Describe(Error!))), Ui.Lead);
        message.FontWeight = FontWeights.Bold;
        stack.Children.Add(message);
        var help = Ui.Wrap(Loc.T("error.help"), color: "Texto2");
        help.Margin = new(0, 8, 0, 16);
        stack.Children.Add(help);
        var button = Ui.Button("retry", Loc.T("retry"), () => { _ = retry!(); }, "Primario");
        button.HorizontalAlignment = HorizontalAlignment.Left;
        stack.Children.Add(button);
        return stack;
    }

    protected static string Describe(Exception e) => e switch
    {
        UnauthorizedAccessException => "acesso negado",
        System.IO.InvalidDataException or InvalidOperationException => e.Message,
        System.IO.IOException io => io.Message == "unidade nao encontrada" ? io.Message : Core.Native.Reason(io),
        _ => "erro inesperado",
    };

    FrameworkElement Banner(Notice notice)
    {
        var text = Ui.Wrap(notice.Text());
        text.MaxHeight = 48;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.ToolTip = text.Text;
        text.VerticalAlignment = VerticalAlignment.Center;
        var box = new Border
        {
            Background = Ui.Brush("Painel"),
            BorderBrush = Ui.Brush(notice.Failed ? "Vermelho" : "Borda"),
            BorderThickness = new(1),
            CornerRadius = new(12),
            Padding = new(14, 10, 10, 10),
            Margin = new(0, 0, 0, 12),
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        if (notice.ActionLabel is not null && notice.Action is not null)
        {
            var act = Ui.Button(notice.ActionId, notice.ActionLabel(), notice.Action, "Primario");
            act.Margin = new(12, 0, 0, 0);
            actions.Children.Add(act);
        }
        var dismiss = Ui.Button("dismiss", Loc.T("dismiss"), () => Leave(box));
        dismiss.Margin = new(8, 0, 0, 0);
        actions.Children.Add(dismiss);
        var stack = new StackPanel();
        stack.Children.Add(Ui.Fill(actions.Dock(Dock.Right), text));
        if (notice.Details?.Invoke() is { Count: > 0 } rows)
        {
            var list = Ui.List(notice.Text(), rows, new Cols());
            AutomationProperties.SetAutomationId(list, "details");
            list.ItemTemplate = (DataTemplate)Application.Current.Resources["LinhaCurta"];
            list.ItemContainerStyle = Ui.Style("Curta");
            list.MaxHeight = 80;
            list.Margin = new(0, 8, 0, 0);
            stack.Children.Add(list);
        }
        box.Child = stack;
        return box;
    }

    /// <summary>Saida do aviso: some e so depois sai da tela.</summary>
    void Leave(UIElement banner)
    {
        var leaving = Notice;
        var finished = false;
        System.Windows.Threading.DispatcherTimer? guard = null;
        void Gone()
        {
            if (finished) return;
            finished = true;
            guard?.Stop();
            if (!ReferenceEquals(Notice, leaving)) return;
            Notice = null;
            Render();
        }
        if (!Shell.Animate) { Gone(); return; }
        banner.IsHitTestVisible = false;
        banner.BeginAnimation(UIElement.OpacityProperty, null);
        var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120));
        fade.Completed += (_, _) => Gone();
        if (banner is FrameworkElement fe) fe.Unloaded += (_, _) => Gone();
        guard = new() { Interval = TimeSpan.FromMilliseconds(150) };
        guard.Tick += (_, _) => Gone();
        guard.Start();
        banner.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}
