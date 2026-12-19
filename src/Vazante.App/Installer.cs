using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using Vazante.Core;
using static System.Environment;

namespace Vazante.App;

/// <summary>
/// Instalacao por usuario, sem admin. Os destinos sao fixos: nada vem de argumento. A quarentena nunca e
/// tocada; dados do app so saem se a pessoa marcar, e nunca o diario de um lote que ainda desfaz.
/// </summary>
internal static class Installer
{
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Vazante";

    static string Target => Path.Combine(GetFolderPath(SpecialFolder.LocalApplicationData), "Programs", "Vazante");
    static string Shortcut => Path.Combine(GetFolderPath(SpecialFolder.Programs), "Vazante.lnk");

    /// <summary>True quando este executavel esta rodando a partir da pasta instalada (%LOCALAPPDATA%\Programs\Vazante).</summary>
    internal static bool IsInstalledExecution() =>
        Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).Equals(Target, StringComparison.OrdinalIgnoreCase);

    /// <summary>Versao ja instalada quando e mais nova que esta; senao null.</summary>
    public static string? NewerInstalled()
    {
        var exe = Path.Combine(Target, "Vazante.exe");
        return File.Exists(exe) ? Newer(FileVersionInfo.GetVersionInfo(exe).FileVersion, typeof(Installer).Assembly.GetName().Version!) : null;
    }

    internal static string? Newer(string? installed, Version current) =>
        System.Version.TryParse(installed, out var found) && found > current ? found.ToString(3) : null;

    /// <summary>False se o app ou a Recuperacao estao abertos (copiar por cima deixaria versoes misturadas).</summary>
    public static bool Install()
    {
        if (NewerInstalled() is { } newer) throw new InvalidOperationException("downgrade recusado: instalada " + newer);
        return WhenClosed(OpLock.App, OpLock.Recovery, Copy);
    }

    static void Copy()
    {
        var source = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        Directory.CreateDirectory(Target);
        // So os arquivos do proprio app, mesmo que o exe esteja numa pasta com outras coisas.
        if (!source.Equals(Target, StringComparison.OrdinalIgnoreCase))
            foreach (var file in Directory.GetFiles(source, "Vazante*"))
                File.Copy(file, Path.Combine(Target, Path.GetFileName(file)), overwrite: true);
        var exe = Path.Combine(Target, "Vazante.exe");

        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        var link = shell.CreateShortcut(Shortcut);
        link.TargetPath = exe;
        link.Arguments = Startup.FullAdminArg;
        link.WorkingDirectory = Target;
        link.IconLocation = exe + ",0";
        link.Save();
        EnableShortcutRunAsAdmin(Shortcut);

        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "Vazante");
        key.SetValue("DisplayVersion", typeof(Installer).Assembly.GetName().Version!.ToString(3));
        key.SetValue("DisplayIcon", exe);
        key.SetValue("InstallLocation", Target);
        key.SetValue("UninstallString", $"\"{exe}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall --silent");
        key.SetValue("EstimatedSize", (int)(new DirectoryInfo(Target).EnumerateFiles().Sum(f => f.Length) / 1024), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    /// <summary>False se o app ou a Recuperacao estao abertos: o exe em uso ficaria orfao. Nada e removido.</summary>
    public static bool Uninstall(bool data = false) => WhenClosed(OpLock.App, OpLock.Recovery, () =>
    {
        if (data) ForgetData(KnownLocations.Env());
        Remove();
    });

    /// <summary>
    /// Preferencias, historico, registro e os diarios que nao desfazem mais nada. Lote em quarentena,
    /// organizado, interrompido ou suspeito fica, junto com os arquivos dele.
    /// </summary>
    internal static void ForgetData(Env env)
    {
        // Elevada nao apaga em pasta do usuario: um link ali viraria exclusao com privilegio.
        if (env.Elevated || !Directory.Exists(env.DataDir)) return;
        void Delete(string path)
        {
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        foreach (var name in new[] { "idioma.txt", "tema.txt", "dicas.txt", "atividade.jsonl", "vazante.log" })
            Delete(Path.Combine(env.DataDir, name));
        if (!Directory.Exists(env.JournalDir)) return;
        string[] journals;
        try { journals = Directory.GetFiles(env.JournalDir, "*.jsonl"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; } // a remocao segue
        var batches = new Batches(env);
        foreach (var file in journals)
        {
            try
            {
                var batch = batches.Load(Path.GetFileNameWithoutExtension(file));
                if (batch.State is BatchState.Restored or BatchState.Deleted or BatchState.Undone or BatchState.Empty
                    && !batch.Items.Any(i => File.Exists(i.Move.Destino) || Directory.Exists(i.Move.Destino)))
                    Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
    }

    internal static bool WhenClosed(string app, string recovery, Action remove)
    {
        // Mutex de instancia elevada e inacessivel e conta como aberto.
        using var main = OpLock.TryAcquire(app);
        using var elevated = OpLock.TryAcquire(recovery);
        if (main is null || elevated is null) return false;
        remove();
        return true;
    }

    /// <summary>Marca o flag SLDF_RUNAS_USER (0x20 no byte 21) no cabecalho do atalho .lnk para abrir como Administrador.</summary>
    static void EnableShortcutRunAsAdmin(string lnkPath)
    {
        try
        {
            var bytes = File.ReadAllBytes(lnkPath);
            if (bytes.Length > 21)
            {
                bytes[21] |= 0x20;
                File.WriteAllBytes(lnkPath, bytes);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void Remove()
    {
        File.Delete(Shortcut);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        if (!Directory.Exists(Target)) return;
        // O exe em execucao nao se apaga: um cmd espera o processo sair. rmdir sem /s so remove se ficou vazia.
        Process.Start(new ProcessStartInfo(Path.Combine(SystemDirectory, "cmd.exe"),
            $"/d /c ping -n 4 127.0.0.1 >nul & del /q \"{Target}\\Vazante*\" & rmdir \"{Target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = SystemDirectory,
        });
    }
}
