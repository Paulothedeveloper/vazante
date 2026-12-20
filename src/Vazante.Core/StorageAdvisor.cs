using System.Diagnostics;

namespace Vazante.Core;

/// <summary>
/// Grau de importancia de um arquivo ou pasta encontrado no disco.
/// Ordenado do mais critico (0) ao mais seguro para limpar (3).
/// </summary>
public enum FileImportance
{
    CriticalSystem = 0,
    AppOrProgram = 1,
    ReviewPersonal = 2,
    SafeToClean = 3,
}

/// <summary>Motivo estruturado da classificacao (a interface traduz nos 5 idiomas).</summary>
public enum AdviceReason
{
    WindowsSystem,
    WindowsCoreFile,
    VazanteQuarantine,
    InstalledProgram,
    GameFiles,
    AppDataConfig,
    WslOrDockerDisk,
    ProgramBinary,
    KnownCache,
    BuildArtifact,
    TempOrDump,
    DownloadedInstaller,
    CacheFile,
    CloudSyncFolder,
    UserFolder,
    ProjectOrCode,
    PersonalMedia,
    PersonalDocument,
    ArchiveOrBackup,
    DiskImageOrVm,
    UnknownNeedsReview,
}

/// <summary>Veredito objetivo para ajudar o usuario a decidir se pode mover um item para a quarentena.</summary>
public sealed record StorageAdvice(FileImportance Importance, AdviceReason Reason, bool CanDirectQuarantine);

/// <summary>Metadados extras lidos sob demanda ao abrir Detalhes / Posso apagar? (nunca lanca excecao).</summary>
public sealed record ItemDetails(
    long? ExactBytes,
    DateTime? CreatedUtc,
    DateTime? ModifiedUtc,
    FileAttributes Attributes,
    int? DirectSubdirs,
    int? DirectFiles,
    string? Description,
    string? ProductName,
    string? CompanyName,
    string? FileVersion);

