using System.Buffers;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace Vazante.Core;

public sealed record RecoveredFile(DeletedFile Source, Recoverability Outcome, string? Path, string? Reason = null);

/// <summary>Telemetria ao vivo da copia/restauracao de arquivos recuperados (bytes, velocidade e ETA).</summary>
public sealed record RecoverProgress(
    int FilesCompleted,
    int TotalFiles,
    string CurrentFileName,
    long CurrentFileBytes,
    long CurrentFileTotalBytes,
    long TotalBytesWritten,
    long TotalBytesExpected,
    double BytesPerSecond,
    TimeSpan Elapsed,
    TimeSpan? EstimatedRemaining);

/// <param name="Folder">Pasta nova criada para esta recuperacao.</param>
/// <param name="Error">Erro de destino: a sessao continua em "Listado".</param>
public sealed record RecoverResult(string? Folder, IReadOnlyList<RecoveredFile> Files, bool Cancelled = false, string? Error = null);

/// <summary>
/// Segura a trava de operacao desde a varredura ate o Dispose. Nao tem diario, e so grava atividade se
/// a pasta de dados estiver em outro volume.
/// </summary>
public sealed class RecoverySession(Env env, Func<Stream> openSource, uint sourceSerial, IReadOnlyList<string> zones) : IDisposable
{
    public const string FolderName = "Vazante-Recuperados";

    /// <summary>Maior arquivo que o .NET consegue gravar de uma vez sem surpresa; tamanho vem do disco.</summary>
    const long MaxSize = 1L << 40;

    OpLock? opLock;
    Stream? source;
    IVolumeParser? parser;

