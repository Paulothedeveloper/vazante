using System.Diagnostics;
using System.Security.Principal;
using static System.Environment;

namespace Vazante.Core;

/// <summary>Os caminhos reais da maquina. So a interface usa isto; os testes nunca.</summary>
public static class KnownLocations
{
    static string Local => GetFolderPath(SpecialFolder.LocalApplicationData);

    public static Env Env() => new(Path.Combine(Local, "Vazante"), p => Path.GetPathRoot(Path.GetFullPath(p))!);

    public static IReadOnlyList<CacheDef> Caches()
    {
        var list = new List<CacheDef>
        {
            new("temp", "Arquivos temporarios", Path.GetTempPath(), TimeSpan.FromDays(1)),
            new("crashdumps", "Despejos de falha", Path.Combine(Local, "CrashDumps")),
            new("d3d", "Cache de shaders DirectX", Path.Combine(Local, "D3DSCache")),
            new("nvidia", "Cache de shaders NVIDIA", Path.Combine(Local, "NVIDIA", "DXCache")),
            new("npm", "Cache do npm", Path.Combine(Local, "npm-cache", "_cacache")),
            new("pip", "Cache do pip", Path.Combine(Local, "pip", "cache")),
            new("nuget", "Cache HTTP do NuGet", Path.Combine(Local, "NuGet", "v3-cache")),
        };
        foreach (var (id, name, data) in new[] { ("chrome", "Chrome", @"Google\Chrome\User Data"), ("edge", "Edge", @"Microsoft\Edge\User Data") })
        {
            var root = new DirectoryInfo(Path.Combine(Local, data));
            if (!root.Exists) continue;
            foreach (var profile in root.GetDirectories().Where(d => d.Name == "Default" || d.Name.StartsWith("Profile ")))
                foreach (var cache in new[] { "Cache", "Code Cache", "GPUCache" })
                    list.Add(new($"{id}-{profile.Name}-{cache}", $"{name}: {cache} ({profile.Name})", Path.Combine(profile.FullName, cache)));
        }
        return list;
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
