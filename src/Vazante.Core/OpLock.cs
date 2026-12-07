namespace Vazante.Core;

public sealed class BusyException() : Exception("operacao em andamento");

/// <summary>
/// Mutex nomeado com thread dona propria: pode ser liberado de qualquer thread (async) e nao e reentrante.
/// Mutex inacessivel (criado por instancia elevada) conta como ocupado.
/// </summary>
public sealed class OpLock : IDisposable
{
    public const string Operation = @"Local\Vazante-op", App = @"Local\Vazante-app", Recovery = @"Local\Vazante-recuperacao";

    readonly ManualResetEventSlim release = new();
    readonly Thread owner;

    OpLock(string name, TaskCompletionSource<bool> acquired)
    {
        owner = new Thread(() =>
        {
            try
            {
                using var mutex = new Mutex(false, name);
                bool ok;
                try { ok = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { ok = true; }
                acquired.SetResult(ok);
                if (!ok) return;
                release.Wait();
                mutex.ReleaseMutex();
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
            {
                acquired.TrySetResult(false);
            }
        }) { IsBackground = true };
        owner.Start();
    }

    public static OpLock? TryAcquire(string name)
    {
        var acquired = new TaskCompletionSource<bool>();
        var l = new OpLock(name, acquired);
        if (acquired.Task.Result) return l;
        l.owner.Join();
        return null;
    }

    public static OpLock Acquire(string name) => TryAcquire(name) ?? throw new BusyException();

    public void Dispose()
    {
        release.Set();
        owner.Join();
    }
}
