using System.Security.AccessControl;
using System.Security.Principal;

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
/// <param name="Pending">Ultimo registro da operacao sem desfecho.</param>
/// <param name="PendingOp">Operacao sem desfecho, quando <see cref="ItemState.Pending"/>.</param>
public sealed record BatchItem(Entry Move, ItemState State, string? PendingOp = null, string? Reason = null, Entry? Pending = null);

public sealed record Batch(string Id, BatchKind? Kind, BatchState State, IReadOnlyList<BatchItem> Items, IReadOnlyList<string> CreatedDirs, string? OrphanDir = null)
{
    /// <summary>Contagem e tamanho do que ainda esta no destino (o que a 2a confirmacao mostra).</summary>
    public int Count => Items.Count(i => i.State == ItemState.Moved);
    public long Bytes => Items.Where(i => i.State == ItemState.Moved).Sum(i => i.Move.Tamanho);
}

public sealed record Skip(string Path, string Reason);

/// <param name="Aborted">O diario falhou: nada mais foi movido depois disso.</param>
/// <param name="SameDiskBytes">Parte de <paramref name="Bytes"/> que ficou em quarentena no proprio disco: nao liberou espaco.</param>
public sealed record OpResult(string BatchId, int Done, long Bytes, IReadOnlyList<Skip> Skipped, bool Aborted = false, string? Error = null, bool Cancelled = false, long SameDiskBytes = 0);

public sealed record Alert(string BatchId, string Path, string Reason);

/// <summary>Quarentena, organizacao, volta, exclusao definitiva e reconciliacao, todos sobre o mesmo diario.</summary>
public sealed class Batches(Env env)
{
    sealed class Tally
    {
        public int Done;
        public long Bytes;
        public long SameDiskBytes;
        /// <summary>Parou antes do fim a pedido do usuario.</summary>
        public bool Cancelled;
        public readonly List<Skip> Skipped = [];
    }

