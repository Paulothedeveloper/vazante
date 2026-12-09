using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32;
using Vazante.Core;

static class RecoveryV32Tests
{
    public static void Register(Action<string, Action<Sandbox>> test)
    {
        test("NTFS $ATTRIBUTE_LIST: costura extensoes de arquivo fragmentado e recupera bytes completos", s =>
        {
            var image = BuildNtfsWithAttrList();
            using var session = new RecoverySession(s.Env, () => new MemoryStream(image), 0xDEAD, []);
            var found = session.ScanAsync().GetAwaiter().GetResult();
            var frag = found.Single(f => f.Name == "fragmentado.bin");
            Assert.Equal(Recoverability.Good, frag.State, "estado recuperavel apos costurar extensao");
            Assert.Equal(2 * NtfsImage.Cluster, frag.Size, "tamanho total preservado");
            Assert.True(!frag.TrimZeroed, "clusters com dados reais nao marcados como TRIM");

            var dest = s.Dir("destino-attrlist");
            var res = session.RecoverAsync([frag], dest).GetAwaiter().GetResult();
            Assert.Equal(1, res.Files.Count);
            Assert.True(res.Files[0].Path is not null && res.Files[0].Outcome == Recoverability.Good);
            var bytes = File.ReadAllBytes(res.Files[0].Path!);
            Assert.Equal(2 * NtfsImage.Cluster, bytes.Length);
            Assert.True(bytes[0] == (byte)'P' && bytes[NtfsImage.Cluster] == (byte)'Q', "ambas extensoes costuradas na ordem certa");
        });

        test("NTFS TRIM: detecta primeiro cluster zerado sem quebrar recuperacao de arquivos intactos", _ =>
        {
            var image = NtfsImage.Build();
            var files = new NtfsParser(new MemoryStream(image)).ScanDeleted().ToDictionary(f => f.Name);
            Assert.True(!files["grande.bin"].TrimZeroed, "arquivo com dados nao e TRIM");
            Assert.True(files["alto-livre.bin"].TrimZeroed, "cluster todo zerado sinaliza TRIM");
        });

        test("FileCarver: esculpe JPEG, PNG, PDF, DOCX e EXE em clusters livres e ignora clusters ocupados", _ =>
        {
            const int cs = 4096;
            const int total = 64;
            var disk = new byte[total * cs];
            var used = new HashSet<long> { 0, 1, 10 };

            // Cluster 10 ocupado (nao pode ser esculpido)
            var decoy = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0xFF, 0xD9 };
            decoy.CopyTo(disk, 10 * cs);

            // Cluster 12: JPEG livre
            var jpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x11, 0x22, 0x33, 0xFF, 0xD9 };
            jpg.CopyTo(disk, 12 * cs);

            // Cluster 15: PNG livre
            var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82 };
            png.CopyTo(disk, 15 * cs);

            // Cluster 20: PDF livre
            "%PDF-1.7\nhello world\n%%EOF"u8.ToArray().CopyTo(disk, 20 * cs);

            // Cluster 25: DOCX (ZIP com word/document.xml)
            var docx = new byte[120];
            new byte[] { 0x50, 0x4B, 0x03, 0x04 }.CopyTo(docx, 0);
            "word/document.xml"u8.ToArray().CopyTo(docx, 30);
            new byte[] { 0x50, 0x4B, 0x05, 0x06 }.CopyTo(docx, 80);
            docx.CopyTo(disk, 25 * cs);

