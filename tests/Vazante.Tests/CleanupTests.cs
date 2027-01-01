using Vazante.Core;

/// <summary>Limpeza -> quarentena -> restaurar/excluir, diario e reconciliacao.</summary>
static class CleanupTests
{
    static OpResult Clean(Sandbox s, params string[] files) =>
        new Batches(s.Env).QuarantineAsync(files.Select(s.Entry).ToList()).Result;

    static string QuarantinePath(Sandbox s, string lote, string relative) => Path.Combine(s.Vol, Env.QuarantineName, lote, relative);

    static string[] Three(Sandbox s) => [s.File(@"cache\1.bin", "1"), s.File(@"cache\2.bin", "22"), s.File(@"cache\3.bin", "333")];

    public static void Register(Action<string, Action<Sandbox>> test)
    {
        test("cancelar marca o resultado (mover, restaurar, excluir)", s =>
        {
            var batches = new Batches(s.Env);
            using var first = new CancellationTokenSource();
            var moved = batches.QuarantineAsync(Three(s).Select(s.Entry).ToList(), new Now(n => { if (n == 2) first.Cancel(); }), first.Token).Result;
            Assert.True(moved.Cancelled && moved.Done < 3);
            var rest = batches.QuarantineAsync(Directory.GetFiles(s.Dir("cache")).Select(s.Entry).ToList()).Result;
            Assert.True(!rest.Cancelled);

            using var second = new CancellationTokenSource();
            var back = batches.UndoAsync(rest.BatchId, new Now(_ => second.Cancel()), second.Token).Result;
            Assert.True(back.Cancelled && back.Done == 1);

            using var third = new CancellationTokenSource();
            var left = batches.Load(rest.BatchId);
            third.Cancel();
            var deleted = batches.DeleteAsync(rest.BatchId, left.Count, left.Bytes, null, third.Token).Result;
            Assert.True(deleted.Cancelled && deleted.Done == 0);
        });

        test("lote em andamento continua na lista enquanto o diario esta aberto", s =>
        {
            var done = Clean(s, Three(s));
            using var writing = new FileStream(Journal.PathOf(s.Env, done.BatchId), FileMode.Append, FileAccess.Write, FileShare.Read);
            Assert.True(new Batches(s.Env).List([s.Vol]).Any(b => b.Id == done.BatchId && b.Count == 3));
        });

        test("medidor: conta ocultos e nao segue junction", s =>
        {
            s.File(@"cache\a", "12345");
            File.SetAttributes(s.File(@"cache\sub\oculto", "123"), FileAttributes.Hidden | FileAttributes.System);
            s.File(@"fora\grande", new string('x', 100));
            s.Junction(Path.Combine(s.Vol, "cache", "atalho"), Path.Combine(s.Vol, "fora"));
            Assert.Equal(8L, Meter.Total(Meter.Files(Path.Combine(s.Vol, "cache"))));
            Assert.Equal(0, Meter.Files(Path.Combine(s.Vol, "cache", "atalho")).Count());
        });

        test("analisar -> limpar -> analisar, com arquivo travado", s =>
        {
            s.File(@"cache\a", "12345");
            File.SetAttributes(s.File(@"cache\sub\b", "123"), FileAttributes.Hidden);
            File.SetAttributes(s.File(@"cache\sub\ro", "12"), FileAttributes.ReadOnly);
            var locked = s.File(@"cache\travado", "1234567");
            CacheDef[] defs = [new("c", "Cache", Path.Combine(s.Vol, "cache"))];
            var before = Caches.AnalyzeAsync(defs).Result[0];
            Assert.Equal(17L, before.Bytes);

            OpResult result;
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
                result = new Batches(s.Env).QuarantineAsync(before.Files).Result;

            var after = Caches.AnalyzeAsync(defs).Result[0];
            Assert.Equal(3, result.Done);
            Assert.Equal("em uso", result.Skipped.Single().Reason);
            Assert.Equal(before.Bytes - after.Bytes, result.Bytes);
            Assert.Equal(7L, after.Bytes);
            var batch = new Batches(s.Env).Load(result.BatchId);
            Assert.Equal(BatchState.InQuarantinePartial, batch.State);
            Assert.Equal(result.Bytes, batch.Bytes);
            Assert.Equal(result.Bytes, Meter.Total(Meter.Files(Path.Combine(s.Vol, Env.QuarantineName, result.BatchId))));
            Assert.Equal(1, s.Env.Activity.Read().Count);
        });

        test("idade minima vale na previa (a lista da previa e o que se move)", s =>
        {
            var old = s.File(@"temp\velho", "123");
            s.File(@"temp\novo", "12345");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-3));
            var preview = Caches.AnalyzeAsync([new("t", "Temp", Path.Combine(s.Vol, "temp"), TimeSpan.FromDays(1))]).Result[0];
            Assert.Equal(3L, preview.Bytes);
            s.File(@"temp\surgiu-depois", "1");
            Assert.Equal(1, new Batches(s.Env).QuarantineAsync(preview.Files).Result.Done);
            Assert.True(File.Exists(Path.Combine(s.Vol, "temp", "surgiu-depois")));
        });

        test("quarentena preserva o caminho e restaurar devolve tudo", s =>
        {
            var files = Three(s);
            var batches = new Batches(s.Env);
            var lote = Clean(s, files).BatchId;
            Assert.True(File.Exists(QuarantinePath(s, lote, @"cache\2.bin")));
            Assert.Equal(BatchState.InQuarantine, batches.Load(lote).State);
            Assert.Equal(3, batches.UndoAsync(lote).Result.Done);
            Assert.True(files.All(File.Exists));
            Assert.Equal(BatchState.Restored, batches.Load(lote).State);
            Assert.True(!Directory.Exists(QuarantinePath(s, lote, "")));
        });

        test("link: arquivo atras de junction nao e movido", s =>
        {
            var target = s.File(@"fora\precioso");
            s.Dir("cache");
            var link = s.Junction(Path.Combine(s.Vol, "cache", "atalho"), Path.Combine(s.Vol, "fora"));
            var result = Clean(s, Path.Combine(link, "precioso"));
            Assert.Equal("link", result.Skipped.Single().Reason);
            Assert.True(File.Exists(target));
        });

        test("restaurar nunca sobrescreve", s =>
        {
            var file = s.File(@"cache\a", "antigo");
            var lote = Clean(s, file).BatchId;
            s.File(@"cache\a", "novo");
            var batches = new Batches(s.Env);
            Assert.Equal("conflito", batches.UndoAsync(lote).Result.Skipped.Single().Reason);
            Assert.Equal("novo", File.ReadAllText(file));
            Assert.Equal(BatchState.InQuarantinePartial, batches.Load(lote).State);
        });

        test("identidade diferente na quarentena: nao restaura nem apaga", s =>
        {
            var file = s.File(@"cache\a", "1234");
            var lote = Clean(s, file).BatchId;
            var inside = QuarantinePath(s, lote, @"cache\a");
            File.Move(inside, inside + ".guardado");
            File.WriteAllText(inside, "outr");
            var batches = new Batches(s.Env);
            Assert.Equal("alterado", batches.UndoAsync(lote).Result.Skipped.Single().Reason);
            Assert.Equal("alterado", batches.DeleteAsync(lote, 1, 4).Result.Skipped.Single().Reason);
            Assert.True(File.Exists(inside) && !File.Exists(file));
        });

        test("excluir exige a contagem e o tamanho confirmados", s =>
        {
            var files = Three(s);
            File.SetAttributes(files[0], FileAttributes.ReadOnly);
            var lote = Clean(s, files).BatchId;
            var batches = new Batches(s.Env);
            Assert.Throws<InvalidOperationException>(() => batches.DeleteAsync(lote, 2, 6).Wait());
            Assert.Equal(3, Meter.Files(QuarantinePath(s, lote, "")).Count());
            var result = batches.DeleteAsync(lote, 3, 6).Result;
            Assert.Equal(3, result.Done);
            Assert.Equal(6L, result.Bytes);
            Assert.Equal(BatchState.Deleted, batches.Load(lote).State);
            Assert.True(!Directory.Exists(QuarantinePath(s, lote, "")));
        });

        test("excluir: arquivo travado fica e o lote segue", s =>
        {
            var files = Three(s);
            var lote = Clean(s, files).BatchId;
            var batches = new Batches(s.Env);
            using (new FileStream(QuarantinePath(s, lote, @"cache\2.bin"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var result = batches.DeleteAsync(lote, 3, 6).Result;
                Assert.Equal(2, result.Done);
                Assert.Equal("em uso", result.Skipped.Single().Reason);
            }
            Assert.Equal(BatchState.InQuarantinePartial, batches.Load(lote).State);
            Assert.Equal(1, batches.DeleteAsync(lote, 1, 2).Result.Done);
        });

        test("excluir so age dentro da quarentena do proprio lote", s =>
        {
            var outside = s.File("precioso", "1234");
            var id = Native.Identify(outside)!.Value;
            var info = new FileInfo(outside);
            var forged = new Entry("forjado", 1, "feito", "quarentena", Path.Combine(s.Vol, "x"), outside, id.Volume, id.Index, info.Length, info.LastWriteTimeUtc.Ticks);
            s.WriteJournal("forjado", forged);
            var result = new Batches(s.Env).DeleteAsync("forjado", 1, 4).Result;
            Assert.Equal("fora da quarentena", result.Skipped.Single().Reason);
            Assert.True(File.Exists(outside));
            Assert.Throws<ArgumentException>(() => new Batches(s.Env).Load(@"..\forjado"));
        });

        test("diario com linha invalida no meio: lote suspeito e somente leitura", s =>
        {
            var lote = Clean(s, Three(s)).BatchId;
            var path = Journal.PathOf(s.Env, lote);
            var lines = File.ReadAllLines(path).ToList();
            lines.Insert(2, "{lixo");
            File.WriteAllText(path, string.Join('\n', lines) + "\n");
            var batches = new Batches(s.Env);
            Assert.Equal(BatchState.Suspect, batches.Load(lote).State);
            Assert.Throws<InvalidOperationException>(() => batches.UndoAsync(lote).Wait());
            Assert.Throws<InvalidOperationException>(() => batches.DeleteAsync(lote, 3, 6).Wait());
            Assert.Equal(3, Meter.Files(QuarantinePath(s, lote, "")).Count());
        });

        test("diario com ultima linha truncada: descartada e o lote continua utilizavel", s =>
        {
            var files = Three(s);
            var lote = Clean(s, files).BatchId;
            File.AppendAllText(Journal.PathOf(s.Env, lote), "{\"lote\":\"" + lote + "\",\"se");
            var batches = new Batches(s.Env);
            Assert.Equal(BatchState.InQuarantine, batches.Load(lote).State);
            Assert.Equal(3, batches.UndoAsync(lote).Result.Done);
            Assert.Equal(BatchState.Restored, batches.Load(lote).State);
        });

        test("quarentena sem diario: lote orfao, listado e nunca apagado", s =>
        {
            var kept = s.File(Env.QuarantineName + @"\20200101-000000-orfao\a");
            var batches = new Batches(s.Env);
            var orphan = batches.List([s.Vol]).Single();
            Assert.Equal(BatchState.Orphan, orphan.State);
            Assert.Throws<IOException>(() => batches.DeleteAsync(orphan.Id, 0, 0).Wait());
            Assert.True(File.Exists(kept));
        });

        test("reconciliacao: movido=feito, parado=interrompido, sumido=pendente", s =>
        {
            Entry Intent(int seq, string from, string to, string identityAt)
            {
                var id = Native.Identify(identityAt)!.Value;
                return new("queda", seq, "intencao", "quarentena", from, to, id.Volume, id.Index, 1, 0);
            }
            var movedTo = s.File(Env.QuarantineName + @"\queda\movido", "1");
            var still = s.File("parado", "1");
            var gone = s.File("some", "1");
            var entries = new[]
            {
                Intent(1, Path.Combine(s.Vol, "movido"), movedTo, movedTo),
                Intent(2, still, QuarantinePath(s, "queda", "parado"), still),
                Intent(3, gone, QuarantinePath(s, "queda", "some"), gone),
            };
            File.Delete(gone);
            s.WriteJournal("queda", entries);
            var batches = new Batches(s.Env);
            Assert.Equal(BatchState.Interrupted, batches.Load("queda").State);
            var alerts = batches.ReconcileAsync().Result;
            Assert.Equal("nao encontrado", alerts.Single().Reason);
            var items = batches.Load("queda").Items;
            Assert.Equal(ItemState.Moved, items[0].State);
            Assert.Equal(ItemState.Skipped, items[1].State);
            Assert.Equal("interrompido", items[1].Reason);
            Assert.Equal(ItemState.Pending, items[2].State);
            var size = s.JournalText("queda").Length;
            batches.ReconcileAsync().Wait();
            Assert.Equal(size, s.JournalText("queda").Length);
        });

        test("reconciliacao de exclusao interrompida", s =>
        {
            var files = Three(s);
            var lote = Clean(s, files).BatchId;
            // Cai depois de apagar o primeiro, antes de gravar "feito".
            var failing = s.Env with { OpenAppend = p => new FailingStream(new FileStream(p, FileMode.Append), 2) };
            Assert.True(new Batches(failing).DeleteAsync(lote, 3, 6).Result.Aborted);
            var batches = new Batches(s.Env);
            Assert.Equal(BatchState.Interrupted, batches.Load(lote).State);
            batches.ReconcileAsync().Wait();
            Assert.Equal(ItemState.Deleted, batches.Load(lote).Items[0].State);
            Assert.Equal(2, batches.Load(lote).Count);
        });

        test("C3: falha ao gravar a intencao aborta antes do proximo movimento", s =>
        {
            var files = Three(s);
            var env = s.Env with { OpenAppend = p => new FailingStream(new FileStream(p, FileMode.Append), 3) };
            var result = new Batches(env).QuarantineAsync(files.Select(s.Entry).ToList()).Result;
            Assert.True(result.Aborted);
            Assert.Equal(1, result.Done);
            Assert.True(!File.Exists(files[0]) && File.Exists(files[1]) && File.Exists(files[2]));
        });

        test("C3: falha ao gravar 'feito' aborta; a reconciliacao acha o movido", s =>
        {
            var files = Three(s);
            var env = s.Env with { OpenAppend = p => new FailingStream(new FileStream(p, FileMode.Append), 2) };
            var result = new Batches(env).QuarantineAsync(files.Select(s.Entry).ToList()).Result;
            Assert.True(result.Aborted);
            Assert.True(!File.Exists(files[0]) && File.Exists(files[1]) && File.Exists(files[2]));
            var batches = new Batches(s.Env);
            Assert.Equal(BatchState.Interrupted, batches.Load(result.BatchId).State);
            batches.ReconcileAsync().Wait();
            Assert.Equal(ItemState.Moved, batches.Load(result.BatchId).Items.Single().State);
            Assert.Equal(1, batches.UndoAsync(result.BatchId).Result.Done);
            Assert.True(File.Exists(files[0]));
        });

        test("C3: diario que nem abre nao move nada", s =>
        {
            var files = Three(s);
            File.WriteAllText(s.Data, "ocupa o lugar da pasta");
            var result = new Batches(s.Env).QuarantineAsync(files.Select(s.Entry).ToList()).Result;
            Assert.True(result.Aborted);
            Assert.True(files.All(File.Exists));
        });

        test("C4: volume some no meio = pendente, resolvido quando volta", s =>
        {
            var file = s.File(@"cache\a");
            var absent = false;
            var env = s.Env with
            {
                Identify = p => absent && p == s.Vol ? null : Native.Identify(p),
                // O volume "some" logo depois da intencao gravada.
                OpenAppend = p => new Hook(new FileStream(p, FileMode.Append), () => absent = true),
            };
            var batches = new Batches(env);
            OpResult result;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
                result = batches.QuarantineAsync([s.Entry(file)]).Result;
            Assert.Equal(BatchState.Interrupted, batches.Load(result.BatchId).State);
            batches.ReconcileAsync().Wait();
            Assert.Equal(ItemState.Pending, batches.Load(result.BatchId).Items.Single().State);
            absent = false;
            batches.ReconcileAsync().Wait();
            Assert.Equal(ItemState.Skipped, batches.Load(result.BatchId).Items.Single().State);
        });

        test("unidade ausente: restaurar e excluir nao mexem no lote", s =>
        {
            var lote = Clean(s, Three(s)).BatchId;
            var batches = new Batches(s.Env with { Identify = p => p == s.Vol ? null : Native.Identify(p) });
            var journal = s.JournalText(lote);
            Assert.Equal(3, batches.UndoAsync(lote).Result.Skipped.Count);
            Assert.Equal(3, batches.DeleteAsync(lote, 3, 6).Result.Skipped.Count);
            Assert.Equal(journal, s.JournalText(lote));
            Assert.Equal(3, Meter.Files(QuarantinePath(s, lote, "")).Count());
        });

        test("outro volume: recusado, nunca copia+apaga", s =>
        {
            var file = s.File(@"cache\a");
            var env = s.Env with { Identify = p => p == s.Vol ? new FileId(12345, 1) : Native.Identify(p) };
            var result = new Batches(env).QuarantineAsync([s.Entry(file)]).Result;
            Assert.Equal("outro volume", result.Skipped.Single().Reason);
            Assert.True(File.Exists(file));
        });

        test("cancelar deixa o resto no lugar", s =>
        {
            var files = Three(s);
            using var cancel = new CancellationTokenSource();
            var batches = new Batches(s.Env);
            var result = batches.QuarantineAsync(files.Select(s.Entry).ToList(), new Now(n => { if (n == 2) cancel.Cancel(); }), cancel.Token).Result;
            Assert.Equal(1, result.Done);
            Assert.True(File.Exists(files[1]) && File.Exists(files[2]));
            Assert.Equal(BatchState.InQuarantinePartial, batches.Load(result.BatchId).State);
        });

        test("trava ocupada: segunda operacao recusada sem efeito", s =>
        {
            var files = Three(s);
            using (OpLock.Acquire(s.Env.LockName))
            {
                Assert.True(OpLock.TryAcquire(s.Env.LockName) is null);
                Assert.Throws<BusyException>(() => new Batches(s.Env).QuarantineAsync(files.Select(s.Entry).ToList()).Wait());
            }
            Assert.True(files.All(File.Exists));
            Assert.True(!Directory.Exists(s.Env.JournalDir));
            Assert.Equal(3, Clean(s, files).Done);
        });
    }

    internal sealed class Hook(Stream inner, Action afterWrite) : Stream
    {
        int writes;
        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            if (++writes == 1) afterWrite();
        }
        public override void Flush() => inner.Flush();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) => inner.Dispose();
    }
}

/// <summary>IProgress sincrono (o Progress&lt;T&gt; do .NET posta em outra thread).</summary>
sealed class Now(Action<int> action) : IProgress<int>
{
    public void Report(int value) => action(value);
}
