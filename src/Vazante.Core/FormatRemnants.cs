using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Vazante.Core;

/// <summary>
/// Parser somente leitura para unidades RAW, corrompidas ou recem-formatadas sem tabela de arquivos reconhecivel.
/// Opera diretamente por setores de 512 bytes.
/// </summary>
public sealed class RawVolumeParser(Stream volume, long totalBytes) : IVolumeParser
{
    public int ClusterSize => 512;
    public long TotalClusters => totalBytes / 512;
    public bool? IsAllocated(long lcn) => lcn >= 0 && lcn < TotalClusters ? false : null;
    public bool? IsByteAllocated(long byteOffset) => byteOffset >= 0 && byteOffset < totalBytes ? false : null;
    public long SkipAllocatedBytes(long byteOffset, long limit) => Math.Min(limit, Math.Max(0, byteOffset));
    public long ClusterToByteOffset(long lcn) => lcn < 0 ? -1L : lcn * 512L;

    public bool ReadCluster(long lcn, byte[] buffer) => ReadClusters(lcn, 1, buffer);

    public bool ReadClusters(long startLcn, int count, byte[] buffer)
    {
        if (count <= 0) return true;
        if (startLcn < 0 || startLcn + count > TotalClusters) return false;
        var total = count * 512;
        if (buffer.Length < total) return false;
        try
        {
            volume.Position = startLcn * 512L;
            return volume.ReadAtLeast(buffer.AsSpan(0, total), total, throwOnEndOfStream: false) == total;
        }
        catch (Exception e) when (e is IOException or ArgumentException) { return false; }
    }

    public IReadOnlyList<DeletedFile> ScanDeleted(IProgress<long>? progress = null, CancellationToken ct = default) => [];
}

/// <summary>
/// Motor de reconstrucao pos-formatacao rapida (Quick Format) e midias RAW:
/// 1. Varre o volume bruto em blocos de 4 MB buscando registros FILE da $MFT antiga sobreviventes (recupera nomes e pastas originais).
/// 2. Executa File Carving cirurgico em fronteiras de 512 bytes sobre todo o dispositivo (sem teto de 2 GB).
/// 3. Deduplica privilegiando arquivos reconstruidos com nome original e calcula diagnostico real de TRIM/zeros.
/// </summary>
public static class FormatRemnants
{
    const int RecordSize = 1024;
    const int ChunkBytes = 4 << 20;
    const int MaxRemnants = 25_000;

    sealed class RemnantRec
    {
        public long Number;
        public ushort Sequence, Flags;
        public long ParentRecord;
        public string? Name;
        public int NameRank;
        public DateTime? Modified;
        public byte[]? Resident;
        public List<Run>? Runs;
        public long Size, Initialized;
        public ushort DataFlags;
        public bool IsDirectory => (Flags & 2) != 0;
    }

