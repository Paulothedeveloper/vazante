using System.Diagnostics;
using System.Text;
using Vazante.Core;

/// <summary>Lixeira, desinstalador, inicializacao, varredura e leituras.</summary>
static class OtherTests
{
    /// <summary>Cria um par $I/$R como o Windows grava (versao 2, ou 1 nas antigas).</summary>
    static (string Original, string Data) Recycled(Sandbox s, string name, string content = "123", bool directory = false, int version = 2)
    {
        var bin = s.Dir("bin");
        var original = Path.Combine(s.Vol, "origem", name);
        var data = Path.Combine(bin, "$R" + name);
        if (directory) File.WriteAllText(Path.Combine(Directory.CreateDirectory(data).FullName, "dentro"), content);
        else File.WriteAllText(data, content);
        using var w = new BinaryWriter(File.Create(Path.Combine(bin, "$I" + name)));
        w.Write((long)version);
        w.Write((long)content.Length);
        w.Write(DateTime.UtcNow.ToFileTimeUtc());
        var path = Encoding.Unicode.GetBytes(original + "\0");
        if (version == 2) w.Write(path.Length / 2);
        else Array.Resize(ref path, 520);
        w.Write(path);
        return (original, data);
    }

    static RecycleBin Bin(Sandbox s) => new(s.Env, [s.Dir("bin")]);

    static RecycleItem Item(IReadOnlyList<RecycleItem> items, string name) => items.Single(i => Path.GetFileName(i.OriginalPath) == name);

    static InstalledProgram Program(string? command) => new("Programa de teste", "1", null, null, null, command, "chave");

