using Vazante.Core;

static class OrganizeTests
{
    static readonly OrganizeRules Open = new([], []);

    static OpResult Run(Sandbox s, string folder) =>
        new Batches(s.Env).OrganizeAsync(folder, Organizer.Plan(s.Env, Open, folder), Open).Result;

    public static void Register(Action<string, Action<Sandbox>> test)
    {
        test("organizar so arquivos soltos e desfazer o lote", s =>
        {
            var folder = s.Dir("entrada");
            var photo = s.File(@"entrada\a.jpg", "foto");
            var doc = s.File(@"entrada\b.pdf", "pdf");
            var nested = s.File(@"entrada\sub\c.jpg");
            var unknown = s.File(@"entrada\d.xyz");
            var hidden = s.File(@"entrada\e.jpg");
            File.SetAttributes(hidden, FileAttributes.Hidden);
            s.File(@"entrada\Documentos\antigo.txt");

            var result = Run(s, folder);
            var batches = new Batches(s.Env);
            Assert.Equal(2, result.Done);
            Assert.True(File.Exists(Path.Combine(folder, "Imagens", "a.jpg")) && File.Exists(Path.Combine(folder, "Documentos", "b.pdf")));
            Assert.True(File.Exists(nested) && File.Exists(unknown) && File.Exists(hidden));
            Assert.Equal(BatchState.Done, batches.Load(result.BatchId).State);

            Assert.Equal(2, batches.UndoAsync(result.BatchId).Result.Done);
            Assert.True(File.Exists(photo) && File.Exists(doc));
            Assert.True(!Directory.Exists(Path.Combine(folder, "Imagens")));
            Assert.True(File.Exists(Path.Combine(folder, "Documentos", "antigo.txt")));
            Assert.Equal(BatchState.Undone, batches.Load(result.BatchId).State);
        });

        test("F10: reusa a pasta da categoria (outro idioma ou nome antigo) e o desfazer nao a apaga", s =>
        {
            var folder = s.Dir("entrada");
            s.Dir(@"entrada\Bilder");
            s.Dir(@"entrada\videos");
            s.Dir(@"entrada\Documents");
            string[] files = [s.File(@"entrada\a.jpg"), s.File(@"entrada\b.mp4"), s.File(@"entrada\c.pdf"), s.File(@"entrada\d.mp3")];
            var result = Run(s, folder);
            Assert.Equal(4, result.Done);
            string In(string dir) => Path.Combine(folder, dir);
            Assert.True(File.Exists(In(@"Bilder\a.jpg")) && File.Exists(In(@"videos\b.mp4")) && File.Exists(In(@"Documents\c.pdf")) && File.Exists(In(@"Áudio\d.mp3")));
            Assert.True(!Directory.Exists(In("Imagens")) && !Directory.Exists(In("Vídeos")) && !Directory.Exists(In("Documentos")));

            Assert.Equal(4, new Batches(s.Env).UndoAsync(result.BatchId).Result.Done);
            Assert.True(files.All(File.Exists));
            Assert.True(Directory.Exists(In("Bilder")) && Directory.Exists(In("videos")) && Directory.Exists(In("Documents")));
            Assert.True(!Directory.Exists(In("Áudio")));
        });

        test("F10: cria com o nome do idioma atual; entre duas existentes vence a do idioma", s =>
        {
            string Where(string language, params string[] existing)
            {
                var folder = s.Dir("f10-" + language + existing.Length);
                foreach (var name in existing) s.Dir(Path.Combine(folder, name));
                File.WriteAllText(Path.Combine(folder, "a.jpg"), "x");
                var plan = Organizer.Plan(s.Env, Open, folder);
                Assert.Equal(1, new Batches(s.Env).OrganizeAsync(folder, plan, Open, language: language).Result.Done);
                return Path.GetFileName(Directory.GetFiles(folder, "a.jpg", SearchOption.AllDirectories).Single()[..^6]);
            }
            Assert.Equal("Imágenes", Where("es"));
            Assert.Equal("Bilder", Where("de"));
            Assert.Equal("Images", Where("en", "Imagens", "Images"));
            Assert.Equal("Imagens", Where("de", "Images", "Imagens"));
        });

        test("C4: nome final (2) decidido antes de gravar a intencao", s =>
        {
            var folder = s.Dir("entrada");
            var existing = s.File(@"entrada\Imagens\a.jpg", "ja estava");
            s.File(@"entrada\a.jpg", "nova");
            var result = Run(s, folder);
            var intent = s.JournalText(result.BatchId).Split('\n').First(l => l.Contains("\"intencao\""));
            Assert.True(intent.Contains("a (2).jpg"));
            Assert.Equal("ja estava", File.ReadAllText(existing));
            Assert.Equal("nova", File.ReadAllText(Path.Combine(folder, "Imagens", "a (2).jpg")));

            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var free = Path.Combine(folder, "livre.txt");
            Assert.Equal(free, PathUtil.Unique(free, reserved));
            Assert.Equal(Path.Combine(folder, "livre (2).txt"), PathUtil.Unique(free, reserved));
        });

        test("desfazer: alterado e conflito ficam, e da para tentar de novo", s =>
        {
            var folder = s.Dir("entrada");
            var a = s.File(@"entrada\a.jpg", "a");
            var b = s.File(@"entrada\b.jpg", "b");
            var c = s.File(@"entrada\c.jpg", "c");
            var result = Run(s, folder);
            var movedA = Path.Combine(folder, "Imagens", "a.jpg");
            File.Move(movedA, movedA + ".outro");
            File.WriteAllText(movedA, "impostor");
            File.WriteAllText(b, "ocupou");

            var batches = new Batches(s.Env);
            var undo = batches.UndoAsync(result.BatchId).Result;
            Assert.Equal(1, undo.Done);
            Assert.True(undo.Skipped.Select(x => x.Reason).Order().SequenceEqual(["alterado", "conflito"]));
            Assert.Equal("ocupou", File.ReadAllText(b));
            Assert.True(!File.Exists(a) && File.Exists(c) && File.Exists(movedA));
            Assert.Equal(BatchState.UndonePartial, batches.Load(result.BatchId).State);

            File.Delete(b);
            Assert.Equal(1, batches.UndoAsync(result.BatchId).Result.Done);
            Assert.Equal("b", File.ReadAllText(b));
        });

        test("organizar: arquivo travado e pulado, lote parcial", s =>
        {
            var folder = s.Dir("entrada");
            var a = s.File(@"entrada\a.jpg");
            s.File(@"entrada\b.jpg");
            OpResult result;
            using (new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.None))
                result = Run(s, folder);
            Assert.Equal("em uso", result.Skipped.Single().Reason);
            Assert.Equal(1, result.Done);
            Assert.Equal(BatchState.Partial, new Batches(s.Env).Load(result.BatchId).State);
        });