    /// <summary>
    /// Varre o disco bruto em busca de registros MFT (FILE) sobreviventes de uma particao NTFS anterior
    /// (ex.: apos formatacao rapida para NTFS ou exFAT), reconstruindo nomes e pastas originais.
    /// </summary>
    public static IReadOnlyList<DeletedFile> ScanMftRemnants(
        Stream stream,
        long totalBytes,
        int assumedClusterSize = 4096,
        long? maxBytes = null,
        CancellationToken ct = default,
        IProgress<ForensicScanProgress>? progress = null,
        bool returnPartialOnCancel = false)
    {
        var limit = maxBytes is > 0 ? Math.Min(totalBytes, maxBytes.Value) : totalBytes;
        if (limit < RecordSize) return [];

        var chunk = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        var recBuf = new byte[RecordSize];
        var probe = new byte[512];
        var dirs = new Dictionary<long, RemnantRec>();
        var files = new List<RemnantRec>();
        long totalClusters = limit / assumedClusterSize;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long lastReportMs = -1000;
        var expectedSectors = Math.Max(1, limit / 512);

        try
        {
            progress?.Report(new(0, limit, 0, 0, 0, null, 0, 0, expectedSectors, TimeSpan.Zero, null));
            for (long pos = 0; pos + RecordSize <= limit && files.Count < MaxRemnants;)
            {
                if (ct.IsCancellationRequested)
                {
                    if (returnPartialOnCancel) break;
                    ct.ThrowIfCancellationRequested();
                }
                var toRead = (int)Math.Min(ChunkBytes, limit - pos);
                stream.Position = pos;
                var got = stream.ReadAtLeast(chunk.AsSpan(0, toRead), toRead, throwOnEndOfStream: false);
                if (got < RecordSize) break;

                for (var off = 0; off + RecordSize <= got && files.Count < MaxRemnants; off += RecordSize)
                {
                    // Checagem rapida "FILE" antes de copiar o registro
                    if (chunk[off] != (byte)'F' || chunk[off + 1] != (byte)'I' || chunk[off + 2] != (byte)'L' || chunk[off + 3] != (byte)'E')
                        continue;

                    Array.Copy(chunk, off, recBuf, 0, RecordSize);
                    if (ParseValidMft(recBuf, totalClusters) is not { Name: not null } rec) continue;
                    if (rec.Name.StartsWith('$') || rec.Name is "." or "..") continue;

                    if (rec.IsDirectory)
                    {
                        if (rec.Number > 0) dirs[rec.Number] = rec;
                    }
                    else if (rec.Size > 0 && (rec.Resident is not null || (rec.Runs is { Count: > 0 })))
                    {
                        files.Add(rec);
                    }
                }
                pos += got;
                var nowMs = sw.ElapsedMilliseconds;
                if (progress is not null && (nowMs - lastReportMs >= 100 || pos >= limit))
                {
                    lastReportMs = nowMs;
                    var clamped = Math.Min(pos, limit);
                    var elapsed = sw.Elapsed;
                    var bps = elapsed.TotalSeconds > 0.05 ? clamped / elapsed.TotalSeconds : 0;
                    TimeSpan? eta = bps > 1024 && clamped < limit ? TimeSpan.FromSeconds(Math.Min(86400 * 7, (limit - clamped) / bps)) : null;
                    progress.Report(new(clamped, limit, files.Count, 0, Math.Max(1, clamped / 512), null, bps, clamped / 512, expectedSectors, elapsed, eta));
                }
            }
        }
        finally { ArrayPool<byte>.Shared.Return(chunk); }

        var result = new List<DeletedFile>(files.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in files)
        {
            ct.ThrowIfCancellationRequested();
            var folder = BuildFolder(r, dirs);
            var key = folder + "\\" + r.Name + "|" + r.Size + "|" + (r.Runs?.FirstOrDefault().Lcn ?? -1);
            if (!seen.Add(key)) continue;

            if ((r.DataFlags & 0x4001) != 0) continue; // comprimido/cifrado nao recuperavel fora do volume original

            long? byteOffset = null;
            var trimZero = false;
            var state = Recoverability.Good;

            if (r.Resident is null && r.Runs is { Count: > 0 })
            {
                var first = r.Runs[0];
                if (first.Lcn < 0 || first.Lcn * assumedClusterSize >= limit) continue;
                if (r.Runs.Count == 1) byteOffset = first.Lcn * assumedClusterSize;

                // Confere primeiro setor para detectar se o dado foi zerado por TRIM/Full Format
                try
                {
                    stream.Position = first.Lcn * assumedClusterSize;
                    var probeLen = Math.Min(512, (int)Math.Min(r.Size, 512));
                    var got = stream.ReadAtLeast(probe.AsSpan(0, probeLen), probeLen, throwOnEndOfStream: false);
                    if (got > 0 && FileCarver.IsBlankSector(probe.AsSpan(0, got))) trimZero = true;
                }
                catch (Exception e) when (e is IOException or ArgumentException) { state = Recoverability.Partial; }
            }

            result.Add(new DeletedFile(
                Record: r.Number > 0 ? r.Number : -(result.Count + 1),
                Name: r.Name!,
                Folder: folder,
                Size: r.Size,
                Initialized: r.Initialized,
                ModifiedUtc: r.Modified,
                Resident: r.Resident,
                Runs: r.Runs ?? [],
                State: state,
                TrimZeroed: trimZero,
                SourceKind: RecoverySource.Formatted,
                DirectPath: null,
                ByteOffset: byteOffset));
        }

        return result;
    }

