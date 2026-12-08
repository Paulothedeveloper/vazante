namespace Vazante.Core;

public enum BatchKind { Quarantine, Organize }

public enum BatchState
{
    Empty, Interrupted, Suspect, Orphan,
    InQuarantine, InQuarantinePartial, Restored, Deleted,
    Done, Partial, Undone, UndonePartial,
}

public enum ItemState { Pending, Moved, Skipped, Returned, Deleted }

/// <param name="Move">Origem, destino e identidade registrados na ida.</param>
/// <param name="PendingOp">Operacao sem desfecho, quando <see cref="ItemState.Pending"/>.</param>
public sealed record BatchItem(Entry Move, ItemState State, string? PendingOp = null, string? Reason = null);

public sealed record Batch(string Id, BatchKind? Kind, BatchState State, IReadOnlyList<BatchItem> Items, IReadOnlyList<string> CreatedDirs, string? OrphanDir = null)
{
    /// <summary>Contagem e tamanho do que ainda esta no destino (o que a 2a confirmacao mostra).</summary>
    public int Count => Items.Count(i => i.State == ItemState.Moved);
    public long Bytes => Items.Where(i => i.State == ItemState.Moved).Sum(i => i.Move.Tamanho);
}

public sealed record Skip(string Path, string Reason);

/// <param name="Aborted">O diario falhou: nada mais foi movido depois disso.</param>
public sealed record OpResult(string BatchId, int Done, long Bytes, IReadOnlyList<Skip> Skipped, bool Aborted = false, string? Error = null, bool Cancelled = false);

public sealed record Alert(string BatchId, string Path, string Reason);

/// <summary>Quarentena, organizacao, volta, exclusao definitiva e reconciliacao, todos sobre o mesmo diario.</summary>
public sealed class Batches(Env env)
{
    sealed class Tally
    {
        public int Done;
        public long Bytes;
        /// <summary>Parou antes do fim a pedido do usuario.</summary>
        public bool Cancelled;
        public readonly List<Skip> Skipped = [];
    }

    string QuarantineDir(string path, string lote) => Path.Combine(env.VolumeRootOf(path), Env.QuarantineName, lote);

    static string NewId() => $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";

    bool VolumeAbsent(string path, uint serial) => env.Identify(env.VolumeRootOf(path))?.Volume != serial;

    /// <summary>Corpo inteiro sob a trava; falha de diario encerra o lote ali.</summary>
    OpResult Run(string lote, string action, Action<Journal.Writer, Tally> body)
    {
        var tally = new Tally();
        string? error = null;
        try
        {
            using var journal = new Journal.Writer(env, lote);
            body(journal, tally);
        }
        catch (JournalException e) { error = e.Message; }
        env.Activity.Add(new(DateTime.UtcNow, "lote", action, tally.Done, tally.Skipped.Count, tally.Bytes, lote));
        return new(lote, tally.Done, tally.Bytes, tally.Skipped, error is not null, error, tally.Cancelled);
    }

    // ---- ida ----

    public Task<OpResult> QuarantineAsync(IReadOnlyList<FileEntry> files, IProgress<int>? progress = null, CancellationToken ct = default) => Task.Run(() =>
    {
        using var opLock = OpLock.Acquire(env.LockName);
        var lote = NewId();
        return Run(lote, "quarentena", (journal, tally) =>
        {
            var plan = files.Select(f =>
            {
                var from = Path.GetFullPath(f.Path);
                return (from, Path.Combine(QuarantineDir(from, lote), Path.GetRelativePath(env.VolumeRootOf(from), from)));
            });
            MoveAll(journal, tally, lote, "quarentena", plan, progress, ct);
        });
    });

    public Task<OpResult> OrganizeAsync(string folder, IReadOnlyList<PlannedMove> plan, OrganizeRules rules, IProgress<int>? progress = null, CancellationToken ct = default, string language = "pt-BR") => Task.Run(() =>
    {
        using var opLock = OpLock.Acquire(env.LockName);
        var lote = NewId();
        return Run(lote, "organizar", (journal, tally) =>
        {
            // A guarda real e aqui, nao na tela.
            var blocked = Organizer.Blocked(env, rules, folder);
            var root = PathUtil.Normalize(folder);
            var allowed = new List<(string, string)>();
            foreach (var m in plan)
            {
                var from = Path.GetFullPath(m.From);
                var reason = blocked
                    ?? (!root.Equals(Path.GetDirectoryName(from), StringComparison.OrdinalIgnoreCase) ? "fora da pasta escolhida" : null)
                    ?? (m.Category is "" or "." or ".." || m.Category != Path.GetFileName(m.Category) ? "categoria invalida" : null);
                var into = "";
                if (reason is null)
                {
                    into = Path.Combine(root, Organizer.FolderName(root, m.Category, language));
                    reason = Organizer.Blocked(env, rules, into, mustExist: false);
                }
                if (reason is null) allowed.Add((from, Path.Combine(into, Path.GetFileName(from))));
                else tally.Skipped.Add(new(m.From, reason));
            }
            MoveAll(journal, tally, lote, "organizar", allowed, progress, ct);
        });
    });

