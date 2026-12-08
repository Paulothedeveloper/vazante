using System.IO;
using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

internal static class BatchRows
{
    public static Row Row(Batch b) => new()
    {
        Title = Date(b.Id),
        Detail = b.OrphanDir ?? CommonFolder(b.Items.Select(i => i.Move.Origem)) ?? b.Id,
        Value = b.State == BatchState.Orphan ? "" : Loc.Bytes(b.Bytes),
        Extra = b.State == BatchState.Orphan ? Loc.T("state.Orphan") : $"{Loc.T("state." + b.State)}, {Loc.T("files", Loc.Number(b.Count))}",
        Tag = b,
    };

    /// <summary>Pasta que contem todos os arquivos do lote: e o que se decide restaurar, nao o primeiro arquivo.</summary>
    internal static string? CommonFolder(IEnumerable<string> files)
    {
        string? common = null;
        foreach (var file in files)
        {
            var folder = System.IO.Path.GetDirectoryName(file) ?? file;
            common ??= folder;
            while (!PathUtil.IsInside(folder, common))
            {
                if (System.IO.Path.GetDirectoryName(common) is not { } up) return folder; // unidades diferentes
                common = up;
            }
        }
        return common;
    }

    static string Date(string id) =>
        id.Length >= 15 && DateTime.TryParseExact(id[..15], "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var utc)
            ? Loc.Date(utc) : id;

    public static bool Actionable(Batch? b) => b is { State: not (BatchState.Suspect or BatchState.Orphan), Count: > 0 };
}
