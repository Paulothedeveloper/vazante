using System.Buffers.Binary;
using System.Text;

namespace Vazante.Core;

/// <summary>Interface comum somente leitura para volumes NTFS, FAT32 e exFAT.</summary>
public interface IVolumeParser
{
    int ClusterSize { get; }
    long TotalClusters { get; }
    bool? IsAllocated(long lcn);
    /// <summary>Indica se um offset em bytes dentro do volume pertence a um cluster atualmente alocado.</summary>
    bool? IsByteAllocated(long byteOffset);
    /// <summary>Avanca por clusters inteiros alocados no bitmap/FAT a partir de byteOffset (evita ler setores ocupados).</summary>
    long SkipAllocatedBytes(long byteOffset, long limit);
    /// <summary>Converte numero de cluster (LCN) no offset fisico real em bytes dentro do volume (respeitando heap/data start).</summary>
    long ClusterToByteOffset(long lcn);
    bool ReadCluster(long lcn, byte[] buffer);
    /// <summary>Le multiplos clusters contiguos em uma unica chamada sequencial ao volume (ate 4 MB).</summary>
    bool ReadClusters(long startLcn, int count, byte[] buffer);
    IReadOnlyList<DeletedFile> ScanDeleted(IProgress<long>? progress = null, CancellationToken ct = default);
}

/// <summary>
/// Parser FAT32 somente leitura (pen drives e cartoes SD). Trata entradas apagadas (0xE5), reconstroi LFN
/// quando disponivel e verifica na tabela FAT se os clusters ainda estao livres.
/// </summary>
public sealed class Fat32Parser : IVolumeParser
{
    const int MaxDirs = 4096;
    readonly Stream volume;
    readonly int bytesPerSector, sectorsPerCluster;
    readonly long fatStartBytes, dataStartBytes, totalClusters, fatEntries;
    readonly uint rootCluster;
    const int FatPageBytes = 65536;
    readonly Dictionary<long, byte[]> fatPages = [];

    public int ClusterSize { get; }
    public long TotalClusters => totalClusters;

    public static bool IsFat32Boot(ReadOnlySpan<byte> boot) =>
        boot.Length >= 512 && boot[510] == 0x55 && boot[511] == 0xAA
        && boot.Slice(0x52, 8).SequenceEqual("FAT32   "u8);

