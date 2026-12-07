using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Vazante.Core;

namespace Vazante.App;

/// <summary>
/// Instalar e desinstalar com a cara do app. So chama o <see cref="Installer"/> (sem argumento ele continua
/// mudo com --silent); as acoes sao injetadas para o teste nunca tocar o perfil real.
/// </summary>
internal sealed class SetupWindow : Window
{
    readonly bool uninstall;
    readonly Func<bool, bool> run;
    readonly Action open;
    readonly string? newer;
    readonly bool animate = SystemParameters.ClientAreaAnimation;
    readonly ContentControl host = new() { Focusable = false };
    string state = "ask";
    bool removeData; // desmarcado por padrao

    /// <summary>0 concluido ou desistiu antes de comecar; 1 falhou; 3 app aberto (nada removido).</summary>
    public int ExitCode { get; private set; }
    /// <summary>Onde registrar a falha (o teste usa uma pasta propria).</summary>
    internal Env? Log { get; init; }

    public static string Version => typeof(SetupWindow).Assembly.GetName().Version!.ToString(3);

    public static SetupWindow Real(bool uninstall)
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Vazante", "Vazante.exe");
        return new(uninstall, data => uninstall ? Installer.Uninstall(data) : Installer.Install(),
            () => Process.Start(exe)?.Dispose(), uninstall ? null : Installer.NewerInstalled());
    }

    public SetupWindow(bool uninstall, Func<bool, bool> run, Action open, string? newer = null)
    {
        (this.uninstall, this.run, this.open, this.newer) = (uninstall, run, open, newer);
        Title = "Vazante";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Width = 560;
        Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Brush("Fundo");
        FontFamily = (FontFamily)Application.Current.Resources["Fonte"];
        FontSize = Ui.Body;
        UseLayoutRounding = true;
        if (Application.GetResourceStream(new Uri("pack://application:,,,/Vazante;component/vazante.ico")) is { } icon) Icon = System.Windows.Media.Imaging.BitmapFrame.Create(icon.Stream);
        Content = new Border { BorderBrush = Ui.Brush("Musgo"), BorderThickness = new(2), Padding = new(32), Child = host };
        MouseLeftButtonDown += (_, _) => DragMove();
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape && state != "busy") Close(); };
        Closing += (_, e) => e.Cancel = state == "busy"; // fechar no meio deixaria a instalacao pela metade
        Show("ask");
    }

    void Show(string next)
    {
        state = next;
        var kind = uninstall ? "un" : "in";
        var mark = Ui.Logo(56);
        mark.HorizontalAlignment = HorizontalAlignment.Left;
        mark.Margin = new(0, 0, 0, 16);
        var title = Ui.Wrap(Loc.T($"setup.{kind}.{next}"), Ui.Block);
        title.FontWeight = FontWeights.ExtraBold;
        var body = Ui.Wrap(next switch
        {
            "ask" => newer is null ? Loc.T($"setup.{kind}.body", Version) : Loc.T("setup.in.newer", Version, newer),
            "done" => Loc.T($"setup.{kind}.donebody"),
            "error" => Loc.T("setup.errorbody"),
            "open" => Loc.T(uninstall ? "uninstall.open" : "install.open"),
            _ => Loc.T("setup.wait"),
        }, Ui.Body, "Texto2");
        body.Margin = new(0, 8, 0, 0);

        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 0, -8, -8) };
        if (next == "ask")
        {
            actions.Children.Add(Ui.Button("setup.cancel", Loc.T(uninstall ? "keep" : "cancel"), Close));
            // Versao mais nova instalada: so da para fechar.
            if (newer is null) actions.Children.Add(Ui.Button("setup.go", Loc.T($"setup.{kind}.go"), () => { _ = Run(); }, "Primario"));
        }
        else if (next is "error" or "open")
        {
            actions.Children.Add(Ui.Button("setup.cancel", Loc.T("win.close"), Close));
            actions.Children.Add(Ui.Button("setup.go", Loc.T("retry"), () => { _ = Run(); }, "Primario"));
        }
        else if (next == "done" && !uninstall)
        {
            actions.Children.Add(Ui.Button("setup.cancel", Loc.T("win.close"), Close));
            actions.Children.Add(Ui.Button("setup.go", Loc.T("setup.launch"), () => { open(); Close(); }, "Primario"));
        }

        var top = new StackPanel();
        top.Children.Add(mark);
        top.Children.Add(title);
        top.Children.Add(body);
        if (next == "ask" && uninstall)
        {
            var data = new CheckBox { Content = Ui.Wrap(Loc.T("setup.un.data")), IsChecked = removeData, Margin = new(0, 24, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetAutomationId(data, "setup.data");
            System.Windows.Automation.AutomationProperties.SetName(data, Loc.T("setup.un.data"));
            data.Click += (_, _) => removeData = data.IsChecked == true;
            top.Children.Add(data);
        }
        if (next == "busy")
        {
            var bar = new ProgressBar { IsIndeterminate = animate, Margin = new(0, 24, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(bar, Loc.T("setup.wait"));
            top.Children.Add(bar);
        }

        var languages = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        if (next == "ask")
            foreach (var language in Loc.Languages)
                languages.Children.Add(Ui.Tab("lang." + language, language.Split('-')[0].ToUpperInvariant(), "setuplang", Loc.Language == language,
                    () => Dispatcher.BeginInvoke(() => { Loc.Set(language); Show("ask"); }), "Idioma"));

        var footer = new Grid();
        footer.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new());
        footer.Children.Add(languages);
        Grid.SetColumn(actions, 1);
        footer.Children.Add(actions);
        host.Content = Ui.Fill(footer.Dock(Dock.Bottom), top);
        Ui.Enter(top, animate);
    }

    // Fora da thread da tela, para a barra continuar andando; STA porque o atalho usa COM.
    static Task<bool> OffScreen(Func<bool> work)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception e) { done.SetException(e); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    internal async Task Run()
    {
        if (state == "busy") return;
        Show("busy");
        try
        {
            var data = removeData;
            if (!await OffScreen(() => run(data)))
            {
                ExitCode = 3;
                Show("open");
                return;
            }
            ExitCode = 0;
            Show("done");
            if (!uninstall) return;
            // A remocao dos arquivos espera este processo sair: fecha sozinho depois da despedida.
            await Task.Delay(1500);
            Close();
        }
        catch (Exception e)
        {
            ExitCode = 1;
            CrashLog.Write(Log ?? KnownLocations.Env(), e);
            Show("error");
        }
    }
}