    public static void Register(Action<string, Action<Sandbox>> test)
    {
        test("C1: lixeira apaga so os itens confirmados", s =>
        {
            var a = Recycled(s, "a.txt");
            var b = Recycled(s, "b.txt");
            var old = Recycled(s, "v1.txt", version: 1);
            var bin = Bin(s);
            var items = bin.ListAsync().Result;
            Assert.Equal(3, items.Count);
            Assert.Equal(old.Original, Item(items, "v1.txt").OriginalPath);
            var later = Recycled(s, "chegou-depois.txt");
            File.SetAttributes(a.Data, FileAttributes.ReadOnly);
            var result = bin.DeleteAsync([Item(items, "a.txt")]).Result;
            Assert.Equal(1, result.Done);
            Assert.True(!File.Exists(a.Data) && File.Exists(b.Data) && File.Exists(old.Data) && File.Exists(later.Data));
            Assert.Equal(3, bin.ListAsync().Result.Count);
        });

        test("C1: pasta na lixeira apagada sem seguir junction interno", s =>
        {
            var target = s.File(@"fora\precioso");
            var folder = Recycled(s, "pasta", directory: true);
            s.Junction(Path.Combine(folder.Data, "atalho"), Path.Combine(s.Vol, "fora"));
            var bin = Bin(s);
            Assert.Equal(1, bin.DeleteAsync(bin.ListAsync().Result).Result.Done);
            Assert.True(!Directory.Exists(folder.Data) && File.Exists(target));
        });

        test("lixeira: apaga $I somente leitura e detecta novas raizes dinamicamente", s =>
        {
            var a = Recycled(s, "ro.txt");
            var infoPath = Path.Combine(s.Dir("bin"), "$Iro.txt");
            File.SetAttributes(infoPath, FileAttributes.ReadOnly);
            var roots = new List<string> { s.Dir("bin") };
            var bin = new RecycleBin(s.Env, () => roots.ToList());
            var first = bin.ListAsync().Result;
            Assert.Equal(1, first.Count);
            var del = bin.DeleteAsync(first).Result;
            Assert.Equal(1, del.Done);
            Assert.Equal(0, del.Skipped.Count);
            Assert.True(!File.Exists(a.Data) && !File.Exists(infoPath));

            // Nova unidade plugada depois da abertura do app aparece sem reiniciar.
            var extraBin = s.Dir("bin2");
            var orig2 = Path.Combine(s.Vol, "origem", "usb.txt");
            var data2 = Path.Combine(extraBin, "$Rusb.txt");
            File.WriteAllText(data2, "usb");
            using (var w = new BinaryWriter(File.Create(Path.Combine(extraBin, "$Iusb.txt"))))
            {
                w.Write(2L);
                w.Write(3L);
                w.Write(DateTime.UtcNow.ToFileTimeUtc());
                var p = Encoding.Unicode.GetBytes(orig2 + "\0");
                w.Write(p.Length / 2);
                w.Write(p);
            }
            roots.Add(extraBin);
            var after = bin.ListAsync().Result;
            Assert.Equal(1, after.Count);
            Assert.Equal(orig2, after[0].OriginalPath);
            Assert.Equal(1, bin.DeleteAsync(after).Result.Done);
            Assert.Equal(0, bin.ListAsync().Result.Count);
        });

        test("C1: item trocado, forjado ou travado fica", s =>
        {
            var a = Recycled(s, "a.txt");
            var b = Recycled(s, "b.txt");
            var bin = Bin(s);
            var items = bin.ListAsync().Result;
            File.Move(a.Data, a.Data + ".x");
            File.WriteAllText(a.Data, "outro");
            Assert.Equal("alterado", bin.DeleteAsync([Item(items, "a.txt")]).Result.Skipped.Single().Reason);

            var outside = s.File("precioso");
            var forged = Item(items, "b.txt") with { DataPath = outside, Id = Native.Identify(outside)!.Value };
            Assert.Equal("fora da lixeira", bin.DeleteAsync([forged]).Result.Skipped.Single().Reason);
            Assert.True(File.Exists(outside));

            using (new FileStream(b.Data, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.Equal("em uso", bin.DeleteAsync([Item(items, "b.txt")]).Result.Skipped.Single().Reason);
            Assert.True(File.Exists(a.Data) && File.Exists(b.Data));
        });

        test("lixeira: restaurar devolve e nunca sobrescreve", s =>
        {
            var a = Recycled(s, "a.txt", "da lixeira");
            var b = Recycled(s, "b.txt");
            s.File(@"origem\b.txt", "atual");
            var bin = Bin(s);
            var result = bin.RestoreAsync(bin.ListAsync().Result).Result;
            Assert.Equal(1, result.Done);
            Assert.Equal("conflito", result.Skipped.Single().Reason);
            Assert.Equal("da lixeira", File.ReadAllText(a.Original));
            Assert.Equal("atual", File.ReadAllText(b.Original));
            Assert.Equal(1, bin.ListAsync().Result.Count);
        });

        test("lixeira: cancelar aparece como cancelado e o progresso anda", s =>
        {
            Recycled(s, "a.txt");
            Recycled(s, "b.txt");
            var bin = Bin(s);
            var items = bin.ListAsync().Result;
            using var cancel = new CancellationTokenSource();
            var seen = new List<int>();
            var result = bin.DeleteAsync(items, new Now(n => { seen.Add(n); cancel.Cancel(); }), cancel.Token).Result;
            Assert.True(result.Cancelled && result.Done == 1 && seen.SequenceEqual([1]));
            var rest = bin.RestoreAsync(bin.ListAsync().Result, new Now(seen.Add)).Result;
            Assert.True(!rest.Cancelled && rest.Done == 1 && seen.Count == 2);
        });

        test("lixeira ocupada por outra operacao", s =>
        {
            var a = Recycled(s, "a.txt");
            var bin = Bin(s);
            var items = bin.ListAsync().Result;
            using (OpLock.Acquire(s.Env.LockName))
                Assert.Throws<BusyException>(() => bin.DeleteAsync(items).Wait());
            Assert.True(File.Exists(a.Data));
        });

        test("elevado: lixeira recusa restaurar e apagar", s =>
        {
            var a = Recycled(s, "a.txt");
            var bin = new RecycleBin(s.Env with { Elevated = true }, [s.Dir("bin")]);
            var items = bin.ListAsync().Result;
            Assert.Throws<InvalidOperationException>(() => bin.DeleteAsync(items).Wait());
            Assert.Throws<InvalidOperationException>(() => bin.RestoreAsync(items).Wait());
            Assert.True(File.Exists(a.Data) && !File.Exists(a.Original));
        });

        test("elevado: nao inicia desinstalador", s =>
        {
            var started = false;
            var uninstaller = new Uninstaller(s.Env with { Elevated = true }, _ => { started = true; return Task.CompletedTask; });
            Assert.Throws<InvalidOperationException>(() => uninstaller.RunAsync(Program("msiexec /x")).Wait());
            Assert.True(!started);
        });

        test("C7: separar executavel e argumentos", s =>
        {
            var system = Environment.SystemDirectory;
            (string, string)? Split(string c, params string[] existing) => Programs.Split(c, existing.Contains);
            Assert.Equal<(string, string)?>((@"C:\Apps\My App\un.exe", "/S /x"), Split("\"C:\\Apps\\My App\\un.exe\" /S /x"));
            Assert.Equal<(string, string)?>((@"C:\Apps\My App\un.exe", "/S"), Split(@"C:\Apps\My App\un.exe /S"));
            Assert.Equal<(string, string)?>((@"C:\a.exe b\un.exe", "/S"), Split(@"C:\a.exe b\un.exe /S", @"C:\a.exe b\un.exe"));
            Assert.Equal<(string, string)?>((Path.Combine(system, "MsiExec.exe"), "/X{ABC}"), Split("MsiExec.exe /X{ABC}"));
            Assert.Equal<(string, string)?>((Path.Combine(system, "rundll32.exe"), "x.dll,Un"), Split("rundll32 x.dll,Un"));
            var shell = Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe");
            Assert.Equal<(string, string)?>((shell, "-c x"), Split("powershell -c x", shell));
            Environment.SetEnvironmentVariable("VAZ_TESTE", @"C:\Apps");
            Assert.Equal<(string, string)?>((@"C:\Apps\un.exe", ""), Split(@"%VAZ_TESTE%\un.exe"));
            Assert.Equal<(string, string)?>(null, Split("\"sem fim"));
            Assert.Equal<(string, string)?>(null, Split(@"relativo\un.exe /S"));
        });

        test("C7: trava livre durante a espera e 'parar de esperar'", s =>
        {
            var running = new TaskCompletionSource();
            ProcessStartInfo? started = null;
            var uninstaller = new Uninstaller(s.Env, info => { started = info; return running.Task; });
            using var stop = new CancellationTokenSource();
            var waiting = uninstaller.RunAsync(Program("\"C:\\x\\un.exe\" /S"), stop.Token);
            using (var free = OpLock.TryAcquire(s.Env.LockName)) Assert.True(free is not null);
            Assert.Equal("/S", started!.Arguments);
            Assert.Equal("", started.Verb);
            stop.Cancel();
            Assert.Equal(UninstallOutcome.StoppedWaiting, waiting.Result.Outcome);
            Assert.True(!running.Task.IsCompleted);

            Assert.Equal(UninstallOutcome.Finished, new Uninstaller(s.Env, _ => Task.CompletedTask).RunAsync(Program("msiexec /x")).Result.Outcome);
            Assert.Equal(UninstallOutcome.NoUninstaller, uninstaller.RunAsync(Program(null)).Result.Outcome);
            Assert.Equal(UninstallOutcome.Failed, new Uninstaller(s.Env, _ => throw new System.ComponentModel.Win32Exception(1223)).RunAsync(Program("msiexec /x")).Result.Outcome);
            using (OpLock.Acquire(s.Env.LockName))
                Assert.Throws<BusyException>(() => new Uninstaller(s.Env, _ => throw new Exception("nao devia iniciar")).RunAsync(Program("msiexec /x")).Wait());
        });

        test("C8: elevado sem --recuperacao so avisa; nunca relanca em laco", s =>
        {
            Assert.Equal(StartMode.Normal, Startup.Decide(false, []));
            Assert.Equal(StartMode.Normal, Startup.Decide(false, ["--recuperacao"]));
            Assert.Equal(StartMode.ElevationFailed, Startup.Decide(false, ["--recuperacao", "--ja-elevado"]));
            Assert.Equal(StartMode.Recovery, Startup.Decide(true, ["--recuperacao", "--ja-elevado"]));
            Assert.Equal(StartMode.ElevatedWarning, Startup.Decide(true, []));
            var request = Startup.ElevationRequest("app.exe", [])!; // so monta o pedido, nao inicia
            Assert.Equal("runas", request.Verb);
            Assert.Equal("--recuperacao --ja-elevado", request.Arguments);
            Assert.True(Startup.ElevationRequest("app.exe", ["--ja-elevado"]) is null);
        });

        test("C8: mutex inacessivel conta como outra instancia", s =>
        {
            // Outro objeto com o mesmo nome impede abrir o mutex.
            using var other = new Semaphore(1, 1, s.Env.LockName);
            Assert.True(OpLock.TryAcquire(s.Env.LockName) is null);
        });

        test("varredura: totais, arvore limitada, maiores e cancelamento", s =>
        {
            s.File(@"d\a", new string('x', 10));
            s.File(@"d\um\b", new string('x', 20));
            s.File(@"d\um\dois\tres\c", new string('x', 30));
            File.SetAttributes(s.File(@"d\outro\h", "12345"), FileAttributes.Hidden);
            var root = Path.Combine(s.Vol, "d");
            var scan = SystemInfo.ScanAsync(root, top: 2, depth: 2).Result;
            Assert.Equal(65L, scan.Root.Bytes);
            Assert.Equal(4L, scan.Root.Files);
            Assert.Equal("um", scan.Root.Children[0].Name);
            Assert.Equal(50L, scan.Root.Children[0].Bytes);
            Assert.Equal(0, scan.Root.Children[0].Children[0].Children.Count);
            Assert.Equal(30L, scan.Root.Children[0].Children[0].Bytes);
            Assert.True(scan.Largest.Select(f => f.Size).SequenceEqual([30L, 20L]));
            Assert.Equal(scan.Root.Bytes, Meter.Total(Meter.Files(root)));
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            Assert.True(SystemInfo.ScanAsync(root, ct: cancel.Token).Result.Cancelled);
        });

        test("categorias: caminho antes da extensao, soma igual ao total varrido", s =>
        {
            void Put(string path, int bytes) => s.File(@"disco\" + path, new string('x', bytes));
            Put(@"Windows\System32\a.mp4", 1);
            Put(@"pagefile.sys", 2);
            Put(@"Program Files\App\b.png", 4);
            Put(@"Users\u\AppData\Local\Programs\App\c.zip", 8);
            Put(@"Program Files (x86)\Steam\steamapps\common\d.mp4", 16);
            Put(@"Games\e.bin", 32);
            Put(@"Users\u\f.mp4", 64);
            Put(@"Users\u\g.jpg", 128);
            Put(@"Users\u\h.pdf", 256);
            Put(@"Users\u\i.mp3", 512);
            Put(@"Users\u\j.7z", 1024);
            Put(@"Users\u\Windows\fundo\mais\k.qualquer", 2048);
            var root = Path.Combine(s.Vol, "disco");
            var scan = SystemInfo.ScanAsync(root, depth: 1).Result;
            Assert.True(scan.Categories.SequenceEqual([3L, 12, 48, 64, 128, 256, 512, 1024, 2048]));
            Assert.Equal(scan.Root.Bytes, scan.Categories.Sum());
            Assert.Equal(Meter.Total(Meter.Files(root)), scan.Categories.Sum());
            Assert.Equal(0, scan.Unreadable);
        });

        test("outros por tipo: soma exata, sem extensao a parte, teto e demais tipos", s =>
        {
            void Put(string path, int bytes) => s.File(@"disco\" + path, new string('x', bytes));
            for (var i = 1; i <= 45; i++) Put($@"tipos\a.t{i:00}", 100 + i);
            Put(@"semext\pequeno", 1);
            Put(@"semext\LEIAME", 2);
            Put(@"tipos\maior.T45", 500);
            Put(@"Users\u\filme.mp4", 9000);
            Put(@"Program Files\App\dentro.dll", 7000);
            var scan = SystemInfo.ScanAsync(Path.Combine(s.Vol, "disco"), depth: 1).Result;
            var rows = scan.Others;
            Assert.Equal(scan.Categories[(int)Category.Other], rows.Sum(r => r.Bytes));
            Assert.Equal(48L, rows.Sum(r => r.Files));
            Assert.Equal(SystemInfo.OtherTypes + 2, rows.Count);
            Assert.Equal<string?>(".t45", rows[0].Extension);
            Assert.Equal(645L, rows[0].Bytes);
            Assert.True(rows[0].Largest.EndsWith("maior.T45"));
            var none = rows.Single(r => r.Extension == "");
            Assert.True(none.Bytes == 3 && none.Files == 2 && none.Largest.EndsWith("LEIAME"));
            var rest = rows[^1];
            Assert.True(rest.Extension is null && rest.Files == 5 && rest.Largest.EndsWith("a.t05"));
        });

        test("varredura: pasta sem permissao e contada como nao lida", s =>
        {
            s.File(@"d\visivel\a.txt", "12345");
            s.File(@"d\fechada\b.txt", "123");
            var closed = new DirectoryInfo(Path.Combine(s.Vol, "d", "fechada"));
            var rule = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
                System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
            var security = closed.GetAccessControl();
            security.AddAccessRule(rule);
            closed.SetAccessControl(security);
            try
            {
                var scan = SystemInfo.ScanAsync(Path.Combine(s.Vol, "d")).Result;
                Assert.Equal(1, scan.Unreadable);
                Assert.Equal(5L, scan.Root.Bytes);
                Assert.Equal(5L, scan.Categories.Sum());
            }
            finally
            {
                security.RemoveAccessRule(rule);
                closed.SetAccessControl(security);
            }
        });

        test("atividade: mais recente primeiro, linha quebrada ignorada", s =>
        {
            var log = s.Env.Activity;
            log.Add(new(DateTime.UtcNow, "a", "primeira", 1, 0, 1, null));
            File.AppendAllText(Path.Combine(s.Data, "atividade.jsonl"), "{quebrada\n");
            log.Add(new(DateTime.UtcNow, "a", "segunda", 1, 0, 1, null));
            Assert.True(log.Read().Select(r => r.Action).SequenceEqual(["segunda", "primeira"]));
        });

        test("leituras de sistema: discos, memoria e processos", _ =>
        {
            Assert.True(SystemInfo.Disks().Count > 0);
            var memory = SystemInfo.Memory();
            Assert.True(memory.Total > memory.Available && memory.Available > 0);
            Assert.True(SystemInfo.Processes().Any(p => p.Id == Environment.ProcessId));
        });
    }
}