    /// <summary>Copia entre discos ainda incompleta: nunca usa o nome final antes de estar inteira no disco.</summary>
    const string Partial = ".vzparcial";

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
        return new(lote, tally.Done, tally.Bytes, tally.Skipped, error is not null, error, tally.Cancelled, tally.SameDiskBytes);
    }

    // ---- ida ----

    /// <summary>Para onde cada disco de origem manda a quarentena; origem igual ao destino = o espaco nao volta agora.</summary>
    public IReadOnlyList<(string From, string To)> Destinations(IReadOnlyList<FileEntry> files)
    {
        var bytes = Meter.Total(files);
        return files.Select(f => env.VolumeRootOf(Path.GetFullPath(f.Path))).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(root => (root, env.OtherDisk(root, bytes) ?? root)).ToList();
    }

    /// <summary>Espaco ocupado pela quarentena (so em <paramref name="root"/>, se informado), inclusive pastas sem diario.</summary>
    public static long QuarantineBytes(IEnumerable<Batch> batches, string root = "")
    {
        bool Here(string path) => path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        return batches.Where(b => b.Kind == BatchKind.Quarantine).Sum(b => b.OrphanDir is { } dir
            ? Here(dir) ? Meter.Total(Meter.Files(dir)) : 0
            : b.Items.Where(i => i.State == ItemState.Moved && Here(i.Move.Destino)).Sum(i => i.Move.Tamanho));
    }

    /// <summary>
    /// Cria a pasta do lote no outro disco, visivel so para o usuario e o sistema (a raiz de um disco de dados costuma
    /// ser legivel por todas as contas). As duas pastas ficam presas enquanto os handles viverem: outra conta com escrita na
    /// raiz nao consegue renomear nem trocar por um link. False: nao deu, a quarentena fica no disco de origem.
    /// </summary>
    static bool PrepareOtherDisk(string root, string lote, List<IDisposable> pins)
    {
        try
        {
            var parent = Directory.CreateDirectory(Path.Combine(root, Env.QuarantineName));
            if (Meter.IsLink(parent)) return false;
            using var me = WindowsIdentity.GetCurrent();
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var who in new[] { me.User!, new(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
                acl.AddAccessRule(new(who, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            pins.Add(Native.PinDirectory(parent.FullName));
            var dir = new DirectoryInfo(Path.Combine(parent.FullName, lote));
            dir.Create(acl);
            pins.Add(Native.PinDirectory(dir.FullName));
            // Create aceita pasta que ja existia: so serve se for nossa e fechada.
            var real = dir.GetAccessControl();
            var owner = real.GetOwner(typeof(SecurityIdentifier));
            return real.AreAccessRulesProtected && (me.User!.Equals(owner) || me.Owner!.Equals(owner));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    sealed class Release(List<IDisposable> items) : IDisposable
    {
        public void Dispose() => items.ForEach(i => i.Dispose());
    }

    /// <summary>
    /// Copia o conteudo. Arquivo com permissoes proprias nasce fechado, so para o usuario, antes do primeiro byte: a pasta de
    /// destino pode ser legivel por outras contas. Devolve as permissoes a aplicar no fim (<see cref="ApplyAccess"/>), ou
    /// null se o arquivo so herda as da pasta. Se nao der, a excecao deixa o original no lugar.
    /// </summary>
    internal static FileSecurity? CopyContent(string from, string to)
    {
        const AccessControlSections access = AccessControlSections.Access;
        var source = new FileInfo(from).GetAccessControl(access);
        if (!source.AreAccessRulesProtected && source.GetAccessRules(true, false, typeof(SecurityIdentifier)).Count == 0)
        {
            File.Copy(from, to, overwrite: false);
            return null;
        }
        using var me = WindowsIdentity.GetCurrent();
        var closed = new FileSecurity();
        closed.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        closed.AddAccessRule(new(me.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        // Aberto ate o fim da copia e sem FileShare.Delete: ninguem apaga nem troca o arquivo antes do conteudo entrar.
        using var pinned = new FileInfo(to).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.ReadWrite, 1, FileOptions.None, closed);
        // Sobrescrever mantem as permissoes do arquivo que ja existe.
        File.Copy(from, to, overwrite: true);
        var own = new FileSecurity();
        own.SetSecurityDescriptorSddlForm(source.GetSecurityDescriptorSddlForm(access), access);
        return own;
    }

    static void ApplyAccess(FileSecurity? own, string to)
    {
        if (own is not null) new FileInfo(to).SetAccessControl(own);
    }

    public Task<OpResult> QuarantineAsync(IReadOnlyList<FileEntry> files, IProgress<int>? progress = null, CancellationToken ct = default) => Task.Run(() =>
    {
        using var opLock = OpLock.Acquire(env.LockName);
        var lote = NewId();
        return Run(lote, "quarentena", (journal, tally) =>
        {
            var target = Destinations(files).ToDictionary(d => d.From, d => d.To, StringComparer.OrdinalIgnoreCase);
            var pins = new List<IDisposable>();
            using var release = new Release(pins);
            foreach (var root in target.Where(t => t.Key != t.Value).Select(t => t.Value).Distinct().ToList())
                if (!PrepareOtherDisk(root, lote, pins))
                    foreach (var from in target.Where(t => t.Value == root).Select(t => t.Key).ToList()) target[from] = from;
            var plan = files.Select(f =>
            {
                var from = Path.GetFullPath(f.Path);
                var root = env.VolumeRootOf(from);
                return (from, Path.Combine(target[root], Env.QuarantineName, lote, Path.GetRelativePath(root, from)));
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
            // Na quarentena o destino pode ser outro disco (escolhido acima); organizar nunca sai da unidade.
            var toRoot = op == "quarentena" ? env.VolumeRootOf(wanted) : root;
            var toVolume = toRoot == root ? id?.Volume : env.Identify(toRoot)?.Volume;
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
                    if (PathUtil.HasLink(dir, toRoot)) reason = "link";
                    else if (!Directory.Exists(dir))
                    {
                        // Registrada antes de criar, para o desfazer remover so as que o lote criou.
                        if (op == "organizar") journal.Write(new(lote, seq, "pasta", op, "", dir, 0, 0, 0, 0));
                        Directory.CreateDirectory(dir);
                    }
                    if (reason is null && (toVolume is null || env.Identify(dir)?.Volume != toVolume)) reason = "outro volume";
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
            if (toVolume == id!.Value.Volume) Step(journal, tally, entry, from, to);
            else StepAcross(journal, tally, entry with { DestinoVolume = toVolume, DestinoId = 0 }, from, to);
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

    /// <summary>
    /// Entre discos: intencao -> copia com nome provisorio -> identidade da copia no diario -> nome final -> remove o
    /// original -> desfecho. Em qualquer falha o original prevalece e a copia e descartada.
    /// </summary>
    void StepAcross(Journal.Writer journal, Tally tally, Entry intent, string from, string to)
    {
        var back = intent.Op == "voltar";
        var source = back ? intent.DestId : intent.Id;
        var partial = to + Partial;
        // Antes da intencao: depois dela, a reconciliacao trata o nome provisorio como nosso e o apaga.
        if (PathUtil.Exists(partial))
        {
            journal.Write(intent with { Tipo = "pulado", Motivo = "conflito" });
            tally.Skipped.Add(new(from, "conflito"));
            return;
        }
        journal.Write(intent);
        string? reason = null;
        var copying = false;
        FileAttributes? attributes = null;
        try
        {
            using var hold = Native.HoldForMove(from);
            if (env.Identify(from) != source) reason = "alterado";
            else
            {
                copying = true;
                var own = CopyContent(from, partial);
                Native.FlushToDisk(partial);
                ApplyAccess(own, partial);
                var (original, copy) = (new FileInfo(from), new FileInfo(partial));
                if (original.Length != copy.Length || env.Identify(partial) is not { } id) reason = "alterado";
                else
                {
                    intent = back
                        ? intent with { VolumeSerial = id.Volume, FileId = id.Index }
                        : intent with { DestinoVolume = id.Volume, DestinoId = id.Index, Tamanho = copy.Length, Mtime = copy.LastWriteTimeUtc.Ticks };
                    journal.Write(intent);
                    Native.Move(partial, to);
                    attributes = original.Attributes;
                    PathUtil.ClearReadOnly(original);
                    Native.DeleteOnClose(hold);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { reason = Native.Reason(e); }

        var still = env.Identify(from) == source;
        // O Windows recusou a remocao (ex.: programa rodando a partir do arquivo).
        if (reason is null && still) reason = "em uso";
        if (reason is null)
        {
            Count(tally, intent);
            journal.Write(intent with { Tipo = "feito" });
            return;
        }
        // Sem o disco da copia ou sem conseguir descarta-la fica pendente, para a reconciliacao resolver.
        var tipo = copying || VolumeAbsent(from, source.Volume) ? "pendente" : "pulado";
        if (copying && still && !VolumeAbsent(to, back ? intent.VolumeSerial : intent.DestId.Volume))
        {
            try { if (attributes is { } a && (a & FileAttributes.ReadOnly) != 0) File.SetAttributes(from, a); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (DropCopy(intent, to)) tipo = "pulado";
        }
        journal.Write(intent with { Tipo = tipo, Motivo = reason });
        tally.Skipped.Add(new(from, reason));
    }

    /// <summary>
    /// Descarta a copia de um movimento entre discos que nao terminou, com o original no lugar. So apaga o nome
    /// provisorio ou a copia que o diario identifica e que ninguem alterou. False: nao conseguiu apagar.
    /// </summary>
    bool DropCopy(Entry m, string to)
    {
        var id = m.Op == "voltar" ? m.Id : m.DestId;
        foreach (var path in new[] { to + Partial, to })
        {
            var file = new FileInfo(path);
            if (!file.Exists) continue;
            var ours = path != to
                ? id.Index == 0 || env.Identify(path) == id
                : id.Index != 0 && env.Identify(path) == id && file.Length == m.Tamanho && file.LastWriteTimeUtc.Ticks == m.Mtime;
            if (!ours) continue;
            try
            {
                PathUtil.ClearReadOnly(file);
                file.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        return true;
    }

    static void Count(Tally t, Entry e)
    {
        t.Done++;
        t.Bytes += e.Tamanho;
        if (e.Op == "quarentena" && e.DestId.Volume == e.VolumeSerial) t.SameDiskBytes += e.Tamanho;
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
                // A letra da origem pode ter virado outro disco: so volta para o volume de onde saiu.
                if (VolumeAbsent(m.Destino, m.DestId.Volume) || VolumeAbsent(m.Origem, m.VolumeSerial))
                {
                    tally.Skipped.Add(new(m.Origem, "unidade ausente"));
                    continue;
                }
                var now = env.Identify(m.Destino);
                var reason =
                    now is null ? "nao encontrado"
                    : now != m.DestId ? "alterado"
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
                else if (m.DestId.Volume == m.VolumeSerial) Step(journal, tally, back, m.Destino, m.Origem);
                else StepAcross(journal, tally, back with { FileId = 0 }, m.Destino, m.Origem);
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
                if (VolumeAbsent(m.Destino, m.DestId.Volume))
                {
                    tally.Skipped.Add(new(m.Destino, "unidade ausente"));
                    continue;
                }
                var file = new FileInfo(m.Destino);
                var reason =
                    !PathUtil.IsInside(m.Destino, QuarantineDir(m.Destino, lote)) ? "fora da quarentena"
                    : PathUtil.HasLink(m.Destino, env.VolumeRootOf(m.Destino)) ? "link"
                    : !file.Exists ? "nao encontrado"
                    : env.Identify(m.Destino) != m.DestId || file.Length != m.Tamanho || file.LastWriteTimeUtc.Ticks != m.Mtime ? "alterado"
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
        var suspect = false;
        var items = new SortedDictionary<int, BatchItem>();
        var dirs = new List<string>();
        BatchKind? kind = null;
        var returnTried = false;
        foreach (var e in Journal.Stream(Journal.PathOf(env, lote), () => suspect = true))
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
            // A ida entre discos so conhece a identidade da copia nos registros seguintes: vale o mais novo.
            items[e.Seq] = new(outward ? e : old!.Move, state, state == ItemState.Pending ? e.Op : null, e.Motivo, state == ItemState.Pending ? e : null);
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
                    var m = item.Pending!;
                    var op = item.PendingOp!;
                    var (from, fromId, to, toId) = op == "voltar" ? (m.Destino, m.DestId, m.Origem, m.Id)
                        : op == "excluir" ? (m.Destino, m.DestId, "", m.DestId)
                        : (m.Origem, m.Id, m.Destino, m.DestId);
                    if (VolumeAbsent(from, fromId.Volume) || (to != "" && VolumeAbsent(to, toId.Volume))) continue;
                    var entry = m with { Op = op, Motivo = null };
                    if (fromId.Volume != toId.Volume && env.Identify(from) == fromId)
                    {
                        // Parou no meio da copia: o original esta inteiro e prevalece.
                        if (DropCopy(entry, to)) journal.Write(entry with { Tipo = "pulado", Motivo = "interrompido" });
                    }
                    else if (to != "" && env.Identify(to) == toId) journal.Write(entry with { Tipo = "feito" });
                    else if (env.Identify(from) == fromId) journal.Write(entry with { Tipo = "pulado", Motivo = "interrompido" });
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
