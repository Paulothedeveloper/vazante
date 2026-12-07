using System.Text.Json;

namespace Vazante.Core;

public sealed record ActivityRecord(DateTime Utc, string Area, string Action, int Done, int Skipped, long Bytes, string? BatchId);

public sealed class ActivityLog(string dataDir, bool elevated)
{
    string FilePath => Path.Combine(dataDir, "atividade.jsonl");

    /// <summary>Historico e informativo: falhar aqui nao interrompe nada (quem protege os arquivos e o diario).</summary>
    public void Add(ActivityRecord record)
    {
        if (elevated) return;
        try
        {
            Directory.CreateDirectory(dataDir);
            File.AppendAllText(FilePath, JsonSerializer.Serialize(record) + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Mais recentes primeiro.</summary>
    public IReadOnlyList<ActivityRecord> Read(int max = 500)
    {
        if (!File.Exists(FilePath)) return [];
        var last = new List<ActivityRecord>();
        foreach (var line in File.ReadLines(FilePath).TakeLast(max))
        {
            try { if (JsonSerializer.Deserialize<ActivityRecord>(line) is { Action: not null } r) last.Add(r); }
            catch (JsonException) { }
        }
        last.Reverse();
        return last;
    }
}
