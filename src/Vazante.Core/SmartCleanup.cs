namespace Vazante.Core;

/// <summary>
/// Descoberta inteligente de lixo seguro em navegadores/sites (cache web, Service Workers, Code Cache, GPUCache),
/// softwares e apps (auto-deteccao Electron/CEF + Adobe, Spotify, Office, Teams, JetBrains), jogos/GPU,
/// logs/sistema e ferramentas de desenvolvimento. Nunca toca senhas, favoritos, cookies ou dados do usuario.
/// </summary>
public static class SmartCleanup
{
    static readonly string[] ChromiumCacheSubdirs =
    [
        "Cache",
        "Code Cache",
        "GPUCache",
        "DawnGraphiteCache",
        "DawnWebGPUCache",
        "GrShaderCache",
        @"Service Worker\CacheStorage",
        @"Service Worker\ScriptCache",
        "Media Cache",
    ];

    static readonly string[] GenericAppCacheSubdirs =
    [
        "Cache",
        "Code Cache",
        "GPUCache",
        "DawnCache",
        "DawnGraphiteCache",
        "DawnWebGPUCache",
        "CachedData",
        "CachedExtensionVSIXs",
        @"Crashpad\reports",
        "logs",
        "Logs",
    ];

    static readonly HashSet<string> SkipAutoAppDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Packages", "Temp", "Programs", "Vazante",
        "Google", "BraveSoftware", "Vivaldi", "Opera Software", "Mozilla",
        "NVIDIA", "AMD", "Intel", "D3DSCache", "CrashDumps", "NuGet", "pip", "npm-cache", "Yarn",
        "Steam", "EpicGamesLauncher", "Adobe", "Spotify", "JetBrains",
    };

    public static IReadOnlyList<CacheDef> Discover(string localAppData, string roamingAppData, string tempPath, string? userProfile = null)
    {
        var list = new List<CacheDef>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string id, string name, string dir, CleanupCategory cat, CleanupRisk risk = CleanupRisk.Safe, TimeSpan minAge = default, string? app = null)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            string norm;
            try { norm = PathUtil.Normalize(dir); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return; }
            if (!seen.Add(norm)) return;
            try
            {
                if ((File.GetAttributes(norm) & FileAttributes.ReparsePoint) != 0) return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            list.Add(new(id, name, norm, minAge, cat, risk, app));
        }

        // 1. Sistema e logs
        Add("temp", "Arquivos temporarios", tempPath, CleanupCategory.SystemAndLogs, CleanupRisk.Safe, TimeSpan.FromDays(1), "Windows");
        Add("crashdumps", "Despejos de falha", Path.Combine(localAppData, "CrashDumps"), CleanupCategory.SystemAndLogs, CleanupRisk.Safe, default, "Windows");
        Add("wer-archive", "Windows Error Reporting (Archive)", Path.Combine(localAppData, @"Microsoft\Windows\WER\ReportArchive"), CleanupCategory.SystemAndLogs, CleanupRisk.Safe, default, "Windows");
        Add("wer-queue", "Windows Error Reporting (Queue)", Path.Combine(localAppData, @"Microsoft\Windows\WER\ReportQueue"), CleanupCategory.SystemAndLogs, CleanupRisk.Safe, default, "Windows");
        Add("inetcache", "Windows INetCache", Path.Combine(localAppData, @"Microsoft\Windows\INetCache\IE"), CleanupCategory.SystemAndLogs, CleanupRisk.Safe, TimeSpan.FromHours(6), "Windows");

        // 2. Navegadores e sites (Chromium, Opera, Arc, Firefox/Zen)
        foreach (var (id, name, rel) in new[]
        {
            ("chrome", "Chrome", @"Google\Chrome\User Data"),
            ("edge", "Edge", @"Microsoft\Edge\User Data"),
            ("brave", "Brave", @"BraveSoftware\Brave-Browser\User Data"),
            ("vivaldi", "Vivaldi", @"Vivaldi\User Data"),
            ("arc", "Arc", @"Packages\TheBrowserCompany.Arc_ttt1ap7aakyb4\LocalCache\Local\Arc\User Data"),
            ("chromium", "Chromium", @"Chromium\User Data"),
        })
        {
            var root = new DirectoryInfo(Path.Combine(localAppData, rel));
            if (!root.Exists) continue;
            Add($"{id}-shader", $"{name}: ShaderCache", Path.Combine(root.FullName, "ShaderCache"), CleanupCategory.BrowsersAndSites, CleanupRisk.Safe, default, name);
            Add($"{id}-grshader", $"{name}: GrShaderCache", Path.Combine(root.FullName, "GrShaderCache"), CleanupCategory.BrowsersAndSites, CleanupRisk.Safe, default, name);
            IEnumerable<DirectoryInfo> profiles;
            try { profiles = root.GetDirectories().Where(d => d.Name == "Default" || d.Name.StartsWith("Profile ", StringComparison.Ordinal)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var profile in profiles)
                foreach (var sub in ChromiumCacheSubdirs)
                    Add($"{id}-{profile.Name}-{sub}", $"{name}: {sub} ({profile.Name})", Path.Combine(profile.FullName, sub), CleanupCategory.BrowsersAndSites, CleanupRisk.Safe, default, name);
        }

        foreach (var (id, name, rel) in new[]
        {
            ("opera-stable", "Opera", @"Opera Software\Opera Stable"),
            ("opera-gx", "Opera GX", @"Opera Software\Opera GX Stable"),
        })
        {
            var dir = Path.Combine(localAppData, rel);
            if (!Directory.Exists(dir)) continue;
            foreach (var sub in ChromiumCacheSubdirs)
                Add($"{id}-{sub}", $"{name}: {sub}", Path.Combine(dir, sub), CleanupCategory.BrowsersAndSites, CleanupRisk.Safe, default, name);
        }

        foreach (var (id, name, rel) in new[]
        {
            ("firefox", "Firefox", @"Mozilla\Firefox\Profiles"),
            ("zen", "Zen Browser", @"zen\Profiles"),
            ("waterfox", "Waterfox", @"Waterfox\Profiles"),
        })
        {
            var ffRoot = new DirectoryInfo(Path.Combine(localAppData, rel));
            if (!ffRoot.Exists) continue;
            IEnumerable<DirectoryInfo> profiles;
            try { profiles = ffRoot.GetDirectories(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var profile in profiles)
            {
                Add($"{id}-{profile.Name}-cache2", $"{name}: cache2 ({profile.Name})", Path.Combine(profile.FullName, "cache2"), CleanupCategory.BrowsersAndSites, CleanupRisk.Safe, default, name);
                Add($"{id}-{profile.Name}-startup", $"{name}: startupCache ({profile.Name})", Path.Combine(profile.FullName, "startupCache"), CleanupCategory.BrowsersAndSites, CleanupRisk.Safe, default, name);
                Add($"{id}-{profile.Name}-thumb", $"{name}: thumbnails ({profile.Name})", Path.Combine(profile.FullName, "thumbnails"), CleanupCategory.BrowsersAndSites, CleanupRisk.Safe, default, name);
            }
        }

        // 3. Apps e softwares dedicados (Adobe, Spotify, Teams, Office, Discord, VS Code, JetBrains)
        Add("adobe-media-files", "Adobe: Media Cache Files", Path.Combine(roamingAppData, @"Adobe\Common\Media Cache Files"), CleanupCategory.AppsAndSoftware, CleanupRisk.Safe, default, "Adobe");
        Add("adobe-media-cache", "Adobe: Media Cache", Path.Combine(roamingAppData, @"Adobe\Common\Media Cache"), CleanupCategory.AppsAndSoftware, CleanupRisk.Safe, default, "Adobe");
        Add("adobe-peak-files", "Adobe: Peak Files", Path.Combine(roamingAppData, @"Adobe\Common\Peak Files"), CleanupCategory.AppsAndSoftware, CleanupRisk.Safe, default, "Adobe");
        Add("spotify-data", "Spotify: Cache de audio", Path.Combine(localAppData, @"Spotify\Data"), CleanupCategory.AppsAndSoftware, CleanupRisk.Safe, default, "Spotify");
        Add("spotify-storage", "Spotify: Storage Cache", Path.Combine(localAppData, @"Spotify\Storage"), CleanupCategory.AppsAndSoftware, CleanupRisk.Safe, default, "Spotify");
        Add("office-cache", "Microsoft Office: File Cache", Path.Combine(localAppData, @"Microsoft\Office\16.0\OfficeFileCache"), CleanupCategory.AppsAndSoftware, CleanupRisk.Review, TimeSpan.FromDays(1), "Microsoft Office");

        foreach (var (id, name, baseDir, subs) in new (string, string, string, string[])[]
        {
            ("discord", "Discord", Path.Combine(roamingAppData, "discord"), ["Cache", "Code Cache", "GPUCache"]),
            ("vscode", "VS Code", Path.Combine(roamingAppData, "Code"), ["Cache", "CachedData", "CachedExtensionVSIXs", "GPUCache", "logs"]),
            ("teams", "Microsoft Teams", Path.Combine(roamingAppData, @"Microsoft\Teams"), ["Cache", "Code Cache", "GPUCache", "blob_storage"]),
        })
        {
            if (!Directory.Exists(baseDir)) continue;
            foreach (var sub in subs)
                Add($"{id}-{sub}", $"{name}: {sub}", Path.Combine(baseDir, sub), CleanupCategory.AppsAndSoftware, CleanupRisk.Safe, default, name);
        }

        // JetBrains IDEs
        var jbRoot = new DirectoryInfo(Path.Combine(localAppData, "JetBrains"));
        if (jbRoot.Exists)
        {
            try
            {
                foreach (var ide in jbRoot.GetDirectories())
                {
                    Add($"jb-{ide.Name}-caches", $"JetBrains {ide.Name}: caches", Path.Combine(ide.FullName, "caches"), CleanupCategory.AppsAndSoftware, CleanupRisk.Review, default, "JetBrains");
                    Add($"jb-{ide.Name}-log", $"JetBrains {ide.Name}: log", Path.Combine(ide.FullName, "log"), CleanupCategory.AppsAndSoftware, CleanupRisk.Safe, default, "JetBrains");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        // Auto-descoberta inteligente de apps Electron/CEF/Desktop em Roaming e LocalAppData
        ScanAutoAppCaches(roamingAppData, "roaming", Add);
        ScanAutoAppCaches(localAppData, "local", Add);

        // 4. Jogos e GPU
        Add("d3d", "Cache de shaders DirectX", Path.Combine(localAppData, "D3DSCache"), CleanupCategory.GamesAndGpu, CleanupRisk.Safe, default, "DirectX");
        Add("nvidia", "Cache de shaders NVIDIA", Path.Combine(localAppData, @"NVIDIA\DXCache"), CleanupCategory.GamesAndGpu, CleanupRisk.Safe, default, "NVIDIA");
        Add("nvidia-gl", "NVIDIA: GLCache", Path.Combine(localAppData, @"NVIDIA\GLCache"), CleanupCategory.GamesAndGpu, CleanupRisk.Safe, default, "NVIDIA");
        Add("amd", "Cache de shaders AMD", Path.Combine(localAppData, @"AMD\DxCache"), CleanupCategory.GamesAndGpu, CleanupRisk.Safe, default, "AMD");
        Add("amd-gl", "AMD: GLCache", Path.Combine(localAppData, @"AMD\GLCache"), CleanupCategory.GamesAndGpu, CleanupRisk.Safe, default, "AMD");
        Add("intel-shader", "Intel: ShaderCache", Path.Combine(localAppData, @"Intel\ShaderCache"), CleanupCategory.GamesAndGpu, CleanupRisk.Safe, default, "Intel");
        Add("steam-html", "Steam: htmlcache", Path.Combine(localAppData, @"Steam\htmlcache"), CleanupCategory.GamesAndGpu, CleanupRisk.Safe, default, "Steam");
        Add("epic-webcache", "Epic Games: webcache", Path.Combine(localAppData, @"EpicGamesLauncher\Saved\webcache"), CleanupCategory.GamesAndGpu, CleanupRisk.Safe, default, "Epic Games");
        Add("epic-webcache-4430", "Epic Games: webcache_4430", Path.Combine(localAppData, @"EpicGamesLauncher\Saved\webcache_4430"), CleanupCategory.GamesAndGpu, CleanupRisk.Safe, default, "Epic Games");
        Add("epic-logs", "Epic Games: Logs", Path.Combine(localAppData, @"EpicGamesLauncher\Saved\Logs"), CleanupCategory.GamesAndGpu, CleanupRisk.Safe, default, "Epic Games");

        // 5. Ferramentas de Desenvolvimento (marcadas como Review para usuario analisar antes de limpar)
        Add("npm", "Cache do npm", Path.Combine(localAppData, @"npm-cache\_cacache"), CleanupCategory.DevTools, CleanupRisk.Review, default, "npm");
        Add("yarn", "Cache do Yarn", Path.Combine(localAppData, @"Yarn\Cache"), CleanupCategory.DevTools, CleanupRisk.Review, default, "Yarn");
        Add("pip", "Cache do pip", Path.Combine(localAppData, @"pip\cache"), CleanupCategory.DevTools, CleanupRisk.Review, default, "pip");
        Add("nuget", "Cache HTTP do NuGet", Path.Combine(localAppData, @"NuGet\v3-cache"), CleanupCategory.DevTools, CleanupRisk.Review, default, "NuGet");
        Add("uv-cache", "Cache do uv (Python)", Path.Combine(localAppData, @"uv\cache"), CleanupCategory.DevTools, CleanupRisk.Review, default, "uv");
        Add("go-build", "Cache de build do Go", Path.Combine(localAppData, "go-build"), CleanupCategory.DevTools, CleanupRisk.Review, default, "Go");
        if (!string.IsNullOrWhiteSpace(userProfile))
            Add("gradle-caches", "Cache do Gradle", Path.Combine(userProfile, @".gradle\caches"), CleanupCategory.DevTools, CleanupRisk.Review, default, "Gradle");

        return list;
    }

    static void ScanAutoAppCaches(string rootDir, string scope, Action<string, string, string, CleanupCategory, CleanupRisk, TimeSpan, string?> add)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir)) return;
        IEnumerable<DirectoryInfo> dirs;
        try { dirs = new DirectoryInfo(rootDir).GetDirectories(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }

        foreach (var appDir in dirs)
        {
            if (SkipAutoAppDirs.Contains(appDir.Name)) continue;
            if (appDir.Name.StartsWith('.') || appDir.Name.Length < 2) continue;
            foreach (var sub in GenericAppCacheSubdirs)
            {
                var candidate = Path.Combine(appDir.FullName, sub);
                if (!Directory.Exists(candidate)) continue;
                add($"auto-{scope}-{appDir.Name}-{sub}", $"{appDir.Name}: {sub}", candidate, CleanupCategory.AppsAndSoftware, CleanupRisk.Safe, default, appDir.Name);
            }
        }
    }
}
