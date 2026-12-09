using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Vazante.Core;

public enum ProcessSafety { SafeUser, ElevatedOrProtected, CriticalSystem, Self }

public sealed record ProcessActionResult(bool Ok, string? Reason = null, long BytesFreed = 0);

/// <summary>
/// Inspecao detalhada e controle seguro de processos (encerrar, encerrar arvore, alterar prioridade,
/// liberar working set/RAM). Protege processos criticos do Windows e o proprio Vazante contra encerramento acidental.
/// </summary>
public static class ProcessControl
{
    static readonly HashSet<string> CriticalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services",
        "lsass", "lsaiso", "fontdrvhost", "dwm", "memory compression", "secure system",
        "svchost", "ntoskrnl", "winresume", "audiodg", "sihost", "ctfmon", "taskhostw",
        "spoolsv", "wudfhost", "dasHost", "vmmem", "vmmemwsl", "msmpeng", "nissrv", "securityhealthservice",
    };

    const uint ProcessQueryLimitedInfo = 0x1000;
    const uint ProcessSetQuota = 0x0100;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint flags, [Out] char[] exeName, ref uint size);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool EmptyWorkingSet(IntPtr hProcess);

    public static bool IsCriticalSystemName(string name, int pid) =>
        pid <= 4 || CriticalNames.Contains(name);

    public static ProcessSafety Classify(ProcessInfo p)
    {
        if (p.IsSelf || p.Id == Environment.ProcessId) return ProcessSafety.Self;
        if (p.IsSystem || IsCriticalSystemName(p.Name, p.Id)) return ProcessSafety.CriticalSystem;
        if (p.Elevated) return ProcessSafety.ElevatedOrProtected;
        return ProcessSafety.SafeUser;
    }

    /// <summary>Tenta ler o caminho completo do executavel sem exigir privilegio total.</summary>
    public static string? TryGetExecutablePath(int pid)
    {
        if (pid <= 4) return null;
        var h = OpenProcess(ProcessQueryLimitedInfo, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var buf = new char[1024];
            uint len = (uint)buf.Length;
            return QueryFullProcessImageNameW(h, 0, buf, ref len) && len > 0 ? new string(buf, 0, (int)len) : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Encerra um processo (ou sua arvore) recusando processos criticos do sistema e o proprio Vazante.</summary>
    public static ProcessActionResult Terminate(Env env, ProcessInfo target, bool entireTree = false)
    {
        env.RefuseElevated();
        var safety = Classify(target);
        if (safety is ProcessSafety.Self or ProcessSafety.CriticalSystem)
            return new(false, "processo protegido");
        try
        {
            using var p = Process.GetProcessById(target.Id);
            if (!p.ProcessName.Equals(target.Name, StringComparison.OrdinalIgnoreCase))
                return new(false, "alterado");
            if (!entireTree && p.MainWindowHandle != IntPtr.Zero)
            {
                p.CloseMainWindow();
                if (p.WaitForExit(1500))
                {
                    env.Activity.Add(new(DateTime.UtcNow, "desempenho", "encerrar processo: " + target.Name, 1, 0, target.WorkingSet, null));
                    return new(true, null, target.WorkingSet);
                }
            }
            p.Kill(entireProcessTree: entireTree);
            p.WaitForExit(3000);
            var action = (entireTree ? "encerrar arvore: " : "encerrar processo: ") + target.Name;
            env.Activity.Add(new(DateTime.UtcNow, "desempenho", action, 1, 0, target.WorkingSet, null));
            return new(true, null, target.WorkingSet);
        }
        catch (ArgumentException) { return new(false, "nao encontrado"); }
        catch (InvalidOperationException) { return new(false, "nao encontrado"); }
        catch (Win32Exception) { return new(false, "acesso negado"); }
    }

    /// <summary>Altera a prioridade de CPU do processo (nunca permite RealTime nem processos criticos/proprio).</summary>
    public static ProcessActionResult SetPriority(Env env, ProcessInfo target, ProcessPriorityClass priority)
    {
        env.RefuseElevated();
        if (priority == ProcessPriorityClass.RealTime) return new(false, "processo protegido");
        var safety = Classify(target);
        if (safety is ProcessSafety.Self or ProcessSafety.CriticalSystem)
            return new(false, "processo protegido");
        try
        {
            using var p = Process.GetProcessById(target.Id);
            if (!p.ProcessName.Equals(target.Name, StringComparison.OrdinalIgnoreCase))
                return new(false, "alterado");
            p.PriorityClass = priority;
            env.Activity.Add(new(DateTime.UtcNow, "desempenho", "prioridade: " + target.Name, 1, 0, 0, null));
            return new(true);
        }
        catch (ArgumentException) { return new(false, "nao encontrado"); }
        catch (InvalidOperationException) { return new(false, "nao encontrado"); }
        catch (Win32Exception) { return new(false, "acesso negado"); }
    }

    /// <summary>Libera paginas ociosas da RAM (EmptyWorkingSet) de um processo especifico sem fecha-lo.</summary>
    public static ProcessActionResult TrimWorkingSet(Env env, ProcessInfo target)
    {
        env.RefuseElevated();
        if (target.Id <= 4) return new(false, "processo protegido");
        long before = target.WorkingSet;
        var h = OpenProcess(ProcessQueryLimitedInfo | ProcessSetQuota, false, target.Id);
        if (h == IntPtr.Zero) return new(false, "acesso negado");
        try
        {
            if (!EmptyWorkingSet(h)) return new(false, "acesso negado");
        }
        finally { CloseHandle(h); }

        long freed = 0;
        try
        {
            using var p = Process.GetProcessById(target.Id);
            p.Refresh();
            freed = Math.Max(0, before - p.WorkingSet64);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { }
        env.Activity.Add(new(DateTime.UtcNow, "desempenho", "liberar ram: " + target.Name, 1, 0, freed, null));
        return new(true, null, freed);
    }
}
