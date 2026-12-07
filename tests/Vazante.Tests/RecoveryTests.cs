using System.Security.Cryptography;
using System.Text;
using Vazante.Core;

static class RecoveryTests
{
    const uint OtherVolume = 0xFFFFFFF0;

    static IReadOnlyList<DeletedFile> Parse(byte[] image) => new NtfsParser(new MemoryStream(image)).ScanDeleted();

    static (RecoverySession Session, string Image) Open(Sandbox s, uint sourceSerial = OtherVolume, string[]? zones = null)
    {
        var image = Path.Combine(s.Dir("origem"), "disco.img");
        File.WriteAllBytes(image, NtfsImage.Build());
        File.SetAttributes(image, FileAttributes.ReadOnly);
        return (new RecoverySession(s.Env, () => new AlignedStream(File.OpenRead(image)), sourceSerial, zones ?? []), image);
    }

    public static void Register(Action<string, Action<Sandbox>> test)
    {
        test("NTFS: lista apagados com caminho, estado e nome longo", _ =>
        {
            var files = Parse(NtfsImage.Build()).ToDictionary(f => f.Name);
            Assert.True(!files.ContainsKey("vivo.txt") && !files.ContainsKey("rasgado.txt") && !files.ContainsKey("LONGNA~1.TXT"));
            Assert.True(files.ContainsKey("nome longo.txt"));
            Assert.Equal("fotos", files["nota.txt"].Folder);
            Assert.Equal(18L, files["nota.txt"].Size);
            Assert.Equal("velha", files["grande.bin"].Folder);
            Assert.True(files["grande.bin"].Runs.SequenceEqual([new Run(40, 1), new Run(30, 1), new Run(-1, 1), new Run(41, 1)]));
            Assert.Equal(Recoverability.Good, files["grande.bin"].State);
            Assert.Equal(Recoverability.Lost, files["reusado.bin"].State);
            Assert.Equal(Recoverability.Partial, files["meio.bin"].State);
            Assert.Equal(Recoverability.Lost, files["comprimido.bin"].State);
            Assert.Equal("_sem-pasta", files[".."].Folder);
        });

        test("NTFS: leitura do volume sempre alinhada em setor", _ =>
        {
            var strict = new NtfsParser(new AlignedStream(new SectorStream(NtfsImage.Build())));
            Assert.Equal(Parse(NtfsImage.Build()).Count, strict.ScanDeleted().Count);
        });

        test("NTFS: imagem truncada, lixo ou nao NTFS nao derruba", _ =>
        {
            Assert.Throws<InvalidDataException>(() => Parse(new byte[8192]));
            Assert.Throws<InvalidDataException>(() => Parse(new byte[100]));
            var image = NtfsImage.Build();
            Parse(image[..(101 * NtfsImage.Cluster)]);
            var random = new Random(1);
            for (var round = 0; round < 3000; round++)
            {
                var hostile = (byte[])image.Clone();
                for (var i = 0; i < 30; i++)
                {
                    var record = random.Next(2) == 0 ? 4 * NtfsImage.Cluster : 100 * NtfsImage.Cluster;
                    hostile[random.Next(3) == 0 ? random.Next(0x50) : record + random.Next(16 * NtfsImage.Record)] = (byte)random.Next(256);
                }
                try { Parse(hostile); }
                catch (InvalidDataException) { }
            }
        });

        test("bitmap grande e lido em paginas", _ =>
        {
            var files = new NtfsParser(new AlignedStream(new MemoryStream(NtfsImage.Build())), bitmapPage: 8).ScanDeleted().ToDictionary(f => f.Name);
            Assert.Equal(Recoverability.Lost, files["alto-ocupado.bin"].State);
            Assert.Equal(Recoverability.Good, files["alto-livre.bin"].State);
            Assert.Equal(Recoverability.Partial, files["meio.bin"].State);
        });

        test("bitmap ilegivel: falha fechada, so residente e recuperado", s =>
        {
            var noRecord = NtfsImage.Build();
            Array.Clear(noRecord, 4 * NtfsImage.Cluster + 6 * NtfsImage.Record, NtfsImage.Record);
            foreach (var open in new Func<Stream>[] { () => new MemoryStream(noRecord), () => new BadCluster(NtfsImage.Build(), 10) })
            {
                using var session = new RecoverySession(s.Env, open, OtherVolume, []);
                var files = session.ScanAsync().Result;
                Assert.True(files.Where(f => f.Resident is null).All(f => f.State == Recoverability.Lost));
                var result = session.RecoverAsync(files, s.Dir("destino")).Result;
                Assert.True(result.Files.Where(f => f.Path is not null).All(f => f.Source.Resident is not null));
                Assert.True(result.Files.Any(f => f.Path is not null));
            }
        });

        test("escrita recusa junction que desvia o caminho", s =>
        {
            var target = s.Dir("alvo");
            var link = s.Junction(Path.Combine(s.Dir("destino"), "atalho"), target);
            Assert.Throws<LinkException>(() => Native.CreateNewVerified(Path.Combine(link, "x.bin")).Dispose());
            Assert.Throws<LinkException>(() => Native.PinDirectory(link).Dispose());
            Assert.Equal(0, Directory.GetFileSystemEntries(target).Length);

            var real = s.Dir("presa");
            using (Native.PinDirectory(real))
                Assert.Throws<IOException>(() => Directory.Move(real, real + "-trocada"));
            Directory.Move(real, real + "-trocada");
        });

        test("junction num nivel acima: pin e destino recusados", s =>
        {
            var target = s.Dir("alvo");
            var inside = s.Dir(Path.Combine("alvo", "sub"));
            var link = s.Junction(Path.Combine(s.Dir("destino"), "atalho"), target);
            // "sub" em si e uma pasta comum; so o caminho passa pelo junction.
            var through = Path.Combine(link, "sub");
            Assert.Throws<LinkException>(() => Native.PinDirectory(through).Dispose());
            using (Native.PinDirectory(inside.ToUpperInvariant())) { }

            var (session, _) = Open(s);
            using var disposing = session;
            Assert.Equal("link", session.RecoverAsync(session.ScanAsync().Result, through).Result.Error);
            Assert.Equal(0, Directory.GetFileSystemEntries(inside).Length);
        });

        test("junction plantado no meio da recuperacao interrompe sem escrever no alvo", s =>
        {
            var (session, _) = Open(s);
            using var disposing = session;
            var files = session.ScanAsync().Result;
            var ordered = new[] { files.Single(f => f.Name == "CON.txt"), files.Single(f => f.Name == "nota.txt") };
            var destination = s.Dir("destino");
            var target = s.Dir("alvo");
            var result = session.RecoverAsync(ordered, destination, new Now(n =>
            {
                var folder = Directory.GetDirectories(Path.Combine(destination, RecoverySession.FolderName)).Single();
                Assert.Throws<IOException>(() => Directory.Move(folder, folder + "-trocada"));
                s.Junction(Path.Combine(folder, "fotos"), target);
            })).Result;
            Assert.Equal("link", result.Error);
            Assert.Equal(1, result.Files.Count);
            Assert.Equal(0, Directory.GetFileSystemEntries(target).Length);
        });

        test("elevado: nao grava diario nem atividade", s =>
        {
            var env = s.Env with { Elevated = true };
            var file = s.File(@"cache\a");
            var moved = new Batches(env).QuarantineAsync([s.Entry(file)]).Result;
            Assert.True(moved.Aborted && File.Exists(file));
            env.Activity.Add(new(DateTime.UtcNow, "a", "b", 1, 0, 1, null));
            var image = NtfsImage.Build();
            using (var session = new RecoverySession(env, () => new MemoryStream(image), OtherVolume, []))
                Assert.Equal<string?>(null, session.RecoverAsync(session.ScanAsync().Result, s.Dir("destino")).Result.Error);
            Assert.True(!Directory.Exists(s.Data));
        });

        test("C6: recupera em pasta nova de outro volume, com conteudo certo", s =>
        {
            var (session, image) = Open(s);
            using var _ = session;
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(image)));
            var files = session.ScanAsync().Result;
            var destination = s.Dir("destino");
            var result = session.RecoverAsync(files, destination).Result;
            Assert.Equal<string?>(null, result.Error);
            Assert.Equal(Path.Combine(destination, RecoverySession.FolderName), Path.GetDirectoryName(result.Folder));

            RecoveredFile Of(string name) => result.Files.Single(f => f.Source.Name == name);
            Assert.Equal("conteudo residente", File.ReadAllText(Path.Combine(result.Folder!, "fotos", "nota.txt")));
            var big = File.ReadAllBytes(Of("grande.bin").Path!);
            Assert.Equal(3 * NtfsImage.Cluster + 100, big.Length);
            Assert.True(big[0] == 'A' && big[NtfsImage.Cluster] == 'B' && big[2 * NtfsImage.Cluster] == 0 && big[^1] == 'C');
            var half = File.ReadAllBytes(Of("meio.bin").Path!);
            Assert.True(half[0] == 'M' && half[NtfsImage.Cluster] == 0); // cluster reaproveitado nao vaza
            Assert.Equal(Recoverability.Partial, Of("meio.bin").Outcome);
            Assert.Equal(Recoverability.Lost, Of("reusado.bin").Outcome);
            Assert.Equal<string?>(null, Of("reusado.bin").Path);
            Assert.True(result.Files.Where(f => f.Path is not null).All(f => PathUtil.IsInside(f.Path!, result.Folder!)));
            Assert.Equal("_CON.txt", Path.GetFileName(Of("CON.txt").Path));

            var again = session.RecoverAsync(files, destination).Result;
            Assert.True(again.Folder != result.Folder);

            // C2: origem intacta, sem diario nem nada novo ao lado dela.
            Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(image))));
            Assert.Equal(1, Directory.GetFileSystemEntries(Path.GetDirectoryName(image)!).Length);
            Assert.True(!Directory.Exists(s.Env.JournalDir));
        });

        test("C6: destino recusado (mesmo volume, zona, junction)", s =>
        {
            var destination = s.Dir("destino");
            var serial = Native.Identify(destination)!.Value.Volume;
            var (same, _) = Open(s, serial);
            using (same)
            {
                var result = same.RecoverAsync(same.ScanAsync().Result, destination).Result;
                Assert.Equal("mesmo volume da origem", result.Error);
            }
            File.SetAttributes(Path.Combine(s.Vol, "origem", "disco.img"), FileAttributes.Normal);
            var (session, _) = Open(s, zones: [s.Dir("zona")]);
            using var disposing = session;
            var files = session.ScanAsync().Result;
            Assert.Equal("zona da tarefa", session.RecoverAsync(files, s.Dir(@"zona\sub")).Result.Error);
            s.Junction(Path.Combine(destination, RecoverySession.FolderName), s.Dir("alvo"));
            Assert.Equal("link", session.RecoverAsync(files, destination).Result.Error);
            Assert.Equal(0, Directory.GetFileSystemEntries(destination).Count(e => !e.EndsWith(RecoverySession.FolderName)));
            Assert.Equal(0, Directory.GetFileSystemEntries(Path.Combine(s.Vol, "alvo")).Length);
        });

        test("C6: cancelar ou erro de destino volta para Listado", s =>
        {
            var (session, _) = Open(s);
            using var disposing = session;
            var files = session.ScanAsync().Result;
            var broken = s.Dir("quebrado");
            File.WriteAllText(Path.Combine(broken, RecoverySession.FolderName), "arquivo no lugar da pasta");
            Assert.True(session.RecoverAsync(files, broken).Result.Error is not null);

            using var cancel = new CancellationTokenSource();
            var result = session.RecoverAsync(files, s.Dir("destino"), new Now(n => cancel.Cancel()), cancel.Token).Result;
            Assert.True(result.Cancelled);
            Assert.Equal(1, result.Files.Count);
            Assert.Equal(files.Count, session.RecoverAsync(files, s.Dir("destino")).Result.Files.Count);
        });

        test("recuperacao: um arquivo que falha nao derruba os outros", s =>
        {
            var (session, _) = Open(s);
            using var disposing = session;
            var all = session.ScanAsync().Result.ToDictionary(f => f.Name);
            var destination = s.Dir("destino");
            // Depois do primeiro, um arquivo ocupa o lugar da pasta "fotos": so o segundo pode falhar.
            var block = new Now(n =>
            {
                if (n == 1) File.WriteAllText(Path.Combine(Directory.GetDirectories(Path.Combine(destination, RecoverySession.FolderName)).Single(), "fotos"), "x");
            });
            var result = session.RecoverAsync([all["grande.bin"], all["nota.txt"], all["CON.txt"]], destination, block).Result;
            Assert.Equal<string?>(null, result.Error);
            Assert.Equal(3, result.Files.Count);
            Assert.Equal(2, result.Files.Count(f => f.Path is not null));
            Assert.True(result.Files[1].Reason is not null && result.Folder is not null);
        });

        test("C2: segura a trava da varredura ate fechar", s =>
        {
            var (session, _) = Open(s);
            using (session)
            {
                session.ScanAsync().Wait();
                Assert.True(OpLock.TryAcquire(s.Env.LockName) is null);
                Assert.Throws<BusyException>(() => new Batches(s.Env).QuarantineAsync([]).Wait());
            }
            using var free = OpLock.TryAcquire(s.Env.LockName);
            Assert.True(free is not null);
        });

        test("C2: sem atividade quando os dados ficam no volume de origem", s =>
        {
            // A pasta de dados fica no volume real S; a origem finge ser S e o destino finge ser outro.
            var destination = s.Dir("destino");
            var serial = Native.Identify(destination)!.Value.Volume;
            var image = NtfsImage.Build();
            var env = s.Env with
            {
                Identify = p => Native.Identify(p) is { } id && PathUtil.IsInside(p, destination) ? id with { Volume = OtherVolume } : Native.Identify(p),
            };
            using (var session = new RecoverySession(env, () => new MemoryStream(image), serial, []))
            {
                var result = session.RecoverAsync(session.ScanAsync().Result, destination).Result;
                Assert.Equal<string?>(null, result.Error);
            }
            Assert.True(!Directory.Exists(s.Data));
            using (var session = new RecoverySession(s.Env, () => new MemoryStream(image), OtherVolume, []))
                session.RecoverAsync(session.ScanAsync().Result, destination).Wait();
            Assert.Equal(1, s.Env.Activity.Read().Count);
        });

        test("nomes vindos do disco sao saneados", _ =>
        {
            Assert.Equal("_", RecoverySession.SafeName(".."));
            Assert.Equal(".._x", RecoverySession.SafeName(@"..\x"));
            Assert.Equal("_NUL", RecoverySession.SafeName("NUL"));
            Assert.Equal("_com1.log", RecoverySession.SafeName("com1.log"));
            Assert.Equal("a_b", RecoverySession.SafeName("a:b."));
        });
    }
}
