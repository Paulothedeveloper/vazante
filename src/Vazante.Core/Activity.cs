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

    /// <summary>Limpa apenas o historico informativo (nunca toca diarios nem quarentena).</summary>
    public void Clear()
    {
        if (elevated) return;
        try { if (File.Exists(FilePath)) File.Delete(FilePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Exporta os registros fornecidos para um arquivo CSV UTF-8 (com BOM para Excel).</summary>
    public static string ExportCsv(IReadOnlyList<ActivityRecord> records, string folder)
    {
        var target = PathUtil.Unique(Path.Combine(folder, $"vazante-atividade-{DateTime.Now:yyyyMMdd-HHmmss}.csv"));
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("DataUTC,Area,Acao,Itens,Pulados,Bytes,Lote");
        foreach (var r in records)
        {
            sb.Append(Csv(r.Utc.ToString("yyyy-MM-dd HH:mm:ss"))).Append(',')
              .Append(Csv(r.Area)).Append(',')
              .Append(Csv(r.Action)).Append(',')
              .Append(r.Done).Append(',')
              .Append(r.Skipped).Append(',')
              .Append(r.Bytes).Append(',')
              .AppendLine(Csv(r.BatchId ?? ""));
        }
        File.WriteAllText(target, sb.ToString(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return target;
    }

    static string Csv(string value)
    {
        // Neutraliza formula injection em planilhas (Excel/Calc) se comecar com =, +, -, @
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@') value = "'" + value;
        return value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }
}
