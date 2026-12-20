using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Vazante.Core;

/// <param name="Lcn">-1 = trecho esparso (zeros).</param>
public readonly record struct Run(long Lcn, long Clusters);

public enum Recoverability { Good, Partial, Lost }

public enum RecoverySource { Ntfs, Carved, Fat32, ExFat, ShadowCopy, Formatted }

public sealed record DeletedFile(long Record, string Name, string Folder, long Size, long Initialized, DateTime? ModifiedUtc,
    byte[]? Resident, IReadOnlyList<Run> Runs, Recoverability State,
    bool TrimZeroed = false, RecoverySource SourceKind = RecoverySource.Ntfs, string? DirectPath = null, long? ByteOffset = null);

/// <summary>Leitura alinhada em setor (exigencia do volume bruto) sobre qualquer stream ou volume Win32.</summary>
public sealed class AlignedStream(Stream inner, int sector = 4096, long? knownLength = null) : Stream
{
    long position;

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (count <= 0 || position < 0) return 0;
        if (knownLength is > 0 && position >= knownLength.Value) return 0;
        var effCount = knownLength is > 0 ? (int)Math.Min(count, knownLength.Value - position) : count;
        var start = position / sector * sector;
        var end = (position + effCount + sector - 1) / sector * sector;
        if (knownLength is > 0 && end > knownLength.Value)
        {
            // Alinha ao setor fisico de 512 B quando o fim da particao nao e multiplo de 4096 B.
            var end512 = (knownLength.Value / 512) * 512;
            if (end512 > start) end = end512;
        }
        var length = (int)(end - start);
        if (length <= 0) return 0;
        // Caminho rapido zero-copy: quando posicao e tamanho ja estao alinhados ao setor (ex.: blocos de 8 MB do FileCarver).
        if (start == position && length == effCount)
        {
            inner.Position = start;
            var directGot = 0;
            while (directGot < length && inner.Read(buffer, offset + directGot, length - directGot) is var n and > 0)
            {
                directGot += n;
                if (n % 512 != 0) break;
            }
            position += directGot;
            return directGot;
        }
        var block = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            inner.Position = start;
            var got = 0;
            // Cada pedido ao volume continua alinhado, mesmo apos uma leitura curta.
            while (got < length && inner.Read(block, got, length - got) is var n and > 0)
            {
                got += n;
                if (n % 512 != 0) break;
            }
            var skip = (int)(position - start);
            var usable = Math.Clamp(got - skip, 0, effCount);
            Array.Copy(block, skip, buffer, offset, usable);
            position += usable;
            return usable;
        }
        finally { ArrayPool<byte>.Shared.Return(block); }
    }

    public override long Position { get => position; set => position = value; }
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length
    {
        get
        {
            if (knownLength is > 0) return knownLength.Value;
            try { return inner.Length; }
            catch (Exception e) when (e is IOException or NotSupportedException) { return 0; }
        }
    }
    public override long Seek(long offset, SeekOrigin origin) => origin switch
    {
        SeekOrigin.Begin => position = offset,
        SeekOrigin.Current => position += offset,
        _ => position = Length + offset,
    };
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// Parser NTFS somente leitura sobre um stream (volume bruto ou imagem). Tudo que vem do disco e tratado como hostil.
/// Segue $ATTRIBUTE_LIST (0x20) para $MFT e arquivos fragmentados em registros de extensao (com teto de seguranca),
/// e detecta primeiro cluster totalmente zerado (sinal tipico de TRIM em SSD).
/// </summary>
public sealed class NtfsParser : IVolumeParser
{
    const uint StandardInfo = 0x10, AttributeList = 0x20, FileName = 0x30, Data = 0x80;
    const int Stride = 512, MaxExtensions = 64;

    readonly Stream volume;
    readonly int recordSize;
    readonly long totalClusters, mftLcn;
    readonly int bitmapPage;
    readonly Dictionary<long, byte[]?> pages = [];
    DataAttribute? bitmap;

