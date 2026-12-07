using Microsoft.Win32.SafeHandles;

namespace Vazante.Core;

public sealed record RecoveredFile(DeletedFile Source, Recoverability Outcome, string? Path, string? Reason = null);

/// <param name="Folder">Pasta nova criada para esta recuperacao.</param>
/// <param name="Error">Erro de destino: a sessao continua em "Listado".</param>
public sealed record RecoverResult(string? Folder, IReadOnlyList<RecoveredFile> Files, bool Cancelled = false, string? Error = null);

/// <summary>
/// Segura a trava de operacao desde a varredura ate o Dispose. Nao tem diario, e so grava atividade se
/// a pasta de dados estiver em outro volume.
/// </summary>
public sealed class RecoverySession(Env env, Func<Stream> openSource, uint sourceSerial, IReadOnlyList<string> zones) : IDisposable
{
    public const string FolderName = "Vazante-Recuperados";

    /// <summary>Maior arquivo que o .NET consegue gravar de uma vez sem surpresa; tamanho vem do disco.</summary>
    const long MaxSize = 1L << 40;

    OpLock? opLock;
    Stream? source;
    NtfsParser? parser;

    /// <summary>Sessao sobre um volume real (instancia elevada). Somente leitura.</summary>
    public static RecoverySession ForVolume(Env env, char letter, IReadOnlyList<string> zones) =>
        new(env, () => new AlignedStream(Native.OpenVolumeReadOnly(letter)),
            env.Identify($@"{letter}:\")?.Volume ?? throw new IOException("unidade nao encontrada"), zones);

    public Task<IReadOnlyList<DeletedFile>> ScanAsync(IProgress<long>? progress = null, CancellationToken ct = default) => Task.Run(() =>
    {
        opLock ??= OpLock.Acquire(env.LockName);
        source?.Dispose();
        parser = null;
        source = openSource();
        var next = new NtfsParser(source);
        var found = next.ScanDeleted(progress, ct);
        parser = next;
        return found;
    }, ct);

    /// <summary>Motivo para recusar o destino, ou null.</summary>
    public string? Refuse(string destination)
    {
        if (!Directory.Exists(destination)) return "nao encontrado";
        var real = Native.FinalPath(destination);
        if (env.Identify(real)?.Volume is not { } serial) return "nao encontrado";
        if (serial == sourceSerial) return "mesmo volume da origem";
        if (zones.Any(z => PathUtil.IsInside(destination, z) || PathUtil.IsInside(real, z))) return "zona da tarefa";
        return null;
    }

    public Task<RecoverResult> RecoverAsync(IReadOnlyList<DeletedFile> files, string destination, IProgress<int>? progress = null, CancellationToken ct = default) => Task.Run(() =>
    {
        if (parser is null) throw new InvalidOperationException("faca a varredura antes");
        var results = new List<RecoveredFile>();
        if (!Directory.Exists(destination)) return new RecoverResult(null, results, Error: "nao encontrado");
        string? folder = null, error = null;
        var cancelled = false;
        try
        {
            // Quem escreve pode estar elevado e o destino e do usuario: cada pasta e presa aberta (nao pode ser
            // trocada) e cada pasta e arquivo tem de estar exatamente no caminho pedido, conferido pelo handle.
            var real = Path.GetFullPath(destination);
            using var pinnedDestination = Native.PinDirectory(real);
            // As regras valem para a mesma pasta, ja presa, em que se vai escrever.
            if (Refuse(real) is { } refused) return new RecoverResult(null, results, Error: refused);
            var holder = Path.Combine(real, FolderName);
            using var pinnedHolder = CreatePinned(holder);
            if (env.Identify(holder)?.Volume == sourceSerial) return new RecoverResult(null, results, Error: "link");
            var target = PathUtil.Unique(Path.Combine(holder, DateTime.Now.ToString("yyyyMMdd-HHmmss")));
            using var pinnedTarget = CreatePinned(target);
            folder = target;
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                // Erro de um arquivo nao derruba os outros; disco cheio e link plantado param tudo.
                try { results.Add(Copy(file, target, ct)); }
                catch (Exception e) when (e is IOException and not LinkException || e is UnauthorizedAccessException)
                {
                    var reason = Native.Reason(e);
                    if (reason == "disco cheio") throw;
                    results.Add(new(file, Recoverability.Lost, null, reason));
                }
                progress?.Report(results.Count);
            }
        }
        catch (OperationCanceledException) { cancelled = true; }
        catch (LinkException) { error = "link"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = Native.Reason(e); }

        if (env.Identify(Existing(env.DataDir))?.Volume != sourceSerial)
        {
            var written = results.Where(r => r.Path is not null).ToList();
            env.Activity.Add(new(DateTime.UtcNow, "recuperacao", "recuperar", written.Count, results.Count - written.Count, written.Sum(r => r.Source.Size), null));
        }
        return new RecoverResult(folder, results, cancelled, error);
    });

    static SafeFileHandle CreatePinned(string dir)
    {
        Directory.CreateDirectory(dir);
        return Native.PinDirectory(dir);
    }

    static string Existing(string path)
    {
        while (!Directory.Exists(path) && Path.GetDirectoryName(path) is { } parent) path = parent;
        return path;
    }

    /// <summary>Nome vindo do disco e dado nao confiavel.</summary>
    public static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ');
        if (clean.Length == 0) return "_";
        var stem = clean.Split('.')[0].TrimEnd().ToUpperInvariant();
        var reserved = stem is "CON" or "PRN" or "AUX" or "NUL" ||
                       (stem.Length == 4 && stem[..3] is "COM" or "LPT" && char.IsDigit(stem[3]));
        return reserved ? "_" + clean : clean;
    }

