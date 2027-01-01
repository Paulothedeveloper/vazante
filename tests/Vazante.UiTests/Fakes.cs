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

    static readonly string[] Versions = ["24.1.0", "9.38", "3.7.2", "128.0.6613", "2026.2", "1.4", "17.0.9", "132.0"];
    static readonly string[] Makers = ["Aurora Labs", "Brisa Ltda.", "Coral Software", "Fundação Duna", "Enseada", "Farol Audio", "Golfo Gráfica", "Projeto Horizonte"];
    static readonly long[] Sizes = [4310, 12, 386, 624, 1270, 87, 2950, 341];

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
            (huge ? new[] { 1, 1, 1, 900_000, 1, 1, 1, 1, 1 } : [38, 64, 212, 242, 31, 9, 6, 22, 57]).Select(gb => gb * (huge ? MB : GB)).ToList(), huge ? 1234 : 0, Types(huge)));

        data.Caches = _ => Task.FromResult<IReadOnlyList<CachePreview>>(Many<CachePreview>(
            [Cache("temp", 1840, 642 * MB) with { Skipped = [new(@"C:\Exemplo\AppData\Local\temp\projeto", Vazante.Core.Caches.GitRepo, 812, 96 * MB), new(@"C:\Exemplo\AppData\Local\temp\editor", Vazante.Core.Caches.InUse, 14, 3 * MB)] }, Cache("d3d", 214, 388 * MB), Cache("npm", 9120, 2 * GB), Cache("pip", 412, 731 * MB), Cache("crashdumps", 6, 118 * MB)],
            i => new CachePreview(new("x" + i, Long + i, @"C:\Exemplo\" + Long + i), [new(@"C:\Exemplo\a", 1000 * GB, When)], 1000 * GB) { Skipped = [new(@"C:\Exemplo\" + Spaced + Long, Vazante.Core.Caches.GitRepo, 1_000_000, 1000 * GB)] }).ToList());

        data.Batches = () => none ? [] :
        [
            .. Enumerable.Range(0, huge ? 400 : 3).Select(i => Batch(i, BatchKind.Quarantine, huge, i % 3 == 1 ? BatchState.InQuarantinePartial : BatchState.InQuarantine)),
            .. Enumerable.Range(0, huge ? 400 : 2).Select(i => Batch(i + 500, BatchKind.Organize, huge, BatchState.Done)),
            new Batch("20261001-101500-orfao", BatchKind.Quarantine, BatchState.Orphan, [], [], @"C:\_VAZANTE-QUARENTENA\" + (huge ? Long : "20261001-101500-orfao")),
        ];

        data.Recycled = _ => Task.FromResult<IReadOnlyList<RecycleItem>>(Many<RecycleItem>(
            [Bin("orçamento-2025.xlsx", 188_743, @"Documentos\Financeiro", 2), Bin("vídeo bruto da viagem.mp4", 3 * GB + 412 * MB, @"Vídeos\Praia", 9),
             Bin("instalador-antigo.exe", 96 * MB, "Downloads", 31), Bin("capturas de tela", 41 * MB, @"Imagens\Trabalho", 5), Bin("anotações.txt", 2_311, "Área de Trabalho", 1)],
            i => Bin(Long + i + ".dat", 999 * GB, Spaced)).ToList());

        data.Programs = () => Task.FromResult<IReadOnlyList<InstalledProgram>>(Many(
            new[] { "Editor de Video Aurora", "Compactador Brisa", "Leitor de PDF Coral", "Cliente de Email Duna", "Ferramenta de Backup Enseada", "Player de Musica Farol", "Suite Grafica Golfo", "Navegador Horizonte" }
                .Select((n, i) => new InstalledProgram(n, Versions[i], Makers[i], Sizes[i] * MB, null, i == 3 ? null : "x.exe", "k" + i)).ToArray(),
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

    /// <summary>Tipos inventados de "Outros"; somam exatamente o bloco do mapa (57 GB, ou 1 MB no gigante).</summary>
    public static IReadOnlyList<TypeTotal> Types(bool huge)
    {
        if (huge) return [new("." + Long, MB, 98_000_000, @"C:\Exemplo\" + Long)];
        (string? Extension, long MB, long Files, string Largest)[] rows =
        [
            ("", 14_540, 3_204, @"Modelos\pesos-do-modelo"), (".exe", 11_780, 1_912, @"Instaladores\estudio-de-video.exe"), (".vhdx", 9_310, 3, @"Maquinas\ambiente-de-teste.vhdx"),
            (".dll", 7_260, 21_408, @"Ferramentas\motor-grafico.dll"), (".gguf", 5_940, 4, @"Modelos\assistente-local.gguf"), (".qcow2", 4_120, 2, @"Maquinas\servidor.qcow2"),
            (".dat", 2_330, 877, @"Dados\indice.dat"), (".pak", 1_610, 96, @"Aplicativos\recursos.pak"), (".bin", 902, 340, @"Dados\firmware.bin"),
        ];
        var list = rows.Select(r => new TypeTotal(r.Extension, r.MB * MB, r.Files, @"C:\Exemplo\" + r.Largest)).ToList();
        list.Add(new(null, 57 * GB - list.Sum(t => t.Bytes), 6_518, @"C:\Exemplo\Diversos\cache.idx"));
        return list;
    }

    static CachePreview Cache(string id, int files, long bytes) =>
        new(new(id, id, @"C:\Exemplo\AppData\Local\" + id), Enumerable.Range(0, files).Select(i => new FileEntry($@"C:\Exemplo\{id}\{i}", bytes / files, When)).ToList(), bytes);

    static Batch Batch(int i, BatchKind kind, bool huge, BatchState state)
    {
        var id = $"202611{20 - i % 19:00}-1{i % 10}3500-{i:x8}";
        string[] places = [@"AppData\Local\Temp", @"AppData\Local\npm-cache", "Downloads"];
        var from = huge ? @"C:\Exemplo\" + Spaced + "\\" + Long : $@"C:\Exemplo\{places[i % places.Length]}\arquivo-{i}.tmp";
        var entry = new Entry(id, 1, "feito", "quarentena", from, @"C:\_VAZANTE-QUARENTENA\" + id, 1, 1, 12 * MB * (i + 1), 0);
        return new(id, kind, state, [new(entry, ItemState.Moved)], []);
    }

    static RecycleItem Bin(string name, long size, string folder, int days = 0) =>
        new("", "", Path.Combine(@"C:\Exemplo", folder, name), size, When.AddDays(-days).AddMinutes(-days * 47), false, new(1, 1));

    static ActivityRecord Act(string area, string action, int done, int skipped, long bytes) =>
        new(When.AddHours(-(done % 97) * 7).AddMinutes(-done % 53), area, action, done, skipped, bytes, null);

    public static IReadOnlyList<DeletedFile> Deleted(bool huge) => Enumerable.Range(0, huge ? 3000 : 7)
        .Select(i => new DeletedFile(i, huge ? Long + i + ".mov" : Lost[i].Name, huge ? Spaced : Lost[i].Folder, huge ? 4 * MB + i : Lost[i].Size, 0, When.AddDays(-i), null, [], (Recoverability)(i % 3))).ToList();

    static readonly (string Name, string Folder, long Size)[] Lost =
    [
        ("praia ao amanhecer.jpg", @"Fotos\2025\Férias", 3_914_220), ("contrato de aluguel.pdf", "Documentos", 412_877), ("aniversário.mp4", @"Vídeos\Família", 1_288_490_188),
        ("planilha de gastos.xlsx", @"Documentos\Casa", 58_302), ("capa do disco.psd", "Projetos", 96_468_992), ("recado da mãe.m4a", "Downloads", 2_204_511), ("apresentação.pptx", @"Documentos\Trabalho", 14_680_064),
    ];
}
