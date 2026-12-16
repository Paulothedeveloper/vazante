using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vazante.Core;

namespace Vazante.App;

internal sealed class RecoveryScreen(Shell shell) : Screen(shell)
{
    public override string Id => "recovery";

    static readonly string[] SupportedFormats = ["NTFS", "exFAT", "FAT32", "RAW"];
    static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".heic", ".heif", ".svg", ".psd", ".tif", ".tiff", ".cr2", ".cr3", ".nef", ".arw", ".dng", ".orf", ".rw2", ".raf" };
    static readonly HashSet<string> PreviewImageExts = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp" };
    static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".avi", ".mov", ".m4v", ".3gp", ".wmv", ".webm", ".ts", ".mts" };
    static readonly HashSet<string> DocExts = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".txt", ".md", ".csv", ".rtf", ".sqlite", ".db", ".json", ".xml" };
    static readonly HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase) { ".txt", ".md", ".json", ".xml", ".csv", ".log", ".ini", ".cfg", ".reg", ".cs", ".js", ".ts", ".py", ".html", ".css" };
    static readonly HashSet<string> ProgramExts = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".msix", ".appx", ".apk", ".dll", ".bat", ".cmd", ".ps1" };
    static readonly HashSet<string> ArchiveExts = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".7z", ".rar", ".tar", ".gz", ".iso" };
    static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".wav", ".flac", ".aac", ".m4a", ".ogg" };

    static readonly (string Id, string Key)[] Categories =
    [
        ("", "filter.all"),
        ("images", "kind.images"),
        ("videos", "kind.videos"),
        ("documents", "kind.documents"),
        ("programs", "kind.programs"),
        ("archives", "kind.archives"),
        ("audio", "kind.audio"),
        ("other", "kind.other"),
    ];

    internal RecoverySession? session;
    internal IReadOnlyList<DeletedFile>? found;
    IReadOnlyList<Disk> volumes = [];
    bool volumesRead;
    char? activeDrive;
    string filter = "";
    string categoryFilter = "";
    Recoverability? stateFilter;

    public override void Shown()
    {
        if (Shell.Mode == StartMode.Recovery && !volumesRead && !Loading) _ = ReadVolumes();
    }

    Task ReadVolumes() => Load(ct => Task.Run(Data.RecoveryDisks, ct), disks =>
    {
        volumesRead = true;
        volumes = disks.Where(d => SupportedFormats.Any(f => d.Format.Equals(f, StringComparison.OrdinalIgnoreCase))).ToList();
    });

    ListBox? list;
    Button? toggle, recover, preview, typeBtn;

    Button[] Volumes(string? style = null) => volumes
        .Select(disk => Ui.Button("scan." + disk.Root, Loc.T("rc.scan", disk.Root), () => { _ = Scan(disk.Root[0]); }, style, !Shell.Busy)).ToArray();

    protected override IEnumerable<UIElement> Tabs()
    {
        if (Shell.Mode != StartMode.Recovery || found is not { Count: > 0 }) yield break;
        yield return Ui.Tab("rc.f.all", Loc.T("filter.all"), "rcf", stateFilter is null, () => SetState(null), "Modo");
        yield return Ui.Tab("rc.f.good", Loc.T("rc.good"), "rcf", stateFilter == Recoverability.Good, () => SetState(Recoverability.Good), "Modo");
        yield return Ui.Tab("rc.f.partial", Loc.T("rc.partialstate"), "rcf", stateFilter == Recoverability.Partial, () => SetState(Recoverability.Partial), "Modo");
        yield return Ui.Tab("rc.f.lost", Loc.T("rc.lost"), "rcf", stateFilter == Recoverability.Lost, () => SetState(Recoverability.Lost), "Modo");
    }

    void SetState(Recoverability? next)
    {
        if (stateFilter == next) return;
        stateFilter = next;
        if (list is not null) list.Items.Filter = Matches;
    }

    void SetCategory(string next)
    {
        if (categoryFilter == next) return;
        categoryFilter = next;
        if (typeBtn is not null)
        {
            var label = TypeButtonLabel();
            typeBtn.Content = label;
            AutomationProperties.SetName(typeBtn, label);
        }
        if (list is not null) list.Items.Filter = Matches;
    }

    string TypeButtonLabel()
    {
        var key = Categories.FirstOrDefault(c => c.Id == categoryFilter).Key ?? "filter.all";
        return Loc.T("rc.type", Loc.T(key));
    }

    protected override IEnumerable<UIElement> Toolbar()
    {
        // Antes da primeira varredura os botoes ficam no proprio estado vazio.
        if (Shell.Mode != StartMode.Recovery || found is null) yield break;
        foreach (var button in Volumes()) yield return button;
        if (activeDrive is not null || volumes.Count > 0)
        {
            yield return Ui.Button("rc.formatted", Loc.T("rc.formatted"), () => { _ = ScanFormatted(); }, enabled: !Shell.Busy);
            yield return Ui.Button("rc.deep", Loc.T("rc.deep"), () => { _ = DeepCarve(); }, enabled: !Shell.Busy);
            yield return Ui.Button("rc.vss", Loc.T("rc.vss"), () => { _ = ScanShadowCopies(); }, enabled: !Shell.Busy);
        }
        if (found.Count == 0) yield break;
        var box = Ui.Search(Loc.T("rc.search"), filter, text =>
        {
            filter = text;
            if (list is not null) list.Items.Filter = Matches;
        });
        box.Width = 220;
        yield return box;
        yield return typeBtn = BuildCategoryMenu();
        yield return preview = Ui.Button("rc.preview", Loc.T("rc.preview"), () => { _ = ShowPreview(); });
        preview.Offer(false);
        yield return toggle = Ui.Button("rc.toggle", Loc.T("sel.all"), ToggleAll);
        yield return recover = Ui.Button("rc.recover", Loc.T("rc.recover", Loc.Number(0)), () => { _ = Recover(); }, "Primario");
        recover.Offer(false);
    }

    Button BuildCategoryMenu()
    {
        var menu = new ContextMenu();
        foreach (var (id, key) in Categories)
        {
            var item = new MenuItem { Header = Loc.T(key), Tag = id };
            item.Click += (_, _) => SetCategory(id);
            menu.Items.Add(item);
        }
        Button? btn = null;
        btn = Ui.Button("rc.type", TypeButtonLabel(), () =>
        {
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        });
        btn.ContextMenu = menu;
        return btn;
    }

    void ToggleAll()
    {
        if (list is null) return;
        if (list.SelectedItems.Count == list.Items.Count) list.UnselectAll();
        else list.SelectAll();
    }

    internal static string FileCategory(string name)
    {
        var ext = Path.GetExtension(name);
        if (ImageExts.Contains(ext)) return "images";
        if (VideoExts.Contains(ext)) return "videos";
        if (DocExts.Contains(ext)) return "documents";
        if (ProgramExts.Contains(ext)) return "programs";
        if (ArchiveExts.Contains(ext)) return "archives";
        if (AudioExts.Contains(ext)) return "audio";
        return "other";
    }

    static bool CanPreview(DeletedFile f)
    {
        if (f.State == Recoverability.Lost || f.TrimZeroed || f.Size <= 0) return false;
        var ext = Path.GetExtension(f.Name);
        return PreviewImageExts.Contains(ext) || TextExts.Contains(ext);
    }

    bool Matches(object item)
    {
        if (item is not Row { Tag: DeletedFile f } row) return false;
        if (stateFilter is { } st && f.State != st) return false;
        if (categoryFilter.Length > 0 && !FileCategory(f.Name).Equals(categoryFilter, StringComparison.OrdinalIgnoreCase)) return false;
        return string.IsNullOrWhiteSpace(filter)
            || row.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || row.Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
    }

    protected override UIElement Body()
    {
        list = null;
        if (Shell.Mode != StartMode.Recovery) return Closed();
        if (found is null)
            return volumesRead && volumes.Count == 0
                ? Ui.Empty(Loc.T("rc.nontfs"), Ui.Button("refresh", Loc.T("refresh"), () => { _ = ReadVolumes(); }, "Primario"))
                : Ui.Empty(Loc.T("rc.choose"), Volumes(volumes.Count == 1 ? "Primario" : null)); // entre unidades iguais, nenhuma e a principal
        if (found.Count == 0) return Ui.Empty(Loc.T("rc.none"));
        list = Ui.List(Loc.T("nav.recovery"), found.Select(f =>
        {
            var (infoText, infoColor) = DescribeState(f);
            return new Row
            {
                Title = f.Name,
                Icon = FileIcons.ForFile(f.Name),
                IconWidth = FileIcons.BadgeWidth,
                Detail = f.Folder,
                Info = infoText,
                InfoForeground = Ui.Brush(infoColor),
                InfoWeight = FontWeights.SemiBold,
                Extra = f.ModifiedUtc is { } dt ? Loc.Date(dt) : "",
                Value = Loc.Bytes(f.Size),
                SortInfo = (long)f.State,
                SortExtra = f.ModifiedUtc?.Ticks ?? 0,
                SortValue = f.Size,
                Tag = f,
            };
        }).ToList(), new Cols("col.name", detail: ("col.folder", 0), info: ("col.state", 168), extra: ("col.modified", 156), value: ("col.size", 116), checks: true));
        list.Items.Filter = Matches;
        var current = list;
        current.SelectionChanged += (_, _) =>
        {
            recover!.Content = Loc.T("rc.recover", Loc.Number(current.SelectedItems.Count));
            AutomationProperties.SetName(recover, (string)recover.Content);
            recover.Offer(current.SelectedItems.Count > 0 && !Shell.Busy);
            if (preview is not null)
            {
                var single = current.SelectedItems.Count == 1 ? (current.SelectedItems[0] as Row)?.Tag as DeletedFile : null;
                preview.Offer(single is not null && CanPreview(single) && !Shell.Busy);
            }
            if (toggle is not null)
            {
                var label = Loc.T(current.Items.Count > 0 && current.SelectedItems.Count == current.Items.Count ? "sel.none" : "sel.all");
                toggle.Content = label;
                AutomationProperties.SetName(toggle, label);
            }
        };
        return current;
    }

    static (string Text, string Color) DescribeState(DeletedFile f)
    {
        if (f.TrimZeroed) return (Loc.T("rc.trimzero"), "RecBad");
        if (f.SourceKind == RecoverySource.Formatted) return (Loc.T("rc.rebuilt"), "RecGood");
        if (f.SourceKind == RecoverySource.ShadowCopy) return (Loc.T("rc.shadow"), "RecGood");
        if (f.SourceKind == RecoverySource.Carved)
            return (Loc.T("rc.carved"), f.State == Recoverability.Good ? "RecGood" : "RecPartial");
        return (State(f.State), f.State switch { Recoverability.Good => "RecGood", Recoverability.Partial => "RecPartial", _ => "RecBad" });
    }

    static string State(Recoverability state) => Loc.T(state switch
    {
        Recoverability.Good => "rc.good",
        Recoverability.Partial => "rc.partialstate",
        _ => "rc.lost",
    });

    /// <summary>Fora da instancia elevada: so o pedido de elevacao (ou o aviso, sem relancar).</summary>
    UIElement Closed()
    {
        var stack = new StackPanel { MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
        var text = Ui.Wrap(Loc.T(Shell.Mode switch
        {
            StartMode.ElevationFailed => "rc.failed",
            StartMode.ElevatedWarning => "rc.warning",
            _ => "rc.intro",
        }));
        text.Margin = new(0, 0, 0, 16);
        stack.Children.Add(text);
        if (Shell.Mode == StartMode.Normal)
        {
            var button = Ui.Button("rc.elevate", Loc.T("rc.elevate"), () => { _ = Elevate(); }, "Primario", Data.Sandbox is null);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            stack.Children.Add(button);
        }
        return stack;
    }

    /// <summary>Confirmacao antes do UAC. A instalacao e por usuario: avisa quando a pasta pode ser alterada sem admin.</summary>
    internal Task<bool> ConfirmElevation(string appFolder)
    {
        var writable = Startup.IsWritable(appFolder);
        return Shell.Confirm(() => Loc.T("rc.elevate.title"),
            () => Ui.Wrap(Loc.T("rc.intro") + (writable ? "\n\n" + Loc.T("rc.writable") : "")), "rc.elevate");
    }

    async Task Elevate()
    {
        if (Data.Sandbox is not null || Startup.ElevationRequest(Environment.ProcessPath!, Shell.Args) is not { } request) return;
        if (!await ConfirmElevation(AppContext.BaseDirectory)) return;
        try
        {
            using var process = Process.Start(request);
            Notice = null;
        }
        catch (Win32Exception) { Notice = new(() => Loc.T("rc.denied"), Failed: true); }
        Render();
    }

    async Task Scan(char letter)
    {
        if (!await Shell.Confirm(() => Loc.T("rc.trim.title", letter + ":"), () => Ui.Wrap(Loc.T("rc.trim.body")), "rc.trim.go")) return;
        Notice = null;
        found = null;
        activeDrive = letter;
        session?.Dispose();
        session = null;
        var disk = volumes.FirstOrDefault(v => char.ToUpperInvariant(v.Root[0]) == char.ToUpperInvariant(letter));
        if (disk is { Format: "RAW" })
        {
            await ScanFormatted();
            return;
        }
        await Load(ct =>
        {
            session ??= Data.OpenRecovery(letter);
            var progress = new Progress<long>(n => SetProgress(() => Loc.T("rc.reading", Loc.Number(n))));
            return session.ScanAsync(progress, ct);
        }, r => found = r, abandon: false);
    }

    internal async Task ScanFormatted()
    {
        var letter = activeDrive ?? (volumes.Count > 0 ? volumes[0].Root[0] : (char?)null);
        if (letter is null || Shell.Busy) return;
        Notice = null;
        var existing = found?.ToList() ?? [];
        await Load(ct =>
        {
            session ??= Data.OpenRecovery(letter.Value);
            var progress = new Progress<ForensicScanProgress>(p => SetProgress(() =>
                Loc.T("rc.formatted.reading", Loc.Bytes(p.BytesRead), Loc.Bytes(p.TotalBytes), Loc.Number(p.FilesFound), ((int)Math.Round(p.ZeroPercent)).ToString())));
            return session.ScanFormattedAsync(progress, ct);
        }, res =>
        {
            var seen = existing.Select(e => (e.ByteOffset ?? -1L, e.Size, e.Name)).ToHashSet();
            foreach (var item in res.Files)
                if (seen.Add((item.ByteOffset ?? -1L, item.Size, item.Name))) existing.Add(item);
            found = existing;
            if (res.TrimSuspected)
                Notice = new(() => Loc.T("rc.trim.allzero", ((int)Math.Round(res.ZeroPercent)).ToString()), Failed: true);
        }, abandon: false);
    }

    internal async Task DeepCarve()
    {
        var letter = activeDrive ?? (volumes.Count > 0 ? volumes[0].Root[0] : (char?)null);
        if (letter is null || Shell.Busy) return;
        Notice = null;
        var existing = found?.ToList() ?? [];
        await Load(ct =>
        {
            session ??= Data.OpenRecovery(letter.Value);
            var progress = new Progress<long>(n => SetProgress(() => Loc.T("rc.carving", Loc.Number(n))));
            return session.CarveAsync(progress, ct);
        }, carved =>
        {
            var seen = existing.Select(e => (e.ByteOffset ?? e.Runs.FirstOrDefault().Lcn, e.Size, e.Name)).ToHashSet();
            foreach (var item in carved)
                if (seen.Add((item.ByteOffset ?? item.Runs.FirstOrDefault().Lcn, item.Size, item.Name))) existing.Add(item);
            found = existing;
        }, abandon: false);
    }

    internal async Task ScanShadowCopies()
    {
        var letter = activeDrive ?? (volumes.Count > 0 ? volumes[0].Root[0] : (char?)null);
        if (letter is null || Shell.Busy) return;
        Notice = null;
        var existing = found?.ToList() ?? [];
        var liveRoot = letter.Value + @":\";
        var snaps = Data.ShadowSnapshots();
        await Load(ct =>
        {
            session ??= Data.OpenRecovery(letter.Value);
            var progress = new Progress<long>(n => SetProgress(() => Loc.T("rc.vss.reading", Loc.Number(n))));
            return session.ScanShadowCopiesAsync(liveRoot, snaps, null, progress, ct);
        }, vssFiles =>
        {
            if (vssFiles.Count == 0) Notice = new(() => Loc.T("rc.vss.none"));
            else
            {
                var seen = existing.Select(e => e.DirectPath ?? (e.Folder + "\\" + e.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var item in vssFiles)
                    if (seen.Add(item.DirectPath ?? (item.Folder + "\\" + item.Name))) existing.Add(item);
            }
            found = existing;
        }, abandon: false);
    }

    internal async Task ShowPreview()
    {
        if (list?.SelectedItems.Count != 1 || (list.SelectedItems[0] as Row)?.Tag is not DeletedFile file) return;
        var bytes = session is not null ? session.ReadPreview(file) : file.Resident;
        await Shell.Info(() => Loc.T("rc.preview.title", file.Name), () => BuildPreviewContent(file, bytes));
    }

    static UIElement BuildPreviewContent(DeletedFile file, byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
            return Ui.Wrap(Loc.T("rc.preview.none"), Ui.Small, "Texto2");

        var ext = Path.GetExtension(file.Name);
        if (PreviewImageExts.Contains(ext))
        {
            try
            {
                using var ms = new MemoryStream(bytes, writable: false);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.DecodePixelWidth = 460;
                bmp.EndInit();
                bmp.Freeze();
                return new Border
                {
                    Background = Ui.Brush("Fundo"),
                    BorderBrush = Ui.Brush("BordaControle"),
                    BorderThickness = new(1),
                    CornerRadius = new(8),
                    Padding = new(8),
                    Child = new Image { Source = bmp, MaxWidth = 440, MaxHeight = 300, Stretch = Stretch.Uniform },
                };
            }
            catch (Exception) { return Ui.Wrap(Loc.T("rc.preview.none"), Ui.Small, "Texto2"); }
        }

        // Previa segura de texto (saneada contra caracteres de controle)
        var take = Math.Min(bytes.Length, 4096);
        var raw = Encoding.UTF8.GetString(bytes, 0, take);
        var sb = new StringBuilder(Math.Min(raw.Length, 1600));
        foreach (var ch in raw)
        {
            if (sb.Length >= 1600) break;
            if (ch is '\r' or '\n' or '\t' || (!char.IsControl(ch) && ch < '\u2190')) sb.Append(ch);
            else if (ch >= '\u2190') sb.Append(' ');
        }
        var box = new TextBlock
        {
            Text = sb.ToString(),
            FontFamily = Ui.Mono,
            FontSize = Ui.Small,
            Foreground = Ui.Brush("Texto"),
            TextWrapping = TextWrapping.Wrap,
        };
        return new Border
        {
            Background = Ui.Brush("Fundo"),
            BorderBrush = Ui.Brush("BordaControle"),
            BorderThickness = new(1),
            CornerRadius = new(8),
            Padding = new(12),
            Child = box,
        };
    }

    async Task Recover()
    {
        var chosen = list?.Selected<DeletedFile>().ToList() ?? [];
        if (chosen.Count == 0 || session is not { } open || await Shell.PickFolder() is not { } destination) return;
        // Recusado ou com erro: continua na lista.
        if (open.Refuse(destination) is { } refused)
        {
            Notice = new(() => Loc.T("rc.refused", Loc.Reason(refused)), Failed: true);
            Render();
            return;
        }
        await Operate(chosen.Count, (p, ct) => open.RecoverAsync(chosen, destination, p, ct), Report);
    }

    internal static Notice Report(RecoverResult r)
    {
        // Sem pasta, o destino foi recusado. Com pasta, o que ja foi gravado tem de aparecer.
        if (r.Folder is null && r.Error is { } refused) return new(() => Loc.T("rc.refused", Loc.Reason(refused)), Failed: true);
        var written = r.Files.Count(f => f.Path is not null);
        var partial = r.Files.Count(f => f.Path is not null && f.Outcome == Recoverability.Partial);
        var lost = r.Files.Count - written;
        return new(() => (r.Cancelled ? Loc.T("cancelled") + " " : r.Error is { } error ? Loc.T("rc.stopped", Loc.Reason(error)) + " " : "")
                + Loc.T("rc.result", Loc.Number(written), Loc.Number(partial), Loc.Number(lost), r.Folder ?? "-"),
            () => r.Files.Where(f => f.Outcome != Recoverability.Good)
                .Select(f => new Row { Title = f.Source.Name, Extra = f.Reason is { } reason ? Loc.Reason(reason) : State(f.Outcome) }).ToList(),
            r.Error is not null);
    }

    public override void Dispose()
    {
        session?.Dispose();
        session = null;
        base.Dispose();
    }
}
