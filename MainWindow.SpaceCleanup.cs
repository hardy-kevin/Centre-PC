using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Pistes de « Libérer de l'espace », ouvertes dans l'outil lui-même (on ne quitte pas l'écran) : applications par taille,
/// plus gros fichiers d'un dossier (mis à la Corbeille sur choix explicite), fichiers temporaires sans utilité (retirés
/// après confirmation). L'utilisateur voit toujours ce qui part, et la place réellement libérée.
/// </summary>
public partial class MainWindow
{
    private CancellationTokenSource _storageSubCts;

    // ---------------------------------------------------------------- Applications et jeux

    private void ShowAppsSub()
    {
        var status = TestText(Loc.T("Storage.Apps.Loading"), 12.5);
        var list = new StackPanel();
        var content = new StackPanel();
        content.Children.Add(status);
        content.Children.Add(list);
        ShowStorageSub(Loc.T("Storage.Idea.Apps"), Loc.T("Storage.Apps.Intro"), content);
        _ = LoadAppsSubAsync(status, list);
    }

    private async Task LoadAppsSubAsync(TextBlock status, StackPanel list)
    {
        _storageSubCts?.Cancel();
        var cts = _storageSubCts = new CancellationTokenSource();
        var rows = NewManagerRows();
        try
        {
            var installed = await Task.Run(() => AppUninstaller.ReadInstalled());
            var plans = await Task.Run(() => rows.Select(r => PlanFor(r, installed)).ToList(), cts.Token);
            for (int i = 0; i < rows.Count; i++) rows[i].Plan = plans[i];
            await MeasureRowsAsync(rows, n => { if (_storageSubCts == cts) status.Text = Loc.F("Storage.Apps.Progress", n, rows.Count); }, cts.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            Log.Error("Libérer de l'espace : applications", ex);
            status.Text = Loc.T("Manager.ListInstalledProgramsUnavailable");
            return;
        }
        if (_storageSubCts != cts) return;
        var shown = rows.Where(r => r.Footprint != null && r.Footprint.Bytes >= 50L << 20).OrderByDescending(r => r.SizeBytes).ToList();
        status.Text = Loc.F("Storage.Apps.Summary", shown.Count, AppFootprint.Format(shown.Sum(r => r.Footprint.Bytes)));
        foreach (var r in shown) list.Children.Add(AppSizeRow(r));
    }

    private FrameworkElement AppSizeRow(ManagedAppRow r)
    {
        var grid = new Grid { DataContext = r };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement icon = r.App.Icon != null
            ? new System.Windows.Controls.Image { Source = r.App.Icon, Width = 30, Height = 30 }
            : new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = r.App.ThemeBrush,
                           Child = new TextBlock { Text = r.App.Initial, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        icon.Margin = new Thickness(0, 0, 12, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(icon);

        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        body.Children.Add(new TextBlock { Text = r.Name, FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis });
        // Pas utilisée depuis longtemps : mis en évidence, c'est souvent la meilleure piste
        bool old = r.LastUse is DateTime d && DateTime.Now - d > TimeSpan.FromDays(180);
        var use = new TextBlock { Text = r.LastUseText ?? Loc.T("Storage.Apps.UseUnknown"), FontSize = 12, Style = old ? null : (Style)FindResource("Subtle") };
        if (old) use.Foreground = HexBrush("#F59E0B");
        body.Children.Add(use);
        var st = new TextBlock { FontSize = 12, Foreground = (Brush)FindResource("Accent"), TextWrapping = TextWrapping.Wrap };
        st.SetBinding(TextBlock.TextProperty, nameof(ManagedAppRow.Status));
        st.SetBinding(VisibilityProperty, new Binding(nameof(ManagedAppRow.HasStatus)) { Converter = new BooleanToVisibilityConverter() });
        body.Children.Add(st);
        Grid.SetColumn(body, 1); grid.Children.Add(body);

        var size = new TextBlock { Text = r.SizeText, FontWeight = FontWeights.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 14, 0), ToolTip = r.SizeTip };
        Grid.SetColumn(size, 2); grid.Children.Add(size);

        var b = new Button { Style = (Style)FindResource("BaseButton"), MinWidth = 120, VerticalAlignment = VerticalAlignment.Center };
        b.SetBinding(ContentProperty, nameof(ManagedAppRow.ActionText));
        b.SetBinding(IsEnabledProperty, nameof(ManagedAppRow.CanAct));
        b.Click += async (_, _) => { if (await UninstallRowAsync(r)) _storageChanged = true; };
        Grid.SetColumn(b, 3); grid.Children.Add(b);
        return new Border { Background = (Brush)FindResource("Surface2"), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8), Child = grid };
    }

    // ---------------------------------------------------------------- Plus gros fichiers d'un dossier

    private void ShowFilesSub(string key, string folder)
    {
        var status = TestText(Loc.T("DiskUsage.Analyzing"), 12.5);
        var list = new StackPanel();
        var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        var content = new StackPanel();
        content.Children.Add(status);
        content.Children.Add(list);
        content.Children.Add(footer);
        var intro = key == "Storage.Downloads" ? Loc.T("Storage.Files.DownloadsIntro") : Loc.T("Storage.Files.Intro");
        ShowStorageSub(Loc.T(key), intro, content);
        _ = LoadFilesSubAsync(folder, status, list, footer);
    }

    private async Task LoadFilesSubAsync(string folder, TextBlock status, StackPanel list, DockPanel footer)
    {
        _storageSubCts?.Cancel();
        var cts = _storageSubCts = new CancellationTokenSource();
        UsageResult result;
        try { result = await Task.Run(() => DiskUsage.Scan(folder, null, cts.Token), cts.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Log.Error("Libérer de l'espace : dossier", ex); status.Text = Loc.F("DiskUsage.AnalysisFailed", ex.Message); return; }
        if (_storageSubCts != cts) return;
        var files = result.BiggestFiles.Where(f => f.Size >= 1L << 20).ToList();
        status.Text = files.Count == 0 ? Loc.T("Storage.Files.Nothing") : Loc.F("Storage.Files.Summary", AppFootprint.Format(result.Root.Size), files.Count);
        if (files.Count == 0) return;

        BuildRecycleList(list, footer, files.Select(f => (f.Path, f.Size, FileDetail(f.Path, folder))).ToList());
    }

    /// <summary>« Programme d'installation · modifié le 12/03/2026 · sous-dossier ».</summary>
    private static string FileDetail(string path, string folder)
    {
        string when = "";
        try { when = Loc.F("Storage.Files.Modified", File.GetLastWriteTime(path).ToString("d", Loc.Culture)); } catch { }
        var sub = Path.GetDirectoryName(path);
        var where = folder == null || StorageOverview.Same(sub, folder) ? "" : " · " + Path.GetRelativePath(folder, sub);
        return Loc.T(FileKinds.KeyOf(path)) + " · " + when + where;
    }

    /// <summary>
    /// Liste de fichiers à cocher, puis « Mettre à la Corbeille » avec récapitulatif. Rien n'est coché d'avance ; les
    /// fichiers partis disparaissent de la liste, ceux qui n'ont pas pu partir sont signalés.
    /// </summary>
    private void BuildRecycleList(StackPanel list, DockPanel footer, List<(string Path, long Size, string Detail)> files)
    {
        var picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sizes = files.ToDictionary(f => f.Path, f => f.Size, StringComparer.OrdinalIgnoreCase);
        var rowsByPath = new Dictionary<string, FrameworkElement>(StringComparer.OrdinalIgnoreCase);
        var summary = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Style = (Style)FindResource("Subtle"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        var recycle = TestButton("\uE74D", Loc.T("Storage.Files.ToRecycleBin"), () => { }, accent: true);
        recycle.Margin = new Thickness(12, 0, 0, 0);
        void Refresh()
        {
            recycle.IsEnabled = picked.Count > 0;
            summary.Text = picked.Count == 0 ? Loc.T("Storage.Files.PickHint") : Loc.F("Storage.Files.Picked", picked.Count, AppFootprint.Format(picked.Sum(p => sizes[p])));
        }
        foreach (var (path, size, detail) in files)
        {
            var row = FileRow(path, size, detail, on => { if (on) picked.Add(path); else picked.Remove(path); Refresh(); });
            rowsByPath[path] = row;
            list.Children.Add(row);
        }
        recycle.Click += async (_, _) =>
        {
            var chosen = picked.ToList();
            if (await RecycleWithConfirmAsync(chosen, sizes) is not { } done) return;
            foreach (var p in done) { list.Children.Remove(rowsByPath[p]); picked.Remove(p); }
            Refresh();
        };
        footer.Children.Clear();
        DockPanel.SetDock(recycle, Dock.Right);
        footer.Children.Add(recycle);
        footer.Children.Add(summary);
        footer.Visibility = Visibility.Visible;
        Refresh();
    }

    /// <summary>Récapitulatif, mise à la Corbeille, message ; renvoie les fichiers partis (null : annulé).</summary>
    private async Task<List<string>> RecycleWithConfirmAsync(List<string> chosen, IReadOnlyDictionary<string, long> sizes)
    {
        if (chosen.Count == 0) return null;
        var names = string.Join("\n", chosen.Take(12).Select(p => "• " + Path.GetFileName(p))) + (chosen.Count > 12 ? "\n…" : "");
        if (MessageBox.Show(Loc.F("Storage.Files.Confirm", chosen.Count, AppFootprint.Format(chosen.Sum(p => sizes[p])), names), Loc.T("App.Name"),
                            MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return null;
        var done = await Task.Run(() => Recycler.Send(chosen));
        _storageChanged |= done.Count > 0;
        int failed = chosen.Count - done.Count;
        ShowToast(failed == 0 ? Loc.F("Storage.Files.Recycled", done.Count) : Loc.F("Storage.Files.RecycledSome", done.Count, failed));
        return done;
    }

    private FrameworkElement FileRow(string path, long size, string detail, Action<bool> pick)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var check = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        System.Windows.Automation.AutomationProperties.SetName(check, Path.GetFileName(path));
        check.Checked += (_, _) => pick(true);
        check.Unchecked += (_, _) => pick(false);
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(check);
        left.Children.Add(PreviewThumb(path, 52));
        grid.Children.Add(left);

        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        body.Children.Add(new TextBlock { Text = Path.GetFileName(path), FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = path });
        body.Children.Add(new TextBlock { Text = detail, Style = (Style)FindResource("Subtle"), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(body, 1); grid.Children.Add(body);

        var sz = new TextBlock { Text = AppFootprint.Format(size), FontWeight = FontWeights.SemiBold, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        Grid.SetColumn(sz, 2); grid.Children.Add(sz);
        var see = SmallButton("\uE8B7", Loc.T("Storage.Files.Show"), (_, _) => DocumentLibrary.ShowInExplorer(path));
        see.Margin = new Thickness(0);
        Grid.SetColumn(see, 3); grid.Children.Add(see);
        return new Border { Background = (Brush)FindResource("Surface2"), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 6), Child = grid };
    }

    // ---------------------------------------------------------------- Programmes d'installation déjà utilisés

    private static List<UsedInstaller> FindUsedInstallers(CancellationToken ct)
    {
        var names = AppUninstaller.ReadInstalled().Select(e => e.DisplayName).ToList();   // à jour : une application tout juste installée compte
        var folders = StorageOverview.UserFolders().Where(f => f.Key is "Storage.Downloads" or "Storage.Desktop").Select(f => f.Path);
        return SpaceFinder.FindUsedInstallers(folders, names, DateTime.Now, ct);
    }

    private void ShowInstallersSub()
    {
        var status = TestText(Loc.T("DiskUsage.Analyzing"), 12.5);
        var list = new StackPanel();
        var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        var content = new StackPanel();
        var recent = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        content.Children.Add(recent);
        content.Children.Add(status);
        content.Children.Add(list);
        content.Children.Add(footer);
        ShowStorageSub(Loc.T("Storage.Installers.Title"), Loc.T("Storage.Installers.Intro"), content);
        _ = AddRecentDownloadsAsync(recent);
        _ = LoadInstallersSubAsync(status, list, footer);
    }

    private async Task LoadInstallersSubAsync(TextBlock status, StackPanel list, DockPanel footer)
    {
        _storageSubCts?.Cancel();
        var cts = _storageSubCts = new CancellationTokenSource();
        List<UsedInstaller> found;
        try { found = await Task.Run(() => FindUsedInstallers(cts.Token), cts.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Log.Error("Libérer de l'espace : programmes d'installation", ex); status.Text = Loc.F("DiskUsage.AnalysisFailed", ex.Message); return; }
        if (_storageSubCts != cts) return;
        status.Text = found.Count == 0 ? Loc.T("Storage.Installers.Nothing") : Loc.F("Storage.Installers.Summary", found.Count, AppFootprint.Format(found.Sum(i => i.Bytes)));
        if (found.Count == 0) return;
        BuildRecycleList(list, footer, found.Select(i => (i.Path, i.Bytes, Loc.F("Storage.Installers.IsInstalled", i.InstalledAs) + " · " + FileDetail(i.Path, null))).ToList());
    }

    // ---------------------------------------------------------------- Fichiers en double

    private void ShowDuplicatesSub()
    {
        var content = new StackPanel();
        ShowStorageSub(Loc.T("Storage.Duplicates.Title"), Loc.T("Storage.Duplicates.Intro"), content);
        _ = LoadDuplicatesSubAsync(content, SpaceFinder.UserRoots(), null);
    }

    /// <summary>Afficher aussi les doublons que l'utilisateur a choisi de garder (le temps de cette recherche).</summary>
    private bool _showKeptDuplicates;

    /// <summary>
    /// Doublons : un groupe par contenu identique ; pour chacun, l'utilisateur choisit l'exemplaire à garder (rien n'est
    /// choisi d'avance), les autres iront à la Corbeille. <paramref name="extraDrive"/> : disque ajouté à la recherche.
    /// </summary>
    private async Task LoadDuplicatesSubAsync(StackPanel content, List<string> roots, string extraDrive)
    {
        _storageSubCts?.Cancel();
        var cts = _storageSubCts = new CancellationTokenSource();
        content.Children.Clear();
        var status = TestText(Loc.T("Storage.Duplicates.Searching"), 12.5);
        content.Children.Add(status);
        var progress = new Progress<SpaceFinder.DuplicateProgress>(p =>
        {
            if (_storageSubCts != cts) return;
            status.Text = p.Total == 0 ? Loc.F("Storage.Duplicates.Progress", p.Files)
                : Loc.F("Storage.Duplicates.Comparing", (int)(p.Done * 100 / Math.Max(1, p.Total)), AppFootprint.Format(p.Done), AppFootprint.Format(p.Total));
        });
        List<DuplicateGroup> groups;
        try { groups = await Task.Run(() => SpaceFinder.FindDuplicates(roots, SpaceFinder.MinDuplicate, progress, cts.Token), cts.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Log.Error("Libérer de l'espace : doublons", ex); status.Text = Loc.F("DiskUsage.AnalysisFailed", ex.Message); return; }
        if (_storageSubCts != cts) return;
        content.Children.Clear();
        // Doublons gardés volontairement : plus proposés, sauf demande explicite
        var kept = new HashSet<string>(Settings.Current.KeptDuplicates, StringComparer.OrdinalIgnoreCase);
        int hidden = _showKeptDuplicates ? 0 : groups.Count(g => kept.Contains(g.Hash));
        if (!_showKeptDuplicates) groups = groups.Where(g => !kept.Contains(g.Hash)).ToList();
        _showKeptDuplicates = false;
        content.Children.Add(TestText(groups.Count == 0
            ? Loc.F("Storage.Duplicates.Nothing", AppFootprint.Format(SpaceFinder.MinDuplicate))
            : Loc.F("Storage.Duplicates.Summary", groups.Count, AppFootprint.Format(groups.Sum(g => g.Waste))), 13, subtle: false));

        // Choix de l'exemplaire gardé, par groupe
        var keep = new Dictionary<DuplicateGroup, string>();
        var footerText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Style = (Style)FindResource("Subtle"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        var recycle = TestButton("\uE74D", Loc.T("Storage.Duplicates.Recycle"), () => { }, accent: true);
        recycle.Margin = new Thickness(12, 0, 0, 0);
        var cards = new Dictionary<DuplicateGroup, FrameworkElement>();
        void Refresh()
        {
            var copies = keep.SelectMany(k => k.Key.Paths.Where(p => !StorageOverview.Same(p, k.Value))).ToList();
            recycle.IsEnabled = copies.Count > 0;
            footerText.Text = copies.Count == 0 ? Loc.T("Storage.Duplicates.PickHint")
                : Loc.F("Storage.Duplicates.Picked", copies.Count, AppFootprint.Format(keep.Sum(k => k.Key.Size * (k.Key.Paths.Count - 1))));
        }
        int gi = 0;
        foreach (var g in groups)
        {
            var group = g;
            var card = new StackPanel();
            var head = new DockPanel();
            // Garder tous les exemplaires : en cas de doute, rien ne part, et ce fichier n'est plus proposé
            var keepAll = SmallButton("\uE73E", Loc.T("Storage.Duplicates.KeepAll"), null, tip: Loc.T("Storage.Duplicates.KeepAllTip"));
            keepAll.Margin = new Thickness(12, 0, 0, 0);
            keepAll.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(keepAll, Dock.Right);
            head.Children.Add(keepAll);
            // Aperçu cliquable (les exemplaires sont identiques : un seul aperçu suffit)
            var thumb = PreviewThumb(g.Paths[0], 96);
            thumb.Margin = new Thickness(0, 0, 14, 0);
            DockPanel.SetDock(thumb, Dock.Left);
            head.Children.Add(thumb);
            var right = new StackPanel();
            head.Children.Add(right);
            card.Children.Add(head);
            var title = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextWrapping = TextWrapping.Wrap };
            title.Inlines.Add(new System.Windows.Documents.Run(Path.GetFileName(g.Paths[0])));
            title.Inlines.Add(new System.Windows.Documents.Run("  ·  " + Loc.F("Storage.Duplicates.Copies", g.Paths.Count, AppFootprint.Format(g.Size))) { Foreground = (Brush)FindResource("Accent") });
            right.Children.Add(title);
            var hint = new TextBlock { Text = Loc.T("Storage.Duplicates.ChooseKeep"), Style = (Style)FindResource("Subtle"), FontSize = 12, Margin = new Thickness(0, 2, 0, 6), TextWrapping = TextWrapping.Wrap };
            right.Children.Add(hint);
            var name = "dup" + gi++;
            foreach (var path in g.Paths)
            {
                var p = path;
                var line = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var see = SmallButton("\uE8B7", Loc.T("Storage.Files.Show"), (_, _) => DocumentLibrary.ShowInExplorer(p));
                see.Margin = new Thickness(8, 0, 0, 0);
                see.Padding = new Thickness(8, 3, 8, 3);
                DockPanel.SetDock(see, Dock.Right);
                line.Children.Add(see);
                string when = "";
                try { when = "  ·  " + File.GetLastWriteTime(p).ToString("d", Loc.Culture); } catch { }
                var radio = new RadioButton { GroupName = name, VerticalAlignment = VerticalAlignment.Center,
                                              Content = new TextBlock { Text = Path.GetDirectoryName(p) + when, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5, ToolTip = p } };
                System.Windows.Automation.AutomationProperties.SetName(radio, Loc.F("Storage.Duplicates.KeepThis", p));
                radio.Checked += (_, _) => { keep[group] = p; hint.Text = Loc.F("Storage.Duplicates.WillGo", group.Paths.Count - 1); Refresh(); };
                line.Children.Add(radio);
                right.Children.Add(line);
            }
            var border = new Border { Background = (Brush)FindResource("Surface2"), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8), Child = card };
            cards[g] = border;
            content.Children.Add(border);
            keepAll.Click += (_, _) =>
            {
                int at = content.Children.IndexOf(border);
                content.Children.Remove(border);
                keep.Remove(group);
                if (!Settings.Current.KeptDuplicates.Contains(group.Hash)) Settings.Current.KeptDuplicates.Add(group.Hash);
                Settings.Save();
                Refresh();
                ShowToast(Loc.F("Storage.Duplicates.KeptAll", Path.GetFileName(group.Paths[0])), () =>
                {
                    Settings.Current.KeptDuplicates.Remove(group.Hash);
                    Settings.Save();
                    if (!content.Children.Contains(border)) content.Children.Insert(Math.Min(at, content.Children.Count), border);
                });
            };
        }
        if (groups.Count > 0)
        {
            var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(recycle, Dock.Right);
            footer.Children.Add(recycle);
            footer.Children.Add(footerText);
            content.Children.Add(footer);
            recycle.Click += async (_, _) =>
            {
                // Juste avant : l'exemplaire gardé existe toujours, et les copies n'ont pas changé de taille
                var ready = keep.Where(k => File.Exists(k.Value)).ToList();
                var copies = ready.SelectMany(k => k.Key.Paths.Where(p => !StorageOverview.Same(p, k.Value) && File.Exists(p) && new FileInfo(p).Length == k.Key.Size)).ToList();
                var sizes = ready.SelectMany(k => k.Key.Paths.Select(p => (p, k.Key.Size))).GroupBy(x => x.p, StringComparer.OrdinalIgnoreCase)
                                 .ToDictionary(x => x.Key, x => x.First().Size, StringComparer.OrdinalIgnoreCase);
                if (await RecycleWithConfirmAsync(copies, sizes) is not { } done) return;
                foreach (var (grp, _) in ready.Where(k => k.Key.Paths.Where(p => !StorageOverview.Same(p, k.Value)).All(p => done.Contains(p, StringComparer.OrdinalIgnoreCase))))
                {
                    content.Children.Remove(cards[grp]);
                    keep.Remove(grp);
                }
                Refresh();
            };
            Refresh();
        }

        if (hidden > 0)
        {
            var again = SmallButton("\uE7B3", Loc.F("Storage.Duplicates.ShowKept", hidden), (_, _) => { _showKeptDuplicates = true; _ = LoadDuplicatesSubAsync(content, roots, extraDrive); },
                                    tip: Loc.T("Storage.Duplicates.ShowKeptTip"));
            again.Margin = new Thickness(0, 14, 0, 0);
            again.HorizontalAlignment = HorizontalAlignment.Left;
            content.Children.Add(again);
        }

        // Recherche élargie à un autre disque, seulement à la demande
        var others = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && !IsSystemDrive(d) && !roots.Any(r => StorageOverview.Same(r, d.Name))).ToList();
        if (others.Count > 0)
        {
            var more = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            foreach (var d in others)
            {
                var drive = d.Name;
                var b = SmallButton("\uE721", Loc.F("Storage.Duplicates.AlsoOn", drive.TrimEnd('\\')), (_, _) => _ = LoadDuplicatesSubAsync(content, roots.Append(drive).ToList(), drive),
                                    tip: Loc.T("Storage.Duplicates.AlsoOnTip"));
                b.Margin = new Thickness(0, 0, 8, 0);
                more.Children.Add(b);
            }
            content.Children.Add(more);
        }
    }

    // ---------------------------------------------------------------- Fichiers temporaires sans utilité

    private void ShowTempSub(List<TempGroup> known)
    {
        var content = new StackPanel();
        ShowStorageSub(Loc.T("Storage.Idea.Windows"), Loc.T("Storage.Temp.Intro"), content);
        _ = LoadTempSubAsync(content);
    }

    private async Task LoadTempSubAsync(StackPanel content)
    {
        _storageSubCts?.Cancel();
        var cts = _storageSubCts = new CancellationTokenSource();
        content.Children.Add(TestText(Loc.T("DiskUsage.Analyzing"), 12.5));
        List<TempGroup> groups;
        try { groups = await Task.Run(() => TempCleanup.Scan(DateTime.Now, cts.Token), cts.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Log.Error("Fichiers temporaires", ex); groups = new(); }
        if (_storageSubCts != cts) return;
        content.Children.Clear();

        var windowsTool = SmallButton("\uE7F8", Loc.T("Storage.Temp.WindowsTool"), (_, _) => OpenTarget("ms-settings:storagesense"), tip: Loc.T("Storage.Temp.WindowsToolTip"));
        windowsTool.Margin = new Thickness(0, 14, 0, 0);
        windowsTool.HorizontalAlignment = HorizontalAlignment.Left;
        if (groups.Sum(g => g.Bytes) < 1L << 20)
        {
            content.Children.Add(TestText(Loc.T("Storage.Temp.Nothing"), 13, subtle: false));
            content.Children.Add(windowsTool);
            return;
        }

        // Rien de personnel ici : chaque groupe est coché, l'utilisateur peut en décocher
        var chosen = new HashSet<TempGroup>(groups);
        var go = TestButton("\uE74D", "", () => { }, accent: true);
        void Refresh()
        {
            long b = chosen.Sum(g => g.Bytes);
            ((TextBlock)((StackPanel)go.Content).Children[1]).Text = Loc.F("Storage.Temp.Delete", AppFootprint.Format(b));
            go.IsEnabled = chosen.Count > 0;
        }
        foreach (var g in groups)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var group = g;
            var check = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            System.Windows.Automation.AutomationProperties.SetName(check, Loc.T(g.Key));
            check.Checked += (_, _) => { chosen.Add(group); Refresh(); };
            check.Unchecked += (_, _) => { chosen.Remove(group); Refresh(); };
            grid.Children.Add(check);
            var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            body.Children.Add(new TextBlock { Text = Loc.T(g.Key), FontWeight = FontWeights.SemiBold, FontSize = 13.5 });
            body.Children.Add(new TextBlock { Text = TempText(g.Key), Style = (Style)FindResource("Subtle"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(body, 1); grid.Children.Add(body);
            var sz = new TextBlock { Text = AppFootprint.Format(g.Bytes), FontWeight = FontWeights.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0),
                                     ToolTip = Loc.F("Storage.Temp.Count", g.Files.Count) };
            Grid.SetColumn(sz, 2); grid.Children.Add(sz);
            var see = SmallButton("\uE8B7", Loc.T("Storage.Temp.SeeFolder"), (_, _) => DocumentLibrary.ShowInExplorer(group.Folder));
            see.Margin = new Thickness(0);
            Grid.SetColumn(see, 3); grid.Children.Add(see);
            content.Children.Add(new Border { Background = (Brush)FindResource("Surface2"), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8), Child = grid });
        }
        content.Children.Add(TestText(Loc.T("Storage.Temp.Permanent"), 12));
        var result = new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
        go.Margin = new Thickness(0, 4, 0, 0);
        go.HorizontalAlignment = HorizontalAlignment.Left;
        go.Click += async (_, _) =>
        {
            var list = chosen.ToList();
            if (MessageBox.Show(Loc.F("Storage.Temp.Confirm", AppFootprint.Format(list.Sum(g => g.Bytes))), Loc.T("App.Name"),
                                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            go.IsEnabled = false;
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            long before = drive.AvailableFreeSpace;
            var (freed, kept) = await Task.Run(() => TempCleanup.Clean(list, DateTime.Now, CancellationToken.None));
            long gained = Math.Max(0, new DriveInfo(drive.Name).AvailableFreeSpace - before);
            Log.Info($"Fichiers temporaires retirés : {freed} octets, {kept} laissés en place");
            _storageChanged = true;
            result.Text = Loc.F("Storage.Temp.Done", AppFootprint.Format(Math.Max(freed, gained))) + (kept > 0 ? " " + Loc.F("Storage.Temp.Kept", kept) : "");
            result.Visibility = Visibility.Visible;
            go.Visibility = Visibility.Collapsed;
        };
        content.Children.Add(go);
        content.Children.Add(result);
        content.Children.Add(windowsTool);
        Refresh();
    }

    private static string TempText(string key) => key switch
    {
        "Storage.Temp.Apps" => Loc.T("Storage.Temp.AppsText"),
        "Storage.Temp.CrashDumps" => Loc.T("Storage.Temp.CrashDumpsText"),
        _ => Loc.T("Storage.Temp.ErrorReportsText")
    };

    // ---------------------------------------------------------------- Aperçu (comme dans le plan de rangement)

    /// <summary>Miniature de l'Explorateur, cliquable pour l'agrandir (loupe en bas à droite).</summary>
    private FrameworkElement PreviewThumb(string path, double size)
    {
        var g = new Grid { Width = size, Height = size, Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = Loc.T("Storage.Preview.Enlarge"), VerticalAlignment = VerticalAlignment.Center };
        var back = new Border { CornerRadius = new CornerRadius(8), Background = (Brush)FindResource("Surface") };
        var glyph = new TextBlock { Text = "\uE7C3", Style = (Style)FindResource("Glyph"), FontSize = size / 2.6, Opacity = 0.45, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var img = new System.Windows.Controls.Image { Stretch = Stretch.Uniform, Margin = new Thickness(2) };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var lens = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xB0, 0x10, 0x10, 0x16)), CornerRadius = new CornerRadius(6), Padding = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 2, 2),
            Child = new TextBlock { Text = "\uE71E", Style = (Style)FindResource("Glyph"), FontSize = size >= 80 ? 12 : 9 }
        };
        g.Children.Add(back);
        g.Children.Add(glyph);
        g.Children.Add(img);
        g.Children.Add(lens);
        System.Windows.Automation.AutomationProperties.SetName(g, Loc.F("Storage.Preview.Name", Path.GetFileName(path)));
        g.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowStorageZoom(path); };
        _ = LoadThumbAsync(img, glyph, path, (int)(size * 2));
        return g;
    }

    private Grid _storageZoom;

    /// <summary>
    /// Aperçu agrandi au-dessus de l'outil : image en pleine résolution, sinon miniature de l'Explorateur (vidéo, PDF…).
    /// Clic, Espace ou Échap pour revenir ; « Ouvrir » lance l'application habituelle.
    /// </summary>
    private async void ShowStorageZoom(string path)
    {
        CloseStorageZoom();
        var zoom = _storageZoom = new Grid { Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x0B, 0x0B, 0x10)), Cursor = Cursors.Hand };
        Panel.SetZIndex(zoom, 100);
        Grid.SetRowSpan(zoom, 10);
        Grid.SetColumnSpan(zoom, 10);
        zoom.RowDefinitions.Add(new RowDefinition());
        zoom.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var glyph = new TextBlock { Text = "\uE7C3", Style = (Style)FindResource("Glyph"), FontSize = 120, Opacity = 0.4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var img = new System.Windows.Controls.Image { Margin = new Thickness(48, 40, 48, 12), Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        zoom.Children.Add(glyph);
        zoom.Children.Add(img);
        var bottom = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 24) };
        Grid.SetRow(bottom, 1);
        bottom.Children.Add(new TextBlock { Text = Path.GetFileName(path), FontWeight = FontWeights.SemiBold, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 900 });
        var status = new TextBlock { Text = Loc.T("DocPlan.PreparingPreview"), Style = (Style)FindResource("Subtle"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0), Foreground = HexBrush("#B9AAFF") };
        bottom.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        var back = SmallButton("\uE72B", Loc.T("DocPlan.Back"), (_, _) => CloseStorageZoom());
        var open = SmallButton("\uE8A7", Loc.T("Storage.Preview.Open"), (_, _) => OpenPath(path));
        open.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(back);
        buttons.Children.Add(open);
        buttons.Children.Add(new TextBlock { Text = Loc.T("Storage.Preview.Keys"), Style = (Style)FindResource("Subtle"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) });
        bottom.Children.Add(buttons);
        zoom.Children.Add(bottom);
        zoom.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is not DependencyObject d || !IsInside(d, buttons)) CloseStorageZoom(); };
        DeviceTestOverlay.Children.Add(zoom);
        back.Focus();

        ImageSource src = null;
        if (DocPreview.IsImage(path)) src = await DocPreview.LoadImageAsync(path);
        if (src == null)
        {
            src = await ShellThumbnail.GetAsync(path, 1600);
            if (src is BitmapSource b) { img.MaxWidth = b.PixelWidth * 1.5; img.MaxHeight = b.PixelHeight * 1.5; }
        }
        if (_storageZoom != zoom) return;
        if (src != null) { img.Source = src; glyph.Visibility = Visibility.Collapsed; status.Text = ""; }
        else status.Text = Loc.T("DocPlan.NoPreviewAvailableFile");
    }

    private void CloseStorageZoom()
    {
        if (_storageZoom == null) return;
        DeviceTestOverlay.Children.Remove(_storageZoom);
        _storageZoom = null;
    }

    // ---------------------------------------------------------------- Fichiers de Windows (ancienne version, composants, restauration)

    private async Task ShowWindowsFilesIdeaAsync(StackPanel ideas, int gen)
    {
        var old = WindowsFiles.OldWindows();
        long oldBytes = 0;
        DateTime? created = null;
        if (old != null)
        {
            try { created = Directory.GetCreationTime(old); } catch { }
            try { oldBytes = await Task.Run(() => StorageOverview.Measure(old, CancellationToken.None)); }
            catch (Exception ex) { Log.Info("Ancienne version de Windows : mesure impossible (" + ex.Message + ")"); }
        }
        var restore = await Task.Run(() => WindowsFiles.RestorePointsBytes());
        if (gen != _ideasGeneration) return;
        string text = old != null ? Loc.F("Storage.Win.IdeaOld", AppFootprint.Format(oldBytes)) : Loc.T("Storage.Win.IdeaText");
        PlaceIdea(ideas, IdeaCard("\uE770", "#64748B", Loc.T("Storage.Win.Title"), old != null ? oldBytes : -1, text,
            Loc.T("Storage.Win.Button"), () => ShowWindowsFilesSub(old, oldBytes, created, restore)), old != null ? oldBytes : -1);
    }

    private bool _componentsRunning;

    private void ShowWindowsFilesSub(string old, long oldBytes, DateTime? created, long? restore)
    {
        var content = new StackPanel();
        ShowStorageSub(Loc.T("Storage.Win.Title"), Loc.T("Storage.Win.Intro"), content);

        // 1. Ancienne version de Windows : retirée par l'outil de Windows, après le délai de retour en arrière
        if (old != null)
        {
            string when = created?.ToString("d", Loc.Culture) ?? "?";
            bool recent = created is DateTime c && WindowsFiles.RecentUpgrade(c, DateTime.Now);
            content.Children.Add(IdeaCard("\uE7C4", "#64748B", Loc.T("Storage.Win.Old"), oldBytes,
                Loc.F("Storage.Win.OldText", when) + " " + (recent ? Loc.F("Storage.Win.OldRecent", WindowsFiles.RollbackDays) : Loc.T("Storage.Win.OldHow")),
                Loc.T("Storage.Win.OpenWindowsTool"), () => { _storageChanged = true; OpenTarget("ms-settings:storagesense"); }));
        }

        // 2. Composants remplacés par des mises à jour : DISM, avec accord et autorisation de Windows
        var status = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(50, -2, 0, 10), Visibility = Visibility.Collapsed };
        content.Children.Add(IdeaCard("\uE895", "#64748B", Loc.T("Storage.Win.Components"), -1, Loc.T("Storage.Win.ComponentsText"),
            Loc.T("Storage.Win.CleanComponents"), async () =>
            {
                if (_componentsRunning) return;
                if (MessageBox.Show(Loc.T("Storage.Win.ComponentsConfirm"), Loc.T("App.Name"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                _componentsRunning = true;
                status.Visibility = Visibility.Visible;
                status.Text = Loc.T("Storage.Win.ComponentsRunning");
                long before = FreeOnSystem();
                int? code = null;
                try { code = await WindowsFiles.CleanComponentsAsync(); }
                catch (Exception ex) { Log.Error("Nettoyage des composants de Windows", ex); code = -1; }
                finally { _componentsRunning = false; }
                long gained = Math.Max(0, FreeOnSystem() - before);
                Log.Info($"Nettoyage des composants de Windows : code {code?.ToString() ?? "refusé"}, {gained} octets libérés");
                if (code == null) { status.Text = Loc.T("Storage.Win.Refused"); return; }
                _storageChanged = true;
                status.Text = WindowsFiles.Succeeded(code)
                    ? Loc.F("Storage.Win.ComponentsDone", AppFootprint.Format(gained)) + (code == 3010 ? " " + Loc.T("Storage.Win.Restart") : "")
                    : Loc.F("Storage.Win.ComponentsFailed", code);
            }));
        content.Children.Add(status);

        // 3. Points de restauration : jamais supprimés par Centre PC, leur place maximale se règle dans Windows
        content.Children.Add(IdeaCard("\uE777", "#64748B", Loc.T("Storage.Win.Restore"), restore ?? -1,
            restore == null ? Loc.T("Storage.Win.RestoreUnknown") : Loc.T("Storage.Win.RestoreText"),
            Loc.T("Storage.Win.RestoreButton"), () => OpenTarget(Native.SystemTool("SystemPropertiesProtection.exe"))));
    }

    private static long FreeOnSystem()
    {
        try { return new DriveInfo(WindowsFiles.SystemRoot).AvailableFreeSpace; } catch { return 0; }
    }

    // ---------------------------------------------------------------- Déplacer : OneDrive, dossiers lourds, jeux Steam

    /// <summary>
    /// Pistes qui libèrent le disque de Windows sans rien perdre : fichiers OneDrive gardés aussi sur le PC, dossier personnel
    /// lourd ou jeux Steam vers un disque plus libre. L'outil de Windows ou de Steam fait le déplacement (et sait le défaire).
    /// </summary>
    private async Task ShowMovesIdeasAsync(StackPanel ideas, int gen, List<(string Key, string Path, long Bytes)> mine)
    {
        var system = WindowsFiles.SystemRoot;
        var drives = StorageMoves.Drives();
        var oneDrive = new List<(string Path, long Bytes)>();
        string steam = null; long steamBytes = 0;
        try
        {
            await Task.Run(() =>
            {
                foreach (var f in StorageMoves.OneDriveFolders().Where(f => StorageMoves.OnDrive(f, system)))
                    oneDrive.Add((f, StorageOverview.Measure(f, CancellationToken.None)));
                steam = StorageMoves.SteamGames();
                if (steam != null && StorageMoves.OnDrive(steam, system)) steamBytes = StorageOverview.Measure(steam, CancellationToken.None);
            });
        }
        catch (Exception ex) { Log.Info("Pistes de déplacement : mesure impossible (" + ex.Message + ")"); }
        if (gen != _ideasGeneration) return;

        foreach (var (path, bytes) in oneDrive.Where(o => o.Bytes >= 2L << 30))
        {
            var p = path;
            PlaceIdea(ideas, IdeaCard("\uE753", "#0EA5E9", Loc.T("Storage.OneDrive.Title"), bytes, Loc.T("Storage.OneDrive.Text"),
                Loc.T("Storage.OneDrive.Open"), () => { _storageChanged = true; OpenTarget(p); }), bytes);
        }
        foreach (var (key, path, bytes) in mine ?? new())
        {
            if (bytes < StorageMoves.MinMove || !StorageMoves.OnDrive(path, system)) continue;
            if (oneDrive.Any(o => StorageOverview.Same(path, o.Path) || StorageOverview.Under(path, o.Path))) continue;   // déjà dans OneDrive : voir la piste OneDrive
            var target = StorageMoves.BestTarget(drives, bytes);
            if (target == null) continue;
            var (k, p) = (key, path);
            PlaceIdea(ideas, IdeaCard("\uE8DE", "#3B82F6", Loc.F("Storage.Move.Title", Loc.T(k), target.TrimEnd('\\')), bytes, Loc.T("Storage.Move.Text"),
                Loc.T("Storage.Move.Button"), () => { _storageChanged = true; FolderProperties(p); }), bytes);
        }
        if (steam != null && steamBytes >= StorageMoves.MinMove && StorageMoves.BestTarget(drives, steamBytes) is string steamTarget)
        {
            var exe = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(steam)) ?? "", "steam.exe");
            PlaceIdea(ideas, IdeaCard("\uE7FC", "#3B82F6", Loc.F("Storage.Steam.Title", steamTarget.TrimEnd('\\')), steamBytes, Loc.T("Storage.Steam.Text"),
                Loc.T("Storage.Steam.Button"), () => { _storageChanged = true; OpenTarget(File.Exists(exe) ? exe : steam); }), steamBytes);
        }
    }

    /// <summary>Ouvre les propriétés d'un dossier (onglet « Emplacement » : Windows y déplace le dossier et sait le remettre).</summary>
    private static void FolderProperties(string path)
    {
        try { SHObjectProperties(IntPtr.Zero, 2, path, null); }
        catch (Exception ex) { Log.Info("Propriétés du dossier : " + ex.Message); }
    }
}
