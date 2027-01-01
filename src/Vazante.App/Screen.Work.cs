using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Vazante.Core;

namespace Vazante.App;

/// <summary>Leitura, operacao com progresso e o resumo do resultado.</summary>
internal abstract partial class Screen
{
    protected void SetProgress(Func<string> text, double? ratio = null)
    {
        progress = text;
        progressRatio = ratio;
        if (progressText is not null) progressText.Text = text();
        if (progressBar is not null)
        {
            if (ratio is { } r)
            {
                progressBar.IsIndeterminate = false;
                progressBar.Value = Math.Clamp(r, 0, 1);
            }
            else
            {
                progressBar.IsIndeterminate = Shell.Animate;
            }
        }
    }

    protected void Redraw()
    {
        if (Shell.Current == this) Render();
    }

    protected Task Load<T>(Func<CancellationToken, Task<T>> fetch, Action<T> apply, bool abandon = true, string stopButtonKey = "cancel")
    {
        cancelKey = stopButtonKey;
        return LoadCore(fetch, apply, abandon);
    }

    async Task LoadCore<T>(Func<CancellationToken, Task<T>> fetch, Action<T> apply, bool abandon)
    {
        current?.Cancel();
        var mine = current = new CancellationTokenSource();
        var stopKey = cancelKey;
        retry = () => Load(fetch, apply, abandon, stopKey);
        // Analise pedida pelo usuario (abandon false) sempre mostra o progresso.
        reading = abandon;
        Loading = true;
        Error = null;
        progressRatio = null;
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
        progressRatio = null;
        cancelKey = "cancel";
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
        progressRatio = total > 0 ? 0 : null;
        progress = () => Loc.T("working", Loc.Number(0), Loc.Number(total));
        Redraw();
        try
        {
            var report = new Progress<int>(n =>
            {
                if (current == mine) LastStep = n;
                if (current == mine && Loading)
                    SetProgress(() => Loc.T("working", Loc.Number(n), Loc.Number(total)),
                        total > 0 ? Math.Clamp((double)n / total, 0, 1) : null);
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
        progressRatio = null;
        Shell.EndOperation();
        Redraw();
    }

    /// <summary>Operacao longa (ex.: restauracao multi-GB) com telemetria continua por bytes, velocidade, ETA e barra determinada.</summary>
    protected async Task OperateRich<T, TProg>(
        int total,
        Func<string> initialText,
        Func<IProgress<int>, IProgress<TProg>, CancellationToken, Task<T>> operation,
        Func<TProg, TimeSpan, (string Text, double? Ratio)> format,
        Func<T, Notice> summary)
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
        progressRatio = 0;
        progress = initialText;
        Redraw();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var hasLast = false;
        TProg last = default!;
        var clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        clock.Tick += (_, _) =>
        {
            if (current != mine || !Loading || !hasLast) return;
            var (txt, ratio) = format(last, sw.Elapsed);
            SetProgress(() => txt, ratio);
        };
        clock.Start();

        try
        {
            var countReport = new Progress<int>(n =>
            {
                if (current == mine) LastStep = n;
            });
            var detailReport = new Progress<TProg>(p =>
            {
                if (current != mine || !Loading) return;
                last = p;
                hasLast = true;
                var (txt, ratio) = format(p, sw.Elapsed);
                SetProgress(() => txt, ratio);
            });
            Notice = summary(await operation(new Paced<int>(countReport, n => n >= total), detailReport, mine.Token));
        }
        catch (OperationCanceledException) { Notice = new(() => Loc.T("cancelled")); }
        catch (BusyException) { Notice = new(() => Loc.T("busy"), Failed: true); }
        catch (Exception e)
        {
            CrashLog.Write(Data.Env, e);
            Notice = new(() => Loc.T("error", Loc.Reason(Describe(e))), Failed: true);
        }
        finally
        {
            clock.Stop();
            sw.Stop();
        }
        Loading = false;
        progressRatio = null;
        Shell.EndOperation();
        Redraw();
    }

    /// <summary>
    /// Para a confirmacao: em que disco a quarentena fica e, se for o mesmo, que o espaco so volta ao esvazia-la
    /// (com o tamanho de hoje).
    /// </summary>
    protected async Task<Func<string>> DiskNote(IReadOnlyList<FileEntry> files)
    {
        var plan = await Task.Run(() =>
        {
            var to = new Batches(Data.Env).Destinations(files);
            var all = to.Any(d => d.From == d.To) ? Data.Batches() : [];
            return to.Select(d => (d.From, d.To, Held: Core.Batches.QuarantineBytes(all, d.To))).ToList();
        });
        static string Drive(string root) => root.TrimEnd('\\');
        return () => string.Concat(plan.Select(d => "\n\n" + (d.From == d.To
            ? Loc.T("q.same", Drive(d.To), Loc.Bytes(d.Held))
            : Loc.T("q.other", Drive(d.To), Drive(d.From)))));
    }

    internal static Notice Summary(OpResult r)
    {
        // Ficou no mesmo disco: dizer, senao "concluido" parece espaco livre.
        string Stayed() => r.SameDiskBytes > 0 ? " " + Loc.T("q.stayed", Loc.Bytes(r.SameDiskBytes)) : "";
        IReadOnlyList<Row> Skipped() => r.Skipped.Select(s => new Row { Title = s.Path, Value = "", Extra = Loc.Reason(s.Reason) }).ToList();
        return r.Aborted ? new(() => Loc.T("aborted", Loc.Number(r.Done)) + Stayed(), Skipped, true)
            : r.Cancelled ? new(() => Loc.T("stopped", Loc.Number(r.Done), Loc.Bytes(r.Bytes)) + Stayed(), Skipped)
            : r.Skipped.Count > 0 ? new(() => Loc.T("partial", Loc.Number(r.Done), Loc.Bytes(r.Bytes), Loc.Number(r.Skipped.Count)) + Stayed(), Skipped)
            : new(() => Loc.T("done", Loc.Number(r.Done), Loc.Bytes(r.Bytes)) + Stayed());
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
