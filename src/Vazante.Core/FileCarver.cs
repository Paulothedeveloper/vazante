using System.Buffers.Binary;
using System.Text;

namespace Vazante.Core;

/// <summary>
/// Varredura profunda somente leitura por assinatura de arquivo (File Carving) sobre clusters livres.
/// Recupera fotos, documentos, arquivos compactados, midia e executaveis mesmo quando a entrada na $MFT/FAT sumiu.
/// </summary>
public static class FileCarver
{
    const int MaxFiles = 4096;
    const long MaxScanClusters = 1L << 19; // teto seguro (~2 GB de clusters livres por passagem em 4 KB)
    const long MaxCarveBytes = 32L << 20;  // teto de 32 MB por arquivo esculpido

    static readonly byte[] PngSig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    static readonly byte[] PngIend = [0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82];
    static readonly byte[] SevenZipSig = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
    static readonly byte[] SqliteSig = "SQLite format 3\0"u8.ToArray();
    static readonly byte[] OleSig = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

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
        if (clusterSize < 512 || totalClusters <= startCluster) return [];
        var results = new List<DeletedFile>();
        var buf = new byte[clusterSize];
        var nextBuf = new byte[clusterSize];
        var limit = Math.Min(totalClusters, startCluster + Math.Min(maxClusters ?? MaxScanClusters, MaxScanClusters));
        long scanned = 0;

