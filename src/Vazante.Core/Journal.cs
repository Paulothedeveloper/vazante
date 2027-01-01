using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vazante.Core;

/// <param name="Tipo">intencao | feito | pulado | pendente | pasta</param>
/// <param name="Op">quarentena | organizar | voltar | excluir</param>
public sealed record Entry(string Lote, int Seq, string Tipo, string Op, string Origem, string Destino,
    uint VolumeSerial, ulong FileId, long Tamanho, long Mtime, string? Motivo = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] uint? DestinoVolume = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ulong? DestinoId = null)
{
    /// <summary>Identidade na origem.</summary>
    [JsonIgnore]
    public FileId Id => new(VolumeSerial, FileId);

    /// <summary>Identidade no destino: a mesma da origem, salvo quando a quarentena fica em outro disco (copia).</summary>
    [JsonIgnore]
    public FileId DestId => DestinoVolume is { } v ? new(v, DestinoId ?? 0) : Id;
}

public sealed class JournalException(Exception inner) : Exception("falha ao gravar o diario: " + inner.Message, inner);

/// <summary>Um JSONL por lote, append + flush no disco antes do proximo passo.</summary>
public static class Journal
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string PathOf(Env env, string lote)
    {
        if (string.IsNullOrWhiteSpace(lote) || lote is "." or ".." || lote.Contains('\\') || lote.Contains('/') || lote.Contains(':') || lote.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidOperationException("lote invalido");
        return Path.Combine(env.JournalDir, lote + ".jsonl");
    }

    /// <summary>
    /// Rabo sem quebra de linha = escrita interrompida, descartado.
    /// Linha completa invalida = diario suspeito.
    /// </summary>
    public static (List<Entry> Entries, bool Suspect) Read(string path)
    {
        var suspect = false;
        var entries = Stream(path, () => suspect = true).ToList();
        return (entries, suspect);
    }

    /// <summary>Uma linha por vez: o diario de um lote grande passa de 1 GB e nao cabe num texto so.</summary>
    internal static IEnumerable<Entry> Stream(string path, Action suspect)
    {
        var lote = Path.GetFileNameWithoutExtension(path);
        // O lote em andamento esta aberto para escrita: ler sem exigir exclusividade, senao ele some da lista.
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        foreach (var line in CompleteLines(reader))
        {
            Entry? e = null;
            try { e = JsonSerializer.Deserialize<Entry>(line, Json); }
            catch (JsonException) { }
            if (e is { Lote: not null, Tipo: "intencao" or "feito" or "pulado" or "pendente" or "pasta", Op: "quarentena" or "organizar" or "voltar" or "excluir", Origem: not null, Destino: not null }
                && e.Lote == lote)
                yield return e;
            else
                suspect();
        }
    }

    /// <summary>So linhas terminadas em quebra; o rabo sem quebra e descartado.</summary>
    static IEnumerable<string> CompleteLines(TextReader reader)
    {
        var line = new StringBuilder();
        var buffer = new char[16384];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            var start = 0;
            for (int end; (end = Array.IndexOf(buffer, '\n', start, read - start)) >= 0; start = end + 1)
            {
                yield return line.Append(buffer, start, end - start).ToString();
                line.Clear();
            }
            line.Append(buffer, start, read - start);
        }
    }

    internal sealed class Writer : IDisposable
    {
        readonly Stream stream;

        public Writer(Env env, string lote)
        {
            // Sem diario nao ha movimento: o lote aborta antes de tocar em qualquer arquivo.
            if (env.Elevated) throw new JournalException(new UnauthorizedAccessException("instancia elevada nao grava"));
            try
            {
                Directory.CreateDirectory(env.JournalDir);
                var path = PathOf(env, lote);
                TrimTail(path);
                stream = env.OpenAppend(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new JournalException(e); }
        }

        static void TrimTail(string path)
        {
            if (!File.Exists(path)) return;
            using var f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
            var buffer = new byte[4096];
            for (var end = f.Length; end > 0;)
            {
                var size = (int)Math.Min(buffer.Length, end);
                f.Position = end - size;
                f.ReadExactly(buffer, 0, size);
                var at = buffer.AsSpan(0, size).LastIndexOf((byte)'\n');
                if (at >= 0)
                {
                    var keep = end - size + at + 1;
                    if (keep < f.Length) f.SetLength(keep);
                    return;
                }
                end -= size;
            }
            f.SetLength(0);
        }

        public void Write(Entry e)
        {
            try
            {
                byte[] line = [.. JsonSerializer.SerializeToUtf8Bytes(e, Json), (byte)'\n'];
                stream.Write(line);
                if (stream is FileStream f) f.Flush(true);
                else stream.Flush();
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { throw new JournalException(x); }
        }

        public void Dispose() => stream.Dispose();
    }
}
