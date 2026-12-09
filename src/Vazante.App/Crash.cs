using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Vazante.Core;

namespace Vazante.App;

internal static partial class CrashLog
{
    // Qualquer caminho (letra de unidade ou UNC) ate o fim do trecho.
    [GeneratedRegex(@"(?i)(\\\\[?.]\\)?([a-z]:|\\\\[^\\\r\n'""]+)\\((?![a-z]:[\\/])[^\r\n'""<>|*?:])*")]
    private static partial Regex Paths();

    public static string Scrub(string text)
    {
        text = Paths().Replace(text, "<caminho>");
        foreach (var personal in new[] { Environment.UserName, Environment.MachineName })
            if (personal.Length > 2) text = text.Replace(personal, "<nome>", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    public static void Write(Env env, Exception e)
    {
        // Elevada nao grava nada: a pasta e do usuario.
        if (env.Elevated) return;
        try
        {
            Directory.CreateDirectory(env.DataDir);
            var path = Path.Combine(env.DataDir, "vazante.log");
            if (new FileInfo(path) is { Exists: true, Length: > 1 << 20 }) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.UtcNow:O} {Scrub(e.ToString())}\n");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }

    public static void Hook(Application app, Env env)
    {
        var showing = false;
        app.DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            Write(env, args.Exception);
            if (showing) return;
            showing = true;
            new Notify(Loc.T("crash.body"), Loc.T("crash.title")).ShowDialog();
            showing = false;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => { if (args.ExceptionObject is Exception e) Write(env, e); };
        TaskScheduler.UnobservedTaskException += (_, args) => { Write(env, args.Exception); args.SetObserved(); };
    }
}

/// <summary>Aviso proprio fora da janela principal (erro inesperado, outra instancia).</summary>
internal sealed class Notify : Window
{
    public Notify(string text, string title = "Vazante")
    {
        Title = title;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Brush("Fundo");
        FontFamily = (FontFamily)Application.Current.Resources["Fonte"];
        FontSize = Ui.Body;
        var mark = Ui.Logo(36);
        mark.HorizontalAlignment = HorizontalAlignment.Left;
        mark.Margin = new(0, 0, 0, 12);
        var heading = Ui.Wrap(title, Ui.Block);
        heading.FontWeight = FontWeights.SemiBold;
        var body = Ui.Wrap(text);
        body.Margin = new(0, 12, 0, 16);
        var ok = Ui.Button("keep", Loc.T("ok"), Close, "Primario");
        ok.IsDefault = ok.IsCancel = true;
        ok.HorizontalAlignment = HorizontalAlignment.Right;
        ok.Margin = new(0);
        var stack = new StackPanel();
        stack.Children.Add(mark);
        stack.Children.Add(heading);
        stack.Children.Add(body);
        stack.Children.Add(ok);
        Content = new Border { BorderBrush = Ui.Brush("BordaControle"), BorderThickness = new(2), Padding = new(24), Child = stack };
        Loaded += (_, _) => { ok.Focus(); Ui.Enter(stack, SystemParameters.ClientAreaAnimation); };
        MouseLeftButtonDown += (_, _) => DragMove();
    }
}
