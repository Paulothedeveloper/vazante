using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vazante.Core;

namespace Vazante.App;

internal sealed class RecoveryScreen(Shell shell) : Screen(shell)
{
    public override string Id => "recovery";

    static readonly string[] SupportedFormats = ["NTFS", "exFAT", "FAT32", "FAT", "RAW"];
    enum ScanPreset { Auto, Complete, Quick, Formatted }
    static readonly HashSet<string> CameraRawExts = new(StringComparer.OrdinalIgnoreCase) { ".cr2", ".cr3", ".nef", ".arw", ".dng", ".orf", ".rw2", ".raf" };
    static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".heic", ".heif", ".svg", ".psd", ".psb", ".tif", ".tiff", ".cr2", ".cr3", ".nef", ".arw", ".dng", ".orf", ".rw2", ".raf" };
    static readonly HashSet<string> PreviewImageExts = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp" };
    static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".avi", ".mov", ".m4v", ".3gp", ".wmv", ".webm", ".ts", ".mts" };
    static readonly HashSet<string> DocExts = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".msg", ".txt", ".md", ".csv", ".rtf", ".sqlite", ".db", ".json", ".xml" };
    static readonly HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase) { ".txt", ".md", ".json", ".xml", ".csv", ".log", ".ini", ".cfg", ".reg", ".cs", ".js", ".ts", ".py", ".html", ".css" };
    static readonly HashSet<string> ProgramExts = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".msix", ".appx", ".apk", ".dll", ".bat", ".cmd", ".ps1" };
    static readonly HashSet<string> ArchiveExts = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".7z", ".rar", ".tar", ".gz", ".iso" };
    static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".wav", ".flac", ".aac", ".m4a", ".ogg", ".wma" };

    static readonly (string Id, string Key)[] Categories =
    [
        ("", "filter.all"),
        ("images", "kind.images"),
        ("raw", "rc.cat.raw"),
        ("videos", "kind.videos"),
        ("documents", "kind.documents"),
        ("programs", "kind.programs"),
        ("archives", "kind.archives"),
        ("audio", "kind.audio"),
        ("other", "kind.other"),
    ];

    static readonly (string Id, string Key)[] Sources =
    [
        ("", "filter.all"),
        ("fs", "rc.src.fs"),
        ("formatted", "rc.src.formatted"),
        ("carved", "rc.src.carved"),
        ("vss", "rc.src.vss"),
    ];

    const int MaxThumbCache = 80;
    const long MaxThumbFileBytes = 25L << 20;

    internal RecoverySession? session;
    internal IReadOnlyList<DeletedFile>? found;
    IReadOnlyList<Disk> volumes = [];
    bool volumesRead;
    char? activeDrive;
    ScanPreset preset = ScanPreset.Auto;
    string filter = "";
    string categoryFilter = "";
    string sourceFilter = "";
    string folderFilter = "";
    Recoverability? stateFilter;
    IconViewSize iconSize = Settings.LoadPrefs(shell.Data.Env).DefaultIconSize;
    readonly Dictionary<DeletedFile, FileIntegrity> verified = [];
    readonly Dictionary<DeletedFile, ImageSource?> thumbCache = [];

    internal void ApplySavedPrefs()
    {
        var next = Settings.LoadPrefs(Data.Env).DefaultIconSize;
        if (iconSize == next) return;
        iconSize = next;
        if (Shell.Current == this) Render();
    }

    internal void SetIconSize(IconViewSize next)
    {
        if (iconSize == next) return;
        iconSize = next;
        Render();
    }

    public override void Shown()
    {
        if (Shell.Mode == StartMode.Recovery && !volumesRead && !Loading) _ = ReadVolumes();
    }

    Task ReadVolumes() => Load(ct => Task.Run(Data.RecoveryDisks, ct), disks =>
    {
        volumesRead = true;
        volumes = disks
            .Where(d => SupportedFormats.Any(f => d.Format.Equals(f, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(d => d.Type == DriveType.Removable || d.Format.Equals("RAW", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(d => d.Root, StringComparer.OrdinalIgnoreCase)
            .ToList();
    });

    ListBox? list;
    TextBlock? summary;
    Button? toggle, recover, preview, verifyBtn, typeBtn, sourceBtn, folderBtn;

    void BackToDrives()
    {
        found = null;
        Notice = null;
        folderFilter = "";
        filter = "";
        categoryFilter = "";
        sourceFilter = "";
        stateFilter = null;
        Render();
    }

    protected override IEnumerable<UIElement> Tabs()
    {
        if (Shell.Mode != StartMode.Recovery) yield break;
        if (found is null)
        {
            if (volumes.Count == 0) yield break;
            yield return Ui.Tab("rc.mode.auto", Loc.T("rc.mode.auto"), "rcm", preset == ScanPreset.Auto, () => SetPreset(ScanPreset.Auto), "Modo");
            yield return Ui.Tab("rc.mode.complete", Loc.T("rc.mode.complete"), "rcm", preset == ScanPreset.Complete, () => SetPreset(ScanPreset.Complete), "Modo");
            yield return Ui.Tab("rc.mode.quick", Loc.T("rc.mode.quick"), "rcm", preset == ScanPreset.Quick, () => SetPreset(ScanPreset.Quick), "Modo");
            yield return Ui.Tab("rc.mode.raw", Loc.T("rc.mode.raw"), "rcm", preset == ScanPreset.Formatted, () => SetPreset(ScanPreset.Formatted), "Modo");
            var refBtn = Ui.Button("rc.refresh.drives", Loc.T("rc.refresh.drives"), () => { _ = ReadVolumes(); }, enabled: !Shell.Busy);
            refBtn.Margin = new(12, 0, 8, 8);
            yield return refBtn;
            yield break;
        }
        if (found.Count == 0) yield break;
        yield return Ui.Tab("rc.f.all", Loc.T("filter.all"), "rcf", stateFilter is null, () => SetState(null), "Modo");
        yield return Ui.Tab("rc.f.good", Loc.T("rc.good"), "rcf", stateFilter == Recoverability.Good, () => SetState(Recoverability.Good), "Modo");
        yield return Ui.Tab("rc.f.partial", Loc.T("rc.partialstate"), "rcf", stateFilter == Recoverability.Partial, () => SetState(Recoverability.Partial), "Modo");
        yield return Ui.Tab("rc.f.lost", Loc.T("rc.lost"), "rcf", stateFilter == Recoverability.Lost, () => SetState(Recoverability.Lost), "Modo");
        yield return Ui.BuildViewSizeMenu("rc.view", iconSize, SetIconSize);
    }

    void SetPreset(ScanPreset next)
    {
        if (preset == next) return;
        preset = next;
        Render();
    }

    void SetState(Recoverability? next)
    {
        if (stateFilter == next) return;
        stateFilter = next;
        ApplyFilter();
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
        ApplyFilter();
    }

    void SetSource(string next)
    {
        if (sourceFilter == next) return;
        sourceFilter = next;
        if (sourceBtn is not null)
        {
            var label = SourceButtonLabel();
            sourceBtn.Content = label;
            AutomationProperties.SetName(sourceBtn, label);
        }
        ApplyFilter();
    }

    void SetFolderFilter(string next)
    {
        if (folderFilter == next) return;
        folderFilter = next;
        if (folderBtn is not null)
        {
            var label = FolderButtonLabel();
            folderBtn.Content = label;
            AutomationProperties.SetName(folderBtn, label);
        }
        ApplyFilter();
    }

    void ApplyFilter()
    {
        if (list is not null) list.Items.Filter = Matches;
        UpdateSummary();
    }

    string TypeButtonLabel()
    {
        var key = Categories.FirstOrDefault(c => c.Id == categoryFilter).Key ?? "filter.all";
        return Loc.T("rc.type", Loc.T(key));
    }

    string SourceButtonLabel()
    {
        var key = Sources.FirstOrDefault(s => s.Id == sourceFilter).Key ?? "filter.all";
        return Loc.T("rc.source", Loc.T(key));
    }

    string FolderButtonLabel()
    {
        if (folderFilter.Length == 0) return Loc.T("rc.folder", Loc.T("filter.all"));
        var shortName = folderFilter.Length > 20 ? "…" + folderFilter[^19..] : folderFilter;
        return Loc.T("rc.folder", shortName);
    }

    protected override IEnumerable<UIElement> Toolbar()
    {
        if (Shell.Mode != StartMode.Recovery) yield break;
        if (found is null) yield break;
        yield return Ui.Button("rc.back", Loc.T("rc.drives"), BackToDrives, enabled: !Shell.Busy);
        if (volumes.Count > 0) yield return BuildDriveMenu();
        if (activeDrive is not null || volumes.Count > 0) yield return BuildModesMenu();
        if (found.Count == 0) yield break;
        var box = Ui.Search(Loc.T("rc.search"), filter, text => { filter = text; ApplyFilter(); });
        box.Width = 200;
        yield return box;
        yield return folderBtn = BuildFolderMenu();
        yield return typeBtn = BuildCategoryMenu();
        yield return sourceBtn = BuildSourceMenu();
        yield return verifyBtn = Ui.Button("rc.verify", Loc.T("rc.verify"), () => { _ = VerifyVisible(); }, enabled: !Shell.Busy);
        yield return preview = Ui.Button("rc.preview", Loc.T("rc.preview"), () => { _ = ShowPreview(); });
        preview.Offer(false);
        yield return toggle = Ui.Button("rc.toggle", Loc.T("sel.all"), ToggleAll);
        yield return recover = Ui.Button("rc.recover", Loc.T("rc.recover", Loc.Number(0)), () => { _ = Recover(preserveStructure: true); }, "Primario");
        recover.Offer(false);
    }

    Button BuildDriveMenu()
    {
        var menu = new ContextMenu();
        foreach (var disk in volumes)
        {
            var root = disk.Root;
            var label = $"{root} ({disk.Format}, {Loc.Bytes(disk.Total)})";
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => { _ = Scan(root[0]); };
            menu.Items.Add(item);
        }
        var current = activeDrive is { } ch ? ch + @":\" : volumes[0].Root;
        var btnLabel = Loc.T("rc.drive", current);
        Button? btn = null;
        btn = Ui.Button("rc.drive", btnLabel, () =>
        {
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        }, enabled: !Shell.Busy);
        btn.ContextMenu = menu;
        return btn;
    }

    Button BuildModesMenu()
    {
        var menu = new ContextMenu();
        var mFull = new MenuItem { Header = Loc.T("rc.full") };
        mFull.Click += (_, _) => { _ = ScanAll(); };
        var mFmt = new MenuItem { Header = Loc.T("rc.formatted") };
        mFmt.Click += (_, _) => { _ = ScanFormatted(); };
        var mDeep = new MenuItem { Header = Loc.T("rc.deep") };
        mDeep.Click += (_, _) => { _ = DeepCarve(); };
        var mVss = new MenuItem { Header = Loc.T("rc.vss") };
        mVss.Click += (_, _) => { _ = ScanShadowCopies(); };
        menu.Items.Add(mFull);
        menu.Items.Add(mFmt);
        menu.Items.Add(mDeep);
        menu.Items.Add(mVss);

        Button? btn = null;
        btn = Ui.Button("rc.modes", Loc.T("rc.modes"), () =>
        {
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        }, enabled: !Shell.Busy);
        btn.ContextMenu = menu;
        return btn;
    }

    Button BuildFolderMenu()
    {
        var menu = new ContextMenu();
        var allItem = new MenuItem { Header = Loc.T("filter.all") };
        allItem.Click += (_, _) => SetFolderFilter("");
        menu.Items.Add(allItem);

        if (found is { Count: > 0 })
        {
            var groups = found
                .Select(f => TopFolderGroup(f.Folder))
                .Where(g => g.Length > 0)
                .GroupBy(g => g, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .Take(20)
                .ToList();
            if (groups.Count > 0) menu.Items.Add(new Separator());
            foreach (var g in groups)
            {
                var key = g.Key;
                var item = new MenuItem { Header = $"{key} ({Loc.Number(g.Count())})" };
                item.Click += (_, _) => SetFolderFilter(key);
                menu.Items.Add(item);
            }
        }

        Button? btn = null;
        btn = Ui.Button("rc.folder", FolderButtonLabel(), () =>
        {
            menu.PlacementTarget = btn;
            menu.IsOpen = true;
        });
        btn.ContextMenu = menu;
        return btn;
    }

    static string TopFolderGroup(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "";
        var parts = folder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "";
        return parts.Length == 1 ? parts[0] : parts[0] + "\\" + parts[1];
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

    Button BuildSourceMenu()
    {
        var menu = new ContextMenu();
        foreach (var (id, key) in Sources)
        {
            var item = new MenuItem { Header = Loc.T(key), Tag = id };
            item.Click += (_, _) => SetSource(id);
            menu.Items.Add(item);
        }
        Button? btn = null;
        btn = Ui.Button("rc.source", SourceButtonLabel(), () =>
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

    static bool MatchesSource(DeletedFile f, string src) => src switch
    {
        "fs" => f.SourceKind is RecoverySource.Ntfs or RecoverySource.ExFat or RecoverySource.Fat32,
        "formatted" => f.SourceKind == RecoverySource.Formatted,
        "carved" => f.SourceKind == RecoverySource.Carved,
        "vss" => f.SourceKind == RecoverySource.ShadowCopy,
        _ => true,
    };

    static bool CanPreview(DeletedFile f) => f.State != Recoverability.Lost && !f.TrimZeroed && f.Size > 0;

    bool Matches(object item)
    {
        if (item is not Row { Tag: DeletedFile f } row) return false;
        if (stateFilter is { } st && f.State != st) return false;
        if (categoryFilter == "raw")
        {
            if (!CameraRawExts.Contains(Path.GetExtension(f.Name))) return false;
        }
        else if (categoryFilter.Length > 0 && !FileCategory(f.Name).Equals(categoryFilter, StringComparison.OrdinalIgnoreCase))
            return false;
        if (sourceFilter.Length > 0 && !MatchesSource(f, sourceFilter)) return false;
        if (folderFilter.Length > 0 && !TopFolderGroup(f.Folder).Equals(folderFilter, StringComparison.OrdinalIgnoreCase)) return false;
        return string.IsNullOrWhiteSpace(filter)
            || row.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || row.Detail.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
    }

    ImageSource? TryThumbnail(DeletedFile f)
    {
        if (iconSize == IconViewSize.Compact || !CanPreview(f) || f.Size > MaxThumbFileBytes) return null;
        if (!PreviewImageExts.Contains(Path.GetExtension(f.Name))) return null;
        if (thumbCache.TryGetValue(f, out var cached)) return cached;
        if (thumbCache.Count >= MaxThumbCache) return null;

        ImageSource? result = null;
        try
        {
            var bytes = session is not null ? session.ReadPreview(f, 512 << 10) : f.Resident;
            if (bytes is { Length: > 16 })
            {
                using var ms = new MemoryStream(bytes, writable: false);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.DecodePixelWidth = iconSize == IconViewSize.Large ? 140 : 48;
                bmp.EndInit();
                bmp.Freeze();
                result = bmp;
            }
        }
        catch (Exception) { result = null; }
        thumbCache[f] = result;
        return result;
    }

    void UpdateSummary()
    {
        if (summary is null || list is null) return;
        var visible = list.Items.Cast<Row>().Select(r => (DeletedFile)r.Tag!).ToList();
        var good = visible.Count(f => f.State == Recoverability.Good && !f.TrimZeroed);
        var partial = visible.Count(f => f.State == Recoverability.Partial && !f.TrimZeroed);
        var bytes = visible.Sum(f => f.Size);
        var text = Loc.T("rc.summary", Loc.Number(visible.Count), Loc.Number(good), Loc.Number(partial), Loc.Bytes(bytes));
        summary.Text = text;
        summary.ToolTip = text;
    }

    protected override UIElement Body()
    {
        list = null;
        summary = null;
        if (Shell.Mode != StartMode.Recovery) return Closed();
        if (found is null)
            return volumesRead && volumes.Count == 0
                ? Ui.Empty(Loc.T("rc.nontfs"), Ui.Button("refresh", Loc.T("refresh"), () => { _ = ReadVolumes(); }, "Primario"))
                : BuildDriveGrid();
        if (found.Count == 0)
            return Ui.Empty(Loc.T("rc.none.hint"),
                Ui.Button("rc.try.deep", Loc.T("rc.full"), () => { _ = ScanAll(); }, "Primario", !Shell.Busy),
                Ui.Button("rc.back2", Loc.T("rc.drives"), BackToDrives, enabled: !Shell.Busy));

        var (badgeW, badgeH) = Ui.IconDimensions(iconSize, true);
        list = Ui.List(Loc.T("nav.recovery"), found.Select(f =>
        {
            var (infoText, infoColor) = DescribeState(f);
            var thumb = TryThumbnail(f);
            double iw = thumb is not null ? (iconSize == IconViewSize.Large ? 120 : 40) : badgeW;
            double ih = thumb is not null ? (iconSize == IconViewSize.Large ? 72 : 34) : badgeH;
            return new Row
            {
                Title = f.Name,
                Icon = thumb ?? FileIcons.ForFile(f.Name),
                IconWidth = iw,
                IconHeight = ih,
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
        }).ToList(), new Cols("col.name", detail: ("col.folder", 0), info: ("col.state", 172), extra: ("col.modified", 156), value: ("col.size", 116), checks: true));

        if (iconSize == IconViewSize.Large)
        {
            list.Style = Ui.Style("ListaGrade");
            list.ItemTemplate = (DataTemplate)Application.Current.Resources["CartaoGrade"];
            list.ItemContainerStyle = Ui.Style("ItemGrade");
        }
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
        current.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && current.SelectedItems.Count == 1
                && (current.SelectedItems[0] as Row)?.Tag is DeletedFile f && CanPreview(f))
                _ = ShowPreview();
        };
        current.KeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A)
            {
                current.SelectAll();
                e.Handled = true;
            }
        };
        Ui.AttachContextMenu(current, BuildContextMenu);

        summary = Ui.MonoLine("", Ui.Small, "Texto2", FontWeights.Medium);
        summary.Margin = new(0, 0, 0, 8);
        UpdateSummary();
        return Ui.Fill(summary.Dock(Dock.Top), current);
    }

    internal ContextMenu? BuildContextMenu(Row? row)
    {
        var menu = new ContextMenu();
        var selected = list?.Selected<DeletedFile>().ToList() ?? [];
        var single = selected.Count == 1 ? selected[0] : row?.Tag as DeletedFile;

        if (single is not null)
        {
            menu.Items.Add(Ui.MenuAction(Loc.T("rc.preview"), () => { _ = ShowPreview(single); }, CanPreview(single) && !Shell.Busy));
            menu.Items.Add(Ui.MenuAction(Loc.T("rc.verify"), () => { _ = VerifyVisible(); }, !Shell.Busy));
        }
        var count = selected.Count > 0 ? selected.Count : single is not null ? 1 : 0;
        if (count > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.MenuAction(Loc.T("rc.recover", Loc.Number(count)), () => { _ = Recover(preserveStructure: true, fallback: single); }, !Shell.Busy));
            menu.Items.Add(Ui.MenuAction(Loc.T("rc.recover.flat"), () => { _ = Recover(preserveStructure: false, fallback: single); }, !Shell.Busy));
        }
        if (single is not null)
        {
            menu.Items.Add(new Separator());
            var origPath = string.IsNullOrEmpty(single.Folder) ? single.Name : single.Folder + "\\" + single.Name;
            menu.Items.Add(Ui.MenuAction(Loc.T("rc.copy.path"), () =>
            {
                if (Ui.TryCopyText(origPath)) { Notice = new(() => Loc.T("copied")); Render(); }
            }));
        }
        menu.Items.Add(Ui.MenuAction(Loc.T("sel.all"), ToggleAll, list is { Items.Count: > 0 }));
        return menu;
    }

    (string Text, string Color) DescribeState(DeletedFile f)
    {
        if (f.TrimZeroed) return (Loc.T("rc.trimzero"), "RecBad");
        if (verified.TryGetValue(f, out var integ))
        {
            if (integ == FileIntegrity.AllZero) return (Loc.T("rc.trimzero"), "RecBad");
            if (integ == FileIntegrity.Corrupted) return (Loc.T("rc.int.corrupted"), "RecBad");
            if (integ == FileIntegrity.Verified) return (Loc.T("rc.int.verified"), "RecGood");
            if (integ == FileIntegrity.HeaderOk) return (Loc.T("rc.int.header"), "RecPartial");
        }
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

    UIElement BuildDriveGrid()
    {
        var root = new StackPanel();
        var intro = Ui.Wrap(Loc.T("rc.choose.sub"), Ui.Small, "Texto2");
        intro.Margin = new(0, 0, 0, 14);
        root.Children.Add(intro);

        var cards = new WrapPanel { Margin = new(0, 0, -12, 0) };
        foreach (var disk in volumes)
            cards.Children.Add(BuildDriveCard(disk, primary: volumes.Count == 1));
        root.Children.Add(cards);

        return new ScrollViewer
        {
            Content = root,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
    }

    Border BuildDriveCard(Disk disk, bool primary)
    {
        var isRemovable = disk.Type == DriveType.Removable;
        var isRaw = disk.Format.Equals("RAW", StringComparison.OrdinalIgnoreCase);
        var label = !string.IsNullOrWhiteSpace(disk.Label)
            ? disk.Label
            : isRaw ? "RAW" : isRemovable ? Loc.T("rc.media.sd") : Loc.T("rc.media.fixed");

        var header = new DockPanel { Margin = new(0, 0, 0, 10) };
        var fsBadge = new Border
        {
            Background = Ui.Brush(isRemovable || isRaw ? "Musgo" : "Realce"),
            BorderBrush = Ui.Brush("Borda"),
            BorderThickness = new(1),
            CornerRadius = new(8),
            Padding = new(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Ui.MonoLine(disk.Format, Ui.Small, isRemovable || isRaw ? "Texto" : "Texto2", FontWeights.SemiBold),
        };
        header.Children.Add(fsBadge.Dock(Dock.Right));

        var leftHead = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
        var ico = Ui.Icon(isRemovable ? "Icon.sdcard" : "Icon.storage", 20, 1.7);
        ico.Stroke = Ui.Brush(isRemovable || isRaw ? "Ambar" : "Texto2");
        ico.Margin = new(0, 0, 10, 0);
        ico.VerticalAlignment = VerticalAlignment.Center;
        leftHead.Children.Add(ico.Dock(Dock.Left));

        var titleBlock = Ui.Line($"{disk.Root}  {label}", Ui.Lead, weight: FontWeights.SemiBold);
        titleBlock.VerticalAlignment = VerticalAlignment.Center;
        leftHead.Children.Add(titleBlock);
        header.Children.Add(leftHead);

        // Barra de capacidade
        var used = Math.Max(0, disk.Total - disk.Free);
        var ratio = disk.Total > 0 ? Math.Clamp((double)used / disk.Total, 0, 1) : 0;
        var track = new Grid { Height = 6, Margin = new(0, 0, 0, 8), ClipToBounds = true };
        track.Children.Add(new Border { Background = Ui.Brush("CapacidadeTrilho"), CornerRadius = new(3) });
        if (!isRaw && ratio > 0.01)
        {
            var fillGrid = new Grid();
            fillGrid.ColumnDefinitions.Add(new() { Width = new GridLength(ratio, GridUnitType.Star) });
            fillGrid.ColumnDefinitions.Add(new() { Width = new GridLength(Math.Max(0.001, 1 - ratio), GridUnitType.Star) });
            var fill = new Border { Background = Ui.Brush("CapacidadeUso"), CornerRadius = new(3) };
            fillGrid.Children.Add(fill);
            track.Children.Add(fillGrid);
        }

        var capText = isRaw
            ? $"{Loc.Bytes(disk.Total)} · {Loc.T("rc.media.raw")}"
            : $"{Loc.Bytes(used)} / {Loc.Bytes(disk.Total)} · {Loc.T("pick.free", Loc.Bytes(disk.Free))}";
        var capLine = Ui.MonoLine(capText, Ui.Small, "Texto2");
        capLine.Margin = new(0, 0, 0, 4);

        var modeDesc = EffectiveModeDescription(disk);
        var modeLine = Ui.Line(modeDesc, Ui.Small, "Texto2");
        modeLine.Margin = new(0, 0, 0, 12);

        var scanBtn = Ui.Button("scan." + disk.Root, Loc.T("rc.scan", disk.Root), () => { _ = Scan(disk.Root[0]); }, primary ? "Primario" : null, !Shell.Busy);
        scanBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        scanBtn.Margin = new(0);
        if (!primary)
        {
            scanBtn.Background = Ui.Brush("Realce");
            scanBtn.BorderBrush = Ui.Brush("Borda");
            scanBtn.BorderThickness = new(1);
        }

        var body = new StackPanel();
        body.Children.Add(header);
        body.Children.Add(track);
        body.Children.Add(capLine);
        body.Children.Add(modeLine);
        body.Children.Add(scanBtn);

        return new Border
        {
            Width = 368,
            Background = Ui.Brush("Painel"),
            BorderBrush = Ui.Brush(isRemovable || isRaw ? "Cobre" : "Borda"),
            BorderThickness = new(1),
            CornerRadius = new(14),
            Padding = new(16),
            Margin = new(0, 0, 12, 12),
            SnapsToDevicePixels = true,
            Child = body,
        };
    }

    string EffectiveModeDescription(Disk disk)
    {
        var media = disk.Type == DriveType.Removable ? Loc.T("rc.media.sd") : Loc.T("rc.media.fixed");
        var effective = EffectivePresetFor(disk);
        var mode = effective switch
        {
            ScanPreset.Complete => Loc.T("rc.full"),
            ScanPreset.Formatted => Loc.T("rc.formatted"),
            _ => Loc.T("rc.mode.quick"),
        };
        return $"{media} · {mode}";
    }

    ScanPreset EffectivePresetFor(Disk? disk)
    {
        if (preset != ScanPreset.Auto) return preset;
        if (disk is null) return ScanPreset.Quick;
        if (disk.Format.Equals("RAW", StringComparison.OrdinalIgnoreCase) || disk.Format.Equals("FAT", StringComparison.OrdinalIgnoreCase))
            return ScanPreset.Formatted;
        // Em cartoes SD / USB removiveis, Auto ja faz Varredura completa (Tabela + Assinaturas) para recuperar apagados e formatados.
        if (disk.Type == DriveType.Removable)
            return ScanPreset.Complete;
        return ScanPreset.Quick;
    }

    async Task Scan(char letter)
    {
        if (!await Shell.Confirm(() => Loc.T("rc.trim.title", letter + ":"), () => Ui.Wrap(Loc.T("rc.trim.body")), "rc.trim.go")) return;
        Notice = null;
        found = null;
        folderFilter = "";
        verified.Clear();
        thumbCache.Clear();
        activeDrive = letter;
        session?.Dispose();
        session = null;
        var disk = volumes.FirstOrDefault(v => char.ToUpperInvariant(v.Root[0]) == char.ToUpperInvariant(letter));
        var effective = EffectivePresetFor(disk);
        if (effective == ScanPreset.Formatted)
        {
            await ScanFormatted();
            return;
        }
        if (effective == ScanPreset.Complete)
        {
            await ScanAll();
            return;
        }
        await Load(ct =>
        {
            session ??= Data.OpenRecovery(letter);
            var progress = new Progress<long>(n => SetProgress(() => Loc.T("rc.reading", Loc.Number(n))));
            return session.ScanAsync(progress, ct);
        }, r => found = r, abandon: false);
    }

    internal async Task ScanAll()
    {
        var letter = activeDrive ?? (volumes.Count > 0 ? volumes[0].Root[0] : (char?)null);
        if (letter is null || Shell.Busy) return;
        Notice = null;
        verified.Clear();
        thumbCache.Clear();
        var liveRoot = letter.Value + @":\";
        var snaps = Data.ShadowSnapshots();
        await Load(ct =>
        {
            session ??= Data.OpenRecovery(letter.Value);
            var progress = new Progress<ForensicScanProgress>(p => SetProgress(() =>
                Loc.T("rc.formatted.reading", Loc.Bytes(p.BytesRead), Loc.Bytes(p.TotalBytes), Loc.Number(p.FilesFound), ((int)Math.Round(p.ZeroPercent)).ToString()),
                p.TotalBytes > 0 ? (double)p.BytesRead / p.TotalBytes : null));
            return session.ScanAllAsync(liveRoot, snaps, progress, ct);
        }, res =>
        {
            found = res.Files;
            if (res.Cancelled)
                Notice = new(() => Loc.T("rc.partial.stopped", Loc.Number(res.Files.Count)));
            else if (res.TrimSuspected)
                Notice = new(() => Loc.T("rc.trim.allzero", ((int)Math.Round(res.ZeroPercent)).ToString()), Failed: true);
        }, abandon: false, stopButtonKey: "rc.stop");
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
                Loc.T("rc.formatted.reading", Loc.Bytes(p.BytesRead), Loc.Bytes(p.TotalBytes), Loc.Number(p.FilesFound), ((int)Math.Round(p.ZeroPercent)).ToString()),
                p.TotalBytes > 0 ? (double)p.BytesRead / p.TotalBytes : null));
            return session.ScanFormattedAsync(progress, ct);
        }, res =>
        {
            var seen = existing.Select(e => (e.ByteOffset ?? -1L, e.Size, e.Name)).ToHashSet();
            foreach (var item in res.Files)
                if (seen.Add((item.ByteOffset ?? -1L, item.Size, item.Name))) existing.Add(item);
            found = existing;
            if (res.Cancelled)
                Notice = new(() => Loc.T("rc.partial.stopped", Loc.Number(existing.Count)));
            else if (res.TrimSuspected)
                Notice = new(() => Loc.T("rc.trim.allzero", ((int)Math.Round(res.ZeroPercent)).ToString()), Failed: true);
        }, abandon: false, stopButtonKey: "rc.stop");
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

    internal async Task VerifyVisible()
    {
        if (list is null || Shell.Busy) return;
        var targets = list.SelectedItems.Count > 0
            ? list.Selected<DeletedFile>().ToList()
            : list.Items.Cast<Row>().Select(r => (DeletedFile)r.Tag!).Take(250).ToList();
        if (targets.Count == 0) return;

        var checkedMap = await Task.Run(() =>
        {
            var map = new Dictionary<DeletedFile, FileIntegrity>();
            foreach (var f in targets)
            {
                var res = session is not null
                    ? session.VerifyFile(f)
                    : f.Resident is not null
                        ? FileCarver.VerifyContent(f.Name, f.Resident)
                        : f.TrimZeroed ? FileIntegrity.AllZero : FileIntegrity.Unknown;
                map[f] = res;
            }
            return map;
        });

        foreach (var (k, v) in checkedMap) verified[k] = v;
        var ok = checkedMap.Values.Count(v => v is FileIntegrity.Verified or FileIntegrity.HeaderOk);
        var bad = checkedMap.Values.Count(v => v is FileIntegrity.Corrupted or FileIntegrity.AllZero);
        Notice = new(() => Loc.T("rc.verify.done", Loc.Number(checkedMap.Count), Loc.Number(ok), Loc.Number(bad)));
        Render();
    }

    internal async Task ShowPreview(DeletedFile? explicitFile = null)
    {
        var file = explicitFile ?? (list?.SelectedItems.Count == 1 ? (list.SelectedItems[0] as Row)?.Tag as DeletedFile : null);
        if (file is null) return;
        var bytes = session is not null ? session.ReadPreview(file) : file.Resident;
        var integrity = session is not null
            ? session.VerifyFile(file)
            : bytes is not null ? FileCarver.VerifyContent(file.Name, bytes) : FileIntegrity.Unknown;
        if (integrity != FileIntegrity.Unknown) verified[file] = integrity;
        await Shell.Info(() => Loc.T("rc.preview.title", file.Name), () => BuildPreviewContent(file, bytes, integrity));
    }

    static UIElement BuildPreviewContent(DeletedFile file, byte[]? bytes, FileIntegrity integrity)
    {
        var root = new StackPanel();
        var (intText, intColor) = integrity switch
        {
            FileIntegrity.Verified => (Loc.T("rc.int.verified"), "RecGood"),
            FileIntegrity.HeaderOk => (Loc.T("rc.int.header"), "RecPartial"),
            FileIntegrity.AllZero => (Loc.T("rc.trimzero"), "RecBad"),
            FileIntegrity.Corrupted => (Loc.T("rc.int.corrupted"), "RecBad"),
            _ => (State(file.State), "Texto2"),
        };

        var meta = Ui.MonoLine($"{Loc.Bytes(file.Size)} · {intText} · {file.SourceKind}", Ui.Small, intColor, FontWeights.SemiBold);
        meta.Margin = new(0, 0, 0, 10);
        root.Children.Add(meta);

        if (bytes is null || bytes.Length == 0)
        {
            root.Children.Add(Ui.Wrap(Loc.T("rc.preview.none"), Ui.Small, "Texto2"));
            return root;
        }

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
                root.Children.Add(new Border
                {
                    Background = Ui.Brush("Fundo"),
                    BorderBrush = Ui.Brush("BordaControle"),
                    BorderThickness = new(1),
                    CornerRadius = new(8),
                    Padding = new(8),
                    Child = new Image { Source = bmp, MaxWidth = 440, MaxHeight = 300, Stretch = Stretch.Uniform },
                });
                return root;
            }
            catch (Exception) { }
        }

        if (TextExts.Contains(ext))
        {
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
            root.Children.Add(new Border
            {
                Background = Ui.Brush("Fundo"),
                BorderBrush = Ui.Brush("BordaControle"),
                BorderThickness = new(1),
                CornerRadius = new(8),
                Padding = new(12),
                Child = box,
            });
            return root;
        }

        // Hex + ASCII dump seguro dos primeiros 256 bytes para inspecao forense de qualquer binario/PDF/MP4/RAW.
        var dumpLen = Math.Min(bytes.Length, 256);
        var hex = new StringBuilder();
        for (var i = 0; i < dumpLen; i += 16)
        {
            hex.Append(i.ToString("X4")).Append("  ");
            var rowLen = Math.Min(16, dumpLen - i);
            for (var j = 0; j < 16; j++)
            {
                if (j < rowLen) hex.Append(bytes[i + j].ToString("X2")).Append(' ');
                else hex.Append("   ");
            }
            hex.Append(' ');
            for (var j = 0; j < rowLen; j++)
            {
                var b = bytes[i + j];
                hex.Append(b is >= 32 and < 127 ? (char)b : '.');
            }
            if (i + 16 < dumpLen) hex.AppendLine();
        }
        root.Children.Add(new Border
        {
            Background = Ui.Brush("Fundo"),
            BorderBrush = Ui.Brush("BordaControle"),
            BorderThickness = new(1),
            CornerRadius = new(8),
            Padding = new(12),
            Child = new TextBlock
            {
                Text = hex.ToString(),
                FontFamily = Ui.Mono,
                FontSize = Ui.Small,
                Foreground = Ui.Brush("Texto"),
                TextWrapping = TextWrapping.NoWrap,
            },
        });
        return root;
    }

    async Task Recover(bool preserveStructure, DeletedFile? fallback = null)
    {
        var chosen = list?.Selected<DeletedFile>().ToList() ?? [];
        if (chosen.Count == 0 && fallback is not null) chosen = [fallback];
        if (chosen.Count == 0 || session is not { } open || await Shell.PickFolder() is not { } destination) return;
        // Recusado ou com erro: continua na lista.
        if (open.Refuse(destination) is { } refused)
        {
            Notice = new(() => Loc.T("rc.refused", Loc.Reason(refused)), Failed: true);
            Render();
            return;
        }
        await Operate(chosen.Count, (p, ct) => open.RecoverAsync(chosen, destination, p, ct, preserveStructure), Report);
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
