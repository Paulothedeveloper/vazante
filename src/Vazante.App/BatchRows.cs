using System.IO;
using System.Windows;
using System.Windows.Controls;
using Vazante.Core;

namespace Vazante.App;

internal static class BatchRows
{
    public static Row Row(Batch b) => new()
    {
        Title = b.OrphanDir ?? CommonFolder(b.Items.Select(i => i.Move.Origem)) ?? b.Id,
        Detail = Loc.T("state." + b.State),
        Info = b.State == BatchState.Orphan ? "" : Loc.Number(b.Count),
        InfoFont = Ui.Mono,
        Extra = Date(b.Id),
        Value = b.State == BatchState.Orphan ? "" : Loc.Bytes(b.Bytes),
        SortInfo = b.State == BatchState.Orphan ? -1 : b.Count,
        SortValue = b.State == BatchState.Orphan ? -1 : b.Bytes,
        Tag = b,
    };

    public static Cols Columns => new("col.folder", detail: ("col.state", 168), info: ("col.files", 104), extra: ("col.date", 160), value: ("col.size", 112));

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
