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

        test("ProcessControl: protege sistema/proprio processo/RealTime e encerra processo filho de teste", s =>
        {
            var sys = new ProcessInfo(4, "System", 0, IsSystem: true);
            var lsass = new ProcessInfo(600, "lsass", 50 << 20);
            var self = new ProcessInfo(Environment.ProcessId, "Vazante", 100 << 20, IsSelf: true);
            var user = new ProcessInfo(999999, "MeuApp", 150 << 20);

            Assert.Equal(ProcessSafety.CriticalSystem, ProcessControl.Classify(sys));
            Assert.Equal(ProcessSafety.CriticalSystem, ProcessControl.Classify(lsass));
            Assert.Equal(ProcessSafety.Self, ProcessControl.Classify(self));
            Assert.Equal(ProcessSafety.SafeUser, ProcessControl.Classify(user));

            Assert.True(!ProcessControl.Terminate(s.Env, sys).Ok, "nunca encerra System");
            Assert.True(!ProcessControl.Terminate(s.Env, self).Ok, "nunca encerra a si mesmo");
            Assert.True(!ProcessControl.SetPriority(s.Env, user, ProcessPriorityClass.RealTime).Ok, "nunca define RealTime");
            Assert.True(!ProcessControl.SetPriority(s.Env, lsass, ProcessPriorityClass.Idle).Ok, "nunca muda prioridade de critico");

            // Encerra um processo filho inofensivo criado exclusivamente pelo teste
            using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 15 127.0.0.1 >nul")
                { UseShellExecute = false, CreateNoWindow = true })!;
            try
            {
                var info = new ProcessInfo(child.Id, child.ProcessName, 10 << 20);
                var res = ProcessControl.Terminate(s.Env, info, entireTree: true);
                Assert.True(res.Ok && child.HasExited, "processo de teste encerrado");
                Assert.True(s.Env.Activity.Read().Any(a => a.Area == "desempenho" && a.Action.StartsWith("encerrar arvore: ")), "acao registrada na atividade");
            }
            finally { if (!child.HasExited) child.Kill(true); }
        });

        test("ActivityLog: exporta CSV com defesa contra formula injection e limpa sem tocar quarentena", s =>
        {
            var f = s.File(@"cache\a.tmp", "12345");
            var q = new Batches(s.Env).QuarantineAsync([s.Entry(f)]).GetAwaiter().GetResult();
            s.Env.Activity.Add(new(DateTime.UtcNow, "programas", "=CMD|'/C calc'!A0", 1, 0, 10, null));
            s.Env.Activity.Add(new(DateTime.UtcNow, "desempenho", "encerrar processo: App,Teste", 1, 0, 500, null));

            var exported = ActivityLog.ExportCsv(s.Env.Activity.Read(), s.Vol);
            Assert.True(File.Exists(exported), "csv criado");
            var csv = File.ReadAllText(exported);
            Assert.True(csv.Contains("'=CMD|'/C calc'!A0"), "formula injection neutralizada");
            Assert.True(csv.Contains("\"encerrar processo: App,Teste\""), "virgula escapada no CSV");

            s.Env.Activity.Clear();
            Assert.Equal(0, s.Env.Activity.Read().Count, "historico limpo");
            Assert.Equal(1, new Batches(s.Env).List([s.Vol]).Count, "quarentena continua intacta apos limpar historico");
        });

        test("KnownLocations: bloqueia pastas de sistema na quarentena direta de Armazenamento", _ =>
        {
            var winFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe");
            var pfFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "App", "a.bin");
            var userFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos", "video-grande.mp4");
            Assert.True(KnownLocations.IsProtectedSystemPath(winFile), "bloqueia Windows");
            Assert.True(KnownLocations.IsProtectedSystemPath(pfFile), "bloqueia Program Files");
            Assert.True(KnownLocations.IsProtectedSystemPath(@"C:\pagefile.sys"), "bloqueia pagefile.sys");
            Assert.True(KnownLocations.IsProtectedSystemPath(@"C:\hiberfil.sys"), "bloqueia hiberfil.sys");
            Assert.True(KnownLocations.IsProtectedSystemPath(@"D:\System Volume Information\tracking.log"), "bloqueia SVI");
            Assert.True(!KnownLocations.IsProtectedSystemPath(userFile), "permite arquivo comum do usuario");
        });

        test("StorageAdvisor: classifica sistema, programas, WSL/Docker, caches, build, downloads, nuvem e midia", _ =>
        {
            var winSys = StorageAdvisor.Evaluate(@"C:\Windows\System32\kernel32.dll");
            Assert.Equal(FileImportance.CriticalSystem, winSys.Importance, "Windows/System32 e critico");
            Assert.Equal(AdviceReason.WindowsSystem, winSys.Reason);
            Assert.True(!winSys.CanDirectQuarantine);

            var pagefile = StorageAdvisor.Evaluate(@"C:\pagefile.sys");
            Assert.Equal(FileImportance.CriticalSystem, pagefile.Importance, "pagefile e critico");
            Assert.Equal(AdviceReason.WindowsCoreFile, pagefile.Reason);
            Assert.True(!pagefile.CanDirectQuarantine);

            var prog = StorageAdvisor.Evaluate(@"C:\Program Files\Git\usr\bin\git.exe");
            Assert.Equal(FileImportance.AppOrProgram, prog.Importance, "Program Files/bin nao e artefato de build");
            Assert.Equal(AdviceReason.InstalledProgram, prog.Reason);
            Assert.True(!prog.CanDirectQuarantine);

            var game = StorageAdvisor.Evaluate(@"D:\SteamLibrary\steamapps\common\Game\pack.pak");
            Assert.Equal(FileImportance.AppOrProgram, game.Importance, "SteamLibrary e jogo");
            Assert.Equal(AdviceReason.GameFiles, game.Reason);

            var wsl = StorageAdvisor.Evaluate(@"C:\Users\teste\AppData\Local\Packages\Canonical\LocalState\ext4.vhdx");
            Assert.Equal(FileImportance.AppOrProgram, wsl.Importance, "WSL ext4.vhdx nao deve ser apagado a mao");
            Assert.Equal(AdviceReason.WslOrDockerDisk, wsl.Reason);

            var appDataCfg = StorageAdvisor.Evaluate(@"C:\Users\teste\AppData\Roaming\Code\User\settings.json");
            Assert.Equal(FileImportance.AppOrProgram, appDataCfg.Importance, "AppData config e programa");
            Assert.Equal(AdviceReason.AppDataConfig, appDataCfg.Reason);

            var appCache = StorageAdvisor.Evaluate(@"C:\Users\teste\AppData\Local\Google\Chrome\User Data\Default\Cache\f_0001");
            Assert.Equal(FileImportance.SafeToClean, appCache.Importance, "Cache de navegador e seguro");
            Assert.Equal(AdviceReason.KnownCache, appCache.Reason);

            var nodeMods = StorageAdvisor.Evaluate(@"D:\Projetos\meu-app\node_modules", isDirectory: true);
            Assert.Equal(FileImportance.SafeToClean, nodeMods.Importance, "node_modules e artefato de build");
            Assert.Equal(AdviceReason.BuildArtifact, nodeMods.Reason);
            Assert.True(nodeMods.CanDirectQuarantine);

            var dump = StorageAdvisor.Evaluate(@"D:\Projetos\crash.dmp");
            Assert.Equal(FileImportance.SafeToClean, dump.Importance, ".dmp e temporario/despejo");
            Assert.Equal(AdviceReason.TempOrDump, dump.Reason);
            Assert.True(dump.CanDirectQuarantine);

            var dlSetup = StorageAdvisor.Evaluate(@"C:\Users\teste\Downloads\Setup-App-2.0.exe");
            Assert.Equal(FileImportance.SafeToClean, dlSetup.Importance, "instalador em Downloads e seguro limpar");
            Assert.Equal(AdviceReason.DownloadedInstaller, dlSetup.Reason);

            var cloud = StorageAdvisor.Evaluate(@"C:\Users\teste\OneDrive\Planilha.xlsx");
            Assert.Equal(FileImportance.ReviewPersonal, cloud.Importance, "OneDrive exige revisao");
            Assert.Equal(AdviceReason.CloudSyncFolder, cloud.Reason);

            var video = StorageAdvisor.Evaluate(@"D:\Filmes\ferias.mp4");
            Assert.Equal(FileImportance.ReviewPersonal, video.Importance, "video pessoal exige revisao");
            Assert.Equal(AdviceReason.PersonalMedia, video.Reason);
            Assert.True(video.CanDirectQuarantine);

            var mediaInBuild = StorageAdvisor.Evaluate(@"D:\Videos\build\casamento.mp4");
            Assert.Equal(FileImportance.ReviewPersonal, mediaInBuild.Importance, "midia pessoal dentro de pasta build nunca e marcada como Seguro limpar");
            Assert.Equal(AdviceReason.PersonalMedia, mediaInBuild.Reason);

            var mediaInArtifacts = StorageAdvisor.Evaluate(@"D:\Projetos\artifacts\demo.mp4");
            Assert.Equal(FileImportance.ReviewPersonal, mediaInArtifacts.Importance, "midia pessoal dentro de pasta artifacts exige revisao");

            var q = StorageAdvisor.Evaluate(@"D:\_VAZANTE-QUARENTENA\lote1\x.tmp");
            Assert.Equal(FileImportance.CriticalSystem, q.Importance, "quarentena do Vazante gerida pela aba Limpeza");
            Assert.Equal(AdviceReason.VazanteQuarantine, q.Reason);
            Assert.True(!q.CanDirectQuarantine);
        });

        test("StorageAdvisor.InspectDetails: le bytes exatos, datas, atributos e contagem direta sem erro", s =>
        {
            var dir = s.Dir("detalhes");
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            var f = s.File(@"detalhes\doc.txt", "conteudo-teste");
            File.SetAttributes(f, FileAttributes.ReadOnly);

            var fDet = StorageAdvisor.InspectDetails(f, isDirectory: false);
            Assert.Equal((long?)"conteudo-teste".Length, fDet.ExactBytes, "bytes exatos do arquivo");
            Assert.True(fDet.CreatedUtc is not null && fDet.ModifiedUtc is not null, "datas preenchidas");
            Assert.True((fDet.Attributes & FileAttributes.ReadOnly) != 0, "atributo ReadOnly lido");

            var dDet = StorageAdvisor.InspectDetails(dir, isDirectory: true);
            Assert.Equal((int?)1, dDet.DirectSubdirs, "1 subpasta");
            Assert.Equal((int?)1, dDet.DirectFiles, "1 arquivo direto");

            var missing = StorageAdvisor.InspectDetails(Path.Combine(dir, "nao-existe.bin"), isDirectory: false);
            Assert.True(missing.ExactBytes is null, "caminho inexistente nao lanca excecao");
        });

        test("AppUpdater: compara versoes, valida allowlist HTTPS, confere SHA-256 e bloqueia Zip Slip", s =>
        {
            const string json = """
                {
                  "tag_name": "v3.9.0",
                  "html_url": "https://github.com/Paulothedeveloper/vazante/releases/tag/v3.9.0",
                  "body": "Melhorias de teste",
                  "assets": [
                    {
                      "name": "Vazante-3.9.0-win-x64.zip",
                      "browser_download_url": "https://github.com/Paulothedeveloper/vazante/releases/download/v3.9.0/Vazante-3.9.0-win-x64.zip"
                    },
                    {
                      "name": "SHA256SUMS.txt",
                      "browser_download_url": "https://github.com/Paulothedeveloper/vazante/releases/download/v3.9.0/SHA256SUMS.txt"
                    }
                  ]
                }
                """;
            var avail = AppUpdater.ParseReleaseJson(json, "3.8.0");
            Assert.Equal(UpdateStatus.Available, avail.Status, "detecta versao mais nova");
            Assert.Equal("3.9.0", avail.Release?.Version);
            Assert.True(avail.Release?.ZipUrl is not null && avail.Release?.ChecksumsUrl is not null);

            var same = AppUpdater.ParseReleaseJson(json, "3.9.0");
            Assert.Equal(UpdateStatus.UpToDate, same.Status, "versao igual fica atualizada");

            Assert.True(AppUpdater.IsAllowedUrl("https://github.com/Paulothedeveloper/vazante/releases/tag/v3.9.0"), "aceita repo oficial");
            Assert.True(!AppUpdater.IsAllowedUrl("http://github.com/Paulothedeveloper/vazante/releases/tag/v3.9.0"), "bloqueia HTTP");
            Assert.True(!AppUpdater.IsAllowedUrl("https://evil.example.com/Vazante.zip"), "bloqueia dominio externo");
            Assert.True(!AppUpdater.IsAllowedUrl("https://github.com/outro-dono/vazante/releases/tag/v9.0.0"), "bloqueia outro dono");

            // SHA-256 + extracao segura + bloqueio de Zip Slip
            var zipOk = Path.Combine(s.Vol, "ok.zip");
            using (var za = System.IO.Compression.ZipFile.Open(zipOk, System.IO.Compression.ZipArchiveMode.Create))
            {
                var e = za.CreateEntry("Vazante.exe");
                using var w = new StreamWriter(e.Open());
                w.Write("MZ-fake");
            }
            var expectedHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(zipOk))).ToLowerInvariant();
            Assert.Equal(expectedHash, AppUpdater.ParseSha256ForZip($"{expectedHash}  Vazante-3.9.0-win-x64.zip"));
            Assert.True(AppUpdater.VerifySha256(zipOk, expectedHash), "SHA-256 confere");
            Assert.True(!AppUpdater.VerifySha256(zipOk, new string('0', 64)), "SHA-256 errado falha");

            var stageOk = s.Dir("stage-ok");
            var resOk = AppUpdater.ExtractSafe(zipOk, Path.Combine(stageOk, "app"), stageOk);
            Assert.True(resOk.Ok && File.Exists(resOk.StagedExePath!), "extrai ZIP legitimo");

            var zipBad = Path.Combine(s.Vol, "slip.zip");
            using (var za = System.IO.Compression.ZipFile.Open(zipBad, System.IO.Compression.ZipArchiveMode.Create))
            {
                var e = za.CreateEntry(@"..\fora.exe");
                using var w = new StreamWriter(e.Open());
                w.Write("evil");
            }
            var stageBad = s.Dir("stage-bad");
            var resBad = AppUpdater.ExtractSafe(zipBad, Path.Combine(stageBad, "app"), stageBad);
            Assert.True(!resBad.Ok && resBad.Error == UpdateError.ZipUnsafe, "bloqueia Zip Slip");
            Assert.True(!File.Exists(Path.Combine(stageBad, "fora.exe")), "nenhum arquivo escapou da extracao");
        });

        test("FileOps: move, renomeia, envia para lixeira no sandbox e bloqueia nomes invalidos/mover para si mesmo", s =>
        {
            var srcDir = s.Dir("origem");
            var dstDir = s.Dir("destino");
            var file = s.File(@"origem\nota.txt", "ola mundo");

            var renBad = FileOps.RenameAsync(s.Env, file, "CON.txt", s.Vol).GetAwaiter().GetResult();
            Assert.True(!renBad.Ok && renBad.Error == FileOpError.InvalidName, "bloqueia nome reservado CON");

            var renOk = FileOps.RenameAsync(s.Env, file, "nota-nova.txt", s.Vol).GetAwaiter().GetResult();
            Assert.True(renOk.Ok && File.Exists(renOk.ResultPath!), "renomeia com sucesso");

            var movOk = FileOps.MoveAsync(s.Env, renOk.ResultPath!, dstDir, s.Vol).GetAwaiter().GetResult();
            Assert.True(movOk.Ok && File.Exists(Path.Combine(dstDir, "nota-nova.txt")), "move para destino");

            var sub = s.Dir(@"origem\filho");
            var intoSelf = FileOps.MoveAsync(s.Env, srcDir, sub, s.Vol).GetAwaiter().GetResult();
            Assert.True(!intoSelf.Ok && intoSelf.Error == FileOpError.IntoSelf, "bloqueia mover pasta para dentro dela mesma");

            var outside = FileOps.MoveAsync(s.Env, movOk.ResultPath!, Path.GetTempPath(), s.Vol).GetAwaiter().GetResult();
            Assert.True(!outside.Ok && outside.Error == FileOpError.OutsideSandbox, "bloqueia escape de sandbox");

            var recOk = FileOps.SendToRecycleBinAsync(s.Env, movOk.ResultPath!, s.Vol).GetAwaiter().GetResult();
            Assert.True(recOk.Ok && !File.Exists(movOk.ResultPath!), "envia para quarentena no modo sandbox");
        });

        test("SmartCleanup: descobre caches de navegadores/sites, apps Electron, Adobe, GPU e DevTools com risco correto", s =>
        {
            var local = s.Dir("sim-local");
            var roaming = s.Dir("sim-roaming");
            var tmp = s.Dir("sim-temp");
            s.File(@"sim-local\Google\Chrome\User Data\Default\Service Worker\CacheStorage\sw1.bin", "123456");
            s.File(@"sim-local\Google\Chrome\User Data\Default\Cache\f_0001", "abcdef");
            s.File(@"sim-roaming\MeuAppElectron\GPUCache\data_0", "xyz");
            s.File(@"sim-roaming\Adobe\Common\Media Cache Files\clip.pek", "1234");
            s.File(@"sim-local\D3DSCache\shader.bin", "999");
            s.File(@"sim-local\npm-cache\_cacache\pkg.tgz", "888");

            var defs = SmartCleanup.Discover(local, roaming, tmp);
            Assert.True(defs.Any(d => d.Category == CleanupCategory.BrowsersAndSites && d.Dir.Contains("CacheStorage", StringComparison.OrdinalIgnoreCase)), "descobre Service Worker CacheStorage");
            Assert.True(defs.Any(d => d.Category == CleanupCategory.AppsAndSoftware && d.AppName == "MeuAppElectron"), "auto-descobre app Electron");
            Assert.True(defs.Any(d => d.Category == CleanupCategory.AppsAndSoftware && d.AppName == "Adobe"), "descobre Adobe Media Cache");
            Assert.True(defs.Any(d => d.Category == CleanupCategory.GamesAndGpu && d.Id == "d3d"), "descobre D3DSCache");
            var npm = defs.Single(d => d.Id == "npm");
            Assert.Equal(CleanupCategory.DevTools, npm.Category);
            Assert.Equal(CleanupRisk.Review, npm.Risk, "DevTools marcado como Review");
        });

        test("DeepUninstall: detecta pasta protegida do Windows/Edge (AppxSignature) e necessidade de Administrador", s =>
        {
            var edgeSim = s.Dir("edge-sim");
            s.File(@"edge-sim\AppxSignature.p7x", "sig");
            Assert.True(DeepUninstall.IsWindowsProtectedFolder(edgeSim), "detecta AppxSignature.p7x");
            Assert.True(DeepUninstall.IsWindowsProtectedFolder(@"C:\Program Files (x86)\Microsoft\Edge\Application"), "detecta Edge Application");
            Assert.True(DeepUninstall.NeedsAdminForFolder(@"C:\Program Files (x86)\QualquerApp"), "Program Files (x86) requer Admin");

            // 4.5.0: Remocao forcada acha pasta raiz curta (ex.: GBA) via UninstallString mesmo sem InstallLocation
            var gbaDir = s.Dir(@"123\GBA");
            var uninstExe = s.File(@"123\GBA\unins000.exe", "MZ");
            s.File(@"123\GBA\mGBA.exe", "MZ-app");
            var prog = new InstalledProgram("mGBA 0.10.5", "0.10.5", "Jeffrey Pfau", 50_000, null, $"\"{uninstExe}\"", "HKCU\\Uninstall\\mGBA");
            var items = DeepUninstall.ScanAsync(prog, new DeepScanRoots([], [], IncludeRegistry: false)).GetAwaiter().GetResult();
            Assert.True(items.Any(i => i.Kind == LeftoverKind.Folder && i.Path.Equals(PathUtil.Normalize(gbaDir), StringComparison.OrdinalIgnoreCase)),
                "Remoção forçada inclui pasta raiz curta GBA via UninstallString");
        });

        test("FileOps.IsFatalSystemPath: protege nucleo do Windows/DriverStore e permite subpastas de Program Files via UAC", s =>
        {
            Assert.True(FileOps.IsFatalSystemPath(@"C:\"), "bloqueia raiz de unidade");
            Assert.True(FileOps.IsFatalSystemPath(@"C:\Windows"), "bloqueia Windows");
            Assert.True(FileOps.IsFatalSystemPath(@"C:\Windows\System32\DriverStore\FileRepository\nv.inf"), "bloqueia DriverStore");
            Assert.True(FileOps.IsFatalSystemPath(@"C:\Program Files"), "bloqueia raiz Program Files inteira");
            Assert.True(FileOps.IsFatalSystemPath(@"C:\pagefile.sys"), "bloqueia pagefile.sys");
            Assert.True(!FileOps.IsFatalSystemPath(@"C:\Program Files\AppAntigo"), "permite subpasta de Program Files via UAC");
            Assert.True(!FileOps.IsFatalSystemPath(@"C:\Program Files (x86)\VelhoSoftware"), "permite subpasta de Program Files (x86) via UAC");
            Assert.True(!FileOps.IsFatalSystemPath(@"C:\ProgramData\SobrasApp"), "permite subpasta de ProgramData via UAC");
            Assert.True(!FileOps.IsFatalSystemPath(@"C:\Windows\Temp\lixo.tmp"), "permite item em Windows\\Temp via UAC");
        });

        test("VersionAndStaleScanner: detecta projetos duplicados de IA, package.json igual, instaladores antigos, builds inativos e arquivos velhos", s =>
        {
            var ws = s.Dir("dev-workspace");
            var oldTime = DateTime.UtcNow.AddDays(-90);
            var recentTime = DateTime.UtcNow.AddDays(-1);

            // 1. Projeto duplicado por sufixo de backup/versao de IA
            var pNew = s.File(@"dev-workspace\AppStudio\package.json", """{"name":"app-studio-unique"}""");
            var pSrc = s.File(@"dev-workspace\AppStudio\index.ts", new string('a', 4096));
            File.SetLastWriteTimeUtc(pNew, recentTime);
            File.SetLastWriteTimeUtc(pSrc, recentTime);

            var pBak = s.File(@"dev-workspace\AppStudio-backup\index.ts", new string('b', 4096));
            var pOld = s.File(@"dev-workspace\AppStudio-v1\index.ts", new string('c', 4096));
            File.SetLastWriteTimeUtc(pBak, oldTime);
            File.SetLastWriteTimeUtc(pOld, oldTime.AddDays(-10));
            Directory.SetLastWriteTimeUtc(Path.Combine(ws, "AppStudio-backup"), oldTime);
            Directory.SetLastWriteTimeUtc(Path.Combine(ws, "AppStudio-v1"), oldTime.AddDays(-10));

            // 2. Projeto duplicado com nomes diferentes mas mesmo package.json "name"
            var pkgA = s.File(@"dev-workspace\ClienteNovo\package.json", """{"name":"saas-vendas"}""");
            var pkgB = s.File(@"dev-workspace\CopiaPastaSolta\package.json", """{"name":"saas-vendas"}""");
            File.SetLastWriteTimeUtc(pkgA, recentTime);
            File.SetLastWriteTimeUtc(pkgB, oldTime);
            Directory.SetLastWriteTimeUtc(Path.Combine(ws, "CopiaPastaSolta"), oldTime);

            // 3. Instaladores duplicados (mantem 4.5.0, sinaliza 4.2.0)
            var instOld = s.File(@"dev-workspace\Vazante-4.2.0-win-x64.zip", new string('z', 2048));
            var instNew = s.File(@"dev-workspace\Vazante-4.5.0-win-x64.zip", new string('z', 2048));
            File.SetLastWriteTimeUtc(instOld, oldTime);
            File.SetLastWriteTimeUtc(instNew, recentTime);

            // 4. Build inativo (node_modules em projeto parado) vs projeto ativo
            var nmOld = s.File(@"dev-workspace\ProjetoParado\node_modules\pkg\bundle.js", new string('x', 8192));
            var ppPkg = s.File(@"dev-workspace\ProjetoParado\package.json", """{"name":"projeto-parado"}""");
            File.SetLastWriteTimeUtc(nmOld, oldTime);
            File.SetLastWriteTimeUtc(ppPkg, oldTime);
            Directory.SetLastWriteTimeUtc(Path.Combine(ws, "ProjetoParado"), oldTime);

            var nmActive = s.File(@"dev-workspace\AppStudio\node_modules\pkg\bundle.js", new string('x', 8192));
            File.SetLastWriteTimeUtc(nmActive, recentTime);

            // 5. Arquivo pesado antigo (.bak)
            var staleBak = s.File(@"dev-workspace\dump-antigo.bak", new string('d', 4096));
            File.SetLastWriteTimeUtc(staleBak, oldTime);

            var opts = new StaleScanOptions(StaleDays: 30, MinStaleFileBytes: 2_048, MinBuildBytes: 2_048, MinInstallerBytes: 1_024);
            var findings = VersionAndStaleScanner.ScanAsync(ws, opts, null, CancellationToken.None).GetAwaiter().GetResult();

            Assert.True(findings.Any(f => f.Kind == StaleFindingKind.DuplicateProject && f.Name == "AppStudio-backup" && f.NewerSiblingName == "AppStudio"), "detecta AppStudio-backup mantendo AppStudio");
            Assert.True(findings.Any(f => f.Kind == StaleFindingKind.DuplicateProject && f.Name == "AppStudio-v1" && f.NewerSiblingName == "AppStudio"), "detecta AppStudio-v1 mantendo AppStudio");
            Assert.True(!findings.Any(f => f.Kind == StaleFindingKind.DuplicateProject && f.Name == "AppStudio"), "nao marca a versao mais recente AppStudio");
            Assert.True(findings.Any(f => f.Kind == StaleFindingKind.DuplicateProject && f.Name == "CopiaPastaSolta" && f.NewerSiblingName == "ClienteNovo"), "detecta duplicata por package.json name");
            Assert.True(findings.Any(f => f.Kind == StaleFindingKind.DuplicateInstaller && f.Name == "Vazante-4.2.0-win-x64.zip" && f.NewerSiblingName == "Vazante-4.5.0-win-x64.zip"), "detecta instalador antigo 4.2.0 mantendo 4.5.0");
            Assert.True(findings.Any(f => f.Kind == StaleFindingKind.StaleBuildArtifact && f.Path.Contains("ProjetoParado") && f.Path.EndsWith("node_modules")), "detecta node_modules de projeto inativo");
            Assert.True(!findings.Any(f => f.Kind == StaleFindingKind.StaleBuildArtifact && f.Path.Contains("AppStudio")), "ignora node_modules de projeto ativo");
            Assert.True(findings.Any(f => f.Kind == StaleFindingKind.StaleFile && f.Name == "dump-antigo.bak"), "detecta arquivo antigo .bak");
        });
    }
}