    /// <summary>
    /// Executa a recuperacao forense completa de midia formatada / RAW:
    /// combina reconstrucao de nomes (MFT Remnants quando aplicavel) + carving cirurgico por setor de 512 B.
    /// </summary>
    public static ForensicScanResult ScanFormattedMedia(
        Stream stream,
        long totalBytes,
        int clusterSizeHint = 4096,
        long? maxBytes = null,
        IProgress<ForensicScanProgress>? progress = null,
        CancellationToken ct = default,
        bool includeMftRemnants = true,
        bool returnPartialOnCancel = false,
        CarveFilter? filter = null)
    {
        IReadOnlyList<DeletedFile> remnants = [];
        if (includeMftRemnants)
        {
            // Em midias grandes, limita busca de registros NTFS sobreviventes quando cancelada e reporta progresso vivo.
            remnants = ScanMftRemnants(stream, totalBytes, clusterSizeHint, maxBytes, ct, progress, returnPartialOnCancel);
            if (filter is { AllowedExtensions: not null })
                remnants = remnants.Where(r => filter.Matches(r.Name)).ToList();
        }
        if (ct.IsCancellationRequested && returnPartialOnCancel)
            return new ForensicScanResult(remnants, 0, 0, 0, Cancelled: true);

        var carved = FileCarver.CarveStream(stream, totalBytes, skipByteOffset: null, startOffset: 0, maxBytes: maxBytes,
            progress: progress, ct: ct, returnPartialOnCancel: returnPartialOnCancel, filter: filter);

        // Deduplica: se um remnant com nome original ja aponta para o mesmo ByteOffset, mantem o nome original!
        var namedOffsets = new HashSet<long>();
        var merged = new List<DeletedFile>(remnants.Count + carved.Files.Count);
        foreach (var r in remnants)
        {
            if (r.ByteOffset is { } off) namedOffsets.Add(off);
            merged.Add(r);
        }
        foreach (var c in carved.Files)
        {
            if (c.ByteOffset is { } off && namedOffsets.Contains(off)) continue;
            merged.Add(c);
        }

        return new ForensicScanResult(merged, carved.BytesScanned, carved.ZeroSectors, carved.TotalSectors, carved.Cancelled);
    }

    static string BuildFolder(RemnantRec r, Dictionary<long, RemnantRec> dirs)
    {
        var parts = new List<string>();
        var parent = r.ParentRecord;
        var guard = 0;
        while (parent > 5 && guard++ < 32 && dirs.TryGetValue(parent, out var d) && d.Name is not null)
        {
            parts.Add(d.Name);
            parent = d.ParentRecord;
        }
        parts.Reverse();
        return parts.Count == 0 ? "_formatado-ntfs" : @"_formatado-ntfs\" + string.Join('\\', parts);
    }

