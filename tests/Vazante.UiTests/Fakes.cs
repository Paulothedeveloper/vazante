using System.IO;
using Vazante.App;
using Vazante.Core;

/// <summary>Dados inventados (nada da maquina real) em tres volumes: normal, gigante e vazio.</summary>
static class Fakes
{
    const long MB = 1 << 20, GB = 1L << 30;
    static readonly DateTime When = new(2026, 11, 20, 14, 35, 0, DateTimeKind.Utc);

    static readonly string Long = "relatorio-anual-consolidado-versao-final-revisada-pelo-departamento-" + new string('x', 140);
    static readonly string Spaced = string.Join(' ', Enumerable.Repeat("Uma pasta com um nome muito comprido e cheio de palavras", 4));

    public static Data Make(string sandbox, string size)
    {
        var data = Data.Sandboxed(sandbox);
        var huge = size == "huge";
        var none = size == "empty";
        var count = huge ? 3000 : 0;
        IEnumerable<T> Many<T>(T[] normal, Func<int, T> make) => none ? [] : huge ? Enumerable.Range(0, count).Select(make) : normal;

        data.Disks = () => none ? [] : huge
            ? Enumerable.Range(0, 14).Select(i => new Disk($"{(char)('C' + i)}:\\", Spaced, "NTFS", DriveType.Fixed, 8000 * GB, 7 * GB * i)).ToList()
            : [new("C:\\", "Sistema", "NTFS", DriveType.Fixed, 953 * GB, 212 * GB), new("D:\\", "Projetos", "NTFS", DriveType.Fixed, 1863 * GB, 1320 * GB),
               new("E:\\", "Mídia", "NTFS", DriveType.Fixed, 3726 * GB, 418 * GB)];
        data.Roots = () => data.Disks().Select(d => d.Root).ToList();
        // Gigante: um bloco enorme e oito minusculos, o pior caso do mapa.
        DirNode Counted(string root)
        {
            var node = new DirNode("raiz", root, null);
            typeof(DirNode).GetProperty(nameof(DirNode.Files))!.SetValue(node, huge ? 98_765_432L : 48_213L);
            return node;
        }
        data.Scan = (root, _, _) => Task.FromResult(new ScanResult(Counted(root), [], false,
            (huge ? new[] { 1, 1, 1, 900_000, 1, 1, 1, 1, 1 } : [38, 64, 212, 242, 31, 9, 6, 22, 57]).Select(gb => gb * (huge ? MB : GB)).ToList(), huge ? 1234 : 0));

        data.Caches = _ => Task.FromResult<IReadOnlyList<CachePreview>>(Many<CachePreview>(
            [Cache("temp", 1840, 642 * MB), Cache("d3d", 214, 388 * MB), Cache("npm", 9120, 2 * GB), Cache("pip", 412, 731 * MB), Cache("crashdumps", 6, 118 * MB)],
            i => new CachePreview(new("x" + i, Long + i, @"C:\Exemplo\" + Long + i), [new(@"C:\Exemplo\a", 1000 * GB, When)], 1000 * GB)).ToList());

        data.Batches = () => none ? [] :
        [
            .. Enumerable.Range(0, huge ? 400 : 3).Select(i => Batch(i, BatchKind.Quarantine, huge, i % 3 == 1 ? BatchState.InQuarantinePartial : BatchState.InQuarantine)),
            .. Enumerable.Range(0, huge ? 400 : 2).Select(i => Batch(i + 500, BatchKind.Organize, huge, BatchState.Done)),
            new Batch("20261001-101500-orfao", BatchKind.Quarantine, BatchState.Orphan, [], [], @"C:\_VAZANTE-QUARENTENA\" + (huge ? Long : "20261001-101500-orfao")),
        ];

        data.Recycled = _ => Task.FromResult<IReadOnlyList<RecycleItem>>(Many<RecycleItem>(
            [Bin("orcamento-2025.xlsx", 184_320), Bin("video-bruto-da-viagem.mp4", 2 * GB), Bin("instalador-antigo.exe", 96 * MB), Bin("capturas", 41 * MB), Bin("anotacoes.txt", 2_048)],
            i => Bin(Long + i + ".dat", 999 * GB, Spaced)).ToList());

        data.Programs = () => Task.FromResult<IReadOnlyList<InstalledProgram>>(Many(
            new[] { "Editor de Video Aurora", "Compactador Brisa", "Leitor de PDF Coral", "Cliente de Email Duna", "Ferramenta de Backup Enseada", "Player de Musica Farol", "Suite Grafica Golfo", "Navegador Horizonte" }
                .Select((n, i) => new InstalledProgram(n, $"{i + 2}.{i}.1", "Exemplo Software", (i + 1) * 180 * MB, null, i == 3 ? null : "x.exe", "k" + i)).ToArray(),
            i => new InstalledProgram(Long + i, "12345678.90123456.7890123456.789012345", Spaced, 999 * GB, null, i % 2 == 0 ? null : "x.exe", "k" + i)).ToList());

        data.Memory = () => new(32 * GB, 11 * GB, 66);
        data.Processes = () => Many(
            new[] { "navegador", "editor", "servidor-local", "compilador", "mensageiro", "antivirus", "explorador", "indexador", "audio", "sincronizador", "terminal", "banco-de-dados" }
                .Select((n, i) => new ProcessInfo(1000 + i * 37, n, (2400 - i * 190) * MB)).ToArray(),
            i => new ProcessInfo(1_000_000 + i, Long + i, (4000 - i) * MB)).ToList();

        data.Activity = () => Many(
            [Act("lote", "quarentena", 1840, 0, 642 * MB), Act("lote", "organizar", 212, 3, 4 * GB), Act("lote", "desfazer", 12, 0, 80 * MB), Act("lixeira", "excluir", 41, 0, GB),
             Act("programas", "desinstalador: Compactador Brisa", 1, 0, 0), Act("recuperacao", "recuperar", 7, 2, 55 * MB), Act("lote", "restaurar", 6, 1, 3 * MB), Act("lote", "excluir", 900, 0, 2 * GB)],
            i => Act("programas", "desinstalador: " + Long + i, 1_000_000, 1_000_000, 999 * GB)).ToList();
        return data;
    }

    static CachePreview Cache(string id, int files, long bytes) =>
        new(new(id, id, @"C:\Exemplo\AppData\Local\" + id), Enumerable.Range(0, files).Select(i => new FileEntry($@"C:\Exemplo\{id}\{i}", bytes / files, When)).ToList(), bytes);

    static Batch Batch(int i, BatchKind kind, bool huge, BatchState state)
    {
        var id = $"202611{20 - i % 19:00}-1{i % 10}3500-{i:x8}";
        var from = huge ? @"C:\Exemplo\" + Spaced + "\\" + Long : @"C:\Exemplo\Downloads\arquivo-" + i + ".tmp";
        var entry = new Entry(id, 1, "feito", "quarentena", from, @"C:\_VAZANTE-QUARENTENA\" + id, 1, 1, 12 * MB * (i + 1), 0);
        return new(id, kind, state, [new(entry, ItemState.Moved)], []);
    }

    static RecycleItem Bin(string name, long size, string folder = @"Documentos\Trabalho") =>
        new("", "", Path.Combine(@"C:\Exemplo", folder, name), size, When, false, new(1, 1));

    static ActivityRecord Act(string area, string action, int done, int skipped, long bytes) => new(When, area, action, done, skipped, bytes, null);

    public static IReadOnlyList<DeletedFile> Deleted(bool huge) => Enumerable.Range(0, huge ? 3000 : 7)
        .Select(i => new DeletedFile(i, huge ? Long + i + ".mov" : $"foto-{i:000}.jpg", huge ? Spaced : @"Fotos\2025\Ferias", 4 * MB + i, 0, When, null, [], (Recoverability)(i % 3))).ToList();
}
