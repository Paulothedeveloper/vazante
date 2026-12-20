using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace Vazante.Core;

public enum CorruptionKind
{
    Healthy,
    MissingMoov,
    TruncatedContainer,
    MissingFooter,
    BrokenHeader,
    UnrecognizedOrZeroed,
}

public sealed record FileDiagnosis(
    string Path,
    string Format,
    long FileSize,
    CorruptionKind Kind,
    bool Repairable,
    bool NeedsReference,
    string Detail);

public sealed record RepairProgress(
    string FileName,
    string Phase,
    long BytesProcessed,
    long TotalBytes,
    int VideoFramesFound,
    int AudioChunksFound,
    double BytesPerSecond,
    TimeSpan Elapsed,
    TimeSpan? EstimatedRemaining);

public sealed record RepairResult(
    string SourcePath,
    string? OutputPath,
    bool Success,
    string Format,
    int VideoFrames,
    int KeyFrames,
    int AudioChunks,
    double DurationSeconds,
    string Summary,
    string? Error = null);

/// <summary>
/// Motor dedicado e 100% nativo (.NET 8, zero dependencias externas) para diagnostico e reparo
/// nao-destrutivo de arquivos recuperados corrompidos:
/// - Videos MP4 / MOV / M4V / 3GP / Sony XAVC sem atomo moov ou truncados (reconstrucao ISO/IEC 14496-12 com co64 64-bit,
///   suporte a H.264/avc1, H.265/hvc1/hev1, PCM twos/sowt, Sony RTMD KLV, B-frames ctts e resincronizacao em setores danificados).
/// - Fotos JPEG (EOI ausente / lixo inicial), PNG (IEND ausente), audio WAV (cabecalho RIFF/data zerado) e PDF (%%EOF ausente).
/// Nunca altera o arquivo original: sempre grava uma copia nova (*_reparado.ext).
/// </summary>
public static class CorruptedMediaRepairer
{
    const int CopyBufferSize = 4 << 20; // 4 MB sequencial
    const int ScanBufferSize = 8 << 20; // 8 MB para varredura rapida de mdat

    static readonly byte[] PngSig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    static readonly byte[] PngIend = [0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82];
    static readonly byte[] SmpteUl = [0x06, 0x0E, 0x2B, 0x34];

    static readonly HashSet<string> IsoVideoExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mov", ".m4v", ".3gp" };

