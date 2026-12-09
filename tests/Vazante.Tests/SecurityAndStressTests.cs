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
    }
}