    public int ClusterSize { get; }
    public long TotalClusters => totalClusters;
    public bool? IsByteAllocated(long byteOffset) => byteOffset < 0 ? null : IsAllocated(byteOffset / ClusterSize);
    public long ClusterToByteOffset(long lcn) => lcn < 0 ? -1L : lcn * ClusterSize;

    public long SkipAllocatedBytes(long byteOffset, long limit)
    {
        if (byteOffset < 0 || byteOffset >= limit) return Math.Min(limit, Math.Max(0, byteOffset));
        var lcn = byteOffset / ClusterSize;
        var maxLcn = Math.Min(totalClusters, (limit + ClusterSize - 1) / ClusterSize);
        if (lcn >= maxLcn || IsAllocated(lcn) != true) return byteOffset;
        while (lcn < maxLcn && IsAllocated(lcn) == true) lcn++;
        return Math.Min(limit, lcn * ClusterSize);
    }

    public static bool IsNtfsBoot(ReadOnlySpan<byte> boot) =>
        boot.Length >= 11 && boot[3] == (byte)'N' && boot[4] == (byte)'T' && boot[5] == (byte)'F' && boot[6] == (byte)'S'
        && boot[7] == (byte)' ' && boot[8] == (byte)' ' && boot[9] == (byte)' ' && boot[10] == (byte)' ';

    sealed record DataAttribute(byte[]? Resident, List<Run> Runs, long StartVcn, long Size, long Initialized, ushort Flags);

    sealed class MftRecord
    {
        public ushort Sequence, Flags;
        public long BaseRecord;
        public long ParentRecord;
        public ushort ParentSequence;
        public string? Name;
        public int NameRank;
        public DateTime? Modified;
        public DataAttribute? Data;
        public List<DataAttribute>? ExtraData;
        public byte[]? AttrListResident;
        public List<Run>? AttrListRuns;
        public long AttrListSize;
        public bool InUse => (Flags & 1) != 0;
        public bool IsDirectory => (Flags & 2) != 0;
    }

    /// <param name="bitmapPage">Bytes do $Bitmap lidos por vez (no maximo 256 paginas em memoria).</param>
    public NtfsParser(Stream volume, int bitmapPage = 64 << 10)
    {
        this.volume = volume;
        this.bitmapPage = bitmapPage;
        var boot = new byte[512];
        volume.Position = 0;
        if (volume.ReadAtLeast(boot, boot.Length, throwOnEndOfStream: false) < boot.Length || Encoding.ASCII.GetString(boot, 3, 8) != "NTFS    ")
            throw new InvalidDataException("o volume nao e NTFS");
        int sector = U16(boot, 0x0B);
        int perCluster = boot[0x0D] <= 128 ? boot[0x0D] : 1 << Math.Min(256 - boot[0x0D], 30);
        var cluster = (long)sector * perCluster;
        var code = (sbyte)boot[0x40];
        var record = code > 0 ? code * cluster : 1L << Math.Min(-code, 30);
        if (sector is not (512 or 1024 or 2048 or 4096) || cluster is < 512 or > 2 << 20 || record is < 512 or > 4096 || record % Stride != 0)
            throw new InvalidDataException("setor de boot NTFS invalido");
        ClusterSize = (int)cluster;
        recordSize = (int)record;
        totalClusters = I64(boot, 0x28) / perCluster;
        mftLcn = I64(boot, 0x30);
        if (totalClusters <= 0 || totalClusters > long.MaxValue / cluster || mftLcn <= 0 || mftLcn >= totalClusters)
            throw new InvalidDataException("setor de boot NTFS invalido");
    }

    static ushort U16(byte[] b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
    static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
    static long I64(byte[] b, int o) => BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(o));

    static DateTime? Time(long fileTime) =>
        fileTime > 0 && fileTime < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(fileTime) : null;

