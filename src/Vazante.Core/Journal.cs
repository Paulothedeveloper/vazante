using System.Text.Json;

namespace Vazante.Core;

/// <param name="Tipo">intencao | feito | pulado | pendente | pasta</param>
/// <param name="Op">quarentena | organizar | voltar | excluir</param>
public sealed record Entry(string Lote, int Seq, string Tipo, string Op, string Origem, string Destino,
    uint VolumeSerial, ulong FileId, long Tamanho, long Mtime, string? Motivo = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public FileId Id => new(VolumeSerial, FileId);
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
        var entries = new List<Entry>();
        var suspect = false;
        var lote = Path.GetFileNameWithoutExtension(path);
        // O lote em andamento esta aberto para escrita: ler sem exigir exclusividade, senao ele some da lista.
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        var lines = reader.ReadToEnd().Split('\n');
        foreach (var line in lines.Take(lines.Length - 1))
        {
            Entry? e = null;
            try { e = JsonSerializer.Deserialize<Entry>(line, Json); }
            catch (JsonException) { }
            if (e is { Lote: not null, Tipo: "intencao" or "feito" or "pulado" or "pendente" or "pasta", Op: "quarentena" or "organizar" or "voltar" or "excluir", Origem: not null, Destino: not null }
                && e.Lote == lote)
                entries.Add(e);
            else
                suspect = true;
        }
        return (entries, suspect);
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
            var bytes = File.ReadAllBytes(path);
            var keep = Array.LastIndexOf(bytes, (byte)'\n') + 1;
            if (keep == bytes.Length) return;
            using var f = new FileStream(path, FileMode.Open, FileAccess.Write);
            f.SetLength(keep);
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