    void MoveAll(Journal.Writer journal, Tally tally, string lote, string op, IEnumerable<(string From, string To)> plan, IProgress<int>? progress, CancellationToken ct)
    {
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seq = 0;
        foreach (var (from, wanted) in plan)
        {
            seq++;
            progress?.Report(seq);
            var info = new FileInfo(from);
            var root = env.VolumeRootOf(from);
            var id = env.Identify(from);
            string? reason =
                ct.IsCancellationRequested ? "cancelado"
                : !info.Exists || id is null ? "nao encontrado"
                : PathUtil.HasLink(from, root) ? "link"
                : from.Split('\\', '/').Contains(Env.QuarantineName, StringComparer.OrdinalIgnoreCase) ? "ja em quarentena"
                : env.Identify(root)?.Volume != id.Value.Volume ? "outro volume"
                : null;
            tally.Cancelled |= reason == "cancelado";
            var to = wanted;
            if (reason is null)
            {
                try
                {
                    var dir = Path.GetDirectoryName(wanted)!;
                    if (PathUtil.HasLink(dir, root)) reason = "link";
                    else if (!Directory.Exists(dir))
                    {
                        // Registrada antes de criar, para o desfazer remover so as que o lote criou.
                        if (op == "organizar") journal.Write(new(lote, seq, "pasta", op, "", dir, 0, 0, 0, 0));
                        Directory.CreateDirectory(dir);
                    }
                    if (reason is null && env.Identify(dir)?.Volume != id!.Value.Volume) reason = "outro volume";
                    // Nome final decidido antes de gravar a intencao.
                    if (reason is null) to = PathUtil.Unique(wanted, reserved);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { reason = Native.Reason(e); }
            }

            var entry = new Entry(lote, seq, "intencao", op, from, to, id?.Volume ?? 0, id?.Index ?? 0,
                info.Exists ? info.Length : 0, info.Exists ? info.LastWriteTimeUtc.Ticks : 0);
            if (reason is not null)
            {
                journal.Write(entry with { Tipo = "pulado", Motivo = reason });
                tally.Skipped.Add(new(from, reason));
                continue;
            }
            Step(journal, tally, entry, from, to);
        }
    }

    /// <summary>intencao -> move -> desfecho. Falha ao gravar o diario sobe e aborta o lote.</summary>
    void Step(Journal.Writer journal, Tally tally, Entry intent, string from, string to)
    {
        journal.Write(intent);
        try { Native.Move(from, to); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var reason = Native.Reason(e);
            // Volume sumiu ou nao da para saber onde o arquivo esta: fica pendente, nunca "pulado" definitivo.
            var tipo = VolumeAbsent(from, intent.VolumeSerial) ? "pendente"
                : env.Identify(to) == intent.Id ? "feito"
                : env.Identify(from) == intent.Id ? "pulado"
                : "pendente";
            journal.Write(intent with { Tipo = tipo, Motivo = reason });
            if (tipo == "feito") Count(tally, intent);
            else tally.Skipped.Add(new(from, reason));
            return;
        }
        Count(tally, intent);
        journal.Write(intent with { Tipo = "feito" });
    }

    static void Count(Tally t, Entry e)
    {
        t.Done++;
        t.Bytes += e.Tamanho;
    }

    // ---- volta (restaurar / desfazer) ----

    public Task<OpResult> UndoAsync(string lote, IProgress<int>? progress = null, CancellationToken ct = default) => Task.Run(() =>
    {
        using var opLock = OpLock.Acquire(env.LockName);
        var batch = Actionable(lote);
        var result = Run(lote, batch.Kind == BatchKind.Organize ? "desfazer" : "restaurar", (journal, tally) =>
        {
            var n = 0;
            foreach (var item in batch.Items.Where(i => i.State == ItemState.Moved).Reverse())
            {
                if (tally.Cancelled = ct.IsCancellationRequested) break;
                n++;
                progress?.Report(n);
                var m = item.Move;
                if (VolumeAbsent(m.Destino, m.VolumeSerial))
                {
                    tally.Skipped.Add(new(m.Origem, "unidade ausente"));
                    continue;
                }
                var now = env.Identify(m.Destino);
                var reason =
                    now is null ? "nao encontrado"
                    : now != m.Id ? "alterado"
                    : PathUtil.HasLink(m.Destino, env.VolumeRootOf(m.Destino)) || PathUtil.HasLink(Path.GetDirectoryName(m.Origem)!, env.VolumeRootOf(m.Origem)) ? "link"
                    : PathUtil.Exists(m.Origem) ? "conflito"
                    : null;
                if (reason is null)
                {
                    try { Directory.CreateDirectory(Path.GetDirectoryName(m.Origem)!); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { reason = Native.Reason(e); }
                }
                var back = m with { Tipo = "intencao", Op = "voltar", Motivo = null };
                if (reason is not null)
                {
                    journal.Write(back with { Tipo = "pulado", Motivo = reason });
                    tally.Skipped.Add(new(m.Origem, reason));
                }
                else Step(journal, tally, back, m.Destino, m.Origem);
            }
        });
        if (!result.Aborted) Tidy(batch);
        return result;
    });

    // ---- exclusao definitiva ----

    /// <summary>Contagem e tamanho sao os exibidos na 2a confirmacao; se mudaram, nada e apagado.</summary>
    public Task<OpResult> DeleteAsync(string lote, int confirmedCount, long confirmedBytes, IProgress<int>? progress = null, CancellationToken ct = default) => Task.Run(() =>
    {
        using var opLock = OpLock.Acquire(env.LockName);
        var batch = Actionable(lote);
        if (batch.Kind != BatchKind.Quarantine) throw new InvalidOperationException("so lotes em quarentena podem ser excluidos");
        if (batch.Count != confirmedCount || batch.Bytes != confirmedBytes) throw new InvalidOperationException("o lote mudou desde a confirmacao");
        var result = Run(lote, "excluir", (journal, tally) =>
        {
            var n = 0;
            foreach (var item in batch.Items.Where(i => i.State == ItemState.Moved))
            {
                if (tally.Cancelled = ct.IsCancellationRequested) break;
                n++;
                progress?.Report(n);
                var m = item.Move;
                if (VolumeAbsent(m.Destino, m.VolumeSerial))
                {
                    tally.Skipped.Add(new(m.Destino, "unidade ausente"));
                    continue;
                }
                var file = new FileInfo(m.Destino);
                var reason =
                    !PathUtil.IsInside(m.Destino, QuarantineDir(m.Destino, lote)) ? "fora da quarentena"
                    : PathUtil.HasLink(m.Destino, env.VolumeRootOf(m.Destino)) ? "link"
                    : !file.Exists ? "nao encontrado"
                    : env.Identify(m.Destino) != m.Id || file.Length != m.Tamanho || file.LastWriteTimeUtc.Ticks != m.Mtime ? "alterado"
                    : null;
                var intent = m with { Tipo = "intencao", Op = "excluir", Motivo = null };
                if (reason is null)
                {
                    journal.Write(intent);
                    try
                    {
                        PathUtil.ClearReadOnly(file);
                        file.Delete();
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { reason = Native.Reason(e); }
                }
                if (reason is null)
                {
                    Count(tally, intent);
                    journal.Write(intent with { Tipo = "feito" });
                }
                else
                {
                    journal.Write(intent with { Tipo = "pulado", Motivo = reason });
                    tally.Skipped.Add(new(m.Destino, reason));
                }
            }
        });
        if (!result.Aborted) Tidy(batch);
        return result;
    });

    /// <summary>Remove so pastas vazias que o proprio lote criou (categorias ou quarentena).</summary>
    void Tidy(Batch batch)
    {
        var dirs = batch.CreatedDirs.AsEnumerable();
        if (batch.Kind == BatchKind.Quarantine)
            dirs = batch.Items.Select(i => QuarantineDir(i.Move.Destino, batch.Id)).Distinct(StringComparer.OrdinalIgnoreCase)
                .SelectMany(root => Meter.Walk(root, 0, (_, s) => s, default).Select(x => x.Item).OfType<DirectoryInfo>().Select(d => d.FullName).Append(root));
        foreach (var dir in dirs.ToList().OrderByDescending(d => d.Length))
        {
            try { Directory.Delete(dir, recursive: false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    // ---- leitura e reconciliacao ----

    Batch Actionable(string lote)
    {
        var batch = Load(lote);
        if (batch.State == BatchState.Suspect) throw new InvalidOperationException("diario suspeito: lote somente leitura");
        return batch;
    }

    public Batch Load(string lote)
    {
        if (lote.Length == 0 || !lote.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) throw new ArgumentException("lote invalido", nameof(lote));
        var (entries, suspect) = Journal.Read(Journal.PathOf(env, lote));
        var items = new SortedDictionary<int, BatchItem>();
        var dirs = new List<string>();
        BatchKind? kind = null;
        var returnTried = false;
        foreach (var e in entries)
        {
            kind ??= e.Op == "organizar" ? BatchKind.Organize : e.Op == "quarentena" ? BatchKind.Quarantine : null;
            if (e.Tipo == "pasta")
            {
                dirs.Add(e.Destino);
                continue;
            }
            var outward = e.Op is "quarentena" or "organizar";
            returnTried |= e.Op == "voltar";
            items.TryGetValue(e.Seq, out var old);
            if (!outward && old is null)
            {
                suspect = true;
                continue;
            }
            var state = e.Tipo switch
            {
                "intencao" or "pendente" => ItemState.Pending,
                "feito" => outward ? ItemState.Moved : e.Op == "voltar" ? ItemState.Returned : ItemState.Deleted,
                _ => outward ? ItemState.Skipped : ItemState.Moved,
            };
            items[e.Seq] = new(old?.Move ?? e, state, state == ItemState.Pending ? e.Op : null, e.Motivo);
        }

        var list = items.Values.ToList();
        int Total(ItemState s) => list.Count(i => i.State == s);
        var moved = Total(ItemState.Moved);
        var skipped = Total(ItemState.Skipped);
        var returned = Total(ItemState.Returned);
        var deleted = Total(ItemState.Deleted);
        var batchState =
            suspect ? BatchState.Suspect
            : Total(ItemState.Pending) > 0 ? BatchState.Interrupted
            : moved == 0 ? (deleted > 0 ? BatchState.Deleted : returned > 0 ? (kind == BatchKind.Organize ? BatchState.Undone : BatchState.Restored) : BatchState.Empty)
            : kind == BatchKind.Organize ? (returnTried ? BatchState.UndonePartial : skipped > 0 ? BatchState.Partial : BatchState.Done)
            : skipped + returned + deleted > 0 || returnTried || list.Any(i => i.Reason is not null) ? BatchState.InQuarantinePartial
            : BatchState.InQuarantine;
        return new(lote, kind, batchState, list, dirs);
    }

    /// <summary>Lotes mais novos primeiro, mais as pastas de quarentena sem diario (orfas: so abrir no Explorer).</summary>
    public IReadOnlyList<Batch> List(IEnumerable<string> volumeRoots)
    {
        var result = new List<Batch>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(env.JournalDir))
            foreach (var file in Directory.GetFiles(env.JournalDir, "*.jsonl"))
            {
                var id = Path.GetFileNameWithoutExtension(file);
                known.Add(id);
                try { result.Add(Load(id)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
        foreach (var root in volumeRoots)
        {
            var quarantine = new DirectoryInfo(Path.Combine(root, Env.QuarantineName));
            if (!quarantine.Exists) continue;
            result.AddRange(quarantine.GetDirectories().Where(d => !known.Contains(d.Name))
                .Select(d => new Batch(d.Name, BatchKind.Quarantine, BatchState.Orphan, [], [], d.FullName)));
        }
        return result.OrderByDescending(b => b.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Chamar no inicio e quando uma unidade voltar. So grava o que consegue provar pela identidade;
    /// o resto continua pendente.
    /// </summary>
    public Task<IReadOnlyList<Alert>> ReconcileAsync() => Task.Run<IReadOnlyList<Alert>>(() =>
    {
        using var opLock = OpLock.Acquire(env.LockName);
        var alerts = new List<Alert>();
        foreach (var batch in List([]).Where(b => b.State == BatchState.Interrupted))
        {
            try
            {
                using var journal = new Journal.Writer(env, batch.Id);
                foreach (var item in batch.Items.Where(i => i.State == ItemState.Pending))
                {
                    var m = item.Move;
                    var op = item.PendingOp!;
                    var (from, to) = op == "voltar" ? (m.Destino, m.Origem) : op == "excluir" ? (m.Destino, "") : (m.Origem, m.Destino);
                    if (VolumeAbsent(from, m.VolumeSerial)) continue;
                    var entry = m with { Op = op, Motivo = null };
                    if (to != "" && env.Identify(to) == m.Id) journal.Write(entry with { Tipo = "feito" });
                    else if (env.Identify(from) == m.Id) journal.Write(entry with { Tipo = "pulado", Motivo = "interrompido" });
                    else if (op == "excluir" && !PathUtil.Exists(from)) journal.Write(entry with { Tipo = "feito" });
                    else
                    {
                        alerts.Add(new(batch.Id, m.Origem, "nao encontrado"));
                        if (item.Reason != "nao encontrado") journal.Write(entry with { Tipo = "pendente", Motivo = "nao encontrado" });
                    }
                }
            }
            catch (JournalException e) { alerts.Add(new(batch.Id, Journal.PathOf(env, batch.Id), e.Message)); }
        }
        return alerts;
    });
}