    /// <summary>
    /// Cluster marcado como ocupado no $Bitmap (reaproveitado por outro arquivo). Null = nao deu para ler o
    /// bitmap: quem chama nao pode tratar como livre.
    /// </summary>
    public bool? IsAllocated(long lcn)
    {
        if (bitmap is null || lcn < 0) return null;
        var offset = lcn / 8;
        var page = bitmap.Resident;
        long start = 0;
        if (page is null)
        {
            if (offset >= bitmap.Size) return null;
            start = offset / bitmapPage * bitmapPage;
            if (!pages.TryGetValue(start, out page))
            {
                var buffer = new byte[Math.Min(bitmapPage, bitmap.Size - start)];
                page = ReadRuns(bitmap.Runs, start, buffer, buffer.Length) ? buffer : null;
                if (pages.Count >= 256) pages.Clear();
                pages[start] = page;
            }
        }
        if (page is null || offset - start >= page.Length) return null;
        return (page[offset - start] & (1 << (int)(lcn % 8))) != 0;
    }

    public bool ReadCluster(long lcn, byte[] buffer) => ReadClusters(lcn, 1, buffer);

    public bool ReadClusters(long startLcn, int count, byte[] buffer)
    {
        if (count <= 0) return true;
        if (startLcn < 0 || startLcn + count > totalClusters) return false;
        var total = count * ClusterSize;
        if (buffer.Length < total) return false;
        try
        {
            volume.Position = startLcn * ClusterSize;
            return volume.ReadAtLeast(buffer.AsSpan(0, total), total, throwOnEndOfStream: false) == total;
        }
        catch (Exception e) when (e is IOException or ArgumentException) { return false; }
    }

    /// <summary>Le um trecho logico descrito por runs; o que nao puder ser lido fica zerado e devolve false.</summary>
    bool ReadRuns(IReadOnlyList<Run> runs, long offset, byte[] buffer, int count)
    {
        Array.Clear(buffer, 0, count);
        long start = 0;
        var got = 0;
        foreach (var run in runs)
        {
            var length = run.Clusters * ClusterSize;
            var from = Math.Max(offset, start);
            var to = Math.Min(offset + count, start + length);
            if (run.Lcn >= 0 && from < to)
            {
                try
                {
                    volume.Position = run.Lcn * ClusterSize + (from - start);
                    got += volume.ReadAtLeast(buffer.AsSpan((int)(from - offset), (int)(to - from)), (int)(to - from), throwOnEndOfStream: false);
                }
                catch (Exception e) when (e is IOException or ArgumentException) { } // posicao absurda de imagem hostil
            }
            start += length;
            if (start >= offset + count) break;
        }
        return got == count;
    }

    List<Run> DecodeRuns(byte[] r, int pos, int end)
    {
        var runs = new List<Run>();
        long lcn = 0, total = 0;
        while (pos < end && r[pos] != 0)
        {
            int lengthBytes = r[pos] & 0x0F, offsetBytes = r[pos] >> 4;
            pos++;
            if (lengthBytes is 0 or > 8 || offsetBytes > 8 || pos + lengthBytes + offsetBytes > end) break;
            long length = 0;
            for (var i = 0; i < lengthBytes; i++) length |= (long)r[pos + i] << (8 * i);
            pos += lengthBytes;
            long delta = 0;
            for (var i = 0; i < offsetBytes; i++) delta |= (long)r[pos + i] << (8 * i);
            if (offsetBytes is > 0 and < 8 && (r[pos + offsetBytes - 1] & 0x80) != 0) delta |= -1L << (8 * offsetBytes);
            pos += offsetBytes;
            if (length <= 0 || length > totalClusters - total) break;
            total += length;
            if (offsetBytes == 0) runs.Add(new(-1, length));
            else
            {
                lcn += delta;
                if (lcn < 0 || lcn > totalClusters - length) break;
                runs.Add(new(lcn, length));
            }
        }
        return runs;
    }