    static RemnantRec? ParseValidMft(byte[] r, long totalClusters)
    {
        int usaOff = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(4, 2));
        int usaCount = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6, 2));
        if (usaCount != 3 || usaOff < 0x2A || usaOff + usaCount * 2 > 510) return null;

        // Valida e aplica Update Sequence Array (prova que e um registro MFT real, nao ruido aleatorio)
        for (var i = 1; i < usaCount; i++)
        {
            var end = i * 512 - 2;
            if (r[end] != r[usaOff] || r[end + 1] != r[usaOff + 1]) return null;
            r[end] = r[usaOff + 2 * i];
            r[end + 1] = r[usaOff + 2 * i + 1];
        }

        if ((BinaryPrimitives.ReadInt64LittleEndian(r.AsSpan(0x20, 8)) & 0xFFFFFFFFFFFF) != 0) return null;
        int firstAttr = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(0x14, 2));
        if (firstAttr < 0x30 || firstAttr >= RecordSize - 24) return null;

        var rec = new RemnantRec
        {
            Sequence = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(0x10, 2)),
            Flags = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(0x16, 2)),
            Number = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(0x2C, 4)),
        };

        for (int p = firstAttr; p + 24 <= RecordSize;)
        {
            var type = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(p, 4));
            var length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(p + 4, 4)), int.MaxValue);
            if (type == 0xFFFFFFFF || length < 24 || length > RecordSize - p) break;
            var resident = r[p + 8] == 0;
            var named = r[p + 9] != 0;
            var valLen = resident ? (long)BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(p + 0x10, 4)) : 0;
            var valOff = resident ? p + BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(p + 0x14, 2)) : 0;
            var valid = !resident || valOff + valLen <= p + length;

            if (type == 0x10 && resident && valid && valLen >= 16)
            {
                var ft = BinaryPrimitives.ReadInt64LittleEndian(r.AsSpan(valOff + 8, 8));
                if (ft > 0 && ft < DateTime.MaxValue.ToFileTimeUtc()) rec.Modified = DateTime.FromFileTimeUtc(ft);
            }
            else if (type == 0x30 && resident && valid && valLen >= 0x42 && 0x42 + r[valOff + 0x40] * 2 <= valLen)
            {
                var rank = r[valOff + 0x41] switch { 1 or 3 => 3, 0 => 2, _ => 1 };
                if (rank > rec.NameRank)
                {
                    rec.NameRank = rank;
                    rec.ParentRecord = BinaryPrimitives.ReadInt64LittleEndian(r.AsSpan(valOff, 8)) & 0xFFFFFFFFFFFF;
                    rec.Name = Encoding.Unicode.GetString(r, valOff + 0x42, r[valOff + 0x40] * 2);
                }
            }
            else if (type == 0x80 && !named && valid)
            {
                rec.DataFlags = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(p + 12, 2));
                if (resident)
                {
                    rec.Resident = r.AsSpan(valOff, (int)valLen).ToArray();
                    rec.Size = rec.Initialized = valLen;
                }
                else if (length >= 0x40)
                {
                    int runsAt = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(p + 0x20, 2));
                    long size = BinaryPrimitives.ReadInt64LittleEndian(r.AsSpan(p + 0x30, 8));
                    long init = BinaryPrimitives.ReadInt64LittleEndian(r.AsSpan(p + 0x38, 8));
                    if (runsAt < length && size is > 0 and <= (1L << 38))
                    {
                        rec.Runs = DecodeRuns(r, p + runsAt, p + length, totalClusters);
                        rec.Size = size;
                        rec.Initialized = Math.Clamp(init, 0, size);
                    }
                }
            }
            p += length;
        }
        return rec;
    }

    static List<Run> DecodeRuns(byte[] r, int pos, int end, long totalClusters)
    {
        var runs = new List<Run>();
        long lcn = 0, total = 0;
        while (pos < end && r[pos] != 0)
        {
            int lenBytes = r[pos] & 0x0F, offBytes = r[pos] >> 4;
            pos++;
            if (lenBytes is 0 or > 8 || offBytes > 8 || pos + lenBytes + offBytes > end) break;
            long len = 0;
            for (var i = 0; i < lenBytes; i++) len |= (long)r[pos + i] << (8 * i);
            pos += lenBytes;
            long delta = 0;
            for (var i = 0; i < offBytes; i++) delta |= (long)r[pos + i] << (8 * i);
            if (offBytes is > 0 and < 8 && (r[pos + offBytes - 1] & 0x80) != 0) delta |= -1L << (8 * offBytes);
            pos += offBytes;
            if (len <= 0 || len > totalClusters - total) break;
            total += len;
            if (offBytes == 0) runs.Add(new(-1, len));
            else
            {
                lcn += delta;
                if (lcn < 0 || lcn > totalClusters - len) break;
                runs.Add(new(lcn, len));
            }
        }
        return runs;
    }
}
