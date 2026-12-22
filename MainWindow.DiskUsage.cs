using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// « Espace disque » : ce qui prend de la place sur un lecteur, dossier par dossier (on descend d'un clic), et les plus gros
/// fichiers. Lecture seule : Centre PC ne supprime rien, il ouvre l'Explorateur au bon endroit.
/// </summary>
public partial class MainWindow
{
    private CancellationTokenSource _usageCts;
    private CancellationTokenSource _overviewCts;
    private string _usageRoot;
    /// <summary>Partie « Explorer les dossiers en détail » (repliée par défaut : réservée à ceux qui veulent fouiller).</summary>
    private StackPanel _usageDetail;
    private TextBlock _usageStatus;
    private StackPanel _usageHost;

    private static readonly Dictionary<StorageKind, string> StorageColors = new()
    {
        [StorageKind.MyFiles] = "#3B82F6", [StorageKind.Apps] = "#8B5CF6", [StorageKind.AppData] = "#F59E0B",
        [StorageKind.Other] = "#14B8A6", [StorageKind.System] = "#64748B",
    };

    /// <summary>
    /// « Libérer de l'espace » : chaque disque en une barre lisible (vos fichiers, applications et jeux, Windows…), une phrase
    /// qui dit s'il faut s'inquiéter, puis des pistes concrètes classées par place à gagner. Le détail dossier par dossier
    /// reste disponible, replié. Lecture seule : Centre PC montre, l'utilisateur décide.
    /// </summary>
    /// <summary>Vue principale de l'outil, et vue d'une piste (applications, dossier, fichiers temporaires) qui la remplace.</summary>
    private StackPanel _storageMain, _storageSub;
    private List<(DriveInfo drive, StackPanel card)> _storageCards;
    private StackPanel _storageIdeas;
    /// <summary>De la place a été libérée depuis la dernière mesure : la vue d'ensemble est remesurée au retour.</summary>
    private bool _storageChanged;
    /// <summary>Dernière mesure de chaque disque, pour remettre à jour l'espace libre sans tout remesurer.</summary>
    private readonly Dictionary<string, List<StoragePart>> _storageParts = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>La Corbeille a été ouverte : au retour dans Centre PC, l'espace libre est relu.</summary>
    private bool _storageRecycleOpened;

    private void BuildDiskUsageTool()
    {
        var host = DeviceTestHost;
        _storageMain = new StackPanel();
        _storageSub = new StackPanel { Visibility = Visibility.Collapsed };
        host.Children.Add(_storageMain);
        host.Children.Add(_storageSub);
        _storageChanged = false;
        BuildStorageMain(_storageMain);
    }

    private void BuildStorageMain(StackPanel main)
    {
        main.Children.Add(TestText(Loc.T("Storage.Intro"), 13.5, subtle: false));
        main.Children.Add(StorageReassurance(Loc.T("Storage.Reassurance")));

        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .OrderBy(d => IsSystemDrive(d) ? 0 : 1).ThenBy(d => d.Name).ToList();
        var cards = drives.Select(d => (drive: d, card: new StackPanel())).ToList();
        foreach (var (d, card) in cards) main.Children.Add(DriveFrame(d, card));

        main.Children.Add(Section(Loc.T("Storage.WhereToStart")));
        var ideas = new StackPanel();
        ideas.Children.Add(TestText(Loc.T("Storage.Measuring"), 12.5));
        main.Children.Add(ideas);

        // Détail dossier par dossier : replié, analysé seulement à la demande
        _usageDetail = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        var toggle = SmallButton("\uE8B7", Loc.T("Storage.ExploreFolders"), null, tip: Loc.T("Storage.ExploreFoldersTip"));
        toggle.Margin = new Thickness(0, 18, 0, 6);
        toggle.HorizontalAlignment = HorizontalAlignment.Left;
        toggle.Click += (_, _) => { if (_usageDetail.Visibility == Visibility.Visible) _usageDetail.Visibility = Visibility.Collapsed; else OpenUsageDetail(null); };
        main.Children.Add(toggle);
        main.Children.Add(_usageDetail);

        Activated -= StorageActivated;
        Activated += StorageActivated;
        _testCleanup = () =>
        {
            _usageCts?.Cancel(); _usageCts = null; _overviewCts?.Cancel(); _overviewCts = null; _storageSubCts?.Cancel(); _storageSubCts = null; CloseStorageZoom();
            Activated -= StorageActivated;
        };
        _storageCards = cards;
        _storageIdeas = ideas;
        _ = RunOverviewAsync(cards, ideas);
    }

