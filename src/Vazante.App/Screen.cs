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

    protected virtual IEnumerable<UIElement> Toolbar() => [];
    protected abstract UIElement Body();

    public void Render()
    {
        var focused = Keyboard.FocusedElement as FrameworkElement;
        var focusId = focused is not null && View.IsAncestorOf(focused) ? AutomationProperties.GetAutomationId(focused) : null;

        var title = Ui.Line(Loc.T("nav." + Id), 24, weight: FontWeights.SemiBold);
        var description = Ui.Wrap(Loc.T("desc." + Id), color: "Texto2");
        description.Margin = new(0, 2, 0, 12);
        var panel = Ui.Fill(title.Dock(Dock.Top), description.Dock(Dock.Top));

        if (!Loading)
        {
            var tools = new WrapPanel();
            foreach (var tool in Toolbar()) tools.Children.Add(tool);
            if (tools.Children.Count > 0) panel.Children.Add(tools.Dock(Dock.Top));
        }
        if (Notice is not null) panel.Children.Add(Banner(Notice).Dock(Dock.Top));

        progressText = null;
        if (Loading) panel.Children.Add(LoadingView());
        else if (Error is not null) panel.Children.Add(ErrorView());
        else panel.Children.Add(Body());

        panel.Margin = new(24, 16, 24, 16);
        View.Content = panel;
        if (focusId is not null) Shell.Focus(Loading ? "cancel" : focusId);
    }

    UIElement LoadingView()
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 32, 0, 0), Width = 360 };
        progressText = Ui.Wrap(progress(), color: "Texto2");
        progressText.TextAlignment = TextAlignment.Center;
        stack.Children.Add(progressText);
        var bar = new ProgressBar { IsIndeterminate = Shell.Animate, Margin = new(0, 12, 0, 16) };
        AutomationProperties.SetName(bar, Loc.T("loading"));
        stack.Children.Add(bar);
        var cancel = Ui.Button("cancel", Loc.T("cancel"), () => current?.Cancel());
        cancel.HorizontalAlignment = HorizontalAlignment.Center;
        cancel.Margin = new(0);
        stack.Children.Add(cancel);
        return stack;
    }

    UIElement ErrorView()
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 32, 0, 0), MaxWidth = 480 };
        var message = Ui.Wrap(Loc.T("error", Loc.Reason(Describe(Error!))));
        message.TextAlignment = TextAlignment.Center;
        message.Margin = new(0, 0, 0, 16);
        stack.Children.Add(message);
        var button = Ui.Button("retry", Loc.T("retry"), () => { _ = retry!(); }, "Primario");
        button.HorizontalAlignment = HorizontalAlignment.Center;
        button.Margin = new(0);
        stack.Children.Add(button);
        return stack;
    }

    protected static string Describe(Exception e) => e switch
    {
        UnauthorizedAccessException => "acesso negado",
        System.IO.InvalidDataException or InvalidOperationException => e.Message,
        System.IO.IOException io => io.Message == "unidade nao encontrada" ? io.Message : Core.Native.Reason(io),
        _ => e.GetType().Name,
    };

    UIElement Banner(Notice notice)
    {
        var text = Ui.Wrap(notice.Text());
        text.MaxHeight = 56;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.ToolTip = text.Text;
        text.VerticalAlignment = VerticalAlignment.Center;
        var dismiss = Ui.Button("dismiss", Loc.T("dismiss"), () => { Notice = null; Render(); });
        dismiss.Margin = new(12, 0, 0, 0);
        dismiss.VerticalAlignment = VerticalAlignment.Top;
        var panel = Ui.Fill(dismiss.Dock(Dock.Right), text);
        var stack = new StackPanel();
        stack.Children.Add(panel);
        if (notice.Details?.Invoke() is { Count: > 0 } rows)
        {
            var list = Ui.List(notice.Text(), rows);
            AutomationProperties.SetAutomationId(list, "details");
            list.MaxHeight = 96;
            list.Margin = new(0, 8, 0, 0);
            stack.Children.Add(list);
        }
        return new Border
        {
            BorderBrush = Ui.Brush(notice.Failed ? "Alerta" : "Mare"),
            BorderThickness = new(3, 0, 0, 0),
            Background = Ui.Brush("Superficie"),
            Padding = new(12, 8, 12, 8),
            Margin = new(0, 0, 0, 12),
            Child = stack,
        };
    }

    protected void SetProgress(Func<string> text)
    {
        progress = text;
        if (progressText is not null) progressText.Text = text();
    }

    void Redraw()
    {
        if (Shell.Current == this) Render();
    }

    /// <summary>Leitura com estado carregando. Com <paramref name="abandon"/>, cancelar larga o resultado na hora.</summary>
    protected async Task Load<T>(Func<CancellationToken, Task<T>> fetch, Action<T> apply, bool abandon = true)
    {
        current?.Cancel();
        var mine = current = new CancellationTokenSource();
        retry = () => Load(fetch, apply, abandon);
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
            Notice = summary(await operation(report, mine.Token));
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