        test("excluir nao vale para lote de organizacao", s =>
        {
            var folder = s.Dir("entrada");
            s.File(@"entrada\a.jpg", "1");
            var result = Run(s, folder);
            Assert.Throws<InvalidOperationException>(() => new Batches(s.Env).DeleteAsync(result.BatchId, 1, 1).Wait());
            Assert.True(File.Exists(Path.Combine(folder, "Imagens", "a.jpg")));
        });

        test("C5: lugares proibidos, e o servico recusa mesmo com plano pronto", s =>
        {
            var zone = s.Dir("Docs");
            var appData = s.Dir("AppData");
            var hidden = s.Dir("oculta");
            new DirectoryInfo(hidden).Attributes |= FileAttributes.Hidden;
            var system = s.Dir("sistema");
            new DirectoryInfo(system).Attributes |= FileAttributes.System;
            var rules = new OrganizeRules([zone], [appData]);
            var env = s.Env with { DataDir = s.Dir("dados-do-app") };
            string? Why(string folder) => Organizer.Blocked(env, rules, folder);

            Assert.Equal("raiz de volume", Why(s.Vol));
            Assert.Equal("raiz de volume", Why(s.Vol + @"\"));
            Assert.Equal("raiz de volume", Why(Path.GetPathRoot(s.Vol)!));
            Assert.Equal("zona da tarefa", Why(zone));
            Assert.Equal("zona da tarefa", Why(s.Dir(@"Docs\dentro")));
            Assert.Equal("zona da tarefa", Why(Path.Combine(s.Vol, "Docs2", "..", "Docs") + @"\"));
            Assert.Equal<string?>(null, Why(s.Dir("Docs2")));
            Assert.Equal("pasta protegida", Why(appData));
            Assert.Equal("pasta protegida", Why(s.Dir(@"AppData\Local\Vazante")));
            Assert.Equal("pasta protegida", Why(env.DataDir));
            Assert.Equal("quarentena", Why(s.Dir(Env.QuarantineName + @"\lote")));
            Assert.Equal("pasta oculta ou de sistema", Why(hidden));
            Assert.Equal("pasta oculta ou de sistema", Why(s.Dir(@"oculta\filha")));
            Assert.Equal("pasta oculta ou de sistema", Why(system));
            Assert.Equal("link", Why(s.Junction(Path.Combine(s.Vol, "atalho"), zone)));

            var file = s.File(@"Docs\a.jpg");
            var result = new Batches(env).OrganizeAsync(zone, [new(file, "Imagens", 1)], rules).Result;
            Assert.Equal(0, result.Done);
            Assert.True(File.Exists(file));
            Assert.Throws<InvalidOperationException>(() => Organizer.Plan(env, rules, zone));
        });

        test("C5: plano adulterado (outra pasta ou categoria com ..) nao move", s =>
        {
            var folder = s.Dir("entrada");
            var nested = s.File(@"entrada\sub\n.jpg");
            var loose = s.File(@"entrada\a.jpg");
            var result = new Batches(s.Env).OrganizeAsync(folder, [new(nested, "Imagens", 1), new(loose, @"..\fora", 1), new(loose, "..", 1)], Open).Result;
            Assert.Equal(0, result.Done);
            Assert.Equal(3, result.Skipped.Count);
            Assert.True(File.Exists(nested) && File.Exists(loose));
        });

        test("C5: categoria que e junction para uma zona e recusada", s =>
        {
            var folder = s.Dir("entrada");
            var zone = s.Dir("zona");
            s.Junction(Path.Combine(folder, "Imagens"), zone);
            var file = s.File(@"entrada\a.jpg");
            var rules = new OrganizeRules([zone], []);
            var result = new Batches(s.Env).OrganizeAsync(folder, Organizer.Plan(s.Env, rules, folder), rules).Result;
            Assert.Equal("link", result.Skipped.Single().Reason);
            Assert.True(File.Exists(file));
        });

        test("zonas da tarefa lidas do config, com lista fixa de reserva", s =>
        {
            string[] fallback = [Path.Combine(s.Vol, "reserva")];
            var input = Path.Combine(s.Vol, "entrada");
            var drive = Path.Combine(s.Vol, "disco");
            var dest = Path.Combine(s.Vol, "destino");
            var json = System.Text.Json.JsonSerializer.Serialize(new { inputs = new[] { new { path = input } }, drive_root = drive, destinations = new { a = new { images = dest } } });
            var config = s.File("config.json", json);
            Assert.True(Organizer.LoadZones(config, fallback).SequenceEqual([input, drive, dest]));
            Assert.True(Organizer.LoadZones(s.File("ruim.json", "{ nao e json"), fallback).SequenceEqual(fallback));
            Assert.True(Organizer.LoadZones(s.File("vazio.json", "{}"), fallback).SequenceEqual(fallback));
            Assert.True(Organizer.LoadZones(Path.Combine(s.Vol, "nao-existe"), fallback).SequenceEqual(fallback));
            Assert.True(Organizer.LoadZones(null, fallback).SequenceEqual(fallback));
        });

        test("4.4.0: KnownLocations.OrganizeRules permite pastas do usuario e mantem sistema protegido", s =>
        {
            var rules = KnownLocations.OrganizeRules();
            Assert.Equal(0, rules.Zones.Count);
            Assert.True(rules.Forbidden.Any(f => f.Contains("Windows", StringComparison.OrdinalIgnoreCase)));
            Assert.True(rules.Forbidden.Any(f => f.Contains("AppData", StringComparison.OrdinalIgnoreCase)));
        });
    }
}