    public Fat32Parser(Stream volume)
    {
        this.volume = volume;
        var boot = new byte[512];
        volume.Position = 0;
        if (volume.ReadAtLeast(boot, 512, throwOnEndOfStream: false) < 512 || !IsFat32Boot(boot))
            throw new InvalidDataException("o volume nao e FAT32");

        bytesPerSector = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(11));
        sectorsPerCluster = boot[13];
        int reserved = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(14));
        int fatCount = boot[16];
        uint totalSectors = BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(32));
        uint fatSizeSectors = BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(36));
        rootCluster = BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(44));

        if (bytesPerSector is not (512 or 1024 or 2048 or 4096) || sectorsPerCluster == 0
            || fatCount is < 1 or > 4 || fatSizeSectors == 0 || rootCluster < 2)
            throw new InvalidDataException("setor de boot FAT32 invalido");

        ClusterSize = bytesPerSector * sectorsPerCluster;
        if (ClusterSize is < 512 or > 1 << 20) throw new InvalidDataException("cluster FAT32 invalido");
        var dataStartSector = (long)reserved + (long)fatCount * fatSizeSectors;
        if (totalSectors <= dataStartSector) throw new InvalidDataException("geometria FAT32 invalida");

        fatStartBytes = (long)reserved * bytesPerSector;
        dataStartBytes = dataStartSector * bytesPerSector;
        totalClusters = (totalSectors - dataStartSector) / sectorsPerCluster;
        fatEntries = (long)fatSizeSectors * bytesPerSector / 4;
    }

    uint ReadFatEntry(long cluster)
    {
        if (cluster < 2 || cluster >= fatEntries) return 0x0FFFFFFF;
        var bytePos = cluster * 4;
        var pageKey = bytePos / FatPageBytes;
        try
        {
            if (!fatPages.TryGetValue(pageKey, out var page))
            {
                var pageStart = pageKey * FatPageBytes;
                var want = (int)Math.Min(FatPageBytes, fatEntries * 4 - pageStart);
                if (want < 4) return 0x0FFFFFFF;
                page = new byte[want];
                volume.Position = fatStartBytes + pageStart;
                var got = volume.ReadAtLeast(page.AsSpan(0, want), want, throwOnEndOfStream: false);
                if (got < 4) return 0x0FFFFFFF;
                if (got < want) page = page[..got];
                if (fatPages.Count >= 128) fatPages.Clear();
                fatPages[pageKey] = page;
            }
            var off = (int)(bytePos - pageKey * FatPageBytes);
            if (off + 4 > page.Length) return 0x0FFFFFFF;
            return BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(off, 4)) & 0x0FFFFFFF;
        }
        catch (Exception e) when (e is IOException or ArgumentException) { return 0x0FFFFFFF; }
    }

    public bool? IsAllocated(long lcn)
    {
        if (lcn < 2 || lcn >= totalClusters + 2) return null;
        return ReadFatEntry(lcn) != 0;
    }

    public bool? IsByteAllocated(long byteOffset)
    {
        if (byteOffset < dataStartBytes) return true;
        return IsAllocated(2 + (byteOffset - dataStartBytes) / ClusterSize);
    }

    public long ClusterToByteOffset(long lcn) => lcn < 2 ? -1L : dataStartBytes + (lcn - 2) * ClusterSize;

    public long SkipAllocatedBytes(long byteOffset, long limit)
    {
        var pos = byteOffset < dataStartBytes ? dataStartBytes : byteOffset;
        if (pos >= limit) return limit;
        var lcn = 2 + (pos - dataStartBytes) / ClusterSize;
        var maxLcn = Math.Min(totalClusters + 2, 2 + (limit - dataStartBytes + ClusterSize - 1) / ClusterSize);
        if (lcn < 2 || lcn >= maxLcn || IsAllocated(lcn) != true) return pos;
        while (lcn < maxLcn && IsAllocated(lcn) == true) lcn++;
        var next = dataStartBytes + (lcn - 2) * ClusterSize;
        return Math.Min(limit, next);
    }

    public bool ReadCluster(long lcn, byte[] buffer) => ReadClusters(lcn, 1, buffer);

    public bool ReadClusters(long startLcn, int count, byte[] buffer)
    {
        if (count <= 0) return true;
        if (startLcn < 2 || startLcn + count > totalClusters + 2) return false;
        var total = count * ClusterSize;
        if (buffer.Length < total) return false;
        try
        {
            volume.Position = dataStartBytes + (startLcn - 2) * ClusterSize;
            return volume.ReadAtLeast(buffer.AsSpan(0, total), total, throwOnEndOfStream: false) == total;
        }
        catch (Exception e) when (e is IOException or ArgumentException) { return false; }
    }

    public IReadOnlyList<DeletedFile> ScanDeleted(IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var results = new List<DeletedFile>();
        var queue = new Queue<(uint Cluster, string Path, bool ParentDeleted)>();
        var visited = new HashSet<uint>();
        queue.Enqueue((rootCluster, "", false));
        var clusterBuf = new byte[ClusterSize];
        var probe = new byte[ClusterSize];
        long dirsRead = 0;

        while (queue.Count > 0 && visited.Count < MaxDirs)
        {
            ct.ThrowIfCancellationRequested();
            var (start, folder, parentDeleted) = queue.Dequeue();
            if (!visited.Add(start)) continue;
            dirsRead++;
            progress?.Report(dirsRead);

            var lfnParts = new List<string>();
            uint cur = start;
            var chainGuard = 0;
            // Pastas apagadas perdem a cadeia na FAT: lemos o primeiro cluster (e seguintes contiguos livres se houver entradas).
            var maxSteps = parentDeleted ? 8 : 4096;
            while (cur >= 2 && cur < 0x0FFFFFF8 && chainGuard++ < maxSteps)
            {
                ct.ThrowIfCancellationRequested();
                if (!ReadCluster(cur, clusterBuf)) break;

                for (var off = 0; off + 32 <= ClusterSize; off += 32)
                {
                    var first = clusterBuf[off];
                    if (first == 0x00) { cur = 0x0FFFFFFF; break; }
                    var attr = clusterBuf[off + 11];

                    // Entrada LFN (pode estar marcada com 0xE5 quando apagada)
                    if (attr == 0x0F)
                    {
                        lfnParts.Add(ExtractLfnChunk(clusterBuf.AsSpan(off, 32)));
                        continue;
                    }
                    if ((attr & 0x08) != 0) { lfnParts.Clear(); continue; } // Volume Label

                    uint hi = BinaryPrimitives.ReadUInt16LittleEndian(clusterBuf.AsSpan(off + 20));
                    uint lo = BinaryPrimitives.ReadUInt16LittleEndian(clusterBuf.AsSpan(off + 26));
                    uint firstCluster = (hi << 16) | lo;
                    long fileSize = BinaryPrimitives.ReadUInt32LittleEndian(clusterBuf.AsSpan(off + 28));
                    var isDir = (attr & 0x10) != 0;
                    var entryDeleted = first == 0xE5;

                    string name;
                    if (lfnParts.Count > 0)
                    {
                        lfnParts.Reverse();
                        name = string.Concat(lfnParts).TrimEnd('\0', '\uFFFF', ' ');
                        lfnParts.Clear();
                    }
                    else name = ExtractShortName(clusterBuf.AsSpan(off, 11), deleted: entryDeleted);

                    if (string.IsNullOrWhiteSpace(name) || name is "." or "..") continue;

                    var isDeleted = entryDeleted || parentDeleted;
                    if (isDir)
                    {
                        if (firstCluster >= 2 && firstCluster < totalClusters + 2 && !visited.Contains(firstCluster))
                            queue.Enqueue((firstCluster, folder.Length == 0 ? name : folder + "\\" + name, isDeleted));
                        continue;
                    }

                    if (!isDeleted) continue;

                    // Arquivo apagado diretamente (0xE5) ou herdado de pasta apagada
                    var modified = DosDateTime(
                        BinaryPrimitives.ReadUInt16LittleEndian(clusterBuf.AsSpan(off + 24)),
                        BinaryPrimitives.ReadUInt16LittleEndian(clusterBuf.AsSpan(off + 22)));
                    var needed = fileSize == 0 ? 0 : (fileSize + ClusterSize - 1) / ClusterSize;
                    var (state, trimZero) = AssessFatFile(firstCluster, fileSize, needed, probe);
                    var runs = firstCluster >= 2 && needed > 0 ? new List<Run> { new(firstCluster, needed) } : new List<Run>();
                    results.Add(new DeletedFile(
                        Record: ((long)cur << 16) | (uint)off,
                        Name: name,
                        Folder: folder,
                        Size: fileSize,
                        Initialized: fileSize,
                        ModifiedUtc: modified,
                        Resident: fileSize == 0 ? [] : null,
                        Runs: runs,
                        State: state,
                        TrimZeroed: trimZero,
                        SourceKind: RecoverySource.Fat32));
                }

                if (cur >= 0x0FFFFFF8) break;
                var next = ReadFatEntry(cur);
                if (next is >= 2 and < 0x0FFFFFF8) cur = next;
                else break;
            }
        }
        return results;
    }

    (Recoverability State, bool TrimZeroed) AssessFatFile(uint firstCluster, long size, long needed, byte[] probe)
    {
        if (size == 0) return (Recoverability.Good, false);
        if (firstCluster < 2 || firstCluster + needed > totalClusters + 2) return (Recoverability.Lost, false);
        long reused = 0;
        for (long i = 0; i < needed; i++)
            if (IsAllocated(firstCluster + i) != false) reused++;
        if (reused == needed) return (Recoverability.Lost, false);
        var state = reused > 0 ? Recoverability.Partial : Recoverability.Good;
        var zero = ReadCluster(firstCluster, probe) && IsZeroPrefix(probe, (int)Math.Min(size, probe.Length));
        return (state, zero);
    }

    static bool IsZeroPrefix(byte[] b, int len)
    {
        for (var i = 0; i < len; i++) if (b[i] != 0) return false;
        return len > 0;
    }

    static string ExtractLfnChunk(ReadOnlySpan<byte> e)
    {
        Span<char> chars = stackalloc char[13];
        for (var i = 0; i < 5; i++) chars[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(e.Slice(1 + i * 2, 2));
        for (var i = 0; i < 6; i++) chars[5 + i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(e.Slice(14 + i * 2, 2));
        for (var i = 0; i < 2; i++) chars[11 + i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(e.Slice(28 + i * 2, 2));
        var end = chars.IndexOf('\0');
        return new string(end >= 0 ? chars[..end] : chars);
    }

    static string ExtractShortName(ReadOnlySpan<byte> raw, bool deleted)
    {
        var stem = Encoding.ASCII.GetString(raw[..8]).TrimEnd(' ');
        if (deleted && stem.Length > 0) stem = "_" + stem[1..];
        var ext = Encoding.ASCII.GetString(raw.Slice(8, 3)).TrimEnd(' ');
        return ext.Length > 0 ? stem + "." + ext : stem;
    }

    static DateTime? DosDateTime(ushort date, ushort time)
    {
        if (date == 0) return null;
        try
        {
            var year = ((date >> 9) & 0x7F) + 1980;
            var month = (date >> 5) & 0x0F;
            var day = date & 0x1F;
            var hour = (time >> 11) & 0x1F;
            var min = (time >> 5) & 0x3F;
            var sec = (time & 0x1F) * 2;
            return new DateTime(year, month, day, hour, min, sec, DateTimeKind.Utc);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}

/// <summary>
/// Parser exFAT somente leitura (pen drives grandes, cartoes SDXC e HDs externos).
/// Le o Allocation Bitmap (0x81) e varre diretorios em busca de entradas apagadas (0x05 + 0x40 + 0x41).
/// </summary>
public sealed class ExFatParser : IVolumeParser
{
    const int MaxDirs = 4096;
    readonly Stream volume;
    readonly long fatOffsetBytes, heapOffsetBytes, totalClusters;
    readonly uint rootCluster;
    byte[]? allocBitmap;

    public int ClusterSize { get; }
    public long TotalClusters => totalClusters;
    public long HeapOffsetBytes => heapOffsetBytes;

    public static bool IsExFatBoot(ReadOnlySpan<byte> boot) =>
        boot.Length >= 512 && boot[510] == 0x55 && boot[511] == 0xAA
        && boot.Slice(3, 8).SequenceEqual("EXFAT   "u8);

    /// <summary>Tenta localizar o boot exFAT principal (setor 0) ou o Backup Boot Region oficial (setor 12, offset 6144; tecnica TestDisk).</summary>
    public static bool TryReadBoot(Stream volume, out byte[] boot)
    {
        boot = new byte[512];
        volume.Position = 0;
        if (volume.ReadAtLeast(boot, 512, throwOnEndOfStream: false) == 512 && IsExFatBoot(boot))
            return true;
        // Backup Boot Region oficial da especificacao exFAT (setor 12 = 12 * 512 = 6144 bytes)
        try
        {
            if (volume.Length >= 13 * 512)
            {
                volume.Position = 12 * 512;
                if (volume.ReadAtLeast(boot, 512, throwOnEndOfStream: false) == 512 && IsExFatBoot(boot))
                    return true;
            }
        }
        catch (Exception e) when (e is IOException or ArgumentException) { }
        return false;
    }

    public ExFatParser(Stream volume)
    {
        this.volume = volume;
        if (!TryReadBoot(volume, out var boot))
            throw new InvalidDataException("o volume nao e exFAT");

        int secShift = boot[108];
        int clusShift = boot[109];
        if (secShift is < 9 or > 12 || clusShift > 16 || secShift + clusShift > 25)
            throw new InvalidDataException("setor de boot exFAT invalido");

        var bytesPerSector = 1 << secShift;
        ClusterSize = 1 << (secShift + clusShift);
        uint fatOffSec = BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(80));
        uint heapOffSec = BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(88));
        uint clusterCount = BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(92));
        rootCluster = BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(96));

        if (clusterCount == 0 || rootCluster < 2 || rootCluster >= clusterCount + 2)
            throw new InvalidDataException("geometria exFAT invalida");

        fatOffsetBytes = (long)fatOffSec * bytesPerSector;
        heapOffsetBytes = (long)heapOffSec * bytesPerSector;
        totalClusters = clusterCount;
    }

    uint ReadFatEntry(long cluster)
    {
        if (cluster < 2 || cluster >= totalClusters + 2) return 0xFFFFFFFF;
        var buf = new byte[4];
        try
        {
            volume.Position = fatOffsetBytes + cluster * 4;
            return volume.ReadAtLeast(buf, 4, throwOnEndOfStream: false) == 4
                ? BinaryPrimitives.ReadUInt32LittleEndian(buf)
                : 0xFFFFFFFF;
        }
        catch (Exception e) when (e is IOException or ArgumentException) { return 0xFFFFFFFF; }
    }

    public bool? IsAllocated(long lcn)
    {
        if (lcn < 2 || lcn >= totalClusters + 2 || allocBitmap is null) return null;
        var idx = lcn - 2;
        var byteIdx = idx / 8;
        if (byteIdx >= allocBitmap.Length) return null;
        return (allocBitmap[byteIdx] & (1 << (int)(idx % 8))) != 0;
    }

    public bool? IsByteAllocated(long byteOffset)
    {
        if (byteOffset < heapOffsetBytes) return true;
        return IsAllocated(2 + (byteOffset - heapOffsetBytes) / ClusterSize);
    }

    public long ClusterToByteOffset(long lcn) => lcn < 2 ? -1L : heapOffsetBytes + (lcn - 2) * ClusterSize;

    public long SkipAllocatedBytes(long byteOffset, long limit)
    {
        var pos = byteOffset < heapOffsetBytes ? heapOffsetBytes : byteOffset;
        if (pos >= limit || allocBitmap is null) return Math.Min(limit, pos);
        var lcn = 2 + (pos - heapOffsetBytes) / ClusterSize;
        var maxLcn = Math.Min(totalClusters + 2, 2 + (limit - heapOffsetBytes + ClusterSize - 1) / ClusterSize);
        if (lcn < 2 || lcn >= maxLcn || IsAllocated(lcn) != true) return pos;
        // Aceleracao por byte inteiro (8 clusters = 1 MB em SDXC 128 GB por iteracao!)
        while (lcn < maxLcn)
        {
            var idx = lcn - 2;
            var bIdx = idx >> 3;
            if (bIdx >= allocBitmap.Length) break;
            if ((idx & 7) == 0 && allocBitmap[bIdx] == 0xFF)
            {
                lcn += 8;
                continue;
            }
            if ((allocBitmap[bIdx] & (1 << (int)(idx & 7))) == 0) break;
            lcn++;
        }
        var next = heapOffsetBytes + (lcn - 2) * ClusterSize;
        return Math.Min(limit, next);
    }

    public bool ReadCluster(long lcn, byte[] buffer) => ReadClusters(lcn, 1, buffer);

    public bool ReadClusters(long startLcn, int count, byte[] buffer)
    {
        if (count <= 0) return true;
        if (startLcn < 2 || startLcn + count > totalClusters + 2) return false;
        var total = count * ClusterSize;
        if (buffer.Length < total) return false;
        try
        {
            volume.Position = heapOffsetBytes + (startLcn - 2) * ClusterSize;
            return volume.ReadAtLeast(buffer.AsSpan(0, total), total, throwOnEndOfStream: false) == total;
        }
        catch (Exception e) when (e is IOException or ArgumentException) { return false; }
    }

    void LoadBitmap(uint firstCluster, long length)
    {
        if (firstCluster < 2 || length <= 0 || length > 32L << 20) return;
        var data = new byte[length];
        var buf = new byte[ClusterSize];
        long offset = 0;
        var cur = firstCluster;
        var guard = 0;
        while (offset < length && cur >= 2 && cur < totalClusters + 2 && guard++ < 8192)
        {
            if (!ReadCluster(cur, buf)) return;
            var take = (int)Math.Min(ClusterSize, length - offset);
            Array.Copy(buf, 0, data, offset, take);
            offset += take;
            var next = ReadFatEntry(cur);
            cur = next is >= 2 and < 0xFFFFFFF8 ? next : cur + 1;
        }
        allocBitmap = data;
    }

    public IReadOnlyList<DeletedFile> ScanDeleted(IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var results = new List<DeletedFile>();
        var queue = new Queue<(uint Cluster, bool NoFat, long Length, string Path, bool ParentDeleted)>();
        var visited = new HashSet<uint>();
        queue.Enqueue((rootCluster, false, 0, "", false));
        var buf = new byte[ClusterSize];
        var probe = new byte[ClusterSize];
        long dirsRead = 0;

        // 1a passagem rapida na cadeia da raiz para localizar o Allocation Bitmap (0x81) antes de avaliar arquivos.
        var rootCur = rootCluster;
        var rootGuard = 0;
        while (allocBitmap is null && rootCur >= 2 && rootCur < totalClusters + 2 && rootGuard++ < 64)
        {
            if (!ReadCluster(rootCur, buf)) break;
            for (var off = 0; off + 32 <= ClusterSize; off += 32)
            {
                if (buf[off] == 0x00) { rootGuard = 64; break; }
                if (buf[off] == 0x81)
                {
                    var bmpCluster = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(off + 20));
                    var bmpLen = (long)BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(off + 24));
                    LoadBitmap(bmpCluster, bmpLen);
                    break;
                }
            }
            var nextRoot = ReadFatEntry(rootCur);
            if (nextRoot is < 2 or >= 0xFFFFFFF8) break;
            rootCur = nextRoot;
        }

        while (queue.Count > 0 && visited.Count < MaxDirs)
        {
            ct.ThrowIfCancellationRequested();
            var (start, noFat, dirLen, folder, parentDeleted) = queue.Dequeue();
            if (!visited.Add(start)) continue;
            dirsRead++;
            progress?.Report(dirsRead);

            // Le ate 32 clusters da pasta em um buffer contiguo (evita perder conjuntos 0x05+0x40+0x41 na fronteira entre clusters).
            var maxClusters = dirLen > 0
                ? (int)Math.Min(64, Math.Max(1, (dirLen + ClusterSize - 1) / ClusterSize))
                : parentDeleted ? 4 : 64;
            var dirClusters = new List<uint>(Math.Min(maxClusters, 8));
            var cur = start;
            for (var c = 0; c < maxClusters && cur >= 2 && cur < totalClusters + 2; c++)
            {
                dirClusters.Add(cur);
                if (noFat) cur++;
                else
                {
                    var next = ReadFatEntry(cur);
                    if (next is < 2 or >= 0xFFFFFFF8) break;
                    cur = next;
                }
            }

            // Cap de 8 MB por diretorio para nao pressionar RAM em PCs fracos.
            var maxTake = Math.Max(1, (8 << 20) / ClusterSize);
            if (dirClusters.Count > maxTake) dirClusters.RemoveRange(maxTake, dirClusters.Count - maxTake);

            var dirBytes = new byte[dirClusters.Count * ClusterSize];
            var loadedBytes = 0;
            foreach (var cl in dirClusters)
            {
                ct.ThrowIfCancellationRequested();
                if (!ReadCluster(cl, buf)) break;
                Array.Copy(buf, 0, dirBytes, loadedBytes, ClusterSize);
                loadedBytes += ClusterSize;
            }
            if (loadedBytes < 32) continue;

            for (var off = 0; off + 32 <= loadedBytes; off += 32)
            {
                var type = dirBytes[off];
                if (type == 0x00) break;
                var isLiveFile = type == 0x85;
                var isDelFile = type == 0x05;
                if (!isLiveFile && !isDelFile) continue;

                int secondary = dirBytes[off + 1];
                ushort fileAttrs = BinaryPrimitives.ReadUInt16LittleEndian(dirBytes.AsSpan(off + 4));
                var isDir = (fileAttrs & 0x10) != 0;
                if (secondary < 2 || off + (1 + secondary) * 32 > loadedBytes) continue;

                var streamOff = off + 32;
                // Aceita tanto 0x40/0x41 (Windows) quanto 0xC0/0xC1 sob 0x05 (cameras Sony/Canon/Android).
                var streamType = dirBytes[streamOff];
                if (isLiveFile ? streamType != 0xC0 : (streamType & 0x7F) != 0x40) continue;

                var genFlags = dirBytes[streamOff + 1];
                var childNoFat = (genFlags & 0x02) != 0;
                int nameLen = dirBytes[streamOff + 3];
                var validDataLen = (long)BinaryPrimitives.ReadUInt64LittleEndian(dirBytes.AsSpan(streamOff + 8));
                var dataLen = (long)BinaryPrimitives.ReadUInt64LittleEndian(dirBytes.AsSpan(streamOff + 24));
                if (dataLen <= 0 && validDataLen > 0) dataLen = validDataLen;
                var firstCluster = BinaryPrimitives.ReadUInt32LittleEndian(dirBytes.AsSpan(streamOff + 20));

                var sb = new StringBuilder(nameLen);
                for (var s = 2; s <= secondary; s++)
                {
                    var nOff = off + s * 32;
                    var nType = dirBytes[nOff];
                    if (isLiveFile ? nType != 0xC1 : (nType & 0x7F) != 0x41) break;
                    sb.Append(Encoding.Unicode.GetString(dirBytes, nOff + 2, 30));
                }
                var name = sb.Length > nameLen ? sb.ToString(0, nameLen) : sb.ToString().TrimEnd('\0');
                if (string.IsNullOrWhiteSpace(name)) { off += secondary * 32; continue; }

                var isDeleted = isDelFile || parentDeleted;
                if (isDir)
                {
                    // Entra tanto em pastas ativas quanto em pastas apagadas (cameras/Windows so marcam 0x05 na pasta pai).
                    if (firstCluster >= 2 && firstCluster < totalClusters + 2 && !visited.Contains(firstCluster))
                        queue.Enqueue((firstCluster, childNoFat, dataLen, folder.Length == 0 ? name : folder + "\\" + name, isDeleted));
                    off += secondary * 32;
                    continue;
                }

                if (isDeleted)
                {
                    var modTime = BinaryPrimitives.ReadUInt16LittleEndian(dirBytes.AsSpan(off + 12));
                    var modDate = BinaryPrimitives.ReadUInt16LittleEndian(dirBytes.AsSpan(off + 14));
                    var modified = ExFatDosDateTime(modDate, modTime);
                    var needed = dataLen == 0 ? 0 : (dataLen + ClusterSize - 1) / ClusterSize;
                    var (state, trimZero) = AssessExFat(firstCluster, dataLen, needed, probe);
                    var runs = firstCluster >= 2 && needed > 0 ? new List<Run> { new(firstCluster, needed) } : new List<Run>();
                    var recCluster = dirClusters[off / ClusterSize];
                    results.Add(new DeletedFile(
                        Record: ((long)recCluster << 16) | (uint)(off % ClusterSize),
                        Name: name,
                        Folder: folder,
                        Size: dataLen,
                        Initialized: dataLen,
                        ModifiedUtc: modified,
                        Resident: dataLen == 0 ? [] : null,
                        Runs: runs,
                        State: state,
                        TrimZeroed: trimZero,
                        SourceKind: RecoverySource.ExFat));
                }
                off += secondary * 32;
            }
        }
        return results;
    }

    static DateTime? ExFatDosDateTime(ushort date, ushort time)
    {
        if (date == 0) return null;
        try
        {
            var year = ((date >> 9) & 0x7F) + 1980;
            var month = (date >> 5) & 0x0F;
            var day = date & 0x1F;
            var hour = (time >> 11) & 0x1F;
            var min = (time >> 5) & 0x3F;
            var sec = (time & 0x1F) * 2;
            return new DateTime(year, month, day, hour, min, sec, DateTimeKind.Utc);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>
    /// Recuperacao pos-Formatacao Rapida (Quick Format) em exFAT (tecnica The Sleuth Kit / TestDisk / R-Studio):
    /// varre clusters livres da Cluster Heap em blocos sequenciais de 4 MB buscando conjuntos de diretorio orfaos
    /// (0x85+0xC0+0xC1 ou 0x05+0x40+0x41) sobreviventes de pastas antigas (ex.: DCIM/100MSDCF),
    /// restaurando NOMES ORIGINAIS, datas e tamanhos exatos com telemetria continua ao vivo.
    /// </summary>
    public IReadOnlyList<DeletedFile> ScanOrphanedDirectories(
        long? maxBytes = null,
        CancellationToken ct = default,
        IProgress<ForensicScanProgress>? progress = null,
        CarveFilter? filter = null)
    {
        var results = new List<DeletedFile>();
        var seen = new HashSet<(uint Cluster, long Size, string Name)>();
        var probe = new byte[512];
        var maxClusters = maxBytes is > 0
            ? Math.Min(totalClusters, Math.Max(1, (maxBytes.Value - heapOffsetBytes) / ClusterSize))
            : Math.Min(totalClusters, 4096L * 16);
        var limit = heapOffsetBytes + maxClusters * ClusterSize;
        var chunkSize = Math.Max(ClusterSize, (4 << 20) / ClusterSize * ClusterSize);
        var chunk = System.Buffers.ArrayPool<byte>.Shared.Rent(chunkSize);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long lastReportMs = -1000;
        var expectedSectors = Math.Max(1, limit / 512);

        try
        {
            long pos = heapOffsetBytes;
            progress?.Report(new(0, limit, 0, 0, 0, null, 0, 0, expectedSectors, TimeSpan.Zero, null));
            while (pos < limit && results.Count < 25_000)
            {
                if (ct.IsCancellationRequested) break;
                var skipped = SkipAllocatedBytes(pos, limit);
                if (skipped > pos)
                {
                    pos = heapOffsetBytes + ((skipped - heapOffsetBytes) / ClusterSize) * ClusterSize;
                    if (pos >= limit) break;
                }
                var toRead = (int)Math.Min(chunkSize, limit - pos);
                volume.Position = pos;
                var got = volume.ReadAtLeast(chunk.AsSpan(0, toRead), toRead, throwOnEndOfStream: false);
                if (got < ClusterSize) break;

                var batch = new List<DeletedFile>();
                ExtractOrphanedDirectoriesFromChunk(pos, chunk, got, seen, batch, filter, probe, beforeStreamProbe: null, maxTotal: 25_000 - results.Count);
                if (batch.Count > 0) results.AddRange(batch);
                pos += got;

                var nowMs = sw.ElapsedMilliseconds;
                if (progress is not null && (batch.Count > 0 || nowMs - lastReportMs >= 100))
                {
                    lastReportMs = nowMs;
                    var elapsed = sw.Elapsed;
                    var bps = elapsed.TotalSeconds > 0.05 ? pos / elapsed.TotalSeconds : 0;
                    TimeSpan? eta = bps > 1024 && pos < limit ? TimeSpan.FromSeconds(Math.Min(86400 * 7, (limit - pos) / bps)) : null;
                    progress.Report(new(Math.Min(pos, limit), limit, results.Count, 0, Math.Max(1, pos / 512),
                        batch.Count > 0 ? batch.ToArray() : null, bps, pos / 512, expectedSectors, elapsed, eta));
                }
            }
        }
        catch (Exception e) when (e is IOException or ArgumentException) { }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(chunk); }
        return results;
    }

    /// <summary>
    /// Inspeciona fronteiras de cluster livres dentro de um bloco ja carregado em RAM (ex.: buffer de 8 MB do FileCarver),
    /// extraindo entradas de diretorio orfaos exFAT sem nenhuma leitura extra de disco.
    /// </summary>
    internal void ExtractOrphanedDirectoriesFromChunk(
        long chunkStartOffset,
        byte[] buf,
        int length,
        HashSet<(uint Cluster, long Size, string Name)> seen,
        List<DeletedFile> outFiles,
        CarveFilter? filter = null,
        byte[]? probe512 = null,
        Action? beforeStreamProbe = null,
        int maxTotal = 25_000)
    {
        if (length < 96 || maxTotal <= 0) return;
        var chunkEnd = chunkStartOffset + length;
        if (chunkEnd <= heapOffsetBytes) return;

        // Primeiro offset alinhado a cluster >= max(heapOffsetBytes, chunkStartOffset)
        var firstPos = chunkStartOffset <= heapOffsetBytes
            ? heapOffsetBytes
            : heapOffsetBytes + ((chunkStartOffset - heapOffsetBytes + ClusterSize - 1) / ClusterSize) * ClusterSize;

        var probe = probe512 ?? new byte[512];

        for (long clusterPos = firstPos; clusterPos + 96 <= chunkEnd && outFiles.Count < maxTotal; clusterPos += ClusterSize)
        {
            var lcn = 2 + (clusterPos - heapOffsetBytes) / ClusterSize;
            if (lcn < 2 || lcn >= totalClusters + 2) break;
            if (IsAllocated(lcn) == true) continue;

            var baseOff = (int)(clusterPos - chunkStartOffset);
            // Varre 100% do cluster em RAM (ex.: todos os 128 KB em SDXC) para nunca perder nomes apos os primeiros 16 KB.
            var availInCluster = Math.Min(ClusterSize, length - baseOff);

            for (var off = 0; off + 96 <= availInCluster && outFiles.Count < maxTotal; off += 32)
            {
                var abs = baseOff + off;
                var type = buf[abs];
                if (type is not (0x85 or 0x05)) continue;
                int secondary = buf[abs + 1];
                if (secondary is < 2 or > 18 || abs + (1 + secondary) * 32 > length) continue;
                ushort fileAttrs = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(abs + 4));
                if ((fileAttrs & 0x10) != 0) continue; // pula subpastas; queremos os arquivos com nome/cluster

                var streamOff = abs + 32;
                if ((buf[streamOff] & 0x7F) != 0x40) continue;
                int nameLen = buf[streamOff + 3];
                if (nameLen is < 3 or > 255) continue;
                var firstCluster = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(streamOff + 20));
                var dataLen = (long)BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(streamOff + 24));
                if (firstCluster < 2 || firstCluster >= totalClusters + 2) continue;
                if (dataLen <= 0 || dataLen > totalClusters * ClusterSize) continue;
                if (IsAllocated(firstCluster) == true) continue;

                var sb = new StringBuilder(nameLen);
                var validNameEntries = true;
                for (var s = 2; s <= secondary; s++)
                {
                    var nOff = abs + s * 32;
                    if ((buf[nOff] & 0x7F) != 0x41) { validNameEntries = false; break; }
                    sb.Append(Encoding.Unicode.GetString(buf, nOff + 2, 30));
                }
                if (!validNameEntries) continue;
                var name = sb.Length > nameLen ? sb.ToString(0, nameLen) : sb.ToString().TrimEnd('\0');
                if (!IsPlausibleOrphanFileName(name)) continue;
                if (filter is not null && !filter.Matches(name)) { off += secondary * 32; continue; }

                if (!seen.Add((firstCluster, dataLen, name))) { off += secondary * 32; continue; }

                var modTime = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(abs + 12));
                var modDate = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(abs + 14));
                var modified = ExFatDosDateTime(modDate, modTime);
                var needed = (dataLen + ClusterSize - 1) / ClusterSize;
                var byteOffset = heapOffsetBytes + (firstCluster - 2L) * ClusterSize;

                // Aproveita o proprio buffer em RAM quando o primeiro cluster do arquivo estiver nele; senao sincroniza prefetch antes de sondar 512 B.
                var (state, trimZero) = AssessExFatFast(firstCluster, dataLen, needed, byteOffset, chunkStartOffset, buf, length, probe, beforeStreamProbe);
                outFiles.Add(new DeletedFile(
                    Record: ((long)lcn << 16) | (uint)off,
                    Name: name,
                    Folder: "_formatado-exfat",
                    Size: dataLen,
                    Initialized: dataLen,
                    ModifiedUtc: modified,
                    Resident: null,
                    Runs: [new(firstCluster, needed)],
                    State: state,
                    TrimZeroed: trimZero,
                    SourceKind: RecoverySource.Formatted,
                    DirectPath: null,
                    ByteOffset: byteOffset));
                off += secondary * 32;
            }
        }
    }

    static bool IsPlausibleOrphanFileName(string name)
    {
        if (name.Length < 3 || name.Length > 200) return false;
        var dot = name.LastIndexOf('.');
        if (dot <= 0 || dot >= name.Length - 1 || name.Length - dot > 8) return false;
        foreach (var ch in name)
        {
            if (char.IsControl(ch) || ch is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*') return false;
        }
        return true;
    }

    (Recoverability State, bool TrimZeroed) AssessExFatFast(
        uint firstCluster, long size, long needed, long byteOffset,
        long chunkStartOffset, byte[] chunkBuf, int chunkLen, byte[] probe512, Action? beforeStreamProbe)
    {
        if (size == 0) return (Recoverability.Good, false);
        if (firstCluster < 2 || firstCluster + needed > totalClusters + 2 || allocBitmap is null) return (Recoverability.Lost, false);
        long reused = 0;
        for (long i = 0; i < needed; i++)
            if (IsAllocated(firstCluster + i) != false) reused++;
        if (reused == needed) return (Recoverability.Lost, false);
        var state = reused > 0 ? Recoverability.Partial : Recoverability.Good;

        var want = (int)Math.Min(size, probe512.Length);
        if (byteOffset >= chunkStartOffset && byteOffset + want <= chunkStartOffset + chunkLen)
        {
            var rel = (int)(byteOffset - chunkStartOffset);
            var zero = IsZeroPrefix(chunkBuf.AsSpan(rel, want));
            return (state, zero);
        }
        try
        {
            beforeStreamProbe?.Invoke();
            volume.Position = byteOffset;
            var got = volume.ReadAtLeast(probe512.AsSpan(0, want), want, throwOnEndOfStream: false);
            return (state, got == want && IsZeroPrefix(probe512.AsSpan(0, want)));
        }
        catch (Exception e) when (e is IOException or ArgumentException) { return (state, false); }
    }

    (Recoverability State, bool TrimZeroed) AssessExFat(uint firstCluster, long size, long needed, byte[] probe)
    {
        if (size == 0) return (Recoverability.Good, false);
        if (firstCluster < 2 || firstCluster + needed > totalClusters + 2 || allocBitmap is null) return (Recoverability.Lost, false);
        long reused = 0;
        for (long i = 0; i < needed; i++)
            if (IsAllocated(firstCluster + i) != false) reused++;
        if (reused == needed) return (Recoverability.Lost, false);
        var state = reused > 0 ? Recoverability.Partial : Recoverability.Good;
        var zero = ReadCluster(firstCluster, probe) && IsZeroPrefix(probe.AsSpan(0, (int)Math.Min(size, probe.Length)));
        return (state, zero);
    }

    static bool IsZeroPrefix(ReadOnlySpan<byte> b)
    {
        for (var i = 0; i < b.Length; i++) if (b[i] != 0) return false;
        return b.Length > 0;
    }
}