    /// <summary>Diagnostica um arquivo recuperado sem modificar nada no disco.</summary>
    public static FileDiagnosis Diagnose(string path)
    {
        if (!File.Exists(path))
            return new(path, "", 0, CorruptionKind.UnrecognizedOrZeroed, false, false, "arquivo nao encontrado");

        var fi = new FileInfo(path);
        var ext = fi.Extension.ToLowerInvariant();
        if (fi.Length < 16)
            return new(path, ext, fi.Length, CorruptionKind.UnrecognizedOrZeroed, false, false, "arquivo vazio ou menor que 16 bytes");

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[(int)Math.Min(4096, fs.Length)];
            var got = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            if (IsAllZero(head.AsSpan(0, Math.Min(got, 512))))
                return new(path, ext, fi.Length, CorruptionKind.UnrecognizedOrZeroed, false, false, "cabecalho totalmente zerado (TRIM ou sobrescrito)");

            if (IsoVideoExts.Contains(ext) || (got >= 12 && head.AsSpan(4, 4).SequenceEqual("ftyp"u8)))
                return DiagnoseIsoBmff(path, ext, fs);

            if (ext is ".jpg" or ".jpeg")
                return DiagnoseJpeg(path, fs, head, got);

            if (ext == ".png")
                return DiagnosePng(path, fs, head, got);

            if (ext == ".wav")
                return DiagnoseWav(path, fs, head, got);

            if (ext == ".pdf")
                return DiagnosePdf(path, fs, head, got);

            return new(path, ext, fi.Length, CorruptionKind.UnrecognizedOrZeroed, false, false, "formato nao suportado pelo reparador");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(path, ext, fi.Length, CorruptionKind.UnrecognizedOrZeroed, false, false, Native.Reason(e));
        }
    }

    /// <summary>Varre uma pasta e devolve o diagnostico de todos os arquivos de midia/documentos suportados (corrompidos primeiro).</summary>
    public static IReadOnlyList<FileDiagnosis> ScanFolder(string folder, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder)) return [];
        var list = new List<FileDiagnosis>();
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true };
        foreach (var file in Directory.EnumerateFiles(folder, "*", opts))
        {
            ct.ThrowIfCancellationRequested();
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is not (".mp4" or ".mov" or ".m4v" or ".3gp" or ".jpg" or ".jpeg" or ".png" or ".wav" or ".pdf"))
                continue;
            if (Path.GetFileNameWithoutExtension(file).EndsWith("_limpo", StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(Diagnose(file));
        }
        return list
            .OrderBy(d => d.Kind == CorruptionKind.Healthy ? 1 : 0)
            .ThenByDescending(d => d.FileSize)
            .ToList();
    }

    /// <summary>Procura automaticamente um video saudavel da mesma camera na mesma pasta (ou subpastas irmas) para usar como referencia.</summary>
    public static string? FindBestReferenceVideo(string brokenPath, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(brokenPath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;

        byte[]? targetBrand = ReadFtypBrand(brokenPath);
        int targetRtmdFps = ProbeFirstRtmdFps(brokenPath);
        var candidates = new List<(string Path, int Score, long Size)>();
        var searchRoots = new List<string> { dir };
        // Nunca sobe ate a raiz de um disco (ex.: C:\ ou D:\) para evitar varreduras caras e desnecessarias
        if (Directory.GetParent(dir) is { Parent: not null } parent && Directory.Exists(parent.FullName))
            searchRoots.Add(parent.FullName);

        // Exclui arquivos *_reparado e *_limpo como referencia para evitar copiar indice possivelmente corrompido
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(brokenPath) };
        int inspected = 0;
        foreach (var root in searchRoots)
        {
            var depth = root == dir ? 0 : 2;
            var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = depth > 0, MaxRecursionDepth = depth };
            foreach (var file in Directory.EnumerateFiles(root, "*", opts))
            {
                ct.ThrowIfCancellationRequested();
                if (inspected >= 64) break;
                if (!IsoVideoExts.Contains(Path.GetExtension(file))) continue;
                var stem = Path.GetFileNameWithoutExtension(file);
                if (stem.EndsWith("_reparado", StringComparison.OrdinalIgnoreCase) || stem.EndsWith("_limpo", StringComparison.OrdinalIgnoreCase))
                    continue;
                var full = Path.GetFullPath(file);
                if (!visited.Add(full)) continue;
                inspected++;
                var diag = Diagnose(full);
                if (diag.Kind != CorruptionKind.Healthy) continue;
                var brand = ReadFtypBrand(full);
                int score = targetBrand is not null && brand is not null && targetBrand.AsSpan().SequenceEqual(brand) ? 100 : 10;
                if (Path.GetDirectoryName(full)?.Equals(dir, StringComparison.OrdinalIgnoreCase) == true) score += 20;

                // Prioriza referencia com o MESMO FPS (ex.: 30 vs 60 fps) e com MAIOR numero de PPS no avcC/hvcC
                // (cameras Sony XAVC alocam PPS 0..5 dinamicamente e so gravam no moov os PPS usados naquele clipe!).
                var (candFps, ppsCount) = InspectReferenceCandidate(full);
                if (targetRtmdFps > 0 && candFps > 0 && Math.Abs(candFps - targetRtmdFps) <= 1.5)
                    score += 50;
                score += Math.Min(ppsCount, 16) * 5;
                candidates.Add((full, score, diag.FileSize));
            }
            if (candidates.Any(c => c.Score >= 100)) break;
        }
        return candidates
            .OrderByDescending(c => c.Score)
            .ThenBy(c => Math.Abs(c.Size - (150L << 20))) // prefere referencia completa (mais PPS/parametros) e rapida de ler
            .Select(c => c.Path)
            .FirstOrDefault();
    }

    static int ProbeFirstRtmdFps(string videoPath)
    {
        try
        {
            using var fs = new FileStream(videoPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var (_, mdatStart, mdatHeaderLen, mdatDataEnd) = LocateMdat(fs);
            if (mdatStart < 0 || mdatDataEnd <= mdatStart + mdatHeaderLen) return 0;
            var payloadStart = mdatStart + mdatHeaderLen;
            var probeLen = (int)Math.Min(65536, mdatDataEnd - payloadStart);
            if (probeLen < 32) return 0;
            var buf = new byte[probeLen];
            fs.Position = payloadStart;
            var got = fs.ReadAtLeast(buf, probeLen, throwOnEndOfStream: false);
            for (var i = 0; i + 32 <= got; i++)
            {
                if (buf[i] == 0x00 && buf[i + 1] == 0x1C && buf[i + 2] == 0x01 && buf[i + 3] == 0x00
                    && buf[i + 28] == 0x06 && buf[i + 29] == 0x0E && buf[i + 30] == 0x2B && buf[i + 31] == 0x34)
                {
                    return buf[i + 19];
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return 0;
    }

    static (double Fps, int PpsCount) InspectReferenceCandidate(string videoPath)
    {
        try
        {
            var meta = ParseReferenceMovie(videoPath);
            if (meta?.Video is not { } vid) return (0, 0);
            double fps = vid.SampleDelta > 0 ? (double)vid.Timescale / vid.SampleDelta : 0;
            int pps = CountAvccPps(vid.StsdBox);
            return (fps, pps);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (0, 0); }
    }

    static int CountAvccPps(byte[] stsd)
    {
        var idx = stsd.AsSpan().IndexOf("avcC"u8);
        if (idx >= 4 && idx + 10 < stsd.Length)
        {
            int p = idx + 4; // inicio do payload avcC (configurationVersion)
            if (p + 6 >= stsd.Length) return 0;
            int numSps = stsd[p + 5] & 0x1F;
            p += 6;
            for (var i = 0; i < numSps; i++)
            {
                if (p + 2 > stsd.Length) return 0;
                int spsLen = BinaryPrimitives.ReadUInt16BigEndian(stsd.AsSpan(p, 2));
                p += 2 + spsLen;
                if (p > stsd.Length) return 0;
            }
            return p < stsd.Length ? stsd[p] : 0; // numOfPictureParameterSets
        }
        // HEVC (hvcC): conta NALUs PPS (type 34) declarados na tabela numOfArrays
        idx = stsd.AsSpan().IndexOf("hvcC"u8);
        if (idx >= 4 && idx + 27 < stsd.Length)
        {
            int p = idx + 4;
            int numArrays = stsd[p + 22];
            p += 23;
            int pps = 0;
            for (var a = 0; a < numArrays && p + 3 <= stsd.Length; a++)
            {
                int nalType = stsd[p] & 0x3F;
                int numNalus = BinaryPrimitives.ReadUInt16BigEndian(stsd.AsSpan(p + 1, 2));
                p += 3;
                if (nalType == 34) pps += numNalus;
                for (var n = 0; n < numNalus && p + 2 <= stsd.Length; n++)
                {
                    int nLen = BinaryPrimitives.ReadUInt16BigEndian(stsd.AsSpan(p, 2));
                    p += 2 + nLen;
                }
            }
            return pps;
        }
        return 0;
    }

    /// <summary>Executa o reparo nao-destrutivo de um arquivo corrompido gravando *_reparado.ext na pasta de saida.</summary>
    public static Task<RepairResult> RepairFileAsync(
        string brokenPath,
        string? referencePath = null,
        string? outputDirectory = null,
        IProgress<RepairProgress>? progress = null,
        CancellationToken ct = default,
        bool forceRebuild = false) => Task.Run(() =>
    {
        var diag = Diagnose(brokenPath);
        if (!forceRebuild && diag.Kind == CorruptionKind.Healthy)
            return new RepairResult(brokenPath, null, false, diag.Format, 0, 0, 0, 0, "arquivo ja esta integro", "ja integro");
        if (!diag.Repairable && !(forceRebuild && diag.Format == "MP4/MOV" && diag.Kind == CorruptionKind.Healthy))
            return new RepairResult(brokenPath, null, false, diag.Format, 0, 0, 0, 0, diag.Detail, diag.Detail);

        var outDir = string.IsNullOrWhiteSpace(outputDirectory)
            ? (Path.GetDirectoryName(brokenPath) ?? Environment.CurrentDirectory)
            : outputDirectory;
        Directory.CreateDirectory(outDir);
        var stem = Path.GetFileNameWithoutExtension(brokenPath);
        var ext = Path.GetExtension(brokenPath);
        var suffix = stem.EndsWith("_reparado", StringComparison.OrdinalIgnoreCase) ? "_limpo" : "_reparado";
        var outPath = PathUtil.Unique(Path.Combine(outDir, stem + suffix + ext));

        try
        {
            ct.ThrowIfCancellationRequested();
            if (IsoVideoExts.Contains(ext) || diag.Format == "MP4/MOV")
            {
                var refPath = string.IsNullOrWhiteSpace(referencePath) ? FindBestReferenceVideo(brokenPath, ct) : referencePath;
                return RepairIsoBmffVideo(brokenPath, refPath, outPath, progress, ct);
            }
            if (ext is ".jpg" or ".jpeg") return RepairJpeg(brokenPath, outPath);
            if (ext == ".png") return RepairPng(brokenPath, outPath);
            if (ext == ".wav") return RepairWav(brokenPath, outPath);
            if (ext == ".pdf") return RepairPdf(brokenPath, outPath);
            return new RepairResult(brokenPath, null, false, diag.Format, 0, 0, 0, 0, "formato nao suportado", "nao suportado");
        }
        catch (OperationCanceledException)
        {
            TryDeleteQuiet(outPath);
            return new RepairResult(brokenPath, null, false, diag.Format, 0, 0, 0, 0, "reparo cancelado", "cancelado");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            TryDeleteQuiet(outPath);
            return new RepairResult(brokenPath, null, false, diag.Format, 0, 0, 0, 0, e.Message, e.Message);
        }
    });

    static FileDiagnosis DiagnoseIsoBmff(string path, string ext, FileStream fs)
    {
        long pos = 0;
        bool hasFtyp = false, hasMdat = false, hasMoov = false, truncatedMdat = false;
        long mdatPayloadBytes = 0;
        var hdr = new byte[16];
        var boxes = 0;

        while (pos + 8 <= fs.Length && boxes < 256)
        {
            fs.Position = pos;
            if (fs.ReadAtLeast(hdr.AsSpan(0, 8), 8, throwOnEndOfStream: false) < 8) break;
            uint sz32 = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0, 4));
            var cc = Encoding.ASCII.GetString(hdr, 4, 4);
            long boxSize = sz32;
            int headerLen = 8;
            if (sz32 == 1)
            {
                if (pos + 16 > fs.Length || fs.ReadAtLeast(hdr.AsSpan(8, 8), 8, throwOnEndOfStream: false) < 8) break;
                boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(hdr.AsSpan(8, 8));
                headerLen = 16;
            }
            else if (sz32 == 0)
            {
                boxSize = fs.Length - pos;
            }

            if (cc == "ftyp") hasFtyp = true;
            else if (cc == "mdat")
            {
                hasMdat = true;
                if (boxSize <= headerLen || pos + boxSize > fs.Length)
                {
                    truncatedMdat = true;
                    mdatPayloadBytes = Math.Max(0, fs.Length - (pos + headerLen));
                    break;
                }
                mdatPayloadBytes = boxSize - headerLen;
            }
            else if (cc == "moov")
            {
                hasMoov = pos + boxSize <= fs.Length && boxSize >= 32;
            }

            if (boxSize < 8 || pos + boxSize > fs.Length) break;
            pos += boxSize;
            boxes++;
        }

        if (hasFtyp && hasMdat && hasMoov)
            return new(path, "MP4/MOV", fs.Length, CorruptionKind.Healthy, false, false, "estrutura MP4/MOV integra (ftyp + mdat + moov)");
        if (hasMdat && !hasMoov && mdatPayloadBytes >= 1024)
        {
            var kind = truncatedMdat ? CorruptionKind.TruncatedContainer : CorruptionKind.MissingMoov;
            var msg = truncatedMdat
                ? "video truncado sem indice moov (dados de midia presentes no mdat)"
                : "indice moov ausente (dados de midia presentes no mdat)";
            return new(path, "MP4/MOV", fs.Length, kind, true, true, msg);
        }
        return new(path, "MP4/MOV", fs.Length, CorruptionKind.UnrecognizedOrZeroed, false, false, "sem box mdat recuperavel");
    }

    static FileDiagnosis DiagnoseJpeg(string path, FileStream fs, byte[] head, int got)
    {
        var soi = head.AsSpan(0, got).IndexOf((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);
        if (soi < 0) return new(path, "JPEG", fs.Length, CorruptionKind.UnrecognizedOrZeroed, false, false, "sem cabecalho JPEG (FF D8 FF)");
        var tailLen = (int)Math.Min(4096, fs.Length);
        var tail = new byte[tailLen];
        fs.Position = fs.Length - tailLen;
        fs.ReadAtLeast(tail, tailLen, throwOnEndOfStream: false);
        var hasEoi = tail.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xD9]) >= 0;
        if (soi == 0 && hasEoi) return new(path, "JPEG", fs.Length, CorruptionKind.Healthy, false, false, "JPEG integro (SOI + EOI)");
        return new(path, "JPEG", fs.Length, soi > 0 ? CorruptionKind.BrokenHeader : CorruptionKind.MissingFooter, true, false,
            soi > 0 ? "lixo antes do cabecalho JPEG" : "JPEG sem marcador final EOI (FF D9)");
    }

    static FileDiagnosis DiagnosePng(string path, FileStream fs, byte[] head, int got)
    {
        if (got < 8 || !head.AsSpan(0, 8).SequenceEqual(PngSig))
            return new(path, "PNG", fs.Length, CorruptionKind.UnrecognizedOrZeroed, false, false, "sem assinatura PNG");
        var tailLen = (int)Math.Min(4096, fs.Length);
        var tail = new byte[tailLen];
        fs.Position = fs.Length - tailLen;
        fs.ReadAtLeast(tail, tailLen, throwOnEndOfStream: false);
        if (tail.AsSpan().IndexOf("IEND"u8) >= 0)
            return new(path, "PNG", fs.Length, CorruptionKind.Healthy, false, false, "PNG integro (assinatura + IEND)");
        return new(path, "PNG", fs.Length, CorruptionKind.MissingFooter, true, false, "PNG truncado sem chunk final IEND");
    }

    static FileDiagnosis DiagnoseWav(string path, FileStream fs, byte[] head, int got)
    {
        if (got < 44 || !head.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !head.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            return new(path, "WAV", fs.Length, CorruptionKind.UnrecognizedOrZeroed, false, false, "sem cabecalho RIFF/WAVE");
        uint riffSz = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4, 4));
        if (riffSz + 8 == fs.Length)
            return new(path, "WAV", fs.Length, CorruptionKind.Healthy, false, false, "WAV integro");
        return new(path, "WAV", fs.Length, CorruptionKind.BrokenHeader, true, false, "tamanhos RIFF/data incorretos no cabecalho WAV");
    }

    static FileDiagnosis DiagnosePdf(string path, FileStream fs, byte[] head, int got)
    {
        if (got < 5 || !head.AsSpan(0, 5).SequenceEqual("%PDF-"u8))
            return new(path, "PDF", fs.Length, CorruptionKind.UnrecognizedOrZeroed, false, false, "sem cabecalho %PDF-");
        var tailLen = (int)Math.Min(4096, fs.Length);
        var tail = new byte[tailLen];
        fs.Position = fs.Length - tailLen;
        fs.ReadAtLeast(tail, tailLen, throwOnEndOfStream: false);
        if (tail.AsSpan().IndexOf("%%EOF"u8) >= 0)
            return new(path, "PDF", fs.Length, CorruptionKind.Healthy, false, false, "PDF integro");
        return new(path, "PDF", fs.Length, CorruptionKind.MissingFooter, true, false, "PDF sem rodape %%EOF");
    }

    static byte[]? ReadFtypBrand(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var b = new byte[16];
            if (fs.ReadAtLeast(b, 16, throwOnEndOfStream: false) < 12) return null;
            if (!b.AsSpan(4, 4).SequenceEqual("ftyp"u8)) return null;
            return b[8..12];
        }
        catch (Exception) { return null; }
    }

    // ==================== REPARO DE VIDEO ISO BMFF (MP4 / MOV / SONY XAVC) ====================

    sealed record RefVideoInfo(
        uint MovieTimescale,
        byte[] MvhdTemplate,
        RefTrack? Video,
        RefTrack? Audio,
        int RtmdPacketSize);

    sealed record RefTrack(
        string Handler,
        string Codec,
        uint Timescale,
        uint SampleDelta,
        int FixedSampleSize,
        int NalLengthSize,
        bool IsHevc,
        int SamplesPerChunk,
        byte[] TkhdTemplate,
        byte[]? EdtsTemplate,
        byte[] MdhdTemplate,
        byte[] HdlrBox,
        byte[] MediaHeaderBox, // vmhd ou smhd
        byte[] DinfBox,
        byte[] StsdBox,
        (uint Count, int Offset)[]? CttsPattern,
        byte CttsVersion = 0);

    readonly record struct VideoFrame(long Offset, int Size, bool IsKeyframe);
    readonly record struct AudioChunk(long Offset, int SampleCount);

    static RepairResult RepairIsoBmffVideo(
        string brokenPath,
        string? referencePath,
        string outPath,
        IProgress<RepairProgress>? progress,
        CancellationToken ct)
    {
        var fileName = Path.GetFileName(brokenPath);
        var sw = Stopwatch.StartNew();

        RefVideoInfo? refInfo = null;
        if (!string.IsNullOrWhiteSpace(referencePath) && File.Exists(referencePath))
            refInfo = ParseReferenceMovie(referencePath);

        using var broken = new FileStream(brokenPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        var totalLen = broken.Length;

        // 1. Localiza ftyp/prefixo e mdat no arquivo corrompido.
        var (prefixEnd, mdatStart, mdatHeaderLen, mdatDataEnd) = LocateMdat(broken);
        if (mdatStart < 0 || mdatDataEnd <= mdatStart + mdatHeaderLen)
            return new(brokenPath, null, false, "MP4/MOV", 0, 0, 0, 0, "box mdat nao encontrado no arquivo", "sem mdat");

        if (refInfo?.Video is null)
            return new(brokenPath, null, false, "MP4/MOV", 0, 0, 0, 0,
                "selecione um video saudavel da mesma camera como referencia para reconstruir o indice moov",
                "referencia necessaria");

        var vidRef = refInfo.Video;
        var audRef = refInfo.Audio;
        var mdatPayloadStart = mdatStart + mdatHeaderLen;

        progress?.Report(new(fileName, "Analisando quadros de video e audio", 0, totalLen, 0, 0, 0, TimeSpan.Zero, null));

        // 2. Varre o mdat sequencialmente reconstruindo cada quadro H.264/HEVC e cada bloco de audio PCM.
        var (frames, audioChunks) = ScanMdatMedia(
            broken, mdatPayloadStart, mdatDataEnd, vidRef, audRef, refInfo.RtmdPacketSize,
            fileName, totalLen, sw, progress, ct);

        if (frames.Count == 0)
            return new(brokenPath, null, false, "MP4/MOV", 0, 0, 0, 0,
                "nenhum quadro H.264/HEVC valido encontrado no mdat (arquivo pode estar criptografado ou sobrescrito)",
                "sem quadros validos");

        // 3. Coleta prefixo sem eventual box moov antigo (critico em MP4 faststart ftyp+moov+mdat no forceRebuild!).
        var prefixRanges = CollectPrefixRangesWithoutMoov(broken, prefixEnd);
        long prefixBytes = 0;
        foreach (var (_, len) in prefixRanges) prefixBytes += len;
        var outMdatHeaderLen = 16; // sempre 64-bit largesize para suportar ate 64 GB sem limite de 4 GB
        var outMdatPayloadStart = prefixBytes + outMdatHeaderLen;
        var deltaOffset = outMdatPayloadStart - mdatPayloadStart;
        var mdatPayloadLen = mdatDataEnd - mdatPayloadStart;

        var adjustedFrames = new List<VideoFrame>(frames.Count);
        var keyCount = 0;
        foreach (var f in frames)
        {
            if (f.IsKeyframe) keyCount++;
            adjustedFrames.Add(new(f.Offset + deltaOffset, f.Size, f.IsKeyframe));
        }
        var adjustedAudio = new List<AudioChunk>(audioChunks.Count);
        foreach (var a in audioChunks)
            adjustedAudio.Add(new(a.Offset + deltaOffset, a.SampleCount));

        // 4. Reconstroi atomo moov completo conforme ISO/IEC 14496-12 usando co64 (64-bit).
        var moovBytes = BuildMoov(refInfo, adjustedFrames, adjustedAudio);
        var durationSec = vidRef.Timescale > 0 ? (double)adjustedFrames.Count * vidRef.SampleDelta / vidRef.Timescale : 0;

        // 5. Copia prefixo (sem moov antigo) + mdat (4 MB streaming, zero re-encode!) + anexa moov reconstruido no final.
        long copiedBytes = 0;
        long totalWrite = prefixBytes + outMdatHeaderLen + mdatPayloadLen + moovBytes.Length;
        long lastProgMs = -1000;

        var copyBuf = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            using var output = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
            // Prefixo (ftyp + uuid/free originais, excluindo qualquer moov antigo de faststart)
            foreach (var (rStart, rLen) in prefixRanges)
            {
                broken.Position = rStart;
                long rem = rLen;
                while (rem > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    var want = (int)Math.Min(CopyBufferSize, rem);
                    var n = broken.ReadAtLeast(copyBuf.AsSpan(0, want), want, throwOnEndOfStream: false);
                    if (n <= 0) break;
                    output.Write(copyBuf, 0, n);
                    rem -= n;
                    copiedBytes += n;
                }
            }

            // Cabecalho mdat 64-bit com tamanho exato
            var mdatHdr = new byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(mdatHdr.AsSpan(0, 4), 1);
            "mdat"u8.CopyTo(mdatHdr.AsSpan(4, 4));
            BinaryPrimitives.WriteUInt64BigEndian(mdatHdr.AsSpan(8, 8), (ulong)(outMdatHeaderLen + mdatPayloadLen));
            output.Write(mdatHdr, 0, 16);
            copiedBytes += 16;

            // Payload mdat
            broken.Position = mdatPayloadStart;
            long remPayload = mdatPayloadLen;
            while (remPayload > 0)
            {
                ct.ThrowIfCancellationRequested();
                var want = (int)Math.Min(CopyBufferSize, remPayload);
                var n = broken.ReadAtLeast(copyBuf.AsSpan(0, want), want, throwOnEndOfStream: false);
                if (n <= 0) break;
                output.Write(copyBuf, 0, n);
                remPayload -= n;
                copiedBytes += n;

                var nowMs = sw.ElapsedMilliseconds;
                if (progress is not null && nowMs - lastProgMs >= 100)
                {
                    lastProgMs = nowMs;
                    var elapsed = sw.Elapsed;
                    var bps = elapsed.TotalSeconds > 0.05 ? copiedBytes / elapsed.TotalSeconds : 0;
                    var eta = bps > 1024 && totalWrite > copiedBytes
                        ? TimeSpan.FromSeconds(Math.Min(86400, (totalWrite - copiedBytes) / bps))
                        : (TimeSpan?)null;
                    progress.Report(new(fileName, "Gravando video reparado", copiedBytes, totalWrite,
                        adjustedFrames.Count, adjustedAudio.Count, bps, elapsed, eta));
                }
            }

            // Anexa moov reconstruido
            output.Write(moovBytes, 0, moovBytes.Length);
            copiedBytes += moovBytes.Length;
            output.Flush();
        }
        finally { ArrayPool<byte>.Shared.Return(copyBuf); }

        progress?.Report(new(fileName, "Concluido", totalWrite, totalWrite, adjustedFrames.Count, adjustedAudio.Count,
            sw.Elapsed.TotalSeconds > 0.05 ? totalWrite / sw.Elapsed.TotalSeconds : 0, sw.Elapsed, TimeSpan.Zero));

        var durText = TimeSpan.FromSeconds(durationSec).ToString(durationSec >= 3600 ? @"hh\:mm\:ss" : @"mm\:ss");
        bool isPcmRef = audRef is not null && audRef.Codec is "twos" or "sowt" or "lpcm" or "in24" or "in32" && audRef.FixedSampleSize > 0;
        var audioNote = adjustedAudio.Count > 0
            ? $"{adjustedAudio.Count:N0} blocos de audio"
            : audRef is not null && !isPcmRef
                ? $"sem faixa {audRef.Codec} (somente video)"
                : "sem audio recuperavel (somente video)";
        var summary = $"Video reparado: {adjustedFrames.Count:N0} quadros ({keyCount:N0} keyframes), {audioNote}, duracao {durText}";
        return new(brokenPath, outPath, true, "MP4/MOV", adjustedFrames.Count, keyCount, adjustedAudio.Count, durationSec, summary);
    }

    static List<(long Offset, long Length)> CollectPrefixRangesWithoutMoov(FileStream fs, long prefixEnd)
    {
        var ranges = new List<(long Offset, long Length)>();
        if (prefixEnd <= 0) return ranges;
        long pos = 0;
        var hdr = new byte[16];
        var boxes = 0;
        while (pos + 8 <= prefixEnd && boxes < 128)
        {
            fs.Position = pos;
            if (fs.ReadAtLeast(hdr.AsSpan(0, 8), 8, throwOnEndOfStream: false) < 8) break;
            uint sz32 = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0, 4));
            var cc = Encoding.ASCII.GetString(hdr, 4, 4);
            long boxSize = sz32;
            if (sz32 == 1)
            {
                if (pos + 16 > prefixEnd || fs.ReadAtLeast(hdr.AsSpan(8, 8), 8, throwOnEndOfStream: false) < 8) break;
                boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(hdr.AsSpan(8, 8));
            }
            else if (sz32 == 0)
            {
                boxSize = prefixEnd - pos;
            }
            if (boxSize < 8 || pos + boxSize > prefixEnd) break;
            if (cc != "moov") ranges.Add((pos, boxSize));
            pos += boxSize;
            boxes++;
        }
        if (ranges.Count == 0 && prefixEnd > 0 && pos == 0)
            ranges.Add((0, prefixEnd));
        return ranges;
    }

    static (long PrefixEnd, long MdatStart, int MdatHeaderLen, long MdatDataEnd) LocateMdat(FileStream fs)
    {
        long pos = 0;
        var hdr = new byte[16];
        var boxes = 0;
        while (pos + 8 <= fs.Length && boxes < 128)
        {
            fs.Position = pos;
            if (fs.ReadAtLeast(hdr.AsSpan(0, 8), 8, throwOnEndOfStream: false) < 8) break;
            uint sz32 = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0, 4));
            var cc = Encoding.ASCII.GetString(hdr, 4, 4);
            long boxSize = sz32;
            int headerLen = 8;
            if (sz32 == 1)
            {
                if (pos + 16 > fs.Length || fs.ReadAtLeast(hdr.AsSpan(8, 8), 8, throwOnEndOfStream: false) < 8) break;
                boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(hdr.AsSpan(8, 8));
                headerLen = 16;
            }
            else if (sz32 == 0)
            {
                boxSize = fs.Length - pos;
            }
            if (cc == "mdat")
            {
                var end = boxSize > headerLen && pos + boxSize <= fs.Length ? pos + boxSize : fs.Length;
                return (pos, pos, headerLen, end);
            }
            if (boxSize < 8 || pos + boxSize > fs.Length) break;
            pos += boxSize;
            boxes++;
        }
        return (0, -1, 0, 0);
    }

    static (List<VideoFrame> Frames, List<AudioChunk> Audio) ScanMdatMedia(
        FileStream fs,
        long mdatStart,
        long mdatEnd,
        RefTrack vidRef,
        RefTrack? audRef,
        int rtmdSize,
        string fileName,
        long totalFileBytes,
        Stopwatch sw,
        IProgress<RepairProgress>? progress,
        CancellationToken ct)
    {
        var frames = new List<VideoFrame>(4096);
        var audio = new List<AudioChunk>(512);
        var buf = ArrayPool<byte>.Shared.Rent(ScanBufferSize);
        long bufStart = -1;
        int bufLen = 0;
        long lastProgMs = -1000;

        bool EnsureWindow(long offset, int minBytes)
        {
            if (offset < mdatStart || offset >= mdatEnd) return false;
            if (bufStart >= 0 && offset >= bufStart && offset + minBytes <= bufStart + bufLen)
                return true;
            var toRead = (int)Math.Min(ScanBufferSize, mdatEnd - offset);
            if (toRead < minBytes) return false;
            fs.Position = offset;
            bufLen = fs.ReadAtLeast(buf.AsSpan(0, toRead), toRead, throwOnEndOfStream: false);
            bufStart = offset;
            return bufLen >= minBytes;
        }

        uint ReadU32BE(long offset)
        {
            if (!EnsureWindow(offset, 4)) return 0;
            return BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan((int)(offset - bufStart), 4));
        }

        byte ReadByte(long offset)
        {
            if (!EnsureWindow(offset, 1)) return 0;
            return buf[(int)(offset - bufStart)];
        }

        bool isPcmAudio = audRef is not null && audRef.Codec is "twos" or "sowt" or "lpcm" or "in24" or "in32" && audRef.FixedSampleSize > 0;
        int pcmSampleBytes = audRef?.FixedSampleSize ?? 4;
        long expectedAudioChunkBytes = isPcmAudio && audRef!.SamplesPerChunk > 0
            ? (long)audRef.SamplesPerChunk * pcmSampleBytes
            : 0;
        // FPS nominal em RTMD Sony (offset +19: ex. 30=0x1E, 60=0x3C, 24=0x18, 25=0x19) para rejeitar clusters estranhos de outro clipe!
        int expectedRtmdFps = vidRef.SampleDelta > 0 ? (int)Math.Round((double)vidRef.Timescale / vidRef.SampleDelta) : 0;

        bool IsRtmdAt(long offset, out int fpsByte)
        {
            fpsByte = 0;
            if (rtmdSize <= 0 || offset + rtmdSize > mdatEnd) return false;
            if (!EnsureWindow(offset, 48)) return false;
            var rel = (int)(offset - bufStart);
            if (buf[rel] != 0x00 || buf[rel + 1] != 0x1C || buf[rel + 2] != 0x01 || buf[rel + 3] != 0x00
                || !buf.AsSpan(rel + 28, 4).SequenceEqual(SmpteUl))
                return false;
            fpsByte = buf[rel + 19];
            return true;
        }

        bool IsRtmdAtSimple(long offset) => IsRtmdAt(offset, out _);

        bool IsMatchingRtmdAt(long offset) =>
            IsRtmdAt(offset, out var fps) && (expectedRtmdFps == 0 || fps == 0 || Math.Abs(fps - expectedRtmdFps) <= 1);

        bool IsValidNaluAt(long offset, out int nalLen, out int nalType, out byte hdr0)
        {
            nalLen = 0;
            nalType = -1;
            hdr0 = 0;
            if (offset + 5 > mdatEnd) return false;
            uint len = ReadU32BE(offset);
            // Nenhum slice NALU individual H.264/HEVC tem > 6 MB (evita confundir 4 bytes de audio PCM com NALU de 15 MB!).
            if (len < 1 || len > 6_000_000 || offset + 4L + len > mdatEnd) return false;
            hdr0 = ReadByte(offset + 4);
            if ((hdr0 & 0x80) != 0) return false; // forbidden_zero_bit deve ser 0 tanto em H.264 quanto em HEVC
            if (vidRef.IsHevc)
            {
                if (offset + 6 > mdatEnd) return false;
                byte hdr1 = ReadByte(offset + 5);
                if ((hdr1 & 0x07) == 0) return false; // nuh_temporal_id_plus1 nunca pode ser 0 em HEVC!
                nalType = (hdr0 >> 1) & 0x3F;
                if (nalType > 40) return false;
            }
            else
            {
                nalType = hdr0 & 0x1F;
                if (nalType is 0 or > 12) return false;
                if (nalType == 9 && len > 4) return false; // AUD H.264 tem 2 bytes
                if (nalType is 7 or 8 && len > 1024) return false; // SPS/PPS compactos
            }
            nalLen = (int)len;
            return true;
        }

        bool IsExplicitAudAt(long offset)
        {
            if (!IsValidNaluAt(offset, out var len1, out var t1, out _)) return false;
            if (!vidRef.IsHevc)
            {
                // H.264 AUD: 00 00 00 02 09 <primary_pic_type(3b)|10000b> -> byte[5] sempre tem (b & 0x1F) == 0x10!
                if (t1 != 9 || len1 != 2 || offset + 6 > mdatEnd) return false;
                if ((ReadByte(offset + 5) & 0x1F) != 0x10) return false;
                return IsValidNaluAt(offset + 6, out _, out _, out _);
            }
            if (t1 != 35 || len1 != 3 || offset + 7 > mdatEnd) return false;
            if ((ReadByte(offset + 6) & 0x1F) != 0x10) return false;
            return IsValidNaluAt(offset + 7, out _, out _, out _);
        }

        bool IsExactAudioBoundaryAt(long offset) =>
            expectedAudioChunkBytes > 0
            && offset + expectedAudioChunkBytes <= mdatEnd
            && (offset + expectedAudioChunkBytes == mdatEnd
                || IsRtmdAtSimple(offset + expectedAudioChunkBytes)
                || IsExplicitAudAt(offset + expectedAudioChunkBytes));

        var (pcmBigEndian, pcmMsbOffset) = DetectPcmLayout(audRef);

        // Valida forma de onda PCM (16/24/32-bit BE ou LE, lendo sempre os 2 bytes mais significativos do canal 0):
        // Audio real tem correlacao entre amostras vizinhas (delta medio ~50..6.000); bitstream H.264 comprimido tem delta ~21.800 (ruido branco)!
        bool LooksLikePcmAudio(long offset, int byteLen)
        {
            if (pcmSampleBytes < 2 || byteLen < pcmSampleBytes * 64) return true;
            var probeLen = Math.Min(byteLen, 16384);
            if (!EnsureWindow(offset, probeLen)) return false;
            var rel = (int)(offset - bufStart);
            int stride = pcmSampleBytes;
            int count = (probeLen - pcmMsbOffset - 2) / stride + 1;
            if (count < 32) return false;

            long sumDelta = 0;
            short prev = pcmBigEndian
                ? BinaryPrimitives.ReadInt16BigEndian(buf.AsSpan(rel + pcmMsbOffset, 2))
                : BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(rel + pcmMsbOffset, 2));
            for (var i = 1; i < count; i++)
            {
                var cur = pcmBigEndian
                    ? BinaryPrimitives.ReadInt16BigEndian(buf.AsSpan(rel + i * stride + pcmMsbOffset, 2))
                    : BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(rel + i * stride + pcmMsbOffset, 2));
                sumDelta += Math.Abs(cur - prev);
                prev = cur;
            }
            double avgDelta = (double)sumDelta / (count - 1);
            return avgDelta < 11_000.0;
        }

        int consecutiveAudFrames = 0;
        bool usesAud = false;

        bool IsFrameStartAt(long offset, bool allowSmall = false)
        {
            if (IsExplicitAudAt(offset)) return true;
            if (usesAud) return false; // Quando o fluxo usa AUD explicito continuo (ex.: Sony XAVC), TODO quadro inicia em AUD.
            if (!IsValidNaluAt(offset, out var len1, out var t1, out _)) return false;
            int minVclLen = allowSmall ? 4 : 64;
            if (!vidRef.IsHevc && t1 is 6 or 7 or 8)
                return IsValidNaluAt(offset + 4L + len1, out _, out _, out _);
            if (!vidRef.IsHevc && t1 is 1 or 5 && len1 >= minVclLen)
            {
                if (allowSmall)
                    return offset + 5 < mdatEnd && (ReadByte(offset + 5) & 0x80) != 0; // first_mb_in_slice == 0 (valido mesmo antes de chunk AAC/metadado!)
                var next = offset + 4L + len1;
                return next == mdatEnd || IsRtmdAtSimple(next) || IsExactAudioBoundaryAt(next) || IsValidNaluAt(next, out _, out _, out _);
            }
            if (vidRef.IsHevc && t1 is 32 or 33 or 34 or 39)
                return IsValidNaluAt(offset + 4L + len1, out _, out _, out _);
            if (vidRef.IsHevc && t1 is <= 21 && len1 >= minVclLen)
            {
                if (allowSmall)
                    return offset + 6 < mdatEnd && (ReadByte(offset + 6) & 0x80) != 0; // first_slice_segment_in_pic_flag == 1
                var next = offset + 4L + len1;
                return next == mdatEnd || IsRtmdAtSimple(next) || IsExactAudioBoundaryAt(next) || IsValidNaluAt(next, out _, out _, out _);
            }
            return false;
        }

        // Le um quadro completo (1 Access Unit: opcional AUD + SEI/SPS/PPS + todos os slices VCL + sufixos SEI/Filler).
        bool TryReadVideoFrame(long start, out int frameSize, out bool isKeyframe)
        {
            frameSize = 0;
            isKeyframe = false;
            long p = start;
            bool sawVcl = false;
            byte firstVclHdr = 0;
            bool startedWithAud = IsExplicitAudAt(start);
            int nalCount = 0;

            while (p + 5 <= mdatEnd && nalCount < 64)
            {
                if (p > start)
                {
                    // Parada garantida antes do proximo RTMD, proximo AUD ou inicio exato do chunk de audio PCM!
                    if (IsRtmdAtSimple(p) || IsExplicitAudAt(p)) break;
                    if (sawVcl && IsExactAudioBoundaryAt(p)) break;
                }
                if (!IsValidNaluAt(p, out var len, out var nt, out var hdr0)) break;
                bool isAud = vidRef.IsHevc ? nt == 35 : nt == 9;
                bool isParam = vidRef.IsHevc ? nt is 32 or 33 or 34 or 39 : nt is 6 or 7 or 8;
                bool isTrailingAux = vidRef.IsHevc ? nt is 38 or 40 : nt == 12; // HEVC FD_NUT/SUFFIX_SEI_NUT ou H.264 Filler Data
                bool isIdr = vidRef.IsHevc ? nt is >= 16 and <= 21 : nt == 5;
                bool isVcl = vidRef.IsHevc ? nt <= 21 : nt is 1 or 5;

                if (sawVcl)
                {
                    if (isAud || isParam) break;
                    if (isTrailingAux)
                    {
                        p += 4L + len;
                        nalCount++;
                        continue;
                    }
                    // Em H.264/HEVC, todos os multi-slices do mesmo quadro tem o mesmo tipo VCL (IDR vs Non-IDR).
                    if (!isVcl || hdr0 != firstVclHdr) break;
                    if (!startedWithAud && !usesAud)
                    {
                        byte sliceByte = ReadByte(p + (vidRef.IsHevc ? 6 : 5));
                        if ((sliceByte & 0x80) != 0) break;
                    }
                    // Lookahead de 1 passo: o fim deste slice DEVE cair em outro NALU valido, AUD, RTMD, audio PCM ou fim do mdat!
                    var afterSlice = p + 4L + len;
                    if (afterSlice < mdatEnd
                        && !IsRtmdAtSimple(afterSlice)
                        && !IsExplicitAudAt(afterSlice)
                        && !IsExactAudioBoundaryAt(afterSlice)
                        && !IsValidNaluAt(afterSlice, out _, out _, out _))
                    {
                        break;
                    }
                }

                if (isIdr) isKeyframe = true;
                if (isVcl && !sawVcl) { sawVcl = true; firstVclHdr = hdr0; }

                p += 4L + len;
                nalCount++;
                if (p - start > 16_000_000) return false; // quadro absurdo > 16 MB
            }

            if (!sawVcl || p <= start) return false;
            if (startedWithAud)
            {
                consecutiveAudFrames++;
                if (consecutiveAudFrames >= 2) usesAud = true;
            }
            else
            {
                consecutiveAudFrames = 0;
            }
            frameSize = (int)(p - start);
            return true;
        }

        // Em fluxos com RTMD/GOP (Sony XAVC), acumula 1 GOP por vez para manter video e audio 100% travados em sincronia
        // e descartar clusters estranhos (ex.: fragmentos de outro clipe 60 fps no meio de um 30 fps).
        var gopFrames = new List<VideoFrame>(32);
        bool inForeignRegion = false;
        bool waitForKeyframe = false;

        void FlushGop(AudioChunk? gopAudio, bool atEof = false)
        {
            if (gopFrames.Count == 0) return;
            // Apos pular um cluster estranho/corrompido, so retoma em um Keyframe IDR limpo (evita macroblocos/POC corrompidos).
            if (waitForKeyframe)
            {
                var kfIdx = gopFrames.FindIndex(f => f.IsKeyframe);
                if (kfIdx < 0) { gopFrames.Clear(); return; }
                if (kfIdx > 0) gopFrames.RemoveRange(0, kfIdx);
                waitForKeyframe = false;
            }
            // Em fluxos RTMD+PCM com audio ativo (audio.Count > 0), um GOP intermediario sem audio valido indica
            // quebra/fragmento no meio -> descarta para manter lip-sync exato. Se o video nao tem audio algum (audio.Count == 0),
            // preserva 100% dos quadros de video em vez de descartar o clipe!
            if (rtmdSize > 0 && isPcmAudio && expectedAudioChunkBytes > 0 && gopAudio is null && !atEof && frames.Count > 0 && audio.Count > 0)
            {
                gopFrames.Clear();
                waitForKeyframe = true;
                return;
            }
            frames.AddRange(gopFrames);
            if (gopAudio is { } ac) audio.Add(ac);
            gopFrames.Clear();
        }

        try
        {
            long pos = mdatStart;
            while (pos < mdatEnd)
            {
                ct.ThrowIfCancellationRequested();

                var nowMs = sw.ElapsedMilliseconds;
                if (progress is not null && nowMs - lastProgMs >= 100)
                {
                    lastProgMs = nowMs;
                    var done = pos - mdatStart;
                    var span = Math.Max(1, mdatEnd - mdatStart);
                    var elapsed = sw.Elapsed;
                    var bps = elapsed.TotalSeconds > 0.05 ? done / elapsed.TotalSeconds : 0;
                    var eta = bps > 1024 ? TimeSpan.FromSeconds(Math.Min(86400, (span - done) / bps)) : (TimeSpan?)null;
                    progress.Report(new(fileName, "Analisando quadros de video e audio", done, totalFileBytes,
                        frames.Count + gopFrames.Count, audio.Count, bps, elapsed, eta));
                }

                // 1. Bloco de metadados Sony RTMD KLV
                if (IsRtmdAt(pos, out var rtmdFps))
                {
                    // Se detectou RTMD de outro clipe (ex.: 60 fps dentro de clipe 30 fps = cluster estranho/sobrescrito no SD!),
                    // entra em modo de salto limpo ate voltar o RTMD compativel do clipe original.
                    if (expectedRtmdFps > 0 && rtmdFps > 0 && Math.Abs(rtmdFps - expectedRtmdFps) > 1)
                    {
                        gopFrames.Clear();
                        inForeignRegion = true;
                        waitForKeyframe = true;
                        pos += rtmdSize;
                        continue;
                    }
                    if (inForeignRegion) inForeignRegion = false;
                    pos += rtmdSize;
                    continue;
                }

                if (inForeignRegion)
                {
                    // Avanca rapidamente pulando cluster estranho ate o proximo RTMD compativel!
                    long foreignEnd = Math.Min(mdatEnd, pos + (8L << 20));
                    long nextOk = -1;
                    for (long q = pos + 1; q < foreignEnd; q++)
                    {
                        if ((q & 65535) == 0) ct.ThrowIfCancellationRequested();
                        if (IsMatchingRtmdAt(q)) { nextOk = q; break; }
                    }
                    pos = nextOk > pos ? nextOk : foreignEnd;
                    continue;
                }

                // 2. Audio PCM exato no fim do GOP (testado ANTES de video para nunca confundir audio com NALU!)
                if (isPcmAudio && gopFrames.Count > 0 && IsExactAudioBoundaryAt(pos))
                {
                    var samples = (int)(expectedAudioChunkBytes / pcmSampleBytes);
                    if (LooksLikePcmAudio(pos, (int)expectedAudioChunkBytes))
                        FlushGop(new AudioChunk(pos, samples));
                    else
                        FlushGop(null);
                    pos += expectedAudioChunkBytes;
                    continue;
                }

                // 3. Quadro de video H.264 / HEVC (permite quadros P/B pequenos >= 4 B quando contiguos ao fluxo)
                if (IsFrameStartAt(pos, allowSmall: true) && TryReadVideoFrame(pos, out var fSize, out var isKf))
                {
                    // Se chegou um novo Keyframe IDR enquanto ja havia quadros acumulados (sem audio entre eles), fecha o GOP anterior
                    if (isKf && gopFrames.Count >= vidRef.SamplesPerChunk)
                        FlushGop(null);
                    gopFrames.Add(new(pos, fSize, isKf));
                    pos += fSize;
                    continue;
                }

                // 4. Bloco de audio PCM com tamanho nao-padrao (ex.: ultimo GOP mais curto do clipe)
                if (isPcmAudio && gopFrames.Count > 0)
                {
                    long maxGap = expectedAudioChunkBytes > 0 ? Math.Min(2L << 20, expectedAudioChunkBytes * 2) : (2L << 20);
                    long searchEnd = Math.Min(mdatEnd, pos + maxGap);
                    long foundNext = -1;
                    for (long q = pos + pcmSampleBytes; q < searchEnd; q++)
                    {
                        if (IsRtmdAtSimple(q) || IsFrameStartAt(q))
                        {
                            foundNext = q;
                            break;
                        }
                    }
                    if (foundNext < 0 && mdatEnd - pos <= maxGap) foundNext = mdatEnd;
                    if (foundNext > pos)
                    {
                        var gap = foundNext - pos;
                        var samples = (int)(gap / pcmSampleBytes);
                        // Aceita somente se o tamanho for plausivel para o numero de quadros deste GOP E passar no detector de PCM real!
                        long maxPlausible = expectedAudioChunkBytes > 0 ? (long)(expectedAudioChunkBytes * 1.15) : (1L << 20);
                        if (samples >= 256 && gap <= maxPlausible && LooksLikePcmAudio(pos, (int)gap))
                            FlushGop(new AudioChunk(pos, samples));
                        else
                            FlushGop(null);
                        pos = foundNext;
                        continue;
                    }
                }

                // 5. Resincronizacao segura: em fluxos sem RTMD/PCM (ex.: AAC/iPhone/GoPro/DJI), preserva o GOP valido acumulado antes de pular chunks de audio/metadados!
                if (!isPcmAudio || rtmdSize == 0)
                {
                    FlushGop(null);
                }
                else
                {
                    gopFrames.Clear();
                    waitForKeyframe = true;
                }
                long syncLimit = Math.Min(mdatEnd, pos + (8L << 20));
                long synced = -1;
                for (long q = pos + 1; q < syncLimit; q++)
                {
                    if ((q & 65535) == 0) ct.ThrowIfCancellationRequested();
                    if (IsMatchingRtmdAt(q) || IsFrameStartAt(q))
                    {
                        synced = q;
                        break;
                    }
                }
                if (synced > pos) { pos = synced; continue; }
                pos = syncLimit;
            }
            FlushGop(null, atEof: true);
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }

        return (frames, audio);
    }

    // ==================== PARSER DO MOOV DE REFERENCIA ====================

    static RefVideoInfo? ParseReferenceMovie(string refPath)
    {
        using var fs = new FileStream(refPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var moov = FindBoxBytes(fs, "moov", 32 << 20);
        if (moov is null || moov.Length < 64) return null;

        byte[]? mvhd = null;
        uint movieTimescale = 30000;
        RefTrack? video = null;
        RefTrack? audio = null;
        int rtmdSize = 0;

        foreach (var (cc, off, size) in EnumerateChildBoxes(moov, 8, moov.Length))
        {
            if (cc == "mvhd")
            {
                mvhd = moov[off..(off + size)];
                movieTimescale = ReadMvhdTimescale(mvhd);
            }
            else if (cc == "trak")
            {
                var trk = ParseRefTrack(moov, off + 8, off + size);
                if (trk is null) continue;
                if (trk.Handler == "vide" && video is null) video = trk;
                else if (trk.Handler == "soun" && audio is null) audio = trk;
                else if (trk.Codec == "rtmd" && trk.FixedSampleSize > 0) rtmdSize = trk.FixedSampleSize;
            }
        }
        if (mvhd is null || video is null) return null;
        return new(movieTimescale, mvhd, video, audio, rtmdSize);
    }

    static RefTrack? ParseRefTrack(byte[] buf, int start, int end)
    {
        byte[]? tkhd = null, edts = null, mdhd = null, hdlr = null, mediaHdr = null, dinf = null, stsd = null;
        string handler = "", codec = "";
        uint timescale = 30000, sampleDelta = 1001;
        int fixedSampleSize = 0, samplesPerChunk = 1, nalLenSize = 4;
        (uint Count, int Offset)[]? cttsPattern = null;
        byte cttsVersion = 0;

        foreach (var (cc, off, size) in EnumerateChildBoxes(buf, start, end))
        {
            if (cc == "tkhd") tkhd = buf[off..(off + size)];
            else if (cc == "edts") edts = buf[off..(off + size)];
            else if (cc == "mdia")
            {
                foreach (var (mc, mOff, mSz) in EnumerateChildBoxes(buf, off + 8, off + size))
                {
                    if (mc == "mdhd")
                    {
                        mdhd = buf[mOff..(mOff + mSz)];
                        timescale = ReadMdhdTimescale(mdhd);
                    }
                    else if (mc == "hdlr" && mSz >= 24)
                    {
                        hdlr = buf[mOff..(mOff + mSz)];
                        handler = Encoding.ASCII.GetString(buf, mOff + 16, 4);
                    }
                    else if (mc == "minf")
                    {
                        foreach (var (ic, iOff, iSz) in EnumerateChildBoxes(buf, mOff + 8, mOff + mSz))
                        {
                            if (ic is "vmhd" or "smhd" or "nmhd") mediaHdr = buf[iOff..(iOff + iSz)];
                            else if (ic == "dinf") dinf = buf[iOff..(iOff + iSz)];
                            else if (ic == "stbl")
                            {
                                foreach (var (sc, sOff, sSz) in EnumerateChildBoxes(buf, iOff + 8, iOff + iSz))
                                {
                                    if (sc == "stsd" && sSz >= 24)
                                    {
                                        stsd = buf[sOff..(sOff + sSz)];
                                        codec = Encoding.ASCII.GetString(buf, sOff + 20, 4);
                                        nalLenSize = ReadNalLengthSize(stsd);
                                    }
                                    else if (sc == "stts" && sSz >= 24)
                                    {
                                        uint cnt = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(sOff + 12, 4));
                                        if (cnt >= 1) sampleDelta = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(sOff + 20, 4));
                                    }
                                    else if (sc == "stsz" && sSz >= 20)
                                    {
                                        fixedSampleSize = (int)BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(sOff + 12, 4));
                                    }
                                    else if (sc == "stsc" && sSz >= 28)
                                    {
                                        uint cnt = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(sOff + 12, 4));
                                        if (cnt >= 1) samplesPerChunk = (int)BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(sOff + 20, 4));
                                    }
                                    else if (sc == "ctts" && sSz >= 24)
                                    {
                                        cttsVersion = buf[sOff + 8];
                                        cttsPattern = ExtractCttsPattern(buf, sOff, sSz);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        if (tkhd is null || mdhd is null || hdlr is null || mediaHdr is null || dinf is null || stsd is null)
            return null;
        bool isHevc = codec is "hvc1" or "hev1";
        return new(handler, codec, timescale, Math.Max(1u, sampleDelta), fixedSampleSize, nalLenSize, isHevc,
            Math.Max(1, samplesPerChunk), tkhd, edts, mdhd, hdlr, mediaHdr, dinf, stsd, cttsPattern, cttsVersion);
    }

    static (bool BigEndian, int MsbOffset) DetectPcmLayout(RefTrack? audRef)
    {
        if (audRef is null) return (true, 0);
        // Descobre endianness e deslocamento dos 2 bytes mais significativos (MSB) no primeiro canal
        bool bigEndian = audRef.Codec is "twos";
        int bytesPerChannel = audRef.Codec switch
        {
            "in24" => 3,
            "in32" => 4,
            _ => 2,
        };
        if (audRef.Codec == "lpcm" && audRef.StsdBox.Length >= 80)
        {
            // AudioSampleEntry v2 (lpcm): version (+16 no entry), constBitsPerChannel (+56), formatSpecificFlags (+60)
            int entryOff = 16;
            if (entryOff + 64 <= audRef.StsdBox.Length)
            {
                ushort ver = BinaryPrimitives.ReadUInt16BigEndian(audRef.StsdBox.AsSpan(entryOff + 16, 2));
                if (ver == 2)
                {
                    uint bitsPerCh = BinaryPrimitives.ReadUInt32BigEndian(audRef.StsdBox.AsSpan(entryOff + 56, 4));
                    uint fmtFlags = BinaryPrimitives.ReadUInt32BigEndian(audRef.StsdBox.AsSpan(entryOff + 60, 4));
                    bigEndian = (fmtFlags & 0x02u) != 0; // kAudioFormatFlagIsBigEndian
                    if (bitsPerCh is 16 or 24 or 32) bytesPerChannel = (int)(bitsPerCh / 8);
                }
            }
        }
        else if (audRef.Codec is "in24" or "in32" && audRef.StsdBox.AsSpan().IndexOf("enda"u8) is >= 4 and var endaIdx && endaIdx + 6 <= audRef.StsdBox.Length)
        {
            // Atomo QuickTime 'enda': littleEndian == 1 -> LE, 0 -> BE
            ushort leFlag = BinaryPrimitives.ReadUInt16BigEndian(audRef.StsdBox.AsSpan(endaIdx + 4, 2));
            bigEndian = leFlag == 0;
        }
        int msbOffset = bigEndian ? 0 : Math.Max(0, bytesPerChannel - 2);
        return (bigEndian, msbOffset);
    }

    static (uint Count, int Offset)[]? ExtractCttsPattern(byte[] buf, int off, int size)
    {
        uint entries = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(off + 12, 4));
        if (entries == 0 || off + 16 + Math.Min(entries, 12) * 8 > off + size) return null;
        // Extrai o ciclo curto (ex.: [1x3003, 2x0] em Sony XAVC com B-frames)
        var sample = new List<(uint Count, int Offset)>();
        var take = (int)Math.Min(entries, 12);
        for (var i = 0; i < take; i++)
        {
            var o = off + 16 + i * 8;
            uint c = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(o, 4));
            int d = BinaryPrimitives.ReadInt32BigEndian(buf.AsSpan(o + 4, 4));
            sample.Add((c, d));
        }
        // Detecta periodo exato de repeticao (1..6 entradas); sem periodo exato (ex.: B-pyramid irregular), omite ctts com seguranca!
        for (var period = 1; period <= Math.Min(6, sample.Count / 2); period++)
        {
            var repeats = true;
            for (var i = period; i < sample.Count; i++)
                if (sample[i] != sample[i % period]) { repeats = false; break; }
            if (repeats) return sample.Take(period).ToArray();
        }
        return sample.Count <= 2 ? sample.ToArray() : null;
    }

    static int ReadNalLengthSize(byte[] stsd)
    {
        var idx = stsd.AsSpan().IndexOf("avcC"u8);
        if (idx >= 4 && idx + 9 < stsd.Length)
            return (stsd[idx + 8] & 0x03) + 1;
        idx = stsd.AsSpan().IndexOf("hvcC"u8);
        if (idx >= 4 && idx + 26 < stsd.Length)
            return (stsd[idx + 25] & 0x03) + 1;
        return 4;
    }

    static uint ReadMvhdTimescale(byte[] mvhd) =>
        mvhd.Length >= 24 && mvhd[8] == 0
            ? BinaryPrimitives.ReadUInt32BigEndian(mvhd.AsSpan(20, 4))
            : mvhd.Length >= 32 && mvhd[8] == 1
                ? BinaryPrimitives.ReadUInt32BigEndian(mvhd.AsSpan(28, 4))
                : 30000u;

    static uint ReadMdhdTimescale(byte[] mdhd) =>
        mdhd.Length >= 24 && mdhd[8] == 0
            ? BinaryPrimitives.ReadUInt32BigEndian(mdhd.AsSpan(20, 4))
            : mdhd.Length >= 32 && mdhd[8] == 1
                ? BinaryPrimitives.ReadUInt32BigEndian(mdhd.AsSpan(28, 4))
                : 30000u;

    static byte[]? FindBoxBytes(FileStream fs, string targetFourcc, int maxBytes)
    {
        long pos = 0;
        var hdr = new byte[16];
        var boxes = 0;
        while (pos + 8 <= fs.Length && boxes < 128)
        {
            fs.Position = pos;
            if (fs.ReadAtLeast(hdr.AsSpan(0, 8), 8, throwOnEndOfStream: false) < 8) break;
            uint sz32 = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0, 4));
            var cc = Encoding.ASCII.GetString(hdr, 4, 4);
            long boxSize = sz32;
            if (sz32 == 1)
            {
                if (pos + 16 > fs.Length || fs.ReadAtLeast(hdr.AsSpan(8, 8), 8, throwOnEndOfStream: false) < 8) break;
                boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(hdr.AsSpan(8, 8));
            }
            else if (sz32 == 0)
            {
                boxSize = fs.Length - pos;
            }
            if (boxSize < 8 || pos + boxSize > fs.Length) break;
            if (cc == targetFourcc && boxSize <= maxBytes)
            {
                var data = new byte[boxSize];
                fs.Position = pos;
                if (fs.ReadAtLeast(data, (int)boxSize, throwOnEndOfStream: false) == boxSize) return data;
                return null;
            }
            pos += boxSize;
            boxes++;
        }
        return null;
    }

    static IEnumerable<(string Fourcc, int Offset, int Size)> EnumerateChildBoxes(byte[] buf, int start, int end)
    {
        int p = start;
        while (p + 8 <= end)
        {
            uint sz = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(p, 4));
            if (sz < 8 || p + sz > end) yield break;
            yield return (Encoding.ASCII.GetString(buf, p + 4, 4), p, (int)sz);
            p += (int)sz;
        }
    }

    // ==================== CONSTRUTOR ISO/IEC 14496-12 MOOV (64-BIT CO64) ====================

    static byte[] BuildMoov(RefVideoInfo refInfo, List<VideoFrame> frames, List<AudioChunk> audio)
    {
        var vid = refInfo.Video!;
        ulong vidDuration = (ulong)frames.Count * vid.SampleDelta;
        ulong movieDuration = vid.Timescale > 0
            ? (ulong)Math.Round(vidDuration * (double)refInfo.MovieTimescale / vid.Timescale)
            : vidDuration;

        var mvhd = CloneAndPatchMvhd(refInfo.MvhdTemplate, movieDuration);
        var vidTrak = BuildVideoTrackBox(vid, frames, vidDuration, movieDuration);

        using var ms = new MemoryStream();
        ms.Write(mvhd);
        ms.Write(vidTrak);

        if (refInfo.Audio is { } aud && audio.Count > 0)
        {
            ulong audSamples = 0;
            foreach (var c in audio) audSamples += (ulong)c.SampleCount;
            ulong audDuration = audSamples * aud.SampleDelta;
            var audTrak = BuildAudioTrackBox(aud, audio, audSamples, audDuration, movieDuration);
            ms.Write(audTrak);
        }
        return WrapBox("moov", ms.ToArray());
    }

    static byte[] BuildVideoTrackBox(RefTrack vid, List<VideoFrame> frames, ulong trackMediaDur, ulong movieDur)
    {
        var tkhd = CloneAndPatchTkhd(vid.TkhdTemplate, movieDur);
        var edts = vid.EdtsTemplate is not null ? CloneAndPatchEdts(vid.EdtsTemplate, movieDur) : null;
        var mdhd = CloneAndPatchMdhd(vid.MdhdTemplate, trackMediaDur);

        // stts: 1 entrada (N quadros x SampleDelta)
        var stts = BuildFullBox("stts", 0, 0, w =>
        {
            WriteU32(w, 1);
            WriteU32(w, (uint)frames.Count);
            WriteU32(w, vid.SampleDelta);
        });

        // ctts opcional (preserva ordem suave de B-frames como na referencia Sony XAVC)
        byte[]? ctts = null;
        if (vid.CttsPattern is { Length: > 0 } pat)
        {
            var entries = new List<(uint Count, int Offset)>();
            int remaining = frames.Count;
            int pi = 0;
            while (remaining > 0)
            {
                var (c, d) = pat[pi % pat.Length];
                var take = (uint)Math.Min(remaining, c);
                entries.Add((take, d));
                remaining -= (int)take;
                pi++;
            }
            ctts = BuildFullBox("ctts", vid.CttsVersion, 0, w =>
            {
                WriteU32(w, (uint)entries.Count);
                foreach (var (c, d) in entries)
                {
                    WriteU32(w, c);
                    WriteU32(w, unchecked((uint)d));
                }
            });
        }

        // stss: tabela de keyframes (IDR) para seek instantaneo e miniaturas no Windows Explorer
        var keyIndices = new List<uint>();
        for (var i = 0; i < frames.Count; i++)
            if (frames[i].IsKeyframe) keyIndices.Add((uint)(i + 1));
        byte[]? stss = keyIndices.Count > 0
            ? BuildFullBox("stss", 0, 0, w =>
            {
                WriteU32(w, (uint)keyIndices.Count);
                foreach (var k in keyIndices) WriteU32(w, k);
            })
            : null;

        // stsc: 1 sample por chunk (cada quadro tem seu offset exato no co64!)
        var stsc = BuildFullBox("stsc", 0, 0, w =>
        {
            WriteU32(w, 1);
            WriteU32(w, 1); // first_chunk
            WriteU32(w, 1); // samples_per_chunk
            WriteU32(w, 1); // sample_description_index
        });

        // stsz: tamanho exato de cada quadro
        var stsz = BuildFullBox("stsz", 0, 0, w =>
        {
            WriteU32(w, 0);
            WriteU32(w, (uint)frames.Count);
            foreach (var f in frames) WriteU32(w, (uint)f.Size);
        });

        // co64: offsets reais 64-bit (suporta videos de 4 GB a 64 GB+)
        var co64 = BuildFullBox("co64", 0, 0, w =>
        {
            WriteU32(w, (uint)frames.Count);
            foreach (var f in frames) WriteU64(w, (ulong)f.Offset);
        });

        using var stblMs = new MemoryStream();
        stblMs.Write(vid.StsdBox);
        stblMs.Write(stts);
        if (ctts is not null) stblMs.Write(ctts);
        if (stss is not null) stblMs.Write(stss);
        stblMs.Write(stsc);
        stblMs.Write(stsz);
        stblMs.Write(co64);
        var stbl = WrapBox("stbl", stblMs.ToArray());

        var minf = WrapBox("minf", Concat(vid.MediaHeaderBox, vid.DinfBox, stbl));
        var mdia = WrapBox("mdia", Concat(mdhd, vid.HdlrBox, minf));
        return WrapBox("trak", edts is not null ? Concat(tkhd, edts, mdia) : Concat(tkhd, mdia));
    }

    static byte[] BuildAudioTrackBox(RefTrack aud, List<AudioChunk> chunks, ulong totalSamples, ulong audDur, ulong movieDur)
    {
        var tkhd = CloneAndPatchTkhd(aud.TkhdTemplate, movieDur);
        var edts = aud.EdtsTemplate is not null ? CloneAndPatchEdts(aud.EdtsTemplate, movieDur) : null;
        var mdhd = CloneAndPatchMdhd(aud.MdhdTemplate, audDur);

        var stts = BuildFullBox("stts", 0, 0, w =>
        {
            WriteU32(w, 1);
            WriteU32(w, (uint)Math.Min(uint.MaxValue, totalSamples));
            WriteU32(w, aud.SampleDelta);
        });

        // stsc compactado: emite entrada apenas quando SamplesPerChunk muda entre chunks
        var stscEntries = new List<(uint FirstChunk, uint Spc)>();
        int lastSpc = -1;
        for (var i = 0; i < chunks.Count; i++)
        {
            if (chunks[i].SampleCount != lastSpc)
            {
                stscEntries.Add(((uint)(i + 1), (uint)chunks[i].SampleCount));
                lastSpc = chunks[i].SampleCount;
            }
        }
        var stsc = BuildFullBox("stsc", 0, 0, w =>
        {
            WriteU32(w, (uint)stscEntries.Count);
            foreach (var (fc, spc) in stscEntries)
            {
                WriteU32(w, fc);
                WriteU32(w, spc);
                WriteU32(w, 1);
            }
        });

        var stsz = BuildFullBox("stsz", 0, 0, w =>
        {
            WriteU32(w, (uint)aud.FixedSampleSize);
            WriteU32(w, (uint)Math.Min(uint.MaxValue, totalSamples));
        });

        var co64 = BuildFullBox("co64", 0, 0, w =>
        {
            WriteU32(w, (uint)chunks.Count);
            foreach (var c in chunks) WriteU64(w, (ulong)c.Offset);
        });

        var stbl = WrapBox("stbl", Concat(aud.StsdBox, stts, stsc, stsz, co64));
        var minf = WrapBox("minf", Concat(aud.MediaHeaderBox, aud.DinfBox, stbl));
        var mdia = WrapBox("mdia", Concat(mdhd, aud.HdlrBox, minf));
        return WrapBox("trak", edts is not null ? Concat(tkhd, edts, mdia) : Concat(tkhd, mdia));
    }

    static byte[] CloneAndPatchMvhd(byte[] src, ulong duration)
    {
        var copy = (byte[])src.Clone();
        if (copy.Length >= 28 && copy[8] == 0)
            BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(24, 4), (uint)Math.Min(uint.MaxValue, duration));
        else if (copy.Length >= 40 && copy[8] == 1)
            BinaryPrimitives.WriteUInt64BigEndian(copy.AsSpan(32, 8), duration);
        return copy;
    }

    static byte[] CloneAndPatchTkhd(byte[] src, ulong duration)
    {
        var copy = (byte[])src.Clone();
        if (copy.Length >= 32 && copy[8] == 0)
            BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(28, 4), (uint)Math.Min(uint.MaxValue, duration));
        else if (copy.Length >= 44 && copy[8] == 1)
            BinaryPrimitives.WriteUInt64BigEndian(copy.AsSpan(36, 8), duration);
        return copy;
    }

    static byte[] CloneAndPatchMdhd(byte[] src, ulong duration)
    {
        var copy = (byte[])src.Clone();
        if (copy.Length >= 28 && copy[8] == 0)
            BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(24, 4), (uint)Math.Min(uint.MaxValue, duration));
        else if (copy.Length >= 40 && copy[8] == 1)
            BinaryPrimitives.WriteUInt64BigEndian(copy.AsSpan(32, 8), duration);
        return copy;
    }

    static byte[] CloneAndPatchEdts(byte[] src, ulong movieDur)
    {
        var copy = (byte[])src.Clone();
        var elst = copy.AsSpan().IndexOf("elst"u8);
        if (elst >= 4 && elst + 16 < copy.Length)
        {
            var boxOff = elst - 4;
            var ver = copy[boxOff + 8];
            uint entries = BinaryPrimitives.ReadUInt32BigEndian(copy.AsSpan(boxOff + 12, 4));
            int entrySize = ver == 1 ? 20 : 12;
            int p = boxOff + 16;
            for (var i = 0; i < entries && p + entrySize <= copy.Length; i++, p += entrySize)
            {
                // Pula empty edits (media_time == -1, comum em iPhone/QuickTime/FFmpeg) e atualiza a primeira entrada real de midia!
                bool isEmptyEdit = ver == 1
                    ? BinaryPrimitives.ReadInt64BigEndian(copy.AsSpan(p + 8, 8)) == -1L
                    : BinaryPrimitives.ReadInt32BigEndian(copy.AsSpan(p + 4, 4)) == -1;
                if (isEmptyEdit) continue;
                if (ver == 0)
                    BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(p, 4), (uint)Math.Min(uint.MaxValue, movieDur));
                else if (ver == 1)
                    BinaryPrimitives.WriteUInt64BigEndian(copy.AsSpan(p, 8), movieDur);
                break;
            }
        }
        return copy;
    }

    static byte[] WrapBox(string fourcc, byte[] payload)
    {
        var res = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(res.AsSpan(0, 4), (uint)res.Length);
        Encoding.ASCII.GetBytes(fourcc).CopyTo(res, 4);
        payload.CopyTo(res, 8);
        return res;
    }

    static byte[] BuildFullBox(string fourcc, byte version, uint flags, Action<MemoryStream> writeBody)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(version);
        ms.WriteByte((byte)((flags >> 16) & 0xFF));
        ms.WriteByte((byte)((flags >> 8) & 0xFF));
        ms.WriteByte((byte)(flags & 0xFF));
        writeBody(ms);
        return WrapBox(fourcc, ms.ToArray());
    }

    static void WriteU32(MemoryStream ms, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, v);
        ms.Write(b);
    }

    static void WriteU64(MemoryStream ms, ulong v)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(b, v);
        ms.Write(b);
    }

    static byte[] Concat(params byte[][] parts)
    {
        var total = 0;
        foreach (var p in parts) total += p.Length;
        var res = new byte[total];
        var off = 0;
        foreach (var p in parts) { p.CopyTo(res, off); off += p.Length; }
        return res;
    }

    // ==================== REPARO DE FOTOS (JPEG / PNG), AUDIO (WAV) E DOCUMENTOS (PDF) ====================

    static RepairResult RepairJpeg(string srcPath, string outPath)
    {
        var data = File.ReadAllBytes(srcPath);
        var soi = data.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);
        if (soi < 0) return new(srcPath, null, false, "JPEG", 0, 0, 0, 0, "cabecalho JPEG nao localizado", "invalido");
        var slice = data.AsSpan(soi);
        var hasEoi = slice.Length >= 2 && slice[^2] == 0xFF && slice[^1] == 0xD9;
        using var outFs = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write);
        outFs.Write(slice);
        if (!hasEoi) outFs.Write([0xFF, 0xD9]);
        outFs.Flush();
        return new(srcPath, outPath, true, "JPEG", 1, 1, 0, 0,
            soi > 0 ? "cabecalho alinhado e marcador EOI restaurado" : "marcador final EOI (FF D9) restaurado");
    }

    static RepairResult RepairPng(string srcPath, string outPath)
    {
        var data = File.ReadAllBytes(srcPath);
        if (data.Length < 8 || !data.AsSpan(0, 8).SequenceEqual(PngSig))
            return new(srcPath, null, false, "PNG", 0, 0, 0, 0, "assinatura PNG invalida", "invalido");
        // Caminha chunks validos ate o ponto de truncamento (exige ao menos IHDR integro -> validEnd > 8)
        int validEnd = 8;
        while (validEnd + 12 <= data.Length)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(validEnd, 4));
            if (len > 32u << 20 || validEnd + 12L + len > data.Length) break;
            validEnd += 12 + (int)len;
        }
        if (validEnd <= 8)
            return new(srcPath, null, false, "PNG", 0, 0, 0, 0, "cabecalho IHDR do PNG truncado ou ausente", "IHDR ausente");
        using var outFs = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write);
        outFs.Write(data, 0, validEnd);
        outFs.Write(PngIend);
        outFs.Flush();
        return new(srcPath, outPath, true, "PNG", 1, 1, 0, 0, "chunk final IEND restaurado apos o ultimo bloco integro");
    }

    static RepairResult RepairWav(string srcPath, string outPath)
    {
        using var inFs = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
        if (inFs.Length < 44)
            return new(srcPath, null, false, "WAV", 0, 0, 0, 0, "arquivo WAV muito pequeno", "invalido");
        var hdr = new byte[12];
        if (inFs.ReadAtLeast(hdr, 12, throwOnEndOfStream: false) < 12
            || !hdr.AsSpan(0, 4).SequenceEqual("RIFF"u8)
            || !hdr.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            return new(srcPath, null, false, "WAV", 0, 0, 0, 0, "cabecalho RIFF/WAVE invalido", "invalido");

        // Caminha chunks RIFF reais a partir do offset 12 (nunca confunde a palavra 'data' dentro de LIST/INFO!)
        long dataChunkOff = -1;
        long pos = 12;
        var chHdr = new byte[8];
        var chunks = 0;
        while (pos + 8 <= inFs.Length && chunks < 256)
        {
            inFs.Position = pos;
            if (inFs.ReadAtLeast(chHdr, 8, throwOnEndOfStream: false) < 8) break;
            var fourcc = Encoding.ASCII.GetString(chHdr, 0, 4);
            uint chSz = BinaryPrimitives.ReadUInt32LittleEndian(chHdr.AsSpan(4, 4));
            if (fourcc == "data")
            {
                dataChunkOff = pos;
                break;
            }
            long next = pos + 8L + chSz + (chSz & 1);
            if (next <= pos || next > inFs.Length) break;
            pos = next;
            chunks++;
        }

        // Copia em streaming (suporta WAV > 2 GB sem OOM) e atualiza tamanhos RIFF e data
        using var outFs = new FileStream(outPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20);
        inFs.Position = 0;
        inFs.CopyTo(outFs, 1 << 20);
        var lenBuf = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, (uint)Math.Min(uint.MaxValue, inFs.Length - 8));
        outFs.Position = 4;
        outFs.Write(lenBuf);
        if (dataChunkOff >= 12)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, (uint)Math.Min(uint.MaxValue, inFs.Length - (dataChunkOff + 8)));
            outFs.Position = dataChunkOff + 4;
            outFs.Write(lenBuf);
        }
        outFs.Flush();
        return new(srcPath, outPath, true, "WAV", 0, 0, 1, 0, "tamanhos RIFF e data recalculados no cabecalho WAV");
    }

    static RepairResult RepairPdf(string srcPath, string outPath)
    {
        var data = File.ReadAllBytes(srcPath);
        if (data.Length < 5 || !data.AsSpan(0, 5).SequenceEqual("%PDF-"u8))
            return new(srcPath, null, false, "PDF", 0, 0, 0, 0, "cabecalho PDF invalido", "invalido");
        using var outFs = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write);
        outFs.Write(data);
        outFs.Write("\n%%EOF\n"u8);
        outFs.Flush();
        return new(srcPath, outPath, true, "PDF", 0, 0, 0, 0, "rodape %%EOF restaurado");
    }

    static bool IsAllZero(ReadOnlySpan<byte> span)
    {
        foreach (var b in span) if (b != 0) return false;
        return span.Length > 0;
    }

    static void TryDeleteQuiet(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception) { }
    }
}
