using System.IO;
using System.Security.Cryptography;
using System.Text;
using Vazante.Core;

namespace Vazante.App;

/// <summary>De onde a interface le e onde ela age. Unico ponto que decide raizes reais ou de teste.</summary>
internal sealed class Data
{
    public const string SandboxVar = "VAZANTE_SANDBOX";

    public required Env Env { get; init; }
    public string? Sandbox { get; init; }
    public string MutexSuffix { get; init; } = "";

    public Func<IReadOnlyList<Disk>> Disks { get; set; } = SystemInfo.Disks;
    public Func<IReadOnlyList<Disk>> RecoveryDisks { get; set; } = SystemInfo.RecoveryDisks;
    /// <summary>Varredura usada pela Visao geral (somente leitura).</summary>
    public Func<string, IProgress<ScanProgress>, CancellationToken, Task<ScanResult>> Scan { get; set; } =
        (root, progress, ct) => SystemInfo.ScanAsync(root, 500, 4, progress, ct);
    /// <summary>Pergunta o idioma na primeira abertura e mostra as dicas de primeira visita.</summary>
    public bool Onboarding { get; set; }
    public Func<MemoryInfo> Memory { get; set; } = SystemInfo.Memory;
    public Func<IReadOnlyList<ProcessInfo>> Processes { get; set; } = SystemInfo.Processes;
    public Func<ProcessInfo, bool, ProcessActionResult> KillProcess { get; set; } = (_, _) => new(false, "fora do modo de teste");
    public Func<ProcessInfo, System.Diagnostics.ProcessPriorityClass, ProcessActionResult> SetProcessPriority { get; set; } = (_, _) => new(false, "fora do modo de teste");
    public Func<ProcessInfo, ProcessActionResult> TrimProcessRam { get; set; } = _ => new(false, "fora do modo de teste");
    public Action ClearActivity { get; set; } = () => { };
    public Func<IReadOnlyList<ActivityRecord>, string, string> ExportActivityCsv { get; set; } = ActivityLog.ExportCsv;
    public Func<Task<IReadOnlyList<InstalledProgram>>> Programs { get; set; } = Core.Programs.ListAsync;
    public Func<InstalledProgram, CancellationToken, Task<IReadOnlyList<LeftoverItem>>> ScanLeftovers { get; set; } =
        (p, ct) => DeepUninstall.ScanAsync(p, KnownLocations.DeepScanRoots(), ct);
    public Func<InstalledProgram, IReadOnlyList<LeftoverItem>, IProgress<int>?, CancellationToken, Task<DeepCleanResult>> CleanLeftovers { get; set; } =
        (_, _, _, _) => Task.FromResult(new DeepCleanResult(0, 0, 0, []));
    public Func<InstalledProgram, IReadOnlyList<LeftoverItem>, bool, CancellationToken, Task<DeepCleanResult>> CleanLeftoversElevated { get; set; } =
        (_, _, _, _) => Task.FromResult(new DeepCleanResult(0, 0, 0, []));
    public Func<string, string, CancellationToken, Task<FileOpResult>> MoveItem { get; set; } =
        (_, _, _) => Task.FromResult(new FileOpResult(false, Error: FileOpError.Protected));
    public Func<string, string, CancellationToken, Task<FileOpResult>> RenameItem { get; set; } =
        (_, _, _) => Task.FromResult(new FileOpResult(false, Error: FileOpError.Protected));
    public Func<string, CancellationToken, Task<FileOpResult>> RecycleItem { get; set; } =
        (_, _) => Task.FromResult(new FileOpResult(false, Error: FileOpError.Protected));
    public Func<IReadOnlyList<string>, bool, CancellationToken, Task<BatchFileOpResult>> AdminDeleteItems { get; set; } =
        (paths, _, _) => Task.FromResult(new BatchFileOpResult(0, paths.Count, 0, paths.Select(p => (p, FileOpError.AccessDenied)).ToList()));
    public Func<IReadOnlyList<RegBackupRecord>> RegBackups { get; set; } = () => [];
    public Func<string, CancellationToken, Task<RegRestoreResult>> RestoreRegBackup { get; set; } =
        (_, _) => Task.FromResult(new RegRestoreResult(0, 0, []));
    public Action<string> DeleteRegBackup { get; set; } = _ => { };
    public Func<IReadOnlyList<ShadowSnapshot>> ShadowSnapshots { get; set; } = ShadowCopies.EnumerateWindows;
    public required Func<CancellationToken, Task<IReadOnlyList<CachePreview>>> Caches { get; set; }
    public required Func<IReadOnlyList<Batch>> Batches { get; set; }
    public required Func<CancellationToken, Task<IReadOnlyList<RecycleItem>>> Recycled { get; set; }
    public required RecycleBin Recycle { get; init; }
    public required Func<OrganizeRules> Rules { get; set; }
    public Func<IReadOnlyList<ActivityRecord>> Activity { get; set; } = () => [];
    public Func<char, RecoverySession> OpenRecovery { get; set; } = _ => throw new InvalidOperationException("fora do modo de teste");
    public Func<string, RecoverySession>? OpenRecoveryTarget { get; set; }
    public Func<IReadOnlyList<string>> MtpDevices { get; set; } = () => [];
    public Func<string, CancellationToken, Task<UpdateCheckResult>> CheckUpdate { get; set; } =
        (v, _) => Task.FromResult(new UpdateCheckResult(UpdateStatus.UpToDate, v, new ReleaseInfo(v, AppUpdater.ReleasesPageUrl, null, null, "")));
    public Func<ReleaseInfo, string, CancellationToken, Task<StagedUpdate>> DownloadUpdate { get; set; } =
        (_, _, _) => Task.FromResult(new StagedUpdate(false, Error: UpdateError.InvalidUrl));
    public Func<string, StaleScanOptions, IProgress<StaleScanProgress>?, CancellationToken, Task<IReadOnlyList<StaleFinding>>> ScanStale { get; set; } =
        VersionAndStaleScanner.ScanAsync;
    /// <summary>Raizes que o seletor de pasta mostra (e das quais nao sai).</summary>
    public required Func<IReadOnlyList<string>> Roots { get; set; }

