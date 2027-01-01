using System.Windows.Automation;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Vazante.App;
using Vazante.Core;

static class Program
{
    static string repo = "", shots = "";
    static readonly List<string> Failures = [];
    static int passed, measured;

    [STAThread]
    static int Main(string[] args)
    {
        var app = Vazante.App.Program.CreateApplication();
        if (args is ["--icon", var target])
        {
            Icon.Write(target);
            return 0;
        }
        if (args is ["--brand", var kit])
        {
            Icon.Brand(kit);
            return 0;
        }
        repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "Vazante.sln"))) repo = Path.GetDirectoryName(repo)!;
        shots = Path.Combine(repo, "artifacts", "telas");
        // Apaga os PNGs, nao a pasta: ela pode estar aberta num terminal ou no Explorer.
        Directory.CreateDirectory(shots);
        foreach (var old in Directory.GetFiles(shots, "*.png")) File.Delete(old);

        // Travou: sai com erro em vez de ficar preso.
        new Thread(() => { Thread.Sleep(TimeSpan.FromMinutes(9)); Console.WriteLine("FALHA tempo esgotado"); Environment.Exit(1); }) { IsBackground = true }.Start();

        // Dentro do repositorio: os PNGs mostram o caminho da pasta de teste, que nao pode ter nome de usuario.
        var temp = Path.Combine(repo, "artifacts", "sandbox");
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        Directory.CreateDirectory(temp);
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, e) => { e.Handled = true; if (!e.Exception.Message.StartsWith("plantada", StringComparison.Ordinal)) Fail("excecao nao tratada", e.Exception.ToString()); };
        var code = 1;
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (args is ["--readme"]) await Readme(temp);
                else if (args is ["--compare", var outDir]) await Compare(temp, outDir);
                else if (args is ["--lote2", var l2Dir]) await Lote2(temp, l2Dir);
                else await Run(temp);
            }
            catch (Exception e) { Fail("harness", e.ToString()); }
            code = Failures.Count == 0 ? 0 : 1;
            app.Shutdown();
        });
        app.Run();

        try { Directory.Delete(temp, true); }
        catch (IOException) { }
        Console.WriteLine($"{passed} verificacoes ok, {Failures.Count} falhas; {measured} medicoes de tela, {Measure.Elements} elementos medidos");
        return code;
    }

    static void Fail(string name, string detail)
    {
        Failures.Add(name);
        Console.WriteLine($"FALHA {name}: {detail}");
    }

    static void Check(string name, bool ok, string detail = "")
    {
        if (ok) passed++;
        else Fail(name, detail);
    }

    /// <summary>
    /// --readme grava docs/screenshots: so dados inventados, caminhos neutros e sem a faixa do modo de teste
    /// (escondida na foto; o modo continua ligado).
    /// </summary>
    static async Task Readme(string temp)
    {
        Loc.Set("pt-BR");
        const long GB = 1L << 30;
        var to = Path.Combine(repo, "docs", "screenshots");
        Directory.CreateDirectory(to);
        Data Example(string name)
        {
            var data = Fakes.Make(Path.Combine(temp, name), "normal");
            data.Disks = () => [new("C:\\", "Exemplo", "NTFS", DriveType.Fixed, 953 * GB, 212 * GB), new("D:\\", "Arquivos", "NTFS", DriveType.Fixed, 1863 * GB, 1320 * GB)];
            return data;
        }
        async Task Photo(Shell shell, string name)
        {
            var strip = Texts((DependencyObject)shell.Content).Contains(Loc.T("sandbox")) ? Strip((DependencyObject)shell.Content) : null;
            Check("faixa do modo de teste escondida em " + name, strip is not null);
            strip!.Visibility = Visibility.Collapsed;
            await Resize(shell, 1280, 800);
            Measured(shell, "readme " + name);
            Measure.Png((FrameworkElement)shell.Content, Path.Combine(to, name + ".png"));
        }
        static FrameworkElement? Strip(DependencyObject node)
        {
            if (node is Panel panel)
                foreach (FrameworkElement child in panel.Children)
                    if (child is not Panel && Texts(child).FirstOrDefault() == Loc.T("sandbox")) return child;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (Strip(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
            return null;
        }

        var shell = await Open(Example("readme"));
        await Resize(shell, 1280, 800);
        await Photo(shell, "visao-geral");
        await Click(shell, "map.other");
        await Settle(shell);
        await Photo(shell, "outros-por-tipo");
        await Go(shell, "cleanup");
        await Photo(shell, "limpeza");
        shell.Close();

        var recovery = await Open(Example("readme-recuperar"), StartMode.Recovery);
        var screen = (RecoveryScreen)recovery.Current;
        screen.found = Fakes.Deleted(false);
        screen.Render();
        await Photo(recovery, "recuperacao");
        recovery.Close();
    }

    /// <summary>
    /// --compare pasta: gera capturas determinísticas na mesma unidade e dados para comparação antes/depois
    /// (1280x800 pt-BR Escuro/Claro, 1024x640 de Escuro/Claro) e testa o clique no Treemap -> Armazenamento.
    /// </summary>
    static async Task Compare(string temp, string outDir)
    {
        Directory.CreateDirectory(outDir);
        const long GB = 1L << 30;
        var data = Fakes.Make(Path.Combine(temp, "compare"), "normal");
        data.Disks = () => [new("C:\\", "Exemplo", "NTFS", DriveType.Fixed, 953 * GB, 212 * GB), new("D:\\", "Arquivos", "NTFS", DriveType.Fixed, 1863 * GB, 1320 * GB)];

        static FrameworkElement? FindStrip(DependencyObject node)
        {
            if (node is Panel panel)
                foreach (FrameworkElement child in panel.Children)
                    if (child is not Panel && Texts(child).FirstOrDefault() == Loc.T("sandbox")) return child;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (FindStrip(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
            return null;
        }

        async Task Snap(Shell shell, string lang, bool light, int w, int h, string file)
        {
            Loc.Set(lang);
            AppTheme.Apply(light);
            await Idle();
            if (FindStrip((DependencyObject)shell.Content) is { } strip) strip.Visibility = Visibility.Collapsed;
            await Resize(shell, w, h);
            Measured(shell, $"compare {file}");
            Measure.Png((FrameworkElement)shell.Content, Path.Combine(outDir, file + ".png"));
        }

        var shell = await Open(data);
        await Snap(shell, "pt-BR", false, 1280, 800, "overview-pt-1280x800-escuro");
        await Snap(shell, "pt-BR", true, 1280, 800, "overview-pt-1280x800-claro");
        await Snap(shell, "de", false, 1024, 640, "overview-de-1024x640-escuro");
        await Snap(shell, "de", true, 1024, 640, "overview-de-1024x640-claro");

        // Clique em bloco normal do Treemap -> Armazenamento (Pastas)
        Loc.Set("pt-BR");
        AppTheme.Apply(false);
        await Idle();
        if (FindStrip((DependencyObject)shell.Content) is { } s2) s2.Visibility = Visibility.Collapsed;
        await Resize(shell, 1280, 800);
        await Click(shell, "map.videos");
        await Settle(shell);
        Check("clique em Videos abre Armazenamento em Pastas", shell.Current.Id == "storage" && Find(shell, "st.tree") is RadioButton { IsChecked: true });
        Measured(shell, "compare storage-pos-clique-videos");
        Measure.Png((FrameworkElement)shell.Content, Path.Combine(outDir, "storage-pos-clique-videos.png"));

        // Clique no bloco Outros -> Armazenamento (Outros por tipo)
        await Go(shell, "overview");
        if (FindStrip((DependencyObject)shell.Content) is { } s3) s3.Visibility = Visibility.Collapsed;
        await Click(shell, "map.other");
        await Settle(shell);
        Check("clique em Outros abre Armazenamento em Outros por tipo", shell.Current.Id == "storage" && Find(shell, "st.other") is RadioButton { IsChecked: true });
        Measured(shell, "compare storage-pos-clique-outros");
        shell.Close();
        AppTheme.Apply(false);
        Loc.Set("pt-BR");
    }

    /// <summary>--lote2 pasta: captura as 8 telas restantes em 1280x800 Escuro e Claro + dialogo destrutivo no Claro.</summary>
    static async Task Lote2(string temp, string outDir)
    {
        Directory.CreateDirectory(outDir);
        const long GB = 1L << 30;
        var data = Fakes.Make(Path.Combine(temp, "lote2"), "normal");
        data.Disks = () => [new("C:\\", "Exemplo", "NTFS", DriveType.Fixed, 953 * GB, 212 * GB), new("D:\\", "Arquivos", "NTFS", DriveType.Fixed, 1863 * GB, 1320 * GB)];

        static FrameworkElement? FindStrip(DependencyObject node)
        {
            if (node is Panel panel)
                foreach (FrameworkElement child in panel.Children)
                    if (child is not Panel && Texts(child).FirstOrDefault() == Loc.T("sandbox")) return child;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (FindStrip(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
            return null;
        }

        async Task Snap(Shell shell, bool light, string name)
        {
            Loc.Set("pt-BR");
            AppTheme.Apply(light);
            await Idle();
            if (FindStrip((DependencyObject)shell.Content) is { } strip) strip.Visibility = Visibility.Collapsed;
            await Resize(shell, 1280, 800);
            Measured(shell, $"lote2 {name}-{(light ? "claro" : "escuro")}");
            Measure.Png((FrameworkElement)shell.Content, Path.Combine(outDir, $"{name}-{(light ? "claro" : "escuro")}.png"));
        }

        var shell = await Open(data);
        await Click(shell, "map.other");
        await Settle(shell);
        await Snap(shell, false, "armazenamento-outros");
        await Snap(shell, true, "armazenamento-outros");

        await Go(shell, "cleanup");
        await Snap(shell, false, "limpeza");
        await Snap(shell, true, "limpeza");

        await Go(shell, "recycle");
        await Snap(shell, false, "lixeira");
        await Snap(shell, true, "lixeira");

        await Go(shell, "organize");
        await Plan(shell, data, "normal");
        await Snap(shell, false, "organizar");
        await Snap(shell, true, "organizar");

        await Go(shell, "programs");
        await Snap(shell, false, "programas");
        await Snap(shell, true, "programas");

        await Go(shell, "performance");
        await Snap(shell, false, "desempenho");
        await Snap(shell, true, "desempenho");

        await Go(shell, "activity");
        await Snap(shell, false, "atividade");
        await Snap(shell, true, "atividade");

        // Dialogo destrutivo no Claro
        await Go(shell, "cleanup");
        AppTheme.Apply(true);
        await Idle();
        if (FindStrip((DependencyObject)shell.Content) is { } s2) s2.Visibility = Visibility.Collapsed;
        var confirm = shell.Confirm(() => Loc.T("cl.delete.title"), () => Ui.Wrap(Loc.T("cl.delete.body", "10", "50 MB")), "delete", danger: true);
        await Idle();
        Measured(shell, "lote2 dialogo-destrutivo-claro");
        Measure.Png((FrameworkElement)shell.Content, Path.Combine(outDir, "dialogo-destrutivo-claro.png"));
        await Click(shell, "keep");
        await confirm;
        shell.Close();

        // Recuperacao elevada com os 3 estados (RecGood, RecPartial, RecBad)
        var rec = await Open(Fakes.Make(Path.Combine(temp, "lote2-rec"), "normal"), StartMode.Recovery);
        var recScreen = (RecoveryScreen)rec.Current;
        recScreen.found = Fakes.Deleted(false);
        recScreen.Render();
        await Idle();
        await Snap(rec, false, "recuperacao");
        await Snap(rec, true, "recuperacao");
        rec.Close();

        AppTheme.Apply(false);
        Loc.Set("pt-BR");
    }

    static async Task Run(string temp)
    {
        Texts();
        Logs(temp);
        Font();
        SandboxGuard(temp);
        Loc.Set("pt-BR");
        await MeasurerSelfTest();
        MapAreas();
        await Layout(temp);
        await States(temp);
        await Chrome(temp);
        await Flows(temp);
        await Weight(temp);
        await FirstRun(temp);
        await Setup(temp);
        Rules(temp);
        await Motion(temp);
        await Stale(temp);
        await RedesignChecks(temp);
        await LightThemeChecks(temp);
        await FiltersAndDeepUninstallChecks(temp);
        await RecoveryV32UiChecks(temp);
        await PerformanceAndActivityV33Checks(temp);
        await VersionsAndStaleV46Checks(temp);
        await RecoveryDrivesV47Checks(temp);
        await Crashes(temp); // por ultimo: o gancho do app fica instalado
        Check("nenhuma chave de texto ausente", Loc.Missing.Count == 0, string.Join(", ", Loc.Missing));
    }

    /// <summary>Regressao funcional das novidades: capacidade, breadcrumb, ordenacao, marcar tudo e estados da recuperacao.</summary>
    static async Task RedesignChecks(string temp)
    {
        Loc.Set("pt-BR");
        var data = Fakes.Make(Path.Combine(temp, "redesign"), "normal");
        var shell = await Open(data);

        // 1. Visao geral: faixa de capacidade e barra determinada visiveis
        var ovTexts = Texts((DependencyObject)shell.Content);
        Check("visao geral mostra faixa de capacidade", ovTexts.Any(t => t.Contains("usados de") && t.Contains("livres")));
        Check("visao geral tem barra de capacidade determinada", FindProgressBar((DependencyObject)shell.Content) is { IsIndeterminate: false, Value: > 0 and < 1 });

        // 2. Armazenamento: breadcrumb clicavel volta varios niveis direto para a raiz
        var crumbRoot = Path.Combine(temp, "crumb");
        var level2 = Path.Combine(crumbRoot, "Nivel1", "Nivel2");
        Directory.CreateDirectory(level2);
        File.WriteAllText(Path.Combine(level2, "a.bin"), "conteudo");
        await Go(shell, "storage");
        var storage = (StorageScreen)shell.Current;
        storage.Show(await SystemInfo.ScanAsync(crumbRoot, 10, 4, null, CancellationToken.None));
        await Idle();
        var list = (ListBox)Find(shell, "list");
        list.SelectedIndex = 0;
        await Idle();
        await Click(shell, "st.enter");
        list = (ListBox)Find(shell, "list");
        list.SelectedIndex = 0;
        await Idle();
        await Click(shell, "st.enter");
        Check("armazenamento mostra breadcrumb de 2 niveis", Shell.Find((DependencyObject)shell.Content, "st.crumb.0") is not null
            && Shell.Find((DependencyObject)shell.Content, "st.crumb.1") is not null);
        Measured(shell, "redesign breadcrumb 2 niveis");
        await Click(shell, "st.crumb.0");
        Check("breadcrumb volta direto a raiz", Shell.Find((DependencyObject)shell.Content, "st.crumb.0") is null
            && ((ListBox)Find(shell, "list")).Items.Cast<Row>().First().Title == "Nivel1");

        // 3. Limpeza: Marcar tudo / Desmarcar + ordenacao clicavel de coluna
        await Go(shell, "cleanup");
        var caches = (ListBox)Find(shell, "list");
        var totalCaches = caches.Items.Count;
        Check("limpeza comeca com caches marcados", caches.SelectedItems.Count == totalCaches && totalCaches >= 2);
        await Click(shell, "cl.toggle");
        Check("limpeza: Desmarcar limpa selecao", caches.SelectedItems.Count == 0);
        await Click(shell, "cl.toggle");
        Check("limpeza: Marcar tudo marca todos", caches.SelectedItems.Count == totalCaches);
        var cols = (Cols)caches.Tag;
        cols.SortCommand.Execute("0");
        await Idle();
        var firstAsc = ((Row)caches.Items[0]).Title;
        cols.SortCommand.Execute("0");
        await Idle();
        var firstDesc = ((Row)caches.Items[0]).Title;
        Check("ordenacao por cabecalho alterna asc/desc", firstAsc != firstDesc && cols.TitleSortVis == Visibility.Visible, $"{firstAsc} vs {firstDesc}");

        // 4. Lixeira: Marcar tudo / Desmarcar e resumo
        await Go(shell, "recycle");
        var rb = (ListBox)Find(shell, "list");
        Check("lixeira mostra resumo de total", Texts((DependencyObject)shell.Content).Any(t => t.StartsWith("Na Lixeira:")));
        await Click(shell, "rb.toggle");
        Check("lixeira: Marcar tudo seleciona todos", rb.SelectedItems.Count == rb.Items.Count && rb.Items.Count > 0);
        await Click(shell, "rb.toggle");
        Check("lixeira: Desmarcar limpa selecao", rb.SelectedItems.Count == 0);
        shell.Close();

        // 5. Recuperacao: Marcar tudo e cores semanticas de estado
        var rec = await Open(Fakes.Make(Path.Combine(temp, "redesign-rec"), "normal"), StartMode.Recovery);
        var recScreen = (RecoveryScreen)rec.Current;
        recScreen.found = Fakes.Deleted(false);
        recScreen.Render();
        await Idle();
        var recList = (ListBox)Find(rec, "list");
        var rows = recList.Items.Cast<Row>().ToList();
        var goodBrush = rows.First(r => ((DeletedFile)r.Tag!).State == Recoverability.Good).InfoForeground;
        var partBrush = rows.First(r => ((DeletedFile)r.Tag!).State == Recoverability.Partial).InfoForeground;
        var lostBrush = rows.First(r => ((DeletedFile)r.Tag!).State == Recoverability.Lost).InfoForeground;
        Check("recuperacao diferencia cores dos 3 estados",
            !ReferenceEquals(goodBrush, partBrush) && !ReferenceEquals(partBrush, lostBrush) && !ReferenceEquals(goodBrush, lostBrush));
        await Click(rec, "rc.toggle");
        Check("recuperacao: Marcar tudo seleciona todos", recList.SelectedItems.Count == recList.Items.Count && recList.Items.Count > 0);
        await Click(rec, "rc.toggle");
        Check("recuperacao: Desmarcar limpa selecao", recList.SelectedItems.Count == 0);
        Measured(rec, "redesign recuperacao");
        rec.Close();

        static ProgressBar? FindProgressBar(DependencyObject node)
        {
            if (node is ProgressBar pb && pb.IsVisible) return pb;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (FindProgressBar(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
            return null;
        }
    }

    /// <summary>Alternancia ao vivo para Tema Claro, contraste >= 4,5:1 nas 9 areas, dialogo de perigo, recuperacao e persistencia.</summary>
    static async Task LightThemeChecks(string temp)
    {
        Loc.Set("pt-BR");
        AppTheme.Apply(false);
        var data = Fakes.Make(Path.Combine(temp, "tema-claro"), "normal");
        var shell = await Open(data);
        Check("comeca em tema escuro", !AppTheme.IsLight);

        await Click(shell, "theme");
        await Idle();
        shell.UpdateLayout();
        Check("botao alterna para tema claro e grava preferencia", AppTheme.IsLight && Settings.LoadTheme(data.Env));

        foreach (var area in Shell.Areas)
        {
            await Go(shell, area);
            Measured(shell, "tema-claro " + area);
            if (area is "overview" or "cleanup" or "storage") Shot(shell, $"{area}-claro-1280x800");
        }

        // Testa dialogo de perigo (botao vermelho SobrePerigo) no tema claro
        await Go(shell, "cleanup");
        await Click(shell, "cl.quarantine");
        var confirm = shell.Confirm(() => Loc.T("cl.delete.title"), () => Ui.Wrap(Loc.T("cl.delete.body", "10", "50 MB")), "delete", danger: true);
        await Idle();
        Measured(shell, "tema-claro dialogo-perigo");
        Shot(shell, "dialogo-claro");
        await Click(shell, "keep");
        await confirm;

        // Testa janela de Recuperacao no tema claro (3 estados semanticos)
        var rec = await Open(Fakes.Make(Path.Combine(temp, "tema-claro-rec"), "normal"), StartMode.Recovery);
        var recScreen = (RecoveryScreen)rec.Current;
        recScreen.found = Fakes.Deleted(false);
        recScreen.Render();
        await Idle();
        Measured(rec, "tema-claro recuperacao");
        Shot(rec, "recuperacao-claro");
        rec.Close();

        // Testa troca de idioma no tema claro (alemao = textos mais longos)
        await Language(shell, "de");
        await Go(shell, "overview");
        Measured(shell, "tema-claro overview de");
        await Language(shell, "pt-BR");

        // Volta ao tema escuro e confirma persistencia
        await Click(shell, "theme");
        await Idle();
        Check("botao volta para tema escuro e grava preferencia", !AppTheme.IsLight && !Settings.LoadTheme(data.Env));
        shell.Close();
    }

    /// <summary>Regressao 3.1.0: filtros em abas/listas, icones em Programas e limpeza profunda de sobras em sandbox.</summary>
    static async Task FiltersAndDeepUninstallChecks(string temp)
    {
        Loc.Set("pt-BR");
        AppTheme.Apply(false);
        var data = Fakes.Make(Path.Combine(temp, "filtros-deep"), "normal");
        var leftoverDir = Path.Combine(data.Sandbox!, "programas", "Compactador Brisa");
        Directory.CreateDirectory(leftoverDir);
        var leftoverFile = Path.Combine(leftoverDir, "sobra.dat");
        File.WriteAllText(leftoverFile, "conteudo-sobra");
        var progRoots = new DeepScanRoots([Path.Combine(data.Sandbox!, "programas")], [Path.Combine(data.Sandbox!, "atalhos")], IncludeRegistry: false);
        data.ScanLeftovers = (p, ct) => DeepUninstall.ScanAsync(p, progRoots, ct);

        var shell = await Open(data);

        // 1. Programas: icones em todas as linhas + filtros por aba e fabricante + limpeza profunda de sobras
        await Go(shell, "programs");
        var pgList = MainList(shell);
        var allRows = pgList.Items.Cast<Row>().ToList();
        Check("programas: todas as linhas exibem icone", allRows.Count == 8 && allRows.All(r => r.Icon is not null));
        // Regressao 6561081: o aviso de desinstalador vem antes do fabricante, para nao sumir cortado.
        var semDesinstalador = allRows.Where(r => r.Detail.Contains(Loc.T("pg.none"))).ToList();
        Check("programas: aviso sem desinstalador aparece primeiro", semDesinstalador.Count == 1 && semDesinstalador[0].Detail.StartsWith(Loc.T("pg.none") + ", "),
            string.Join(" | ", semDesinstalador.Select(r => r.Detail)));
        await Click(shell, "pg.f.uninst");
        Check("programas: filtro Com desinstalador remove sem desinstalador", pgList.Items.Count == 7, pgList.Items.Count.ToString());
        await Click(shell, "pg.f.large");
        Check("programas: filtro Grandes (>= 100 MB) filtra corretamente", pgList.Items.Count == 6, pgList.Items.Count.ToString());
        await Click(shell, "pg.f.all");
        var search = (TextBox)Find(shell, "search");
        search.Text = "Aurora Labs";
        await Idle();
        Check("programas: busca filtra tambem por fabricante", pgList.Items.Count == 1 && ((Row)pgList.Items[0]).Title.Contains("Aurora"));
        search.Text = "";
        await Idle();
        Measured(shell, "3.1.0 programas com icones e filtros");
        Shot(shell, "v310-programas-icones-filtros");

        // Seleciona Compactador Brisa -> Limpar sobras... -> modal marcavel (foco Manter) -> confirma -> vai para quarentena
        pgList.SelectedItem = pgList.Items.Cast<Row>().Single(r => r.Title == "Compactador Brisa");
        await Idle();
        var deepBtn = Find(shell, "pg.deep");
        Check("programas: botao Limpar sobras visivel ao selecionar", deepBtn is Button { IsEnabled: true });
        var deepTask = ((ProgramsScreen)shell.Current).DeepScanAndClean((InstalledProgram)((Row)pgList.SelectedItem).Tag!);
        await Until(() => shell.DialogOpen, "modal de sobras");
        Check("limpeza profunda: foco inicial em Manter", Keyboard.FocusedElement is Button b && AutomationProperties.GetAutomationId(b) == "keep");
        Measured(shell, "3.1.0 modal sobras desinstalacao profunda");
        Shot(shell, "v310-modal-sobras-profunda");
        await Click(shell, "go");
        await deepTask;
        await Settle(shell);
        Check("limpeza profunda: remove sobra para quarentena", !File.Exists(leftoverFile) && Directory.Exists(Path.Combine(data.Sandbox!, Env.QuarantineName)));

        // 2. Atividade: filtro por area
        await Go(shell, "activity");
        var acList = MainList(shell);
        var acTotal = acList.Items.Count;
        await Click(shell, "ac.f.programas");
        Check("atividade: filtro por area Programas reduz lista", acList.Items.Count > 0 && acList.Items.Count < acTotal, $"{acList.Items.Count}/{acTotal}");
        await Click(shell, "ac.f.all");
        Measured(shell, "3.1.0 atividade com filtros");
        Shot(shell, "v310-atividade-filtros");

        // 3. Limpeza / Lixeira / Desempenho: busca instantanea nas listas
        await Go(shell, "cleanup");
        var clSearch = (TextBox)Find(shell, "search");
        clSearch.Text = "npm";
        await Idle();
        Check("limpeza: filtro de texto filtra caches", MainList(shell).Items.Count == 1);
        clSearch.Text = "";
        await Idle();

        await Go(shell, "performance");
        var pfSearch = (TextBox)Find(shell, "search");
        pfSearch.Text = "1000";
        await Idle();
        Check("desempenho: busca filtra por PID", MainList(shell).Items.Count == 1);
        pfSearch.Text = "";
        await Idle();
        shell.Close();

        // 4. Recuperacao: filtros por estado (recuperavel / parcial / irrecuperavel)
        var rec = await Open(Fakes.Make(Path.Combine(temp, "filtros-rec"), "normal"), StartMode.Recovery);
        var recScreen = (RecoveryScreen)rec.Current;
        recScreen.found = Fakes.Deleted(false);
        recScreen.Render();
        await Idle();
        var rcList = MainList(rec);
        var rcAll = rcList.Items.Count;
        await Click(rec, "rc.f.good");
        var rcGood = rcList.Items.Count;
        await Click(rec, "rc.f.lost");
        var rcLost = rcList.Items.Count;
        await Click(rec, "rc.f.all");
        Check("recuperacao: filtros por estado funcionam", rcGood > 0 && rcLost > 0 && rcGood < rcAll && rcList.Items.Count == rcAll, $"{rcGood}/{rcLost}/{rcAll}");
        Measured(rec, "3.1.0 recuperacao com filtros de estado");
        Shot(rec, "v310-recuperacao-filtros");
        rec.Close();
    }

    /// <summary>Regressao 3.2.0: TRIM, copias de sombra, carving, filtro por categoria, previa em memoria e backup de registro na quarentena.</summary>
    static async Task RecoveryV32UiChecks(string temp)
    {
        Loc.Set("pt-BR");
        AppTheme.Apply(false);

        // 1. Recuperacao: categorias, TRIM, assinatura, copia de sombra, coluna Alterado e previa segura em memoria
        var recData = Fakes.Make(Path.Combine(temp, "v320-rec"), "normal");
        var rec = await Open(recData, StartMode.Recovery);
        var recScreen = (RecoveryScreen)rec.Current;
        var now = new DateTime(2026, 12, 8, 15, 30, 0, DateTimeKind.Utc);
        recScreen.found =
        [
            new(1, "relatorio-trim.pdf", @"Documentos\2026", 120_000, 120_000, now, null, [], Recoverability.Good, TrimZeroed: true, SourceKind: RecoverySource.Ntfs),
            new(2, "instalador-app.exe", @"_assinaturas\Programas", 14_500_000, 14_500_000, null, null, [], Recoverability.Good, SourceKind: RecoverySource.Carved),
            new(3, "contrato-vss.txt", @"_copia-de-sombra\HarddiskVolumeShadowCopy1\Docs", 48, 48, now, "Conteudo recuperado com seguranca na memoria."u8.ToArray(), [], Recoverability.Good, SourceKind: RecoverySource.ShadowCopy),
            new(4, "foto-ferias.cr3", @"_formatado-ntfs\DCIM\100CANON", 32_800_000, 32_800_000, now, null, [], Recoverability.Good, SourceKind: RecoverySource.Formatted),
            new(5, "video-drone.mp4", @"Fotos\2026", 3_800_000, 3_800_000, now, null, [], Recoverability.Partial, SourceKind: RecoverySource.Ntfs),
        ];
        recScreen.Render();
        await Idle();

        var rcList = MainList(rec);
        var rows = rcList.Items.Cast<Row>().ToList();
        Check("3.2.0 recuperacao: mostra TRIM zerado", rows.Any(r => r.Info == Loc.T("rc.trimzero")));
        Check("3.2.0 recuperacao: mostra assinatura e copia de sombra", rows.Any(r => r.Info == Loc.T("rc.carved")) && rows.Any(r => r.Info == Loc.T("rc.shadow")));
        Check("3.5.0 recuperacao: mostra reconstruido e menu Modos de varredura com Midia formatada / RAW",
            rows.Any(r => r.Info == Loc.T("rc.rebuilt"))
            && Find(rec, "rc.modes") is Button { IsEnabled: true, ContextMenu: { } modesMenu }
            && modesMenu.Items.OfType<MenuItem>().Any(m => (m.Header?.ToString() ?? "") == Loc.T("rc.formatted")));
        Check("3.2.0 recuperacao: mostra data modificado", rows.Any(r => r.Extra.Length > 0));
        Measured(rec, "3.2.0 recuperacao completa");
        Shot(rec, "v320-recuperacao-completa");

        // Filtra categoria Programas pelo menu Tipo
        var typeBtn = (Button)Find(rec, "rc.type");
        typeBtn.ContextMenu!.Items.Cast<MenuItem>().Single(m => (string)m.Tag == "programs").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Idle();
        Check("3.2.0 recuperacao: filtro por categoria Programas acha .exe", rcList.Items.Count == 1 && ((Row)rcList.Items[0]).Title == "instalador-app.exe");
        typeBtn.ContextMenu!.Items.Cast<MenuItem>().Single(m => (string)m.Tag == "").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Idle();

        // Seleciona texto residente -> Previa abre modal seguro em memoria
        rcList.SelectedItem = rcList.Items.Cast<Row>().Single(r => r.Title == "contrato-vss.txt");
        await Idle();
        Check("3.2.0 recuperacao: botao Previa ativo para texto recuperavel", Find(rec, "rc.preview") is Button { IsEnabled: true });
        var prevTask = recScreen.ShowPreview();
        await Until(() => rec.DialogOpen, "modal de previa");
        Measured(rec, "3.2.0 modal previa em memoria");
        Shot(rec, "v320-recuperacao-previa");
        await Click(rec, "keep");
        await prevTask;

        // 4.3.0 / 4.5.0: Recuperacao forense limpa (Unidade, Modos de varredura, Pasta, Origem, Validar integridade e Icones)
        Check("4.5.0 recuperacao: barra enxuta com Unidade, Modos, Pasta, Origem, Validar integridade e Icones",
            Find(rec, "rc.drive") is Button { IsEnabled: true }
            && Find(rec, "rc.modes") is Button { IsEnabled: true, ContextMenu: { } rm } && rm.Items.Count == 4
            && Find(rec, "rc.folder") is Button { IsEnabled: true }
            && Find(rec, "rc.source") is Button { IsEnabled: true }
            && Find(rec, "rc.verify") is Button { IsEnabled: true }
            && Find(rec, "rc.view") is Button { IsEnabled: true });
        await Click(rec, "rc.verify");
        await Until(() => rec.Current.Notice is not null, "verificar integridade");
        Check("4.3.0 recuperacao: validar integridade marca texto residente como Verificado",
            MainList(rec).Items.Cast<Row>().Any(r => r.Title == "contrato-vss.txt" && r.Info == Loc.T("rc.int.verified")));
        var rcCtx = recScreen.BuildContextMenu(MainList(rec).Items.Cast<Row>().First());
        var rcCtxHeaders = rcCtx?.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? "").ToList() ?? [];
        Check("4.3.0 recuperacao: menu de contexto forense completo",
            rcCtxHeaders.Contains(Loc.T("rc.preview")) && rcCtxHeaders.Contains(Loc.T("rc.recover.flat")) && rcCtxHeaders.Contains(Loc.T("rc.copy.path")),
            string.Join(" | ", rcCtxHeaders));
        recScreen.SetIconSize(IconViewSize.Large);
        await Idle();
        Measured(rec, "v430 recuperacao galeria");
        Shot(rec, "v430-recuperacao-galeria");
        recScreen.SetIconSize(IconViewSize.Compact);
        await Idle();

        // 5.2.0: Aba Reparar corrompidos (sem botoes duplicados no estado vazio + lista + menu de contexto)
        recScreen.SetRepairMode(true);
        await Idle();
        Check("5.2.0 reparar estado vazio: sem botoes duplicados na barra superior",
            Shell.Find((DependencyObject)rec.Content, "rc.rep.folder") is null
            && Find(rec, "rc.rep.folder.cta") is Button { IsEnabled: true }
            && Find(rec, "rc.rep.pick.cta") is Button { IsEnabled: true });
        Measured(rec, "v520 reparar vazio");

        var repDir = Path.Combine(temp, "v520-rep-ui");
        Directory.CreateDirectory(repDir);
        File.WriteAllBytes(Path.Combine(repDir, "foto_quebrada.jpg"), [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x4A, 0x46, 0xFF, 0xDA, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA]);
        await recScreen.OpenFolderInRepairAsync(repDir);
        await Settle(rec);
        var repRows = MainList(rec).Items.Cast<Row>().ToList();
        Check("5.2.0 reparar pasta: lista arquivo corrompido detectado e barra completa",
            repRows.Count == 1 && repRows[0].Title == "foto_quebrada.jpg"
            && Find(rec, "rc.rep.folder") is Button { IsEnabled: true });
        var repCtx = recScreen.BuildRepairContextMenu(repRows[0]);
        var repCtxHeaders = repCtx.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? "").ToList();
        Check("5.2.0 reparar menu de contexto: exibe acao Reparar 1 e Abrir pasta",
            repCtxHeaders.Contains(Loc.T("rc.rep.run", Loc.Number(1))) && repCtxHeaders.Contains(Loc.T("rc.rep.openfolder")),
            string.Join(" | ", repCtxHeaders));
        Measured(rec, "v520 reparar lista");
        rec.Close();

        // 2. Quarentena: exibe backup de registro de desinstalacao profunda
        var clData = Fakes.Make(Path.Combine(temp, "v320-cl"), "normal");
        var regRec = RegBackup.SaveSnapshot(clData.Env, "Aurora Studio", null, [
            new RegKeyBackup(@"HKEY_CURRENT_USER\Software\AuroraStudio", [new RegValueBackup("Opt", Microsoft.Win32.RegistryValueKind.String, "1", null, null, null)]),
        ]);
        clData.RegBackups = () => [regRec];
        var shell = await Open(clData);
        await Go(shell, "cleanup");
        await Click(shell, "cl.quarantine");
        var qRows = MainList(shell).Items.Cast<Row>().ToList();
        Check("3.2.0 quarentena: lista backup de registro da limpeza profunda", qRows.Any(r => r.Title == Loc.T("cl.reg.title", "Aurora Studio")));
        Measured(shell, "3.2.0 quarentena com backup de registro");
        Shot(shell, "v320-quarentena-registro");
        shell.Close();
    }

    /// <summary>Regressao 3.3.0: Desempenho acionavel (abas, icones, detalhes, seguranca) e Atividade auditavel (resumo, detalhes de lote, aba Desempenho, limpar).</summary>
    static async Task PerformanceAndActivityV33Checks(string temp)
    {
        Loc.Set("pt-BR");
        AppTheme.Apply(false);

        var data = Fakes.Make(Path.Combine(temp, "v330-pf-ac"), "normal");
        var now = new DateTime(2026, 12, 9, 14, 0, 0, DateTimeKind.Utc);
        data.Processes = () =>
        [
            new(2040, "chrome", 840L << 20, "Google Chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google LLC", 48, 132.4, now, "Vazante - GitHub", false, false, "Normal", false),
            new(4120, "Code", 520L << 20, "Visual Studio Code", @"C:\Program Files\Microsoft VS Code\Code.exe", "Microsoft Corporation", 36, 84.1, now, "Vazante.sln", false, false, "Normal", false),
            new(1800, "spotify", 185L << 20, "Spotify", @"C:\Users\App\Spotify\Spotify.exe", "Spotify AB", 24, 19.5, now, "Spotify", false, false, "Normal", false),
            new(512, "dwm", 95L << 20, "Desktop Window Manager", @"C:\Windows\System32\dwm.exe", "Microsoft Corporation", 18, 420.0, now, null, true, false, "High", true),
            new(4, "System", 24L << 20, "NT Kernel & System", null, "Microsoft Corporation", 210, 910.2, now, null, true, false, "Normal", true),
            new(Environment.ProcessId, "Vazante", 64L << 20, "Vazante", null, "Vazante", 14, 3.2, now, "Vazante", false, true, "Normal", false),
        ];

        var cleared = false;
        var activities = new List<ActivityRecord>
        {
            new(now, "desempenho", "encerrar processo: chrome", 1, 0, 840L << 20, null),
            new(now.AddMinutes(-5), "desempenho", "liberar ram: Code", 1, 0, 140L << 20, null),
            new(now.AddMinutes(-10), "lote", "quarentena", 12, 0, 42L << 20, "lote-teste-1"),
            new(now.AddMinutes(-20), "programas", "limpeza profunda: Compactador Brisa", 4, 0, 12L << 20, null),
        };
        data.Activity = () => cleared ? [] : activities;
        data.ClearActivity = () => cleared = true;

        var shell = await Open(data);

        // 1. Desempenho: abas, icones, detalhes e guarda de sandbox
        await Go(shell, "performance");
        var pfList = MainList(shell);
        var allProcs = pfList.Items.Cast<Row>().ToList();
        Check("3.3.0 desempenho: todos os processos exibem icone", allProcs.Count == 6 && allProcs.All(r => r.Icon is not null));
        Measured(shell, "3.3.0 desempenho completo");
        Shot(shell, "v330-desempenho");

        await Click(shell, "pf.f.apps");
        Check("3.3.0 desempenho: aba Aplicativos filtra fora sistema", pfList.Items.Count == 4, pfList.Items.Count.ToString());
        await Click(shell, "pf.f.heavy");
        Check("3.3.0 desempenho: aba Pesados (>= 100 MB) filtra corretamente", pfList.Items.Count == 3, pfList.Items.Count.ToString());
        await Click(shell, "pf.f.system");
        Check("3.3.0 desempenho: aba Sistema mostra apenas sistema", pfList.Items.Count == 2, pfList.Items.Count.ToString());
        await Click(shell, "pf.f.all");

        pfList.SelectedIndex = 0;
        await Idle();
        Check("3.3.0 desempenho: Detalhes ativo ao selecionar e Encerrar bloqueado em sandbox",
            Find(shell, "pf.details") is Button { IsEnabled: true }
            && Shell.Find((DependencyObject)shell.Content, "pf.kill") is null);
        var pfDet = ((PerformanceScreen)shell.Current).ShowDetails();
        await Until(() => shell.DialogOpen, "modal detalhes processo");
        Measured(shell, "3.3.0 modal detalhes processo");
        Shot(shell, "v330-desempenho-detalhes");
        await Click(shell, "keep");
        await pfDet;

        // 2. Atividade: resumo de impacto, aba Desempenho, detalhes e limpar historico
        await Go(shell, "activity");
        var acList = MainList(shell);
        Check("3.3.0 atividade: exibe resumo de impacto", Texts((DependencyObject)shell.Content).Any(t => t.Contains("ações")));
        Measured(shell, "3.3.0 atividade completa");
        Shot(shell, "v330-atividade");

        await Click(shell, "ac.f.desempenho");
        Check("3.3.0 atividade: aba Desempenho filtra acoes de processo", acList.Items.Count == 2, acList.Items.Count.ToString());
        await Click(shell, "ac.f.all");

        acList.SelectedIndex = 0;
        await Idle();
        Check("3.3.0 atividade: Detalhes e Abrir area visiveis ao selecionar",
            Find(shell, "ac.details") is Button { IsEnabled: true } && Find(shell, "ac.goto") is Button { IsEnabled: true });
        var acDet = ((ActivityScreen)shell.Current).ShowDetails();
        await Until(() => shell.DialogOpen, "modal detalhes atividade");
        Measured(shell, "3.3.0 modal detalhes atividade");
        Shot(shell, "v330-atividade-detalhes");
        await Click(shell, "keep");
        await acDet;

        // Limpar historico pede confirmacao (foco em Manter) e limpa ao confirmar
        await Click(shell, "ac.clear");
        await Until(() => shell.DialogOpen, "confirmacao limpar historico");
        Check("3.3.0 atividade: limpar historico foca em Manter", Keyboard.FocusedElement is Button b && AutomationProperties.GetAutomationId(b) == "keep");
        await Click(shell, "go");
        await Settle(shell);
        Check("3.3.0 atividade: limpar esvazia historico", cleared && MainListOrNull(shell) is null);

        // 3. Armazenamento -> Pastas e Maiores arquivos: icone de pasta, selo de extensao, veredito de importancia, filtro, modal "Posso apagar?" e Quarentena reversivel
        var subDir = Path.Combine(data.Sandbox!, "Projetos");
        Directory.CreateDirectory(subDir);
        File.WriteAllText(Path.Combine(subDir, "notas.txt"), "abc");
        var bigFile = Path.Combine(data.Sandbox!, "video-gigante.mp4");
        File.WriteAllText(bigFile, new string('X', 2048));
        var dumpFile = Path.Combine(data.Sandbox!, "erro-antigo.dmp");
        File.WriteAllText(dumpFile, new string('D', 1536));
        await Go(shell, "storage");
        await ((StorageScreen)shell.Current).Scan(data.Sandbox!);
        await Settle(shell);
        var treeList = MainList(shell);
        var folderRow = treeList.Items.Cast<Row>().Single(r => r.Title == "Projetos");
        Check("3.6.1 armazenamento: pasta exibe icone vetorial de pasta",
            folderRow.Icon is not null && folderRow.IconWidth == FileIcons.BadgeWidth);
        Check("3.7.0 armazenamento: Pastas lista arquivos soltos da pasta com selo de extensao",
            treeList.Items.Cast<Row>().Any(r => r.Title == "video-gigante.mp4" && r.Icon is not null));
        Check("3.7.0 armazenamento: barra Explorer presente (Voltar, Avancar, Subir, Editar, Copiar)",
            Find(shell, "st.copy") is Button { IsEnabled: true }
            && Find(shell, "st.editpath") is Button { IsEnabled: true });

        // Trocar tamanho do icone para Grande (grade Explorer) e medir layout/contraste
        var storageScreen = (StorageScreen)shell.Current;
        storageScreen.SetIconSize(IconViewSize.Large);
        await Idle();
        Measured(shell, "v370 armazenamento grande");
        Measure.Png((FrameworkElement)shell.Content, Path.Combine(shots, "v370-armazenamento-grande.png"));
        storageScreen.SetIconSize(IconViewSize.Compact);
        await Idle();
        Measure.Png((FrameworkElement)shell.Content, Path.Combine(shots, "v361-armazenamento-pastas.png"));

        // Navegar para dentro de Projetos e testar Voltar / Avancar
        MainList(shell).SelectedItem = MainList(shell).Items.Cast<Row>().Single(r => r.Title == "Projetos");
        await Idle();
        await Click(shell, "st.enter");
        await Idle();
        Check("3.7.0 armazenamento: Voltar habilitado apos entrar em pasta", Find(shell, "st.back") is Button { IsEnabled: true });
        await Click(shell, "st.back");
        await Idle();
        Check("3.7.0 armazenamento: Avancar habilitado apos Voltar", Find(shell, "st.forward") is Button { IsEnabled: true });
        await Click(shell, "st.forward");
        await Idle();
        await Click(shell, "st.up");
        await Idle();

        await Click(shell, "st.largest");
        await Idle();
        var stList = MainList(shell);
        var videoRow = stList.Items.Cast<Row>().Single(r => r.Title == "video-gigante.mp4");
        var dumpRow = stList.Items.Cast<Row>().Single(r => r.Title == "erro-antigo.dmp");
        Check("3.6.1 armazenamento: arquivos exibem selo vetorial com extensao",
            videoRow.Icon is not null && videoRow.IconWidth == FileIcons.BadgeWidth
            && dumpRow.Icon is not null && dumpRow.IconWidth == FileIcons.BadgeWidth);
        Check("3.6.0 armazenamento: classifica .dmp como Seguro limpar e .mp4 como Revisar",
            dumpRow.Info == Loc.T("st.imp.SafeToClean") && videoRow.Info == Loc.T("st.imp.ReviewPersonal"),
            $"dmp={dumpRow.Info}, mp4={videoRow.Info}");
        var totalLargest = stList.Items.Count;
        storageScreen.SetSafetyFilter(FileImportance.SafeToClean);
        await Idle();
        var safeOnlyCount = stList.Items.Count;
        Check("3.6.0 armazenamento: filtro Seguro limpar isola arquivos seguros", safeOnlyCount >= 1 && safeOnlyCount < totalLargest && stList.Items.Cast<Row>().Any(r => r.Title == "erro-antigo.dmp"), $"{safeOnlyCount}/{totalLargest}");
        storageScreen.SetSafetyFilter(null);
        await Idle();

        stList.SelectedItem = dumpRow;
        await Idle();
        Measure.Png((FrameworkElement)shell.Content, Path.Combine(shots, "v360-armazenamento-importancia.png"));
        Check("3.6.0 armazenamento: botao Posso apagar? habilitado", Find(shell, "st.details") is Button { IsEnabled: true });
        await Click(shell, "st.details");
        await Until(() => shell.DialogOpen, "modal posso apagar");
        var detTexts = string.Join(" | ", Texts((DependencyObject)shell.Content));
        Check("3.6.0 armazenamento: modal Posso apagar? exibe veredito, bytes e copiar caminho",
            detTexts.Contains(Loc.T("st.verdict.SafeToClean")) && Find(shell, "st.det.copy") is Button { IsEnabled: true }, detTexts);
        Measure.Png((FrameworkElement)shell.Content, Path.Combine(shots, "v360-armazenamento-posso-apagar.png"));
        await Click(shell, "keep");
        await Until(() => !shell.DialogOpen, "fechar modal posso apagar");

        // Programas (Desinstalador): barra de caminho, detalhes e modo Icones Grandes
        data.Programs = () => Task.FromResult<IReadOnlyList<InstalledProgram>>(
        [
            new("Editor Grafico Pro", "2027.1", "Fabricante Exemplo", 5L << 30, @"C:\Program Files\Editor Grafico Pro", @"C:\Program Files\Editor Grafico Pro\uninstall.exe", @"HKLM\Software\Uninstall\Editor"),
            new("Ferramenta Leve", "1.4", "Outra Empresa", 42L << 20, @"C:\Program Files\Ferramenta Leve", null, @"HKCU\Software\Uninstall\Leve"),
        ]);
        await Go(shell, "programs");
        await Settle(shell);
        var pgScreen = (ProgramsScreen)shell.Current;
        var pgList = MainList(shell);
        pgList.SelectedIndex = 0;
        await Idle();
        Check("3.7.0 programas: barra de caminho com Copiar caminho e Detalhes habilitados",
            Find(shell, "pg.copy") is Button { IsEnabled: true } && Find(shell, "pg.details") is Button { IsEnabled: true });
        await Click(shell, "pg.details");
        await Until(() => shell.DialogOpen, "detalhes de programa");
        Check("3.7.0 programas: modal Detalhes mostra copiar caminho", Find(shell, "pg.det.copy") is Button { IsEnabled: true });
        await Click(shell, "keep");
        await Until(() => !shell.DialogOpen, "fechar detalhes programa");
        pgScreen.SetIconSize(IconViewSize.Large);
        await Idle();
        Measured(shell, "v370 programas grande");
        Measure.Png((FrameworkElement)shell.Content, Path.Combine(shots, "v370-programas-grande.png"));
        pgScreen.SetIconSize(IconViewSize.Compact);
        await Idle();

        // Versao na barra lateral + verificacao de atualizacao (Atualizado e Nova versao disponivel, 100% offline)
        Check("3.8.0 barra lateral exibe versao e botao Atualizar",
            Find(shell, "app.version") is TextBlock tb && tb.Text.StartsWith("v" + SetupWindow.Version, StringComparison.Ordinal)
            && Find(shell, "app.update") is Button { IsEnabled: true });
        await Click(shell, "app.update");
        await Until(() => shell.DialogOpen, "modal atualizado");
        Check("3.8.0 atualizacao: informa versao mais recente", string.Join(" | ", Texts((DependencyObject)shell.Content)).Contains(SetupWindow.Version));
        await Click(shell, "keep");
        await Until(() => !shell.DialogOpen, "fechar modal atualizado");

        data.CheckUpdate = (v, _) => Task.FromResult(new UpdateCheckResult(UpdateStatus.Available, v,
            new ReleaseInfo("9.9.9", AppUpdater.ReleasesPageUrl, null, null, "Novidades da versao de teste.")));
        await Click(shell, "app.update");
        await Until(() => shell.DialogOpen, "modal nova versao");
        var updTexts = string.Join(" | ", Texts((DependencyObject)shell.Content));
        Check("3.8.0 atualizacao: modal mostra nova versao disponivel e notas", updTexts.Contains("9.9.9") && updTexts.Contains("Novidades da versao de teste."), updTexts);
        Measured(shell, "v380 modal atualizacao");
        Measure.Png((FrameworkElement)shell.Content, Path.Combine(shots, "v380-atualizacao.png"));
        await Click(shell, "keep");
        await Until(() => !shell.DialogOpen, "fechar modal nova versao");

        // 3.9.0 / 4.3.0: Configuracoes no topo (fora da navegacao) + 5 temas oficiais (WCAG AA + layout) + preferencias
        Check("4.3.0 configuracoes fora da barra de navegacao (botao no topo)",
            Shell.Find((DependencyObject)shell.Content, "nav.settings") is null
            && Find(shell, "app.settings") is Button { IsEnabled: true });
        await Click(shell, "app.settings");
        await Settle(shell);
        Check("4.3.0 clique no botao de configuracoes no topo abre Configuracoes", shell.Current.Id == "settings");
        Measured(shell, "v390 configuracoes escuro");
        Measure.Png((FrameworkElement)shell.Content, Path.Combine(shots, "v390-configuracoes.png"));
        foreach (var themeId in new[] { AppThemeId.Ocean, AppThemeId.Paper, AppThemeId.Slate, AppThemeId.Light, AppThemeId.Dark })
        {
            await Click(shell, "set.theme." + themeId);
            await Idle();
            Check($"3.9.0 tema {themeId} aplicado e salvo", AppTheme.Current == themeId && Settings.LoadThemeId(data.Env) == themeId);
            Measured(shell, "v390 tema " + themeId);
        }
        await Click(shell, "set.size.Medium");
        await Idle();
        Check("3.9.0 preferencias: tamanho padrao salvo", Settings.LoadPrefs(data.Env).DefaultIconSize == IconViewSize.Medium);
        await Click(shell, "set.size.Compact");
        await Idle();

        // 5.3.0: Log temporario de diagnostico (Ver diagnostico + Limpar log) em Configuracoes
        data.Env.Diag.Write("warn", "reparo", "evento de teste para modal de diagnostico");
        await Go(shell, "overview");
        await Click(shell, "app.settings");
        await Settle(shell);
        Check("5.3.0 configuracoes: exibe botoes Ver diagnostico e Limpar log ativos",
            Find(shell, "set.diag.view") is Button { IsEnabled: true }
            && Find(shell, "set.diag.clear") is Button { IsEnabled: true });
        var diagTask = ((SettingsScreen)shell.Current).ShowDiagnosticLogAsync();
        await Until(() => shell.DialogOpen, "modal diagnostico temporario");
        Check("5.3.0 diagnostico: modal exibe botao copiar relatorio e caixa de texto",
            Find(shell, "set.diag.copy") is Button { IsEnabled: true }
            && Find(shell, "set.diag.text") is TextBox tbDiag && tbDiag.Text.Contains("evento de teste"));
        Measured(shell, "v530 modal diagnostico");
        await Click(shell, "keep");
        await diagTask;
        await Click(shell, "set.diag.clear");
        await Idle();
        Check("5.3.0 diagnostico: Limpar log esvazia arquivos temporarios", data.Env.Diag.GetFootprint().Files == 0);

        // 4.3.0: Atividade com icones + seletor de icones + menu de contexto
        data.Activity = () =>
        [
            new(DateTime.UtcNow, "lote", "quarentena", 4, 0, 12_500_000, null),
            new(DateTime.UtcNow.AddMinutes(-5), "programas", "limpeza profunda: AppTeste", 12, 0, 8_400_000, null),
            new(DateTime.UtcNow.AddMinutes(-10), "desempenho", "liberar ram: chrome", 1, 0, 240_000_000, null),
        ];
        await Go(shell, "activity");
        await Settle(shell);
        var acList43 = MainList(shell);
        Check("4.3.0 atividade: todas as linhas tem icone vetorial e seletor de icones",
            acList43.Items.Count > 0
            && acList43.Items.Cast<Row>().All(r => r.Icon is not null)
            && Find(shell, "ac.view") is Button { IsEnabled: true });
        var acCtx = ((ActivityScreen)shell.Current).BuildContextMenu(acList43.Items.Cast<Row>().First());
        var acCtxHeaders = acCtx?.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? "").ToList() ?? [];
        Check("4.3.0 atividade: menu de contexto tem Detalhes, Ir para area e Copiar resumo",
            acCtxHeaders.Contains(Loc.T("ac.details")) && acCtxHeaders.Contains(Loc.T("ac.copy")),
            string.Join(" | ", acCtxHeaders));
        Measured(shell, "v430 atividade lista");
        Measure.Png((FrameworkElement)shell.Content, Path.Combine(shots, "v430-atividade.png"));

        // 4.3.0: Desempenho estilo Windows (Tipo + CPU + Icones + Multi-selecao + Menu de contexto)
        await Go(shell, "performance");
        await Settle(shell);
        var pfList43 = MainList(shell);
        Check("4.3.0 desempenho: multi-selecao, icones e seletor de tamanho",
            pfList43.SelectionMode == SelectionMode.Extended
            && pfList43.Items.Count > 0
            && pfList43.Items.Cast<Row>().All(r => r.Icon is not null)
            && Find(shell, "pf.view") is Button { IsEnabled: true });
        var pfCtx = ((PerformanceScreen)shell.Current).BuildContextMenu(pfList43.Items.Cast<Row>().First());
        var pfCtxHeaders = pfCtx?.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? "").ToList() ?? [];
        Check("4.3.0 desempenho: menu de contexto tem Detalhes e Liberar RAM",
            pfCtxHeaders.Contains(Loc.T("pf.details")) && pfCtxHeaders.Contains(Loc.T("pf.trim")),
            string.Join(" | ", pfCtxHeaders));
        Measured(shell, "v430 desempenho lista");
        Measure.Png((FrameworkElement)shell.Content, Path.Combine(shots, "v430-desempenho.png"));

        // 4.4.0: Redimensionamento arrastavel de colunas (Cols.ResizeColumn e ResetWidths)
        var testCols = new Cols("col.name", detail: ("col.folder", 0), info: ("col.importance", 136), extra: ("col.modified", 156), value: ("col.size", 112));
        var beforeTitle = testCols.TitleWidth.Value;
        var beforeInfo = testCols.InfoWidth.Value;
        testCols.ResizeColumn(0, 120, 960);
        testCols.ResizeColumn(1, -40, 960);
        Check("4.4.0 colunas arrastaveis ajustam proporcao Nome/Pasta e colunas fixas",
            testCols.TitleWidth.Value > beforeTitle && testCols.InfoWidth.Value > beforeInfo,
            $"title={beforeTitle:0.00}->{testCols.TitleWidth.Value:0.00}, info={beforeInfo:0}->{testCols.InfoWidth.Value:0}");
        testCols.ResetWidths();
        Check("4.4.0 duplo clique no divisor restaura larguras originais",
            Math.Abs(testCols.TitleWidth.Value - beforeTitle) < 0.01 && Math.Abs(testCols.InfoWidth.Value - beforeInfo) < 0.01);

        // 4.5.0: Nenhum botao de navegacao na barra lateral pode vazar Geometry/SVG em ToolTip
        var navProgs = Find(shell, "nav.programs");
        Check("4.5.0 barra lateral sem ToolTip de Geometry SVG vazado", navProgs.ToolTip is null, navProgs.ToolTip?.ToString() ?? "");

        // 3.9.0: Limpeza Inteligente (categorias + inspetor completo de arquivos)
        var smartDir = Path.Combine(data.Sandbox!, "smart-browser");
        Directory.CreateDirectory(smartDir);
        File.WriteAllBytes(Path.Combine(smartDir, "site-bundle.js"), new byte[8192]);
        File.WriteAllBytes(Path.Combine(smartDir, "video-thumb.webp"), new byte[4096]);
        var devDir = Path.Combine(data.Sandbox!, "smart-dev");
        Directory.CreateDirectory(devDir);
        File.WriteAllBytes(Path.Combine(devDir, "pkg-cache.tgz"), new byte[2048]);
        data.Caches = ct => Vazante.Core.Caches.AnalyzeAsync(
        [
            new("chrome-test", "Chrome: Service Worker (Default)", smartDir, default, CleanupCategory.BrowsersAndSites, CleanupRisk.Safe, "Chrome"),
            new("npm-test", "Cache do npm", devDir, default, CleanupCategory.DevTools, CleanupRisk.Review, "npm"),
        ], ct);
        await Go(shell, "cleanup");
        await Settle(shell);
        var clScreen = (CleanupScreen)shell.Current;
        var clList = MainList(shell);
        Check("3.9.0 limpeza inteligente: Safe selecionado por padrao e Review desmarcado",
            clList.SelectedItems.Count == 1 && ((CachePreview)((Row)clList.SelectedItems[0]!).Tag!).Def.Id == "chrome-test",
            $"selected={clList.SelectedItems.Count}");
        Measured(shell, "v390 limpeza inteligente");
        Measure.Png((FrameworkElement)shell.Content, Path.Combine(shots, "v390-limpeza-inteligente.png"));
        clScreen.SetCategoryFilter(CleanupCategory.DevTools);
        await Idle();
        Check("3.9.0 limpeza inteligente: filtro de categoria isola Ferramentas Dev", MainList(shell).Items.Count == 1);
        clScreen.SetCategoryFilter(null);
        await Idle();
        await Click(shell, "cl.inspect");
        await Until(() => shell.DialogOpen, "modal inspetor limpeza");
        var inspTexts = string.Join(" | ", Texts((DependencyObject)shell.Content));
        Check("3.9.0 limpeza inteligente: inspetor lista arquivos individuais", inspTexts.Contains("site-bundle.js") && inspTexts.Contains("video-thumb.webp"), inspTexts);
        Measured(shell, "v390 inspetor limpeza");
        Measure.Png((FrameworkElement)shell.Content, Path.Combine(shots, "v390-limpeza-inspetor.png"));
        await Click(shell, "keep");
        await Until(() => !shell.DialogOpen, "fechar inspetor limpeza");

        // 3.9.0: Menu de contexto estilo Explorer no Armazenamento
        await Go(shell, "storage");
        await Click(shell, "st.largest");
        await Idle();
        stList = MainList(shell);
        videoRow = stList.Items.Cast<Row>().Single(r => r.Title == "video-gigante.mp4");
        var ctx = ((StorageScreen)shell.Current).BuildContextMenu(videoRow);
        var ctxHeaders = ctx?.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? "").ToList() ?? [];
        Check("3.9.0 armazenamento: menu de contexto tem Mover, Renomear, Apagar e Detalhes",
            ctxHeaders.Contains(Loc.T("ctx.move")) && ctxHeaders.Contains(Loc.T("ctx.rename"))
            && ctxHeaders.Contains(Loc.T("ctx.delete")) && ctxHeaders.Contains(Loc.T("st.details")),
            string.Join(" | ", ctxHeaders));

        // 4.1.0: Multi-selecao estilo Explorer (2+ itens) + menu em lote + UAC Admin
        var secondRow = stList.Items.Cast<Row>().First(r => !ReferenceEquals(r, videoRow) && r.Tag is FileEntry);
        stList.SelectedItems.Clear();
        stList.SelectedItems.Add(videoRow);
        stList.SelectedItems.Add(secondRow);
        await Idle();
        var multiCtx = ((StorageScreen)shell.Current).BuildContextMenu(videoRow);
        var multiHeaders = multiCtx?.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? "").ToList() ?? [];
        Check("4.1.0 armazenamento: multi-selecao habilita menu em lote (Mover, Apagar, Admin UAC)",
            stList.SelectionMode == SelectionMode.Extended && stList.SelectedItems.Count == 2
            && multiHeaders.Contains(Loc.T("ctx.move.multi", "2"))
            && multiHeaders.Contains(Loc.T("ctx.delete.multi", "2"))
            && multiHeaders.Contains(Loc.T("ctx.admindel.multi", "2")),
            string.Join(" | ", multiHeaders));
        stList.SelectedItems.Clear();
        stList.SelectedItem = videoRow;
        await Idle();

        stList.SelectedItem = videoRow;
        await Idle();
        Check("3.4.0 armazenamento: botao Quarentena visivel em Maiores arquivos", Find(shell, "st.quarantine") is Button { IsEnabled: true });
        await Click(shell, "st.quarantine");
        await Until(() => shell.DialogOpen, "confirmacao quarentena em armazenamento");
        await Click(shell, "go");
        await Until(() => !shell.Busy && !shell.DialogOpen, "mover de armazenamento");
        await Settle(shell);
        Check("3.4.0 armazenamento: arquivo grande movido para quarentena reversivel", !File.Exists(bigFile) && Directory.Exists(Path.Combine(data.Sandbox!, Env.QuarantineName)));

        shell.Close();
    }

    /// <summary>O gancho de verdade do app: erro nao tratado vira log limpo e um unico dialogo.</summary>
    static async Task Crashes(string temp)
    {
        var env = new Env(Path.Combine(temp, "quebra"), _ => temp) { Elevated = false };
        var app = Application.Current;
        CrashLog.Hook(app, env);
        var log = Path.Combine(env.DataDir, "vazante.log");
        List<Notify> Open() => app.Windows.OfType<Notify>().Where(w => w.IsVisible).ToList();
        var secret = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "segredo.txt");

        _ = app.Dispatcher.BeginInvoke(() => throw new IOException("plantada 1 " + secret));
        await Until(() => Open().Count == 1, "dialogo de erro");
        _ = app.Dispatcher.BeginInvoke(() => throw new IOException("plantada 2 " + secret));
        await Until(() => File.ReadAllText(log).Contains("plantada 2"), "segundo erro no log");
        Check("erro nao tratado: um dialogo so, mesmo com dois erros", Open().Count == 1, Open().Count.ToString());
        Open()[0].Close();
        await Idle();

        static void Forget() => ((IAsyncResult)Task.Run(() => throw new InvalidDataException("plantada na tarefa"))).AsyncWaitHandle.WaitOne();
        Forget();
        for (var i = 0; i < 20 && !File.ReadAllText(log).Contains("plantada na tarefa"); i++)
        {
            await Task.Delay(50);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        var text = File.ReadAllText(log);
        Check("erro de tarefa esquecida vai para o log, sem janela", text.Contains("plantada na tarefa") && Open().Count == 0, text);
        Check("log de erro sem caminho pessoal", !text.Contains("segredo") && !text.Contains("Users"), text);
    }

    // ---- testes sem janela ----

    static void Texts()
    {
        var sources = Directory.GetFiles(Path.Combine(repo, "src", "Vazante.App"), "*.*").Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml")).Select(File.ReadAllText).ToList();
        Check("sem MessageBox nem dialogo de arquivo do Windows", !sources.Any(t => Regex.IsMatch(t, "MessageBox|OpenFileDialog|SaveFileDialog|FolderBrowserDialog|OpenFolderDialog")));
        Check("sem emoji nem pictograma", !sources.Any(t => t.Any(c => c >= '←' && c != '﻿')));
        Check("sem travessao no codigo da interface", !sources.Any(t => t.Contains('\u2014') || t.Contains('\u2013')));
        var dashes = Strings.All.Where(p => p.Value.Any(v => v.Contains('\u2014') || v.Contains('\u2013'))).Select(p => p.Key).ToList();
        Check("sem travessao nos 5 idiomas", dashes.Count == 0, string.Join(", ", dashes));
        foreach (var type in new[] { typeof(ToolTip), typeof(ContextMenu) })
        {
            var size = ((Style)Application.Current.Resources[type]).Setters.OfType<Setter>().FirstOrDefault(s => s.Property.Name == "FontSize")?.Value;
            Check("fonte minima 16 em " + type.Name, size is double d && d >= 16, size?.ToString() ?? "sem FontSize");
        }
        var broken = Strings.All.Where(p => p.Value.Length != Loc.Languages.Length || p.Value.Any(string.IsNullOrWhiteSpace)).Select(p => p.Key).ToList();
        Check($"idiomas: {Strings.All.Count} chaves em {Loc.Languages.Length} idiomas", broken.Count == 0, "faltando em: " + string.Join(", ", broken));
        string Holes(string s) => string.Concat(Regex.Matches(s, @"\{\d").Select(m => m.Value).Distinct().Order());
        var holes = Strings.All.Where(p => p.Value.Select(Holes).Distinct().Count() > 1).Select(p => p.Key).ToList();
        Check("idiomas: mesmos {n} em todos", holes.Count == 0, string.Join(", ", holes));
        var used = Directory.GetFiles(Path.Combine(repo, "src", "Vazante.App"), "*.cs")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"Loc\.T\(""([^""]+)""\s*[,)]").Select(m => m.Groups[1].Value)).Distinct().ToList();
        var missing = used.Where(k => !Strings.All.ContainsKey(k)).ToList();
        Check($"idiomas: {used.Count} chaves usadas no codigo existem", missing.Count == 0, string.Join(", ", missing));
        var reasons = Directory.GetFiles(Path.Combine(repo, "src", "Vazante.Core"), "*.cs")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"(?:reason(?: =|\s*\?\?)?|return|\?|:|=>) \(?""([a-z][a-z ]+)""").Select(m => m.Groups[1].Value))
            .Where(r => r is not ("erro " or "intencao" or "feito" or "pulado" or "pendente" or "pasta" or "quarentena" or "organizar" or "voltar" or "excluir" or "desfazer" or "restaurar"))
            .Distinct().ToList();
        var untranslated = reasons.Where(r => !Strings.All.ContainsKey("r." + r)).ToList();
        Check($"idiomas: {reasons.Count} motivos do motor traduzidos", reasons.Count > 10 && untranslated.Count == 0, string.Join(", ", untranslated));
        Loc.Set("de-DE");
        var de = Loc.Bytes(1536);
        Loc.Set("en");
        var en = Loc.Bytes(1536);
        Check("numeros pela cultura", de == "1,5 KB" && en == "1.5 KB", de + " / " + en);
    }

    static void Logs(string temp)
    {
        var user = Environment.UserName;
        var dirty = $"em {Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}\\Meus Arquivos\\a.txt' e \\\\servidor\\pasta\\x e D:\\Outra Coisa\\y.cs:line 3 de {user}";
        var clean = CrashLog.Scrub(dirty);
        Check("log sem caminho pessoal", !clean.Contains(':' + "\\") && !clean.Contains("Meus Arquivos") && !clean.Contains("Outra Coisa") && !clean.Contains("servidor") && (user.Length <= 2 || !clean.Contains(user, StringComparison.OrdinalIgnoreCase)), clean);
        var env = new Env(Path.Combine(temp, "log"), _ => temp) { Elevated = false };
        CrashLog.Write(env, new IOException(dirty));
        var written = File.ReadAllText(Path.Combine(env.DataDir, "vazante.log"));
        Check("log gravado limpo", written.Contains("IOException") && !written.Contains("Meus Arquivos"), written);
        var elevated = new Env(Path.Combine(temp, "log-elevado"), _ => temp) { Elevated = true };
        CrashLog.Write(elevated, new IOException("x"));
        Settings.SaveLanguage(elevated, "fr");
        Check("elevada nao grava log nem preferencia", !Directory.Exists(elevated.DataDir));
    }

    static void Font()
    {
        var family = (FontFamily)Application.Current.Resources["Fonte"];
        var files = new List<string>();
        foreach (var weight in new[] { FontWeights.Normal, FontWeights.Medium, FontWeights.SemiBold, FontWeights.Bold, FontWeights.ExtraBold })
        {
            if (new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal).TryGetGlyphTypeface(out var glyphs)) files.Add(glyphs.FontUri.ToString());
        }
        // So vale se o glifo vier de dentro do assembly (nao de uma fonte instalada).
        Check("Schibsted Grotesk embutida (5 pesos)", files.Distinct().Count() == 5 && files.All(f => f.StartsWith("pack:", StringComparison.OrdinalIgnoreCase)), string.Join(" | ", files));
        var mono = (FontFamily)Application.Current.Resources["FonteMono"];
        var monoFiles = new List<string>();
        foreach (var weight in new[] { FontWeights.Normal, FontWeights.Medium, FontWeights.Bold })
        {
            if (new Typeface(mono, FontStyles.Normal, weight, FontStretches.Normal).TryGetGlyphTypeface(out var glyphs)) monoFiles.Add(glyphs.FontUri.ToString());
        }
        Check("IBM Plex Mono embutida (3 pesos)", monoFiles.Distinct().Count() == 3 && monoFiles.All(f => f.StartsWith("pack:", StringComparison.OrdinalIgnoreCase)), string.Join(" | ", monoFiles));
        Check("licenca OFL embutida", Application.GetResourceStream(new Uri("pack://application:,,,/Vazante;component/fonts/ofl.txt")) is not null);
    }

    static void SandboxGuard(string temp)
    {
        var data = Data.Sandboxed(Path.Combine(temp, "guarda"));
        var outside = Path.Combine(temp, "fora");
        Directory.CreateDirectory(outside);
        var file = Path.Combine(outside, "a.txt");
        File.WriteAllText(file, "x");
        var refused = false;
        try { new Batches(data.Env).QuarantineAsync([new(file, 1, DateTime.UtcNow)]).GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { refused = true; }
        Check("modo de teste: quarentena de arquivo de fora recusada", refused && File.Exists(file));
        var organized = false;
        try { new Batches(data.Env).OrganizeAsync(outside, [new(file, "Documentos", 1)], data.Rules()).GetAwaiter().GetResult(); organized = !File.Exists(file); }
        catch (InvalidOperationException) { }
        Check("modo de teste: organizar de fora recusado", !organized && File.Exists(file));
        Check("modo de teste: travas proprias", data.Env.LockName != OpLock.Operation && data.MutexSuffix.Length > 0);
    }

    // ---- janela ----

    static async Task Idle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    static async Task Until(Func<bool> condition, string what)
    {
        for (var i = 0; i < 600; i++)
        {
            await Idle();
            if (condition()) return;
            await Task.Delay(20);
        }
        throw new TimeoutException("esperando: " + what);
    }

    static async Task<Shell> Open(Data data, StartMode mode = StartMode.Normal)
    {
        var shell = new Shell(data, mode) { Animate = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        shell.Show();
        shell.Activate();
        await shell.StartAsync();
        await Settle(shell);
        return shell;
    }

    static async Task Settle(Shell shell)
    {
        await Until(() => !shell.Current.Loading && !shell.Current.Pending, "carregar " + shell.Current.Id);
        shell.UpdateLayout();
        await Idle();
    }

    static async Task Resize(Shell shell, int width, int height)
    {
        shell.Width = width;
        shell.Height = height;
        await Idle();
        shell.UpdateLayout();
        await Idle();
        var root = (FrameworkElement)shell.Content;
        Check($"janela chegou a {width}x{height}", Math.Abs(root.ActualWidth - width) < 2 && Math.Abs(root.ActualHeight - height) < 2, $"{root.ActualWidth}x{root.ActualHeight}");
    }

    static async Task Go(Shell shell, string area)
    {
        shell.Go(area);
        await Settle(shell);
    }

    static void Measured(Shell shell, string label)
    {
        measured++;
        var found = Measure.Check((FrameworkElement)shell.Content);
        if (found.Count == 0) passed++;
        else Fail("layout " + label, $"{found.Count} achados\n      " + string.Join("\n      ", found.Distinct().Take(8)));
    }

    static void Shot(Shell shell, string name) => Measure.Png((FrameworkElement)shell.Content, Path.Combine(shots, name + ".png"));

    static FrameworkElement Find(Shell shell, string id) =>
        Shell.Find((DependencyObject)shell.Content, id) ?? throw new InvalidOperationException($"controle '{id}' ausente ou desligado em {shell.Current.Id}");

    static async Task Click(Shell shell, string id)
    {
        var control = Find(shell, id);
        if (control is RadioButton radio) radio.IsChecked = true;
        else control.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Idle();
        await Idle();
    }

    static async Task Language(Shell shell, string language)
    {
        var menu = ((Button)Find(shell, "lang")).ContextMenu!;
        menu.Items.Cast<MenuItem>().Single(i => (string)i.Tag == language).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Idle();
        await Idle();
    }

    static ListBox MainList(Shell shell) => (ListBox)Find(shell, "list");

    static async Task MeasurerSelfTest()
    {
        var canvas = new Canvas { Width = 300, Height = 200, Background = Brushes.Black };
        void Put(FrameworkElement e, double x, double y)
        {
            Canvas.SetLeft(e, x);
            Canvas.SetTop(e, y);
            canvas.Children.Add(e);
        }
        Put(new TextBlock { Text = "texto muito comprido sem dica nenhuma aqui", Width = 60, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brushes.White }, 0, 0);
        Put(new Button { Width = 20, Height = 20, MinWidth = 0, MinHeight = 0 }, 0, 40);
        Put(new TextBlock { Text = "fora da janela", Foreground = Brushes.White }, 280, 80);
        Put(new TextBlock { Text = "um por cima", Foreground = Brushes.White, FontSize = 15 }, 0, 120);
        Put(new TextBlock { Text = "do outro", Foreground = Brushes.DimGray }, 4, 120);
        Put(new TextBlock { Text = "um \u2014 dois", Foreground = Brushes.White, FontSize = 17 }, 0, 150);
        foreach (var x in new[] { 100, 200 })
            Put(new Button { Content = "x", Width = 40, Height = 40, Style = (Style)Application.Current.Resources["Primario"] }, x, 40);
        var window = new Window { Content = canvas, SizeToContent = SizeToContent.WidthAndHeight };
        window.Show();
        await Idle();
        var found = string.Join("\n", Measure.Check(canvas));
        window.Close();
        foreach (var kind in new[] { "truncado sem dica", "alvo menor que 32", "sem nome de automacao", "fora da janela", "sobreposto", "texto menor que 16", "travessao", "contraste", "botoes primarios" })
            Check("medidor reprova: " + kind, found.Contains(kind), found);
    }

    /// <summary>A area do bloco e o tamanho: menos bytes nunca pode aparecer maior que mais bytes.</summary>
    static void MapAreas()
    {
        const double GB = 1L << 30;
        (string Name, double[] Gigas)[] cases =
        [
            ("caso do critico", [34.6, 1.7, 212, 57, 22, 9, 6]),
            ("disco comum", [242, 212, 212, 64, 60, 57, 38, 31, 22, 9, 6]),
            ("um gigante e miudos", [900, 0.4, 0.3, 0.2, 0.1, 0.1]),
            ("quase iguais", [31.2, 31, 30.8, 30.6, 1.2, 1.1]),
        ];
        foreach (var (name, gigas) in cases)
            foreach (var size in new[] { new Size(470, 380), new Size(720, 440), new Size(1100, 700) })
            {
                var map = new Treemap(gigas.Select((g, i) => new Tile("t" + i, "Categoria " + i, (long)(g * GB), "Musgo", "Texto")), name);
                map.Measure(size);
                map.Arrange(new Rect(size));
                var blocks = map.Children.Cast<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible)
                    .Select(c => (Bytes: (long)c.Tag, Area: c.RenderSize.Width * c.RenderSize.Height)).ToList();
                var label = $"mapa {name} {size.Width}x{size.Height}";
                var wrong = blocks.SelectMany(a => blocks.Where(b => a.Bytes < b.Bytes && a.Area > b.Area * 1.01)
                    .Select(b => $"{a.Bytes / GB:0.0} GB com {a.Area:0} px2 > {b.Bytes / GB:0.0} GB com {b.Area:0} px2")).ToList();
                Check(label + ": menor em bytes nunca maior em area", wrong.Count == 0, string.Join(" | ", wrong.Take(3)));
                var perByte = blocks.Where(b => b.Area > 4000).Select(b => b.Area / b.Bytes).ToList();
                Check(label + ": area proporcional", perByte.Count > 0 && perByte.Max() <= perByte.Min() * 1.05, $"{perByte.Max() / perByte.Min():0.00}x");
                // So pode faltar o que daria menos de um pixel.
                Check(label + ": agrupar nao perde bytes", blocks.Sum(b => b.Bytes) >= gigas.Sum(g => (long)(g * GB)) * 0.998);
            }
    }

    static readonly (int W, int H)[] Sizes = [(1024, 640), (1280, 800), (1600, 1000)];

    /// <summary>Tela preenchida, gigante e vazia; 3 tamanhos; ida e volta; abas.</summary>
    static async Task Layout(string temp)
    {
        foreach (var size in new[] { "normal", "huge", "empty" })
            foreach (var language in Loc.Languages)
            {
                Loc.Set(language);
                var data = Fakes.Make(Path.Combine(temp, "layout-" + size), size);
                var shell = await Open(data);
                var recovery = await Open(RecoveryData(temp, size), StartMode.Recovery);
                var full = language == "pt-BR";
                foreach (var area in Shell.Areas)
                {
                    var target = area == "recovery" ? recovery : shell;
                    var tabs = area == "cleanup" ? new[] { "cl.caches", "cl.quarantine" } : area == "organize" ? ["or.plan", "or.history"] : [""];
                    if (area != "recovery") await Go(shell, area);
                    else
                    {
                        var screen = (RecoveryScreen)recovery.Current;
                        screen.found = size == "empty" ? [] : Fakes.Deleted(size == "huge");
                        screen.Render();
                    }
                    if (area == "storage" && size != "empty") await Scan(shell, data, size);
                    if (area == "organize" && size != "empty") await Plan(shell, data, size);

                    foreach (var tab in tabs)
                    {
                        if (tab.Length > 0) await Click(target, tab);
                        var views = area == "storage" && size != "empty" ? new[] { "st.tree", "st.largest", "st.other" } : [""];
                        foreach (var view in views)
                        {
                            if (view.Length > 0) await Click(target, view);
                            var label = $"{area}{(tab + view).Replace('.', '-')}-{size}";
                            foreach (var (w, h) in full ? Sizes : [Sizes[0]])
                            {
                                await Resize(target, w, h);
                                Measured(target, $"{label} {language} {w}x{h}");
                                var first = tab is "" or "cl.caches" or "or.plan" && view is "" or "st.tree";
                                if (full && (size, w) is ("normal", 1280) or ("normal", 1024) or ("huge", 1024) or ("empty", 1024) or ("normal", 1600) && (first || (size == "normal" && w == 1280)))
                                    Shot(target, $"{area}{(first ? "" : "-" + (tab + view).Split('.')[^1])}-{size}-{w}x{h}");
                            }
                            if (language == "de") Shot(target, $"{label}-de-1024x640");
                            if (full) await RoundTrip(target, label);
                        }
                    }
                }
                shell.Close();
                recovery.Close();
            }
        Loc.Set("pt-BR");
    }

    static Data RecoveryData(string temp, string size)
    {
        var data = Fakes.Make(Path.Combine(temp, "rec-" + size), size);
        return data;
    }

    /// <summary>Mapa da Visao geral e painel "Da para liberar" levam a tela certa.</summary>
    static async Task Weight(string temp)
    {
        Loc.Set("pt-BR");
        var data = Fakes.Make(Path.Combine(temp, "peso"), "normal");
        var shell = await Open(data);
        await Resize(shell, 1280, 800);
        Check("mapa por categoria depois da analise", Shell.Find((DependencyObject)shell.Content, "map.videos") is not null && Shell.Find((DependencyObject)shell.Content, "map.free") is not null);
        await Click(shell, "free.recycle");
        Check("linha da Lixeira leva a Lixeira", shell.Current.Id == "recycle", shell.Current.Id);
        await Go(shell, "overview");
        await Click(shell, "ov.review");
        Check("revisar limpeza leva a Limpeza", shell.Current.Id == "cleanup", shell.Current.Id);
        await Go(shell, "overview");
        await Click(shell, "map.videos");
        await Settle(shell);
        Check("bloco leva a Armazenamento", shell.Current.Id == "storage", shell.Current.Id);
        Check("bloco Videos abre Maiores arquivos filtrado por categoria",
            Find(shell, "st.largest") is RadioButton { IsChecked: true } && Find(shell, "st.catclear") is Button);
        await Go(shell, "overview");
        await Click(shell, "map.other");
        await Settle(shell);
        Check("bloco Outros abre a aba dos tipos", shell.Current.Id == "storage" && Find(shell, "st.other") is RadioButton { IsChecked: true });
        var types = MainList(shell).Items.Cast<Row>().ToList();
        Check("aba Outros: sem extensao e demais tipos com nome", types.Count == Fakes.Types(false).Count && types[0].Title == Loc.T("st.noext") && types[^1].Title == Loc.T("st.moretypes"),
            string.Join(", ", types.Select(r => r.Title)));
        Check("aba Outros soma o bloco do mapa", types.Sum(r => ((TypeTotal)r.Tag!).Bytes) == 57L << 30);
        MainList(shell).SelectedIndex = 0;
        await Idle();
        Check("modo de teste: abrir pasta desligado", Shell.Find((DependencyObject)shell.Content, "st.open") is null);
        Measured(shell, "aba Outros");
        Shot(shell, "storage-outros-1280x800");
        await Go(shell, "overview");
        await Click(shell, "map.programs");
        await Settle(shell);
        Check("bloco Programas depois de Outros volta para Pastas", Find(shell, "st.tree") is RadioButton { IsChecked: true });

        // Analise em andamento: ocupado e livre na hora, progresso e cancelar.
        var gate = new TaskCompletionSource<ScanResult>();
        // Como o motor: cancelar devolve o parcial marcado como cancelado.
        data.Scan = async (root, _, ct) =>
        {
            try { return await gate.Task.WaitAsync(ct); }
            catch (OperationCanceledException) { return new ScanResult(new DirNode("raiz", root, null), [], true, new long[9], 0, []); }
        };
        await Go(shell, "overview");
        await Click(shell, "disk.D:\\");
        await Idle();
        Check("antes da analise: ocupado, livre e cancelar", Shell.Find((DependencyObject)shell.Content, "map.used") is not null
            && Shell.Find((DependencyObject)shell.Content, "ov.cancel") is not null);
        Measured(shell, "visao geral analisando");
        Shot(shell, "overview-analisando");
        await Click(shell, "ov.cancel");
        await Until(() => !shell.Current.Pending, "cancelar analise");
        Check("analise cancelada volta a oferecer analisar", Shell.Find((DependencyObject)shell.Content, "ov.scan") is not null);
        Check("parcial aparece como falta analisar", Shell.Find((DependencyObject)shell.Content, "map.unread") is Button { ToolTip: string tip } && tip.StartsWith(Loc.T("kind.pending")));
        shell.Close();
    }

    /// <summary>Os outros testes desligam a animacao; aqui entrada e saida rodam de verdade.</summary>
    static async Task Motion(string temp)
    {
        var data = Fakes.Make(Path.Combine(temp, "motion"), "normal");
        var shell = await Open(data);
        shell.Animate = true;
        Task<bool> Ask() => shell.Confirm(() => "titulo", () => new TextBlock { Text = "corpo" }, "ok");
        bool Has(string id) => Shell.Find((DependencyObject)shell.Content, id) is not null;
        await Go(shell, "cleanup");
        await Click(shell, "cl.quarantine");

        var first = Ask();
        await Task.Delay(250);
        await Click(shell, "keep");
        await first;
        var second = Ask(); // reabre no meio da saida do primeiro
        await Task.Delay(300);
        Check("dialogo reaberto durante a saida continua na tela", Has("keep"));
        await Click(shell, "keep");
        await second;
        await Task.Delay(300);
        Check("dialogo sai da tela depois da animacao", !Has("keep") && Has("cl.caches"));

        shell.Current.Notice = new(() => "aviso");
        shell.Current.Render();
        await Task.Delay(250);
        await Click(shell, "dismiss");
        await Task.Delay(300);
        Check("aviso sai depois da animacao", shell.Current.Notice is null && !Has("dismiss"));
        await Go(shell, "overview");
        var host = (UIElement)VisualTreeHelper.GetParent(shell.Current.View);
        while (host is not ContentControl) host = (UIElement)VisualTreeHelper.GetParent(host);
        await Until(() => host.Opacity == 1, "entrada opaca");
        Check("tela termina a entrada opaca", host.Opacity == 1, host.Opacity.ToString());
        shell.Close();
    }

    /// <summary>Operacao que mexe no disco durante a analise: a analise antiga e refeita.</summary>
    static async Task Stale(string temp)
    {
        var data = Fakes.Make(Path.Combine(temp, "velha"), "normal");
        var shell = await Open(data);
        var calls = 0;
        var gate = new TaskCompletionSource<ScanResult>();
        data.Scan = (_, _, ct) => { calls++; return gate.Task.WaitAsync(ct); };
        await Click(shell, "disk.D:\\");
        await Idle();
        shell.Go("storage");
        shell.BeginOperation();
        shell.EndOperation();
        shell.Go("overview");
        await Until(() => calls == 2, "analise refeita");
        Check("analise iniciada antes de uma operacao e refeita", calls == 2, calls.ToString());
        shell.Close();
    }

    /// <summary>Instalador, plural, progresso e throttling: o que se prova sem tela.</summary>
    static void Rules(string temp)
    {
        var current = new Version(1, 1, 0, 0);
        Check("downgrade: so a versao mais nova bloqueia", Installer.Newer("1.2.0.0", current) == "1.2.0"
            && Installer.Newer("1.1.0.0", current) is null && Installer.Newer("1.0.0.0", current) is null && Installer.Newer(null, current) is null);

        var env = new Env(Path.Combine(temp, "esquecer"), _ => temp) { Elevated = false };
        Directory.CreateDirectory(env.JournalDir);
        string Batch(string id, params string[] steps)
        {
            var lines = steps.Select(step => step.Split(':')).Select(p => System.Text.Json.JsonSerializer.Serialize(
                new Entry(id, 1, p[0], p[1], Path.Combine(temp, id + ".de"), Path.Combine(temp, id + ".para"), 1, 1, 1, 0),
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) + "\n");
            var path = Path.Combine(env.JournalDir, id + ".jsonl");
            File.WriteAllText(path, string.Concat(lines));
            return path;
        }
        var held = Batch("guardado", "feito:quarentena");
        var organized = Batch("organizado", "feito:organizar");
        var interrupted = Batch("interrompido", "intencao:quarentena");
        var restored = Batch("restaurado", "feito:quarentena", "feito:voltar");
        var deleted = Batch("excluido", "feito:quarentena", "feito:excluir");
        var suspect = Path.Combine(env.JournalDir, "suspeito.jsonl");
        File.WriteAllText(suspect, "lixo\n");
        var settings = new[] { "idioma.txt", "dicas.txt", "atividade.jsonl", "vazante.log" }.Select(n => Path.Combine(env.DataDir, n)).ToList();
        settings.ForEach(f => File.WriteAllText(f, "x"));
        Installer.ForgetData(env);
        Check("remover dados: preferencias, historico e registro saem", !settings.Any(File.Exists));
        Check("remover dados: diario que ainda desfaz fica", new[] { held, organized, interrupted, suspect }.All(File.Exists));
        Check("remover dados: diario encerrado sai", !File.Exists(restored) && !File.Exists(deleted));

        foreach (var (language, one, many) in new[] { ("pt-BR", "1 item,", "2 itens,"), ("en", "1 item,", "2 items,"), ("es", "1 elemento,", "2 elementos,"), ("fr", "1 élément,", "2 éléments,"), ("de", "1 Element,", "2 Elemente,") })
        {
            Loc.Set(language);
            Check("plural " + language, Loc.T("done", "1", "x").Contains(one) && Loc.T("done", "2", "x").Contains(many), Loc.T("done", "1", "x"));
            var unresolved = Strings.All.Keys.Where(k => System.Text.RegularExpressions.Regex.IsMatch(Loc.T(k, "1", "1", "1", "1"), @"[{}|]")).ToList();
            Check("plural sem marca sobrando " + language, unresolved.Count == 0, string.Join(", ", unresolved));
        }
        Loc.Set("pt-BR");

        var seen = new List<int>();
        long now = 0;
        var paced = new Paced<int>(new Sync<int>(seen.Add), n => n == 100, () => now);
        for (var n = 1; n <= 100; n++, now += 10) paced.Report(n);
        Check("progresso: no maximo um a cada 90 ms e sempre o ultimo", seen.Count == 12 && seen[^1] == 100, string.Join(",", seen));
        Check("sai do EcoQoS", Vazante.App.Program.NoThrottling());
        var empty = new Grid();
        empty.Measure(new(100, 100));
        empty.Arrange(new(0, 0, 100, 100));
        Check("medidor reprova tela sem elemento", Measure.Check(empty).Contains("nada medido"));
    }

    sealed class Sync<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    static async Task FirstRun(string temp)
    {
        Loc.Set("en");
        var data = Fakes.Make(Path.Combine(temp, "primeira"), "normal");
        data.Onboarding = true;
        var shell = new Shell(data) { Animate = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        shell.Show();
        var start = shell.StartAsync();
        await Until(() => Shell.Find((DependencyObject)shell.Content, "first.es") is not null, "tela de idioma");
        await Resize(shell, 1024, 640);
        Measured(shell, "primeira abertura");
        Shot(shell, "primeira-abertura");
        await Click(shell, "first.es");
        await start;
        await Settle(shell);
        Check("primeira abertura grava o idioma", Loc.Language == "es" && Settings.HasLanguage(data.Env), Loc.Language);
        Check("dica na primeira visita", Shell.Find((DependencyObject)shell.Content, "hint.ok") is not null);
        Measured(shell, "dica");
        Shot(shell, "dica-1024x640");
        await Click(shell, "hint.ok");
        Check("dica some e fica gravada", Shell.Find((DependencyObject)shell.Content, "hint.ok") is null && Settings.HintSeen(data.Env, "overview"));
        shell.Close();
        Loc.Set("pt-BR");
    }

    /// <summary>Janelas de instalar e desinstalar com acoes falsas: nada toca o perfil real.</summary>
    static async Task Setup(string temp)
    {
        var env = new Env(Path.Combine(temp, "setup"), _ => temp) { Elevated = false };
        foreach (var language in Loc.Languages)
            foreach (var uninstall in new[] { false, true })
            {
                Loc.Set(language);
                var outcome = new Queue<int>([1, 2, 0]);
                var window = new SetupWindow(uninstall, _ => outcome.Dequeue() switch { 1 => throw new IOException("x"), 2 => false, _ => true }, () => { }) { Log = env };
                window.Show();
                async Task Look(string state)
                {
                    await Idle();
                    window.UpdateLayout();
                    await Task.Delay(220); // a entrada animada da janela termina antes do print
                    var found = Measure.Check((FrameworkElement)window.Content);
                    Check($"instalador {state} {language} {(uninstall ? "remover" : "instalar")}", found.Count == 0, string.Join(" | ", found.Take(5)));
                    if (language is "pt-BR" or "de") Measure.Png((FrameworkElement)window.Content, Path.Combine(shots, $"setup-{(uninstall ? "un" : "in")}-{state}-{language}.png"));
                }
                await Look("pergunta");
                await window.Run();
                Check("falha vira tela amigavel", window.ExitCode == 1);
                await Look("erro");
                await window.Run();
                Check("app aberto nao remove", window.ExitCode == 3);
                await Look("aberto");
                var done = window.Run();
                await Idle();
                await Idle();
                await Look("fim");
                await done;
                Check("concluido", window.ExitCode == 0);
                window.Close();

                bool? asked = null;
                window = new SetupWindow(uninstall, data => { asked = data; return true; }, () => { }) { Log = env };
                window.Show();
                await Idle();
                if (uninstall)
                {
                    var box = (CheckBox)Shell.Find((DependencyObject)window.Content, "setup.data")!;
                    Check("remover meus dados comeca desmarcado " + language, box.IsChecked == false);
                }
                await window.Run();
                Check("sem marcar, nada de dados " + language, asked == false);
                window.Close();
            }
        Loc.Set("de");
        var blocked = new SetupWindow(false, _ => true, () => { }, "9.0.0");
        blocked.Show();
        await Idle();
        Check("versao mais nova instalada bloqueia instalar", Shell.Find((DependencyObject)blocked.Content, "setup.go") is null);
        var findings = Measure.Check((FrameworkElement)blocked.Content);
        Check("instalador bloqueado sem corte", findings.Count == 0, string.Join(" | ", findings.Take(5)));
        blocked.Close();
        Loc.Set("pt-BR");
    }

    static async Task Scan(Shell shell, Data data, string size)
    {
        var root = Path.Combine(data.Sandbox!, "analise");
        if (!Directory.Exists(root))
        {
            var huge = size == "huge";
            var names = huge
                ? Enumerable.Range(0, 60).Select(i => $"pasta {i} " + new string('n', 150)).ToArray()
                : ["Vídeos", "Fotos de família", "Projetos", "Instaladores", "Músicas", "Documentos"];
            for (var i = 0; i < names.Length; i++)
                for (var j = 0; j < (huge ? 10 : 3); j++)
                {
                    var folder = Path.Combine(root, names[i], "sub" + j % 2);
                    Directory.CreateDirectory(folder);
                    string[] files = ["casamento.mov", "viagem a Paraty.mp4", "backup.zip", "relatório final.pdf", "ensaio.wav", "maquete.psd"];
                    using var file = File.Create(Path.Combine(folder, huge ? $"arquivo {j} " + new string('a', 180) + ".bin" : $"{i + 1}-{j + 1} {files[(i + j) % files.Length]}"));
                    file.SetLength((names.Length - i) * (j + 1) * 400_000L / (huge ? 10 : 1) + (huge ? 0 : i * 137_111L + j * 52_363L));
                }
        }
        // Tipos que caem em Outros; no gigante, mais que o teto.
        var loose = Path.Combine(root, "Programas portáteis");
        if (!Directory.Exists(loose))
        {
            Directory.CreateDirectory(loose);
            string[] kinds = size == "huge" ? Enumerable.Range(0, 60).Select(i => "tipo" + i + new string('e', 40)).ToArray() : ["exe", "dll", "vhdx", "gguf", "qcow2", "dat"];
            for (var i = 0; i < kinds.Length; i++)
            {
                using var file = File.Create(Path.Combine(loose, $"modelo {i + 1}.{kinds[i]}"));
                file.SetLength((kinds.Length - i) * 311_111L);
            }
            File.WriteAllText(Path.Combine(loose, "LEIAME"), "x");
        }
        await ((StorageScreen)shell.Current).Scan(root);
        await Settle(shell);
    }

    static async Task Plan(Shell shell, Data data, string size)
    {
        var folder = Path.Combine(data.Sandbox!, "bagunca");
        if (!Directory.Exists(folder))
        {
            Directory.CreateDirectory(folder);
            string[] extensions = ["jpg", "mp4", "pdf", "zip", "mp3", "exe"];
            string[] names = ["foto da formatura", "gravação da aula", "contrato assinado", "fotos antigas", "podcast 12", "programa novo",
                "print do erro", "ensaio da banda", "nota fiscal", "projeto 2025", "áudio do cliente", "driver da impressora"];
            for (var i = 0; i < (size == "huge" ? 1500 : 12); i++)
            {
                using var file = File.Create(Path.Combine(folder, (size == "huge" ? $"{i} " + new string('b', 160) : names[i]) + "." + extensions[i % extensions.Length]));
                file.SetLength(size == "huge" ? 1 : (i * 7919 % 23 + 1) * 131_071L);
            }
        }
        await ((OrganizeScreen)shell.Current).Choose(folder);
        await Settle(shell);
    }

    static List<string> Rects(Shell shell)
    {
        var root = (FrameworkElement)shell.Content;
        var list = new List<string>();
        void Walk(DependencyObject node)
        {
            if (node is UIElement { Visibility: not Visibility.Visible }) return;
            if (node is FrameworkElement f and (TextBlock or ButtonBase or ListBox or Treemap or TextBox))
            {
                var r = Measure.Bounds(f, root);
                // Linhas recicladas fora da area visivel nao aparecem na tela: nao entram na comparacao.
                if (Measure.Visible(f, root))
                    list.Add($"{f.GetType().Name} {r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}");
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(root);
        return list;
    }

    /// <summary>O app antigo quebrava ao redimensionar: depois de ir e voltar, cada elemento no mesmo lugar.</summary>
    static async Task RoundTrip(Shell shell, string label)
    {
        await Resize(shell, 1024, 640);
        var before = Rects(shell);
        foreach (var (w, h) in new[] { (1600, 1000), (1024, 1000), (1600, 640), (1280, 800) }) await Resize(shell, w, h);
        SystemCommands.MaximizeWindow(shell);
        await Idle();
        Measured(shell, label + " maximizada");
        SystemCommands.RestoreWindow(shell);
        await Idle();
        await Resize(shell, 1024, 640);
        var after = Rects(shell);
        Check("ida e volta identica " + label, before.SequenceEqual(after),
            $"{before.Count} x {after.Count}; " + string.Join(" | ", before.Except(after).Take(3)) + " => " + string.Join(" | ", after.Except(before).Take(3)));
        Measured(shell, label + " depois de redimensionar");
    }

    /// <summary>Carregando (com cancelar), erro, parcial, dialogos, seletor e modos sem acao.</summary>
    static async Task States(string temp)
    {
        var long_ = @"C:\Exemplo\" + new string('p', 200);
        var skipped = Enumerable.Range(0, 2000).Select(i => new Row { Title = long_ + i, Extra = Loc.Reason("pasta oculta ou de sistema") }).ToList();
        foreach (var language in new[] { "pt-BR", "de-DE", "fr-FR" })
        {
            Loc.Set(language);
            var data = Fakes.Make(Path.Combine(temp, "estados"), "normal");
            var gate = new TaskCompletionSource();
            var never = gate.Task;
            data.Caches = async _ => { await never; return []; };
            data.Programs = async () => { await never; return []; };
            data.Recycled = async _ => { await never; return []; };
            data.Disks = () => { never.Wait(); return []; };
            data.Activity = () => { never.Wait(); return []; };
            data.Processes = () => { never.Wait(); return []; };
            var shell = new Shell(data) { Animate = false, Left = 0, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual };
            shell.Show();
            await Resize(shell, 1024, 640);
            string[] slow = ["overview", "cleanup", "programs", "recycle", "performance", "activity"];
            foreach (var area in slow)
            {
                shell.Go(area);
                await Idle();
                Check("carregando " + area, shell.Current.Loading && Shell.Find((DependencyObject)shell.Content, "cancel") is not null);
                Measured(shell, $"carregando {area} {language}");
                if (language == "pt-BR" && area == "cleanup") Shot(shell, "estado-carregando");
                await Click(shell, "cancel");
                await Until(() => !shell.Current.Loading, "cancelar " + area);
                Check("cancelado " + area, shell.Current.Notice is not null);
                shell.UpdateLayout();
                Measured(shell, $"cancelado {area} {language}");
            }
            gate.SetResult();
            shell.Close();

            data = Fakes.Make(Path.Combine(temp, "estados"), "normal");
            data.Caches = _ => throw new IOException("x", unchecked((int)0x80070005));
            data.Programs = () => throw new UnauthorizedAccessException(long_);
            data.Recycled = _ => throw new UnauthorizedAccessException(long_);
            data.Activity = () => throw new IOException(long_);
            data.Processes = () => throw new InvalidOperationException(long_);
            data.Batches = () => throw new IOException(long_);
            shell = await Open(data);
            await Resize(shell, 1024, 640);
            foreach (var area in new[] { "cleanup", "organize", "programs", "recycle", "performance", "activity" })
            {
                await Go(shell, area);
                Check("erro com tentar de novo " + area, shell.Current.Error is not null && Shell.Find((DependencyObject)shell.Content, "retry") is not null);
                Measured(shell, $"erro {area} {language}");
                if (language == "pt-BR" && area == "recycle") Shot(shell, "estado-erro");
            }
            await Go(shell, "overview");
            Check("visao geral parcial quando uma fonte falha", shell.Current.Error is null && shell.Current.Notice is { Failed: true });
            Measured(shell, "parcial overview " + language);
            shell.Close();

            // Releitura que falha: nenhuma acao pode sobrar sobre os dados de antes.
            data = Fakes.Make(Path.Combine(temp, "releitura"), "normal");
            shell = await Open(data);
            foreach (var (area, action) in new[] { ("cleanup", "cl.move"), ("recycle", "rb.empty_all") })
            {
                await Go(shell, area);
                Check("acao antes da falha " + area, Shell.Find((DependencyObject)shell.Content, action) is not null);
                if (area == "cleanup") data.Caches = _ => throw new IOException("x");
                else data.Recycled = _ => throw new IOException("x");
                await Go(shell, "activity");
                await Go(shell, area);
                Check("sem acao antiga na tela de erro " + area, shell.Current.Error is not null && Shell.Find((DependencyObject)shell.Content, action) is null,
                    $"erro={shell.Current.Error?.GetType().Name}");
            }
            shell.Close();

            data = Fakes.Make(Path.Combine(temp, "estados"), "normal");
            shell = await Open(data);
            await Resize(shell, 1024, 640);
            foreach (var area in Shell.Areas)
            {
                await Go(shell, area);
                shell.Current.Notice = new(() => Loc.T("partial", Loc.Number(1_234_567), Loc.Bytes(long.MaxValue / 4), Loc.Number(2000)), () => skipped);
                shell.Current.Render();
                shell.UpdateLayout();
                await Idle();
                Measured(shell, $"parcial {area} {language}");
                if (language == "pt-BR" && area == "cleanup") Shot(shell, "estado-parcial");
                shell.Current.Notice = null;
            }

            await Go(shell, "cleanup");
            if (language == "pt-BR")
            {
                var sample = shell.Confirm(() => Loc.T("cl.delete.title"), () => Ui.Wrap(Loc.T("cl.delete.body", Loc.Number(1840), Loc.Bytes(642 << 20))), "delete", danger: true);
                await Idle();
                await Idle();
                Shot(shell, "dialogo-excluir");
                shell.Answer(false);
                await sample;
            }
            var answer = shell.Confirm(() => Loc.T("cl.delete.title"), () => Ui.Wrap(Loc.T("or.confirm.body", Loc.Number(99), Loc.Bytes(1L << 50), string.Concat(Enumerable.Repeat(long_, 8)))), "delete", danger: true);
            await Idle();
            await Idle();
            Check("dialogo: foco inicial em Manter", Keyboard.FocusedElement is Button b && System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "keep", Keyboard.FocusedElement?.ToString() ?? "nada");
            var trapped = TabWalk(shell);
            Check("dialogo: Tab nao sai dele", trapped.All(e => e is Button x && (System.Windows.Automation.AutomationProperties.GetAutomationId(x) is "keep" or "go" or "win.min" or "win.max" or "win.close")),
                string.Join(", ", trapped.Select(System.Windows.Automation.AutomationProperties.GetAutomationId)));
            Measured(shell, "dialogo " + language);
            shell.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(shell)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            await Idle();
            Check("dialogo: Esc mantem", answer.IsCompleted && !answer.Result && !shell.DialogOpen);

            data.Roots = () => ["C:\\Exemplo-A", "C:\\" + new string('r', 200)];
            var pick = shell.PickFolder();
            await Idle();
            await Idle();
            Measured(shell, "seletor de pasta " + language);
            if (language == "pt-BR") Shot(shell, "dialogo-pasta");
            shell.Answer(false);
            Check("seletor cancelado devolve nada", await pick is null);
            Check("lote mostra a pasta comum", BatchRows.CommonFolder([@"C:\x\npm\a.bin", @"C:\x\npm\sub\b.bin"]) == @"C:\x\npm" && BatchRows.CommonFolder([]) is null);
            var chosen = shell.PickFolder();
            await Idle();
            await Idle();
            MainList(shell).SelectedIndex = 0;
            await Click(shell, "go");
            Check("seletor devolve a pasta destacada", await chosen == "C:\\Exemplo-A", await chosen ?? "(nada)");
            shell.Close();

            // Dialogo de erro nao tratado (e de "ja esta aberto"): janela propria.
            var notify = new Notify(Loc.T("other.instance"));
            notify.Show();
            await Idle();
            notify.UpdateLayout();
            var problems = Measure.Check((FrameworkElement)notify.Content);
            Check("janela de aviso " + language, problems.Count == 0, string.Join(" | ", problems));
            if (language == "pt-BR") Measure.Png((FrameworkElement)notify.Content, Path.Combine(shots, "aviso.png"));
            notify.Close();

            foreach (var mode in new[] { StartMode.ElevationFailed, StartMode.ElevatedWarning })
            {
                var blocked = await Open(data, mode);
                await Resize(blocked, 1024, 640);
                Check($"{mode}: sem botao de elevar nem de varrer", Shell.Find((DependencyObject)blocked.Content, "rc.elevate") is null && Shell.Find((DependencyObject)blocked.Content, "nav.cleanup") is null);
                Measured(blocked, $"{mode} {language}");
                if (language == "pt-BR") Shot(blocked, "recuperacao-" + mode);
                blocked.Close();
            }
        }
        Loc.Set("pt-BR");
    }

    static List<DependencyObject> TabWalk(Shell shell)
    {
        var seen = new List<DependencyObject>();
        for (var i = 0; i < 200; i++)
        {
            if (Keyboard.FocusedElement is not UIElement focused) break;
            if (!focused.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next))) break;
            if (Keyboard.FocusedElement is not DependencyObject next || seen.Contains(next)) break;
            seen.Add(next);
        }
        return seen;
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect32 { public int Left, Top, Right, Bottom; public override string ToString() => $"{Left},{Top},{Right},{Bottom}"; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Rect32 Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect32 rect);

    /// <summary>Maximizar, teclado, atalhos e troca de idioma ao vivo.</summary>
    static async Task Chrome(string temp)
    {
        var shell = await Open(Fakes.Make(Path.Combine(temp, "chrome"), "normal"));
        // O menu de idioma abre de verdade, embaixo do botao, com os cinco nomes.
        await Click(shell, "lang");
        await Idle();
        var button = (Button)Find(shell, "lang");
        var menu = button.ContextMenu!;
        var items = menu.Items.Cast<MenuItem>().ToList();
        Check("idioma: menu abre com 5 itens visiveis e nomeados", menu.IsOpen && items.Count == 5 && items.All(i => i.IsVisible && i.ActualHeight >= 32 && AutomationProperties.GetName(i).Length > 0), $"aberto {menu.IsOpen}, {string.Join(",", items.Select(i => i.ActualHeight))}");
        var under = button.PointToScreen(new Point(0, button.ActualHeight));
        var at = menu.PointToScreen(new Point(0, 0));
        Check("idioma: menu logo abaixo do botao", Math.Abs(at.Y - under.Y) <= 12 && at.X <= under.X + button.ActualWidth && at.X + menu.ActualWidth >= under.X, $"botao {under}, menu {at}");
        Measure.Png(menu, Path.Combine(shots, "menu-idioma.png"));
        menu.IsOpen = false;
        await Idle();
        var handle = new WindowInteropHelper(shell).Handle;
        await Click(shell, "win.max");
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromWindow(handle, 2), ref info);
        GetWindowRect(handle, out var window);
        var root = (FrameworkElement)shell.Content;
        var scale = VisualTreeHelper.GetDpi(shell).DpiScaleX;
        Console.WriteLine($"info  tela {info.Monitor}; area util {info.Work}; maximizada {window}; escala {scale:P0}");
        var a = root.PointToScreen(new Point(0, 0));
        var b = root.PointToScreen(new Point(root.ActualWidth, root.ActualHeight));
        var content = $"{a.X:0},{a.Y:0},{b.X:0},{b.Y:0}";
        Console.WriteLine($"info  conteudo maximizado {content}");
        var near = new[] { a.X - info.Work.Left, a.Y - info.Work.Top, b.X - info.Work.Right, b.Y - info.Work.Bottom }.All(d => Math.Abs(d) <= 1.5);
        Check("maximizada: conteudo = area util (nao cobre a barra de tarefas)", shell.WindowState == WindowState.Maximized && near, $"{content} x {info.Work}");
        await Click(shell, "win.max");
        Check("restaurar sem sobra", shell.WindowState == WindowState.Normal && root.Margin == default);

        foreach (var area in Shell.Areas)
        {
            await Go(shell, area);
            Find(shell, "nav." + area).Focus();
            var reached = TabWalk(shell);
            var expected = new List<FrameworkElement>();
            void Walk(DependencyObject node)
            {
                if (node is UIElement { Visibility: not Visibility.Visible } or ScrollBar) return;
                if (node is Button or RadioButton or TextBox or ListBox { HasItems: true } && node is FrameworkElement { IsEnabled: true } f) expected.Add(f);
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i));
            }
            Walk(root);
            // Se focar a lista durante o TabWalk habilitou botoes contextuais na barra (ex.: Detalhes), valida uma segunda volta de Tab.
            var missing = expected.Where(e => e is ListBox l ? !reached.Any(r => r is ListBoxItem i && ItemsControl.ItemsControlFromItemContainer(i) == l) : !reached.Contains(e)).ToList();
            if (missing.Count > 0)
            {
                foreach (var extra in TabWalk(shell)) if (!reached.Contains(extra)) reached.Add(extra);
                missing = expected.Where(e => e is ListBox l ? !reached.Any(r => r is ListBoxItem i && ItemsControl.ItemsControlFromItemContainer(i) == l) : !reached.Contains(e)).ToList();
            }
            Check($"teclado: Tab alcanca os {expected.Count} controles de {area}", missing.Count == 0, string.Join(", ", missing.Select(System.Windows.Automation.AutomationProperties.GetAutomationId)));
        }
        var style = (Style)Application.Current.Resources[typeof(Button)];
        Check("foco visivel proprio nos botoes", style.Setters.OfType<Setter>().Any(s => s.Property == FrameworkElement.FocusVisualStyleProperty && s.Value is Style));

        await Go(shell, "overview");
        var titles = new List<string>();
        foreach (var language in Loc.Languages)
        {
            await Language(shell, language);
            await Idle();
            shell.UpdateLayout();
            titles.Add((string)((RadioButton)Find(shell, "nav.cleanup")).Content);
        }
        Check("troca de idioma ao vivo", titles.SequenceEqual(Strings.All["nav.cleanup"]), string.Join(" / ", titles));
        Check("idioma lembrado", Settings.LoadLanguage(shell.Data.Env) == "de", Settings.LoadLanguage(shell.Data.Env));
        await Language(shell, "pt-BR");
        shell.Close();
    }

    /// <summary>Todas as acoes pela interface, com o motor de verdade, dentro da pasta de teste.</summary>
    static async Task Flows(string temp)
    {
        var sandbox = Path.Combine(temp, "fluxos");
        var data = Data.Sandboxed(sandbox);
        sandbox = data.Sandbox!;
        string Put(string relative, string content = "conteudo")
        {
            var path = Path.Combine(sandbox, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }
        var cached = new[] { Put(@"caches\temp\a.tmp", "12345"), Put(@"caches\temp\b\c.tmp", "123") };
        var repoFile = Put(@"caches\temp\projeto\main.cs", "1234567");
        Put(@"caches\temp\projeto\.git", "gitdir: x");
        var loose = new[] { Put(@"bagunca\foto.jpg"), Put(@"bagunca\nota.pdf"), Put(@"bagunca\sem.xyz") };
        var shell = await Open(data);

        async Task Confirm()
        {
            await Until(() => shell.DialogOpen, "dialogo");
            await Click(shell, "go");
            await Until(() => !shell.Busy, "operacao");
            await Settle(shell);
        }

        // Limpeza: previa -> quarentena -> restaurar -> quarentena -> excluir.
        await Go(shell, "cleanup");
        await Click(shell, "cl.skipped");
        await Until(() => shell.DialogOpen, "pulados");
        Check("limpeza: mostra a pasta git pulada", Texts((DependencyObject)shell.Content).Any(t => t.EndsWith(@"caches\temp\projeto")) && Texts((DependencyObject)shell.Content).Contains(Loc.T("r.repositorio git")));
        Measured(shell, "pastas puladas");
        await Click(shell, "keep");
        await Click(shell, "cl.move");
        await Until(() => shell.DialogOpen, "dialogo");
        Check("limpeza: avisa que o mesmo disco nao libera espaco e o tamanho da quarentena", Texts((DependencyObject)shell.Content).Any(t => t.Contains(Loc.T("q.same", sandbox, Loc.Bytes(0)))));
        Measured(shell, "confirmacao com aviso de mesmo disco");
        await Click(shell, "keep");
        Check("limpeza: Manter nao move nada", cached.All(File.Exists));
        await Click(shell, "cl.move");
        await Confirm();
        Check("limpeza: caches foram para a quarentena", !cached.Any(File.Exists) && Directory.Exists(Path.Combine(sandbox, Env.QuarantineName)));
        Check("limpeza: repositorio fica e o resumo diz que o espaco nao voltou", File.Exists(repoFile) && shell.Current.Notice!.Text().EndsWith(Loc.T("q.stayed", Loc.Bytes(8))), shell.Current.Notice!.Text());
        Check("limpeza: reanalise zera o medidor", MainListOrNull(shell) is null && shell.Current.Notice is { Failed: false });
        await Click(shell, "cl.quarantine");
        // Regressao f6fa151: a quarentena abre com o primeiro lote marcado e as acoes ja ligadas.
        Check("limpeza: quarentena abre com o lote marcado", MainList(shell).SelectedIndex == 0 && Find(shell, "cl.delete") is Button { IsEnabled: true });
        MainList(shell).SelectedIndex = 0;
        await Click(shell, "cl.restore");
        await Confirm();
        Check("limpeza: restaurar devolve", cached.All(File.Exists));
        await Click(shell, "cl.caches");
        await Click(shell, "analyze");
        await Settle(shell);
        await Click(shell, "cl.move");
        await Confirm();
        await Click(shell, "cl.quarantine");
        MainList(shell).SelectedIndex = 0;
        var lote = ((Row)MainList(shell).SelectedItem).Title;
        await Click(shell, "cl.delete");
        await Until(() => shell.DialogOpen, "confirmacao de exclusao");
        // Regressao dd39b75: o lote vem num paragrafo proprio, depois de uma linha em branco, sem estourar o dialogo.
        Check("limpeza: confirmacao de exclusao mostra o lote em paragrafo proprio", Texts((DependencyObject)shell.Content).Any(t => t.Length > lote.Length + 2 && t.EndsWith("\n\n" + lote)), lote);
        Measured(shell, "confirmacao de exclusao do lote");
        await Confirm();
        Check("limpeza: exclusao definitiva", !cached.Any(File.Exists) && new Batches(data.Env).List([sandbox]).All(b => b.Count == 0));

        // Voltar a tela reanalisa; a confirmacao nunca usa numero velho.
        var late = Put(Path.Combine("caches", "temp", "tarde.tmp"), "1");
        await Go(shell, "overview");
        await Go(shell, "cleanup");
        await Click(shell, "cl.caches");
        Check("limpeza: voltar a tela reanalisa", MainListOrNull(shell)?.Items.Count == 1);
        File.Delete(late);

        // Fechar no meio de uma operacao espera ela terminar.
        var other = await Open(Data.Sandboxed(Path.Combine(temp, "fechar")));
        var running = other.BeginOperation()!;
        other.Close();
        await Until(() => other.DialogOpen, "confirmar fechar");
        await Click(other, "go");
        Check("fechar no meio: cancela e espera", running.IsCancellationRequested && other.IsVisible);
        other.Close();
        await Idle();
        Check("fechar de novo continua esperando", other.IsVisible && !other.DialogOpen);
        other.EndOperation();
        await Until(() => !other.IsVisible, "fechar apos a operacao");
        Check("fecha quando a operacao termina", !other.IsVisible);

        // Cache desmarcado continua desmarcado ao redesenhar (aviso, idioma, aba, voltar a tela).
        Put(Path.Combine("caches", "temp", "x.tmp"), "1");
        Put(Path.Combine("caches", "outro", "y.tmp"), "22");
        await Go(shell, "cleanup");
        await Click(shell, "cl.caches");
        MainList(shell).SelectedItems.RemoveAt(0);
        string Marked() => string.Join(",", MainList(shell).SelectedItems.Cast<Row>().Select(r => ((CachePreview)r.Tag!).Def.Id));
        var kept = Marked();
        shell.Current.Notice = new(() => "x");
        shell.Current.Render();
        await Idle();
        await Click(shell, "dismiss");
        await Language(shell, "en");
        await Idle();
        await Click(shell, "cl.quarantine");
        await Click(shell, "cl.caches");
        await Go(shell, "overview");
        await Go(shell, "cleanup");
        await Language(shell, "pt-BR");
        await Idle();
        Check("limpeza: cache desmarcado continua desmarcado", MainList(shell).SelectedItems.Count == 1 && Marked() == kept, $"{kept} -> {Marked()}");
        Directory.Delete(Path.Combine(sandbox, "caches", "outro"), true);
        File.Delete(Path.Combine(sandbox, "caches", "temp", "x.tmp"));

        // Visao geral atualiza ao voltar.
        var reads = 0;
        var disks = data.Disks;
        data.Disks = () => { reads++; return disks(); };
        await Go(shell, "overview");
        await Go(shell, "cleanup");
        await Go(shell, "overview");
        Check("visao geral atualiza ao voltar", reads == 2, reads.ToString());
        data.Disks = disks;

        // Escolher outra pasta e cancelar nao mostra o plano da anterior.
        await Go(shell, "organize");
        await ((OrganizeScreen)shell.Current).Choose(Path.Combine(sandbox, "bagunca"));
        await Settle(shell);
        Check("organizar: plano da primeira pasta", MainListOrNull(shell) is not null);
        Put(Path.Combine("outra", "z.jpg"));
        var rules = data.Rules;
        using (var gate = new ManualResetEventSlim())
        {
            data.Rules = () => { gate.Wait(); return rules(); };
            var choosing = ((OrganizeScreen)shell.Current).Choose(Path.Combine(sandbox, "outra"));
            await Idle();
            await Click(shell, "cancel");
            await choosing;
            await Settle(shell);
            var move = Shell.Find((DependencyObject)shell.Content, "or.move");
            Check("organizar: cancelar nao deixa o plano antigo", MainListOrNull(shell) is null && move is null);
            gate.Set();
        }
        data.Rules = rules;

        // Cancelado nao vira "Concluido", nos cinco idiomas.
        foreach (var language in Loc.Languages)
        {
            Loc.Set(language);
            var stopped = Screen.Summary(new OpResult("", 1, 10, [], Cancelled: true)).Text();
            Check("resumo de cancelado " + language, stopped != Screen.Summary(new OpResult("", 1, 10, [])).Text() && stopped.StartsWith(Loc.T("stopped", "1", Loc.Bytes(10))[..8]), stopped);
        }
        Loc.Set("pt-BR");

        // Gravacao interrompida mostra o que foi gravado e a pasta, nao "destino recusado".
        var sample = new DeletedFile(1, "a.jpg", "", 1, 0, DateTime.UtcNow, null, [], Recoverability.Good);
        var report = RecoveryScreen.Report(new RecoverResult(@"X:\destino", [new(sample, Recoverability.Good, @"X:\destino\a.jpg")], Error: "disco cheio"));
        Check("recuperacao: parou no meio mostra gravados e pasta", report.Failed && report.Text().Contains(@"X:\destino") && report.Text().Contains(Loc.Reason("disco cheio")) && !report.Text().Contains(Loc.T("rc.refused", "")[..10]), report.Text());

        // Desinstalar com o app aberto nao remove nada.
        var removed = 0;
        var (appLock, recoveryLock) = (@"Local\vz-teste-app-" + Guid.NewGuid().ToString("N"), @"Local\vz-teste-rec-" + Guid.NewGuid().ToString("N"));
        using (OpLock.Acquire(appLock)) Check("desinstalar: recusa com o app aberto", !Installer.WhenClosed(appLock, recoveryLock, () => removed++) && removed == 0);
        using (OpLock.Acquire(recoveryLock)) Check("desinstalar: recusa com a recuperacao aberta", !Installer.WhenClosed(appLock, recoveryLock, () => removed++) && removed == 0);
        Check("desinstalar: segue com tudo fechado", Installer.WhenClosed(appLock, recoveryLock, () => removed++) && removed == 1);

        // Antes de elevar: confirmacao, com aviso so se a pasta do exe aceita escrita sem admin. Nada e elevado aqui.
        await Go(shell, "recovery");
        // Pasta que nao existe faz o papel de nao gravavel (System32 seria gravavel num terminal de admin).
        foreach (var language in Loc.Languages)
        foreach (var (folder, warns) in new[] { (sandbox, true), (Path.Combine(sandbox, "nao-existe"), false) })
        {
            Loc.Set(language);
            var ask = ((RecoveryScreen)shell.Current).ConfirmElevation(folder);
            await Idle();
            await Idle();
            var shown = Texts((DependencyObject)shell.Content).Any(t => t.Contains(Loc.T("rc.writable")));
            Check($"elevar: aviso de pasta gravavel = {warns} ({language})", shell.DialogOpen && shown == warns);
            Measured(shell, $"dialogo elevar {warns} {language}");
            await Click(shell, "keep");
            Check("elevar: Manter nao eleva " + language, !await ask);
        }
        Loc.Set("pt-BR");

        // Organizar e desfazer.
        await Go(shell, "organize");
        await ((OrganizeScreen)shell.Current).Choose(Path.Combine(sandbox, "bagunca"));
        await Settle(shell);
        await Click(shell, "or.move");
        await Confirm();
        Check("organizar: move por categoria", File.Exists(Path.Combine(sandbox, @"bagunca\Imagens\foto.jpg")) && File.Exists(Path.Combine(sandbox, @"bagunca\Documentos\nota.pdf")) && File.Exists(loose[2]));
        await Click(shell, "or.history");
        MainList(shell).SelectedIndex = 0;
        await Click(shell, "or.undo");
        await Confirm();
        Check("organizar: desfazer volta tudo", loose.All(File.Exists) && !Directory.Exists(Path.Combine(sandbox, @"bagunca\Imagens")));
        await Click(shell, "or.plan");
        await ((OrganizeScreen)shell.Current).Choose(temp);
        await Settle(shell);
        Check("organizar: pasta fora do teste bloqueada", MainListOrNull(shell) is null && Shell.Find((DependencyObject)shell.Content, "or.move") is null);

        // Lixeira (falsa, dentro da pasta de teste).
        void Binned(string id, string original, string content)
        {
            Put($@"lixeira\$R{id}", content);
            var name = System.Text.Encoding.Unicode.GetBytes(original + "\0");
            using var info = new BinaryWriter(File.Create(Path.Combine(sandbox, "lixeira", "$I" + id)));
            info.Write(2L);
            info.Write((long)content.Length);
            info.Write(DateTime.UtcNow.ToFileTimeUtc());
            info.Write(original.Length + 1);
            info.Write(name);
        }
        var original = Path.Combine(sandbox, @"voltou\a.txt");
        Binned("AAA.txt", original, "um");
        Binned("BBB.txt", Path.Combine(sandbox, @"voltou\b.txt"), "dois");
        Binned("CCC.txt", Path.Combine(temp, "fora-do-teste.txt"), "nao aparece");
        await Go(shell, "recycle");
        Check("lixeira: destino fora do teste nao aparece", MainList(shell).Items.Count == 2);
        MainList(shell).SelectedItems.Add(MainList(shell).Items.Cast<Row>().Single(r => r.Title == "a.txt"));
        await Click(shell, "rb.restore");
        await Confirm();
        Check("lixeira: restaurar", File.Exists(original) && MainList(shell).Items.Count == 1);
        await Click(shell, "rb.empty_all");
        await Confirm();
        Check("lixeira: progresso real", shell.Current.LastStep == 1, shell.Current.LastStep.ToString());
        Check("lixeira: esvaziar apaga so os listados", !File.Exists(Path.Combine(sandbox, @"lixeira\$RBBB.txt")) && File.Exists(Path.Combine(sandbox, @"lixeira\$RCCC.txt")));

        // Armazenamento, programas, recuperacao desligada, atividade.
        await Go(shell, "storage");
        await ((StorageScreen)shell.Current).Scan(sandbox);
        await Settle(shell);
        MainList(shell).SelectedIndex = 0;
        var top = MainList(shell).Items.Count;
        await Click(shell, "st.enter");
        Check("armazenamento: entrar e subir", Shell.Find((DependencyObject)shell.Content, "st.up") is not null);
        await Click(shell, "st.up");
        Check("armazenamento: volta ao nivel de cima", MainList(shell).Items.Count == top);

        data.Programs = () => Task.FromResult<IReadOnlyList<InstalledProgram>>([new("Programa", "1", null, null, null, "x.exe", "k")]);
        await Go(shell, "programs");
        MainList(shell).SelectedIndex = 0;
        await Idle();
        Check("modo de teste: desinstalar desligado", Shell.Find((DependencyObject)shell.Content, "pg.uninstall") is null);
        await Go(shell, "recovery");
        Check("modo de teste: elevar desligado", Shell.Find((DependencyObject)shell.Content, "rc.elevate") is null);
        await Go(shell, "activity");
        Check("atividade registra o que foi feito", MainList(shell).Items.Count >= 6, MainList(shell).Items.Count.ToString());
        await Go(shell, "overview");
        await Go(shell, "performance");
        Check("desempenho: memoria e processos reais (somente leitura)", MainList(shell).Items.Count > 5);
        shell.Close();

        // Recuperacao pela interface sobre uma imagem NTFS (sem volume real, sem admin).
        var rec = Data.Sandboxed(Path.Combine(temp, "recuperar"));
        var image = NtfsImage.Build();
        rec.OpenRecovery = _ => new RecoverySession(rec.Env, () => new MemoryStream(image), 1, []);
        rec.Disks = () => [new("X:\\", "Imagem", "NTFS", DriveType.Fixed, 1 << 20, 1 << 19)];
        shell = await Open(rec, StartMode.Recovery);
        await Click(shell, "scan.X:\\");
        await Until(() => shell.DialogOpen, "aviso TRIM");
        await Click(shell, "go");
        await Settle(shell);
        var found = MainList(shell).Items.Count;
        Check("recuperacao: varre a imagem", found > 0, found.ToString());
        MainList(shell).SelectAll();
        await Click(shell, "rc.recover");
        await Until(() => shell.DialogOpen, "seletor");
        await Click(shell, "go");
        await Until(() => !shell.Busy && !shell.DialogOpen, "recuperar");
        await Settle(shell);
        var written = Directory.Exists(Path.Combine(rec.Sandbox!, RecoverySession.FolderName))
            ? Directory.GetFiles(Path.Combine(rec.Sandbox!, RecoverySession.FolderName), "*", SearchOption.AllDirectories).Length : 0;
        Check("recuperacao: grava em pasta nova no destino", written > 0 && shell.Current.Notice is { Failed: false }, $"{written} arquivos; {shell.Current.Notice?.Text()}");
        shell.Close();
    }

    static IEnumerable<string> Texts(DependencyObject node)
    {
        if (node is TextBlock t) yield return t.Text;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var text in Texts(VisualTreeHelper.GetChild(node, i))) yield return text;
    }

    static ListBox? MainListOrNull(Shell shell) => Shell.Find((DependencyObject)shell.Content, "list") as ListBox;

    /// <summary>Regressao 4.6.0: Versoes duplicadas de projetos/softwares, backups de IA, comparacao e quarentena reversivel.</summary>
    static async Task VersionsAndStaleV46Checks(string temp)
    {
        Loc.Set("pt-BR");
        AppTheme.Apply(false);
        var data = Fakes.Make(Path.Combine(temp, "versoes-v46"), "normal");
        var ws = Path.Combine(data.Sandbox!, "projetos");
        Directory.CreateDirectory(Path.Combine(ws, "VazanteApp"));
        Directory.CreateDirectory(Path.Combine(ws, "VazanteApp-backup-antigo"));
        var oldUtc = DateTime.UtcNow.AddDays(-90);
        var newUtc = DateTime.UtcNow.AddDays(-1);
        var keptFile = Path.Combine(ws, "VazanteApp", "app.ts");
        var oldFile = Path.Combine(ws, "VazanteApp-backup-antigo", "app.ts");
        File.WriteAllText(keptFile, new string('a', 4096));
        File.WriteAllText(oldFile, new string('b', 4096));
        File.SetLastWriteTimeUtc(keptFile, newUtc);
        File.SetLastWriteTimeUtc(oldFile, oldUtc);
        Directory.SetLastWriteTimeUtc(Path.Combine(ws, "VazanteApp-backup-antigo"), oldUtc);

        var oldInst = Path.Combine(ws, "Editor-1.0.0.zip");
        var newInst = Path.Combine(ws, "Editor-2.0.0.zip");
        File.WriteAllText(oldInst, new string('x', 4096));
        File.WriteAllText(newInst, new string('y', 4096));
        File.SetLastWriteTimeUtc(oldInst, oldUtc);
        File.SetLastWriteTimeUtc(newInst, newUtc);

        var oldDump = Path.Combine(ws, "relatorio-velho.bak");
        File.WriteAllText(oldDump, new string('d', 4096));
        File.SetLastWriteTimeUtc(oldDump, oldUtc);

        data.ScanStale = (root, opts, prog, ct) =>
            VersionAndStaleScanner.ScanAsync(root, opts with { MinStaleFileBytes = 2_048, MinBuildBytes = 2_048, MinInstallerBytes = 1_024 }, prog, ct);

        var shell = await Open(data);
        await Go(shell, "cleanup");
        await Click(shell, "cl.versions");
        Check("versoes 4.6: exibe estado inicial com Escolher pasta", Shell.Find((DependencyObject)shell.Content, "cl.ver.pick") is Button);
        Measured(shell, "4.6.0 versoes vazio");

        var cl = (CleanupScreen)shell.Current;
        await cl.ScanStaleFolderAsync(ws);
        await Settle(shell);

        var list = MainList(shell);
        Check("versoes 4.6: encontra duplicata de projeto, instalador e arquivo velho", list.Items.Count == 3, list.Items.Count.ToString());
        Check("versoes 4.6: nenhum item vem pre-marcado por seguranca", list.SelectedItems.Count == 0);
        Measured(shell, "4.6.0 versoes lista pt-BR 1280x800");
        Shot(shell, "v460-versoes-antigos");

        // Valida layout em alemao 1024x640 (textos mais longos)
        await Language(shell, "de");
        await Resize(shell, 1024, 640);
        Measured(shell, "4.6.0 versoes lista de 1024x640");
        await Language(shell, "pt-BR");
        await Resize(shell, 1280, 800);

        // Abre modal Comparar no projeto duplicado e confirma que mostra a versao mantida
        list = MainList(shell);
        var dupRow = list.Items.Cast<Row>().Single(r => r.Title == "VazanteApp-backup-antigo");
        list.SelectedItems.Add(dupRow);
        await Idle();
        var cmpTask = cl.InspectStaleFocusedAsync();
        await Until(() => shell.DialogOpen, "modal comparar versoes");
        var cmpTexts = Texts((DependencyObject)shell.Content).ToList();
        Check("versoes 4.6: modal comparar exibe versao mantida intacta", cmpTexts.Any(t => t.Contains("VazanteApp")));
        Measured(shell, "4.6.0 modal comparar versoes");
        Shot(shell, "v460-comparar-modal");
        await Click(shell, "keep");
        await cmpTask;
        await Idle();

        // Envia copia antiga para Quarentena reversivel e valida que versao recente permanece intacta
        list = MainList(shell);
        list.UnselectAll();
        list.SelectedItems.Add(list.Items.Cast<Row>().Single(r => r.Title == "VazanteApp-backup-antigo"));
        await Idle();
        await Click(shell, "cl.ver.move");
        await Until(() => shell.DialogOpen, "confirmar quarentena versoes");
        await Click(shell, "go");
        await Until(() => !shell.Busy && !shell.DialogOpen, "concluir quarentena versoes");
        await Settle(shell);
        Check("versoes 4.6: quarentena remove copia antiga e preserva versao recente",
            !Directory.Exists(Path.Combine(ws, "VazanteApp-backup-antigo")) && File.Exists(keptFile));

        shell.Close();
    }

    /// <summary>Regressao 4.7.0: Cards modernos de unidades (SD Card primeiro), modos de varredura e retorno para Unidades.</summary>
    static async Task RecoveryDrivesV47Checks(string temp)
    {
        Loc.Set("pt-BR");
        AppTheme.Apply(false);
        const long GB = 1L << 30;
        var data = Fakes.Make(Path.Combine(temp, "rec-drives-v47"), "normal");
        data.RecoveryDisks = () =>
        [
            new("C:\\", "Acer Nvme 1", "NTFS", DriveType.Fixed, 610 * GB, 110 * GB),
            new("D:\\", "Acer Nvme 2", "NTFS", DriveType.Fixed, 341 * GB, 225 * GB),
            new("K:\\", "", "exFAT", DriveType.Removable, 119 * GB, 113 * GB),
            new(@"\\.\PhysicalDrive3", "SDXC Reader", "RAW", DriveType.Removable, 64 * GB, 0),
        ];
        data.MtpDevices = () => ["Galaxy S24 Ultra"];

        var rec = await Open(data, StartMode.Recovery);
        await Settle(rec);

        Check("rec 4.7: barra de titulo elevada mostra tema e idioma",
            Find(rec, "theme") is Button && Find(rec, "lang") is Button);
        Check("rec 4.7: tela inicial mostra abas de modo, seletor de formatos, SD Card K:\\, PhysicalDrive3 e aviso MTP",
            Find(rec, "rc.mode.auto") is RadioButton { IsChecked: true }
            && Find(rec, "rc.mode.complete") is RadioButton
            && Find(rec, "rc.fmtfilter") is Button
            && Find(rec, "rc.refresh.drives") is Button
            && Find(rec, "scan.K:\\") is Button
            && Find(rec, @"scan.\\.\PhysicalDrive3") is Button
            && Texts((DependencyObject)rec.Content).Any(t => t.Contains("Galaxy S24 Ultra")));
        Measured(rec, "4.7.0 recuperacao cards unidades pt-BR 1280x800");
        Shot(rec, "v470-recuperacao-unidades");

        await Language(rec, "de");
        await Resize(rec, 1024, 640);
        Measured(rec, "4.7.0 recuperacao cards unidades de 1024x640");
        await Language(rec, "pt-BR");
        await Resize(rec, 1280, 800);

        // 4.8.0 + 4.9.0: Resultados com chips ativos, filtros Data (De/Ate + sem data), Extensao real, Tamanho minimo e inspetor lateral
        var screen = (RecoveryScreen)rec.Current;
        screen.found = Fakes.Deleted(false);
        screen.Render();
        await Idle();
        var list = MainList(rec);
        list.SelectedIndex = 0;
        await Idle();
        Check("rec 4.9: exibe chips ativos, filtros Data/Extensao/Tamanho, resumo de precisao e inspetor lateral",
            Find(rec, "rc.chip.all") is RadioButton
            && Find(rec, "rc.datefilter") is Button
            && Find(rec, "rc.extfilter") is Button
            && Find(rec, "rc.sizefilter") is Button
            && Find(rec, "rc.insp.recover") is Button
            && Texts((DependencyObject)rec.Content).Any(t => t.Contains("% íntegros")));
        Measured(rec, "4.9.0 recuperacao resultados com filtros e inspetor 1280x800");
        Shot(rec, "v490-recuperacao-filtros-vivos");

        // Quando resultados voltam vazios, oferece botao direto Varredura completa + Unidades
        screen.found = [];
        screen.Render();
        await Idle();
        Check("rec 4.7: estado vazio oferece Varredura completa e voltar para Unidades",
            Find(rec, "rc.try.deep") is Button && Find(rec, "rc.back") is Button);
        Measured(rec, "4.7.0 recuperacao vazio com acao completa");

        await Click(rec, "rc.back");
        Check("rec 4.7: botao Unidades volta para os cards de unidades",
            Find(rec, "scan.K:\\") is Button && Find(rec, "rc.mode.auto") is RadioButton);

        rec.Close();
    }
}
