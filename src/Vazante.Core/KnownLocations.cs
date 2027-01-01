using System.Diagnostics;
using System.Security.Principal;
using static System.Environment;

namespace Vazante.Core;

/// <summary>Os caminhos reais da maquina. So a interface usa isto; os testes nunca.</summary>
public static class KnownLocations
{
    static string Local => GetFolderPath(SpecialFolder.LocalApplicationData);
    static string Roaming => GetFolderPath(SpecialFolder.ApplicationData);

    public static Env Env() => new(Path.Combine(Local, "Vazante"), p => Path.GetPathRoot(Path.GetFullPath(p))!)
    {
        OtherDisk = (source, bytes) => SystemInfo.ChooseQuarantineDisk(SystemInfo.Disks(), source, bytes, SystemInfo.IsInternalDisk),
    };

    public static IReadOnlyList<CacheDef> Caches() =>
        SmartCleanup.Discover(Local, Roaming, Path.GetTempPath(), GetFolderPath(SpecialFolder.UserProfile));

    /// <summary>Impede quarentena direta de arquivos dentro de pastas criticas do sistema a partir de Armazenamento.</summary>
    public static bool IsProtectedSystemPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        var norm = PathUtil.Normalize(path);
        var profile = GetFolderPath(SpecialFolder.UserProfile);
        string[] blocked =
        [
            GetFolderPath(SpecialFolder.Windows),
            GetFolderPath(SpecialFolder.ProgramFiles),
            GetFolderPath(SpecialFolder.ProgramFilesX86),
            GetFolderPath(SpecialFolder.CommonApplicationData),
            Path.Combine(profile, "AppData"),
        ];
        if (blocked.Where(b => !string.IsNullOrWhiteSpace(b)).Any(b => PathUtil.IsInside(norm, PathUtil.Normalize(b))))
            return true;

        var parts = norm.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            var top = parts[1];
            if (top.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)
                || top.Equals("Recovery", StringComparison.OrdinalIgnoreCase)
                || top.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
                || top.Equals("Boot", StringComparison.OrdinalIgnoreCase)
                || top.Equals("EFI", StringComparison.OrdinalIgnoreCase)
                || top.Equals(global::Vazante.Core.Env.QuarantineName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        if (parts.Length == 2)
        {
            var name = parts[1];
            if (name.Equals("pagefile.sys", StringComparison.OrdinalIgnoreCase)
                || name.Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase)
                || name.Equals("swapfile.sys", StringComparison.OrdinalIgnoreCase)
                || name.Equals("bootmgr", StringComparison.OrdinalIgnoreCase)
                || name.Equals("BOOTNXT", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static IReadOnlyList<string> VolumeRoots() => SystemInfo.Disks().Select(d => d.Root).ToList();

    public static IReadOnlyList<string> RecycleRoots()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        return VolumeRoots().Select(r => Path.Combine(r, "$Recycle.Bin", sid)).ToList();
    }

    public static OrganizeRules OrganizeRules()
    {
        var profile = GetFolderPath(SpecialFolder.UserProfile);
        // Bloqueia apenas pastas criticas do sistema e dados de aplicativos;
        // pastas pessoais do usuario (Documentos, Imagens, Downloads e outras unidades) podem ser organizadas normalmente.
        return new([],
        [
            Path.Combine(profile, "AppData"),
            GetFolderPath(SpecialFolder.Windows),
            GetFolderPath(SpecialFolder.ProgramFiles),
            GetFolderPath(SpecialFolder.ProgramFilesX86),
            GetFolderPath(SpecialFolder.CommonApplicationData),
        ]);
    }

    /// <summary>Raizes reais para varredura profunda de sobras apos desinstalacao.</summary>
    public static DeepScanRoots DeepScanRoots() => new(
        new[]
        {
            GetFolderPath(SpecialFolder.LocalApplicationData),
            GetFolderPath(SpecialFolder.ApplicationData),
            GetFolderPath(SpecialFolder.CommonApplicationData),
            GetFolderPath(SpecialFolder.ProgramFiles),
            GetFolderPath(SpecialFolder.ProgramFilesX86),
        }.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        new[]
        {
            Path.Combine(GetFolderPath(SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
            GetFolderPath(SpecialFolder.DesktopDirectory),
        }.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        IncludeRegistry: true);

    /// <summary>Inicia o desinstalador oficial.</summary>
    public static Task StartProcess(ProcessStartInfo info)
    {
        var process = Process.Start(info);
        return process is null ? Task.CompletedTask : process.WaitForExitAsync();
    }
}
