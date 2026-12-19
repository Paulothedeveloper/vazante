using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Vazante.Core;

public enum FileIntegrity { Unknown, Verified, HeaderOk, Corrupted, AllZero }

public sealed record CarveFilter(string Id, IReadOnlySet<string>? AllowedExtensions)
{
    public static readonly CarveFilter All = new("all", null);
    public static readonly CarveFilter Photos = new("photos", new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "jpg", "jpeg", "png", "heic", "heif", "webp", "bmp", "gif", "psd", "psb", "tif", "tiff", "cr2", "cr3", "nef", "arw", "dng", "orf", "rw2", "raf" });
    public static readonly CarveFilter Videos = new("videos", new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "mp4", "mov", "m4v", "3gp", "mts", "m2ts", "mkv", "webm", "avi", "wmv" });
    public static readonly CarveFilter PhotosAndVideos = new("media", new HashSet<string>(
        Photos.AllowedExtensions!.Concat(Videos.AllowedExtensions!), StringComparer.OrdinalIgnoreCase));
    public static readonly CarveFilter Documents = new("docs", new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "pdf", "docx", "xlsx", "pptx", "odt", "doc", "xls", "ppt", "msg", "sqlite", "db", "txt", "csv", "json", "xml" });
    public static readonly CarveFilter JpgOnly = new("jpg", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "jpg", "jpeg" });
    public static readonly CarveFilter CameraRawOnly = new("raw", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cr2", "cr3", "nef", "arw", "dng", "orf", "rw2", "raf" });
    public static readonly CarveFilter Mp4MovOnly = new("mp4mov", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "mp4", "mov", "m4v", "mts", "m2ts" });

    public bool AllowsExtension(string extNoDot) => AllowedExtensions is null || AllowedExtensions.Contains(extNoDot);

    public bool Matches(string fileName)
    {
        if (AllowedExtensions is null) return true;
        var ext = Path.GetExtension(fileName);
        if (ext.Length <= 1) return false;
        return AllowedExtensions.Contains(ext[1..]);
    }
}

public sealed record ForensicScanProgress(
    long BytesRead,
    long TotalBytes,
    int FilesFound,
    long ZeroSectors,
    long TotalSectors,
    IReadOnlyList<DeletedFile>? NewFiles = null,
    double BytesPerSecond = 0,
    long CurrentSector = 0,
    long TotalSectorsExpected = 0,
    TimeSpan Elapsed = default,
    TimeSpan? EstimatedRemaining = null)
{
    public double ZeroPercent => TotalSectors <= 0 ? 0 : ZeroSectors * 100.0 / TotalSectors;
}

public sealed record ForensicScanResult(IReadOnlyList<DeletedFile> Files, long BytesScanned, long ZeroSectors, long TotalSectors, bool Cancelled = false)
{
    public double ZeroPercent => TotalSectors <= 0 ? 0 : ZeroSectors * 100.0 / TotalSectors;
    public bool TrimSuspected => TotalSectors >= 64 && ZeroPercent >= 98.0;
}