    public static Data Real(bool fullAdmin = false)
    {
        var rawEnv = KnownLocations.Env();
        var env = fullAdmin
            ? rawEnv with { Elevated = false, CanAccessRawVolumes = Startup.IsElevated() }
            : rawEnv;
        var recycle = new RecycleBin(env, KnownLocations.RecycleRoots);
        var data = new Data
        {
            Env = env,
            Caches = ct => Core.Caches.AnalyzeAsync(KnownLocations.Caches(), ct),
            Batches = () => new Batches(env).List(KnownLocations.VolumeRoots()),
            Recycle = recycle,
            Recycled = recycle.ListAsync,
            Rules = KnownLocations.OrganizeRules,
            Roots = KnownLocations.VolumeRoots,
            Onboarding = true,
        };
        data.Activity = () => env.Activity.Read();
        data.ClearActivity = env.Activity.Clear;
        data.KillProcess = (p, tree) => ProcessControl.Terminate(env, p, tree);
        data.SetProcessPriority = (p, prio) => ProcessControl.SetPriority(env, p, prio);
        data.TrimProcessRam = p => ProcessControl.TrimWorkingSet(env, p);
        data.CleanLeftovers = (p, items, progress, ct) => DeepUninstall.CleanAsync(env, p, items, progress, ct);
        data.CleanLeftoversElevated = (p, items, closeLocking, ct) =>
            DeepUninstall.RunElevatedCleanAsync(Environment.ProcessPath ?? "", p, items, closeLocking, ct);
        data.MoveItem = (src, dst, ct) => FileOps.MoveAsync(env, src, dst, null, ct);
        data.RenameItem = (src, name, ct) => FileOps.RenameAsync(env, src, name, null, ct);
        data.RecycleItem = (src, ct) => FileOps.SendToRecycleBinAsync(env, src, null, ct);
        data.AdminDeleteItems = (paths, closeLocking, ct) =>
            FileOps.RunElevatedDeleteAsync(Environment.ProcessPath ?? "", paths, closeLocking, ct);
        data.RegBackups = () => RegBackup.List(env);
        data.RestoreRegBackup = (id, ct) => RegBackup.RestoreAsync(env, id, ct);
        data.DeleteRegBackup = id => RegBackup.Delete(env, id);
        data.OpenRecovery = letter => RecoverySession.ForVolume(env, letter, KnownLocations.OrganizeRules().Zones);
        data.OpenRecoveryTarget = target => RecoverySession.ForTarget(env, target, KnownLocations.OrganizeRules().Zones);
        data.MtpDevices = SystemInfo.ConnectedMtpDevices;
        data.CheckUpdate = AppUpdater.CheckLatestAsync;
        data.DownloadUpdate = AppUpdater.DownloadAndStageAsync;
        return data;
    }

