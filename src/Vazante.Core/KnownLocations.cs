using System.Diagnostics;
using System.Security.Principal;
using static System.Environment;

namespace Vazante.Core;

/// <summary>Os caminhos reais da maquina. So a interface usa isto; os testes nunca.</summary>
public static class KnownLocations
{
    static string Local => GetFolderPath(SpecialFolder.LocalApplicationData);
    static string Roaming => GetFolderPath(SpecialFolder.ApplicationData);

    public static Env Env() => new(Path.Combine(Local, "Vazante"), p => Path.GetPathRoot(Path.GetFullPath(p))!);

    public static IReadOnlyList<CacheDef> Caches()
    {
        var list = new List<CacheDef>
        {
            new("temp", "Arquivos temporarios", Path.GetTempPath(), TimeSpan.FromDays(1)),
            new("crashdumps", "Despejos de falha", Path.Combine(Local, "CrashDumps")),
            new("d3d", "Cache de shaders DirectX", Path.Combine(Local, "D3DSCache")),
            new("nvidia", "Cache de shaders NVIDIA", Path.Combine(Local, "NVIDIA", "DXCache")),
            new("amd", "Cache de shaders AMD", Path.Combine(Local, "AMD", "DxCache")),
            new("npm", "Cache do npm", Path.Combine(Local, "npm-cache", "_cacache")),
            new("yarn", "Cache do Yarn", Path.Combine(Local, "Yarn", "Cache")),
            new("pip", "Cache do pip", Path.Combine(Local, "pip", "cache")),
            new("nuget", "Cache HTTP do NuGet", Path.Combine(Local, "NuGet", "v3-cache")),
        };

        // Navegadores Chromium (Chrome, Edge, Brave, Vivaldi)
        foreach (var (id, name, data) in new[]
        {
            ("chrome", "Chrome", @"Google\Chrome\User Data"),
            ("edge", "Edge", @"Microsoft\Edge\User Data"),
            ("brave", "Brave", @"BraveSoftware\Brave-Browser\User Data"),
            ("vivaldi", "Vivaldi", @"Vivaldi\User Data"),
        })
        {
            var root = new DirectoryInfo(Path.Combine(Local, data));
            if (!root.Exists) continue;
            foreach (var profile in root.GetDirectories().Where(d => d.Name == "Default" || d.Name.StartsWith("Profile ", StringComparison.Ordinal)))
                foreach (var cache in new[] { "Cache", "Code Cache", "GPUCache" })
                    list.Add(new($"{id}-{profile.Name}-{cache}", $"{name}: {cache} ({profile.Name})", Path.Combine(profile.FullName, cache)));
        }

        // Opera e Opera GX
        foreach (var (id, name, data) in new[]
        {
            ("opera-stable", "Opera", @"Opera Software\Opera Stable"),
            ("opera-gx", "Opera GX", @"Opera Software\Opera GX Stable"),
        })
        {
            var dir = Path.Combine(Local, data);
            if (!Directory.Exists(dir)) continue;
            foreach (var cache in new[] { "Cache", "Code Cache", "GPUCache" })
                list.Add(new($"{id}-{cache}", $"{name}: {cache}", Path.Combine(dir, cache)));
        }

        // Firefox (cache2 de cada perfil)
        var ffProfiles = new DirectoryInfo(Path.Combine(Local, @"Mozilla\Firefox\Profiles"));
        if (ffProfiles.Exists)
            foreach (var profile in ffProfiles.GetDirectories())
                list.Add(new($"firefox-{profile.Name}", $"Firefox: Cache ({profile.Name})", Path.Combine(profile.FullName, "cache2")));

        // Apps Electron comuns com caches seguros e pesados (Discord, VS Code)
        foreach (var (id, name, data, subs) in new (string, string, string, string[])[]
        {
            ("discord", "Discord", Path.Combine(Roaming, "discord"), ["Cache", "Code Cache", "GPUCache"]),
            ("vscode", "VS Code", Path.Combine(Roaming, "Code"), ["Cache", "CachedData", "GPUCache"]),
        })
        {
            if (!Directory.Exists(data)) continue;
            foreach (var sub in subs)
                list.Add(new($"{id}-{sub}", $"{name}: {sub}", Path.Combine(data, sub)));
        }

        return list;
    }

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
        // Reserva quando o config da tarefa nao existe ou nao abre: Documentos, Imagens e, por seguranca,
        // toda unidade que nao e a do sistema (sem letra fixa no codigo).
        var system = Path.GetPathRoot(GetFolderPath(SpecialFolder.Windows));
        string[] fallback = [GetFolderPath(SpecialFolder.MyDocuments), GetFolderPath(SpecialFolder.MyPictures),
            Path.Combine(profile, "Documents"), Path.Combine(profile, "Pictures"),
            .. VolumeRoots().Where(r => !r.Equals(system, StringComparison.OrdinalIgnoreCase))];
        string? config = null;
        try
        {
            config = Directory.GetDirectories(Local, "ORGANIZADOR-*").Select(d => Path.Combine(d, "config.json")).FirstOrDefault(File.Exists);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(Organizer.LoadZones(config, fallback.Where(p => p.Length > 0).ToList()),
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