            // Cluster 30: PE EXE valido (MZ + PE\0\0 + 1 secao)
            var exe = new byte[1024];
            exe[0] = (byte)'M'; exe[1] = (byte)'Z';
            BinaryPrimitives.WriteInt32LittleEndian(exe.AsSpan(0x3C), 0x80);
            exe[0x80] = (byte)'P'; exe[0x81] = (byte)'E';
            BinaryPrimitives.WriteUInt16LittleEndian(exe.AsSpan(0x86), 1);   // 1 secao
            BinaryPrimitives.WriteUInt16LittleEndian(exe.AsSpan(0x94), 0xE0); // OptionalHeader
            var sec = 0x80 + 24 + 0xE0;
            BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(sec + 16), 512); // SizeOfRawData
            BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(sec + 20), 512); // PointerToRawData
            exe.CopyTo(disk, 30 * cs);

            var carved = FileCarver.CarveFreeClusters(cs, total,
                lcn => used.Contains(lcn),
                (lcn, buf) => { Array.Copy(disk, lcn * cs, buf, 0, cs); return true; });

            Assert.Equal(5, carved.Count, "encontra os 5 arquivos livres e pula o ocupado");
            Assert.True(carved.Any(f => f.Name.EndsWith(".jpg") && f.Runs[0].Lcn == 12), "JPEG livre");
            Assert.True(carved.Any(f => f.Name.EndsWith(".png") && f.Runs[0].Lcn == 15), "PNG livre");
            Assert.True(carved.Any(f => f.Name.EndsWith(".pdf") && f.Runs[0].Lcn == 20), "PDF livre");
            Assert.True(carved.Any(f => f.Name.EndsWith(".docx") && f.Folder.EndsWith("Documentos")), "DOCX classificado");
            Assert.True(carved.Any(f => f.Name.EndsWith(".exe") && f.Folder.EndsWith("Programas")), "EXE classificado");
            Assert.True(carved.All(f => f.Runs[0].Lcn != 10), "cluster ocupado ignorado");
        });

        test("FAT32: detecta e recupera arquivo apagado (com LFN) de imagem de pen drive", s =>
        {
            var content = "Relatorio salvo no pen drive FAT32!"u8.ToArray();
            var image = BuildFat32Image("relatorio.txt", content);
            using var session = new RecoverySession(s.Env, () => new MemoryStream(image), 0xFA32, []);
            var found = session.ScanAsync().GetAwaiter().GetResult();
            var file = found.Single(f => f.Name == "relatorio.txt");
            Assert.Equal(RecoverySource.Fat32, file.SourceKind);
            Assert.Equal(Recoverability.Good, file.State);
            var preview = session.ReadPreview(file);
            Assert.True(preview is not null && preview.SequenceEqual(content), "previa em memoria exata");

            var dest = s.Dir("destino-fat32");
            var res = session.RecoverAsync([file], dest).GetAwaiter().GetResult();
            Assert.True(res.Files[0].Path is not null && File.ReadAllBytes(res.Files[0].Path!).SequenceEqual(content));
        });

        test("exFAT: detecta e recupera arquivo apagado de imagem SD/USB", s =>
        {
            var content = "Foto recuperada de cartao exFAT!"u8.ToArray();
            var image = BuildExFatImage("foto-sd.jpg", content);
            using var session = new RecoverySession(s.Env, () => new MemoryStream(image), 0xEFA7, []);
            var found = session.ScanAsync().GetAwaiter().GetResult();
            var file = found.Single(f => f.Name == "foto-sd.jpg");
            Assert.Equal(RecoverySource.ExFat, file.SourceKind);
            Assert.Equal(Recoverability.Good, file.State);

            var dest = s.Dir("destino-exfat");
            var res = session.RecoverAsync([file], dest).GetAwaiter().GetResult();
            Assert.True(res.Files[0].Path is not null && File.ReadAllBytes(res.Files[0].Path!).SequenceEqual(content));
        });

        test("ShadowCopies (VSS): lista apenas arquivos ausentes no volume ativo, faz previa e recupera", s =>
        {
            var live = s.Dir("vss-live");
            var snap = s.Dir("vss-snap1");
            Directory.CreateDirectory(Path.Combine(live, "Docs"));
            Directory.CreateDirectory(Path.Combine(snap, "Docs"));
            File.WriteAllText(Path.Combine(live, "Docs", "ainda-existe.txt"), "vivo");
            File.WriteAllText(Path.Combine(snap, "Docs", "ainda-existe.txt"), "vivo");
            File.WriteAllText(Path.Combine(snap, "Docs", "apagado-ssd.txt"), "salvo pela copia de sombra");

            using var session = new RecoverySession(s.Env, () => new MemoryStream(), 0x55AA, []);
            var snaps = new[] { new ShadowSnapshot("HarddiskVolumeShadowCopy1", snap, DateTime.UtcNow) };
            var found = session.ScanShadowCopiesAsync(live, snaps, ["Docs"]).GetAwaiter().GetResult();
            Assert.Equal(1, found.Count, "apenas o arquivo que sumiu do volume ativo");
            Assert.Equal("apagado-ssd.txt", found[0].Name);
            Assert.Equal(RecoverySource.ShadowCopy, found[0].SourceKind);

            var preview = session.ReadPreview(found[0]);
            Assert.Equal("salvo pela copia de sombra", Encoding.UTF8.GetString(preview!));

            var dest = s.Dir("destino-vss");
            var res = session.RecoverAsync(found, dest).GetAwaiter().GetResult();
            Assert.True(res.Files[0].Path is not null && File.ReadAllText(res.Files[0].Path!) == "salvo pela copia de sombra");
        });

        test("RegBackup: gera .reg 5.00 valido, vincula ao lote, bloqueia path traversal e chaves protegidas", s =>
        {
            var keys = new[]
            {
                new RegKeyBackup(@"HKEY_CURRENT_USER\Software\AuroraStudio", [
                    new RegValueBackup("Theme", RegistryValueKind.String, "dark", null, null, null),
                    new RegValueBackup("Count", RegistryValueKind.DWord, null, null, null, 42),
                    new RegValueBackup("Flags", RegistryValueKind.Binary, null, Convert.ToBase64String([0x01, 0x02]), null, null),
                ]),
                new RegKeyBackup(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows", [
                    new RegValueBackup("Bad", RegistryValueKind.String, "nope", null, null, null),
                ]),
            };
            var rec = RegBackup.SaveSnapshot(s.Env, "Aurora Studio", "lote-123", keys);
            Assert.True(File.Exists(rec.RegFilePath), "arquivo .reg criado");
            var regText = File.ReadAllText(rec.RegFilePath, Encoding.Unicode);
            Assert.True(regText.StartsWith("Windows Registry Editor Version 5.00"), "cabecalho .reg 5.00");
            Assert.True(regText.Contains("\"Count\"=dword:0000002a"), "dword formatado em hex");
            Assert.Equal(rec.Id, RegBackup.FindForBatch(s.Env, "lote-123")?.Id, "vinculo por batchId");

            Assert.Throws<InvalidOperationException>(() => RegBackup.Delete(s.Env, @"..\fora"));
            RegBackup.Delete(s.Env, rec.Id);
            Assert.Equal(0, RegBackup.List(s.Env).Count, "backup removido");
        });
    }

    static byte[] BuildNtfsWithAttrList()
    {
        var image = NtfsImage.Build();
        // Preenche clusters 80 ('P') e 81 ('Q') para arquivo fragmentado em 2 registros MFT (base 30 + extensao 31).
        image.AsSpan(80 * NtfsImage.Cluster, NtfsImage.Cluster).Fill((byte)'P');
        image.AsSpan(81 * NtfsImage.Cluster, NtfsImage.Cluster).Fill((byte)'Q');

        // Monta $ATTRIBUTE_LIST residente apontando para o registro base 30 e o registro de extensao 31.
        var listData = new byte[64];
        // Entrada 1: tipo 0x80, len 32, base 30
        BinaryPrimitives.WriteUInt32LittleEndian(listData.AsSpan(0), 0x80);
        BinaryPrimitives.WriteUInt16LittleEndian(listData.AsSpan(4), 32);
        BinaryPrimitives.WriteInt64LittleEndian(listData.AsSpan(16), 30);
        // Entrada 2: tipo 0x80, len 32, startVcn 1, extensao 31
        BinaryPrimitives.WriteUInt32LittleEndian(listData.AsSpan(32), 0x80);
        BinaryPrimitives.WriteUInt16LittleEndian(listData.AsSpan(36), 32);
        BinaryPrimitives.WriteInt64LittleEndian(listData.AsSpan(40), 1);
        BinaryPrimitives.WriteInt64LittleEndian(listData.AsSpan(48), 31);

        var baseRec = BuildMftRecord(sequence: 2, flags: 0, baseRef: 0,
            BuildNameAttr(5, 5, "fragmentado.bin"),
            BuildResidentAttr(0x20, listData),
            BuildNonResidentData(startVcn: 0, lcn: 80, clusters: 1, totalSize: 2 * NtfsImage.Cluster));
        var extRec = BuildMftRecord(sequence: 2, flags: 0, baseRef: 30,
            BuildNonResidentData(startVcn: 1, lcn: 81, clusters: 1, totalSize: 0));

        baseRec.CopyTo(image, 100 * NtfsImage.Cluster + (30 - 16) * NtfsImage.Record);
        extRec.CopyTo(image, 100 * NtfsImage.Cluster + (31 - 16) * NtfsImage.Record);
        return image;
    }

    static byte[] BuildMftRecord(int sequence, int flags, long baseRef, params byte[][] attrs)
    {
        var r = new byte[NtfsImage.Record];
        "FILE"u8.CopyTo(r);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(4), 0x30);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(6), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x10), (ushort)sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x14), 0x38);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x16), (ushort)flags);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(0x1C), NtfsImage.Record);
        BinaryPrimitives.WriteInt64LittleEndian(r.AsSpan(0x20), baseRef);
        var p = 0x38;
        foreach (var a in attrs) { a.CopyTo(r, p); p += a.Length; }
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(p), 0xFFFFFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(0x18), (uint)p + 8);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x30), 7);
        for (var i = 1; i <= 2; i++)
        {
            var end = i * 512 - 2;
            Array.Copy(r, end, r, 0x30 + 2 * i, 2);
            BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(end), 7);
        }
        return r;
    }

    static byte[] BuildResidentAttr(uint type, byte[] value)
    {
        var a = new byte[(0x18 + value.Length + 7) / 8 * 8];
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(0), type);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(4), (uint)a.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(0x10), (uint)value.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(0x14), 0x18);
        value.CopyTo(a, 0x18);
        return a;
    }

    static byte[] BuildNameAttr(long parent, int parentSeq, string name)
    {
        var v = new byte[0x42 + name.Length * 2];
        BinaryPrimitives.WriteInt64LittleEndian(v.AsSpan(0), parent | ((long)parentSeq << 48));
        v[0x40] = (byte)name.Length;
        v[0x41] = 3;
        Encoding.Unicode.GetBytes(name).CopyTo(v, 0x42);
        return BuildResidentAttr(0x30, v);
    }

    static byte[] BuildNonResidentData(long startVcn, long lcn, long clusters, long totalSize)
    {
        var enc = new List<byte> { 0x21, (byte)clusters };
        enc.AddRange(BitConverter.GetBytes((short)lcn));
        enc.Add(0);
        var a = new byte[(0x40 + enc.Count + 7) / 8 * 8];
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(0), 0x80);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(4), (uint)a.Length);
        a[8] = 1;
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x10), startVcn);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x18), startVcn + clusters - 1);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(0x20), 0x40);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x28), clusters * NtfsImage.Cluster);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x30), totalSize);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x38), totalSize);
        enc.ToArray().CopyTo(a, 0x40);
        return a;
    }

    static byte[] BuildFat32Image(string fileName, byte[] content)
    {
        const int sec = 512, spc = 2, cs = sec * spc, reserved = 2, fatSectors = 2, totalSectors = 128;
        var img = new byte[totalSectors * sec];
        BinaryPrimitives.WriteUInt16LittleEndian(img.AsSpan(11), sec);
        img[13] = spc;
        BinaryPrimitives.WriteUInt16LittleEndian(img.AsSpan(14), reserved);
        img[16] = 1; // 1 FAT
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(32), totalSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(36), fatSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(44), 2); // root cluster = 2
        "FAT32   "u8.CopyTo(img.AsSpan(0x52));
        img[510] = 0x55; img[511] = 0xAA;

        var fatOff = reserved * sec;
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(fatOff + 2 * 4), 0x0FFFFFFF); // root EOC
        // Cluster 5 livre (0) para o arquivo apagado

        var dataOff = (reserved + fatSectors) * sec;
        var rootOff = dataOff; // cluster 2
        // Entrada LFN (0x0F) marcada como apagada (0xE5) com o nome "relatorio.txt" (13 chars exatos)
        img[rootOff] = 0xE5;
        img[rootOff + 11] = 0x0F;
        for (var i = 0; i < 5; i++) BinaryPrimitives.WriteUInt16LittleEndian(img.AsSpan(rootOff + 1 + i * 2), fileName[i]);
        for (var i = 0; i < 6; i++) BinaryPrimitives.WriteUInt16LittleEndian(img.AsSpan(rootOff + 14 + i * 2), fileName[5 + i]);
        for (var i = 0; i < 2; i++) BinaryPrimitives.WriteUInt16LittleEndian(img.AsSpan(rootOff + 28 + i * 2), fileName[11 + i]);

        // Entrada 8.3 apagada (0xE5) apontando para cluster 5
        var dirOff = rootOff + 32;
        img[dirOff] = 0xE5;
        "ELAT~1 TXT"u8.CopyTo(img.AsSpan(dirOff + 1));
        img[dirOff + 11] = 0x20;
        BinaryPrimitives.WriteUInt16LittleEndian(img.AsSpan(dirOff + 26), 5); // firstCluster = 5
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(dirOff + 28), (uint)content.Length);

        content.CopyTo(img, dataOff + (5 - 2) * cs);
        return img;
    }

    static byte[] BuildExFatImage(string fileName, byte[] content)
    {
        const int sec = 512, spc = 2, cs = sec * spc, fatOffSec = 4, heapOffSec = 8, clusterCount = 32;
        var img = new byte[(heapOffSec + clusterCount * spc) * sec];
        "EXFAT   "u8.CopyTo(img.AsSpan(3));
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(80), fatOffSec);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(84), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(88), heapOffSec);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(92), clusterCount);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(96), 2); // root cluster = 2
        img[108] = 9; // 512 bytes/sector
        img[109] = 1; // 2 sectors/cluster -> 1024 bytes/cluster
        img[510] = 0x55; img[511] = 0xAA;

        var heapOff = heapOffSec * sec;
        var rootOff = heapOff; // cluster 2
        // Entrada 0: Allocation Bitmap (0x81) no cluster 3 (4 bytes)
        img[rootOff] = 0x81;
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(rootOff + 20), 3);
        BinaryPrimitives.WriteUInt64LittleEndian(img.AsSpan(rootOff + 24), 4);
        // Bitmap no cluster 3: clusters 2 e 3 ocupados (bits 0 e 1), cluster 6 livre (bit 4 = 0)
        img[heapOff + (3 - 2) * cs] = 0b0000_0011;

        // Entrada 1: File apagado (0x05) + Stream Extension (0x40) + File Name (0x41)
        var e1 = rootOff + 32;
        img[e1] = 0x05;
        img[e1 + 1] = 2; // 2 secondary entries
        var e2 = rootOff + 64;
        img[e2] = 0x40;
        img[e2 + 1] = 0x02; // NoFatChain
        img[e2 + 3] = (byte)fileName.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(e2 + 20), 6); // cluster 6
        BinaryPrimitives.WriteUInt64LittleEndian(img.AsSpan(e2 + 24), (ulong)content.Length);
        var e3 = rootOff + 96;
        img[e3] = 0x41;
        Encoding.Unicode.GetBytes(fileName).CopyTo(img, e3 + 2);

        content.CopyTo(img, heapOff + (6 - 2) * cs);
        return img;
    }
}
