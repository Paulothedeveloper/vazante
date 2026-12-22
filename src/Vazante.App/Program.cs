using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Vazante.Core;

namespace Vazante.App;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var sandbox = Environment.GetEnvironmentVariable(Data.SandboxVar);
        if (args.Length >= 3 && args[0] == DeepUninstall.ElevatedCleanArg)
        {
            if (!string.IsNullOrWhiteSpace(sandbox)) return 2;
            return DeepUninstall.ExecuteElevatedPlan(args[1], args[2]);
        }
        if (args.Length >= 3 && args[0] == FileOps.ElevatedDeleteArg)
        {
            if (!string.IsNullOrWhiteSpace(sandbox)) return 2;
            return FileOps.ExecuteElevatedDelete(args[1], args[2]);
        }
        if (args.Contains("--install") || args.Contains("--uninstall"))
        {
            // Instalar e remover mexem no perfil real: recusado no modo de teste.
            if (!string.IsNullOrWhiteSpace(sandbox)) return 2;
            try
            {
                if (!args.Contains("--silent"))
                {
                    var setupApp = CreateApplication();
                    var env = KnownLocations.Env();
                    Loc.Set(Settings.LoadLanguage(env));
                    AppTheme.Apply(Settings.LoadThemeId(env), notify: false);
                    CrashLog.Hook(setupApp, env);
                    var window = SetupWindow.Real(args.Contains("--uninstall"));
                    setupApp.Run(window);
                    return window.ExitCode;
                }
                // Mudo: nunca apaga dados. 3 = app aberto, nada mudou; 1 = falha ou downgrade (detalhe no registro).
                var ok = args.Contains("--install") ? Installer.Install() : Installer.Uninstall();
                if (!ok) CrashLog.Write(KnownLocations.Env(), new InvalidOperationException("Vazante aberto: nada foi alterado"));
                return ok ? 0 : 3;
            }
            catch (Exception e)
            {
                CrashLog.Write(KnownLocations.Env(), e);
                return 1;
            }
        }

        // Quando instalado no perfil do usuario, abre direto como Administrador em janela unica (--modo-completo),
        // evitando ter de clicar em "Abrir como administrador" na Recuperacao toda vez. Se o UAC for recusado, abre normal.
        var isElevated = Startup.IsElevated();
        if (string.IsNullOrWhiteSpace(sandbox) && !isElevated
            && !args.Contains(Startup.ElevatedArg) && !args.Contains(Startup.RecoveryArg)
            && (Installer.IsInstalledExecution() || args.Contains(Startup.FullAdminArg))
            && Environment.ProcessPath is { Length: > 0 } selfExe
            && Startup.FullAdminElevationRequest(selfExe, args) is { } adminReq)
        {
            try
            {
                using var p = System.Diagnostics.Process.Start(adminReq);
                if (p is not null) return 0;
            }
            catch (System.ComponentModel.Win32Exception) { }
        }

        NoThrottling();
        // Marca na tela enquanto a janela e montada; some com fade quando ela pinta.
        new SplashScreen("splash.png").Show(autoClose: true);
        var fullAdmin = string.IsNullOrWhiteSpace(sandbox) && isElevated && args.Contains(Startup.FullAdminArg);
        var data = string.IsNullOrWhiteSpace(sandbox) ? Data.Real(fullAdmin) : Data.Sandboxed(sandbox);
        var mode = Startup.Decide(fullAdmin ? true : data.Env.Elevated, args);
        var app = CreateApplication();
        Loc.Set(Settings.LoadLanguage(data.Env));
        AppTheme.Apply(Settings.LoadThemeId(data.Env), notify: false);
        CrashLog.Hook(app, data.Env);
        if (string.IsNullOrWhiteSpace(sandbox))
        {
            data.Env.Diag.Prune();
            data.Env.Diag.Write("info", "vazante", $"inicio v{SetupWindow.Version} admin={fullAdmin}");
        }

        // A elevada nao disputa a trava da comum (seria barrada por ela).
        var name = (mode == StartMode.Normal ? OpLock.App : OpLock.Recovery) + data.MutexSuffix;
        using var single = OpLock.TryAcquire(name);
        var signalName = name + "-mostrar";
        if (single is null)
        {
            if (EventWaitHandle.TryOpenExisting(signalName, out var existing))
                using (existing) existing.Set();
            else
                new Notify(Loc.T("other.instance")).ShowDialog();
            return 0;
        }

        var shell = new Shell(data, mode, args);
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, signalName);
        var wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => shell.Dispatcher.BeginInvoke(() =>
        {
            if (shell.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(shell);
            shell.Activate();
        }), null, -1, false);
        shell.ContentRendered += async (_, _) => await shell.StartAsync();
        app.Run(shell);
        wait.Unregister(null);
        return 0;
    }

    // Windows 11 poe processo sem foco em EcoQoS e a varredura em segundo plano rasteja. Falha em Windows antigo e ignorada.
    internal static bool NoThrottling()
    {
        var state = new PowerThrottling(1, 1, 0); // versao 1, controla EXECUTION_SPEED, desligado
        return SetProcessInformation(GetCurrentProcess(), 4 /* ProcessPowerThrottling */, ref state, 12);
    }

    [StructLayout(LayoutKind.Sequential)]
    record struct PowerThrottling(uint Version, uint ControlMask, uint StateMask);

    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PowerThrottling info, int size);

    public static Application CreateApplication()
    {
        var app = Application.Current ?? new Application();
        var theme = new ResourceDictionary { Source = new Uri("pack://application:,,,/Vazante;component/Theme.xaml") };
        // Congela brushes e geometrias uma vez: menos memoria e render mais leve em PCs fracos.
        foreach (var value in theme.Values)
            if (value is System.Windows.Freezable f && f.CanFreeze && !f.IsFrozen) f.Freeze();
        app.Resources.MergedDictionaries.Add(theme);
        AppTheme.Apply(AppTheme.Current, notify: false);
        return app;
    }
}

