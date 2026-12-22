using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Vazante.Core;

namespace Vazante.App;

/// <summary>Configuracoes do software: temas oficiais, idioma, preferencias de navegacao, dados e atualizacoes.</summary>
internal sealed class SettingsScreen(Shell shell) : Screen(shell)
{
    public override string Id => "settings";
    protected override string? Description => Loc.T("desc.settings");

    protected override UIElement Body()
    {
        var prefs = Settings.LoadPrefs(Data.Env);
        var stack = new StackPanel { MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };

        // 1. Temas do software
        stack.Children.Add(SectionTitle(Loc.T("set.themes")));
        var themeDesc = Ui.Wrap(Loc.T("set.themes.desc"), Ui.Small, "Texto2");
        themeDesc.Margin = new(0, 0, 0, 10);
        stack.Children.Add(themeDesc);

        var themesWrap = new WrapPanel { Margin = new(0, 0, -8, 16) };
        foreach (var id in AppTheme.All)
            themesWrap.Children.Add(ThemeButton(id));
        stack.Children.Add(themesWrap);

        // 2. Idioma
        stack.Children.Add(SectionTitle(Loc.T("set.lang")));
        var langWrap = new WrapPanel { Margin = new(0, 0, -8, 16) };
        string[] langNames = ["Português", "English", "Español", "Français", "Deutsch"];
        for (var i = 0; i < langNames.Length; i++)
        {
            var code = Loc.Languages[i];
            var active = Loc.Language == code;
            langWrap.Children.Add(Ui.Tab("set.lang." + code, langNames[i], "setlang", active, () => Shell.SelectLanguage(code)));
        }
        stack.Children.Add(langWrap);

        // 3. Navegacao e visualizacao
        stack.Children.Add(SectionTitle(Loc.T("set.explorer")));
        var sizeLabel = Ui.Wrap(Loc.T("set.iconsize"), Ui.Small, "Texto2");
        sizeLabel.Margin = new(0, 0, 0, 8);
        stack.Children.Add(sizeLabel);

        var sizeWrap = new WrapPanel { Margin = new(0, 0, -8, 10) };
        foreach (var sz in new[] { IconViewSize.Compact, IconViewSize.Medium, IconViewSize.Large })
        {
            var active = prefs.DefaultIconSize == sz;
            sizeWrap.Children.Add(Ui.Tab("set.size." + sz, Loc.T("view." + sz), "setsize", active, () =>
            {
                if (prefs.DefaultIconSize == sz) return;
                Settings.SavePrefs(Data.Env, prefs with { DefaultIconSize = sz });
                Shell.ApplyPrefsChanged();
                Notice = new(() => Loc.T("set.saved"));
                Render();
            }));
        }
        stack.Children.Add(sizeWrap);

        var showHidden = new CheckBox
        {
            Content = Ui.Wrap(Loc.T("set.hidden"), Ui.Small, "Texto"),
            IsChecked = prefs.ShowHiddenFiles,
            Margin = new(0, 0, 0, 4),
        };
        AutomationProperties.SetAutomationId(showHidden, "set.hidden");
        showHidden.Checked += (_, _) => UpdatePrefs(prefs with { ShowHiddenFiles = true });
        showHidden.Unchecked += (_, _) => UpdatePrefs(prefs with { ShowHiddenFiles = false });
        stack.Children.Add(showHidden);

        var confirmRecycle = new CheckBox
        {
            Content = Ui.Wrap(Loc.T("set.confirm.recycle"), Ui.Small, "Texto"),
            IsChecked = prefs.ConfirmRecycle,
            Margin = new(0, 0, 0, 16),
        };
        AutomationProperties.SetAutomationId(confirmRecycle, "set.confirm.recycle");
        confirmRecycle.Checked += (_, _) => UpdatePrefs(prefs with { ConfirmRecycle = true });
        confirmRecycle.Unchecked += (_, _) => UpdatePrefs(prefs with { ConfirmRecycle = false });
        stack.Children.Add(confirmRecycle);

        // 4. Sistema e dados
        stack.Children.Add(SectionTitle(Loc.T("set.system")));
        var role = Loc.T(Data.Env.Elevated || Data.Env.CanAccessRawVolumes ? "set.role.admin" : "set.role.user");
        var roleLine = Ui.Wrap(Loc.T("set.role", role), Ui.Small, "Texto2");
        roleLine.Margin = new(0, 0, 0, 10);
        stack.Children.Add(roleLine);

        var sysWrap = new WrapPanel { Margin = new(0, 0, -8, 12) };
        var openData = Ui.Button("set.opendata", Loc.T("set.opendata"), () =>
        {
            Directory.CreateDirectory(Data.Env.DataDir);
            Ui.Explore(Data, Data.Env.DataDir);
        }, enabled: Data.Sandbox is null);
        var resetHints = Ui.Button("set.resethints", Loc.T("set.resethints"), () =>
        {
            Settings.ResetHints(Data.Env);
            Notice = new(() => Loc.T("set.hints.done"));
            Render();
        });
        sysWrap.Children.Add(openData);
        sysWrap.Children.Add(resetHints);
        stack.Children.Add(sysWrap);

        // Log temporario de uso e problemas (auto-exclusao 7 dias / max 1 MB + coleta sob demanda de erros do DaVinci)
        var (diagFiles, diagBytes) = Data.Env.Diag.GetFootprint();
        var diagInfo = Ui.Wrap(Loc.T("set.diag.info", Loc.Bytes(diagBytes), Loc.Number(diagFiles)), Ui.Small, "Texto2");
        diagInfo.Margin = new(0, 0, 0, 8);
        stack.Children.Add(diagInfo);

        var diagWrap = new WrapPanel { Margin = new(0, 0, -8, 16) };
        diagWrap.Children.Add(Ui.Button("set.diag.view", Loc.T("set.diag.view"), () => { _ = ShowDiagnosticLogAsync(); }));
        diagWrap.Children.Add(Ui.Button("set.diag.clear", Loc.T("set.diag.clear"), () =>
        {
            Data.Env.Diag.Clear();
            Notice = new(() => Loc.T("set.diag.cleared"));
            Render();
        }, enabled: diagFiles > 0));
        stack.Children.Add(diagWrap);

        // 5. Sobre e atualizacoes
        stack.Children.Add(SectionTitle(Loc.T("set.about")));
        var ver = Ui.MonoLine(Loc.T("set.version", Shell.AppVersion), Ui.Small, "Texto");
        ver.Margin = new(0, 0, 0, 10);
        stack.Children.Add(ver);

        var aboutWrap = new WrapPanel { Margin = new(0, 0, -8, 16) };
        aboutWrap.Children.Add(Ui.Button("set.update", Loc.T("upd.btn"), () => { _ = Shell.CheckForUpdateAsync(); }, "Primario"));
        if (Data.Sandbox is null)
            aboutWrap.Children.Add(Ui.Button("set.github", Loc.T("upd.github"), () => Shell.OpenExternalUrl(AppUpdater.ReleasesPageUrl)));
        stack.Children.Add(aboutWrap);

        return new ScrollViewer
        {
            Content = stack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Padding = new(0, 0, 12, 16),
        };
    }