    /// <summary>Affiche une piste à la place de la vue principale, avec un retour bien visible.</summary>
    private void ShowStorageSub(string title, string intro, FrameworkElement content)
    {
        _storageSub.Children.Clear();
        var back = SmallButton("\uE72B", Loc.T("Storage.Back"), (_, _) => ShowStorageMain());
        back.Margin = new Thickness(0, 0, 0, 12);
        back.HorizontalAlignment = HorizontalAlignment.Left;
        _storageSub.Children.Add(back);
        _storageSub.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        if (intro != null) _storageSub.Children.Add(TestText(intro, 13));
        _storageSub.Children.Add(content);
        _storageMain.Visibility = Visibility.Collapsed;
        _storageSub.Visibility = Visibility.Visible;
        ScrollStorageTop();
        back.Focus();
    }

    /// <summary>
    /// Retour dans Centre PC (après avoir vidé la Corbeille, fait le ménage dans l'Explorateur…) : l'espace libre et la
    /// Corbeille sont relus aussitôt. La place libérée sort de « Windows et système » (Corbeille) ; les autres parts gardent
    /// leur dernière mesure.
    /// </summary>
    private void StorageActivated(object sender, EventArgs e)
    {
        if (_testKind != "space" || _storageMain?.Visibility != Visibility.Visible || _storageCards == null) return;
        if (_overviewCts != null && _storageParts.Count < _storageCards.Count) return;   // première mesure en cours
        bool changed = false;
        foreach (var (drive, card) in _storageCards)
        {
            if (!_storageParts.TryGetValue(drive.Name, out var parts)) continue;
            DriveInfo now;
            try { now = new DriveInfo(drive.Name); if (!now.IsReady) continue; } catch { continue; }
            var free = parts.First(p => p.Kind == StorageKind.Free);
            if (Math.Abs(now.TotalFreeSpace - free.Bytes) < 1L << 20) continue;
            free.Bytes = now.TotalFreeSpace;
            long used = now.TotalSize - now.TotalFreeSpace;
            parts.First(p => p.Kind == StorageKind.System).Bytes = Math.Max(0, used - parts.Where(p => p.Kind is not (StorageKind.System or StorageKind.Free)).Sum(p => p.Bytes));
            ShowDrive(card, now, parts);
            changed = true;
        }
        if (changed || _storageRecycleOpened)
        {
            _storageRecycleOpened = false;
            var system = _storageCards.FirstOrDefault(c => IsSystemDrive(c.drive));
            if (system.drive != null && _storageParts.TryGetValue(system.drive.Name, out var sp)) ShowIdeas(_storageIdeas, sp);
        }
    }

    private void ShowStorageMain()
    {
        CloseStorageZoom();
        _storageSub.Children.Clear();
        _storageSub.Visibility = Visibility.Collapsed;
        _storageMain.Visibility = Visibility.Visible;
        ScrollStorageTop();
        if (_storageChanged && _storageCards != null) { _storageChanged = false; _ = RunOverviewAsync(_storageCards, _storageIdeas); }
    }

    private void ScrollStorageTop()
    {
        for (DependencyObject d = DeviceTestHost; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is ScrollViewer sv) { sv.ScrollToTop(); break; }
    }

    private static bool IsSystemDrive(DriveInfo d) =>
        string.Equals(d.Name, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);