internal static class Settings
{
    static string File_(Env env) => Path.Combine(env.DataDir, "idioma.txt");

    public static string LoadLanguage(Env env)
    {
        try
        {
            if (File.Exists(File_(env))) return File.ReadAllText(File_(env)).Trim() is { Length: >= 2 } saved ? saved : "en";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return System.Globalization.CultureInfo.CurrentUICulture.Name is { Length: >= 2 } system ? system : "en";
    }

    public static bool HasLanguage(Env env) => File.Exists(File_(env));

    static string Hints(Env env) => Path.Combine(env.DataDir, "dicas.txt");

    public static bool HintSeen(Env env, string area)
    {
        try { return File.Exists(Hints(env)) && File.ReadAllLines(Hints(env)).Contains(area); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    public static void SeeHint(Env env, string area)
    {
        if (env.Elevated) return;
        try
        {
            Directory.CreateDirectory(env.DataDir);
            File.AppendAllText(Hints(env), area + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static void SaveLanguage(Env env, string language)
    {
        // Instancia elevada nao escreve em pasta do usuario.
        if (env.Elevated) return;
        try
        {
            Directory.CreateDirectory(env.DataDir);
            File.WriteAllText(File_(env), language);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string ThemeFile(Env env) => Path.Combine(env.DataDir, "tema.txt");

    public static AppThemeId LoadThemeId(Env env)
    {
        try { return File.Exists(ThemeFile(env)) ? AppTheme.Parse(File.ReadAllText(ThemeFile(env))) : AppThemeId.Dark; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return AppThemeId.Dark; }
    }

    public static bool LoadTheme(Env env) => LoadThemeId(env) is AppThemeId.Light or AppThemeId.Paper;

    public static void SaveThemeId(Env env, AppThemeId id)
    {
        if (env.Elevated) return;
        try
        {
            Directory.CreateDirectory(env.DataDir);
            File.WriteAllText(ThemeFile(env), AppTheme.Serialize(id));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static void SaveTheme(Env env, bool light) =>
        SaveThemeId(env, light ? AppThemeId.Light : AppThemeId.Dark);

    public sealed record AppPrefs(IconViewSize DefaultIconSize = IconViewSize.Compact, bool ShowHiddenFiles = false, bool ConfirmRecycle = true);

    static string PrefsFile(Env env) => Path.Combine(env.DataDir, "preferencias.json");

    public static AppPrefs LoadPrefs(Env env)
    {
        try
        {
            if (File.Exists(PrefsFile(env)))
                return System.Text.Json.JsonSerializer.Deserialize<AppPrefs>(File.ReadAllText(PrefsFile(env))) ?? new AppPrefs();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        return new AppPrefs();
    }

    public static void SavePrefs(Env env, AppPrefs prefs)
    {
        if (env.Elevated) return;
        try
        {
            Directory.CreateDirectory(env.DataDir);
            File.WriteAllText(PrefsFile(env), System.Text.Json.JsonSerializer.Serialize(prefs));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static void ResetHints(Env env)
    {
        if (env.Elevated) return;
        try { if (File.Exists(Hints(env))) File.Delete(Hints(env)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