    void UpdatePrefs(Settings.AppPrefs next)
    {
        Settings.SavePrefs(Data.Env, next);
        Shell.ApplyPrefsChanged();
        Notice = new(() => Loc.T("set.saved"));
        Render();
    }

    internal Task ShowDiagnosticLogAsync()
    {
        var report = Data.Env.Diag.BuildReportText(Shell.AppVersion, max: 80, includeDaVinci: Data.Sandbox is null);
        return Shell.InfoWide(() => Loc.T("set.diag.title"), () =>
        {
            var box = new StackPanel();
            var copy = Ui.Button("set.diag.copy", Loc.T("set.diag.copy"), () =>
            {
                try { Clipboard.SetText(report); Notice = new(() => Loc.T("set.diag.copied")); Render(); }
                catch (System.Runtime.InteropServices.ExternalException) { }
            });
            copy.Margin = new(0, 0, 0, 10);
            box.Children.Add(copy);

            var tb = new TextBox
            {
                Text = report,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = Ui.Mono,
                FontSize = Ui.Small,
                Background = Ui.Brush("Controle"),
                Foreground = Ui.Brush("Texto"),
                BorderBrush = Ui.Brush("Borda"),
                BorderThickness = new(1),
                Padding = new(10),
                MaxHeight = 320,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            AutomationProperties.SetAutomationId(tb, "set.diag.text");
            AutomationProperties.SetName(tb, Loc.T("set.diag.title"));
            box.Children.Add(tb);
            return box;
        });
    }

    static TextBlock SectionTitle(string text)
    {
        var h = Ui.Line(text, Ui.Lead, "Texto", FontWeights.SemiBold);
        h.Margin = new(0, 4, 0, 6);
        return h;
    }

    RadioButton ThemeButton(AppThemeId id)
    {
        var active = AppTheme.Current == id;
        var label = Loc.T("theme." + id);
        var tab = Ui.Tab("set.theme." + id, label, "settheme", active, () =>
        {
            if (AppTheme.Current != id) Shell.SelectTheme(id);
        });
        var (bg, panel, accent) = AppTheme.Swatch(id);

        var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
        foreach (var hex in new[] { bg, panel, accent })
        {
            dots.Children.Add(new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new(3),
                Margin = new(0, 0, 3, 0),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),
                BorderBrush = Ui.Brush("Borda"),
                BorderThickness = new(1),
            });
        }
        content.Children.Add(dots);
        var txt = Ui.Line(label, Ui.Small, null, active ? FontWeights.SemiBold : FontWeights.Normal);
        txt.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(txt);
        tab.Content = content;
        return tab;
    }
}
