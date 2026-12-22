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

            // Cluster 12: JPEG livre (SOI + APP0 + SOS + EOI)
            var jpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x4A, 0x46, 0xFF, 0xDA, 0x00, 0x04, 0x01, 0x02, 0x11, 0x22, 0xFF, 0xD9 };
            jpg.CopyTo(disk, 12 * cs);

            // Cluster 15: PNG livre (sig + IEND chunk com tamanho 0)
            var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82 };
            png.CopyTo(disk, 15 * cs);

            // Cluster 20: PDF livre
            "%PDF-1.7\nhello world\n%%EOF"u8.ToArray().CopyTo(disk, 20 * cs);

            // Cluster 25: DOCX (ZIP com nameLen=17 e word/document.xml)
            var docx = new byte[120];
            new byte[] { 0x50, 0x4B, 0x03, 0x04 }.CopyTo(docx, 0);
            BinaryPrimitives.WriteUInt16LittleEndian(docx.AsSpan(26), 17);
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

        test("exFAT SD Camera 4.7: pasta apagada, entrada 0x05+0xC0/0xC1 de camera e carving respeitando heapOffsetBytes", s =>
        {
            var jpgPhoto = new byte[]
            {
                0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0,
                0xFF, 0xDA, 0x00, 0x04, 0x01, 0x02, 0xAA, 0xBB, 0xCC, 0xFF, 0xD9
            };
            var xavcVideo = BuildSonyXavcClip();
            var image = BuildCameraExFatImage(jpgPhoto, xavcVideo);

            using var session = new RecoverySession(s.Env, () => new MemoryStream(image), 0x5D47, []);
            // 1. ScanAsync recupera foto dentro de pasta apagada (DCIM) E arquivo com 0x05+0xC0/0xC1 de camera
            var tableFiles = session.ScanAsync().GetAwaiter().GetResult();
            Assert.True(tableFiles.Any(f => f.Name == "DSC001.JPG" && f.Folder == "DCIM" && f.State == Recoverability.Good),
                "recupera foto dentro de pasta apagada DCIM");
            Assert.True(tableFiles.Any(f => f.Name == "CAM_DEL.JPG" && f.State == Recoverability.Good),
                "recupera arquivo apagado estilo camera (0x05 + 0xC0/0xC1)");

            // 2. ScanAllAsync tambem esculpe video Sony XAVC em cluster livre (sem confundir offset com heapOffsetBytes!)
            var full = session.ScanAllAsync("", snapshots: []).GetAwaiter().GetResult();
            Assert.True(full.Files.Any(f => f.Name.EndsWith(".mp4") && f.SourceKind == RecoverySource.Carved && f.State == Recoverability.Good),
                "ScanAllAsync esculpe Sony XAVC MP4 em cluster livre do exFAT respeitando heapOffsetBytes");

            var dest = s.Dir("destino-sd-cam");
            var mp4 = full.Files.First(f => f.Name.EndsWith(".mp4"));
            var rec = session.RecoverAsync([mp4], dest).GetAwaiter().GetResult();
            Assert.Equal(1, rec.Files.Count(f => f.Path is not null && f.Outcome == Recoverability.Good));
            Assert.True(File.ReadAllBytes(rec.Files[0].Path!).SequenceEqual(xavcVideo), "video Sony XAVC recuperado bit a bit");
        });

        test("Benchmark Precisao Forense 4.8 (PhotoRec/TSK/TestDisk): 100% Precision, 100% Recall, 100% SHA-256 + Backup Boot Sector 12 + exFAT orfao", s =>
        {
            // 1. Corpus multi-formato com 8 arquivos reais + 1 falso positivo JPEG sem SOF0 (armadilha)
            var truth = new List<(string Ext, byte[] Data, string Sha256)>();
            void AddTruth(string ext, byte[] data) =>
                truth.Add((ext, data, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data))));

            // JPEG com SOF0 real + thumbnail EXIF contendo FF D9 interno + SOS + EOI
            using (var ms = new MemoryStream())
            {
                ms.Write([0xFF, 0xD8, 0xFF, 0xE1, 0x00, 0x16]);
                ms.Write(Encoding.ASCII.GetBytes("Exif\0\0"));
                ms.Write([0xFF, 0xD8, 0x01, 0x02, 0xFF, 0xD9, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]); // thumbnail interno
                ms.Write([0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x04, 0x00, 0x06, 0x00, 0x03, 0x01, 0x11, 0x00]); // SOF0 real!
                ms.Write([0xFF, 0xDA, 0x00, 0x04, 0x01, 0x02, 0x11, 0x22, 0x33, 0x44, 0xFF, 0xD9]);
                AddTruth("jpg", ms.ToArray());
            }
            // PNG real (IHDR + IEND)
            AddTruth("png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0, 0x90, 0x77, 0x53, 0xDE, 0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82]);
            // Sony XAVC MP4
            AddTruth("mp4", BuildSonyXavcClip());
            // Sony ARW Camera RAW com SubIFD (0x014A) e 2 strips (tecnica PhotoRec file_tiff.c)
            AddTruth("arw", BuildSonyArwSubIfdSample());
            // AVCHD Camcorder .mts (24 pacotes BDAV de 192 bytes com sync 0x47; tecnica PhotoRec file_m2ts.c)
            AddTruth("mts", BuildAvchdMtsSample(24));
            // PDF incremental com 2x %%EOF
            AddTruth("pdf", Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\n%%EOF\n%rev2\n%%EOF\n"));
            // DOCX/ZIP valido com EOCD
            using (var ms = new MemoryStream())
            {
                ms.Write([0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00, 0x00, 0x00, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 14, 0, 0, 0]);
                ms.Write(Encoding.ASCII.GetBytes("word/entry.xml"));
                ms.Write([0x50, 0x4B, 0x05, 0x06, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
                AddTruth("docx", ms.ToArray());
            }
            // WAV RIFF exato
            {
                var wav = new byte[600];
                "RIFF"u8.CopyTo(wav);
                BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(4), (uint)(wav.Length - 8));
                "WAVE"u8.CopyTo(wav.AsSpan(8));
                wav[599] = 0x7A;
                AddTruth("wav", wav);
            }

            var disk = new byte[512 * 1024];
            var cursor = 4096;
            foreach (var (_, data, _) in truth)
            {
                data.CopyTo(disk, cursor);
                cursor = ((cursor + data.Length + 4095) / 4096) * 4096;
            }
            // Armadilha falso-positivo: setor com FF D8 FF E0 mas SEM SOF0 nem SOS (deve ser rejeitado!)
            new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x99, 0x88, 0x77 }.CopyTo(disk, cursor);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var carved = FileCarver.CarveStream(new MemoryStream(disk), disk.Length);
            sw.Stop();

            var exactMatches = 0;
            foreach (var f in carved.Files)
            {
                var slice = disk.AsSpan((int)f.ByteOffset!.Value, (int)f.Size).ToArray();
                var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(slice));
                if (truth.Any(t => t.Sha256 == sha && f.Name.EndsWith("." + t.Ext, StringComparison.OrdinalIgnoreCase)))
                    exactMatches++;
            }
            double precision = carved.Files.Count == 0 ? 0 : exactMatches * 100.0 / carved.Files.Count;
            double recall = exactMatches * 100.0 / truth.Count;
            double fpRate = carved.Files.Count == 0 ? 0 : (carved.Files.Count - exactMatches) * 100.0 / carved.Files.Count;
            double mbPerSec = sw.Elapsed.TotalSeconds > 0 ? (disk.Length / (1024.0 * 1024.0)) / sw.Elapsed.TotalSeconds : 0;
            Console.WriteLine($"info  benchmark forense: {exactMatches}/{truth.Count} SHA-256 identicos | Precision={precision:F1}% | Recall={recall:F1}% | FP={fpRate:F1}% | {mbPerSec:F1} MB/s ({sw.ElapsedMilliseconds} ms)");
            Assert.Equal(truth.Count, carved.Files.Count, "zero falsos positivos (Precision 100%, FP 0%)");
            Assert.Equal(truth.Count, exactMatches, "100% Recall e 100% fidelidade SHA-256 bit a bit");

            // 1b. Valida extracao de data real em video (MP4/XAVC atomo mvhd) e em foto RAW (Sony ARW EXIF)
            var carvedMp4 = carved.Files.Single(f => f.Name.EndsWith(".mp4"));
            Assert.Equal(new DateTime(2026, 12, 15, 18, 40, 0, DateTimeKind.Utc), carvedMp4.ModifiedUtc, "data real extraida do atomo mvhd em MP4/XAVC");
            var carvedArw = carved.Files.Single(f => f.Name.EndsWith(".arw"));
            Assert.Equal(new DateTime(2026, 12, 15, 18, 45, 10, DateTimeKind.Utc), carvedArw.ModifiedUtc, "data EXIF real extraida em foto RAW Sony ARW");

            // 1c. Valida seletor de formatos pre-varredura (CarveFilter.Videos e CarveFilter.CameraRawOnly)
            var videosOnly = FileCarver.CarveStream(new MemoryStream(disk), disk.Length, filter: CarveFilter.Videos);
            Assert.Equal(2, videosOnly.Files.Count, "filtro Videos retorna somente MP4 e MTS (corta fotos/docs/audio)");
            Assert.True(videosOnly.Files.All(f => f.Name.EndsWith(".mp4") || f.Name.EndsWith(".mts")), "somente extensoes de video");
            var rawOnly = FileCarver.CarveStream(new MemoryStream(disk), disk.Length, filter: CarveFilter.CameraRawOnly);
            Assert.Equal(1, rawOnly.Files.Count, "filtro CameraRawOnly retorna somente o Sony ARW");
            Assert.True(rawOnly.Files[0].Name.EndsWith(".arw"), "extensao .arw");

            // 1d. Valida pulo de clusters inteiros alocados (skipAllocatedRange) + telemetria continua (setor/ETA/velocidade)
            ForensicScanProgress? lastProg = null;
            var skipped = FileCarver.CarveStream(new MemoryStream(disk), disk.Length,
                progress: new SynchronousProgress<ForensicScanProgress>(p => lastProg = p),
                skipAllocatedRange: (off, lim) => off < 16384 ? 16384 : off);
            Assert.True(skipped.Files.Count < carved.Files.Count, "pulo de clusters alocados ignora arquivos nos primeiros 16 KB");
            Assert.True(lastProg is { CurrentSector: > 0, TotalSectorsExpected: > 0 }, "telemetria informa setor atual e total esperado");

            // 2. exFAT com Setor 0 destruido (recupera via Backup Boot Sector 12) + Quick Format com diretorio orfao preservando NOME ORIGINAL
            //    + verifica telemetria imediata ao vivo (TotalBytes real desde t=0, ordem FIFO monotonica e streaming em passagem unica)!
            var backupImg = BuildExFatBackupBootAndOrphanImage("FESTA_RAW.JPG", truth[0].Data);
            var progEvents = new List<ForensicScanProgress>();
            using var sess = new RecoverySession(s.Env, () => new MemoryStream(backupImg), 0xB007, []);
            var full = sess.ScanAllAsync("", snapshots: [], progress: new SynchronousProgress<ForensicScanProgress>(p => progEvents.Add(p))).GetAwaiter().GetResult();
            var named = full.Files.FirstOrDefault(f => f.Name == "FESTA_RAW.JPG" && f.SourceKind == RecoverySource.Formatted);
            Assert.True(named is not null, "recupera nome original FESTA_RAW.JPG via Setor 12 Backup Boot + diretorio orfao exFAT");
            Assert.True(full.Files.Count(f => f.ByteOffset == named!.ByteOffset) == 1, "deduplicacao preserva nome original Formatted em vez de duplicar com Carved");
            var recoveredBytes = sess.ReadPreview(named!, 65536);
            Assert.True(recoveredBytes is not null && recoveredBytes.SequenceEqual(truth[0].Data), "bytes identicos apos Quick Format + boot destruido");
            Assert.True(progEvents.Count >= 2, "telemetria ao vivo disparou multiplos eventos durante ScanAllAsync");
            Assert.Equal((long)backupImg.Length, progEvents[0].TotalBytes, "primeiro evento ja informa TotalBytes real do volume (nunca 1 B)");
            Assert.True(progEvents.Zip(progEvents.Skip(1)).All(pair => pair.Second.BytesRead >= pair.First.BytesRead), "BytesRead e estritamente monotonico (ordem FIFO)");
            Assert.True(progEvents.Any(e => e.NewFiles is { Count: > 0 } && e.NewFiles.Any(f => f.Name == "FESTA_RAW.JPG")), "diretorio orfao exFAT e transmitido em tempo real via NewFiles");

            // 3. AlignedStream caminho rapido zero-copy (alinhado 4096 B) retorna bytes identicos ao desalinhado
            var alignedData = new byte[16384];
            for (var i = 0; i < alignedData.Length; i++) alignedData[i] = (byte)((i * 31 + 7) & 0xFF);
            using var as1 = new AlignedStream(new MemoryStream(alignedData), 4096, alignedData.Length);
            var bufAligned = new byte[8192];
            as1.Position = 4096;
            Assert.Equal(8192, as1.Read(bufAligned, 0, 8192), "leitura alinhada zero-copy le exatamente 8192 bytes");
            Assert.True(bufAligned.SequenceEqual(alignedData.AsSpan(4096, 8192).ToArray()), "bytes identicos no caminho rapido zero-copy");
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

        test("Forense 3.5: JPEG com thumbnail EXIF (FF D9 interno) em setor 512 B desalinhado volta 100% inteiro", s =>
        {
            // Monta JPEG real: SOI + APP1 EXIF contendo FF D9 falso + SOS + entropia com FF 00 stuffing + EOI final
            using var jpgMs = new MemoryStream();
            jpgMs.Write([0xFF, 0xD8]); // SOI
            var exifPayload = new byte[120];
            "Exif\0\0"u8.CopyTo(exifPayload);
            exifPayload[40] = 0xFF; exifPayload[41] = 0xD8; // mini thumbnail SOI
            exifPayload[80] = 0xFF; exifPayload[81] = 0xD9; // FF D9 INTERNO do thumbnail! (carver antigo cortava aqui!)
            jpgMs.Write([0xFF, 0xE1]);
            jpgMs.Write([(byte)((exifPayload.Length + 2) >> 8), (byte)((exifPayload.Length + 2) & 0xFF)]);
            jpgMs.Write(exifPayload);
            jpgMs.Write([0xFF, 0xDA, 0x00, 0x04, 0x01, 0x02]); // SOS (len=4)
            var scanData = new byte[4000];
            Array.Fill(scanData, (byte)0x55);
            scanData[500] = 0xFF; scanData[501] = 0x00; // byte stuffing valido
            scanData[1000] = 0xFF; scanData[1001] = 0xD0; // RST0 valido
            jpgMs.Write(scanData);
            jpgMs.Write([0xFF, 0xD9]); // EOI verdadeiro
            var expectedJpg = jpgMs.ToArray();

            // Planta no offset 512 (desalinhado de cluster 4096!) numa imagem RAW sem boot sector
            var rawDisk = new byte[65536];
            expectedJpg.CopyTo(rawDisk, 512);

            using var session = new RecoverySession(s.Env, () => new MemoryStream(rawDisk), 0xBEEF, []);
            var scan = session.ScanFormattedAsync().GetAwaiter().GetResult();
            var jpg = scan.Files.Single(f => f.Name.EndsWith(".jpg"));
            Assert.Equal(Recoverability.Good, jpg.State, "JPEG completo");
            Assert.Equal((long)expectedJpg.Length, jpg.Size, "nao cortou no FF D9 do thumbnail EXIF");
            Assert.Equal(512L, jpg.ByteOffset, "encontrado em fronteira de 512 B");

            var dest = s.Dir("destino-jpg-exif");
            var rec = session.RecoverAsync([jpg], dest).GetAwaiter().GetResult();
            Assert.True(rec.Files[0].Path is not null && File.ReadAllBytes(rec.Files[0].Path!).SequenceEqual(expectedJpg), "bytes identicos ao JPEG original");
        });

        test("Forense 3.5: ISO BMFF (MP4, Canon CR3, iPhone HEIC) + PDF incremental (ultimo %%EOF) em disco RAW", s =>
        {
            byte[] Box(string fourcc, int payloadLen)
            {
                var b = new byte[8 + payloadLen];
                BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(0, 4), (uint)b.Length);
                Encoding.ASCII.GetBytes(fourcc).CopyTo(b, 4);
                Array.Fill(b, (byte)0x2A, 8, payloadLen);
                return b;
            }
            byte[] Ftyp(string brand)
            {
                var b = new byte[20];
                BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(0, 4), 20);
                "ftyp"u8.CopyTo(b.AsSpan(4));
                Encoding.ASCII.GetBytes(brand).CopyTo(b, 8);
                return b;
            }

            var mp4 = Ftyp("isom").Concat(Box("free", 16)).Concat(Box("mdat", 6000)).Concat(Box("moov", 200)).ToArray();
            var cr3 = Ftyp("crx ").Concat(Box("moov", 120)).Concat(Box("mdat", 3000)).ToArray();
            var heic = Ftyp("heic").Concat(Box("meta", 100)).Concat(Box("mdat", 2000)).ToArray();
            var pdf = "%PDF-1.7\n1 0 obj\n(v1)\nendobj\n%%EOF\n2 0 obj\n(v2-atualizado)\nendobj\n%%EOF\n"u8.ToArray();

            var rawDisk = new byte[128 * 1024];
            mp4.CopyTo(rawDisk, 1024);
            cr3.CopyTo(rawDisk, 16384);
            heic.CopyTo(rawDisk, 32768);
            pdf.CopyTo(rawDisk, 49152);

            using var session = new RecoverySession(s.Env, () => new MemoryStream(rawDisk), 0xCA33, []);
            var scan = session.ScanFormattedAsync().GetAwaiter().GetResult();

            var fMp4 = scan.Files.Single(f => f.Name.EndsWith(".mp4"));
            var fCr3 = scan.Files.Single(f => f.Name.EndsWith(".cr3"));
            var fHeic = scan.Files.Single(f => f.Name.EndsWith(".heic"));
            var fPdf = scan.Files.Single(f => f.Name.EndsWith(".pdf"));

            Assert.Equal((long)mp4.Length, fMp4.Size, "MP4 completo com mdat+moov");
            Assert.Equal(Recoverability.Good, fMp4.State);
            Assert.Equal((long)cr3.Length, fCr3.Size, "Canon CR3 completo");
            Assert.Equal((long)heic.Length, fHeic.Size, "iPhone HEIC completo");
            Assert.Equal((long)pdf.Length, fPdf.Size, "PDF ate o ULTIMO %%EOF");

            var dest = s.Dir("destino-raw-multi");
            var res = session.RecoverAsync([fMp4, fCr3, fHeic, fPdf], dest).GetAwaiter().GetResult();
            Assert.Equal(4, res.Files.Count(f => f.Path is not null && f.Outcome == Recoverability.Good));
            Assert.True(File.ReadAllBytes(res.Files[0].Path!).SequenceEqual(mp4), "MP4 recuperado bit a bit");
        });

        test("Forense 3.5: Quick Format / boot zerado reconstroi nomes originais via MFT Remnants e detecta TRIM 100%", s =>
        {
            // Simula Quick Format / RAW: zera completamente o boot sector da imagem NTFS
            var wiped = NtfsImage.Build();
            Array.Clear(wiped, 0, 512);

            using (var session = new RecoverySession(s.Env, () => new MemoryStream(wiped), 0xF023, []))
            {
                var scan = session.ScanFormattedAsync().GetAwaiter().GetResult();
                var nota = scan.Files.Single(f => f.Name == "nota.txt");
                Assert.Equal(RecoverySource.Formatted, nota.SourceKind, "reconstruido via MFT Remnant");
                var prev = session.ReadPreview(nota);
                Assert.Equal("conteudo residente", Encoding.UTF8.GetString(prev!));
            }

            // Disco 100% zerado (TRIM / Full Format) sinaliza TrimSuspected imediatamente
            var zeroDisk = new byte[128 * 1024];
            using (var sZero = new RecoverySession(s.Env, () => new MemoryStream(zeroDisk), 0x0000, []))
            {
                var zScan = sZero.ScanFormattedAsync().GetAwaiter().GetResult();
                Assert.True(zScan.TrimSuspected && zScan.ZeroPercent >= 99.9, $"trim={zScan.TrimSuspected} zero%={zScan.ZeroPercent}");
            }
        });

        test("Forense 4.3: carving PSD, OGG, WMV, OLE2 Word DOC e extracao de data EXIF em JPEG", s =>
        {
            var raw = new byte[128 * 1024];

            // 1. Photoshop PSD no setor 2 (offset 1024)
            var psd = new byte[2048];
            "8BPS"u8.CopyTo(psd);
            psd[5] = 1; // versao PSD
            psd[13] = 3; // 3 canais RGB
            psd[200] = 0x55;
            psd.CopyTo(raw, 2 * 512);

            // 2. OGG Vorbis/Opus no setor 10
            var ogg = new byte[1536];
            "OggS"u8.CopyTo(ogg);
            ogg[5] = 0x02; // BOS
            ogg[50] = 0x77;
            ogg.CopyTo(raw, 10 * 512);

            // 3. OLE2 Word DOC no setor 18
            var doc = new byte[2048];
            new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(doc, 0);
            Encoding.Unicode.GetBytes("WordDocument").CopyTo(doc, 512);
            doc.CopyTo(raw, 18 * 512);

            // 4. JPEG com data EXIF real no setor 26
            using var jpgMs = new MemoryStream();
            jpgMs.Write([0xFF, 0xD8, 0xFF, 0xE1]);
            var exifPayload = Encoding.ASCII.GetBytes("Exif\0\0XX2026:07:19 14:25:30\0");
            jpgMs.Write([(byte)((exifPayload.Length + 2) >> 8), (byte)((exifPayload.Length + 2) & 0xFF)]);
            jpgMs.Write(exifPayload);
            jpgMs.Write([0xFF, 0xDA, 0x00, 0x04, 0x01, 0x02, 0xAA, 0xBB, 0xFF, 0xD9]);
            var jpg = jpgMs.ToArray();
            jpg.CopyTo(raw, 26 * 512);

            var scan = FileCarver.CarveStream(new MemoryStream(raw), raw.Length);
            Assert.True(scan.Files.Any(f => f.Name.EndsWith(".psd")), "PSD esculpido");
            Assert.True(scan.Files.Any(f => f.Name.EndsWith(".ogg")), "OGG esculpido");
            Assert.True(scan.Files.Any(f => f.Name.EndsWith(".doc")), "OLE2 Word DOC diferenciado de MSI");
            var fJpg = scan.Files.Single(f => f.Name.EndsWith(".jpg"));
            Assert.Equal(new DateTime(2026, 7, 19, 14, 25, 30, DateTimeKind.Utc), fJpg.ModifiedUtc, "Data EXIF extraida do JPEG");
        });

        test("Forense 4.3: VerifyContent, ScanAllAsync e recuperacao plana por categoria", s =>
        {
            var validPdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\n%%EOF\n");
            Assert.Equal(FileIntegrity.Verified, FileCarver.VerifyContent("contrato.pdf", validPdf));
            Assert.Equal(FileIntegrity.HeaderOk, FileCarver.VerifyContent("contrato.pdf", "%PDF-1.7\nsem rodape"u8));
            Assert.Equal(FileIntegrity.Corrupted, FileCarver.VerifyContent("foto.jpg", "isto nao e jpeg"u8));
            Assert.Equal(FileIntegrity.AllZero, FileCarver.VerifyContent("foto.jpg", new byte[1024]));

            var img = NtfsImage.Build();
            using var session = new RecoverySession(s.Env, () => new MemoryStream(img), 0x4300, []);
            var full = session.ScanAllAsync("", []).GetAwaiter().GetResult();
            var nota = full.Files.First(f => f.Name == "nota.txt");
            Assert.Equal(FileIntegrity.Verified, session.VerifyFile(nota));

            var dest = s.Dir("destino-plano");
            var rec = session.RecoverAsync([nota], dest, preserveStructure: false).GetAwaiter().GetResult();
            Assert.Equal(1, rec.Files.Count(f => f.Path is not null));
            Assert.True(rec.Files[0].Path!.Contains(@"\Documentos\"), "Recuperacao plana agrupa em Documentos: " + rec.Files[0].Path);
        });

        test("RecoverAsync v4.9.2: emite RecoverProgress por bytes (t=0 -> 100%) e recupera clusters em lote bit-a-bit", s =>
        {
            var payload = new byte[11_777];
            new Random(4920).NextBytes(payload);
            var img = BuildExFatBackupBootAndOrphanImage("C1022.MP4", payload);

            using var session = new RecoverySession(s.Env, () => new MemoryStream(img), 99, []);
            var scan = session.ScanAllAsync("", snapshots: []).GetAwaiter().GetResult();
            var video = scan.Files.Single(f => f.Name == "C1022.MP4");

            var events = new List<RecoverProgress>();
            var dest = s.Dir("destino-492");
            var res = session.RecoverAsync([video], dest,
                detailProgress: new SynchronousProgress<RecoverProgress>(e => events.Add(e))).GetAwaiter().GetResult();

            Assert.True(res.Error is null, "sem erro de destino");
            Assert.Equal(1, res.Files.Count);
            var rec = res.Files[0];
            Assert.Equal(Recoverability.Good, rec.Outcome);
            Assert.True(rec.Path is not null, "caminho gravado");
            Assert.True(File.ReadAllBytes(rec.Path!).SequenceEqual(payload), "bytes recuperados identicos ao original");

            Assert.True(events.Count >= 2, $"Esperava telemetria inicial e final; recebeu {events.Count}");
            Assert.Equal("C1022.MP4", events[0].CurrentFileName);
            Assert.Equal(payload.Length, events[0].TotalBytesExpected);
            Assert.Equal(1, events[^1].FilesCompleted);
            Assert.Equal(1, events[^1].TotalFiles);
            Assert.Equal(payload.Length, events[^1].TotalBytesWritten);
        });

        test("RecoverAsync v4.9.2: leitura em lote zera apenas cluster reaproveitado no meio e marca Partial", s =>
        {
            var payload = new byte[5 * 1024];
            for (var i = 0; i < payload.Length; i++) payload[i] = (byte)(0x11 + (i / 1024));
            var img = BuildExFatBackupBootAndOrphanImage("PARTIAL_VID.MP4", payload);
            // Marca o cluster 12 (terceiro cluster do arquivo nos clusters 10..14) como alocado no bitmap (cluster 3, bit idx = 10 -> byte 1, bit 2)
            const int sec = 512, cs = 1024, heapOff = 48 * sec;
            img[heapOff + (3 - 2) * cs + 1] |= (byte)(1 << 2);

            using var session = new RecoverySession(s.Env, () => new MemoryStream(img), 99, []);
            var scan = session.ScanAllAsync("", snapshots: []).GetAwaiter().GetResult();
            var video = scan.Files.Single(f => f.Name == "PARTIAL_VID.MP4");
            Assert.Equal(Recoverability.Partial, video.State);

            var dest = s.Dir("destino-partial");
            var res = session.RecoverAsync([video], dest).GetAwaiter().GetResult();
            var rec = res.Files[0];
            Assert.Equal(Recoverability.Partial, rec.Outcome);
            var bytes = File.ReadAllBytes(rec.Path!);
            Assert.Equal(payload.Length, bytes.Length);
            Assert.Equal((byte)0x11, bytes[0]);
            Assert.Equal((byte)0x12, bytes[1024]);
            Assert.True(bytes.Skip(2048).Take(1024).All(b => b == 0), "cluster reaproveitado zerado");
            Assert.Equal((byte)0x14, bytes[3072]);
            Assert.Equal((byte)0x15, bytes[4096]);
        });

        test("Forense v4.9.3: deduplica exFAT + FileCarver via ClusterToByteOffset (sem carved duplicado de C1022.MP4)", s =>
        {
            var jpg = BuildMiniJpeg();
            var xavc = BuildSonyXavcClip();
            var img = BuildCameraExFatImage(jpg, xavc);
            using var session = new RecoverySession(s.Env, () => new MemoryStream(img), 0x4931, []);
            var full = session.ScanAllAsync("", snapshots: []).GetAwaiter().GetResult();

            // DSC001.JPG (cluster 6) e CAM_DEL.JPG (cluster 8) ja existem na tabela exFAT; o carver NAO pode gerar duplicatas no mesmo offset!
            Assert.Equal(1, full.Files.Count(f => f.Name == "DSC001.JPG"));
            Assert.Equal(1, full.Files.Count(f => f.Name == "CAM_DEL.JPG"));
            var dupes = full.Files.Where(f => f.SourceKind == RecoverySource.Carved && f.Name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.Equal(0, dupes.Count, "nenhum carved duplicado para fotos ja presentes na tabela exFAT");
            Assert.True(full.Files.Any(f => f.SourceKind == RecoverySource.Carved && f.Name.EndsWith(".mp4")), "video orfao XAVC sem entrada exFAT continua esculpido");
        });

        test("Forense v4.9.3: diretorio orfao exFAT varre 100% de cluster 128 KB (acha nomes apos 16 KB)", _ =>
        {
            const int sec = 512, spc = 256, cs = sec * spc, fatOffSec = 32, heapOffSec = 64, clusterCount = 12;
            var img = new byte[(heapOffSec + clusterCount * spc) * sec];
            "EXFAT   "u8.CopyTo(img.AsSpan(3));
            BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(80), fatOffSec);
            BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(84), 8);
            BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(88), heapOffSec);
            BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(92), clusterCount);
            BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(96), 2);
            img[108] = 9;
            img[109] = 8; // 128 KB/cluster (igual SDXC real)
            img[510] = 0x55; img[511] = 0xAA;

            var heapOff = heapOffSec * sec;
            img[heapOff] = 0x81;
            BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(heapOff + 20), 3);
            BinaryPrimitives.WriteUInt64LittleEndian(img.AsSpan(heapOff + 24), 8);
            img[heapOff + (3 - 2) * cs] = 0b0000_0011;

            // Grava entrada orfa em 96 KB dentro do cluster livre 4 (bem alem do antigo limite de 16 KB!)
            var orphanEntry = heapOff + (4 - 2) * cs + (96 << 10);
            img[orphanEntry] = 0x85; img[orphanEntry + 1] = 2;
            img[orphanEntry + 32] = 0xC0; img[orphanEntry + 33] = 0x02; img[orphanEntry + 35] = 11;
            BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(orphanEntry + 32 + 20), 6);
            BinaryPrimitives.WriteUInt64LittleEndian(img.AsSpan(orphanEntry + 32 + 24), 4096);
            img[orphanEntry + 64] = 0xC1;
            Encoding.Unicode.GetBytes("LATE96K.MP4").CopyTo(img, orphanEntry + 66);
            img[heapOff + (6 - 2) * cs] = 0x42;

            using var ms = new MemoryStream(img);
            var exfat = new ExFatParser(ms);
            exfat.ScanDeleted();
            var found = exfat.ScanOrphanedDirectories();
            Assert.True(found.Any(f => f.Name == "LATE96K.MP4"), "encontrou arquivo orfao no offset 96 KB do cluster de 128 KB");
        });

        test("Forense v4.9.3: video 4K ISO BMFF > 8 GB (20 GB virtual 64-bit) fecha completo com moov e data mvhd", _ =>
        {
            const long totalLen = 20L << 30; // 20 GB virtual sem alocar RAM!
            var ftyp = new byte[24];
            BinaryPrimitives.WriteUInt32BigEndian(ftyp, 24);
            "ftypXAVC\0\0\0\0XAVCmp42"u8.CopyTo(ftyp.AsSpan(4));

            var moov = new byte[40];
            BinaryPrimitives.WriteUInt32BigEndian(moov, 40);
            "moov"u8.CopyTo(moov.AsSpan(4));
            BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(8), 32);
            "mvhd"u8.CopyTo(moov.AsSpan(12));
            var qtSecs = (uint)(new DateTime(2026, 12, 18, 15, 0, 0, DateTimeKind.Utc) - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(20), qtSecs);

            var mdatSize = totalLen - ftyp.Length - moov.Length;
            var mdatHdr = new byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(mdatHdr, 1); // 64-bit largesize!
            "mdat"u8.CopyTo(mdatHdr.AsSpan(4));
            BinaryPrimitives.WriteUInt64BigEndian(mdatHdr.AsSpan(8), (ulong)mdatSize);

            using var virt = new SparseVirtualStream(totalLen,
                (0, ftyp),
                (ftyp.Length, mdatHdr),
                (ftyp.Length + mdatSize, moov));
            var scan = FileCarver.CarveStream(virt, totalLen, filter: CarveFilter.Mp4MovOnly);
            var vid = scan.Files.Single();
            Assert.Equal(Recoverability.Good, vid.State);
            Assert.Equal(totalLen, vid.Size, "tamanho exato de 20 GB preservado sem corte em 8 GB");
            Assert.Equal(new DateTime(2026, 12, 18, 15, 0, 0, DateTimeKind.Utc), vid.ModifiedUtc);
        });

        test("Forense v4.9.3: cabecalho MP4 incompleto sobrescrito nao pula foto JPEG intacta dentro da faixa", _ =>
        {
            var disk = new byte[64 * 1024];
            // Setor 0: cabecalho MP4 truncado alegando mdat de 10 MB (sem moov -> complete == false)
            BinaryPrimitives.WriteUInt32BigEndian(disk.AsSpan(0), 20);
            "ftypXAVC\0\0\0\0XAVC"u8.CopyTo(disk.AsSpan(4));
            BinaryPrimitives.WriteUInt32BigEndian(disk.AsSpan(20), 10 << 20);
            "mdat"u8.CopyTo(disk.AsSpan(24));

            // Setor 16 (offset 8192): foto JPEG 100% intacta gravada por cima do MP4 antigo!
            var jpg = BuildMiniJpeg();
            jpg.CopyTo(disk, 16 * 512);

            using var ms = new MemoryStream(disk);
            var res = FileCarver.CarveStream(ms, disk.Length);
            Assert.True(res.Files.Any(f => f.Name.EndsWith(".jpg") && f.State == Recoverability.Good && f.ByteOffset == 16 * 512),
                "foto JPEG intacta dentro da faixa de um MP4 incompleto foi descoberta e nao pulada");
        });

        test("Reparador v5.0.0: diagnostica e repara MP4/XAVC sem moov (multi-slice H.264 + PCM + RTMD) via referencia automatica", s =>
        {
            var dir = s.Dir("reparo-mp4");
            // 1. Monta 1 pacote RTMD (512 B) + 2 quadros H.264 multi-slice com AUD explicito + 1 bloco PCM (4096 B)
            var rtmd = new byte[512];
            rtmd[0] = 0x00; rtmd[1] = 0x1C; rtmd[2] = 0x01; rtmd[3] = 0x00;
            new byte[] { 0x06, 0x0E, 0x2B, 0x34 }.CopyTo(rtmd, 28);

            byte[] MakeNalu(byte hdr, int payloadLen, byte firstByte = 0x80)
            {
                var b = new byte[4 + 1 + payloadLen];
                BinaryPrimitives.WriteUInt32BigEndian(b, (uint)(1 + payloadLen));
                b[4] = hdr;
                if (payloadLen > 0) b[5] = firstByte;
                return b;
            }
            // Quadro 1 (IDR keyframe multi-slice: AUD 0x09 + IDR slice 0 + IDR slice 1 com MSB=1!)
            var audI = new byte[] { 0, 0, 0, 2, 0x09, 0x10 };
            var f1 = audI.Concat(MakeNalu(0x65, 120, 0x88)).Concat(MakeNalu(0x65, 110, 0x90)).ToArray();
            // Quadro 2 (Non-IDR P-frame multi-slice: AUD 0x09 + slice 0 + slice 1)
            var audP = new byte[] { 0, 0, 0, 2, 0x09, 0x30 };
            var f2 = audP.Concat(MakeNalu(0x41, 100, 0x9A)).Concat(MakeNalu(0x41, 90, 0x82)).ToArray();
            var pcm = new byte[4096];
            for (var i = 0; i < pcm.Length; i++) pcm[i] = (byte)(i & 0x7F);

            var payload = rtmd.Concat(f1).Concat(f2).Concat(pcm).ToArray();
            var ftyp = new byte[24];
            BinaryPrimitives.WriteUInt32BigEndian(ftyp, 24);
            "ftypXAVC\0\0\0\0XAVCmp42"u8.CopyTo(ftyp.AsSpan(4));
            var mdatHdr = new byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(mdatHdr, 1);
            "mdat"u8.CopyTo(mdatHdr.AsSpan(4));
            BinaryPrimitives.WriteUInt64BigEndian(mdatHdr.AsSpan(8), (ulong)(16 + payload.Length));

            // Arquivo corrompido: ftyp + mdat SEM moov!
            var brokenPath = Path.Combine(dir, "clip_quebrado.mp4");
            File.WriteAllBytes(brokenPath, ftyp.Concat(mdatHdr).Concat(payload).ToArray());

            // Arquivo saudavel de referencia na mesma pasta (ftyp + mdat + moov com vide/avc1 + soun/twos + meta/rtmd)
            var refMoov = BuildTestReferenceMoov(rtmdSize: 512, pcmSpc: 1024);
            var refPath = Path.Combine(dir, "clip_bom.mp4");
            File.WriteAllBytes(refPath, ftyp.Concat(mdatHdr).Concat(payload).Concat(refMoov).ToArray());

            var dBroken = CorruptedMediaRepairer.Diagnose(brokenPath);
            Assert.Equal(CorruptionKind.MissingMoov, dBroken.Kind);
            Assert.True(dBroken.Repairable && dBroken.NeedsReference);
            Assert.Equal(CorruptionKind.Healthy, CorruptedMediaRepairer.Diagnose(refPath).Kind);
            Assert.Equal(Path.GetFullPath(refPath), Path.GetFullPath(CorruptedMediaRepairer.FindBestReferenceVideo(brokenPath)!));

            var rep = CorruptedMediaRepairer.RepairFileAsync(brokenPath).GetAwaiter().GetResult();
            Assert.True(rep.Success, rep.Error ?? rep.Summary);
            Assert.Equal(2, rep.VideoFrames, "2 quadros multi-slice intactos sem dividir fatias");
            Assert.Equal(1, rep.KeyFrames, "1 keyframe IDR");
            Assert.Equal(1, rep.AudioChunks, "1 bloco PCM recuperado");
            Assert.True(rep.OutputPath is not null && rep.OutputPath != brokenPath && File.Exists(rep.OutputPath));
            Assert.Equal(CorruptionKind.Healthy, CorruptedMediaRepairer.Diagnose(rep.OutputPath!).Kind);
        });

        test("Reparador v5.0.0: conserta JPEG sem EOI, PNG sem IEND, WAV com RIFF quebrado e PDF sem %%EOF sem alterar originais", s =>
        {
            var dir = s.Dir("reparo-midia");
            var jpgBroken = Path.Combine(dir, "foto.jpg");
            File.WriteAllBytes(jpgBroken, [0x00, 0xAA, 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x4A, 0x46, 0xFF, 0xDA, 0x11, 0x22, 0x33, 0x44]);
            var rJpg = CorruptedMediaRepairer.RepairFileAsync(jpgBroken).GetAwaiter().GetResult();
            Assert.True(rJpg.Success && CorruptedMediaRepairer.Diagnose(rJpg.OutputPath!).Kind == CorruptionKind.Healthy);

            var pngBroken = Path.Combine(dir, "img.png");
            File.WriteAllBytes(pngBroken, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 4, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 1, 2, 3, 4, 0, 0, 0, 0]);
            var rPng = CorruptedMediaRepairer.RepairFileAsync(pngBroken).GetAwaiter().GetResult();
            Assert.True(rPng.Success && CorruptedMediaRepairer.Diagnose(rPng.OutputPath!).Kind == CorruptionKind.Healthy);

            var wavBroken = Path.Combine(dir, "audio.wav");
            var wav = new byte[100];
            "RIFF"u8.CopyTo(wav); "WAVEfmt "u8.CopyTo(wav.AsSpan(8)); "data"u8.CopyTo(wav.AsSpan(36));
            File.WriteAllBytes(wavBroken, wav);
            var rWav = CorruptedMediaRepairer.RepairFileAsync(wavBroken).GetAwaiter().GetResult();
            Assert.True(rWav.Success && CorruptedMediaRepairer.Diagnose(rWav.OutputPath!).Kind == CorruptionKind.Healthy);

            var pdfBroken = Path.Combine(dir, "doc.pdf");
            File.WriteAllBytes(pdfBroken, "%PDF-1.7\n1 0 obj\n<<>>\nendobj\n"u8.ToArray());
            var rPdf = CorruptedMediaRepairer.RepairFileAsync(pdfBroken).GetAwaiter().GetResult();
            Assert.True(rPdf.Success && CorruptedMediaRepairer.Diagnose(rPdf.OutputPath!).Kind == CorruptionKind.Healthy);
        });

        test("Startup v5.0.0: --modo-completo elevado abre janela unica completa sem relancar em laco", _ =>
        {
            Assert.Equal(StartMode.Normal, Startup.Decide(true, [Startup.FullAdminArg]));
            Assert.Equal(StartMode.Normal, Startup.Decide(true, [Startup.FullAdminArg, Startup.ElevatedArg]));
            Assert.Equal(StartMode.ElevatedWarning, Startup.Decide(true, []));
            var req = Startup.FullAdminElevationRequest(@"C:\app\Vazante.exe", []);
            Assert.True(req is not null && req.Verb == "runas" && req.Arguments.Contains(Startup.FullAdminArg) && req.Arguments.Contains(Startup.ElevatedArg));
            Assert.True(Startup.FullAdminElevationRequest(@"C:\app\Vazante.exe", [Startup.ElevatedArg]) is null, "nunca relanca em laco");
        });

        test("Reparador v5.1.0: evita falso NALU em PCM, pula cluster RTMD de FPS estranho, escolhe referencia multi-PPS e suporta forceRebuild", s =>
        {
            var dir = s.Dir("reparo-v510");

            byte[] MakeRtmd(byte fpsByte)
            {
                var r = new byte[512];
                r[0] = 0x00; r[1] = 0x1C; r[2] = 0x01; r[3] = 0x00;
                r[19] = fpsByte;
                new byte[] { 0x06, 0x0E, 0x2B, 0x34 }.CopyTo(r, 28);
                return r;
            }
            byte[] MakeNalu(byte hdr, int payloadLen, byte firstByte = 0x80)
            {
                var b = new byte[4 + 1 + payloadLen];
                BinaryPrimitives.WriteUInt32BigEndian(b, (uint)(1 + payloadLen));
                b[4] = hdr;
                if (payloadLen > 0) b[5] = firstByte;
                return b;
            }
            byte[] MakeFrame(bool idr)
            {
                var aud = new byte[] { 0, 0, 0, 2, 0x09, (byte)(idr ? 0x10 : 0x30) };
                var h = (byte)(idr ? 0x65 : 0x41);
                return aud.Concat(MakeNalu(h, 120, 0x88)).Concat(MakeNalu(h, 110, 0x90)).ToArray();
            }
            // Audio PCM 16-bit big-endian suave cujo inicio imita propositalmente um cabecalho NALU H.264 valido (len=1024, hdr=0x41)!
            var pcmWithFakeNalu = new byte[4096];
            for (var i = 0; i < pcmWithFakeNalu.Length; i += 4)
            {
                short sample = (short)(Math.Sin(i * 0.02) * 800);
                BinaryPrimitives.WriteInt16BigEndian(pcmWithFakeNalu.AsSpan(i, 2), sample);
                BinaryPrimitives.WriteInt16BigEndian(pcmWithFakeNalu.AsSpan(i + 2, 2), sample);
            }
            BinaryPrimitives.WriteUInt32BigEndian(pcmWithFakeNalu.AsSpan(0, 4), 1024);
            pcmWithFakeNalu[4] = 0x41; // parece Non-IDR slice se o motor nao checar IsExactAudioBoundaryAt antes!

            // Cluster estranho de outro clipe (60 fps = 0x3C) + ruido de alta entropia simulando bitstream H.264
            var noisePcm = new byte[4096];
            var rng = new Random(42);
            rng.NextBytes(noisePcm);

            var payload = MakeRtmd(0x1E).Concat(MakeFrame(true)).Concat(MakeFrame(false)).Concat(pcmWithFakeNalu)
                .Concat(MakeRtmd(0x3C)).Concat(MakeFrame(true)).Concat(MakeFrame(false)).Concat(noisePcm)
                .Concat(MakeRtmd(0x1E)).Concat(MakeFrame(true)).Concat(MakeFrame(false)).Concat(pcmWithFakeNalu)
                .ToArray();

            var ftyp = new byte[24];
            BinaryPrimitives.WriteUInt32BigEndian(ftyp, 24);
            "ftypXAVC\0\0\0\0XAVCmp42"u8.CopyTo(ftyp.AsSpan(4));
            var mdatHdr = new byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(mdatHdr, 1);
            "mdat"u8.CopyTo(mdatHdr.AsSpan(4));
            BinaryPrimitives.WriteUInt64BigEndian(mdatHdr.AsSpan(8), (ulong)(16 + payload.Length));

            var brokenPath = Path.Combine(dir, "clip_frag.mp4");
            File.WriteAllBytes(brokenPath, ftyp.Concat(mdatHdr).Concat(payload).ToArray());

            // 3 referencias saudaveis na mesma pasta: 30 fps com 3 PPS, 30 fps com 6 PPS (melhor!), e 60 fps com 8 PPS (FPS diferente!)
            var smallPayload = MakeRtmd(0x1E).Concat(MakeFrame(true)).Concat(pcmWithFakeNalu).ToArray();
            var smallMdatHdr = new byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(smallMdatHdr, 1);
            "mdat"u8.CopyTo(smallMdatHdr.AsSpan(4));
            BinaryPrimitives.WriteUInt64BigEndian(smallMdatHdr.AsSpan(8), (ulong)(16 + smallPayload.Length));

            var ref3Pps = Path.Combine(dir, "ref_3pps.mp4");
            File.WriteAllBytes(ref3Pps, ftyp.Concat(smallMdatHdr).Concat(smallPayload).Concat(BuildTestReferenceMoov(512, 1024, vidTimescale: 30000, vidDelta: 1001, ppsCount: 3)).ToArray());
            var ref6Pps = Path.Combine(dir, "ref_6pps.mp4");
            File.WriteAllBytes(ref6Pps, ftyp.Concat(smallMdatHdr).Concat(smallPayload).Concat(BuildTestReferenceMoov(512, 1024, vidTimescale: 30000, vidDelta: 1001, ppsCount: 6)).ToArray());
            var ref60Fps = Path.Combine(dir, "ref_60fps.mp4");
            File.WriteAllBytes(ref60Fps, ftyp.Concat(smallMdatHdr).Concat(smallPayload).Concat(BuildTestReferenceMoov(512, 1024, vidTimescale: 60000, vidDelta: 1001, ppsCount: 8)).ToArray());

            var bestRef = CorruptedMediaRepairer.FindBestReferenceVideo(brokenPath);
            Assert.Equal(Path.GetFullPath(ref6Pps), Path.GetFullPath(bestRef!), "seleciona referencia com mesmo FPS (30) e maior numero de PPS (6)");

            var rep = CorruptedMediaRepairer.RepairFileAsync(brokenPath).GetAwaiter().GetResult();
            Assert.True(rep.Success, rep.Error ?? rep.Summary);
            Assert.Equal(4, rep.VideoFrames, "resgatou os 4 quadros validos de 30 fps e pulou o cluster estranho de 60 fps");
            Assert.Equal(2, rep.KeyFrames, "2 keyframes IDR limpos");
            Assert.Equal(2, rep.AudioChunks, "2 blocos PCM reais sem engolir falso NALU nem ruido H.264");

            // Re-reparo forcado (forceRebuild: true) em arquivo ja marcado como Healthy gera *_limpo.mp4
            var skipHealthy = CorruptedMediaRepairer.RepairFileAsync(rep.OutputPath!, forceRebuild: false).GetAwaiter().GetResult();
            Assert.True(!skipHealthy.Success, "sem forceRebuild nao reprocessa arquivo integro");

            var forced = CorruptedMediaRepairer.RepairFileAsync(rep.OutputPath!, forceRebuild: true).GetAwaiter().GetResult();
            Assert.True(forced.Success, forced.Error ?? forced.Summary);
            Assert.True(forced.OutputPath is not null && forced.OutputPath.EndsWith("_limpo.mp4", StringComparison.OrdinalIgnoreCase), "re-reparo de *_reparado grava *_limpo.mp4");
            Assert.Equal(4, forced.VideoFrames);
            Assert.Equal(2, forced.AudioChunks);
        });

        test("Reparador v5.2.0 (Auditoria C1/C2/C3/C4/A1/A2/A3/M5): AAC intercalado, video sem audio PCM, HEVC SUFFIX_SEI, faststart forceRebuild, ctts v1, elst empty-edit, WAV INFO e cancelamento", s =>
        {
            var dir = s.Dir("reparo-v520-audit");
            static byte[] Box(string cc, params byte[][] parts)
            {
                var len = 8 + parts.Sum(p => p.Length);
                var r = new byte[len];
                BinaryPrimitives.WriteUInt32BigEndian(r, (uint)len);
                Encoding.ASCII.GetBytes(cc).CopyTo(r, 4);
                var o = 8;
                foreach (var p in parts) { p.CopyTo(r, o); o += p.Length; }
                return r;
            }
            static byte[] U32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); return b; }
            byte[] MakeH264Nalu(byte hdr, int payloadLen)
            {
                var b = new byte[4 + 1 + payloadLen];
                BinaryPrimitives.WriteUInt32BigEndian(b, (uint)(1 + payloadLen));
                b[4] = hdr;
                if (payloadLen > 0) b[5] = 0x88;
                return b;
            }
            byte[] MakeHevcNalu(int nalType, int payloadLen)
            {
                var b = new byte[4 + 2 + payloadLen];
                BinaryPrimitives.WriteUInt32BigEndian(b, (uint)(2 + payloadLen));
                b[4] = (byte)((nalType & 0x3F) << 1);
                b[5] = 0x01; // temporal_id_plus1 = 1
                if (payloadLen > 0) b[6] = 0x80;
                return b;
            }
            var ftyp = new byte[24];
            BinaryPrimitives.WriteUInt32BigEndian(ftyp, 24);
            "ftypmp42\0\0\0\0mp42isom"u8.CopyTo(ftyp.AsSpan(4));

            // 1) C1: MP4 com audio AAC (mp4a, FixedSampleSize=0) intercalado + quadros P pequenos (<64 B) + ctts v1 negativo + elst com empty edit!
            var aacNoise = new byte[1200];
            new Random(7).NextBytes(aacNoise);
            for (var i = 0; i < aacNoise.Length; i += 4) aacNoise[i] |= 0x80; // evita parecer NALU valido
            var smallPFrame = MakeH264Nalu(0x41, 18); // < 64 B (C3!)
            var bigIFrame = MakeH264Nalu(0x65, 180);
            var aacPayload = bigIFrame.Concat(smallPFrame).Concat(aacNoise).Concat(bigIFrame).Concat(smallPFrame).ToArray();
            var aacMdat = Box("mdat", aacPayload);
            var aacBroken = Path.Combine(dir, "iphone_aac.mp4");
            File.WriteAllBytes(aacBroken, ftyp.Concat(aacMdat).ToArray());

            // Referencia com mp4a + ctts v1 (offset -1001) + elst (entry 0 empty edit media_time=-1 dur=1001, entry 1 real dur=5000)
            var cttsV1 = Box("ctts", [1, 0, 0, 0], U32(2), U32(1), U32(unchecked((uint)(-1001))), U32(1), U32(1001));
            var elst2 = Box("elst", U32(0), U32(2),
                U32(1001), U32(unchecked((uint)(-1))), U32(0x00010000), // empty edit!
                U32(5000), U32(0), U32(0x00010000)); // media real
            var edts2 = Box("edts", elst2);
            var aacRefMoov = BuildCustomRefMoov("avc1", "mp4a", 0, cttsV1, edts2);
            var aacRef = Path.Combine(dir, "iphone_ref.mp4");
            File.WriteAllBytes(aacRef, ftyp.Concat(aacMdat).Concat(aacRefMoov).ToArray());

            var rAac = CorruptedMediaRepairer.RepairFileAsync(aacBroken, aacRef).GetAwaiter().GetResult();
            Assert.True(rAac.Success, rAac.Error ?? rAac.Summary);
            Assert.Equal(4, rAac.VideoFrames, "C1+C3: preservou os 4 quadros (incluindo P-frames de 18B) mesmo com chunk AAC intercalado");
            Assert.True(rAac.Summary.Contains("mp4a", StringComparison.OrdinalIgnoreCase), "C1: informa explicitamente ausencia de faixa AAC");
            var outAacBytes = File.ReadAllBytes(rAac.OutputPath!);
            var cttsPos = outAacBytes.AsSpan().IndexOf("ctts"u8);
            Assert.True(cttsPos >= 4 && outAacBytes[cttsPos + 4] == 1, "A1: preservou ctts versao 1 assinada");
            var elstPos = outAacBytes.AsSpan().IndexOf("elst"u8);
            Assert.True(elstPos >= 4, "A2: elst presente");
            Assert.Equal(1001u, BinaryPrimitives.ReadUInt32BigEndian(outAacBytes.AsSpan(elstPos + 12, 4)), "A2: nao sobrescreveu empty edit (entry 0)");
            Assert.Equal(4004u, BinaryPrimitives.ReadUInt32BigEndian(outAacBytes.AsSpan(elstPos + 24, 4)), "A2: atualizou duracao real na entry 1");

            // 2) C4: forceRebuild em MP4 faststart (ftyp + moov + mdat) NAO pode duplicar o box moov!
            var fastStart = Path.Combine(dir, "faststart.mp4");
            File.WriteAllBytes(fastStart, ftyp.Concat(aacRefMoov).Concat(aacMdat).ToArray());
            var rFast = CorruptedMediaRepairer.RepairFileAsync(fastStart, aacRef, forceRebuild: true).GetAwaiter().GetResult();
            Assert.True(rFast.Success, rFast.Error ?? rFast.Summary);
            var fastBytes = File.ReadAllBytes(rFast.OutputPath!);
            int moovCount = 0;
            for (long p = 0; p + 8 <= fastBytes.Length;)
            {
                uint sz32 = BinaryPrimitives.ReadUInt32BigEndian(fastBytes.AsSpan((int)p, 4));
                var cc = Encoding.ASCII.GetString(fastBytes, (int)p + 4, 4);
                long bsz = sz32 == 1 ? (long)BinaryPrimitives.ReadUInt64BigEndian(fastBytes.AsSpan((int)p + 8, 8)) : sz32;
                if (cc == "moov") moovCount++;
                if (bsz < 8) break;
                p += bsz;
            }
            Assert.Equal(1, moovCount, "C4: faststart forceRebuild removeu moov antigo e gravou exatamente 1 moov");

            // 3) C2: video Sony RTMD + PCM onde 100% do audio foi corrompido/perdido (0 chunks validos) -> NAO descarta GOPs intermediarios!
            var rtmd = new byte[512];
            rtmd[0] = 0x00; rtmd[1] = 0x1C; rtmd[2] = 0x01; rtmd[3] = 0x00; rtmd[19] = 0x1E;
            new byte[] { 0x06, 0x0E, 0x2B, 0x34 }.CopyTo(rtmd, 28);
            var audI = new byte[] { 0, 0, 0, 2, 0x09, 0x10 };
            var fI = audI.Concat(MakeH264Nalu(0x65, 140)).ToArray();
            var audP = new byte[] { 0, 0, 0, 2, 0x09, 0x30 };
            var fP = audP.Concat(MakeH264Nalu(0x41, 120)).ToArray();
            var badAudio = new byte[4096];
            new Random(99).NextBytes(badAudio); // ruido branco (>11.000 delta) em todos os 3 GOPs
            var noAudPayload = rtmd.Concat(fI).Concat(fP).Concat(badAudio)
                .Concat(rtmd).Concat(fI).Concat(fP).Concat(badAudio)
                .Concat(rtmd).Concat(fI).Concat(fP).Concat(badAudio).ToArray();
            var noAudBroken = Path.Combine(dir, "sem_audio.mp4");
            File.WriteAllBytes(noAudBroken, ftyp.Concat(Box("mdat", noAudPayload)).ToArray());
            var noAudRef = Path.Combine(dir, "sem_audio_ref.mp4");
            File.WriteAllBytes(noAudRef, ftyp.Concat(Box("mdat", noAudPayload)).Concat(BuildTestReferenceMoov(512, 1024)).ToArray());
            var rNoAud = CorruptedMediaRepairer.RepairFileAsync(noAudBroken, noAudRef).GetAwaiter().GetResult();
            Assert.True(rNoAud.Success, rNoAud.Error ?? rNoAud.Summary);
            Assert.Equal(6, rNoAud.VideoFrames, "C2: preservou todos os 6 quadros (3 GOPs) mesmo com audio PCM totalmente corrompido/perdido");
            Assert.Equal(0, rNoAud.AudioChunks);

            // 4) C3: HEVC (hvc1) com SUFFIX_SEI (40) apos VCL -> preserva todos os quadros!
            var hevcF1 = MakeHevcNalu(19, 2200).Concat(MakeHevcNalu(40, 16)).ToArray(); // IDR + SUFFIX_SEI
            var hevcF2 = MakeHevcNalu(1, 24).Concat(MakeHevcNalu(40, 12)).ToArray();    // TRAIL_R pequeno (<64 B) + SUFFIX_SEI
            var hevcPayload = hevcF1.Concat(hevcF2).Concat(hevcF1).Concat(hevcF2).ToArray();
            var hevcBroken = Path.Combine(dir, "hevc_suffix.mp4");
            File.WriteAllBytes(hevcBroken, ftyp.Concat(Box("mdat", hevcPayload)).ToArray());
            var hevcRef = Path.Combine(dir, "hevc_ref.mp4");
            File.WriteAllBytes(hevcRef, ftyp.Concat(Box("mdat", hevcPayload)).Concat(BuildCustomRefMoov("hvc1", null, 0, null, null)).ToArray());
            var rHevc = CorruptedMediaRepairer.RepairFileAsync(hevcBroken, hevcRef).GetAwaiter().GetResult();
            Assert.True(rHevc.Success, rHevc.Error ?? rHevc.Summary);
            Assert.Equal(4, rHevc.VideoFrames, "C3: HEVC com SUFFIX_SEI(40) e TRAIL_R pequeno preservou 4/4 quadros");
            Assert.Equal(2, rHevc.KeyFrames);

            // 5) M5: WAV com 'data' dentro de chunk LIST/INFO + PNG com IHDR truncado
            var wavWithInfo = Path.Combine(dir, "info_data.wav");
            var fmtChunk = new byte[24]; "fmt "u8.CopyTo(fmtChunk); BinaryPrimitives.WriteUInt32LittleEndian(fmtChunk.AsSpan(4), 16);
            var infoBody = "INFOINAM\x08\x00\x00\x00mydata!\0"u8.ToArray(); // contem a palavra "data" dentro do texto!
            var listChunk = new byte[8 + infoBody.Length]; "LIST"u8.CopyTo(listChunk); BinaryPrimitives.WriteUInt32LittleEndian(listChunk.AsSpan(4), (uint)infoBody.Length); infoBody.CopyTo(listChunk, 8);
            var dataChunk = new byte[8 + 32]; "data"u8.CopyTo(dataChunk); // tamanho zerado (corrompido)
            var wavBytes = new byte[12 + fmtChunk.Length + listChunk.Length + dataChunk.Length];
            "RIFF"u8.CopyTo(wavBytes); "WAVE"u8.CopyTo(wavBytes.AsSpan(8));
            fmtChunk.CopyTo(wavBytes, 12); listChunk.CopyTo(wavBytes, 12 + fmtChunk.Length); dataChunk.CopyTo(wavBytes, 12 + fmtChunk.Length + listChunk.Length);
            File.WriteAllBytes(wavWithInfo, wavBytes);
            var rWav = CorruptedMediaRepairer.RepairFileAsync(wavWithInfo).GetAwaiter().GetResult();
            Assert.True(rWav.Success);
            var fixedWav = File.ReadAllBytes(rWav.OutputPath!);
            var realDataOff = 12 + fmtChunk.Length + listChunk.Length;
            Assert.Equal(32u, BinaryPrimitives.ReadUInt32LittleEndian(fixedWav.AsSpan(realDataOff + 4, 4)), "M5: atualizou o chunk data real e ignorou texto 'data' em LIST/INFO");

            var badPng = Path.Combine(dir, "ihdr_trunc.png");
            File.WriteAllBytes(badPng, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H']);
            var rBadPng = CorruptedMediaRepairer.RepairFileAsync(badPng).GetAwaiter().GetResult();
            Assert.True(!rBadPng.Success, "M5: PNG sem IHDR integro e recusado em vez de gerar arquivo invalido");

            // 6) A3: cancelamento antes de iniciar retorna RepairResult cancelado sem lancar TaskCanceledException
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var rCanc = CorruptedMediaRepairer.RepairFileAsync(aacBroken, aacRef, ct: cts.Token).GetAwaiter().GetResult();
            Assert.True(!rCanc.Success && rCanc.Error == "cancelado", "A3: cancelamento devolve resultado limpo sem excecao nao tratada");
        });

        test("DiagnosticLog v5.3.0: auto-exclusao por idade (7d), teto rigido de tamanho, scrubbing e coleta somente-leitura do DaVinci", s =>
        {
            var dataDir = s.Dir("diag-v530");
            var log = new DiagnosticLog(dataDir, elevated: false);
            var now = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

            // 1. Cria arquivo expirado (10 dias atras) -> Prune deve auto-excluir
            Directory.CreateDirectory(log.DirPath);
            var expired = Path.Combine(log.DirPath, "diag-2026-12-10.jsonl");
            File.WriteAllText(expired, "{\"utc\":\"2026-12-10T00:00:00Z\",\"level\":\"info\",\"source\":\"vazante\",\"message\":\"velho\"}\n");
            File.SetLastWriteTimeUtc(expired, now.AddDays(-10));
            var (delAge, freedAge) = log.Prune(nowUtc: now, maxAgeDays: 7);
            Assert.Equal(1, delAge, "removeu arquivo com mais de 7 dias");
            Assert.True(freedAge > 0 && !File.Exists(expired));

            // 2. Rotacao e teto total rigido (simula maxFileBytes=512 B, maxTotalBytes=1200 B) -> nunca acumula!
            for (var i = 0; i < 20; i++)
                log.Write("warn", "reparo", $@"Erro {i} ao abrir C:\Users\teste\Videos\clipe_{i}.mp4", nowUtc: now.AddSeconds(i), maxFileBytes: 512, maxTotalBytes: 1200);
            var (files, bytes) = log.GetFootprint();
            Assert.True(files >= 1 && bytes <= 1200 + 512, $"teto respeitado: {files} arq, {bytes} B");

            // 3. Scrubbing remove caminhos pessoais + ReadRecent inclui erros do DaVinci sem copiar arquivo para diagnostico/
            var drPath = Path.Combine(s.Dir("davinci"), "ResolveDebug.txt");
            File.WriteAllText(drPath,
                "[0x0001] | Main | INFO | 2026-12-22 09:00:00 | Normal startup ok\n" +
                "[0x0002] | GPU  | ERROR | 2026-12-22 09:01:00 | CUDA GPU memory full on C:\\Users\\teste\\render.mov\n" +
                "[0x0003] | IO   | WARNING | 2026-12-22 09:02:00 | Media offline detected\n");
            var recent = log.ReadRecent(max: 30, includeDaVinci: true, daVinciLogPath: drPath);
            Assert.True(recent.Any(e => e.Source == "reparo" && e.Message.Contains("<caminho>") && !e.Message.Contains(@"C:\Users")), "scrubbing mascarou caminho local");
            Assert.True(recent.Any(e => e.Source == "davinci" && e.Level == "error" && e.Message.Contains("CUDA") && e.Message.Contains("<caminho>")), "coletou erro CUDA do DaVinci com scrubbing");
            Assert.True(recent.Any(e => e.Source == "davinci" && e.Level == "warn" && e.Message.Contains("Media offline")), "coletou aviso Media offline do DaVinci");
            Assert.True(!recent.Any(e => e.Source == "davinci" && e.Message.Contains("Normal startup")), "ignorou linha INFO comum do DaVinci");

            // 4. Modo elevado isolado nao grava e Clear limpa tudo
            var elevLog = new DiagnosticLog(s.Dir("diag-elev"), elevated: true);
            elevLog.Write("error", "vazante", "nao deve gravar");
            Assert.Equal(0, elevLog.GetFootprint().Files);
            Assert.True(log.Clear() >= 1 && log.GetFootprint().Files == 0, "Clear esvaziou pasta diagnostico/");
        });
    }

    static byte[] BuildCustomRefMoov(string vidCodec, string? audCodec, int audFixedSize, byte[]? cttsBox, byte[]? edtsBox)
    {
        static byte[] Box(string cc, params byte[][] parts)
        {
            var len = 8 + parts.Sum(p => p.Length);
            var r = new byte[len];
            BinaryPrimitives.WriteUInt32BigEndian(r, (uint)len);
            Encoding.ASCII.GetBytes(cc).CopyTo(r, 4);
            var o = 8;
            foreach (var p in parts) { p.CopyTo(r, o); o += p.Length; }
            return r;
        }
        static byte[] U32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); return b; }

        var mvhdBody = new byte[100];
        BinaryPrimitives.WriteUInt32BigEndian(mvhdBody.AsSpan(12, 4), 30000);
        var mvhd = Box("mvhd", mvhdBody);

        var tkhd = Box("tkhd", new byte[84]);
        var mdhdB = new byte[24]; BinaryPrimitives.WriteUInt32BigEndian(mdhdB.AsSpan(12, 4), 30000);
        var mdhd = Box("mdhd", mdhdB);
        var hdlrB = new byte[24]; Encoding.ASCII.GetBytes("vide").CopyTo(hdlrB, 8);
        var hdlr = Box("hdlr", hdlrB);
        var vmhd = Box("vmhd", new byte[8]);
        var dinf = Box("dinf", Box("dref", new byte[8]));
        var stsdB = new byte[24]; BinaryPrimitives.WriteUInt32BigEndian(stsdB.AsSpan(4, 4), 1); BinaryPrimitives.WriteUInt32BigEndian(stsdB.AsSpan(8, 4), 16); Encoding.ASCII.GetBytes(vidCodec).CopyTo(stsdB, 12);
        var stsd = Box("stsd", stsdB);
        var stts = Box("stts", U32(0), U32(1), U32(2), U32(1001));
        var stsc = Box("stsc", U32(0), U32(1), U32(1), U32(15), U32(1));
        var stsz = Box("stsz", U32(0), U32(0), U32(2));
        var stco = Box("stco", U32(0), U32(1), U32(192));
        var stblParts = new List<byte[]> { stsd, stts };
        if (cttsBox is not null) stblParts.Add(cttsBox);
        stblParts.AddRange([stsc, stsz, stco]);
        var trakParts = new List<byte[]> { tkhd };
        if (edtsBox is not null) trakParts.Add(edtsBox);
        trakParts.Add(Box("mdia", mdhd, hdlr, Box("minf", vmhd, dinf, Box("stbl", stblParts.ToArray()))));
        var vidTrak = Box("trak", trakParts.ToArray());

        if (audCodec is null) return Box("moov", mvhd, vidTrak);
        var aTkhd = Box("tkhd", new byte[84]);
        var aMdhdB = new byte[24]; BinaryPrimitives.WriteUInt32BigEndian(aMdhdB.AsSpan(12, 4), 48000);
        var aMdhd = Box("mdhd", aMdhdB);
        var aHdlrB = new byte[24]; Encoding.ASCII.GetBytes("soun").CopyTo(aHdlrB, 8);
        var aHdlr = Box("hdlr", aHdlrB);
        var smhd = Box("smhd", new byte[8]);
        var aStsdB = new byte[24]; BinaryPrimitives.WriteUInt32BigEndian(aStsdB.AsSpan(4, 4), 1); BinaryPrimitives.WriteUInt32BigEndian(aStsdB.AsSpan(8, 4), 16); Encoding.ASCII.GetBytes(audCodec).CopyTo(aStsdB, 12);
        var aStsd = Box("stsd", aStsdB);
        var aStts = Box("stts", U32(0), U32(1), U32(2), U32(1024));
        var aStsc = Box("stsc", U32(0), U32(1), U32(1), U32(1), U32(1));
        var aStsz = Box("stsz", U32(0), U32((uint)audFixedSize), U32(2));
        var aStco = Box("stco", U32(0), U32(1), U32(192));
        var audTrak = Box("trak", aTkhd, Box("mdia", aMdhd, aHdlr, Box("minf", smhd, dinf, Box("stbl", aStsd, aStts, aStsc, aStsz, aStco))));
        return Box("moov", mvhd, vidTrak, audTrak);
    }

    static byte[] BuildTestReferenceMoov(int rtmdSize, int pcmSpc, uint vidTimescale = 30000, uint vidDelta = 1001, int ppsCount = 1)
    {
        static byte[] Box(string cc, params byte[][] parts)
        {
            var len = 8 + parts.Sum(p => p.Length);
            var r = new byte[len];
            BinaryPrimitives.WriteUInt32BigEndian(r, (uint)len);
            Encoding.ASCII.GetBytes(cc).CopyTo(r, 4);
            var o = 8;
            foreach (var p in parts) { p.CopyTo(r, o); o += p.Length; }
            return r;
        }
        static byte[] U32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); return b; }

        var mvhdBody = new byte[100];
        BinaryPrimitives.WriteUInt32BigEndian(mvhdBody.AsSpan(12, 4), vidTimescale);
        var mvhd = Box("mvhd", mvhdBody);

        byte[] BuildAvcC(int numPps)
        {
            var body = new List<byte>
            {
                1, 0x64, 0x00, 0x33, 0xFF, // version, profile, compat, level, 4-byte NAL length
                0xE1, 0x00, 0x04, 0x67, 0x64, 0x00, 0x33, // 1 SPS (4 bytes)
                (byte)numPps,
            };
            for (var i = 0; i < numPps; i++)
            {
                body.Add(0x00); body.Add(0x03);
                body.Add(0x68); body.Add((byte)(0xEE + i)); body.Add(0x3C);
            }
            return Box("avcC", body.ToArray());
        }

        byte[] MakeTrak(string handler, string codec, uint ts, uint delta, int fixedSz, int spc)
        {
            var tkhd = Box("tkhd", new byte[84]);
            var mdhdB = new byte[24]; BinaryPrimitives.WriteUInt32BigEndian(mdhdB.AsSpan(12, 4), ts);
            var mdhd = Box("mdhd", mdhdB);
            var hdlrB = new byte[24]; Encoding.ASCII.GetBytes(handler).CopyTo(hdlrB, 8);
            var hdlr = Box("hdlr", hdlrB);
            var mhdr = Box(handler == "vide" ? "vmhd" : handler == "soun" ? "smhd" : "nmhd", new byte[8]);
            var dinf = Box("dinf", Box("dref", new byte[8]));
            byte[] stsd;
            if (handler == "vide")
            {
                var avcC = BuildAvcC(ppsCount);
                var avc1 = Box(codec, new byte[78], avcC);
                stsd = Box("stsd", U32(0), U32(1), avc1);
            }
            else
            {
                var stsdB = new byte[24]; BinaryPrimitives.WriteUInt32BigEndian(stsdB.AsSpan(4, 4), 1); BinaryPrimitives.WriteUInt32BigEndian(stsdB.AsSpan(8, 4), 16); Encoding.ASCII.GetBytes(codec).CopyTo(stsdB, 12);
                stsd = Box("stsd", stsdB);
            }
            var stts = Box("stts", U32(0), U32(1), U32(2), U32(delta));
            var stsc = Box("stsc", U32(0), U32(1), U32(1), U32((uint)spc), U32(1));
            var stsz = Box("stsz", U32(0), U32((uint)fixedSz), U32(2));
            var stco = Box("stco", U32(0), U32(1), U32(192));
            return Box("trak", tkhd, Box("mdia", mdhd, hdlr, Box("minf", mhdr, dinf, Box("stbl", stsd, stts, stsc, stsz, stco))));
        }

        return Box("moov", mvhd,
            MakeTrak("vide", "avc1", vidTimescale, vidDelta, 0, 15),
            MakeTrak("soun", "twos", 48000, 1, 4, pcmSpc),
            MakeTrak("meta", "rtmd", vidTimescale, vidDelta, rtmdSize, 15));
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

    static byte[] BuildSonyXavcClip()
    {
        using var ms = new MemoryStream();
        void Box(string cc, byte[] payload)
        {
            var hdr = new byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(hdr, (uint)(8 + payload.Length));
            Encoding.ASCII.GetBytes(cc).CopyTo(hdr, 4);
            ms.Write(hdr);
            ms.Write(payload);
        }
        Box("ftyp", Encoding.ASCII.GetBytes("XAVC\0\0\0\0XAVCmp42iso2"));
        Box("uuid", new byte[32]);
        Box("mdat", Enumerable.Repeat((byte)0x5A, 128).ToArray());
        // moov contendo atomo mvhd v0 com data real 2026-12-15 18:40:00 UTC (epoca QuickTime 1904-01-01)
        var mvhdPayload = new byte[24];
        var qtSecs = (uint)(new DateTime(2026, 12, 15, 18, 40, 0, DateTimeKind.Utc) - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        BinaryPrimitives.WriteUInt32BigEndian(mvhdPayload.AsSpan(4), qtSecs);
        BinaryPrimitives.WriteUInt32BigEndian(mvhdPayload.AsSpan(8), qtSecs);
        using var moovMs = new MemoryStream();
        var mvhdHdr = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(mvhdHdr, (uint)(8 + mvhdPayload.Length));
        "mvhd"u8.CopyTo(mvhdHdr.AsSpan(4));
        moovMs.Write(mvhdHdr);
        moovMs.Write(mvhdPayload);
        Box("moov", moovMs.ToArray());
        return ms.ToArray();
    }

    static byte[] BuildCameraExFatImage(byte[] jpgPhoto, byte[] xavcVideo)
    {
        const int sec = 512, spc = 2, cs = sec * spc, fatOffSec = 8, heapOffSec = 32, clusterCount = 40;
        var img = new byte[(heapOffSec + clusterCount * spc) * sec];
        "EXFAT   "u8.CopyTo(img.AsSpan(3));
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(80), fatOffSec);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(84), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(88), heapOffSec);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(92), clusterCount);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(96), 2);
        img[108] = 9;
        img[109] = 1; // 1024 B/cluster
        img[510] = 0x55; img[511] = 0xAA;

        var heapOff = heapOffSec * sec;
        var rootOff = heapOff; // cluster 2
        // Bitmap no cluster 3: clusters 2 e 3 ocupados (bits 0 e 1), clusters 4..39 livres
        img[rootOff] = 0x81;
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(rootOff + 20), 3);
        BinaryPrimitives.WriteUInt64LittleEndian(img.AsSpan(rootOff + 24), 8);
        img[heapOff + (3 - 2) * cs] = 0b0000_0011;

        // 1. Pasta apagada DCIM (0x05 + attr 0x10) no cluster 4 (filhos la dentro ainda com 0x85!)
        var d1 = rootOff + 32;
        img[d1] = 0x05; img[d1 + 1] = 2; BinaryPrimitives.WriteUInt16LittleEndian(img.AsSpan(d1 + 4), 0x10);
        img[d1 + 32] = 0x40; img[d1 + 33] = 0x02; img[d1 + 35] = 4;
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(d1 + 32 + 20), 4);
        BinaryPrimitives.WriteUInt64LittleEndian(img.AsSpan(d1 + 32 + 24), (ulong)cs);
        img[d1 + 64] = 0x41;
        Encoding.Unicode.GetBytes("DCIM").CopyTo(img, d1 + 66);

        // Dentro da pasta apagada DCIM (cluster 4): foto DSC001.JPG ainda marcada com 0x85/0xC0/0xC1 no cluster 6!
        var dcimOff = heapOff + (4 - 2) * cs;
        img[dcimOff] = 0x85; img[dcimOff + 1] = 2;
        img[dcimOff + 32] = 0xC0; img[dcimOff + 33] = 0x02; img[dcimOff + 35] = 10;
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(dcimOff + 32 + 20), 6);
        BinaryPrimitives.WriteUInt64LittleEndian(img.AsSpan(dcimOff + 32 + 24), (ulong)jpgPhoto.Length);
        img[dcimOff + 64] = 0xC1;
        Encoding.Unicode.GetBytes("DSC001.JPG").CopyTo(img, dcimOff + 66);
        jpgPhoto.CopyTo(img, heapOff + (6 - 2) * cs);

        // 2. Arquivo apagado estilo camera na raiz: 0x05 com 0xC0/0xC1 (bit 7 mantido nos secundarios) no cluster 8
        var c1 = rootOff + 128;
        img[c1] = 0x05; img[c1 + 1] = 2;
        img[c1 + 32] = 0xC0; img[c1 + 33] = 0x02; img[c1 + 35] = 11;
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(c1 + 32 + 20), 8);
        BinaryPrimitives.WriteUInt64LittleEndian(img.AsSpan(c1 + 32 + 24), (ulong)jpgPhoto.Length);
        img[c1 + 64] = 0xC1;
        Encoding.Unicode.GetBytes("CAM_DEL.JPG").CopyTo(img, c1 + 66);
        jpgPhoto.CopyTo(img, heapOff + (8 - 2) * cs);

        // 3. Video Sony XAVC orfao (sem entrada de diretorio, como apos Quick Format!) no cluster livre 12
        xavcVideo.CopyTo(img, heapOff + (12 - 2) * cs);

        return img;
    }

    static byte[] BuildSonyArwSubIfdSample()
    {
        // TIFF LE (II*) com IFD0 contendo "SONY" + ponteiro SubIFD (0x014A) com 2 strips de dados RAW
        var buf = new byte[4096];
        buf[0] = (byte)'I'; buf[1] = (byte)'I'; buf[2] = 0x2A; buf[3] = 0x00;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), 8); // IFD0 at 8
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8), 2); // 2 tags in IFD0
        // Tag 0x010F Make = "SONY" at offset 100
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(10), 0x010F);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(14), 5);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(18), 100);
        // Tag 0x014A SubIFDs = offset 200
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(22), 0x014A);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(24), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(30), 200);
        Encoding.ASCII.GetBytes("SONY\0").CopyTo(buf, 100);
        Encoding.ASCII.GetBytes("2026:12:15 18:45:10\0").CopyTo(buf, 120);

        // SubIFD at 200: 2 tags (StripOffsets cnt=2 at 300, StripByteCounts cnt=2 at 320)
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(200), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(202), 0x0111);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(204), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(206), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(210), 300);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(214), 0x0117);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(216), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(218), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(222), 320);

        // Strip 0: off=1024 len=1024; Strip 1: off=2048 len=2048 -> fim exato = 4096!
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(300), 1024);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(304), 2048);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(320), 1024);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(324), 2048);
        buf[1024] = 0xAA; buf[4095] = 0xEE;
        return buf;
    }

    static byte[] BuildAvchdMtsSample(int packets)
    {
        var buf = new byte[packets * 192];
        for (var i = 0; i < packets; i++)
        {
            var p = i * 192;
            BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(p), (uint)(i * 100));
            buf[p + 4] = 0x47; // MPEG-TS sync byte
            buf[p + 5] = 0x40;
            buf[p + 6] = 0x11;
            buf[p + 191] = (byte)(i & 0xFF);
        }
        return buf;
    }

    static byte[] BuildExFatBackupBootAndOrphanImage(string fileName, byte[] fileData)
    {
        const int sec = 512, spc = 2, cs = sec * spc, fatOffSec = 32, heapOffSec = 48, clusterCount = 32;
        var img = new byte[(heapOffSec + clusterCount * spc) * sec];
        // Grava o boot exFAT APENAS no Backup Boot Region (Setor 12 = offset 6144), deixando Setor 0 ZERADO!
        var bkp = 12 * sec;
        "EXFAT   "u8.CopyTo(img.AsSpan(bkp + 3));
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(bkp + 80), fatOffSec);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(bkp + 84), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(bkp + 88), heapOffSec);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(bkp + 92), clusterCount);
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(bkp + 96), 2);
        img[bkp + 108] = 9;
        img[bkp + 109] = 1; // 1024 B/cluster
        img[bkp + 510] = 0x55; img[bkp + 511] = 0xAA;

        var heapOff = heapOffSec * sec;
        // Raiz limpa (apos Quick Format): so o bitmap (0x81) no cluster 3 (clusters 2 e 3 ocupados; resto livre)
        img[heapOff] = 0x81;
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(heapOff + 20), 3);
        BinaryPrimitives.WriteUInt64LittleEndian(img.AsSpan(heapOff + 24), 8);
        img[heapOff + (3 - 2) * cs] = 0b0000_0011;

        // Diretorio orfao sobrevivente no cluster livre 7 apontando para fileName no cluster livre 10!
        var orphanOff = heapOff + (7 - 2) * cs;
        img[orphanOff] = 0x85; img[orphanOff + 1] = 2;
        img[orphanOff + 32] = 0xC0; img[orphanOff + 33] = 0x02; img[orphanOff + 35] = (byte)fileName.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(img.AsSpan(orphanOff + 32 + 20), 10);
        BinaryPrimitives.WriteUInt64LittleEndian(img.AsSpan(orphanOff + 32 + 24), (ulong)fileData.Length);
        img[orphanOff + 64] = 0xC1;
        Encoding.Unicode.GetBytes(fileName).CopyTo(img, orphanOff + 66);

        fileData.CopyTo(img, heapOff + (10 - 2) * cs);
        return img;
    }

    static byte[] BuildMiniJpeg() =>
        [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x4A, 0x46, 0xFF, 0xDA, 0x00, 0x04, 0x01, 0x02, 0x11, 0x22, 0xFF, 0xD9];

    sealed class SynchronousProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    sealed class SparseVirtualStream(long length, params (long Offset, byte[] Data)[] segments) : Stream
    {
        long pos;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => pos; set => pos = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => pos = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => pos + offset, _ => length + offset };
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (pos >= length || count <= 0) return 0;
            var take = (int)Math.Min(count, length - pos);
            Array.Clear(buffer, offset, take);
            foreach (var (sOff, data) in segments)
            {
                var start = Math.Max(pos, sOff);
                var end = Math.Min(pos + take, sOff + data.Length);
                if (end > start)
                    Array.Copy(data, start - sOff, buffer, offset + (start - pos), end - start);
            }
            pos += take;
            return take;
        }
    }
}