        for (long lcn = startCluster; lcn < limit && results.Count < MaxFiles; lcn++)
        {
            ct.ThrowIfCancellationRequested();
            scanned++;
            if ((scanned & 255) == 0) progress?.Report(scanned);
            if (isAllocated(lcn) != false) continue;
            if (!readCluster(lcn, buf)) continue;

            if (Detect(buf) is not { } match) continue;

            var (size, complete) = Measure(match, lcn, clusterSize, totalClusters, isAllocated, readCluster, buf, nextBuf, ct);
            if (size <= 0) continue;
            var clusters = Math.Max(1, (size + clusterSize - 1) / clusterSize);
            var id = results.Count + 1;
            var name = $"carved_{id:0000}_{lcn}.{match.Ext}";
            var folder = @"_assinaturas\" + match.Category;
            results.Add(new DeletedFile(
                Record: -lcn,
                Name: name,
                Folder: folder,
                Size: size,
                Initialized: size,
                ModifiedUtc: null,
                Resident: null,
                Runs: [new(lcn, clusters)],
                State: complete ? Recoverability.Good : Recoverability.Partial,
                TrimZeroed: false,
                SourceKind: RecoverySource.Carved));

            // Avanca alem dos clusters ja atribuidos a este arquivo.
            lcn += clusters - 1;
        }
        progress?.Report(scanned);
        return results;
    }

    sealed record SigMatch(string Ext, string Category, long? ExactSize, byte[]? Footer, long MaxBytes);

    static SigMatch? Detect(byte[] b)
    {
        if (b.Length < 64) return null;

        // JPEG: FF D8 FF (E0/E1/E2/DB/EE)
        if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF && b[3] is 0xE0 or 0xE1 or 0xE2 or 0xDB or 0xEE)
            return new("jpg", "Imagens", null, [0xFF, 0xD9], 16L << 20);

        // PNG
        if (b.AsSpan(0, 8).SequenceEqual(PngSig))
            return new("png", "Imagens", null, PngIend, 16L << 20);

        // GIF87a / GIF89a
        if (b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'8' && b[4] is (byte)'7' or (byte)'9' && b[5] == (byte)'a')
            return new("gif", "Imagens", null, [0x00, 0x3B], 8L << 20);

        // RIFF -> WEBP ou WAV
        if (b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F')
        {
            var riffLen = (long)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4)) + 8;
            if (riffLen is >= 16 and <= MaxCarveBytes)
            {
                if (b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P')
                    return new("webp", "Imagens", riffLen, null, riffLen);
                if (b[8] == (byte)'W' && b[9] == (byte)'A' && b[10] == (byte)'V' && b[11] == (byte)'E')
                    return new("wav", "Audio", riffLen, null, riffLen);
            }
        }

        // BMP: BM + tamanho + 4 bytes reservados zerados
        if (b[0] == (byte)'B' && b[1] == (byte)'M' && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0)
        {
            var bmpLen = (long)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(2));
            if (bmpLen is >= 54 and <= MaxCarveBytes) return new("bmp", "Imagens", bmpLen, null, bmpLen);
        }

        // PDF
        if (b[0] == (byte)'%' && b[1] == (byte)'P' && b[2] == (byte)'D' && b[3] == (byte)'F' && b[4] == (byte)'-' && b[5] is (byte)'1' or (byte)'2' && b[6] == (byte)'.')
            return new("pdf", "Documentos", null, "%%EOF"u8.ToArray(), 32L << 20);

        // ZIP / DOCX / XLSX / PPTX
        if (b[0] == 0x50 && b[1] == 0x4B && b[2] == 0x03 && b[3] == 0x04)
        {
            var ascii = Encoding.ASCII.GetString(b, 0, Math.Min(b.Length, 512));
            if (ascii.Contains("word/", StringComparison.OrdinalIgnoreCase)) return new("docx", "Documentos", null, [0x50, 0x4B, 0x05, 0x06], 32L << 20);
            if (ascii.Contains("xl/", StringComparison.OrdinalIgnoreCase)) return new("xlsx", "Documentos", null, [0x50, 0x4B, 0x05, 0x06], 32L << 20);
            if (ascii.Contains("ppt/", StringComparison.OrdinalIgnoreCase)) return new("pptx", "Documentos", null, [0x50, 0x4B, 0x05, 0x06], 32L << 20);
            return new("zip", "Compactados", null, [0x50, 0x4B, 0x05, 0x06], 32L << 20);
        }

        // 7-Zip
        if (b.AsSpan(0, 6).SequenceEqual(SevenZipSig))
        {
            var nextOff = (long)BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(12));
            var nextSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(20));
            var total = 32L + nextOff + nextSize;
            if (nextOff >= 0 && nextSize > 0 && total is > 32 and <= MaxCarveBytes)
                return new("7z", "Compactados", total, null, total);
        }

        // SQLite 3
        if (b.AsSpan(0, 16).SequenceEqual(SqliteSig))
        {
            int pageSize = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(16));
            if (pageSize == 1) pageSize = 65536;
            long pages = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(28));
            if (pageSize is >= 512 and <= 65536 && pages is > 0 and <= 65536)
            {
                var total = Math.Min(MaxCarveBytes, pageSize * pages);
                return new("sqlite", "Documentos", total, null, total);
            }
        }

        // OLE Compound Document (MSI / DOC / XLS)
        if (b.AsSpan(0, 8).SequenceEqual(OleSig))
            return new("msi", "Programas", null, null, 4L << 20);

        // MP4 / MOV: box size + "ftyp"
        if (b[4] == (byte)'f' && b[5] == (byte)'t' && b[6] == (byte)'y' && b[7] == (byte)'p' && b[0] == 0 && b[1] == 0 && b[2] == 0 && b[3] is >= 16 and <= 64)
            return new("mp4", "Videos", null, null, 16L << 20);

        // MP3 (ID3v2)
        if (b[0] == (byte)'I' && b[1] == (byte)'D' && b[2] == (byte)'3' && b[3] is 2 or 3 or 4 && b[4] == 0)
            return new("mp3", "Audio", null, null, 12L << 20);

        // PE Executable (EXE/DLL): MZ + e_lfanew valido apontando para "PE\0\0"
        if (b[0] == (byte)'M' && b[1] == (byte)'Z')
        {
            var peOff = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(0x3C));
            if (peOff is >= 0x40 and <= 0x200 && peOff + 24 < b.Length
                && b[peOff] == (byte)'P' && b[peOff + 1] == (byte)'E' && b[peOff + 2] == 0 && b[peOff + 3] == 0)
            {
                var size = EstimatePeSize(b, peOff);
                if (size is >= 512 and <= MaxCarveBytes)
                    return new("exe", "Programas", size, null, size);
            }
        }

        return null;
    }

    static long EstimatePeSize(byte[] b, int peOff)
    {
        int sections = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(peOff + 6));
        int optSize = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(peOff + 20));
        int table = peOff + 24 + optSize;
        if (sections is <= 0 or > 96 || table < 0) return 0;
        long end = table + sections * 40L;
        for (var i = 0; i < sections; i++)
        {
            var off = table + i * 40;
            if (off + 40 > b.Length) break;
            long rawSize = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(off + 16));
            long rawPtr = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(off + 20));
            if (rawPtr + rawSize > end) end = rawPtr + rawSize;
        }
        return end;
    }

    static (long Size, bool Complete) Measure(SigMatch m, long startLcn, int clusterSize, long totalClusters,
        Func<long, bool?> isAllocated, Func<long, byte[], bool> readCluster, byte[] firstBuf, byte[] scratch, CancellationToken ct)
    {
        var maxClusters = Math.Min((m.MaxBytes + clusterSize - 1) / clusterSize, totalClusters - startLcn);

        if (m.ExactSize is { } exact)
        {
            var need = Math.Min((exact + clusterSize - 1) / clusterSize, totalClusters - startLcn);
            long free = 0;
            for (long i = 0; i < need; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (isAllocated(startLcn + i) != false) break;
                free++;
            }
            return free == need ? (exact, true) : (free * clusterSize, false);
        }

        if (m.Footer is { } footer)
        {
            for (long i = 0; i < maxClusters; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (i > 0 && isAllocated(startLcn + i) != false) return (i * clusterSize, false);
                var data = i == 0 ? firstBuf : scratch;
                if (i > 0 && !readCluster(startLcn + i, data)) return (i * clusterSize, false);
                var idx = data.AsSpan().IndexOf(footer);
                if (idx >= 0)
                {
                    var extra = m.Ext is "zip" or "docx" or "xlsx" or "pptx" ? 22 : footer.Length;
                    var total = Math.Min(m.MaxBytes, i * clusterSize + idx + extra);
                    return (total, true);
                }
            }
            return (Math.Min(m.MaxBytes, maxClusters * clusterSize), false);
        }

        // Sem rodape deterministico (ex: MP4/MP3/MSI): coleta clusters livres contiguos nao-zerados ate o limite.
        long contiguous = 1;
        for (long i = 1; i < maxClusters; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (isAllocated(startLcn + i) != false || !readCluster(startLcn + i, scratch)) break;
            if (IsAllZero(scratch)) break;
            contiguous++;
        }
        return (Math.Min(m.MaxBytes, contiguous * clusterSize), false);
    }

    static bool IsAllZero(byte[] b)
    {
        for (var i = 0; i < b.Length; i++) if (b[i] != 0) return false;
        return true;
    }
}
