using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Vazante.Core;

/// <summary>Quarentena em outro disco e limpeza de cache que pula repositorio git e pasta em uso.</summary>
static class QuarantineDiskTests
{
    const uint OtherSerial = 0xD15C0;

    static string Other(Sandbox s) => Path.Combine(s.Root, "vol2");

    /// <summary>"vol2" se passa por outro disco: outro serial e, portanto, copia em vez de renomear.</summary>
    static Env TwoDisks(Sandbox s)
    {
        var other = Other(s);
        Directory.CreateDirectory(other);
        return s.Env with
        {
            VolumeRootOf = p => PathUtil.IsInside(p, other) ? other : s.Vol,
            Identify = p => Native.Identify(p) is { } id ? PathUtil.IsInside(p, other) ? id with { Volume = OtherSerial } : id : null,
            OtherDisk = (_, _) => other,
        };
    }

    static List<FileEntry> Files(Sandbox s, params string[] paths) => paths.Select(s.Entry).ToList();

    static Disk D(string root, long freeGb, string format = "NTFS", DriveType type = DriveType.Fixed) => new(root, "", format, type, 1000L << 30, freeGb << 30);

    public static void Register(Action<string, Action<Sandbox>> test)
    {
        test("outro disco: escolhe o interno NTFS com mais espaco e folga", _ =>
        {
            Disk[] disks = [D(@"C:\", 900), D(@"D:\", 200), D(@"E:\", 400), D(@"G:\", 950, "FAT32"), D(@"H:\", 950), D(@"R:\", 950, type: DriveType.Removable)];
            bool Internal(Disk d) => d.Root != @"H:\";
            Assert.Equal(@"E:\", SystemInfo.ChooseQuarantineDisk(disks, @"c:\", 50L << 30, Internal));
            Assert.Equal(@"C:\", SystemInfo.ChooseQuarantineDisk(disks, @"E:\", 50L << 30, Internal));
            // 400 GB livres - 310 GB deixariam menos que a folga de 100 GB.
            Assert.Equal(null, SystemInfo.ChooseQuarantineDisk(disks, @"C:\", 310L << 30, Internal));
            Assert.Equal(null, SystemInfo.ChooseQuarantineDisk([D(@"C:\", 900)], @"C:\", 1, Internal));
        });

        test("outro disco: limpar libera a origem, restaurar devolve igual", s =>
        {
            var env = TwoDisks(s);
            var a = s.File(@"cache\a.bin", "12345");
            var ro = s.File(@"cache\sub\ro.bin", "123");
            var when = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(a, when);
            File.SetAttributes(ro, FileAttributes.ReadOnly);
            var batches = new Batches(env);
            var files = Files(s, a, ro);
            Assert.Equal((s.Vol, Other(s)), batches.Destinations(files).Single());

            var result = batches.QuarantineAsync(files).Result;
            Assert.Equal(2, result.Done);
            Assert.Equal(0L, result.SameDiskBytes);
            Assert.Equal(0, Meter.Files(s.Vol).Count());
            var kept = Path.Combine(Other(s), Env.QuarantineName, result.BatchId);
            Assert.Equal("12345", File.ReadAllText(Path.Combine(kept, @"cache\a.bin")));
            Assert.Equal(2, Meter.Files(kept).Count());
            Assert.True(new DirectoryInfo(kept).GetAccessControlProtected(), "lote no outro disco visivel so para o usuario");
            Assert.Equal(BatchState.InQuarantine, batches.Load(result.BatchId).State);
            var all = batches.List([s.Vol, Other(s)]);
            Assert.Equal(8L, Batches.QuarantineBytes(all));
            Assert.Equal(8L, Batches.QuarantineBytes(all, Other(s)));
            Assert.Equal(0L, Batches.QuarantineBytes(all, s.Vol + "\\"));

            Assert.Equal(2, batches.UndoAsync(result.BatchId).Result.Done);
            Assert.Equal("12345", File.ReadAllText(a));
            Assert.Equal(when, File.GetLastWriteTimeUtc(a));
            Assert.True((File.GetAttributes(ro) & FileAttributes.ReadOnly) != 0);
            Assert.Equal(BatchState.Restored, batches.Load(result.BatchId).State);
            Assert.True(!Directory.Exists(kept));
        });

        test("outro disco: permissao propria do arquivo sobrevive a ida e a volta", s =>
        {
            var file = new FileInfo(s.File(@"cache\segredo", "12345"));
            var me = WindowsIdentity.GetCurrent().User!;
            var acl = new FileSecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new(me, FileSystemRights.FullControl, AccessControlType.Allow));
            file.SetAccessControl(acl);
            string Sddl(string p) => new FileInfo(p).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            var before = Sddl(file.FullName);
            var batches = new Batches(TwoDisks(s));
            var lote = batches.QuarantineAsync(Files(s, file.FullName)).Result.BatchId;
            Assert.Equal(before, Sddl(Meter.Files(Other(s)).Single().Path));
            Assert.Equal(1, batches.UndoAsync(lote).Result.Done);
            Assert.Equal(before, Sddl(file.FullName));
        });

        test("outro disco: copia de arquivo restrito nasce fechada mesmo em pasta aberta a todos", s =>
        {
            var file = new FileInfo(s.File(@"cache\segredo", "12345"));
            var me = WindowsIdentity.GetCurrent().User!;
            var acl = new FileSecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new(me, FileSystemRights.FullControl, AccessControlType.Allow));
            file.SetAccessControl(acl);
            var open = Directory.CreateDirectory(Path.Combine(Other(s), "aberta"));
            var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            var shared = open.GetAccessControl();
            shared.AddAccessRule(new(everyone, FileSystemRights.Read, InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            open.SetAccessControl(shared);
            bool Public(string p) => new FileInfo(p).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>().Any(r => everyone.Equals(r.IdentityReference));

            var plain = Path.Combine(open.FullName, "comum");
            File.WriteAllText(plain, "x");
            Assert.True(Public(plain), "a pasta do teste precisa mesmo ser aberta");

            // Antes de receber as permissoes finais, com o conteudo ja gravado.
            var copy = Path.Combine(open.FullName, "segredo.vzparcial");
            Assert.True(Batches.CopyContent(file.FullName, copy) is not null);
            Assert.Equal("12345", File.ReadAllText(copy));
            Assert.True(!Public(copy), "copia legivel por todos antes de ser restrita");

            // Trocar o arquivo durante a copia tem de ser recusado: quem tenta sem parar nunca consegue.
            var big = new FileInfo(s.File(@"cache\grande", new string('x', 32 << 20)));
            // Objeto novo: o mesmo FileSecurity, ja gravado uma vez, nao grava de novo.
            var bigAcl = new FileSecurity();
            bigAcl.SetSecurityDescriptorSddlForm(acl.GetSecurityDescriptorSddlForm(AccessControlSections.Access), AccessControlSections.Access);
            big.SetAccessControl(bigAcl);
            var target = Path.Combine(open.FullName, "grande.vzparcial");
            var (done, swapped, tries) = (false, false, 0);
            var thief = Task.Run(() =>
            {
                while (!Volatile.Read(ref done))
                    try { if (File.Exists(target)) { tries++; File.Move(target, target + "-roubado"); swapped = true; return; } }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            });
            try { Assert.True(Batches.CopyContent(big.FullName, target) is not null, "arquivo grande precisa estar restrito"); }
            finally { Volatile.Write(ref done, true); thief.Wait(); }
            // Depois da copia o arquivo fica livre; so importa que, se saiu, saiu completo e fechado.
            var final = swapped ? target + "-roubado" : target;
            Assert.True(tries > 0, "ninguem tentou trocar durante a copia");
            Assert.Equal(big.Length, new FileInfo(final).Length);
            Assert.True(!Public(final));
        });

        test("outro disco: a pasta do lote nao pode ser trocada durante a operacao", s =>
        {
            var refused = false;
            var parent = Path.Combine(Other(s), Env.QuarantineName);
            var result = new Batches(TwoDisks(s)).QuarantineAsync(Files(s, s.File(@"cache\a", "12345")), new Now(_ =>
            {
                try { Directory.Move(parent, parent + "-trocada"); }
                catch (IOException) { refused = true; }
            })).Result;
            Assert.True(refused && result.Done == 1);
            Directory.Move(parent, parent + "-livre");
        });

        test("outro disco: excluir de vez apaga a copia confirmada", s =>
        {
            var batches = new Batches(TwoDisks(s));
            var lote = batches.QuarantineAsync(Files(s, s.File(@"cache\a", "12345"))).Result.BatchId;
            Assert.Equal(1, batches.DeleteAsync(lote, 1, 5).Result.Done);
            Assert.Equal(0, Meter.Files(Other(s)).Count());
            Assert.Equal(BatchState.Deleted, batches.Load(lote).State);
        });

        test("sem outro disco: fica no mesmo e o resultado diz quanto nao liberou", s =>
        {
            var batches = new Batches(s.Env);
            var files = Files(s, s.File(@"cache\a", "12345"));
            Assert.Equal((s.Vol, s.Vol), batches.Destinations(files).Single());
            var result = batches.QuarantineAsync(files).Result;
            Assert.Equal(1, result.Done);
            Assert.Equal(5L, result.SameDiskBytes);
            Assert.Equal(5L, Batches.QuarantineBytes(batches.List([s.Vol])));
        });

        test("outro disco que recusa a pasta: cai para o mesmo disco", s =>
        {
            var env = TwoDisks(s);
            File.WriteAllText(Path.Combine(Other(s), Env.QuarantineName), "ocupa o nome");
            var result = new Batches(env).QuarantineAsync(Files(s, s.File(@"cache\a", "12345"))).Result;
            Assert.Equal(1, result.Done);
            Assert.Equal(5L, result.SameDiskBytes);
        });

        test("outro disco: arquivo em uso fica, sem copia sobrando", s =>
        {
            var file = s.File(@"cache\a", "12345");
            OpResult result;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                result = new Batches(TwoDisks(s)).QuarantineAsync(Files(s, file)).Result;
            Assert.Equal("em uso", result.Skipped.Single().Reason);
            Assert.Equal("12345", File.ReadAllText(file));
            Assert.Equal(0, Meter.Files(Other(s)).Count());
        });

        test("outro disco: arquivo trocado antes da copia e so pulado, sem pendencia eterna", s =>
        {
            var file = s.File(@"cache\a", "12345");
            // Troca logo depois da intencao gravada.
            var env = TwoDisks(s) with { OpenAppend = p => new CleanupTests.Hook(new FileStream(p, FileMode.Append), () => { File.Delete(file); File.WriteAllText(file, "novo"); }) };
            var result = new Batches(env).QuarantineAsync(Files(s, file)).Result;
            Assert.Equal("alterado", result.Skipped.Single().Reason);
            Assert.Equal(ItemState.Skipped, new Batches(env).Load(result.BatchId).Items.Single().State);
            Assert.Equal("novo", File.ReadAllText(file));
        });

        test("outro disco: nome provisorio de outra origem nunca e apagado", s =>
        {
            var file = s.File(@"cache\a", "12345");
            var env = TwoDisks(s);
            var ok = new Batches(env);
            var lote = ok.QuarantineAsync(Files(s, file)).Result.BatchId;
            var foreign = s.File(@"cache\a.vzparcial", "alheio");
            Assert.Equal("conflito", ok.UndoAsync(lote).Result.Skipped.Single().Reason);
            var broken = new Batches(env with { OpenAppend = p => new FailingStream(new FileStream(p, FileMode.Append), 1) });
            Assert.True(broken.UndoAsync(lote).Result.Aborted);
            ok.ReconcileAsync().Wait();
            Assert.Equal("alheio", File.ReadAllText(foreign));
            File.Delete(foreign);
            Assert.Equal(1, ok.UndoAsync(lote).Result.Done);
        });

        // Diario falha em cada ponto do movimento (ida e volta): nunca some o unico exemplar.
        foreach (var back in new[] { false, true })
            foreach (var failAt in new[] { 1, 2, 3 })
                test($"outro disco: queda na gravacao {failAt} ({(back ? "volta" : "ida")}) se recupera", s =>
                {
                    var env = TwoDisks(s);
                    var broken = env with { OpenAppend = p => new FailingStream(new FileStream(p, FileMode.Append), failAt) };
                    var file = s.File(@"cache\a", "12345");
                    var ok = new Batches(env);
                    string lote;
                    if (back)
                    {
                        lote = ok.QuarantineAsync(Files(s, file)).Result.BatchId;
                        Assert.True(new Batches(broken).UndoAsync(lote).Result.Aborted);
                    }
                    else
                    {
                        var r = new Batches(broken).QuarantineAsync(Files(s, file)).Result;
                        Assert.True(r.Aborted);
                        lote = r.BatchId;
                    }
                    Assert.Equal(0, ok.ReconcileAsync().Result.Count);
                    // Um exemplar so, inteiro, e nenhuma copia provisoria.
                    var left = Meter.Files(s.Vol).Concat(Meter.Files(Other(s))).ToList();
                    Assert.Equal("12345", File.ReadAllText(left.Single().Path));
                    if (!File.Exists(file)) Assert.Equal(1, ok.UndoAsync(lote).Result.Done);
                    Assert.Equal("12345", File.ReadAllText(file));
                });

        test("outro disco: queda entre o nome final e a remocao descarta so a copia", s =>
        {
            var env = TwoDisks(s);
            var file = s.File(@"cache\a", "12345");
            var copy = Path.Combine(Other(s), Env.QuarantineName, "queda", @"cache\a");
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
            var (src, dst) = (env.Identify(file)!.Value, env.Identify(copy)!.Value);
            s.WriteJournal("queda", new Entry("queda", 1, "intencao", "quarentena", file, copy, src.Volume, src.Index, 5,
                File.GetLastWriteTimeUtc(file).Ticks, null, dst.Volume, dst.Index));
            var batches = new Batches(env);
            batches.ReconcileAsync().Wait();
            Assert.True(File.Exists(file) && !File.Exists(copy));
            Assert.Equal(ItemState.Skipped, batches.Load("queda").Items.Single().State);
        });

        test("outro disco ausente: pendente ate voltar; restaurar e excluir nao mexem", s =>
        {
            var env = TwoDisks(s);
            var lote = new Batches(env).QuarantineAsync(Files(s, s.File(@"cache\a", "12345"))).Result.BatchId;
            var gone = new Batches(env with { Identify = p => PathUtil.IsInside(p, Other(s)) ? null : env.Identify(p) });
            Assert.Equal("unidade ausente", gone.UndoAsync(lote).Result.Skipped.Single().Reason);
            Assert.Equal("unidade ausente", gone.DeleteAsync(lote, 1, 5).Result.Skipped.Single().Reason);
            // A letra da origem agora e outro disco: nao restaura nele.
            var swapped = new Batches(env with { Identify = p => env.Identify(p) is { } id ? PathUtil.IsInside(p, Other(s)) ? id : id with { Volume = 7 } : null });
            Assert.Equal("unidade ausente", swapped.UndoAsync(lote).Result.Skipped.Single().Reason);
            Assert.Equal(1, new Batches(env).UndoAsync(lote).Result.Done);
        });

        test("cache: pula pasta com .git (pasta ou arquivo) e mostra o que pulou", s =>
        {
            s.File(@"cache\lixo\a", "123");
            s.File(@"cache\scratch\solto", "1");
            s.File(@"cache\scratch\repo\.git\objects\ab\x", "12345");
            s.File(@"cache\scratch\repo\src\main.cs", "1234567");
            s.File(@"cache\scratch\worktree\.git", "gitdir: D:/x");
            s.File(@"cache\scratch\worktree\fundo\b", "1");
            CacheDef[] defs = [new("c", "Cache", Path.Combine(s.Vol, "cache"))];
            var preview = Caches.AnalyzeAsync(defs).Result;
            Assert.Equal(4L, preview[0].Bytes);
            var skipped = preview[0].Skipped.OrderBy(x => x.Path).ToList();
            Assert.Equal(2, skipped.Count);
            Assert.Equal(new CacheSkip(Path.Combine(s.Vol, @"cache\scratch\repo"), Caches.GitRepo, 2, 12), skipped[0]);
            Assert.Equal(Path.Combine(s.Vol, @"cache\scratch\worktree"), skipped[1].Path);

            var result = Caches.QuarantineAsync(s.Env, preview).Result;
            Assert.Equal(2, result.Done);
            Assert.Equal(2, result.Skipped.Count(x => x.Reason == Caches.GitRepo));
            Assert.True(File.Exists(Path.Combine(s.Vol, @"cache\scratch\repo\.git\objects\ab\x")));
            Assert.True(File.Exists(Path.Combine(s.Vol, @"cache\scratch\worktree\fundo\b")));
        });

        test("cache: raiz que e repositorio nao perde nada", s =>
        {
            s.File(@"cache\.git\HEAD");
            s.File(@"cache\a");
            var preview = Caches.AnalyzeAsync([new("c", "Cache", Path.Combine(s.Vol, "cache"))]).Result[0];
            Assert.Equal(0, preview.Files.Count);
            Assert.Equal(Caches.GitRepo, preview.Skipped.Single().Reason);
        });

        test("cache: pula pasta com arquivo aberto ou processo dentro; na raiz, so o arquivo", s =>
        {
            s.File(@"cache\livre\a", "123");
            var open = s.File(@"cache\app\indice", "12");
            s.File(@"cache\app\dados\b", "12");
            var atRoot = s.File(@"cache\raiz.log", "1");
            s.File(@"cache\outro.log", "1");
            s.File(@"cache\sessao\nota", "1");
            CacheDef[] defs = [new("c", "Cache", Path.Combine(s.Vol, "cache"))];
            using var shell = Process.Start(new ProcessStartInfo("cmd.exe", "/c pause")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, WorkingDirectory = Path.Combine(s.Vol, @"cache\sessao") })!;
            try
            {
                using var f1 = new FileStream(open, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var f2 = new FileStream(atRoot, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var p = Caches.AnalyzeAsync(defs).Result[0];
                Assert.Equal("a,outro.log", string.Join(",", p.Files.Select(f => Path.GetFileName(f.Path)).Order()));
                Assert.Equal("app,raiz.log,sessao", string.Join(",", p.Skipped.Select(x => Path.GetFileName(x.Path)).Order()));
                Assert.True(p.Skipped.All(x => x.Reason == Caches.InUse));
            }
            finally
            {
                shell.Kill();
                shell.WaitForExit();
            }
            Assert.Equal(0, Caches.AnalyzeAsync(defs).Result[0].Skipped.Count);
        });

        test("cache: virou repositorio depois da previa = nao move", s =>
        {
            var file = s.File(@"cache\novo\a");
            var preview = Caches.AnalyzeAsync([new("c", "Cache", Path.Combine(s.Vol, "cache"))]).Result;
            Assert.Equal(1, preview[0].Files.Count);
            s.File(@"cache\novo\.git", "gitdir: x");
            s.File(@"cache\surgiu-depois");
            var result = Caches.QuarantineAsync(s.Env, preview).Result;
            Assert.Equal(0, result.Done);
            Assert.True(File.Exists(file) && File.Exists(Path.Combine(s.Vol, @"cache\surgiu-depois")));
        });

        test("diario: rabo cortado longe do fim do bloco e descartado ao reabrir", s =>
        {
            var batches = new Batches(s.Env);
            var lote = batches.QuarantineAsync(Files(s, s.File(@"cache\a", "1"))).Result.BatchId;
            File.AppendAllText(Journal.PathOf(s.Env, lote), new string('x', 10_000));
            Assert.Equal(BatchState.InQuarantine, batches.Load(lote).State);
            Assert.Equal(1, batches.UndoAsync(lote).Result.Done);
            Assert.True(!s.JournalText(lote).Contains("xxx"));
            Assert.Equal(BatchState.Restored, batches.Load(lote).State);
        });
    }

    static bool GetAccessControlProtected(this DirectoryInfo d) => d.GetAccessControl().AreAccessRulesProtected;
}