    /// <summary>Bandeau vert rassurant (même présentation que le plan de rangement).</summary>
    private Border StorageReassurance(string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = "\uE72E", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 14, Foreground = Brushes.MediumSeaGreen, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        sp.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, MaxWidth = 760, VerticalAlignment = VerticalAlignment.Center });
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x1A, 0x10, 0xB9, 0x81)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0x10, 0xB9, 0x81)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 14),
            HorizontalAlignment = HorizontalAlignment.Left, Child = sp
        };
    }

    private Border DriveFrame(DriveInfo d, StackPanel card) => new()
    {
        Background = (Brush)FindResource("Surface2"), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 12, 16, 12),
        Margin = new Thickness(0, 0, 0, 10), Child = card
    };

    private async Task RunOverviewAsync(List<(DriveInfo drive, StackPanel card)> cards, StackPanel ideas)
    {
        _overviewCts?.Cancel();
        var cts = _overviewCts = new CancellationTokenSource();
        List<StoragePart> systemParts = null;
        foreach (var (drive, card) in cards)
        {
            ShowDrive(card, drive, null);
            try
            {
                var parts = await Task.Run(() => StorageOverview.Measure(drive,
                    p => Dispatcher.InvokeAsync(() => { if (_overviewCts == cts) ShowDrive(card, drive, p); }), cts.Token), cts.Token);
                if (_overviewCts != cts) return;
                _storageParts[drive.Name] = parts;
                RecordStorage(drive, parts);
                ShowDrive(card, drive, parts);
                if (IsSystemDrive(drive)) { systemParts = parts; ShowIdeas(ideas, parts); }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log.Error("Vue d'ensemble du disque " + drive.Name, ex); }
        }
        if (systemParts == null && _overviewCts == cts) ShowIdeas(ideas, null);
    }

    /// <summary>Carte d'un disque : titre, phrase d'état, barre en couleurs, légende en mots, et vos dossiers cliquables.</summary>
    private void ShowDrive(StackPanel card, DriveInfo d, List<StoragePart> parts)
    {
        card.Children.Clear();
        bool system = IsSystemDrive(d);
        long total = d.TotalSize, free = d.TotalFreeSpace, used = total - free;
        var letter = d.Name.TrimEnd('\\');
        var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? letter : $"{letter} ({d.VolumeLabel})";

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        // Accès direct au disque dans l'Explorateur, pour ceux qui préfèrent faire le ménage eux-mêmes
        var root = d.Name;
        var open = SmallButton("\uE8B7", Loc.T("DiskUsage.OpenFileExplorer"), (_, _) => OpenDrive(root));
        open.Margin = new Thickness(12, 0, 0, 0);
        open.Padding = new Thickness(10, 4, 10, 4);
        DockPanel.SetDock(open, Dock.Right);
        head.Children.Add(open);
        var size = new TextBlock { Text = Loc.F("Storage.UsedOf", AppFootprint.Format(used), AppFootprint.Format(total)), Style = (Style)FindResource("Subtle"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(size, Dock.Right);
        head.Children.Add(size);
        head.Children.Add(new TextBlock { Text = system ? Loc.F("Storage.WindowsDrive", label) : label, FontWeight = FontWeights.SemiBold, FontSize = 15 });
        card.Children.Add(head);

        // Une phrase : faut-il s'inquiéter ?
        double pct = total > 0 ? free * 100.0 / total : 100;
        var (text, color) = pct < 5 || free < 5e9 ? (Loc.F(system ? "Storage.AlmostFullSystem" : "Storage.AlmostFull", AppFootprint.Format(free)), "#EF4444")
            : pct < 10 || free < 10e9 ? (Loc.F("Storage.FillingUp", AppFootprint.Format(free)), "#F59E0B")
            : (Loc.F("Storage.EnoughSpace", AppFootprint.Format(free)), "#10B981");
        var state = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        state.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = HexBrush(color), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        state.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 });
        card.Children.Add(state);

        // Barre : une couleur par famille ; ce qui n'est pas encore mesuré reste gris clair
        var bar = new Grid { Height = 18, ClipToBounds = true };
        var track = new Border { CornerRadius = new CornerRadius(9), Background = (Brush)FindResource("Surface"), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1) };
        var segs = new List<(long bytes, Brush brush, string name)>();
        long known = 0;
        if (parts != null)
            foreach (var p in parts.Where(x => x.Kind != StorageKind.Free && !x.Pending && x.Bytes > 0))
            {
                segs.Add((p.Bytes, HexBrush(StorageColors[p.Kind]), KindName(p.Kind, system)));
                known += p.Bytes;
            }
        if (used - known > 0) segs.Add((used - known, new SolidColorBrush(Color.FromArgb(0x55, 0x94, 0xA3, 0xB8)), Loc.T("Storage.Measuring")));
        segs.Add((free, Brushes.Transparent, Loc.T("Storage.Kind.Free")));
        var row = new Grid { Margin = new Thickness(1) };
        for (int i = 0; i < segs.Count; i++)
        {
            var (bytes, brush, name) = segs[i];
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(bytes, total / 400.0), GridUnitType.Star) });
            var seg = new Border
            {
                Background = brush, ToolTip = $"{name} : {AppFootprint.Format(bytes)}",
                CornerRadius = new CornerRadius(i == 0 ? 8 : 0, i == segs.Count - 1 ? 8 : 0, i == segs.Count - 1 ? 8 : 0, i == 0 ? 8 : 0)
            };
            Grid.SetColumn(seg, i);
            row.Children.Add(seg);
        }
        bar.Children.Add(track);
        bar.Children.Add(row);
        System.Windows.Automation.AutomationProperties.SetName(bar, string.Join(", ", segs.Select(x => $"{x.name} {AppFootprint.Format(x.bytes)}")));
        card.Children.Add(bar);

        // Légende en mots (la couleur n'est jamais la seule information)
        var legend = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (parts != null)
            foreach (var p in parts.Where(x => x.Kind != StorageKind.Free && (x.Pending || x.Bytes > 0)))
                legend.Children.Add(LegendItem(StorageColors[p.Kind], KindName(p.Kind, system), p.Pending ? "…" : AppFootprint.Format(p.Bytes), KindTip(p.Kind, system)));
        legend.Children.Add(LegendItem(null, Loc.T("Storage.Kind.Free"), AppFootprint.Format(free), null));
        card.Children.Add(legend);

        // Vos dossiers : un clic montre ce qu'il y a dedans, du plus gros au plus petit
        var mine = parts?.FirstOrDefault(p => p.Kind == StorageKind.MyFiles && !p.Pending)?.Folders.Where(f => f.Bytes >= 1L << 20).ToList();
        if (mine is { Count: > 0 })
        {
            var line = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            line.Children.Add(new TextBlock { Text = Loc.T("Storage.InYourFiles"), Style = (Style)FindResource("Subtle"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 6) });
            foreach (var (key, path, bytes) in mine)
            {
                var target = path;
                var folderKey = key;
                var b = SmallButton(null, $"{Loc.T(key)}  {AppFootprint.Format(bytes)}", (_, _) => ShowFilesSub(folderKey, target), tip: Loc.T("Storage.SeeInside"));
                b.Margin = new Thickness(4, 0, 0, 6);
                b.Padding = new Thickness(10, 4, 10, 4);
                line.Children.Add(b);
            }
            card.Children.Add(line);
        }
        if (parts != null && parts.All(p => !p.Pending)) AddStorageTrend(card, d, system);
    }

    private static Brush HexBrush(string hex) => (Brush)new BrushConverter().ConvertFromString(hex);

    private static string KindName(StorageKind k, bool system) =>
        k == StorageKind.System && !system ? Loc.T("Storage.Kind.SystemOther") : Loc.T("Storage.Kind." + k);
    private static string KindTip(StorageKind k, bool system) =>
        k == StorageKind.System && !system ? Loc.T("Storage.Tip.SystemOther") : Loc.T("Storage.Tip." + k);

    private FrameworkElement LegendItem(string color, string name, string size, string tip)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 6) };
        sp.Children.Add(new Border
        {
            Width = 12, Height = 12, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0),
            Background = color == null ? Brushes.Transparent : HexBrush(color), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(color == null ? 1 : 0)
        });
        sp.Children.Add(new TextBlock { Text = name, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = "  " + size, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (tip != null) sp.Children.Add(new InfoTip { Text = tip, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    /// <summary>
    /// « Par où commencer ? » : pistes concrètes, de la plus rentable à la moins rentable. Chacune dit ce qu'elle concerne,
    /// combien de place est en jeu, et ouvre l'endroit où l'utilisateur choisit lui-même.
    /// </summary>
    /// <summary>Numéro de la dernière construction des pistes : une mesure partie avant n'ajoute plus sa carte.</summary>
    private int _ideasGeneration;

    private void ShowIdeas(StackPanel ideas, List<StoragePart> parts)
    {
        ideas.Children.Clear();
        int gen = ++_ideasGeneration;
        var list = new List<(long bytes, FrameworkElement card)>();
        var apps = parts?.FirstOrDefault(p => p.Kind == StorageKind.Apps)?.Bytes ?? 0;
        list.Add((apps, IdeaCard("\uE71D", "#8B5CF6", Loc.T("Storage.Idea.Apps"), apps, Loc.T("Storage.Idea.AppsText"),
            Loc.T("Storage.Idea.AppsButton"), ShowAppsSub)));
        var mine = parts?.FirstOrDefault(p => p.Kind == StorageKind.MyFiles)?.Folders ?? new();
        foreach (var (key, path, bytes) in mine)
        {
            var (k, target) = (key, path);
            if (key == "Storage.Downloads" && bytes >= 1L << 30)
                list.Add((bytes, IdeaCard("\uE896", "#3B82F6", Loc.T(key), bytes, Loc.T("Storage.Idea.DownloadsText"), Loc.T("Storage.Idea.SeeBiggest"), () => ShowFilesSub(k, target))));
            else if (key == "Storage.Videos" && bytes >= 5L << 30)
                list.Add((bytes, IdeaCard("\uE714", "#3B82F6", Loc.T(key), bytes, Loc.T("Storage.Idea.VideosText"), Loc.T("Storage.Idea.SeeBiggest"), () => ShowFilesSub(k, target))));
        }
        long bin = StorageOverview.RecycleBinBytes();
        if (bin >= 500L << 20)
            list.Add((bin, IdeaCard("\uE74D", "#EF4444", Loc.T("Storage.Idea.RecycleBin"), bin, Loc.T("Storage.Idea.RecycleBinText"),
                Loc.T("Storage.Idea.RecycleBinButton"), () => { _storageRecycleOpened = true; OpenTarget("shell:RecycleBinFolder"); })));
        foreach (var (_, card) in list.OrderByDescending(x => x.bytes)) ideas.Children.Add(card);
        // Fichiers en double : recherche longue, lancée seulement à la demande (pas de taille d'avance)
        ideas.Children.Add(IdeaCard("\uE8C8", "#14B8A6", Loc.T("Storage.Duplicates.Title"), -1, Loc.T("Storage.Idea.DuplicatesText"),
            Loc.T("Storage.Idea.DuplicatesButton"), ShowDuplicatesSub));
        // Mesures rapides faites à part : chaque carte se range à sa place quand sa taille est connue
        _ = ShowTempIdeaAsync(ideas, gen);
        _ = ShowInstallersIdeaAsync(ideas, gen);
        _ = ShowWindowsFilesIdeaAsync(ideas, gen);
        _ = ShowMovesIdeasAsync(ideas, gen, mine);
    }

    private async Task ShowTempIdeaAsync(StackPanel ideas, int gen)
    {
        List<TempGroup> groups;
        try { groups = await Task.Run(() => TempCleanup.Scan(DateTime.Now, CancellationToken.None)); }
        catch (Exception ex) { Log.Error("Fichiers temporaires", ex); groups = new(); }
        long bytes = groups.Sum(g => g.Bytes);
        if (gen != _ideasGeneration) return;
        PlaceIdea(ideas, IdeaCard("\uE7F8", "#64748B", Loc.T("Storage.Idea.Windows"), bytes,
            bytes >= 1L << 20 ? Loc.T("Storage.Idea.TempText") : Loc.T("Storage.Idea.TempNothing"),
            Loc.T("Storage.Idea.TempButton"), () => ShowTempSub(groups)), bytes);
    }

    private async Task ShowInstallersIdeaAsync(StackPanel ideas, int gen)
    {
        List<UsedInstaller> found;
        try { found = await Task.Run(() => FindUsedInstallers(CancellationToken.None)); }
        catch (Exception ex) { Log.Error("Programmes d'installation déjà utilisés", ex); return; }
        long bytes = found.Sum(i => i.Bytes);
        if (found.Count == 0 || bytes < 20L << 20 || gen != _ideasGeneration) return;
        PlaceIdea(ideas, IdeaCard("\uE7B8", "#3B82F6", Loc.T("Storage.Installers.Title"), bytes, Loc.F("Storage.Idea.InstallersText", found.Count),
            Loc.T("Storage.Idea.SeeThem"), ShowInstallersSub), bytes);
    }

    /// <summary>Range une carte parmi les pistes, de la plus grande place à gagner à la plus petite (taille inconnue en dernier).</summary>
    private static void PlaceIdea(StackPanel ideas, FrameworkElement card, long bytes)
    {
        int i = 0;
        while (i < ideas.Children.Count && ideas.Children[i] is FrameworkElement f && f.Tag is long b && b >= bytes) i++;
        ideas.Children.Insert(i, card);
    }

    private FrameworkElement IdeaCard(string glyph, string color, string title, long bytes, string text, string button, Action click)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Background = HexBrush(color), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 14, 0) };
        icon.Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 16, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(icon);
        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var t = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap };
        t.Inlines.Add(new System.Windows.Documents.Run(title));
        if (bytes > 0) t.Inlines.Add(new System.Windows.Documents.Run("  ·  " + AppFootprint.Format(bytes)) { Foreground = (Brush)FindResource("Accent") });
        body.Children.Add(t);
        body.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("Subtle"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        Grid.SetColumn(body, 1); grid.Children.Add(body);
        var b = SmallButton(null, button, (_, _) => click());
        b.Margin = new Thickness(14, 0, 0, 0);
        b.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(b, 2); grid.Children.Add(b);
        return new Border { Background = (Brush)FindResource("Surface2"), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 8), Child = grid,
                            Tag = bytes >= 0 ? (object)bytes : null };
    }

    /// <summary>Ouvre le détail dossier par dossier, sur un dossier précis (null : le dernier choisi, ou vos fichiers).</summary>
    private void OpenUsageDetail(string folder)
    {
        if (_usageDetail == null) return;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (_usageDetail.Children.Count == 0)
        {
            _usageDetail.Children.Add(TestText(Loc.T("DiskUsage.SeeWhatTakesUp") + Loc.T("DiskUsage.CleanUpFileExplorer")));
            var roots = new List<(string, object)> { (Loc.T("DiskUsage.MyFiles"), profile) };
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                roots.Add((Loc.F("DiskUsage.Used", d.Name.TrimEnd('\\'), AppFootprint.Format(d.TotalSize - d.TotalFreeSpace), AppFootprint.Format(d.TotalSize)), d.Name));
            _usageStatus = TestText("", 13);
            _usageHost = new StackPanel();
            _usageDetail.Children.Add(Choices(roots, _usageRoot ?? profile, v => { _usageRoot = (string)v; _ = RunDiskUsageAsync(_usageStatus, _usageHost); }));
            _usageDetail.Children.Add(_usageStatus);
            _usageDetail.Children.Add(_usageHost);
        }
        var root = folder ?? _usageRoot ?? profile;
        bool rerun = folder != null || _usageHost.Children.Count == 0 || root != _usageRoot;
        _usageRoot = root;
        _usageDetail.Visibility = Visibility.Visible;
        if (rerun) _ = RunDiskUsageAsync(_usageStatus, _usageHost);
        _usageDetail.BringIntoView();
    }

    private async Task RunDiskUsageAsync(TextBlock status, StackPanel host)
    {
        _usageCts?.Cancel();
        var cts = _usageCts = new CancellationTokenSource();
        var root = _usageRoot;
        host.Children.Clear();
        status.Text = Loc.T("DiskUsage.Analyzing");
        var progress = new Progress<string>(p => { if (_usageCts == cts) status.Text = Loc.T("DiskUsage.Analyzing2") + Shorten(p, 90); });
        UsageResult result;
        try { result = await Task.Run(() => DiskUsage.Scan(root, progress, cts.Token), cts.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Log.Error("Espace disque", ex); if (_usageCts == cts) status.Text = Loc.F("DiskUsage.AnalysisFailed", ex.Message); return; }
        if (_usageCts != cts || _testKind != "space") return;
        status.Text = Loc.F("DiskUsage.FilesFolders", AppFootprint.Format(result.Root.Size), result.Root.Files, result.Folders)
            + (result.Root.Partial ? Loc.T("DiskUsage.SomeSystemFoldersT") : "");
        ShowUsageNode(host, result, result.Root);
    }

    private static string Shorten(string path, int max) => path.Length <= max ? path : path[..(max / 2 - 2)] + "…" + path[^(max / 2 - 2)..];

    private void ShowUsageNode(StackPanel host, UsageResult result, UsageNode node)
    {
        host.Children.Clear();

        // Fil d'Ariane : chaque niveau est cliquable pour remonter
        var crumbs = new WrapPanel { Margin = new Thickness(0, 4, 0, 10) };
        var chain = new List<UsageNode>();
        for (var n = node; n != null; n = n.Parent) chain.Insert(0, n);
        foreach (var n in chain)
        {
            var target = n;
            if (crumbs.Children.Count > 0) crumbs.Children.Add(new TextBlock { Text = "›", Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 });
            if (n == node) crumbs.Children.Add(new TextBlock { Text = $"{n.Name}  ·  {AppFootprint.Format(n.Size)}", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            else
            {
                var b = SmallButton(null, n.Name, (_, _) => ShowUsageNode(host, result, target));
                b.Margin = new Thickness(0);
                b.Padding = new Thickness(8, 3, 8, 3);
                crumbs.Children.Add(b);
            }
        }
        var open = SmallButton("", Loc.T("DiskUsage.OpenFileExplorer"), (_, _) => DocumentLibrary.ShowInExplorer(node.Path));
        open.Margin = new Thickness(14, 0, 0, 0);
        crumbs.Children.Add(open);
        host.Children.Add(crumbs);

        // Sous-dossiers, du plus gros au plus petit ; les fichiers placés directement dans le dossier forment une ligne à part
        var rows = node.Children.Select(c => (name: c.Name, size: c.Size, child: c)).ToList();
        if (node.OwnSize > 0) rows.Add((Loc.T("DiskUsage.FilesFolder"), node.OwnSize, null));
        long max = rows.Count == 0 ? 1 : Math.Max(1, rows.Max(r => r.size));
        int shown = 0;
        long rest = 0; int restCount = 0;
        foreach (var (name, size, child) in rows.OrderByDescending(r => r.size))
        {
            // Liste courte : au-delà de 14 lignes, ou sous 0,5 % du dossier, le reste est regroupé
            if (shown >= 14 || (shown >= 5 && size < node.Size / 200)) { rest += size; restCount++; continue; }
            shown++;
            host.Children.Add(UsageRow(name, size, node.Size, max, child?.Partial == true,
                child == null ? null : () => { if (child.Children.Count > 0 || child.OwnSize > 0) ShowUsageNode(host, result, child); else DocumentLibrary.ShowInExplorer(child.Path); },
                child == null ? null : child.Path));
        }
        if (restCount > 0) host.Children.Add(TestText(Loc.F("DiskUsage.OtherSmallerItem", restCount, AppFootprint.Format(rest)), 12));
        if (rows.Count == 0) host.Children.Add(TestText(Loc.T("DiskUsage.FolderEmpty"), 12.5));

        // Plus gros fichiers (de tout ce qui a été analysé, limités au dossier affiché)
        var prefix = node.Path.EndsWith('\\') ? node.Path : node.Path + "\\";
        var big = result.BiggestFiles.Where(f => f.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Take(10).ToList();
        if (big.Count > 0)
        {
            host.Children.Add(Section(Loc.T("DiskUsage.LargestFiles")));
            long bmax = Math.Max(1, big[0].Size);
            foreach (var (path, size) in big)
            {
                var p = path;
                var row = UsageRow(System.IO.Path.GetFileName(p), size, node.Size, bmax, false, () => DocumentLibrary.ShowInExplorer(p), p);
                host.Children.Add(row);
            }
            host.Children.Add(TestText(Loc.T("DiskUsage.ClickShowsFile"), 12));
        }
    }

    /// <summary>Ligne « nom — barre — taille — part » ; cliquable quand une action est fournie.</summary>
    private FrameworkElement UsageRow(string name, long size, long total, long max, bool partial, Action click, string tip)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        grid.Children.Add(new TextBlock { Text = name + (partial ? "  " + Loc.T("DiskUsage.PartialTag") : ""), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                                          FontWeight = click != null ? FontWeights.SemiBold : FontWeights.Normal });
        var track = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = (Brush)FindResource("Surface2"), Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var barGrid = new Grid();
        double part = Math.Clamp(size / (double)max, 0.004, 1);
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(part, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - part, GridUnitType.Star) });
        barGrid.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = (Brush)FindResource("Accent") });
        track.Child = barGrid;
        Grid.SetColumn(track, 1); grid.Children.Add(track);
        var sizeText = new TextBlock { Text = AppFootprint.Format(size), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(sizeText, 2); grid.Children.Add(sizeText);
        var share = new TextBlock { Text = total > 0 ? $"{size * 100.0 / total:0} %" : "", Style = (Style)FindResource("Subtle"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(share, 3); grid.Children.Add(share);

        if (click == null) return new Border { Padding = new Thickness(10, 7, 10, 7), Child = grid, ToolTip = tip };
        var b = new Button { Content = grid, Template = RowTemplate, Cursor = Cursors.Hand, HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = tip };
        b.Click += (_, _) => click();
        var holder = new Border { Padding = new Thickness(10, 7, 10, 7), CornerRadius = new CornerRadius(8), Child = b, Background = Brushes.Transparent };
        holder.MouseEnter += (_, _) => holder.Background = (Brush)FindResource("Hover");
        holder.MouseLeave += (_, _) => holder.Background = Brushes.Transparent;
        return holder;
    }
}