    /// <summary>Sessao sobre um volume real (instancia elevada, inclusive RAW). Somente leitura.</summary>
    public static RecoverySession ForVolume(Env env, char letter, IReadOnlyList<string> zones) =>
        new(env, () =>
        {
            var (s, len) = Native.OpenVolumeReadOnlyWithLength(letter);
            return new AlignedStream(s, 4096, len > 0 ? len : null);
        }, env.Identify($@"{letter}:\")?.Volume ?? (uint)char.ToUpperInvariant(letter), zones);

    /// <summary>Sessao sobre volume com letra (K:\) OU disco fisico bruto sem particao (\\.\PhysicalDriveN). Somente leitura.</summary>
    public static RecoverySession ForTarget(Env env, string rootOrDevice, IReadOnlyList<string> zones)
    {
        if (rootOrDevice.StartsWith(@"\\.\PhysicalDrive", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(rootOrDevice[@"\\.\PhysicalDrive".Length..], out var diskNum))
        {
            return new(env, () =>
            {
                var (s, len) = Native.OpenPhysicalDriveReadOnlyWithLength(diskNum);
                return new AlignedStream(s, 4096, len > 0 ? len : null);
            }, 0x50440000u | (uint)diskNum, zones);
        }
        return ForVolume(env, rootOrDevice[0], zones);
    }

    static IVolumeParser OpenParser(Stream stream)
    {
        var boot = new byte[512];
        stream.Position = 0;
        if (stream.ReadAtLeast(boot, 512, throwOnEndOfStream: false) < 512)
            return new RawVolumeParser(stream, stream.Length);
        stream.Position = 0;
        if (NtfsParser.IsNtfsBoot(boot)) return new NtfsParser(stream);
        if (ExFatParser.IsExFatBoot(boot) || ExFatParser.TryReadBoot(stream, out _)) return new ExFatParser(stream);
        if (Fat32Parser.IsFat32Boot(boot)) return new Fat32Parser(stream);
        return new RawVolumeParser(stream, stream.Length);
    }

    public Task<IReadOnlyList<DeletedFile>> ScanAsync(IProgress<long>? progress = null, CancellationToken ct = default) => Task.Run(() =>
    {
        opLock ??= OpLock.Acquire(env.LockName);
        source?.Dispose();
        parser = null;
        source = openSource();
        var next = OpenParser(source);
        var found = next.ScanDeleted(progress, ct);
        parser = next;
        return found;
    }, ct);

    sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    /// <summary>Varredura profunda por assinatura com telemetria completa ao vivo (8 MB double-buffering + cluster-skip).</summary>
    public Task<ForensicScanResult> CarveLiveAsync(IProgress<ForensicScanProgress>? progress = null, CancellationToken ct = default, long? maxBytes = null, CarveFilter? filter = null) => Task.Run(() =>
    {
        opLock ??= OpLock.Acquire(env.LockName);
        if (source is null || parser is null)
        {
            source?.Dispose();
            source = openSource();
            parser = OpenParser(source);
            _ = parser.ScanDeleted(null, ct);
        }
        var current = parser;
        var totalBytes = source.Length > 0 ? source.Length : current.TotalClusters * current.ClusterSize;
        var isRaw = current is RawVolumeParser;
        progress?.Report(new(0, totalBytes, 0, 0, 0, null, 0, 0, Math.Max(1, totalBytes / 512), TimeSpan.Zero, null));
        return FileCarver.CarveStream(source, totalBytes,
            skipByteOffset: isRaw ? null : off => current.IsByteAllocated(off) == true,
            startOffset: 0, maxBytes: maxBytes, progress: progress, ct: ct, returnPartialOnCancel: true, filter: filter,
            skipAllocatedRange: isRaw ? null : (off, lim) => current.SkipAllocatedBytes(off, lim));
    });

    /// <summary>Varredura profunda por assinatura (File Carving 512 B em blocos de 8 MB com double-buffering e cluster-skip).</summary>
    public Task<IReadOnlyList<DeletedFile>> CarveAsync(IProgress<long>? progress = null, CancellationToken ct = default, long? maxClusters = null, CarveFilter? filter = null) => Task.Run(() =>
    {
        opLock ??= OpLock.Acquire(env.LockName);
        if (source is null || parser is null)
        {
            source?.Dispose();
            source = openSource();
            parser = OpenParser(source);
            _ = parser.ScanDeleted(null, ct);
        }
        var current = parser;
        var totalBytes = source.Length > 0 ? source.Length : current.TotalClusters * current.ClusterSize;
        var isRaw = current is RawVolumeParser;
        var maxBytes = maxClusters is > 0 ? maxClusters.Value * current.ClusterSize : (long?)null;
        var prog = progress is null ? null : new SyncProgress<ForensicScanProgress>(p => progress.Report(p.BytesRead / Math.Max(current.ClusterSize, 512)));
        var res = FileCarver.CarveStream(source, totalBytes,
            skipByteOffset: isRaw ? null : off => current.IsByteAllocated(off) == true,
            startOffset: 0, maxBytes: maxBytes, progress: prog, ct: ct, returnPartialOnCancel: true, filter: filter,
            skipAllocatedRange: isRaw ? null : (off, lim) => current.SkipAllocatedBytes(off, lim));
        return res.Files;
    });

    /// <summary>
    /// Recuperacao forense completa de midia formatada ou RAW (cartao SD, pen drive, SSD externo):
    /// combina reconstrucao de nomes ($MFT Remnants em NTFS/RAW) + carving cirurgico por setor de 512 B + diagnostico TRIM.
    /// </summary>
    public Task<ForensicScanResult> ScanFormattedAsync(IProgress<ForensicScanProgress>? progress = null, CancellationToken ct = default, long? maxBytes = null, CarveFilter? filter = null) => Task.Run(() =>
    {
        opLock ??= OpLock.Acquire(env.LockName);
        if (source is null)
        {
            source = openSource();
            parser = OpenParser(source);
        }
        var totalBytes = source.Length > 0 ? source.Length : (parser?.TotalClusters ?? 0) * (parser?.ClusterSize ?? 512);
        progress?.Report(new(0, totalBytes, 0, 0, 0, null, 0, 0, Math.Max(1, totalBytes / 512), TimeSpan.Zero, null));
        var hint = parser is NtfsParser ntfs ? ntfs.ClusterSize : 4096;
        // Em cartoes SD/USB formatados em exFAT/FAT32 nao ha $MFT NTFS: vai direto ao carving 512 B em passagem unica (2x mais rapido).
        var includeMft = parser is RawVolumeParser or NtfsParser;
        return FormatRemnants.ScanFormattedMedia(source, totalBytes, hint, maxBytes, progress, ct,
            includeMftRemnants: includeMft, returnPartialOnCancel: true, filter: filter);
    });

    /// <summary>Varre Copias de Sombra (VSS) do Windows comparando contra o volume ativo.</summary>
    public Task<IReadOnlyList<DeletedFile>> ScanShadowCopiesAsync(string liveRoot, IReadOnlyList<ShadowSnapshot>? snapshots = null,
        IReadOnlyList<string>? relativeFolders = null, IProgress<long>? progress = null, CancellationToken ct = default) => Task.Run(() =>
    {
        opLock ??= OpLock.Acquire(env.LockName);
        var snaps = snapshots ?? ShadowCopies.EnumerateWindows();
        return ShadowCopies.ScanDeletedFromSnapshots(liveRoot, snaps, relativeFolders, progress, ct);
    }, ct);

    /// <summary>
    /// Varredura forense completa unificada: combina tabela do sistema de arquivos (ou reconstrucao RAW/formatada),
    /// Copias de Sombra (VSS) e File Carving em setores livres, deduplicando pela melhor fonte.
    /// </summary>
    public Task<ForensicScanResult> ScanAllAsync(string liveRoot, IReadOnlyList<ShadowSnapshot>? snapshots = null,
        IProgress<ForensicScanProgress>? progress = null, CancellationToken ct = default, long? maxCarveBytes = null, CarveFilter? filter = null) => Task.Run(() =>
    {
        opLock ??= OpLock.Acquire(env.LockName);
        source?.Dispose();
        parser = null;
        source = openSource();
        var next = OpenParser(source);
        parser = next;

        var combined = new List<DeletedFile>();
        var indexByOffset = new Dictionary<long, int>();
        var seenOffsets = new HashSet<(long Key, long Size)>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static int SourcePriority(RecoverySource src) => src switch
        {
            RecoverySource.ShadowCopy => 4,
            RecoverySource.Ntfs or RecoverySource.ExFat or RecoverySource.Fat32 => 3,
            RecoverySource.Formatted => 2,
            _ => 1,
        };

        void Merge(IEnumerable<DeletedFile> items)
        {
            foreach (var item in items)
            {
                if (filter is not null && !filter.Matches(item.Name)) continue;
                var pathKey = item.DirectPath ?? (item.Folder + "\\" + item.Name);
                var offKey = item.ByteOffset ?? (item.Runs.Count > 0 ? next.ClusterToByteOffset(item.Runs[0].Lcn) : -1L);
                if (offKey >= 0)
                {
                    if (indexByOffset.TryGetValue(offKey, out var existingIdx))
                    {
                        // Se achou nome original (Formatted/FS) para o mesmo offset ja esculpido (Carved), promove mantendo o nome real!
                        if (SourcePriority(item.SourceKind) > SourcePriority(combined[existingIdx].SourceKind))
                        {
                            combined[existingIdx] = item;
                            seenOffsets.Add((offKey, item.Size));
                        }
                        continue;
                    }
                    if (!seenOffsets.Add((offKey, item.Size))) continue;
                    indexByOffset[offKey] = combined.Count;
                    combined.Add(item);
                    continue;
                }
                if (!seenPaths.Add(pathKey)) continue;
                combined.Add(item);
            }
        }

        var totalBytes = source.Length > 0 ? source.Length : next.TotalClusters * next.ClusterSize;
        var expectedSectors = Math.Max(1, totalBytes / 512);
        // Emite telemetria inicial IMEDIATAMENTE ao abrir o volume (nunca deixa 0 B de 1 B na UI).
        progress?.Report(new(0, totalBytes, 0, 0, 0, null, 0, 0, expectedSectors, TimeSpan.Zero, null));

        // 1. Copias de Sombra (VSS) apenas em volumes NTFS (cartoes SD/USB exFAT/FAT32 nao usam VSS).
        if (next is NtfsParser && !string.IsNullOrWhiteSpace(liveRoot))
        {
            try
            {
                var snaps = snapshots ?? ShadowCopies.EnumerateWindows();
                if (snaps.Count > 0)
                    Merge(ShadowCopies.ScanDeletedFromSnapshots(liveRoot, snaps, null, null, ct));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        if (next is RawVolumeParser)
        {
            var fmt = FormatRemnants.ScanFormattedMedia(source, totalBytes, 4096, maxCarveBytes, progress, ct,
                includeMftRemnants: true, returnPartialOnCancel: true, filter: filter);
            Merge(fmt.Files);
            return new ForensicScanResult(combined, fmt.BytesScanned, fmt.ZeroSectors, fmt.TotalSectors, fmt.Cancelled);
        }

        // 2. Sistema de arquivos (NTFS / exFAT / FAT32 - inclui pastas apagadas e entradas de camera)
        var tableItems = next.ScanDeleted(null, ct);
        Merge(tableItems);

        progress?.Report(new(0, totalBytes, combined.Count, 0, 0, combined.Count > 0 ? combined.ToArray() : null, 0, 0, expectedSectors, TimeSpan.Zero, null));

        // 3. Passagem unica em blocos de 8 MB com double-buffering: File Carving nos setores livres +
        //    em exFAT, extracao de diretorios orfaos (nomes originais pos-Quick Format) sobre o MESMO buffer em RAM (0 I/O extra!).
        Action<long, byte[], int, Action, List<DeletedFile>>? onChunk = null;
        if (next is ExFatParser exfat)
        {
            var seenOrphans = new HashSet<(uint Cluster, long Size, string Name)>();
            var orphanProbe = new byte[512];
            onChunk = (chunkPos, buf, got, beforeProbe, outList) =>
                exfat.ExtractOrphanedDirectoriesFromChunk(chunkPos, buf, got, seenOrphans, outList, filter, orphanProbe, beforeProbe);
        }

        var baseCount = combined.Count;
        // SyncProgress preserva ordem FIFO exata dos eventos (evita troca de ordem via ThreadPool dentro de Task.Run).
        var carveProg = progress is null ? null : new SyncProgress<ForensicScanProgress>(p =>
            progress.Report(p with { FilesFound = baseCount + p.FilesFound }));
        var carved = FileCarver.CarveStream(source, totalBytes,
            skipByteOffset: off => next.IsByteAllocated(off) == true,
            startOffset: 0, maxBytes: maxCarveBytes, progress: carveProg, ct: ct, returnPartialOnCancel: true, filter: filter,
            skipAllocatedRange: (off, lim) => next.SkipAllocatedBytes(off, lim),
            onChunk: onChunk);
        Merge(carved.Files);
        return new ForensicScanResult(combined, carved.BytesScanned, carved.ZeroSectors, carved.TotalSectors, carved.Cancelled);
    });

    /// <summary>Le os ultimos bytes do arquivo em memoria para validar rodapes estruturais (EOI, IEND, %%EOF, EOCD).</summary>
    public byte[]? ReadTail(DeletedFile file, int maxBytes = 8192)
    {
        if (file.State == Recoverability.Lost || file.Size <= 0 || file.TrimZeroed) return null;
        var cap = (int)Math.Min(file.Size, maxBytes);
        var start = file.Size - cap;
        if (file.DirectPath is { } direct)
        {
            try
            {
                using var fs = new FileStream(direct, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length < cap) cap = (int)fs.Length;
                if (cap <= 0) return null;
                fs.Position = fs.Length - cap;
                var buf = new byte[cap];
                var got = fs.ReadAtLeast(buf, cap, throwOnEndOfStream: false);
                return got > 0 ? buf[..got] : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
        if (file.Resident is not null)
        {
            var rLen = Math.Min(file.Resident.Length, maxBytes);
            return rLen > 0 ? file.Resident[^rLen..] : null;
        }
        if (file.ByteOffset is { } rawOff && source is not null)
        {
            try
            {
                source.Position = rawOff + start;
                var buf = new byte[cap];
                var got = source.ReadAtLeast(buf, cap, throwOnEndOfStream: false);
                return got > 0 ? buf[..got] : null;
            }
            catch (Exception e) when (e is IOException or ArgumentException) { return null; }
        }
        if (parser is null || file.Runs.Count == 0) return null;

        var clusterSize = parser.ClusterSize;
        var cluster = new byte[clusterSize];
        using var ms = new MemoryStream(cap);
        long pos = 0;
        foreach (var run in file.Runs)
        {
            var runBytes = run.Clusters * clusterSize;
            if (pos + runBytes <= start) { pos += runBytes; continue; }
            for (long i = 0; i < run.Clusters && pos < file.Size; i++)
            {
                var cEnd = Math.Min(pos + clusterSize, file.Size);
                if (cEnd > start)
                {
                    var skip = (int)Math.Max(0, start - pos);
                    var take = (int)(cEnd - Math.Max(pos, start));
                    Array.Clear(cluster);
                    if (run.Lcn >= 0 && pos < file.Initialized && parser.IsAllocated(run.Lcn + i) == false)
                        parser.ReadCluster(run.Lcn + i, cluster);
                    ms.Write(cluster, skip, take);
                }
                pos += clusterSize;
            }
        }
        return ms.Length > 0 ? ms.ToArray() : null;
    }

    /// <summary>Executa verificacao estrutural real (cabecalho + rodape + deteccao de zeros TRIM) sem gravar em disco.</summary>
    public FileIntegrity VerifyFile(DeletedFile file)
    {
        if (file.TrimZeroed) return FileIntegrity.AllZero;
        if (file.State == Recoverability.Lost || file.Size <= 0) return FileIntegrity.Corrupted;
        var head = ReadPreview(file, 4096);
        if (head is null || head.Length == 0) return FileIntegrity.Unknown;
        var tail = file.Size > 4096 ? ReadTail(file, 8192) : null;
        return FileCarver.VerifyContent(file.Name, head, tail ?? ReadOnlySpan<byte>.Empty);
    }

    /// <summary>Leitura somente memoria dos primeiros bytes do arquivo para previa segura (nunca grava em disco).</summary>
    public byte[]? ReadPreview(DeletedFile file, int maxBytes = 2 << 20)
    {
        if (file.State == Recoverability.Lost || file.Size <= 0 || file.TrimZeroed) return null;
        var cap = (int)Math.Min(file.Size, maxBytes);
        if (file.DirectPath is { } direct)
        {
            try
            {
                using var fs = new FileStream(direct, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var buf = new byte[cap];
                var got = fs.ReadAtLeast(buf, cap, throwOnEndOfStream: false);
                return got > 0 ? buf[..got] : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
        if (file.Resident is not null)
            return file.Resident.Length <= cap ? file.Resident : file.Resident[..cap];
        if (file.ByteOffset is { } rawOff && source is not null)
        {
            try
            {
                source.Position = rawOff;
                var buf = new byte[cap];
                var got = source.ReadAtLeast(buf, cap, throwOnEndOfStream: false);
                return got > 0 ? buf[..got] : null;
            }
            catch (Exception e) when (e is IOException or ArgumentException) { return null; }
        }
        if (parser is null || file.Runs.Count == 0) return null;

        var clusterSize = parser.ClusterSize;
        var cluster = new byte[clusterSize];
        using var ms = new MemoryStream(cap);
        long written = 0;
        foreach (var run in file.Runs)
            for (long i = 0; i < run.Clusters && written < cap; i++)
            {
                var take = (int)Math.Min(clusterSize, cap - written);
                Array.Clear(cluster);
                if (run.Lcn >= 0 && written < file.Initialized && parser.IsAllocated(run.Lcn + i) == false)
                    parser.ReadCluster(run.Lcn + i, cluster);
                ms.Write(cluster, 0, take);
                written += take;
            }
        return ms.ToArray();
    }

    /// <summary>Motivo para recusar o destino, ou null.</summary>
    public string? Refuse(string destination)
    {
        if (!Directory.Exists(destination)) return "nao encontrado";
        var real = Native.FinalPath(destination);
        if (env.Identify(real)?.Volume is not { } serial) return "nao encontrado";
        if (serial == sourceSerial) return "mesmo volume da origem";
        if (zones.Any(z => PathUtil.IsInside(destination, z) || PathUtil.IsInside(real, z))) return "zona da tarefa";
        return null;
    }

    public Task<RecoverResult> RecoverAsync(
        IReadOnlyList<DeletedFile> files,
        string destination,
        IProgress<int>? progress = null,
        CancellationToken ct = default,
        bool preserveStructure = true,
        IProgress<RecoverProgress>? detailProgress = null) => Task.Run(() =>
    {
        if (source is null && parser is null && files.Any(f => f.DirectPath is null && f.Resident is null))
            throw new InvalidOperationException("faca a varredura antes");
        var results = new List<RecoveredFile>();
        if (!Directory.Exists(destination)) return new RecoverResult(null, results, Error: "nao encontrado");
        string? folder = null, error = null;
        var cancelled = false;
        long totalExpected = 0;
        foreach (var f in files)
            if (f.State != Recoverability.Lost && f.Size > 0 && f.Size <= MaxSize)
                totalExpected += f.Size;
        var sw = Stopwatch.StartNew();
        long progressBytes = 0;
        long actualCopiedBytes = 0;
        long lastDetailMs = -1000;

        void EmitDetail(string currentName, long curFileBytes, long curFileTotal, bool force)
        {
            if (detailProgress is null) return;
            var nowMs = sw.ElapsedMilliseconds;
            if (!force && nowMs - lastDetailMs < 100) return;
            lastDetailMs = nowMs;
            var elapsed = sw.Elapsed;
            var bps = elapsed.TotalSeconds > 0.05 ? actualCopiedBytes / elapsed.TotalSeconds : 0;
            var remaining = Math.Max(0, totalExpected - progressBytes);
            TimeSpan? eta = bps > 1024 && remaining > 0
                ? TimeSpan.FromSeconds(Math.Min(86400 * 7, remaining / bps))
                : null;
            detailProgress.Report(new(
                results.Count,
                files.Count,
                currentName,
                curFileBytes,
                curFileTotal,
                Math.Min(progressBytes, totalExpected > 0 ? totalExpected : progressBytes),
                totalExpected,
                bps,
                elapsed,
                eta));
        }

        try
        {
            // Quem escreve pode estar elevado e o destino e do usuario: cada pasta e presa aberta (nao pode ser
            // trocada) e cada pasta e arquivo tem de estar exatamente no caminho pedido, conferido pelo handle.
            var real = Path.GetFullPath(destination);
            using var pinnedDestination = Native.PinDirectory(real);
            // As regras valem para a mesma pasta, ja presa, em que se vai escrever.
            if (Refuse(real) is { } refused) return new RecoverResult(null, results, Error: refused);
            var holder = Path.Combine(real, FolderName);
            using var pinnedHolder = CreatePinned(holder);
            if (env.Identify(holder)?.Volume == sourceSerial) return new RecoverResult(null, results, Error: "link");
            var target = PathUtil.Unique(Path.Combine(holder, DateTime.Now.ToString("yyyyMMdd-HHmmss")));
            using var pinnedTarget = CreatePinned(target);
            folder = target;
            if (files.Count > 0)
                EmitDetail(files[0].Name, 0, Math.Max(0, files[0].Size), force: true);
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var expectedThis = file.State != Recoverability.Lost && file.Size > 0 && file.Size <= MaxSize ? file.Size : 0L;
                var fileBase = progressBytes;
                long fileCopied = 0;
                EmitDetail(file.Name, 0, expectedThis, force: true);
                // Erro de um arquivo nao derruba os outros; disco cheio e link plantado param tudo.
                try
                {
                    results.Add(Copy(file, target, preserveStructure, ct, delta =>
                    {
                        if (delta <= 0) return;
                        fileCopied += delta;
                        actualCopiedBytes += delta;
                        progressBytes = fileBase + Math.Min(fileCopied, expectedThis > 0 ? expectedThis : fileCopied);
                        EmitDetail(file.Name, fileCopied, expectedThis, force: false);
                    }));
                }
                catch (Exception e) when (e is IOException and not LinkException || e is UnauthorizedAccessException)
                {
                    var reason = Native.Reason(e);
                    if (reason == "disco cheio") throw;
                    results.Add(new(file, Recoverability.Lost, null, reason));
                }
                progressBytes = Math.Max(progressBytes, fileBase + expectedThis);
                progress?.Report(results.Count);
                EmitDetail(file.Name, expectedThis, expectedThis, force: true);
            }
        }
        catch (OperationCanceledException) { cancelled = true; }
        catch (LinkException) { error = "link"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = Native.Reason(e); }

        if (env.Identify(Existing(env.DataDir))?.Volume != sourceSerial)
        {
            var written = results.Where(r => r.Path is not null).ToList();
            env.Activity.Add(new(DateTime.UtcNow, "recuperacao", "recuperar", written.Count, results.Count - written.Count, written.Sum(r => r.Source.Size), null));
        }
        return new RecoverResult(folder, results, cancelled, error);
    });

    static SafeFileHandle CreatePinned(string dir)
    {
        Directory.CreateDirectory(dir);
        return Native.PinDirectory(dir);
    }

    static string Existing(string path)
    {
        while (!Directory.Exists(path) && Path.GetDirectoryName(path) is { } parent) path = parent;
        return path;
    }

    /// <summary>Nome vindo do disco e dado nao confiavel.</summary>
    public static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ');
        if (clean.Length == 0) return "_";
        var stem = clean.Split('.')[0].TrimEnd().ToUpperInvariant();
        var reserved = stem is "CON" or "PRN" or "AUX" or "NUL" ||
                       (stem.Length == 4 && stem[..3] is "COM" or "LPT" && char.IsDigit(stem[3]));
        return reserved ? "_" + clean : clean;
    }

    RecoveredFile Copy(DeletedFile file, string folder, bool preserveStructure, CancellationToken ct, Action<long> onBytesCopied)
    {
        if (file.State == Recoverability.Lost || file.Size > MaxSize) return new(file, Recoverability.Lost, null);
        var pins = new List<SafeFileHandle>();
        try
        {
            var dir = folder;
            if (preserveStructure)
            {
                foreach (var part in file.Folder.Split('\\', StringSplitOptions.RemoveEmptyEntries))
                {
                    dir = Path.Combine(dir, SafeName(part));
                    pins.Add(CreatePinned(dir));
                }
            }
            else
            {
                var catFolder = Categorize.File(file.Name, top: false) switch
                {
                    Category.Images => "Imagens",
                    Category.Videos => "Videos",
                    Category.Documents => "Documentos",
                    Category.Audio => "Audio",
                    Category.Archives => "Compactados",
                    Category.Programs => "Programas",
                    _ => "Outros",
                };
                dir = Path.Combine(dir, catFolder);
                pins.Add(CreatePinned(dir));
            }
            return Write(file, PathUtil.Unique(Path.Combine(dir, SafeName(file.Name))), ct, onBytesCopied);
        }
        finally { pins.ForEach(p => p.Dispose()); }
    }

    const int CopyChunkBytes = 4 << 20; // 4 MB sequencial: reduz syscalls em 32x-1024x em videos 4K/SDXC

    RecoveredFile Write(DeletedFile file, string path, CancellationToken ct, Action<long> onBytesCopied)
    {
        var outcome = file.State;
        var complete = false;
        using var output = Native.CreateNewVerified(path);
        try
        {
            if (file.DirectPath is { } direct)
            {
                using var input = new FileStream(direct, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
                var buf = ArrayPool<byte>.Shared.Rent(CopyChunkBytes);
                try
                {
                    int n;
                    while ((n = input.Read(buf, 0, CopyChunkBytes)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        output.Write(buf, 0, n);
                        onBytesCopied(n);
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buf); }
            }
            else if (file.Resident is not null)
            {
                output.Write(file.Resident);
                onBytesCopied(file.Resident.Length);
            }
            else if (file.ByteOffset is { } rawOff && source is not null && (file.Runs.Count == 0 || parser is null))
            {
                source.Position = rawOff;
                var buf = ArrayPool<byte>.Shared.Rent(CopyChunkBytes);
                try
                {
                    long remaining = file.Size;
                    while (remaining > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        var want = (int)Math.Min(CopyChunkBytes, remaining);
                        var got = source.ReadAtLeast(buf.AsSpan(0, want), want, throwOnEndOfStream: false);
                        if (got <= 0) { outcome = Recoverability.Partial; break; }
                        output.Write(buf, 0, got);
                        remaining -= got;
                        onBytesCopied(got);
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buf); }
            }
            else
            {
                var size = parser!.ClusterSize;
                var maxBatchClusters = Math.Max(1, CopyChunkBytes / size);
                var batchBufSize = maxBatchClusters * size;
                var buffer = ArrayPool<byte>.Shared.Rent(batchBufSize);
                try
                {
                    long written = 0;
                    foreach (var run in file.Runs)
                    {
                        long i = 0;
                        while (i < run.Clusters && written < file.Size)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (run.Lcn < 0 || written >= file.Initialized)
                            {
                                var remClusters = Math.Min(maxBatchClusters, run.Clusters - i);
                                var wantBytes = (int)Math.Min(remClusters * size, file.Size - written);
                                Array.Clear(buffer, 0, wantBytes);
                                output.Write(buffer, 0, wantBytes);
                                written += wantBytes;
                                i += (wantBytes + size - 1) / size;
                                onBytesCopied(wantBytes);
                                continue;
                            }

                            if (parser.IsAllocated(run.Lcn + i) == false)
                            {
                                var maxHere = (int)Math.Min(maxBatchClusters, run.Clusters - i);
                                var remFileClusters = (int)Math.Min(maxHere, (file.Size - written + size - 1) / size);
                                var contig = 1;
                                while (contig < remFileClusters && parser.IsAllocated(run.Lcn + i + contig) == false)
                                    contig++;

                                if (parser.ReadClusters(run.Lcn + i, contig, buffer))
                                {
                                    var writeBytes = (int)Math.Min((long)contig * size, file.Size - written);
                                    var validBytes = file.Initialized - written;
                                    if (validBytes < writeBytes)
                                        Array.Clear(buffer, (int)Math.Max(0, validBytes), writeBytes - (int)Math.Max(0, validBytes));
                                    output.Write(buffer, 0, writeBytes);
                                    written += writeBytes;
                                    i += contig;
                                    onBytesCopied(writeBytes);
                                }
                                else
                                {
                                    // Fallback seguro cluster a cluster em setor defeituoso sem perder o restante do bloco.
                                    for (var k = 0; k < contig && written < file.Size; k++)
                                    {
                                        ct.ThrowIfCancellationRequested();
                                        var count = (int)Math.Min(size, file.Size - written);
                                        Array.Clear(buffer, 0, size);
                                        if (!parser.ReadCluster(run.Lcn + i + k, buffer))
                                        {
                                            Array.Clear(buffer, 0, size);
                                            outcome = Recoverability.Partial;
                                        }
                                        var valid = file.Initialized - written;
                                        if (valid < size) Array.Clear(buffer, (int)Math.Max(0, valid), size - (int)Math.Max(0, valid));
                                        output.Write(buffer, 0, count);
                                        written += count;
                                        onBytesCopied(count);
                                    }
                                    i += contig;
                                }
                            }
                            else
                            {
                                // Reaproveitado = conteudo de outro arquivo: zera em lote mantendo alinhamento.
                                var maxHere = (int)Math.Min(maxBatchClusters, run.Clusters - i);
                                var remFileClusters = (int)Math.Min(maxHere, (file.Size - written + size - 1) / size);
                                var bad = 1;
                                while (bad < remFileClusters && parser.IsAllocated(run.Lcn + i + bad) != false)
                                    bad++;
                                var writeBytes = (int)Math.Min((long)bad * size, file.Size - written);
                                Array.Clear(buffer, 0, writeBytes);
                                output.Write(buffer, 0, writeBytes);
                                outcome = Recoverability.Partial;
                                written += writeBytes;
                                i += bad;
                                onBytesCopied(writeBytes);
                            }
                        }
                    }
                    if (written < file.Size)
                    {
                        // Trechos que o registro nao descreve: completa com zeros.
                        output.SetLength(file.Size);
                        onBytesCopied(file.Size - written);
                        outcome = Recoverability.Partial;
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
            output.Flush();
            if (output.Length != file.Size) outcome = Recoverability.Partial;
            complete = true;
        }
        finally
        {
            if (!complete) Native.DeleteOnClose(output.SafeFileHandle);
        }
        return new(file, outcome, path);
    }

    public void Dispose()
    {
        source?.Dispose();
        opLock?.Dispose();
    }
}
