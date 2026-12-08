using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Vazante.Core;

namespace Vazante.App;

/// <summary>Leitura, operacao com progresso e o resumo do resultado.</summary>
internal abstract partial class Screen
{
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