    MftRecord? ParseRecord(byte[] r, bool allowExtension = false)
    {
        if (r[0] != 'F' || r[1] != 'I' || r[2] != 'L' || r[3] != 'E') return null;
        int usaOffset = U16(r, 4), usaCount = U16(r, 6);
        if (usaCount != recordSize / Stride + 1 || usaOffset + usaCount * 2 > Stride - 2) return null;
        for (var i = 1; i < usaCount; i++)
        {
            var end = i * Stride - 2;
            if (r[end] != r[usaOffset] || r[end + 1] != r[usaOffset + 1]) return null; // escrita rasgada
            r[end] = r[usaOffset + 2 * i];
            r[end + 1] = r[usaOffset + 2 * i + 1];
        }
        var baseRef = I64(r, 0x20) & 0xFFFFFFFFFFFF;
        if (!allowExtension && baseRef != 0) return null; // registro de extensao
        var record = new MftRecord { Sequence = U16(r, 0x10), Flags = U16(r, 0x16), BaseRecord = baseRef };
        for (int p = U16(r, 0x14); p + 24 <= recordSize;)
        {
            var type = U32(r, p);
            var length = (int)Math.Min(U32(r, p + 4), int.MaxValue);
            if (type == 0xFFFFFFFF || length < 24 || length > recordSize - p) break;
            var resident = r[p + 8] == 0;
            var named = r[p + 9] != 0;
            var valueLength = resident ? (long)U32(r, p + 0x10) : 0;
            var value = resident ? p + U16(r, p + 0x14) : 0;
            var valid = !resident || value + valueLength <= p + length;
            if (type == StandardInfo && resident && valid && valueLength >= 16) record.Modified = Time(I64(r, value + 8));
            else if (type == AttributeList && valid)
            {
                if (resident && valueLength <= 65536)
                {
                    record.AttrListResident = r.AsSpan(value, (int)valueLength).ToArray();
                    record.AttrListSize = valueLength;
                }
                else if (!resident && length >= 0x40)
                {
                    int runsAt = U16(r, p + 0x20);
                    long size = I64(r, p + 0x30);
                    if (runsAt < length && size is > 0 and <= 65536)
                    {
                        record.AttrListRuns = DecodeRuns(r, p + runsAt, p + length);
                        record.AttrListSize = size;
                    }
                }
            }
            else if (type == FileName && resident && valid && valueLength >= 0x42 && 0x42 + r[value + 0x40] * 2 <= valueLength)
            {
                // Win32 (1) e Win32+DOS (3) ganham de POSIX (0), que ganha do nome curto DOS (2).
                var rank = r[value + 0x41] switch { 1 or 3 => 3, 0 => 2, _ => 1 };
                if (rank > record.NameRank)
                {
                    var parent = I64(r, value);
                    record.NameRank = rank;
                    record.ParentRecord = parent & 0xFFFFFFFFFFFF;
                    record.ParentSequence = (ushort)(parent >>> 48);
                    record.Name = Encoding.Unicode.GetString(r, value + 0x42, r[value + 0x40] * 2);
                }
            }
            else if (type == Data && !named && valid)
            {
                var flags = U16(r, p + 12);
                DataAttribute? attr = null;
                if (resident)
                    attr = new(r.AsSpan(value, (int)valueLength).ToArray(), [], 0, valueLength, valueLength, flags);
                else if (length >= 0x40)
                {
                    var startVcn = I64(r, p + 0x10);
                    int runsAt = U16(r, p + 0x20);
                    long size = I64(r, p + 0x30), initialized = I64(r, p + 0x38);
                    if (runsAt < length && size >= 0)
                        attr = new(null, DecodeRuns(r, p + runsAt, p + length), startVcn, size, Math.Clamp(initialized, 0, size), flags);
                }
                if (attr is not null)
                {
                    if (record.Data is null) record.Data = attr;
                    else (record.ExtraData ??= []).Add(attr);
                }
            }
            p += length;
        }
        return record;
    }

    byte[]? ReadAttributeListBytes(MftRecord record)
    {
        if (record.AttrListResident is not null) return record.AttrListResident;
        if (record.AttrListRuns is null || record.AttrListSize <= 0 || record.AttrListSize > 65536) return null;
        var buf = new byte[(int)record.AttrListSize];
        return ReadRuns(record.AttrListRuns, 0, buf, buf.Length) ? buf : null;
    }