/// <summary>
/// Classifica arquivos e pastas do Armazenamento em 4 niveis claros (Nao apagar, Programa, Revisar, Seguro limpar)
/// com motivo concreto, somente leitura e 100% offline.
/// </summary>
public static class StorageAdvisor
{
    static readonly HashSet<string> CriticalTopDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "System Volume Information", "Recovery", "$Recycle.Bin",
        "Boot", "EFI", "PerfLogs", "Config.Msi", "$WinREAgent", "$SysReset",
    };

    static readonly HashSet<string> CriticalRootFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "pagefile.sys", "hiberfil.sys", "swapfile.sys", "DumpStack.log.tmp", "DumpStack.log",
        "bootmgr", "BOOTNXT", "bootsect.bak", "ntuser.dat", "usrclass.dat",
    };

    static readonly HashSet<string> ProgramTopDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Program Files", "Program Files (x86)", "ProgramData", "WindowsApps", "MSOCache",
    };

    static readonly HashSet<string> GameDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "steamapps", "SteamLibrary", "Epic Games", "XboxGames", "Riot Games",
        "GOG Games", "Games", "Jogos", "Ubisoft Game Launcher", "EA Games",
    };

    static readonly HashSet<string> CacheDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Temp", "tmp", "Cache", "Cache_Data", "Code Cache", "GPUCache", "DawnCache",
        "DawnGraphiteCache", "DawnWebGPUCache", "ShaderCache", "D3DSCache", "DXCache",
        "GLCache", "CrashDumps", "npm-cache", "_cacache", "v3-cache", "cache2",
        "CachedData", "CachedExtensionVSIXs", "Service Worker", ".cache", "pip",
    };

    static readonly HashSet<string> BuildArtifactDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "obj", ".next", ".nuxt", ".turbo", ".parcel-cache",
        ".pytest_cache", "__pycache__", ".mypy_cache", ".ruff_cache", ".vite",
        ".angular", ".gradle", ".venv", "DerivedData", "Pods",
    };

    static readonly HashSet<string> ConditionalBuildDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "dist", "build", "target",
    };

    static readonly HashSet<string> CloudDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "OneDrive", "Google Drive", "Meu Drive", "My Drive", "Dropbox", "iCloudDrive", "iCloud Drive",
    };

    static readonly HashSet<string> UserPersonalDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Desktop", "Documents", "Documentos", "Pictures", "Imagens",
        "Videos", "Music", "Musicas", "Downloads", "Favorites", "Contacts", "Saved Games",
    };

    static readonly HashSet<string> TempAndDumpExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".temp", ".dmp", ".mdmp", ".hdmp", ".log", ".etl", ".chk",
        ".cache", ".crdownload", ".part", ".partial", ".old",
    };

    static readonly HashSet<string> CacheFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Thumbs.db", "ehthumbs.db", ".DS_Store",
    };

    static readonly HashSet<string> InstallerExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".msi", ".msix", ".appx", ".exe", ".msp",
    };

    static readonly HashSet<string> BinaryExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dll", ".exe", ".sys", ".drv", ".ocx", ".cpl", ".msc", ".pyd", ".so", ".jar", ".cat", ".mui",
    };

    static readonly HashSet<string> DiskImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".iso", ".vhd", ".vhdx", ".vmdk", ".vdi", ".img", ".wim", ".esd", ".ova", ".ovf", ".qcow2",
    };

    static readonly HashSet<string> CodeAndDbExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csproj", ".sln", ".ts", ".tsx", ".js", ".jsx", ".py", ".rs", ".go", ".java",
        ".kt", ".swift", ".c", ".cpp", ".h", ".hpp", ".html", ".css", ".scss", ".json", ".yaml",
        ".yml", ".toml", ".xml", ".sql", ".db", ".sqlite", ".sqlite3", ".mdf", ".ldf", ".bak",
    };

    static readonly HashSet<string> MediaExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".heic", ".heif", ".svg", ".tif", ".tiff",
        ".cr2", ".cr3", ".nef", ".arw", ".dng", ".orf", ".rw2", ".raf", ".raw",
        ".mp4", ".mkv", ".avi", ".mov", ".m4v", ".3gp", ".wmv", ".webm", ".ts", ".mts",
        ".mp3", ".wav", ".flac", ".aac", ".m4a", ".ogg", ".opus",
    };

    static readonly HashSet<string> DocExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp",
        ".txt", ".md", ".rtf", ".csv", ".psd", ".ai", ".fig", ".blend", ".prproj", ".aep", ".indd",
    };

    static readonly HashSet<string> ArchiveExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".zst",
    };

    /// <summary>Avalia um arquivo ou pasta pelo caminho real (sem tocar o disco).</summary>
    public static StorageAdvice Evaluate(string path, bool isDirectory = false, bool allowQuarantineOverride = false)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new(FileImportance.ReviewPersonal, AdviceReason.UnknownNeedsReview, false);

        var norm = PathUtil.Normalize(path);
        var segments = SplitSegments(norm);
        var name = segments.Length > 0 ? segments[^1] : "";
        var ext = isDirectory ? "" : Path.GetExtension(name);
        var protectedSys = !allowQuarantineOverride && KnownLocations.IsProtectedSystemPath(norm);

        // 1. Quarentena do proprio Vazante (gerenciada na aba Limpeza -> Quarentena)
        if (HasSegment(segments, Env.QuarantineName))
            return new(FileImportance.CriticalSystem, AdviceReason.VazanteQuarantine, false);

        // 2. Arquivos criticos do kernel/boot na raiz ou hives de usuario
        if (!isDirectory && CriticalRootFiles.Contains(name) && (segments.Length <= 2 || name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase)))
            return new(FileImportance.CriticalSystem, AdviceReason.WindowsCoreFile, false);

        // 3. Pastas vitais do Windows (sempre no primeiro nivel apos a raiz do volume)
        if (segments.Length >= 2 && CriticalTopDirs.Contains(segments[1]))
            return new(FileImportance.CriticalSystem, AdviceReason.WindowsSystem, false);

        // 4. Windows.old: copia anterior do Windows (nao apagar a mao sem ferramenta propria)
        if (segments.Length >= 2 && segments[1].Equals("Windows.old", StringComparison.OrdinalIgnoreCase))
            return new(FileImportance.AppOrProgram, AdviceReason.WindowsSystem, false);

        // 5. Disco virtual WSL / Docker (ext4.vhdx, docker_data.vhdx, etc.)
        if (!isDirectory && ext.Equals(".vhdx", StringComparison.OrdinalIgnoreCase) &&
            (name.Contains("ext4", StringComparison.OrdinalIgnoreCase) ||
             name.Contains("docker", StringComparison.OrdinalIgnoreCase) ||
             HasSegment(segments, "Docker") || HasSegment(segments, "Packages")))
            return new(FileImportance.AppOrProgram, AdviceReason.WslOrDockerDisk, false);

        // 6. Pastas de jogos (mesmo dentro de Program Files)
        if (HasAnySegment(segments, GameDirs))
            return new(FileImportance.AppOrProgram, AdviceReason.GameFiles, false);

        // 7. Programas instalados (Program Files, ProgramData, AppData\Local\Programs)
        var inProgramRoot = segments.Length >= 2 && ProgramTopDirs.Contains(segments[1]);
        var inLocalPrograms = HasPair(segments, "Local", "Programs");
        if (inProgramRoot || inLocalPrograms)
            return new(FileImportance.AppOrProgram, AdviceReason.InstalledProgram, false);

        // 8. AppData: separa caches seguros de dados/perfis de aplicativos
        var inAppData = HasSegment(segments, "AppData");
        if (inAppData)
        {
            if (IsInsideKnownCache(segments, name))
                return new(FileImportance.SafeToClean, AdviceReason.KnownCache, !protectedSys);
            return new(FileImportance.AppOrProgram, AdviceReason.AppDataConfig, false);
        }

        // 9. Artefatos de build / dependencias regeneraveis (fora de Windows/Program Files; nunca sobrescreve midia/doc pessoal em pastas genericas)
        if (HasAnySegment(segments, BuildArtifactDirs))
            return new(FileImportance.SafeToClean, AdviceReason.BuildArtifact, !protectedSys);
        if (HasAnySegment(segments, ConditionalBuildDirs) && !inProgramRoot && !inLocalPrograms &&
            (isDirectory || (!MediaExts.Contains(ext) && !DocExts.Contains(ext) && !ArchiveExts.Contains(ext))))
            return new(FileImportance.SafeToClean, AdviceReason.BuildArtifact, !protectedSys);

        // 10. Caches conhecidos fora de AppData (ex.: .cache, Temp)
        if (IsInsideKnownCache(segments, name))
            return new(FileImportance.SafeToClean, AdviceReason.KnownCache, !protectedSys);

        // 11. Arquivos de cache do sistema de arquivos (Thumbs.db, .DS_Store, iconcache/thumbcache)
        if (!isDirectory && (CacheFileNames.Contains(name) ||
            name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("iconcache_", StringComparison.OrdinalIgnoreCase)))
            return new(FileImportance.SafeToClean, AdviceReason.CacheFile, !protectedSys);

        // 12. Temporarios, logs e despejos de falha
        if (!isDirectory && TempAndDumpExts.Contains(ext))
            return new(FileImportance.SafeToClean, AdviceReason.TempOrDump, !protectedSys);

        // 13. Instaladores baixados dentro da pasta Downloads
        if (!isDirectory && HasSegment(segments, "Downloads") && InstallerExts.Contains(ext))
            return new(FileImportance.SafeToClean, AdviceReason.DownloadedInstaller, !protectedSys);

        // 14. Pastas sincronizadas na nuvem (alerta especifico antes de apagar)
        if (HasAnySegment(segments, CloudDirs))
            return new(FileImportance.ReviewPersonal, AdviceReason.CloudSyncFolder, !protectedSys);

        // 15. Imagens de disco e maquinas virtuais
        if (!isDirectory && DiskImageExts.Contains(ext))
            return new(FileImportance.ReviewPersonal, AdviceReason.DiskImageOrVm, !protectedSys);

        // 16. Binarios executaveis/bibliotecas soltos fora de Downloads/caches
        if (!isDirectory && BinaryExts.Contains(ext))
            return new(FileImportance.AppOrProgram, AdviceReason.ProgramBinary, !protectedSys);

        // 17. Repositorios git / codigo-fonte / bancos locais
        if (HasSegment(segments, ".git") || (!isDirectory && CodeAndDbExts.Contains(ext)))
            return new(FileImportance.ReviewPersonal, AdviceReason.ProjectOrCode, !protectedSys);

        // 18. Midia pessoal (fotos, videos, audio)
        if (!isDirectory && MediaExts.Contains(ext))
            return new(FileImportance.ReviewPersonal, AdviceReason.PersonalMedia, !protectedSys);

        // 19. Documentos e projetos criativos
        if (!isDirectory && DocExts.Contains(ext))
            return new(FileImportance.ReviewPersonal, AdviceReason.PersonalDocument, !protectedSys);

        // 20. Arquivos compactados e backups
        if (!isDirectory && ArchiveExts.Contains(ext))
            return new(FileImportance.ReviewPersonal, AdviceReason.ArchiveOrBackup, !protectedSys);

        // 21. Pastas pessoais conhecidas (Downloads, Documentos, Imagens, Desktop...)
        if (isDirectory && UserPersonalDirs.Contains(name))
            return new(FileImportance.ReviewPersonal, AdviceReason.UserFolder, !protectedSys);

        // 22. Pasta raiz de usuarios (C:\Users ou C:\Users\<nome>)
        if (isDirectory && segments.Length is 2 or 3 && segments[1].Equals("Users", StringComparison.OrdinalIgnoreCase))
            return new(FileImportance.ReviewPersonal, AdviceReason.UserFolder, false);

        return new(FileImportance.ReviewPersonal, AdviceReason.UnknownNeedsReview, !protectedSys);
    }

    /// <summary>Avalia um grupo de extensao na aba "Outros por tipo" usando o maior arquivo como referencia.</summary>
    public static StorageAdvice EvaluateType(TypeTotal type, bool allowQuarantineOverride = false)
    {
        if (type.Extension is null)
            return new(FileImportance.ReviewPersonal, AdviceReason.UnknownNeedsReview, false);
        if (!string.IsNullOrWhiteSpace(type.Largest))
            return Evaluate(type.Largest, isDirectory: false, allowQuarantineOverride);
        return Evaluate("arquivo" + type.Extension, isDirectory: false, allowQuarantineOverride);
    }

    static readonly HashSet<string> VersionedExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".sys", ".ocx", ".cpl", ".scr", ".drv", ".mui",
    };

    /// <summary>Le metadados extras (datas, atributos, contagem imediata e versao de executavel) sem travar nem lancar erro.</summary>
    public static ItemDetails InspectDetails(string path, bool isDirectory)
    {
        long? bytes = null;
        DateTime? created = null, modified = null;
        FileAttributes attrs = 0;
        int? subdirs = null, files = null;
        string? desc = null, prod = null, comp = null, ver = null;

        try
        {
            if (isDirectory)
            {
                var d = new DirectoryInfo(path);
                if (d.Exists)
                {
                    created = d.CreationTimeUtc;
                    modified = d.LastWriteTimeUtc;
                    attrs = d.Attributes;
                    try
                    {
                        var opts = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true };
                        subdirs = d.EnumerateDirectories("*", opts).Take(10000).Count();
                        files = d.EnumerateFiles("*", opts).Take(10000).Count();
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
            else
            {
                var f = new FileInfo(path);
                if (f.Exists)
                {
                    bytes = f.Length;
                    created = f.CreationTimeUtc;
                    modified = f.LastWriteTimeUtc;
                    attrs = f.Attributes;
                    if (VersionedExts.Contains(f.Extension))
                    {
                        try
                        {
                            var vi = FileVersionInfo.GetVersionInfo(f.FullName);
                            desc = CleanMeta(vi.FileDescription);
                            prod = CleanMeta(vi.ProductName);
                            comp = CleanMeta(vi.CompanyName);
                            ver = CleanMeta(vi.ProductVersion) ?? CleanMeta(vi.FileVersion);
                        }
                        catch (Exception) { }
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }

        return new(bytes, created, modified, attrs, subdirs, files, desc, prod, comp, ver);
    }

    static string? CleanMeta(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    static bool IsInsideKnownCache(string[] segments, string name)
    {
        for (var i = 1; i < segments.Length; i++)
        {
            if (CacheDirNames.Contains(segments[i])) return true;
            if (segments[i].Equals("Yarn", StringComparison.OrdinalIgnoreCase) && i + 1 < segments.Length && segments[i + 1].Equals("Cache", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return name.EndsWith(".cache", StringComparison.OrdinalIgnoreCase);
    }

    static string[] SplitSegments(string norm) =>
        norm.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

    static bool HasSegment(string[] segments, string value)
    {
        for (var i = 0; i < segments.Length; i++)
            if (segments[i].Equals(value, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static bool HasAnySegment(string[] segments, HashSet<string> set)
    {
        for (var i = 0; i < segments.Length; i++)
            if (set.Contains(segments[i])) return true;
        return false;
    }

    static bool HasPair(string[] segments, string first, string second)
    {
        for (var i = 0; i < segments.Length - 1; i++)
            if (segments[i].Equals(first, StringComparison.OrdinalIgnoreCase) &&
                segments[i + 1].Equals(second, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