    /// <summary>Todas as raizes destrutivas ficam dentro de <paramref name="folder"/>; o motor recusa o resto.</summary>
    public static Data Sandboxed(string folder)
    {
        var root = PathUtil.Normalize(folder);
        Directory.CreateDirectory(root);
        root = Native.FinalPath(root);
        var suffix = "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..8];
        var env = new Env(Path.Combine(root, "dados"), p => PathUtil.IsInside(p, root) ? root : throw new InvalidOperationException("fora do modo de teste"))
        {
            LockName = OpLock.Operation + suffix,
            CanAccessRawVolumes = false,
        };
        var caches = Path.Combine(root, "caches");
        var bin = Path.Combine(root, "lixeira");
        var recycle = new RecycleBin(env, [bin]);
        var data = new Data
        {
            Env = env,
            Sandbox = root,
            MutexSuffix = suffix,
            Caches = ct => Core.Caches.AnalyzeAsync(
                Directory.Exists(caches) ? Directory.GetDirectories(caches).Select(d => new CacheDef(Path.GetFileName(d), Path.GetFileName(d), d)) : [], ct),
            Batches = () => new Batches(env).List([root]),
            Recycle = recycle,
            // O destino da restauracao vem do $I: fora da pasta de teste nem aparece.
            Recycled = async ct => (await recycle.ListAsync(ct)).Where(i => PathUtil.IsInside(i.OriginalPath, root)).ToList(),
            Rules = () => new([], [env.DataDir, bin]),
            Roots = () => [root],
        };
        data.Activity = () => env.Activity.Read();
        data.ClearActivity = env.Activity.Clear;
        var progDirs = new DeepScanRoots([Path.Combine(root, "programas"), Path.Combine(root, "appdata")], [Path.Combine(root, "atalhos")], IncludeRegistry: false);
        data.ScanLeftovers = (p, ct) => DeepUninstall.ScanAsync(p, progDirs, ct);
        data.CleanLeftovers = (p, items, progress, ct) => DeepUninstall.CleanAsync(env, p, items, progress, ct);
        data.CleanLeftoversElevated = (p, items, _, ct) => DeepUninstall.CleanAsync(env, p, items, null, ct);
        data.MoveItem = (src, dst, ct) => FileOps.MoveAsync(env, src, dst, root, ct);
        data.RenameItem = (src, name, ct) => FileOps.RenameAsync(env, src, name, root, ct);
        data.RecycleItem = (src, ct) => FileOps.SendToRecycleBinAsync(env, src, root, ct);
        data.AdminDeleteItems = async (paths, _, ct) =>
        {
            var done = 0;
            var skipped = 0;
            long total = 0;
            var fails = new List<(string, FileOpError)>();
            foreach (var p in paths)
            {
                var r = await FileOps.SendToRecycleBinAsync(env, p, root, ct).ConfigureAwait(false);
                if (r.Ok) { done++; total += r.Bytes; }
                else { skipped++; fails.Add((p, r.Error)); }
            }
            return new BatchFileOpResult(done, skipped, total, fails);
        };
        data.RegBackups = () => RegBackup.List(env);
        data.RestoreRegBackup = (id, ct) => RegBackup.RestoreAsync(env, id, ct);
        data.DeleteRegBackup = id => RegBackup.Delete(env, id);
        data.ShadowSnapshots = () => [];
        // A "unidade" do modo de teste e a propria pasta: a Visao geral nao varre disco real.
        data.Disks = () =>
        {
            var used = Meter.Total(Meter.Files(root));
            return [new(root, "teste", "NTFS", DriveType.Fixed, used + (1L << 30), 1L << 30)];
        };
        data.RecoveryDisks = () => data.Disks();
        return data;
    }
}