    static List<long> ParseDataExtensions(byte[] listBytes, long ownerRecord)
    {
        var refs = new List<long>();
        var seen = new HashSet<long> { ownerRecord };
        for (var pos = 0; pos + 26 <= listBytes.Length;)
        {
            var type = U32(listBytes, pos);
            var recLen = U16(listBytes, pos + 4);
            if (recLen < 26 || pos + recLen > listBytes.Length) break;
            var nameLen = listBytes[pos + 6];
            if (type == Data && nameLen == 0)
            {
                var fileRef = I64(listBytes, pos + 16) & 0xFFFFFFFFFFFF;
                if (fileRef > 0 && seen.Add(fileRef))
                {
                    refs.Add(fileRef);
                    if (refs.Count >= MaxExtensions) break;
                }
            }
            pos += recLen;
        }
        return refs;
    }

    DataAttribute? ResolveData(IReadOnlyList<Run> mft, long mftRecords, long ownerNumber, MftRecord record)
    {
        var extents = new List<DataAttribute>();
        if (record.Data is not null) extents.Add(record.Data);
        if (record.ExtraData is not null) extents.AddRange(record.ExtraData);

        if (ReadAttributeListBytes(record) is { } listBytes)
        {
            var extBuf = new byte[recordSize];
            foreach (var extNum in ParseDataExtensions(listBytes, ownerNumber))
            {
                if (extNum >= mftRecords) continue;
                if (!ReadRuns(mft, extNum * recordSize, extBuf, recordSize)) continue;
                if (ParseRecord(extBuf, allowExtension: true) is not { } ext || ext.BaseRecord != ownerNumber) continue;
                if (ext.Data is not null) extents.Add(ext.Data);
                if (ext.ExtraData is not null) extents.AddRange(ext.ExtraData);
            }
        }

        if (extents.Count == 0) return null;
        if (extents.Count == 1) return extents[0];
        if (extents.Any(e => e.Resident is not null)) return extents.First(e => e.Resident is not null);

        extents.Sort((a, b) => a.StartVcn.CompareTo(b.StartVcn));
        var primary = extents[0];
        var merged = new List<Run>();
        long expectedVcn = primary.StartVcn;
        ushort flags = primary.Flags;
        foreach (var e in extents)
        {
            flags |= e.Flags;
            if (e.StartVcn > expectedVcn)
            {
                // Lacuna entre extensoes: nao inventa clusters; mantem parcial via cobertura menor.
                merged.Add(new(-1, e.StartVcn - expectedVcn));
                expectedVcn = e.StartVcn;
            }
            else if (e.StartVcn < expectedVcn) continue;
            merged.AddRange(e.Runs);
            expectedVcn += e.Runs.Sum(r => r.Clusters);
        }
        return new(null, merged, primary.StartVcn, primary.Size, primary.Initialized, flags);
    }

    MftRecord? ReadRecord(IReadOnlyList<Run> mft, long number)
    {
        var buffer = new byte[recordSize];
        ReadRuns(mft, number * recordSize, buffer, recordSize);
        return ParseRecord(buffer);
    }

    public IReadOnlyList<DeletedFile> ScanDeleted(IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var first = new byte[recordSize];
        ReadRuns([new(mftLcn, Math.Min(totalClusters - mftLcn, (recordSize + ClusterSize - 1) / ClusterSize))], 0, first, recordSize);
        var mftRecord = ParseRecord(first);
        var mftData = mftRecord?.Data;
        if (mftRecord is null || mftData is null || mftData.Runs.Count == 0) throw new InvalidDataException("$MFT ilegivel");
        // Se a propria $MFT usa $ATTRIBUTE_LIST, completa os demais fragmentos antes de varrer.
        if (mftRecord.AttrListResident is not null || mftRecord.AttrListRuns is not null)
        {
            var initialCap = Math.Clamp(mftData.Runs.Sum(r => r.Clusters) * ClusterSize / recordSize, 1, 1 << 24);
            mftData = ResolveData(mftData.Runs, initialCap, 0, mftRecord) ?? mftData;
        }
        var mft = mftData.Runs;
        // Teto contra imagem hostil: 16 milhoes de registros ja sao 16 GB de $MFT.
        var records = Math.Clamp(Math.Min(mftData.Size, mft.Sum(r => r.Clusters) * ClusterSize) / recordSize, 0, 1 << 24);

        pages.Clear();
        bitmap = ReadRecord(mft, 6)?.Data is { StartVcn: 0 } map && (map.Flags & 0x4001) == 0 ? map : null;

        var directories = new Dictionary<long, MftRecord>();
        var deleted = new List<(long Number, MftRecord Record)>();
        var chunk = new byte[(1 << 20) / recordSize * recordSize];
        var one = new byte[recordSize];
        for (long number = 0; number < records;)
        {
            ct.ThrowIfCancellationRequested();
            var count = (int)Math.Min(chunk.Length / recordSize, records - number);
            ReadRuns(mft, number * recordSize, chunk, count * recordSize);
            for (var i = 0; i < count; i++, number++)
            {
                Array.Copy(chunk, i * recordSize, one, 0, recordSize);
                if (ParseRecord(one) is not { Name: not null } record) continue;
                if (record.IsDirectory) directories[number] = record;
                else if (!record.InUse && number >= 16) deleted.Add((number, record));
            }
            progress?.Report(number);
        }

        var probe = new byte[ClusterSize];
        return deleted.Select(x => Describe(x.Number, x.Record, directories, mft, records, probe)).ToList();
    }

