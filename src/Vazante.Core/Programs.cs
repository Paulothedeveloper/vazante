using System.Diagnostics;
using Microsoft.Win32;

namespace Vazante.Core;

public sealed record InstalledProgram(string Name, string? Version, string? Publisher, long? Bytes, string? InstallLocation, string? UninstallString, string RegistryKey, string? DisplayIcon = null);

public enum UninstallOutcome { Finished, StoppedWaiting, Failed, NoUninstaller }

public sealed record UninstallResult(UninstallOutcome Outcome, string? Error = null);

public static class Programs
{
    /// <summary>Somente leitura das chaves Uninstall.</summary>
    public static Task<IReadOnlyList<InstalledProgram>> ListAsync() => Task.Run<IReadOnlyList<InstalledProgram>>(() =>
    {
        var found = new Dictionary<string, InstalledProgram>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (uninstall is null) continue;
            foreach (var name in uninstall.GetSubKeyNames())
            {
                using var k = uninstall.OpenSubKey(name);
                if (k?.GetValue("DisplayName") is not string display || display.Length == 0) continue;
                if (k.GetValue("SystemComponent") is 1 || k.GetValue("ParentKeyName") is not null) continue;
                var version = k.GetValue("DisplayVersion") as string;
                found.TryAdd(display + "|" + version, new(display, version, k.GetValue("Publisher") as string,
                    k.GetValue("EstimatedSize") is int kb ? kb * 1024L : null,
                    k.GetValue("InstallLocation") as string, k.GetValue("UninstallString") as string, k.Name,
                    k.GetValue("DisplayIcon") as string));
            }
        }
        return found.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    });

    /// <summary>Separa executavel e argumentos, sem acrescentar nada. Null se nao der para saber com seguranca.</summary>
    public static (string Exe, string Args)? Split(string command, Func<string, bool> exists)
    {
        command = Environment.ExpandEnvironmentVariables(command).Trim();
        string exe, args;
        if (command.StartsWith('"'))
        {
            var close = command.IndexOf('"', 1);
            if (close < 0) return null;
            (exe, args) = (command[1..close], command[(close + 1)..].Trim());
        }
        else
        {
            var ends = new List<int>();
            for (var i = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); i >= 0; i = command.IndexOf(".exe", i + 4, StringComparison.OrdinalIgnoreCase))
                if (i + 4 == command.Length || command[i + 4] == ' ') ends.Add(i + 4);
            var space = command.IndexOf(' ');
            var end = ends.Count > 0 ? ends.FirstOrDefault(n => exists(command[..n]), ends[0]) : space < 0 ? command.Length : space;
            (exe, args) = (command[..end], command[end..].Trim());
        }
        if (exe.Length == 0 || exe.Any(c => c < ' ') || exe.Contains("://", StringComparison.Ordinal)) return null;
        if (exe.StartsWith(@"\\", StringComparison.Ordinal) || exe.StartsWith("//", StringComparison.Ordinal)) return null;
        if (!Path.IsPathFullyQualified(exe))
        {
            // Nome solto (MsiExec, powershell, winget) so vale destas pastas, para nao executar um impostor da pasta atual.
            if (exe.Contains('\\') || exe.Contains('/') || exe.Contains(':')) return null;
            var file = Path.HasExtension(exe) ? exe : exe + ".exe";
            var system = Environment.SystemDirectory;
            string[] trusted = [system, Path.Combine(system, "WindowsPowerShell", "v1.0"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps")];
            exe = trusted.Select(d => Path.Combine(d, file)).FirstOrDefault(exists, Path.Combine(system, file));
        }
        else if (exe.Length < 3 || !char.IsAsciiLetter(exe[0]) || exe[1] != ':' || exe[2] is not ('\\' or '/'))
            return null;
        return (exe, args);
    }
}

/// <param name="start">Inicia o processo (lanca se falhar) e devolve a tarefa que termina quando ele sai.</param>
public sealed class Uninstaller(Env env, Func<ProcessStartInfo, Task> start)
{
    /// <summary>A trava cobre so o disparo. Cancelar <paramref name="stopWaiting"/> para de esperar, sem matar nada.</summary>
    public async Task<UninstallResult> RunAsync(InstalledProgram program, CancellationToken stopWaiting = default)
    {
        // O comando vem de chave que o usuario grava: elevado, ele herdaria o privilegio.
        env.RefuseElevated();
        if (string.IsNullOrWhiteSpace(program.UninstallString) || Programs.Split(program.UninstallString, File.Exists) is not { } command)
            return new(UninstallOutcome.NoUninstaller);
        Task exit;
        using (OpLock.Acquire(env.LockName))
        {
            try { exit = start(new ProcessStartInfo(command.Exe, command.Args) { UseShellExecute = true }); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return new(UninstallOutcome.Failed, e.Message); }
        }
        env.Activity.Add(new(DateTime.UtcNow, "programas", "desinstalador: " + program.Name, 1, 0, 0, null));
        try { await exit.WaitAsync(stopWaiting).ConfigureAwait(false); }
        catch (OperationCanceledException) { return new(UninstallOutcome.StoppedWaiting); }
        return new(UninstallOutcome.Finished);
    }
}