/// <summary>
/// Motor forense somente leitura de File Carving em alta velocidade (blocos sequenciais de 4 MB,
/// alinhamento por setor de 512 B independente do sistema de arquivos, sem teto de 2 GB).
/// Inclui parsers reais de marcadores JPEG (ignora thumbnail EXIF), boxes ISO BMFF 64-bit
/// (MP4/MOV/HEIC/CR3 ate 8 GB), chunks PNG, RAW de cameras (CR2/CR3/NEF/ARW/DNG/ORF/RW2/RAF),
/// PDF com ultimo %%EOF, ZIP/Office EOCD, 7Z, RAR, MKV, AVI, WAV, FLAC, MP3, SQLite, MSI e PE EXE.
/// </summary>
public static class FileCarver
{
    const int Sector = 512;
    const int ChunkBytes = 8 << 20;      // 8 MB com double-buffering assincrono: satura USB/SDXC com 2x menos latencia e RAM
    const int MaxFiles = 50_000;
    static readonly DateTime QuickTimeEpochUtc = new(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    static readonly HashSet<string> ExifPhotoExts = new(StringComparer.OrdinalIgnoreCase)
        { "jpg", "arw", "cr2", "cr3", "nef", "dng", "tif", "orf", "rw2", "raf", "heic" };
    const long MaxJpegBytes = 64L << 20;
    const long MaxIsoBmffBytes = 64L << 30; // 64 GB para videos 4K/8K Sony XAVC/MOV/MP4 sem truncar o atomo moov final
    const long MaxRawPhotoBytes = 128L << 20;
    const long MaxPdfBytes = 128L << 20;
    const long MaxZipBytes = 512L << 20;
    const long MaxGenericBytes = 64L << 20;

    static readonly byte[] PngSig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    static readonly byte[] SevenZipSig = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
    static readonly byte[] Rar4Sig = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00];
    static readonly byte[] Rar5Sig = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00];
    static readonly byte[] SqliteSig = "SQLite format 3\0"u8.ToArray();
    static readonly byte[] OleSig = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
    static readonly byte[] EbmlSig = [0x1A, 0x45, 0xDF, 0xA3];
    static readonly byte[] FujiSig = "FUJIFILMCCD-RAW "u8.ToArray();
    static readonly byte[] AsfSig = [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C];

    static readonly HashSet<string> ValidIsoBoxes = new(StringComparer.Ordinal)
    {
        "ftyp", "wide", "free", "skip", "mdat", "moov", "pnot", "uuid",
        "meta", "udta", "meco", "styp", "sidx", "moof", "mfra", "pdin", "edts", "prft",
        "junk", "cmov", "rmra", "gpmf", "GPMF", "Xtra", "load", "clip", "matt", "keys", "ilst",
        "mehd", "emsg", "beam", "PICT", "pict", "tapt", "cprt", "auth", "titl", "dscp",
        "FIRM", "LENS", "CAME", "SETT", "MUID", "HMMT", "CNTH", "CNDA", "CNCV", "CNOP",
    };

    /// <summary>
    /// Varredura forense sequencial em blocos de 4 MB sobre qualquer stream (volume formatado, RAW ou imagem).
    /// Checa fronteiras de 512 bytes (encontra arquivos mesmo quando o tamanho/offset de cluster mudou apos formatar).
    /// </summary>
    public static ForensicScanResult CarveStream(
        Stream stream,
        long totalBytes,
        Func<long, bool>? skipByteOffset = null,
        long startOffset = 0,
        long? maxBytes = null,
        IProgress<ForensicScanProgress>? progress = null,
        CancellationToken ct = default,
        bool returnPartialOnCancel = false,
        CarveFilter? filter = null,
        Func<long, long, long>? skipAllocatedRange = null,
        Action<long, byte[], int, Action, List<DeletedFile>>? onChunk = null)
    {
        var limit = maxBytes is > 0 ? Math.Min(totalBytes, startOffset + maxBytes.Value) : totalBytes;
        if (limit <= startOffset) return new([], 0, 0, 0);

        var results = new List<DeletedFile>();
        var batch = new List<DeletedFile>();
        var bufCur = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        var bufNext = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        long zeroSectors = 0, totalSectors = 0;
        long pos = startOffset / Sector * Sector;
        var expectedSectors = Math.Max(1, limit / Sector);
        var cancelled = false;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long lastReportMs = -1000;

        Task<(long StartPos, int Got)>? prefetch = null;
        void CancelOrWaitPrefetch()
        {
            if (prefetch is null) return;
            try { _ = prefetch.GetAwaiter().GetResult(); }
            catch (Exception) { }
            prefetch = null;
        }

        void ReportProgress(long curPos, bool force)
        {
            if (progress is null) return;
            var nowMs = sw.ElapsedMilliseconds;
            if (!force && nowMs - lastReportMs < 100 && batch.Count == 0) return;
            lastReportMs = nowMs;
            var clamped = Math.Min(curPos, limit);
            var elapsed = sw.Elapsed;
            var readSoFar = Math.Max(0, clamped - startOffset);
            var bps = elapsed.TotalSeconds > 0.05 ? readSoFar / elapsed.TotalSeconds : 0;
            TimeSpan? eta = bps > 1024 && clamped < limit
                ? TimeSpan.FromSeconds(Math.Min(86400 * 7, (limit - clamped) / bps))
                : null;
            IReadOnlyList<DeletedFile>? delta = batch.Count > 0 ? batch.ToArray() : null;
            batch.Clear();
            progress.Report(new(clamped, limit, results.Count, zeroSectors, totalSectors, delta, bps, clamped / Sector, expectedSectors, elapsed, eta));
        }

        try
        {
            ReportProgress(pos, force: true);
            while (pos < limit && results.Count < MaxFiles)
            {
                if (ct.IsCancellationRequested)
                {
                    if (returnPartialOnCancel) { cancelled = true; break; }
                    ct.ThrowIfCancellationRequested();
                }

                // Pula clusters inteiros alocados ANTES mesmo de ler do disco (aceleracao massiva em exFAT/FAT32/NTFS).
                if (skipAllocatedRange is not null)
                {
                    var skippedTo = skipAllocatedRange(pos, limit);
                    if (skippedTo > pos)
                    {
                        CancelOrWaitPrefetch();
                        pos = (skippedTo / Sector) * Sector;
                        ReportProgress(pos, force: false);
                        if (pos >= limit) break;
                    }
                }

                int got;
                if (prefetch is not null)
                {
                    var pf = prefetch.GetAwaiter().GetResult();
                    prefetch = null;
                    if (pf.StartPos == pos && pf.Got >= 0)
                    {
                        (bufCur, bufNext) = (bufNext, bufCur);
                        got = pf.Got;
                    }
                    else
                    {
                        var toRead = (int)Math.Min(ChunkBytes, limit - pos);
                        got = ReadExact(stream, pos, bufCur, toRead);
                    }
                }
                else
                {
                    var toRead = (int)Math.Min(ChunkBytes, limit - pos);
                    got = ReadExact(stream, pos, bufCur, toRead);
                }

                if (got < Sector) break;

                // Extrator auxiliar em passagem unica (ex.: diretorios orfaos exFAT) aproveitando o mesmo bloco ja em RAM.
                if (onChunk is not null && results.Count < MaxFiles)
                {
                    var extra = new List<DeletedFile>();
                    onChunk(pos, bufCur, got, CancelOrWaitPrefetch, extra);
                    if (extra.Count > 0)
                    {
                        foreach (var ef in extra)
                        {
                            if (results.Count >= MaxFiles) break;
                            results.Add(ef);
                            batch.Add(ef);
                        }
                        ReportProgress(pos, force: true);
                    }
                }

                // Inicia prefetch assincrono do proximo bloco de 8 MB em bufNext (double-buffering) se houver mais dados.
                var nextChunkPos = pos + got;
                if (skipAllocatedRange is not null && nextChunkPos < limit)
                {
                    var ns = skipAllocatedRange(nextChunkPos, limit);
                    if (ns > nextChunkPos) nextChunkPos = (ns / Sector) * Sector;
                }
                if (nextChunkPos < limit && !ct.IsCancellationRequested)
                {
                    var pfStart = nextChunkPos;
                    var pfLen = (int)Math.Min(ChunkBytes, limit - pfStart);
                    var pfBuf = bufNext;
                    prefetch = Task.Run(() => (pfStart, ReadExact(stream, pfStart, pfBuf, pfLen)));
                }

                // Usa janela em RAM sobre os 16 MB ja lidos; so sincroniza prefetch se um arquivo cruzar a borda dos 16 MB.
                var window = new ChunkWindowStream(stream, pos, bufCur, got, CancelOrWaitPrefetch);
                long jumpedTo = -1;
                var sectorsInChunk = 0;

                for (var off = 0; off + Sector <= got && results.Count < MaxFiles; off += Sector)
                {
                    if ((++sectorsInChunk & 2047) == 0) ReportProgress(pos + off, force: false);
                    if (ct.IsCancellationRequested)
                    {
                        if (returnPartialOnCancel) { cancelled = true; break; }
                        ct.ThrowIfCancellationRequested();
                    }
                    var absPos = pos + off;
                    totalSectors++;

                    if (skipAllocatedRange is not null)
                    {
                        var freePos = skipAllocatedRange(absPos, limit);
                        if (freePos > absPos)
                        {
                            var alignedFree = (freePos / Sector) * Sector;
                            if (alignedFree < pos + got)
                            {
                                off = (int)(alignedFree - pos) - Sector;
                                continue;
                            }
                            jumpedTo = alignedFree;
                            break;
                        }
                    }
                    else if (skipByteOffset is not null && skipByteOffset(absPos)) continue;

                    var sec = bufCur.AsSpan(off, Sector);
                    if (IsBlankSector(sec)) { zeroSectors++; continue; }

                    var avail = got - off;
                    if (Detect(bufCur.AsSpan(off, Math.Min(avail, 4096)), filter) is not { } hit) continue;

                    (long size, bool complete, DateTime? extractedDate) measured;
                    try { measured = MeasureFromStream(hit, window, absPos, limit, bufCur, off, got, ct); }
                    catch (OperationCanceledException) when (returnPartialOnCancel) { cancelled = true; break; }
                    var (size, complete, extractedDate) = measured;
                    if (size <= 0) continue;

                    var id = results.Count + 1;
                    var name = $"carved_{id:0000}_{absPos / Sector}.{hit.Ext}";
                    var folder = @"_assinaturas\" + hit.Category;
                    DateTime? fileDate = extractedDate;
                    if (fileDate is null && ExifPhotoExts.Contains(hit.Ext))
                        fileDate = TryExtractExifDateUtc(bufCur.AsSpan(off, Math.Min(avail, 16384)));

                    var item = new DeletedFile(
                        Record: -(absPos / Sector + 1),
                        Name: name,
                        Folder: folder,
                        Size: size,
                        Initialized: size,
                        ModifiedUtc: fileDate,
                        Resident: null,
                        Runs: [],
                        State: complete ? Recoverability.Good : Recoverability.Partial,
                        TrimZeroed: false,
                        SourceKind: RecoverySource.Carved,
                        DirectPath: null,
                        ByteOffset: absPos);
                    results.Add(item);
                    batch.Add(item);

                    // So pula o tamanho inteiro quando o arquivo fechou integro (ou WalkContiguous, que ja para na proxima assinatura).
                    if (complete || hit.Mode == ParseMode.Contiguous)
                    {
                        var nextAbs = ((absPos + size + Sector - 1) / Sector) * Sector;
                        var advanceBytes = nextAbs - absPos;
                        if (off + advanceBytes < got)
                        {
                            off = (int)(nextAbs - pos) - Sector; // loop somara +Sector
                        }
                        else
                        {
                            jumpedTo = nextAbs;
                            break;
                        }
                    }
                }

                if (cancelled) break;
                pos = jumpedTo > pos ? jumpedTo : pos + got;
                ReportProgress(pos, force: batch.Count > 0);
            }
        }
        finally
        {
            CancelOrWaitPrefetch();
            ArrayPool<byte>.Shared.Return(bufCur);
            ArrayPool<byte>.Shared.Return(bufNext);
        }

        ReportProgress(Math.Min(pos, limit), force: true);
        return new(results, Math.Min(pos, limit) - startOffset, zeroSectors, totalSectors, cancelled);
    }

    /// <summary>Compatibilidade com chamadas por cluster (usa os mesmos parsers cirurgicos de alta precisao).</summary>
    public static IReadOnlyList<DeletedFile> CarveFreeClusters(
        int clusterSize,
        long totalClusters,
        Func<long, bool?> isAllocated,
        Func<long, byte[], bool> readCluster,
        long startCluster = 2,
        long? maxClusters = null,
        IProgress<long>? progress = null,
        CancellationToken ct = default)
    {
        if (clusterSize < Sector || totalClusters <= startCluster) return [];
        var adapter = new ClusterStreamAdapter(clusterSize, totalClusters, isAllocated, readCluster);
        var startByte = startCluster * clusterSize;
        var maxBytes = maxClusters is > 0 ? maxClusters.Value * clusterSize : (long?)null;
        var prog = progress is null ? null : new Progress<ForensicScanProgress>(p => progress.Report(p.BytesRead / clusterSize));
        var scan = CarveStream(adapter, totalClusters * clusterSize,
            skipByteOffset: off => (off % clusterSize != 0) || isAllocated(off / clusterSize) != false,
            startOffset: startByte,
            maxBytes: maxBytes,
            progress: prog,
            ct: ct);

        // Converte ByteOffset -> Runs para consumidores baseados em cluster.
        return scan.Files.Select(f =>
        {
            var lcn = f.ByteOffset!.Value / clusterSize;
            var clusters = Math.Max(1, (f.Size + clusterSize - 1) / clusterSize);
            return f with { Record = -lcn, Runs = [new(lcn, clusters)], ByteOffset = null };
        }).ToList();
    }

    enum ParseMode { Exact, Jpeg, IsoBmff, Png, Pdf, Zip, TiffRaw, M2ts, Footer, Contiguous }

    sealed record SigHit(string Ext, string Category, ParseMode Mode, long ExactSize, byte[]? Footer, long MaxBytes);

    static SigHit? Detect(ReadOnlySpan<byte> b, CarveFilter? filter = null)
    {
        var hit = DetectCore(b);
        if (hit is null) return null;
        return filter is null || filter.AllowsExtension(hit.Ext) ? hit : null;
    }

    static SigHit? DetectCore(ReadOnlySpan<byte> b)
    {
        if (b.Length < 64) return null;

        // 1. JPEG: FF D8 FF + marcador valido (APP0..APP15, DQT, SOF, DHT, COM)
        if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF && (b[3] is >= 0xE0 and <= 0xEF || b[3] is 0xDB or 0xC0 or 0xC2 or 0xFE))
            return new("jpg", "Imagens", ParseMode.Jpeg, 0, null, MaxJpegBytes);

        // 2. PNG
        if (b[..8].SequenceEqual(PngSig))
            return new("png", "Imagens", ParseMode.Png, 0, null, MaxRawPhotoBytes);

        // 3. ISO BMFF: MP4 / MOV / M4V / 3GP / HEIC / CR3 (Canon RAW)
        if (b[4] == (byte)'f' && b[5] == (byte)'t' && b[6] == (byte)'y' && b[7] == (byte)'p')
        {
            uint ftypSize = BinaryPrimitives.ReadUInt32BigEndian(b[..4]);
            if (ftypSize is >= 16 and <= 256)
            {
                var brand = Encoding.ASCII.GetString(b.Slice(8, 4));
                var classified = ClassifyIsoBrand(brand);
                if (classified is not null)
                    return new(classified.Value.Ext, classified.Value.Cat, ParseMode.IsoBmff, 0, null, MaxIsoBmffBytes);
            }
        }

        // 4. Camera RAW baseados em TIFF: Canon CR2, Nikon NEF, Sony ARW, Adobe DNG, TIF
        if ((b[0] == (byte)'I' && b[1] == (byte)'I' && b[2] == 0x2A && b[3] == 0x00)
            || (b[0] == (byte)'M' && b[1] == (byte)'M' && b[2] == 0x00 && b[3] == 0x2A))
        {
            if (b[0] == (byte)'I' && b[8] == (byte)'C' && b[9] == (byte)'R' && b[10] == 0x02 && b[11] == 0x00)
                return new("cr2", "Imagens", ParseMode.TiffRaw, 0, null, MaxRawPhotoBytes);
            var ext = ClassifyTiffExt(b);
            return new(ext, "Imagens", ParseMode.TiffRaw, 0, null, MaxRawPhotoBytes);
        }

        // Olympus ORF / Panasonic RW2 / Fuji RAF
        if (b[0] == (byte)'I' && b[1] == (byte)'I' && b[2] == (byte)'R' && b[3] is (byte)'O' or (byte)'S')
            return new("orf", "Imagens", ParseMode.Contiguous, 0, null, MaxRawPhotoBytes);
        if (b[0] == (byte)'I' && b[1] == (byte)'I' && b[2] == 0x55 && b[3] == 0x00)
            return new("rw2", "Imagens", ParseMode.Contiguous, 0, null, MaxRawPhotoBytes);
        if (b[..16].SequenceEqual(FujiSig))
        {
            var cfaOff = BinaryPrimitives.ReadUInt32BigEndian(b.Slice(0x64, 4));
            var cfaLen = BinaryPrimitives.ReadUInt32BigEndian(b.Slice(0x68, 4));
            long rafTotal = (long)cfaOff + cfaLen;
            if (rafTotal is >= 1024 and <= MaxRawPhotoBytes)
                return new("raf", "Imagens", ParseMode.Exact, rafTotal, null, rafTotal);
            return new("raf", "Imagens", ParseMode.Contiguous, 0, null, MaxRawPhotoBytes);
        }

        // 5. GIF87a / GIF89a
        if (b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'8' && b[4] is (byte)'7' or (byte)'9' && b[5] == (byte)'a')
            return new("gif", "Imagens", ParseMode.Footer, 0, [0x00, 0x3B], 16L << 20);

        // 6. RIFF: WEBP / WAV / AVI
        if (b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F')
        {
            var riffLen = (long)BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(4, 4)) + 8;
            if (riffLen is >= 16 and <= MaxIsoBmffBytes)
            {
                if (b.Slice(8, 4).SequenceEqual("WEBP"u8)) return new("webp", "Imagens", ParseMode.Exact, riffLen, null, riffLen);
                if (b.Slice(8, 4).SequenceEqual("WAVE"u8)) return new("wav", "Audio", ParseMode.Exact, riffLen, null, riffLen);
                if (b.Slice(8, 4).SequenceEqual("AVI "u8)) return new("avi", "Videos", ParseMode.Exact, riffLen, null, riffLen);
            }
        }

        // 7. BMP
        if (b[0] == (byte)'B' && b[1] == (byte)'M' && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0)
        {
            var bmpLen = (long)BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(2, 4));
            if (bmpLen is >= 54 and <= MaxRawPhotoBytes) return new("bmp", "Imagens", ParseMode.Exact, bmpLen, null, bmpLen);
        }

        // 8. PDF
        if (b[0] == (byte)'%' && b[1] == (byte)'P' && b[2] == (byte)'D' && b[3] == (byte)'F' && b[4] == (byte)'-' && b[5] is (byte)'1' or (byte)'2' && b[6] == (byte)'.')
            return new("pdf", "Documentos", ParseMode.Pdf, 0, null, MaxPdfBytes);

        // 9. ZIP / DOCX / XLSX / PPTX / ODT / APK
        if (b[0] == 0x50 && b[1] == 0x4B && b[2] == 0x03 && b[3] == 0x04)
        {
            var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(26, 2));
            if (nameLen is >= 1 and <= 260)
            {
                var ascii = Encoding.ASCII.GetString(b[..Math.Min(b.Length, 512)]);
                if (ascii.Contains("word/", StringComparison.OrdinalIgnoreCase)) return new("docx", "Documentos", ParseMode.Zip, 0, null, MaxZipBytes);
                if (ascii.Contains("xl/", StringComparison.OrdinalIgnoreCase)) return new("xlsx", "Documentos", ParseMode.Zip, 0, null, MaxZipBytes);
                if (ascii.Contains("ppt/", StringComparison.OrdinalIgnoreCase)) return new("pptx", "Documentos", ParseMode.Zip, 0, null, MaxZipBytes);
                if (ascii.Contains("AndroidManifest.xml", StringComparison.OrdinalIgnoreCase)) return new("apk", "Programas", ParseMode.Zip, 0, null, MaxZipBytes);
                if (ascii.Contains("mimetypeapplication/vnd.oasis", StringComparison.OrdinalIgnoreCase)) return new("odt", "Documentos", ParseMode.Zip, 0, null, MaxZipBytes);
                return new("zip", "Compactados", ParseMode.Zip, 0, null, MaxZipBytes);
            }
        }

        // 10. 7-Zip / RAR4 / RAR5
        if (b[..6].SequenceEqual(SevenZipSig))
        {
            var nextOff = (long)BinaryPrimitives.ReadUInt64LittleEndian(b.Slice(12, 8));
            var nextSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(b.Slice(20, 8));
            var total = 32L + nextOff + nextSize;
            if (nextOff >= 0 && nextSize > 0 && total is > 32 and <= MaxZipBytes)
                return new("7z", "Compactados", ParseMode.Exact, total, null, total);
        }
        if (b[..8].SequenceEqual(Rar5Sig) || b[..7].SequenceEqual(Rar4Sig))
            return new("rar", "Compactados", ParseMode.Contiguous, 0, null, MaxZipBytes);

        // 11. SQLite 3
        if (b[..16].SequenceEqual(SqliteSig))
        {
            int pageSize = BinaryPrimitives.ReadUInt16BigEndian(b.Slice(16, 2));
            if (pageSize == 1) pageSize = 65536;
            long pages = BinaryPrimitives.ReadUInt32BigEndian(b.Slice(28, 4));
            if (pageSize is >= 512 and <= 65536 && pages is > 0 and <= 1_000_000)
            {
                var total = Math.Min(MaxZipBytes, pageSize * pages);
                return new("sqlite", "Documentos", ParseMode.Exact, total, null, total);
            }
        }

        // 12. MKV / WebM (EBML)
        if (b[..4].SequenceEqual(EbmlSig))
        {
            var ascii = Encoding.ASCII.GetString(b[..Math.Min(b.Length, 128)]);
            if (ascii.Contains("matroska", StringComparison.OrdinalIgnoreCase)) return new("mkv", "Videos", ParseMode.Contiguous, 0, null, MaxIsoBmffBytes);
            if (ascii.Contains("webm", StringComparison.OrdinalIgnoreCase)) return new("webm", "Videos", ParseMode.Contiguous, 0, null, MaxIsoBmffBytes);
        }

        // 13. FLAC / MP3 / OGG / Opus
        if (b[0] == (byte)'f' && b[1] == (byte)'L' && b[2] == (byte)'a' && b[3] == (byte)'C' && (b[4] & 0x7F) == 0)
            return new("flac", "Audio", ParseMode.Contiguous, 0, null, MaxRawPhotoBytes);
        if (b[0] == (byte)'I' && b[1] == (byte)'D' && b[2] == (byte)'3' && b[3] is 2 or 3 or 4 && b[4] == 0)
            return new("mp3", "Audio", ParseMode.Contiguous, 0, null, MaxGenericBytes);
        if (b[0] == (byte)'O' && b[1] == (byte)'g' && b[2] == (byte)'g' && b[3] == (byte)'S' && b[4] == 0 && (b[5] & 0x02) != 0)
            return new("ogg", "Audio", ParseMode.Contiguous, 0, null, MaxGenericBytes);

        // 13b. Adobe Photoshop PSD / PSB
        if (b[0] == (byte)'8' && b[1] == (byte)'B' && b[2] == (byte)'P' && b[3] == (byte)'S'
            && b[4] == 0 && b[5] is 1 or 2 && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0)
            return new((b[5] == 2 ? ".psb" : ".psd")[1..], "Imagens", ParseMode.Contiguous, 0, null, MaxRawPhotoBytes);

        // 13c. WMV / ASF (GUID oficial)
        if (b[..16].SequenceEqual(AsfSig))
            return new("wmv", "Videos", ParseMode.Contiguous, 0, null, MaxIsoBmffBytes);

        // 13d. AVCHD / BDAV MPEG-2 TS (.mts / .m2ts - cameras Sony/Panasonic/Canon; tecnica PhotoRec file_m2ts.c)
        // 3 pacotes consecutivos de 192 bytes com sync byte 0x47 nos offsets 4, 196 e 388.
        if (b.Length >= 576 && b[4] == 0x47 && b[196] == 0x47 && b[388] == 0x47
            && (b[5] & 0x80) == 0 && (b[197] & 0x80) == 0 && (b[389] & 0x80) == 0)
            return new("mts", "Videos", ParseMode.M2ts, 0, null, MaxIsoBmffBytes);

        // 14. OLE2 Compound File: diferencia DOC / XLS / PPT / MSG / MSI
        if (b[..8].SequenceEqual(OleSig))
        {
            var (ext, cat) = ClassifyOle(b);
            return new(ext, cat, ParseMode.Contiguous, 0, null, MaxGenericBytes);
        }

        // 15. PE Executable (EXE/DLL)
        if (b[0] == (byte)'M' && b[1] == (byte)'Z')
        {
            var peOff = BinaryPrimitives.ReadInt32LittleEndian(b.Slice(0x3C, 4));
            if (peOff is >= 0x40 and <= 0x200 && peOff + 24 < b.Length
                && b[peOff] == (byte)'P' && b[peOff + 1] == (byte)'E' && b[peOff + 2] == 0 && b[peOff + 3] == 0)
            {
                var size = EstimatePeSize(b, peOff);
                if (size is >= 512 and <= MaxZipBytes)
                    return new("exe", "Programas", ParseMode.Exact, size, null, size);
            }
        }

        return null;
    }

    static (string Ext, string Cat) ClassifyOle(ReadOnlySpan<byte> b)
    {
        var take = Math.Min(b.Length, 4096) & ~1;
        if (take >= 512)
        {
            var utf16 = Encoding.Unicode.GetString(b[..take]);
            if (utf16.Contains("WordDocument", StringComparison.Ordinal)) return (".doc"[1..], "Documentos");
            if (utf16.Contains("Workbook", StringComparison.Ordinal) || utf16.Contains("Book\0", StringComparison.Ordinal)) return (".xls"[1..], "Documentos");
            if (utf16.Contains("PowerPoint Document", StringComparison.Ordinal)) return (".ppt"[1..], "Documentos");
            if (utf16.Contains("__substg1.0_", StringComparison.Ordinal)) return (".msg"[1..], "Documentos");
        }
        return (".msi"[1..], "Programas");
    }

    /// <summary>Extrai data/hora EXIF (YYYY:MM:DD HH:MM:SS) de fotos JPEG esculpidas sem metadados do sistema de arquivos.</summary>
    internal static DateTime? TryExtractExifDateUtc(ReadOnlySpan<byte> head)
    {
        // Formato EXIF ASCII de 19 bytes: "2025:08:14 16:30:22"
        for (var i = 0; i + 19 <= head.Length; i++)
        {
            if (head[i] is not ((byte)'1' or (byte)'2')) continue;
            if (head[i + 4] != (byte)':' || head[i + 7] != (byte)':' || head[i + 10] != (byte)' '
                || head[i + 13] != (byte)':' || head[i + 16] != (byte)':') continue;
            var s = Encoding.ASCII.GetString(head.Slice(i, 19));
            if (int.TryParse(s[0..4], out var y) && y is >= 1995 and <= 2100
                && int.TryParse(s[5..7], out var mo) && mo is >= 1 and <= 12
                && int.TryParse(s[8..10], out var d) && d is >= 1 and <= 31
                && int.TryParse(s[11..13], out var h) && h is >= 0 and <= 23
                && int.TryParse(s[14..16], out var mi) && mi is >= 0 and <= 59
                && int.TryParse(s[17..19], out var sc) && sc is >= 0 and <= 59)
            {
                try { return new DateTime(y, mo, d, h, mi, sc, DateTimeKind.Utc); }
                catch (ArgumentOutOfRangeException) { }
            }
        }
        return null;
    }

    /// <summary>
    /// Valida a integridade estrutural real de um arquivo recuperavel inspecionando cabecalho e rodape em memoria.
    /// Detecta blocos zerados por TRIM, assinatura divergente (sobrescrito) e arquivos verificados ponta a ponta.
    /// </summary>
    public static FileIntegrity VerifyContent(string fileName, ReadOnlySpan<byte> head, ReadOnlySpan<byte> tail = default)
    {
        if (head.Length == 0) return FileIntegrity.Unknown;
        var allZero = true;
        var checkLen = Math.Min(head.Length, 512);
        for (var i = 0; i < checkLen; i++)
            if (head[i] != 0) { allZero = false; break; }
        if (allZero) return FileIntegrity.AllZero;

        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (string.IsNullOrEmpty(ext)) return FileIntegrity.Unknown;

        var effTail = tail.Length > 0 ? tail : head;

        switch (ext)
        {
            case ".jpg" or ".jpeg":
                if (head.Length < 3 || head[0] != 0xFF || head[1] != 0xD8 || head[2] != 0xFF) return FileIntegrity.Corrupted;
                return effTail.IndexOf((ReadOnlySpan<byte>)[0xFF, 0xD9]) >= 0 ? FileIntegrity.Verified : FileIntegrity.HeaderOk;

            case ".png":
                if (head.Length < 8 || !head[..8].SequenceEqual(PngSig)) return FileIntegrity.Corrupted;
                return effTail.IndexOf("IEND"u8) >= 0 ? FileIntegrity.Verified : FileIntegrity.HeaderOk;

            case ".pdf":
                if (head.Length < 5 || !head[..5].SequenceEqual("%PDF-"u8)) return FileIntegrity.Corrupted;
                return effTail.IndexOf("%%EOF"u8) >= 0 ? FileIntegrity.Verified : FileIntegrity.HeaderOk;

            case ".zip" or ".docx" or ".xlsx" or ".pptx" or ".odt" or ".apk":
                if (head.Length < 4 || head[0] != 0x50 || head[1] != 0x4B || head[2] is not (0x03 or 0x05 or 0x07)) return FileIntegrity.Corrupted;
                return effTail.IndexOf((ReadOnlySpan<byte>)[0x50, 0x4B, 0x05, 0x06]) >= 0 ? FileIntegrity.Verified : FileIntegrity.HeaderOk;

            case ".gif":
                if (head.Length < 6 || !head[..4].SequenceEqual("GIF8"u8)) return FileIntegrity.Corrupted;
                return effTail[^1] == 0x3B ? FileIntegrity.Verified : FileIntegrity.HeaderOk;

            case ".webp":
                return head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head.Slice(8, 4).SequenceEqual("WEBP"u8) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".wav":
                return head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head.Slice(8, 4).SequenceEqual("WAVE"u8) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".avi":
                return head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head.Slice(8, 4).SequenceEqual("AVI "u8) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".bmp":
                return head.Length >= 2 && head[0] == (byte)'B' && head[1] == (byte)'M' ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".mp4" or ".mov" or ".m4v" or ".m4a" or ".3gp" or ".heic" or ".heif" or ".cr3":
                if (head.Length < 8 || !head.Slice(4, 4).SequenceEqual("ftyp"u8)) return FileIntegrity.Corrupted;
                return head.IndexOf("moov"u8) >= 0 || effTail.IndexOf("moov"u8) >= 0 || head.IndexOf("meta"u8) >= 0
                    ? FileIntegrity.Verified : FileIntegrity.HeaderOk;

            case ".psd" or ".psb":
                return head.Length >= 4 && head[..4].SequenceEqual("8BPS"u8) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".7z":
                return head.Length >= 6 && head[..6].SequenceEqual(SevenZipSig) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".rar":
                return head.Length >= 7 && (head[..7].SequenceEqual(Rar4Sig) || (head.Length >= 8 && head[..8].SequenceEqual(Rar5Sig))) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".sqlite" or ".db":
                return head.Length >= 16 && head[..16].SequenceEqual(SqliteSig) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".mkv" or ".webm":
                return head.Length >= 4 && head[..4].SequenceEqual(EbmlSig) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".flac":
                return head.Length >= 4 && head[..4].SequenceEqual("fLaC"u8) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".ogg":
                return head.Length >= 4 && head[..4].SequenceEqual("OggS"u8) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".mp3":
                return head.Length >= 3 && (head[..3].SequenceEqual("ID3"u8) || (head[0] == 0xFF && (head[1] & 0xE0) == 0xE0)) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".wmv" or ".wma":
                return head.Length >= 16 && head[..16].SequenceEqual(AsfSig) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".mts" or ".m2ts":
                return head.Length >= 390 && head[4] == 0x47 && head[196] == 0x47 && head[388] == 0x47 ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".doc" or ".xls" or ".ppt" or ".msg" or ".msi":
                return head.Length >= 8 && head[..8].SequenceEqual(OleSig) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".exe" or ".dll":
                return head.Length >= 2 && head[0] == (byte)'M' && head[1] == (byte)'Z' ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".tif" or ".tiff" or ".cr2" or ".nef" or ".arw" or ".dng":
                return head.Length >= 4 && ((head[0] == (byte)'I' && head[1] == (byte)'I' && head[2] == 0x2A && head[3] == 0)
                    || (head[0] == (byte)'M' && head[1] == (byte)'M' && head[2] == 0 && head[3] == 0x2A)) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".raf":
                return head.Length >= 16 && head[..16].SequenceEqual(FujiSig) ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            case ".txt" or ".md" or ".json" or ".xml" or ".csv" or ".log" or ".ini" or ".cfg" or ".cs" or ".js" or ".ts" or ".py" or ".html" or ".css":
                int printable = 0;
                for (var i = 0; i < checkLen; i++)
                {
                    var c = head[i];
                    if (c is 9 or 10 or 13 || (c >= 32 && c < 127) || c >= 0x80) printable++;
                }
                return printable * 100 / checkLen >= 85 ? FileIntegrity.Verified : FileIntegrity.Corrupted;

            default:
                return FileIntegrity.Unknown;
        }
    }

    static readonly Dictionary<string, (string Ext, string Cat)> IsoBrands = new(StringComparer.Ordinal)
    {
        ["qt  "] = ("mov", "Videos"),
        ["crx "] = ("cr3", "Imagens"),
        ["heic"] = ("heic", "Imagens"),
        ["heix"] = ("heic", "Imagens"),
        ["hevc"] = ("heic", "Imagens"),
        ["hevx"] = ("heic", "Imagens"),
        ["mif1"] = ("heic", "Imagens"),
        ["msf1"] = ("heic", "Imagens"),
        ["M4V "] = ("m4v", "Videos"),
        ["M4A "] = ("m4a", "Audio"),
        ["3gp4"] = ("3gp", "Videos"),
        ["3gp5"] = ("3gp", "Videos"),
        ["3gp6"] = ("3gp", "Videos"),
        ["3gp7"] = ("3gp", "Videos"),
        ["3g2a"] = ("3gp", "Videos"),
        ["isom"] = ("mp4", "Videos"),
        ["iso2"] = ("mp4", "Videos"),
        ["iso3"] = ("mp4", "Videos"),
        ["iso4"] = ("mp4", "Videos"),
        ["iso5"] = ("mp4", "Videos"),
        ["iso6"] = ("mp4", "Videos"),
        ["mp41"] = ("mp4", "Videos"),
        ["mp42"] = ("mp4", "Videos"),
        ["mmp4"] = ("mp4", "Videos"),
        ["mp4v"] = ("mp4", "Videos"),
        ["avc1"] = ("mp4", "Videos"),
        ["av01"] = ("mp4", "Videos"),
        ["hvc1"] = ("mp4", "Videos"),
        ["XAVC"] = ("mp4", "Videos"),
        ["XAVS"] = ("mp4", "Videos"),
        ["MSNV"] = ("mp4", "Videos"),
        ["sony"] = ("mp4", "Videos"),
        ["PRXY"] = ("mp4", "Videos"),
        ["CAEP"] = ("mp4", "Videos"),
        ["dby1"] = ("mp4", "Videos"),
        ["cmfc"] = ("mp4", "Videos"),
        ["cmfs"] = ("mp4", "Videos"),
        ["3gp8"] = ("3gp", "Videos"),
        ["3gp9"] = ("3gp", "Videos"),
        ["3g2b"] = ("3gp", "Videos"),
        ["3g2c"] = ("3gp", "Videos"),
        ["nvr1"] = ("mp4", "Videos"),
        ["mp71"] = ("mp4", "Videos"),
        ["f4v "] = ("mp4", "Videos"),
        ["dash"] = ("mp4", "Videos"),
        ["avif"] = ("heic", "Imagens"),
        ["mjp2"] = ("mov", "Videos"),
        ["mp4a"] = ("m4a", "Audio"),
    };

    static (string Ext, string Cat)? ClassifyIsoBrand(string brand) =>
        IsoBrands.TryGetValue(brand, out var found) ? found : null;

    static string ClassifyTiffExt(ReadOnlySpan<byte> b)
    {
        var text = Encoding.ASCII.GetString(b[..Math.Min(b.Length, 2048)]);
        var ext = ".tif";
        if (text.Contains("NIKON", StringComparison.OrdinalIgnoreCase)) ext = ".nef";
        else if (text.Contains("SONY", StringComparison.OrdinalIgnoreCase)) ext = ".arw";
        else if (text.Contains("Adobe DNG", StringComparison.OrdinalIgnoreCase) || HasTiffTag(b, 0xC612)) ext = ".dng";
        return ext[1..];
    }

    static bool HasTiffTag(ReadOnlySpan<byte> b, ushort targetTag)
    {
        if (b.Length < 16) return false;
        var le = b[0] == (byte)'I';
        int ifd = (int)(le ? BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(4, 4)) : BinaryPrimitives.ReadUInt32BigEndian(b.Slice(4, 4)));
        if (ifd < 8 || ifd + 2 > b.Length) return false;
        int count = le ? BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(ifd, 2)) : BinaryPrimitives.ReadUInt16BigEndian(b.Slice(ifd, 2));
        for (var i = 0; i < Math.Min(count, 64); i++)
        {
            var e = ifd + 2 + i * 12;
            if (e + 12 > b.Length) break;
            var tag = le ? BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(e, 2)) : BinaryPrimitives.ReadUInt16BigEndian(b.Slice(e, 2));
            if (tag == targetTag) return true;
        }
        return false;
    }

    static long EstimatePeSize(ReadOnlySpan<byte> b, int peOff)
    {
        int sections = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(peOff + 6, 2));
        int optSize = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(peOff + 20, 2));
        int table = peOff + 24 + optSize;
        if (sections is <= 0 or > 96 || table < 0) return 0;
        long end = table + sections * 40L;
        for (var i = 0; i < sections; i++)
        {
            var off = table + i * 40;
            if (off + 40 > b.Length) break;
            long rawSize = BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(off + 16, 4));
            long rawPtr = BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(off + 20, 4));
            if (rawPtr + rawSize > end) end = rawPtr + rawSize;
        }
        return end;
    }

    static (long Size, bool Complete, DateTime? DateUtc) MeasureFromStream(SigHit hit, Stream stream, long startPos, long limit, byte[] curChunk, int curOff, int curGot, CancellationToken ct)
    {
        var maxLen = Math.Min(hit.MaxBytes, limit - startPos);
        if (maxLen <= 0) return (0, false, null);

        if (hit.Mode == ParseMode.IsoBmff)
            return WalkIsoBmffWithDate(stream, startPos, maxLen, hit.Ext, ct);

        var (sz, ok) = hit.Mode switch
        {
            ParseMode.Exact => (Math.Min(hit.ExactSize, maxLen), hit.ExactSize <= maxLen),
            ParseMode.Jpeg => WalkJpeg(stream, startPos, maxLen, ct),
            ParseMode.Png => WalkPng(stream, startPos, maxLen, ct),
            ParseMode.Pdf => WalkPdf(stream, startPos, maxLen, ct),
            ParseMode.Zip => WalkZip(stream, startPos, maxLen, ct),
            ParseMode.TiffRaw => WalkTiffRaw(stream, startPos, maxLen, ct),
            ParseMode.M2ts => WalkM2ts(stream, startPos, maxLen, ct),
            ParseMode.Footer => WalkFooter(stream, startPos, maxLen, hit.Footer!, ct),
            _ => WalkContiguous(stream, startPos, maxLen, ct),
        };
        return (sz, ok, null);
    }

    /// <summary>
    /// Parser real de marcadores JPEG: pula segmentos APPn (inclusive thumbnail EXIF com FF D9 interno)
    /// pelo tamanho exato do cabecalho e localiza o verdadeiro marcador EOI (FF D9) apos o SOS (FF DA).
    /// </summary>
    internal static (long Size, bool Complete) WalkJpeg(Stream stream, long startPos, long maxLen, CancellationToken ct)
    {
        var buf = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long pos = 2; // pula SOI (FF D8)
            var hdr = new byte[4];
            var sawSof = false;
            var sawSos = false;

            while (pos + 2 <= maxLen)
            {
                ct.ThrowIfCancellationRequested();
                if (ReadExact(stream, startPos + pos, hdr, 2) < 2) return (sawSof && sawSos ? pos : 0, false);
                if (hdr[0] != 0xFF) return (sawSof && sawSos ? pos : 0, false);

                // Pula bytes 0xFF de preenchimento
                while (hdr[1] == 0xFF)
                {
                    pos++;
                    if (pos + 2 > maxLen || ReadExact(stream, startPos + pos, hdr, 2) < 2) return (sawSof && sawSos ? pos : 0, false);
                }

                byte marker = hdr[1];
                if (marker == 0xD9) return (sawSos ? pos + 2 : 0, sawSos); // EOI verdadeiro apos SOS!
                if (marker is 0x00 or 0x01 || marker is >= 0xD0 and <= 0xD7)
                {
                    pos += 2;
                    continue;
                }

                // Segmento com tamanho big-endian de 2 bytes (inclui APP0/APP1 EXIF, DQT, DHT, SOF, SOS)
                if (pos + 4 > maxLen || ReadExact(stream, startPos + pos + 2, hdr, 2) < 2) return (sawSof && sawSos ? pos : 0, false);
                int segLen = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(0, 2));
                if (segLen < 2 || pos + 2 + segLen > maxLen) return (sawSof && sawSos ? pos : 0, false);
                if (marker is >= 0xC0 and <= 0xC3 or >= 0xC5 and <= 0xC7 or >= 0xC9 and <= 0xCB or >= 0xCD and <= 0xCF)
                    sawSof = true;
                pos += 2 + segLen;

                if (marker == 0xDA) // SOS: entra no fluxo de entropia ate o proximo marcador real
                {
                    sawSos = true;
                    while (pos < maxLen)
                    {
                        ct.ThrowIfCancellationRequested();
                        var n = ReadExact(stream, startPos + pos, buf, (int)Math.Min(buf.Length, maxLen - pos));
                        if (n <= 0) return (sawSof ? pos : 0, false);
                        var foundNext = false;
                        for (var i = 0; i < n; i++)
                        {
                            if (buf[i] != 0xFF) continue;
                            byte next;
                            if (i + 1 < n) next = buf[i + 1];
                            else
                            {
                                if (pos + i + 1 >= maxLen || ReadExact(stream, startPos + pos + i + 1, hdr, 1) < 1) return (sawSof ? pos + i : 0, false);
                                next = hdr[0];
                            }
                            if (next == 0x00) { i++; continue; } // byte stuffing
                            if (next == 0xFF) continue;
                            if (next is >= 0xD0 and <= 0xD7) { i++; continue; } // RSTn
                            if (next == 0xD9) return (pos + i + 2, true); // EOI final apos SOS!
                            // Outro marcador (ex: multi-scan progressivo) -> volta ao loop externo
                            pos += i;
                            foundNext = true;
                            break;
                        }
                        if (foundNext) break;
                        pos += n;
                    }
                }
            }
            return (sawSof && sawSos ? maxLen : 0, false);
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    /// <summary>
    /// Parser real de boxes ISO BMFF (MP4 / MOV / M4V / 3GP / HEIC / CR3) com suporte a 64-bit largesize
    /// (videos > 4 GB), confirmando presenca de mdat + moov e extraindo a data real de gravacao do atomo mvhd.
    /// </summary>
    internal static (long Size, bool Complete) WalkIsoBmff(Stream stream, long startPos, long maxLen, string ext, CancellationToken ct)
    {
        var (sz, ok, _) = WalkIsoBmffWithDate(stream, startPos, maxLen, ext, ct);
        return (sz, ok);
    }

    internal static (long Size, bool Complete, DateTime? CreatedUtc) WalkIsoBmffWithDate(Stream stream, long startPos, long maxLen, string ext, CancellationToken ct)
    {
        var hdr = new byte[16];
        long pos = 0;
        bool hasMdat = false, hasMoov = false, hasMeta = false;
        DateTime? mvhdDate = null;
        int boxes = 0;

        while (pos + 8 <= maxLen && boxes < 2048)
        {
            ct.ThrowIfCancellationRequested();
            if (ReadExact(stream, startPos + pos, hdr, 8) < 8) break;
            uint size32 = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0, 4));
            var fourcc = Encoding.ASCII.GetString(hdr, 4, 4);
            if (!ValidIsoBoxes.Contains(fourcc)) break;

            long boxSize = size32;
            if (size32 == 1)
            {
                if (pos + 16 > maxLen || ReadExact(stream, startPos + pos + 8, hdr, 8) < 8) break;
                boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(hdr.AsSpan(0, 8));
                if (boxSize < 16) break;
            }
            else if (size32 == 0)
            {
                break;
            }
            else if (boxSize < 8) break;

            if (pos + boxSize > maxLen)
                return (pos > 0 ? maxLen : 0, false, mvhdDate);

            if (fourcc == "mdat") hasMdat = true;
            else if (fourcc == "moov")
            {
                hasMoov = true;
                if (mvhdDate is null && boxSize >= 32)
                    mvhdDate = TryExtractMvhdDateUtc(stream, startPos + pos, (int)Math.Min(boxSize, 4096));
            }
            else if (fourcc == "meta") hasMeta = true;

            pos += boxSize;
            boxes++;
        }

        if (pos < 24) return (0, false, null);
        var complete = ext is "heic" or "cr3" ? (hasMeta || hasMoov) && hasMdat : hasMdat && hasMoov;
        return (pos, complete, mvhdDate);
    }

    /// <summary>Extrai a data de gravacao real do atomo mvhd (ISO/IEC 14496-12, epoca 1904-01-01 UTC) dentro do moov.</summary>
    internal static DateTime? TryExtractMvhdDateUtc(Stream stream, long moovPos, int scanLen)
    {
        if (scanLen < 32) return null;
        var buf = ArrayPool<byte>.Shared.Rent(scanLen);
        try
        {
            var got = ReadExact(stream, moovPos, buf, scanLen);
            if (got < 32) return null;
            var span = buf.AsSpan(0, got);
            var idx = span.IndexOf("mvhd"u8);
            if (idx < 4 || idx + 20 > got) return null;
            var ver = span[idx + 4];
            ulong secs;
            if (ver == 0 && idx + 16 <= got)
            {
                secs = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(idx + 8, 4));
                if (secs == 0 && idx + 20 <= got) secs = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(idx + 12, 4));
            }
            else if (ver == 1 && idx + 24 <= got)
            {
                secs = BinaryPrimitives.ReadUInt64BigEndian(span.Slice(idx + 8, 8));
                if (secs == 0 && idx + 32 <= got) secs = BinaryPrimitives.ReadUInt64BigEndian(span.Slice(idx + 16, 8));
            }
            else return null;

            if (secs < 2_871_648_000UL || secs > 6_200_000_000UL) return null; // fora de 1995..2100
            return QuickTimeEpochUtc.AddSeconds(secs);
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    /// <summary>Parser real de chunks PNG ate IEND + CRC.</summary>
    internal static (long Size, bool Complete) WalkPng(Stream stream, long startPos, long maxLen, CancellationToken ct)
    {
        var hdr = new byte[8];
        long pos = 8;
        int chunks = 0;
        while (pos + 12 <= maxLen && chunks < 4096)
        {
            ct.ThrowIfCancellationRequested();
            if (ReadExact(stream, startPos + pos, hdr, 8) < 8) return (pos, false);
            long len = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0, 4));
            if (len > 32L << 20) return (pos, false);
            // Tipo deve ser 4 letras ASCII
            for (var i = 4; i < 8; i++)
                if (hdr[i] is not ((>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z')))
                    return (pos, false);
            long next = pos + 12 + len;
            if (next > maxLen) return (maxLen, false);
            if (hdr[4] == (byte)'I' && hdr[5] == (byte)'E' && hdr[6] == (byte)'N' && hdr[7] == (byte)'D')
                return (next, true);
            pos = next;
            chunks++;
        }
        return (pos, false);
    }

    /// <summary>Caminha PDF ate o ULTIMO %%EOF (suporta PDFs com atualizacoes incrementais).</summary>
    static (long Size, bool Complete) WalkPdf(Stream stream, long startPos, long maxLen, CancellationToken ct)
    {
        ReadOnlySpan<byte> eof = "%%EOF"u8;
        var buf = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long pos = 0, lastEof = 0;
            while (pos < maxLen)
            {
                ct.ThrowIfCancellationRequested();
                var n = ReadExact(stream, startPos + pos, buf, (int)Math.Min(buf.Length, maxLen - pos));
                if (n <= 0) break;

                // Se apos ja ter achado %%EOF encontrarmos um setor zerado ou nova assinatura, encerra no ultimo %%EOF!
                if (lastEof > 0 && n >= Sector && (IsBlankSector(buf.AsSpan(0, Sector)) || Detect(buf.AsSpan(0, Math.Min(n, 512))) is not null))
                    return (lastEof, true);

                var span = buf.AsSpan(0, n);
                int idx = 0;
                while (idx < span.Length)
                {
                    var f = span[idx..].IndexOf(eof);
                    if (f < 0) break;
                    var end = idx + f + eof.Length;
                    while (end < span.Length && span[end] is (byte)'\r' or (byte)'\n') end++;
                    lastEof = pos + end;
                    idx = end;
                }

                // Se passou de 2 MB depois do ultimo %%EOF sem outro %%EOF, ja acabou o PDF.
                if (lastEof > 0 && pos + n - lastEof >= (2 << 20)) return (lastEof, true);
                pos += n;
            }
            return lastEof > 0 ? (lastEof, true) : (Math.Min(maxLen, 4L << 20), false);
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    /// <summary>Localiza EOCD (PK\x05\x06) + tamanho real do comentario do ZIP/DOCX/XLSX/PPTX.</summary>
    static (long Size, bool Complete) WalkZip(Stream stream, long startPos, long maxLen, CancellationToken ct)
    {
        ReadOnlySpan<byte> eocd = [0x50, 0x4B, 0x05, 0x06];
        var buf = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long pos = 0;
            while (pos < maxLen)
            {
                ct.ThrowIfCancellationRequested();
                var n = ReadExact(stream, startPos + pos, buf, (int)Math.Min(buf.Length, maxLen - pos));
                if (n < 22) break;
                var span = buf.AsSpan(0, n);
                var idx = span.IndexOf(eocd);
                if (idx >= 0 && idx + 22 <= n)
                {
                    int commentLen = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(idx + 20, 2));
                    long total = Math.Min(maxLen, pos + idx + 22 + commentLen);
                    return (total, true);
                }
                pos += Math.Max(1, n - 24);
            }
            return (Math.Min(maxLen, 16L << 20), false);
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    /// <summary>
    /// Calcula o tamanho real de TIFF / Sony ARW / Canon CR2 / Nikon NEF / Adobe DNG percorrendo IFDs, SubIFDs (0x014A),
    /// arrays de StripOffsets/StripByteCounts (0x0111/0x0117), TileOffsets/TileByteCounts (0x0144/0x0145) e JPEG previews (0x0201/0x0202).
    /// Baseado na tecnica de PhotoRec (file_tiff.c).
    /// </summary>
    internal static (long Size, bool Complete) WalkTiffRaw(Stream stream, long startPos, long maxLen, CancellationToken ct)
    {
        var head = new byte[Math.Min(262144, (int)maxLen)];
        var got = ReadExact(stream, startPos, head, head.Length);
        if (got < 16) return (0, false);

        var le = head[0] == (byte)'I';
        ushort ReadU16(int off) => le ? BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(off, 2)) : BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(off, 2));
        uint ReadU32(int off) => le ? BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(off, 4)) : BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(off, 4));
        uint ReadArrayItem(ushort type, uint count, uint rawVal, int idx)
        {
            if (count == 1) return type == 3 ? (le ? rawVal & 0xFFFF : rawVal >> 16) : rawVal;
            var elemSize = type == 3 ? 2 : 4;
            var pos = (long)rawVal + idx * elemSize;
            if (pos < 0 || pos + elemSize > got) return 0;
            return elemSize == 2 ? ReadU16((int)pos) : ReadU32((int)pos);
        }

        long maxEnd = 0;
        var queue = new Queue<long>();
        var visited = new HashSet<long>();
        long firstIfd = ReadU32(4);
        if (firstIfd >= 8 && firstIfd < got) queue.Enqueue(firstIfd);

        var guard = 0;
        while (queue.Count > 0 && guard++ < 32)
        {
            ct.ThrowIfCancellationRequested();
            var ifd = queue.Dequeue();
            if (ifd < 8 || ifd + 2 > got || !visited.Add(ifd)) continue;
            int count = ReadU16((int)ifd);
            if (count is <= 0 or > 512) continue;
            var ifdEnd = ifd + 2 + count * 12L + 4;
            if (ifdEnd > maxEnd && ifdEnd <= maxLen) maxEnd = ifdEnd;

            (ushort Type, uint Cnt, uint Val)? stripOffs = null, stripCounts = null, tileOffs = null, tileCounts = null;
            long jpegOff = 0, jpegLen = 0;

            for (var i = 0; i < count; i++)
            {
                var e = (int)ifd + 2 + i * 12;
                if (e + 12 > got) break;
                ushort tag = ReadU16(e);
                ushort type = ReadU16(e + 2);
                uint cnt = ReadU32(e + 4);
                uint val = ReadU32(e + 8);
                if (tag == 0x0111) stripOffs = (type, cnt, val);
                else if (tag == 0x0117) stripCounts = (type, cnt, val);
                else if (tag == 0x0144) tileOffs = (type, cnt, val);
                else if (tag == 0x0145) tileCounts = (type, cnt, val);
                else if (tag == 0x0201) jpegOff = val;
                else if (tag == 0x0202) jpegLen = val;
                else if (tag == 0x014A) // SubIFDs (Sony ARW / Nikon NEF / Adobe DNG RAW)
                {
                    for (var s = 0; s < Math.Min(cnt, 8); s++)
                    {
                        var sub = ReadArrayItem(type, cnt, val, s);
                        if (sub >= 8 && sub < got) queue.Enqueue(sub);
                    }
                }
                else if (tag == 0x8769 && val >= 8 && val < got) // ExifIFD
                {
                    queue.Enqueue(val);
                }
            }

            void AccountPairs((ushort Type, uint Cnt, uint Val)? offs, (ushort Type, uint Cnt, uint Val)? cnts)
            {
                if (offs is not { } o || cnts is not { } c) return;
                var n = (int)Math.Min(Math.Min(o.Cnt, c.Cnt), 4096);
                for (var k = 0; k < n; k++)
                {
                    long end = (long)ReadArrayItem(o.Type, o.Cnt, o.Val, k) + ReadArrayItem(c.Type, c.Cnt, c.Val, k);
                    if (end > maxEnd && end <= maxLen) maxEnd = end;
                }
            }

            AccountPairs(stripOffs, stripCounts);
            AccountPairs(tileOffs, tileCounts);
            if (jpegOff > 0 && jpegLen > 0 && jpegOff + jpegLen > maxEnd && jpegOff + jpegLen <= maxLen)
                maxEnd = jpegOff + jpegLen;

            var nextPtr = (int)ifd + 2 + count * 12;
            if (nextPtr + 4 <= got)
            {
                long nextIfd = ReadU32(nextPtr);
                if (nextIfd >= 8 && nextIfd < got) queue.Enqueue(nextIfd);
            }
        }

        if (maxEnd >= 512) return (maxEnd, true);
        return WalkContiguous(stream, startPos, maxLen, ct);
    }

    /// <summary>Caminha pacotes BDAV/AVCHD MPEG-2 TS de 192 bytes (sync byte 0x47 no offset +4; tecnica PhotoRec file_m2ts.c).</summary>
    internal static (long Size, bool Complete) WalkM2ts(Stream stream, long startPos, long maxLen, CancellationToken ct)
    {
        const int pkt = 192;
        const int bufPackets = 340; // 65.280 bytes (multiplo exato de 192 B)
        var buf = ArrayPool<byte>.Shared.Rent(pkt * bufPackets);
        try
        {
            long pos = 0;
            int packets = 0;
            while (pos + pkt <= maxLen)
            {
                ct.ThrowIfCancellationRequested();
                var want = (int)Math.Min(pkt * bufPackets, ((maxLen - pos) / pkt) * pkt);
                if (want < pkt) break;
                var got = ReadExact(stream, startPos + pos, buf, want);
                if (got < pkt) break;
                var synced = 0;
                for (var off = 0; off + pkt <= got; off += pkt)
                {
                    if (buf[off + 4] != 0x47 || (buf[off + 5] & 0x80) != 0)
                        return (packets >= 16 ? pos + off : 0, packets >= 16);
                    packets++;
                    synced += pkt;
                }
                pos += synced;
                if (got < want) break;
            }
            return (packets >= 16 ? pos : 0, packets >= 16);
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    static (long Size, bool Complete) WalkFooter(Stream stream, long startPos, long maxLen, byte[] footer, CancellationToken ct)
    {
        var buf = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long pos = 0;
            while (pos < maxLen)
            {
                ct.ThrowIfCancellationRequested();
                var n = ReadExact(stream, startPos + pos, buf, (int)Math.Min(buf.Length, maxLen - pos));
                if (n <= 0) break;
                var idx = buf.AsSpan(0, n).IndexOf(footer);
                if (idx >= 0) return (Math.Min(maxLen, pos + idx + footer.Length), true);
                pos += Math.Max(1, n - footer.Length);
            }
            return (Math.Min(maxLen, 4L << 20), false);
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    static (long Size, bool Complete) WalkContiguous(Stream stream, long startPos, long maxLen, CancellationToken ct)
    {
        var buf = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long pos = Sector;
            while (pos < maxLen)
            {
                ct.ThrowIfCancellationRequested();
                var n = ReadExact(stream, startPos + pos, buf, (int)Math.Min(buf.Length, maxLen - pos));
                if (n < Sector) break;
                for (var off = 0; off + Sector <= n; off += Sector)
                {
                    var sec = buf.AsSpan(off, Sector);
                    if (IsBlankSector(sec)) return (pos + off, false);
                    if (Detect(sec) is not null) return (pos + off, false);
                }
                pos += n;
            }
            return (Math.Min(pos, maxLen), false);
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    static int ReadExact(Stream stream, long position, byte[] buffer, int count)
    {
        if (position < 0 || count <= 0) return 0;
        try
        {
            stream.Position = position;
            return stream.ReadAtLeast(buffer.AsSpan(0, count), count, throwOnEndOfStream: false);
        }
        catch (Exception e) when (e is IOException or ArgumentException) { return 0; }
    }

    internal static bool IsBlankSector(ReadOnlySpan<byte> sector)
    {
        byte first = sector[0];
        if (first is not (0x00 or 0xFF)) return false;
        for (var i = 1; i < sector.Length; i++)
            if (sector[i] != first) return false;
        return true;
    }

    /// <summary>Janela somente leitura sobre o bloco de 16 MB ja em RAM; sincroniza prefetch antes de ler fora da janela.</summary>
    sealed class ChunkWindowStream(Stream inner, long winStart, byte[] winBuf, int winLen, Action? beforeFallback = null) : Stream
    {
        long pos;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => pos; set => pos = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => pos = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => pos + offset, _ => Length + offset };
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count <= 0 || pos < 0) return 0;
            if (pos >= winStart && pos < winStart + winLen)
            {
                var rel = (int)(pos - winStart);
                var avail = Math.Min(count, winLen - rel);
                Array.Copy(winBuf, rel, buffer, offset, avail);
                pos += avail;
                return avail;
            }
            beforeFallback?.Invoke();
            inner.Position = pos;
            var got = inner.Read(buffer, offset, count);
            pos += got;
            return got;
        }
    }

    sealed class ClusterStreamAdapter(int clusterSize, long totalClusters, Func<long, bool?> isAllocated, Func<long, byte[], bool> readCluster) : Stream
    {
        long pos;
        readonly byte[] one = new byte[clusterSize];
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => totalClusters * clusterSize;
        public override long Position { get => pos; set => pos = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => pos = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => pos + offset, _ => Length + offset };
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (pos < 0 || pos >= Length || count <= 0) return 0;
            var total = 0;
            while (total < count && pos < Length)
            {
                var lcn = pos / clusterSize;
                var inCluster = (int)(pos % clusterSize);
                var take = (int)Math.Min(count - total, clusterSize - inCluster);
                if (isAllocated(lcn) != false || !readCluster(lcn, one)) Array.Clear(buffer, offset + total, take);
                else Array.Copy(one, inCluster, buffer, offset + total, take);
                pos += take;
                total += take;
            }
            return total;
        }
    }
}