    DeletedFile Describe(long number, MftRecord r, Dictionary<long, MftRecord> directories, IReadOnlyList<Run> mft, long records, byte[] probe)
    {
        var parts = new List<string>();
        var (parent, sequence) = (r.ParentRecord, r.ParentSequence);
        while (parent != 5 && parts.Count < 64)
        {
            // Ao apagar, o NTFS soma 1 na sequencia do registro.
            if (!directories.TryGetValue(parent, out var d) || (d.Sequence != sequence && (d.InUse || d.Sequence != (ushort)(sequence + 1))))
            {
                parts.Add("_sem-pasta");
                break;
            }
            parts.Add(d.Name!);
            (parent, sequence) = (d.ParentRecord, d.ParentSequence);
        }
        parts.Reverse();
        var data = (r.AttrListResident is not null || r.AttrListRuns is not null || r.ExtraData is not null)
            ? ResolveData(mft, records, number, r)
            : r.Data;
        var state = Assess(data);
        var trimZeroed = state != Recoverability.Lost && IsFirstClusterZeroed(data, probe);
        return new(number, r.Name!, string.Join('\\', parts), data?.Size ?? 0, data?.Initialized ?? 0, r.Modified,
            data?.Resident, data?.Runs ?? [], state, TrimZeroed: trimZeroed, SourceKind: RecoverySource.Ntfs);
    }

    bool IsFirstClusterZeroed(DataAttribute? data, byte[] probe)
    {
        if (data is null || data.Resident is not null || data.Size == 0 || data.Initialized == 0) return false;
        var first = data.Runs.FirstOrDefault(r => r.Lcn >= 0 && r.Clusters > 0);
        if (first.Clusters == 0 || !ReadCluster(first.Lcn, probe)) return false;
        var check = (int)Math.Min(probe.Length, Math.Min(data.Size, data.Initialized));
        for (var i = 0; i < check; i++)
            if (probe[i] != 0) return false;
        return check > 0;
    }

    Recoverability Assess(DataAttribute? data)
    {
        if (data is null || (data.Flags & 0x4001) != 0) return Recoverability.Lost; // comprimido ou cifrado
        if (data.Resident is not null || data.Size == 0) return Recoverability.Good;
        var needed = data.Size / ClusterSize + (data.Size % ClusterSize == 0 ? 0 : 1);
        long covered = 0, reused = 0;
        foreach (var run in data.Runs)
        {
            var take = Math.Min(run.Clusters, needed - covered);
            if (run.Lcn >= 0)
                for (long i = 0; i < take; i++)
                {
                    // Sem bitmap nao ha como saber de quem e o conteudo: recusa.
                    if (IsAllocated(run.Lcn + i) is not { } used) return Recoverability.Lost;
                    if (used) reused++;
                }
            covered += take;
            if (covered >= needed) break;
        }
        if (covered == 0 || reused == needed) return Recoverability.Lost;
        return reused > 0 || covered < needed || data.StartVcn != 0 ? Recoverability.Partial : Recoverability.Good;
    }
}
