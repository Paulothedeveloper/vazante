using System.Text;

/// <summary>
/// Monta uma imagem NTFS minima a partir do formato em disco: setor de 512, cluster de 4096, registro de 1024,
/// update sequence real e $MFT em dois fragmentos (registros 0-15 no LCN 4, 16-31 no LCN 100).
/// </summary>
static class NtfsImage
{
    public const int Cluster = 4096, Record = 1024, Clusters = 256;

    public static byte[] Build()
    {
        var image = new byte[Clusters * Cluster];
        "NTFS    "u8.CopyTo(image.AsSpan(3));
        U16(image, 0x0B, 512);
        image[0x0D] = 8;
        I64(image, 0x28, Clusters * 8);
        I64(image, 0x30, 4);
        image[0x40] = unchecked((byte)-10); // 2^10 = 1024 bytes por registro

        void Put(int number, byte[] record)
        {
            var offset = number < 16 ? 4 * Cluster + number * Record : 100 * Cluster + (number - 16) * Record;
            record.CopyTo(image, offset);
        }

        Put(0, Mft(1, 1, Name(5, 5, "$MFT", 3), NonResident([(4, 4), (100, 4)], 32 * Record)));
        Put(5, Mft(5, 3, Name(5, 5, ".", 3)));
        Put(6, Mft(6, 1, Name(5, 5, "$Bitmap", 3), NonResident([(10, 1)], Clusters / 8)));
        foreach (var used in new[] { 0, 4, 5, 6, 7, 10, 50, 51, 61, 100, 101, 102, 103, 200 })
            image[10 * Cluster + used / 8] |= (byte)(1 << (used % 8));

        Put(16, Mft(3, 3, Name(5, 5, "fotos", 3)));
        Put(17, Mft(4, 2, Name(5, 5, "velha", 3))); // pasta apagada: sequencia ja avancou de 3 para 4
        Put(18, Mft(2, 0, Name(16, 3, "nota.txt", 3), Resident(0x80, "conteudo residente"u8.ToArray())));

        Fill(image, 40, (byte)'A');
        Fill(image, 30, (byte)'B');
        Fill(image, 41, (byte)'C');
        Put(19, Mft(2, 0, Name(17, 3, "grande.bin", 3), NonResident([(40, 1), (30, 1), (-1, 1), (41, 1)], 3 * Cluster + 100)));

        Fill(image, 50, (byte)'X');
        Fill(image, 51, (byte)'X');
        Put(20, Mft(2, 0, Name(5, 5, "reusado.bin", 3), NonResident([(50, 2)], 2 * Cluster)));
        Fill(image, 60, (byte)'M');
        Fill(image, 61, (byte)'Z');
        Put(21, Mft(2, 0, Name(5, 5, "meio.bin", 3), NonResident([(60, 2)], 2 * Cluster)));

        Put(22, Mft(1, 1, Name(5, 5, "vivo.txt", 3), Resident(0x80, "vivo"u8.ToArray())));
        Put(23, Mft(2, 0, Name(5, 5, "comprimido.bin", 3), NonResident([(70, 1)], Cluster, flags: 1)));
        Put(24, Mft(2, 0, Name(5, 5, "LONGNA~1.TXT", 2), Name(5, 5, "nome longo.txt", 1), Resident(0x80, "x"u8.ToArray())));
        var torn = Mft(2, 0, Name(5, 5, "rasgado.txt", 3), Resident(0x80, "y"u8.ToArray()));
        torn[510] ^= 0xFF;
        Put(25, torn);
        Put(26, Mft(2, 0, Name(16, 9, "..", 3), Resident(0x80, "z"u8.ToArray()))); // pasta reaproveitada + nome hostil
        Put(27, Mft(2, 0, Name(5, 5, "CON.txt", 3), Resident(0x80, "w"u8.ToArray())));
        // Clusters altos: so aparecem certos se as paginas seguintes do $Bitmap forem lidas.
        Put(28, Mft(2, 0, Name(5, 5, "alto-ocupado.bin", 3), NonResident([(200, 1)], Cluster)));
        Put(29, Mft(2, 0, Name(5, 5, "alto-livre.bin", 3), NonResident([(210, 1)], Cluster)));
        return image;
    }

    static void Fill(byte[] image, int cluster, byte value) => image.AsSpan(cluster * Cluster, Cluster).Fill(value);

    static void U16(byte[] b, int o, int v) => BitConverter.GetBytes((ushort)v).CopyTo(b, o);
    static void U32(byte[] b, int o, uint v) => BitConverter.GetBytes(v).CopyTo(b, o);
    static void I64(byte[] b, int o, long v) => BitConverter.GetBytes(v).CopyTo(b, o);

    static byte[] Mft(int sequence, int flags, params byte[][] attributes)
    {
        var r = new byte[Record];
        "FILE"u8.CopyTo(r);
        U16(r, 4, 0x30);
        U16(r, 6, 3);
        U16(r, 0x10, sequence);
        U16(r, 0x14, 0x38);
        U16(r, 0x16, flags);
        U32(r, 0x1C, Record);
        var p = 0x38;
        foreach (var a in attributes)
        {
            a.CopyTo(r, p);
            p += a.Length;
        }
        U32(r, p, 0xFFFFFFFF);
        U32(r, 0x18, (uint)p + 8);
        U16(r, 0x30, 7); // numero de sequencia do update sequence
        for (var i = 1; i <= 2; i++)
        {
            var end = i * 512 - 2;
            Array.Copy(r, end, r, 0x30 + 2 * i, 2);
            U16(r, end, 7);
        }
        return r;
    }

    static byte[] Resident(uint type, byte[] value)
    {
        var a = new byte[(0x18 + value.Length + 7) / 8 * 8];
        U32(a, 0, type);
        U32(a, 4, (uint)a.Length);
        U32(a, 0x10, (uint)value.Length);
        U16(a, 0x14, 0x18);
        value.CopyTo(a, 0x18);
        return a;
    }

    static byte[] Name(long parent, int parentSequence, string name, byte space)
    {
        var v = new byte[0x42 + name.Length * 2];
        I64(v, 0, parent | (long)parentSequence << 48);
        v[0x40] = (byte)name.Length;
        v[0x41] = space;
        Encoding.Unicode.GetBytes(name).CopyTo(v, 0x42);
        return Resident(0x30, v);
    }

    /// <param name="runs">LCN -1 = esparso.</param>
    static byte[] NonResident((long Lcn, long Length)[] runs, long size, int flags = 0)
    {
        var encoded = new List<byte>();
        long previous = 0;
        foreach (var (lcn, length) in runs)
        {
            if (lcn < 0)
            {
                encoded.AddRange([0x01, (byte)length]);
                continue;
            }
            var delta = (short)(lcn - previous);
            previous = lcn;
            encoded.AddRange([0x21, (byte)length]);
            encoded.AddRange(BitConverter.GetBytes(delta));
        }
        encoded.Add(0);
        var a = new byte[(0x40 + encoded.Count + 7) / 8 * 8];
        U32(a, 0, 0x80);
        U32(a, 4, (uint)a.Length);
        a[8] = 1;
        U16(a, 12, flags);
        I64(a, 0x18, runs.Sum(r => r.Length) - 1);
        U16(a, 0x20, 0x40);
        I64(a, 0x28, runs.Sum(r => r.Length) * Cluster);
        I64(a, 0x30, size);
        I64(a, 0x38, size);
        encoded.ToArray().CopyTo(a, 0x40);
        return a;
    }
}