    RecoveredFile Copy(DeletedFile file, string folder, CancellationToken ct)
    {
        if (file.State == Recoverability.Lost || file.Size > MaxSize) return new(file, Recoverability.Lost, null);
        var pins = new List<SafeFileHandle>();
        try
        {
            var dir = folder;
            foreach (var part in file.Folder.Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                dir = Path.Combine(dir, SafeName(part));
                pins.Add(CreatePinned(dir));
            }
            return Write(file, PathUtil.Unique(Path.Combine(dir, SafeName(file.Name))), ct);
        }
        finally { pins.ForEach(p => p.Dispose()); }
    }

    RecoveredFile Write(DeletedFile file, string path, CancellationToken ct)
    {
        var outcome = file.State;
        var complete = false;
        using var output = Native.CreateNewVerified(path);
        try
        {
            if (file.Resident is not null) output.Write(file.Resident);
            else
            {
                var size = parser!.ClusterSize;
                var buffer = new byte[size];
                long written = 0;
                foreach (var run in file.Runs)
                    for (long i = 0; i < run.Clusters && written < file.Size; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var count = (int)Math.Min(size, file.Size - written);
                        Array.Clear(buffer);
                        if (run.Lcn >= 0 && written < file.Initialized)
                        {
                            // Reaproveitado = conteudo de outro arquivo: fica zerado.
                            // Sem saber se esta livre (null) tambem fica zerado.
                            if (parser.IsAllocated(run.Lcn + i) != false || !parser.ReadCluster(run.Lcn + i, buffer))
                            {
                                Array.Clear(buffer);
                                outcome = Recoverability.Partial;
                            }
                            var valid = file.Initialized - written;
                            if (valid < size) Array.Clear(buffer, (int)valid, size - (int)valid);
                        }
                        output.Write(buffer, 0, count);
                        written += count;
                    }
                if (written < file.Size)
                {
                    // Trechos que o registro nao descreve: completa com zeros.
                    output.SetLength(file.Size);
                    outcome = Recoverability.Partial;
                }
            }
            output.Flush();
            if (output.Length != file.Size) outcome = Recoverability.Partial;
            complete = true;
        }
        finally
        {
            if (!complete) Native.DeleteOnClose(output.SafeFileHandle);
        }
        return new(file, outcome, path);
    }

    public void Dispose()
    {
        source?.Dispose();
        opLock?.Dispose();
    }
}
