using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Vazante.Core;

namespace Vazante.App;

/// <summary>Resultado a mostrar acima do conteudo; os textos sao funcoes para acompanhar o idioma.</summary>
internal sealed record Notice(Func<string> Text, Func<IReadOnlyList<Row>>? Details = null, bool Failed = false);

/// <summary>Base das telas: titulo, barra de acoes, aviso e os estados carregando / erro / vazio / conteudo.</summary>
internal abstract class Screen(Shell shell)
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
        current = null;
        Loading = false;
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

        var heading = Ui.Line(Title, Ui.Title, weight: FontWeights.ExtraBold);
        heading.Margin = new(0, 0, 0, 12);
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
            foreach (var group in new[] { Chooser(), Tabs(), Toolbar() })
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
        content = busy ? LoadingView() : Error is not null ? ErrorView() : Body();
        content.IsEnabled = !silent;
        panel.Children.Add(content);
        panel.Margin = new(24, 8, 24, 16);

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
        var bar = new ProgressBar { IsIndeterminate = Shell.Animate, Margin = new(0, 8, 0, 16) };
        AutomationProperties.SetName(bar, Loc.T("loading"));
        stack.Children.Add(bar);
        var cancel = Ui.Button("cancel", Loc.T("cancel"), () => current?.Cancel());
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
            BorderBrush = Ui.Brush(notice.Failed ? "Cobre" : "Painel"),
            BorderThickness = new(2),
            CornerRadius = new(8),
            Padding = new(12, 8, 8, 8),
            Margin = new(0, 0, 0, 12),
        };
        var dismiss = Ui.Button("dismiss", Loc.T("dismiss"), () => Leave(box));
        dismiss.Margin = new(12, 0, 0, 0);
        dismiss.VerticalAlignment = VerticalAlignment.Top;
        var stack = new StackPanel();
        stack.Children.Add(Ui.Fill(dismiss.Dock(Dock.Right), text));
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
        void Gone()
        {
            if (!ReferenceEquals(Notice, leaving)) return;
            Notice = null;
            Render();
        }
        if (!Shell.Animate) { Gone(); return; }
        var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120));
        fade.Completed += (_, _) => Gone();
        banner.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    protected void SetProgress(Func<string> text)
    {
        progress = text;
        if (progressText is not null) progressText.Text = text();
    }

    protected void Redraw()
    {
        if (Shell.Current == this) Render();
    }

    /// <summary>Leitura com estado carregando. Com <paramref name="abandon"/>, cancelar larga o resultado na hora.</summary>
    protected async Task Load<T>(Func<CancellationToken, Task<T>> fetch, Action<T> apply, bool abandon = true)
    {
        current?.Cancel();
        var mine = current = new CancellationTokenSource();
        retry = () => Load(fetch, apply, abandon);
        // Analise pedida pelo usuario (abandon false) sempre mostra o progresso.
        reading = abandon;
        Loading = true;
        Error = null;
        progress = () => Loc.T("loading");
        Redraw();
        try
        {
            var task = fetch(mine.Token);
            var result = abandon ? await task.WaitAsync(mine.Token) : await task;
            if (current != mine) return;
            apply(result);
            loaded = true;
        }
        catch (OperationCanceledException)
        {
            if (current != mine) return;
            Notice = new(() => Loc.T("cancelled"));
        }
        catch (Exception e)
        {
            if (current != mine) return;
            CrashLog.Write(Data.Env, e);
            Error = e;
        }
        Loading = false;
        Redraw();
    }

    /// <summary>Ultimo item informado pela operacao (a interface de teste confere que o progresso chega).</summary>
    internal int LastStep { get; private set; }

    /// <summary>Operacao que muda o disco: uma por vez, cancelavel entre itens, com resumo no fim.</summary>
    protected async Task Operate<T>(int total, Func<IProgress<int>, CancellationToken, Task<T>> operation, Func<T, Notice> summary)
    {
        if (Shell.BeginOperation() is not { } mine)
        {
            Notice = new(() => Loc.T("busy"), Failed: true);
            Redraw();
            return;
        }
        current = mine;
        reading = false;
        Loading = true;
        LastStep = 0;
        Notice = null;
        Error = null;
        progress = () => Loc.T("working", Loc.Number(0), Loc.Number(total));
        Redraw();
        try
        {
            var report = new Progress<int>(n =>
            {
                if (current == mine) LastStep = n;
                if (current == mine && Loading) SetProgress(() => Loc.T("working", Loc.Number(n), Loc.Number(total)));
            });
            Notice = summary(await operation(new Paced<int>(report, n => n >= total), mine.Token));
        }
        catch (BusyException) { Notice = new(() => Loc.T("busy"), Failed: true); }
        catch (Exception e)
        {
            CrashLog.Write(Data.Env, e);
            Notice = new(() => Loc.T("error", Loc.Reason(Describe(e))), Failed: true);
        }
        Loading = false;
        Shell.EndOperation();
        Redraw();
    }

    internal static Notice Summary(OpResult r)
    {
        IReadOnlyList<Row> Skipped() => r.Skipped.Select(s => new Row { Title = s.Path, Value = "", Extra = Loc.Reason(s.Reason) }).ToList();
        return r.Aborted ? new(() => Loc.T("aborted", Loc.Number(r.Done)), Skipped, true)
            : r.Cancelled ? new(() => Loc.T("stopped", Loc.Number(r.Done), Loc.Bytes(r.Bytes)), Skipped)
            : r.Skipped.Count > 0 ? new(() => Loc.T("partial", Loc.Number(r.Done), Loc.Bytes(r.Bytes), Loc.Number(r.Skipped.Count)), Skipped)
            : new(() => Loc.T("done", Loc.Number(r.Done), Loc.Bytes(r.Bytes)));
    }
}

/// <summary>Repassa no maximo a cada 90 ms (e sempre o ultimo): um aviso por item entope a fila da tela.</summary>
internal sealed class Paced<T>(IProgress<T> inner, Func<T, bool> final, Func<long>? clock = null) : IProgress<T>
{
    long next = long.MinValue;

    public void Report(T value)
    {
        var now = clock?.Invoke() ?? Environment.TickCount64;
        if (now < next && !final(value)) return;
        next = now + 90;
        inner.Report(value);
    }
}
