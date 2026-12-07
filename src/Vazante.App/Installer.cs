using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using Vazante.Core;
using static System.Environment;

namespace Vazante.App;

/// <summary>
/// Instalacao por usuario, sem admin. Os destinos sao fixos: nada vem de argumento. Os dados do app e a
/// quarentena nunca sao tocados.
/// </summary>
internal static class Installer
{
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Vazante";

    static string Target => Path.Combine(GetFolderPath(SpecialFolder.LocalApplicationData), "Programs", "Vazante");
    static string Shortcut => Path.Combine(GetFolderPath(SpecialFolder.Programs), "Vazante.lnk");

    public static void Install()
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
        link.WorkingDirectory = Target;
        link.IconLocation = exe + ",0";
        link.Save();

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
    public static bool Uninstall() => WhenClosed(OpLock.App, OpLock.Recovery, Remove);

    internal static bool WhenClosed(string app, string recovery, Action remove)
    {
        // Mutex de instancia elevada e inacessivel e conta como aberto.
        using var main = OpLock.TryAcquire(app);
        using var elevated = OpLock.TryAcquire(recovery);
        if (main is null || elevated is null) return false;
        remove();
        return true;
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
