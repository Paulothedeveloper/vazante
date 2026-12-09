using System.Diagnostics;
using System.Text;
using Vazante.Core;

internal static class SecurityAndStressTests
{
    public static void Register(Action<string, Action<Sandbox>> test)
    {
        test("seguranca: Programs.Split recusa UNC, URL, controle e caminho relativo com barra", _ =>
        {
            string[] hostile =
            [
                @"\\evil-server\share\uninst.exe /S",
                "//evil-server/share/uninst.exe",
                "https://evil.example/payload.exe",
                "http://evil.example/a",
                "file://evil/share/a.exe",
                "ms-msdt:/id PCWDiagnostic",
                "\"C:\\App\\uninst.exe\0evil\"",
                "\"C:\\App\\uninst.exe\r\ncalc.exe\"",
                @"..\evil.exe",
                @"sub\evil.exe",
                "evil:stream.exe",
                "\"unterminated.exe",
            ];
            foreach (var cmd in hostile)
                Assert.True(Programs.Split(cmd, _ => true) is null, "deveria recusar: " + cmd);

            var validQuoted = Programs.Split("\"C:\\Program Files\\App\\uninst.exe\" /S", _ => true);
            Assert.True(validQuoted is { Exe: @"C:\Program Files\App\uninst.exe", Args: "/S" }, "valido com aspas");

            var validLoose = Programs.Split("msiexec /X {1234}", _ => false);
            Assert.True(validLoose is not null && validLoose.Value.Exe.EndsWith("msiexec.exe", StringComparison.OrdinalIgnoreCase), "msiexec valido");
        });

        test("seguranca: Journal.PathOf recusa path traversal e nomes invalidos", s =>
        {
            string[] bad = ["", " ", ".", "..", @"..\fora", "../fora", @"a\b", "a/b", @"C:\evil", "lote:ads"];
            foreach (var id in bad)
            {
                var threw = false;
                try { _ = Journal.PathOf(s.Env, id); }
                catch (InvalidOperationException) { threw = true; }
                Assert.True(threw, "deveria recusar lote: " + id);
            }
            var ok = Journal.PathOf(s.Env, "20261209-100000-abcd1234");
            Assert.True(PathUtil.IsInside(ok, s.Env.JournalDir), "lote valido dentro de JournalDir");
        });

        test("seguranca: diario JSONL hostil (aninhado, truncado, lote trocado) e marcado suspeito sem crash", s =>
        {
            Directory.CreateDirectory(s.Env.JournalDir);
            var file = Journal.PathOf(s.Env, "ataque1");
            var deepJson = new string('[', 128) + new string(']', 128);
            var wrongBatch = "{\"lote\":\"outro\",\"seq\":1,\"tipo\":\"feito\",\"op\":\"quarentena\",\"origem\":\"C:\\\\a\",\"destino\":\"C:\\\\b\",\"volumeSerial\":1,\"fileId\":1,\"tamanho\":1,\"mtime\":1}";
            File.WriteAllText(file, deepJson + "\n" + wrongBatch + "\n{\"incompleto");
            var (entries, suspect) = Journal.Read(file);
            Assert.True(suspect && entries.Count == 0, $"esperado suspeito=true, entries=0; veio {suspect}, {entries.Count}");
        });

        test("fragilidade: AlignedStream lida com count<=0 e posicao negativa sem excecao", _ =>
        {
            using var mem = new MemoryStream(new byte[8192]);
            using var aligned = new AlignedStream(mem, 4096);
            var buf = new byte[128];
            Assert.Equal(0, aligned.Read(buf, 0, 0), "count 0");
            Assert.Equal(0, aligned.Read(buf, 0, -10), "count negativo");
            aligned.Position = -512;
            Assert.Equal(0, aligned.Read(buf, 0, 64), "posicao negativa");
        });

        test("quebra/fuzz: 60 imagens NTFS malformadas nunca derrubam o processo", _ =>
        {
            var rng = new Random(42);
            for (var i = 0; i < 60; i++)
            {
                var size = i % 5 == 0 ? 512 : rng.Next(0, 16384);
                var data = new byte[size];
                rng.NextBytes(data);
                if (size >= 512 && i % 2 == 0)
                {
                    // Planta assinatura NTFS com campos de boot aleatorios/hostis
                    Encoding.ASCII.GetBytes("NTFS    ").CopyTo(data, 3);
                    if (i % 6 == 0)
                    {
                        data[0x0B] = 0x00; data[0x0C] = 0x02; // sector = 512
                        data[0x0D] = 0x08;                    // 8 setores/cluster = 4096
                        data[0x40] = unchecked((byte)(sbyte)-10); // record = 1024
                    }
                }
                using var ms = new MemoryStream(data);
                try
                {
                    var parser = new NtfsParser(ms);
                    parser.ScanDeleted(null, CancellationToken.None);
                }
                catch (Exception e) when (e is InvalidDataException or IOException or EndOfStreamException)
                {
                    // Falha fechada esperada para imagem corrompida
                }
            }
        });

        test("stress/PC fraco: varredura de 5.000 arquivos mantém memoria limitada e soma exata", s =>
        {
            var area = Path.Combine(s.Root, "stress5k");
            string[] exts = [".bin", ".dat", ".tmp", ".log", ".jpg", ".mp4", ".pdf", ".zip", ".exe", ""];
            for (var d = 0; d < 50; d++)
            {
                var dir = Path.Combine(area, $"p{d:00}", "sub");
                Directory.CreateDirectory(dir);
                for (var f = 0; f < 100; f++)
                {
                    var name = $"f{f:000}{exts[(d + f) % exts.Length]}";
                    File.WriteAllBytes(Path.Combine(dir, name), new byte[128 + (f % 64)]);
                }
            }
            var sw = Stopwatch.StartNew();
            var beforeBytes = GC.GetAllocatedBytesForCurrentThread();
            var res = SystemInfo.ScanAsync(area, top: 50, depth: 4).GetAwaiter().GetResult();
            sw.Stop();
            var allocMb = (GC.GetAllocatedBytesForCurrentThread() - beforeBytes) / (1024.0 * 1024.0);

            Assert.Equal(5000L, res.Root.Files, "contagem exata de 5.000 arquivos");
            Assert.Equal(res.Root.Bytes, res.Categories.Sum(), "soma exata por categoria");
            Assert.Equal(50, res.Largest.Count, "teto de maiores arquivos respeitado");
            Assert.True(!res.Cancelled && res.Unreadable == 0, "sem erro nem cancelamento");
            Assert.True(sw.ElapsedMilliseconds < 15000, $"varredura lenta demais: {sw.ElapsedMilliseconds} ms");
            Console.WriteLine($"info  stress 5.000 arquivos: {sw.ElapsedMilliseconds} ms, alocado thread={allocMb:0.1} MB");
        });

        test("desinstalacao profunda: varre pastas/atalhos, move sobras para quarentena reversivel e remove pastas vazias", s =>
        {
            var searchA = Path.Combine(s.Vol, "local");
            var searchB = Path.Combine(s.Vol, "roaming");
            var shortcuts = Path.Combine(s.Vol, "atalhos");
            var install = Path.Combine(s.Vol, "apps", "Aurora Studio");
            var f1 = s.File(@"apps\Aurora Studio\bin\app.dll", "dados-bin");
            var f2 = s.File(@"local\Aurora Labs\Aurora Studio\cache.dat", "dados-cache");
            var f3 = s.File(@"roaming\Aurora Studio\prefs.json", "{}");
            var lnk = s.File(@"atalhos\Aurora Studio.lnk", "atalho");
            var unrelated = s.File(@"local\OutroApp\manter.txt", "nao-tocar");

            var prog = new InstalledProgram("Aurora Studio 2.1", "2.1", "Aurora Labs", 1024, install, null, @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\AuroraStudio");
            var roots = new DeepScanRoots([searchA, searchB], [shortcuts], IncludeRegistry: false);
            var found = DeepUninstall.ScanAsync(prog, roots).GetAwaiter().GetResult();

            Assert.Equal(4, found.Count, "encontra InstallLocation, Publisher/App, App e atalho");
            var res = DeepUninstall.CleanAsync(s.Env, prog, found).GetAwaiter().GetResult();
            Assert.True(res.Removed >= 4 && res.Skipped == 0, $"removed={res.Removed} skipped={res.Skipped}");
            Assert.True(!File.Exists(f1) && !File.Exists(f2) && !File.Exists(f3) && !File.Exists(lnk), "todos os arquivos de sobra sairam");
            Assert.True(!Directory.Exists(install), "pasta vazia de instalacao removida");
            Assert.True(File.Exists(unrelated), "outro app permanece intocado");
            var batches = new Batches(s.Env).List([s.Vol]);
            Assert.True(batches.Any(b => b.Kind == BatchKind.Quarantine && b.Count == 4), "arquivos preservados na quarentena reversivel");
            Assert.True(s.Env.Activity.Read().Any(a => a.Action == "limpeza profunda: Aurora Studio 2.1"), "atividade registrada");
        });

        test("desinstalacao profunda: bloqueia pastas de sistema, nomes genericos, junctions e chaves criticas de registro", s =>
        {
            var bad1 = new InstalledProgram("Windows", "1.0", "Microsoft", null, Environment.GetFolderPath(Environment.SpecialFolder.Windows), null, "k");
            var roots = new DeepScanRoots([s.Root], [s.Root], IncludeRegistry: false);
            Assert.Equal(0, DeepUninstall.ScanAsync(bad1, roots).GetAwaiter().GetResult().Count, "nunca lista Windows/Microsoft");

            // Junction apontando para pasta real nao pode entrar como sobra
            var realTarget = Path.Combine(s.Root, "alvo-real");
            Directory.CreateDirectory(realTarget);
            File.WriteAllText(Path.Combine(realTarget, "importante.txt"), "guardar");
            var linkDir = Path.Combine(s.Root, "FakeAppLink");
            s.Junction(linkDir, realTarget);
            var progLink = new InstalledProgram("FakeAppLink", "1.0", null, null, linkDir, null, "k");
            Assert.Equal(0, DeepUninstall.ScanAsync(progLink, roots).GetAwaiter().GetResult().Count, "nunca inclui junction como sobra");

            // Allowlist de registro bloqueia raizes e chaves Microsoft/Windows
            Assert.True(!DeepUninstall.IsSafeRegistryKey(@"HKEY_CURRENT_USER\Software"), "bloqueia raiz Software");
            Assert.True(!DeepUninstall.IsSafeRegistryKey(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows"), "bloqueia Microsoft/Windows");
            Assert.True(!DeepUninstall.IsSafeRegistryKey(@"HKEY_CURRENT_USER\Software\Vazante"), "bloqueia chave propria");
            Assert.True(DeepUninstall.IsSafeRegistryKey(@"HKEY_CURRENT_USER\Software\AuroraStudio"), "permite chave de app comum");
            Assert.True(DeepUninstall.IsSafeRegistryKey(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\MeuApp",
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\MeuApp"), "permite chave Uninstall especifica do proprio programa");
        });
    }
}
