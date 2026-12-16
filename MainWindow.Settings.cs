using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using CentrePC.Core;

namespace CentrePC;

/// <summary>Page Réglages : options, thèmes et mots-clés, export / import, connexion, mise à jour de Centre PC.</summary>
public partial class MainWindow
{
    // ---------- Page Réglages
    // ------------------------------------------------------------------ langue
    private void BuildLanguageChips()
    {
        LanguageChips.Children.Clear();
        var current = Settings.Current.Language ?? "";
        // « Langue de Windows » puis les langues terminées (nom de chaque langue écrit dans cette langue)
        var choices = new List<(string code, string label)> { ("", Loc.T("Settings.LanguageWindows")) };
        foreach (var l in Loc.Shipped) choices.Add((l, Loc.T("Settings.LanguageName." + l)));
        foreach (var (code, label) in choices)
        {
            var rb = new RadioButton { Style = (Style)FindResource("Chip"), Content = label, Tag = code, GroupName = "language",
                                       IsChecked = code == current, Margin = new Thickness(0, 0, 8, 8) };
            rb.Checked += (s, _) =>
            {
                var chosen = (string)((RadioButton)s).Tag;
                if ((Settings.Current.Language ?? "") == chosen) return;
                Settings.Current.Language = chosen.Length == 0 ? null : chosen;
                Settings.Save();
                bool changes = Loc.Choose(Settings.Current.Language, System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) != Loc.Language;
                LanguageRestartPanel.Visibility = changes ? Visibility.Visible : Visibility.Collapsed;
            };
            LanguageChips.Children.Add(rb);
        }
    }

    private void LanguageRestart_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            App.ReleaseInstanceLock();
            // « --updated » : la nouvelle instance attend que celle-ci soit fermée
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath, "--updated") { UseShellExecute = false });
            _quitting = true;
            Application.Current.Shutdown();
        }
        catch (Exception ex) { Log.Error("Redémarrage (langue)", ex); ShowToast(Loc.T("Settings.LanguageRestartNeeded")); }
    }

    private void RefreshSettingsPage()
    {
        BuildLanguageChips();
        _settingsInit = true;
        AutoOnlineCheck.IsChecked = Settings.Current.OnlineAllowed;
        RemoteCatalogCheck.IsChecked = Settings.Current.RemoteCatalog;
        RemoteCatalogCheck.Visibility = RemoteCatalogStatus.Visibility = RemoteCatalog.Active ? Visibility.Visible : Visibility.Collapsed;
        RemoteCatalogStatus.Text = RemoteCatalog.Current is { } cat ? Loc.Plural("Settings.Catalog.Status", cat.Classement.Count, cat.Date) : Loc.T("Settings.Catalog.None");
        _settingsInit = false;
        int unsorted = SortCandidates(includeSkipped: true).Count;
        OnlineSummary.Text = unsorted == 0
            ? Loc.T("Settings.Online.AllSorted")
            : Loc.Plural("Settings.Online.Unsorted", unsorted);
        // Boutons utiles seulement s'il reste des applications non classées
        SortUnsortedButton.Visibility = unsorted > 0 ? Visibility.Visible : Visibility.Collapsed;
        SortUnsortedText.Text = Loc.Plural("Settings.SortUnsorted", unsorted);
        RetryOnlineButton.Visibility = unsorted > 0 ? Visibility.Visible : Visibility.Collapsed;

        var rows = new List<ChoiceRow>();
        foreach (var kv in Settings.Current.Overrides.OrderBy(k => k.Key, StringComparer.CurrentCultureIgnoreCase))
            rows.Add(new ChoiceRow { Name = kv.Key, Kind = "theme", Label = Settings.DisplayName(kv.Value), Brush = Settings.BrushOf(kv.Value) });
        foreach (var n in Settings.Current.HiddenApps.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
            rows.Add(new ChoiceRow { Name = n, Kind = "hidden", Label = Loc.T("Settings.Choice.Hidden"), Brush = Brushes.Gray });
        foreach (var n in Settings.Current.SortSkipped.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
            rows.Add(new ChoiceRow { Name = n, Kind = "skipped", Label = Loc.T("Settings.Choice.LeftInOther"), Brush = Settings.BrushOf(Settings.Current.DefaultCategory) });
        ChoicesList.ItemsSource = rows;
        ChoicesEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ChoicesSummary.Text = rows.Count == 0 ? Loc.T("Settings.Choices.None") : Loc.Plural("Settings.Choices.Count", rows.Count);
        ResetChoicesButton.IsEnabled = rows.Count > 0;
        ThemesList.ItemsSource = Settings.Current.Categories.Select(c => new ThemeRow
        {
            Name = c.Name, Glyph = Settings.GlyphOf(c.Name), Brush = Settings.BrushOf(c.Name),
            Detail = Loc.F("Settings.Category.Detail", c.Keywords?.Count ?? 0, _apps.Count(a => a.Theme == c.Name))
        }).ToList();
        AppVersionText.Text = Loc.F("Settings.VersionN", AppUpdater.Current) + (Native.IsPackaged ? " · Microsoft Store" : "");
        TermsStatusText.Text = Settings.Current.TermsAcceptedOn is DateTime accepted
            ? Loc.F("Settings.Terms.Accepted", DateTime.ParseExact(Terms.Version, "yyyy-MM-dd", null), accepted)
            : "";
        if (Native.IsPackaged)
        {
            AppUpdateStatus.Text = Loc.T("Settings.AppUpdate.ByStore");
            AppUpdateButtonText.Text = Loc.T("Settings.AppUpdate.OpenStore");
            AutoAppUpdateCheck.Visibility = Visibility.Collapsed;
        }
        _settingsInit = true;
        AutoAppUpdateCheck.IsChecked = Settings.Current.AutoCheckAppUpdate;
        _settingsInit = false;
        if (string.IsNullOrEmpty(AppUpdateStatus.Text))
            AppUpdateStatus.Text = Loc.T(_online ? "Settings.AppUpdate.ClickToCheck" : "Settings.AppUpdate.Offline");
        RefreshExclusions();
        _settingsInit = true;
        DailyCheckBox.IsChecked = Settings.Current.DailyCheck;
        RefreshFeedbackUi();
        _settingsInit = false;
        bool canSchedule = !Native.IsPackaged && SelfInstall.IsInstalledCopy;
        DailyCheckBox.IsEnabled = TestNotifButton.IsEnabled = canSchedule;
        DailyCheckBox.ToolTip = canSchedule ? null : Loc.T("Settings.Daily.InstalledOnly");
        InitQuickAccessSettings();
        AboutText.Text = Loc.F("Settings.About", Settings.DataDir);
    }

    private bool _settingsInit;

    private async void DailyCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_settingsInit) return;
        Settings.Current.DailyCheck = DailyCheckBox.IsChecked == true;
        Settings.Save();
        await Task.Run(() => BackgroundCheck.Apply(Settings.Current.DailyCheck));
        ShowToast(Settings.Current.DailyCheck ? Loc.T("Settings.Daily.On") : Loc.T("Settings.Daily.Off"));
    }

    private async void TestNotif_Click(object sender, RoutedEventArgs e)
    {
        await Task.Run(() =>
        {
            BackgroundCheck.RegisterNotifications();
            BackgroundCheck.Notify("Centre PC", Loc.T("Settings.Notif.Test"));
        });
    }
    private async void AutoOnline_Changed(object sender, RoutedEventArgs e)
    {
        if (_settingsInit) return;
        Settings.Current.AutoOnline = AutoOnlineCheck.IsChecked == true;
        Settings.Current.OnlineAsked = true;
        Settings.Save();
        if (Settings.Current.OnlineAllowed) await RunOnlineAsync(silent: true);
    }

    private async void RemoteCatalog_Changed(object sender, RoutedEventArgs e)
    {
        if (_settingsInit) return;
        Settings.Current.RemoteCatalog = RemoteCatalogCheck.IsChecked == true;
        Settings.Save();
        if (Settings.Current.RemoteCatalog) await RefreshCatalogAsync(force: true);
    }

    private async void RetryOnline_Click(object sender, RoutedEventArgs e)
    {
        // Seules les applications encore dans « Autres » et les recherches sans résultat sont relancées
        var unsorted = _apps.Where(a => a.Theme == Settings.Current.DefaultCategory).Select(a => a.Name).ToList();
        if (unsorted.Count == 0) { ShowToast(Loc.T("Settings.Online.NothingToSearch")); return; }
        OnlineClassifier.Forget(unsorted);
        foreach (var x in _apps.Concat(_desk).Where(x => x.IsShortcut))
            x.Theme = Settings.Classify(x.Name, x.Target, x.Context, x.LooksLikeGame);
        RefreshAll();
        await RunOnlineAsync(silent: false);
        RefreshSettingsPage();
    }

    private void UndoChoice_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ChoiceRow r) return;
        switch (r.Kind)
        {
            case "theme": Settings.SetOverride(r.Name, null); break;
            case "hidden": Settings.SetHidden(r.Name, false); break;
            case "skipped": Settings.SetSkipped(r.Name, false); break;
        }
        Reclassify(r.Name);
        RefreshAll();
        RefreshSettingsPage();
        ShowToast(Loc.F("Settings.Choice.Undone", r.Name));
    }

    private void ResetChoices_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Loc.T("Settings.Choices.ResetConfirm"),
                Loc.T("App.Name"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Settings.ResetUserChoices();
        foreach (var x in _apps.Concat(_desk).Where(x => x.IsShortcut))
            x.Theme = Settings.Classify(x.Name, x.Target, x.Context, x.LooksLikeGame);
        RefreshAll();
        RefreshSettingsPage();
        ShowToast(Loc.T("Settings.Choices.ResetDone"));
    }

    // ---------- Thèmes : éditeur, export / import
    private static readonly string[] Palette =
    {
        "#7C5CFF", "#C026D3", "#A78BFA", "#6366F1", "#3B82F6", "#0EA5E9", "#38BDF8", "#0891B2", "#14B8A6", "#10B981",
        "#65A30D", "#84CC16", "#EAB308", "#F59E0B", "#CA8A04", "#F97316", "#B45309", "#EF4444", "#E11D48", "#EC4899",
        "#FB7185", "#475569", "#6B7280"
    };
    private static readonly string[] GlyphChoices =
    {
        "\uE7FC", "\uE768", "\uE774", "\uE8BD", "\uE945", "\uE8D6", "\uE714", "\uE722", "\uE8A5", "\uE8EF", "\uE80A", "\uE9D2",
        "\uE7BE", "\uE943", "\uE968", "\uE72E", "\uE753", "\uE772", "\uE90F", "\uE770", "\uE8B7", "\uE734", "\uE80F", "\uE716",
        "\uE825", "\uE7C3", "\uE8F1", "\uE719"
    };
    private string _editingTheme;     // null = nouveau thème
    private string _pickedColor, _pickedGlyph;

    private void AddTheme_Click(object sender, RoutedEventArgs e) => OpenThemeEditor(null);
    private void EditTheme_Click(object sender, RoutedEventArgs e) => OpenThemeEditor((sender as FrameworkElement)?.Tag as string);

    private void OpenThemeEditor(string name)
    {
        _editingTheme = name;
        var c = name == null ? null : Settings.Find(name);
        ThemeEditorTitle.Text = Loc.T(c == null ? "CategoryEditor.New" : "CategoryEditor.EditTitle");
        ThemeNameBox.Text = c == null ? "" : Settings.DisplayName(c.Name);
        ThemeKeywordsBox.Text = string.Join(Environment.NewLine, c?.Keywords ?? new List<string>());
        _pickedColor = c?.Color ?? Palette[new Random().Next(Palette.Length)];
        _pickedGlyph = c?.Glyph ?? GlyphChoices[0];
        DeleteThemeButton.Visibility = c == null ? Visibility.Collapsed : Visibility.Visible;
        BuildPickers();
        ThemeEditor.Visibility = Visibility.Visible;
        ThemeNameBox.Focus();
    }

    private void BuildPickers()
    {
        ThemeColors.Children.Clear();
        int colorIndex = 0;
        foreach (var hex in Palette)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            colorIndex++;
            var b = new ClickBorder
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = brush, Margin = new Thickness(0, 0, 8, 8),
                Cursor = Cursors.Hand, BorderBrush = Brushes.White, BorderThickness = new Thickness(hex == _pickedColor ? 3 : 0), Tag = hex
            };
            System.Windows.Automation.AutomationProperties.SetName(b, Loc.F("Settings.ColorN", colorIndex) + (hex == _pickedColor ? Loc.T("Settings.ColorPicked") : ""));
            b.MouseLeftButtonUp += (s, _) => { _pickedColor = (string)((Border)s).Tag; BuildPickers(); };
            ThemeColors.Children.Add(b);
        }
        ThemeGlyphs.Children.Clear();
        var pickedBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_pickedColor));
        int glyphIndex = 0;
        foreach (var g in GlyphChoices)
        {
            glyphIndex++;
            var b = new ClickBorder
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand,
                Background = g == _pickedGlyph ? pickedBrush : (Brush)FindResource("Surface2"), Tag = g,
                Child = new TextBlock { Text = g, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 15, Foreground = Brushes.White,
                                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            System.Windows.Automation.AutomationProperties.SetName(b, Loc.F(g == _pickedGlyph ? "CategoryEditor.IconChosen" : "CategoryEditor.Icon", glyphIndex));
            b.MouseLeftButtonUp += (s, _) => { _pickedGlyph = (string)((Border)s).Tag; BuildPickers(); };
            ThemeGlyphs.Children.Add(b);
        }
    }

    private void CancelTheme_Click(object sender, RoutedEventArgs e) => ThemeEditor.Visibility = Visibility.Collapsed;

    private async void SaveTheme_Click(object sender, RoutedEventArgs e)
    {
        var name = Settings.Normalize(ThemeNameBox.Text);
        if (name.Length == 0) { ShowToast(Loc.T("CategoryEditor.NameMissing")); return; }
        // Nom affiché inchangé : la catégorie garde son identifiant (nom français des catégories fournies)
        if (_editingTheme != null && name.Equals(Settings.DisplayName(_editingTheme), StringComparison.CurrentCulture)) name = _editingTheme;
        else if (_editingTheme == null) name = Settings.IdOf(name);
        var reserved = new[] { Settings.Current.DefaultCategory, Settings.FilesCategory, Settings.FavoritesCategory };
        if (reserved.Any(r => r.Equals(name, StringComparison.OrdinalIgnoreCase) || Settings.DisplayName(r).Equals(name, StringComparison.CurrentCultureIgnoreCase)) ||
            Settings.Current.Categories.Any(c => c.Name != _editingTheme && (c.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || Settings.DisplayName(c.Name).Equals(name, StringComparison.CurrentCultureIgnoreCase))))
        { ShowToast(Loc.T("CategoryEditor.NameUsed")); return; }
        var keywords = ThemeKeywordsBox.Text.Split('\n').Select(k => k.Trim()).Where(k => k.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var cat = _editingTheme == null ? null : Settings.Find(_editingTheme);
        var addedKeywords = keywords.Except(cat?.Keywords ?? new List<string>(), StringComparer.OrdinalIgnoreCase).ToList();
        if (cat == null)
        {
            cat = new Category();
            // Nouveau thème : placé avant « Outils Windows » / « Utilitaires » pour garder les thèmes larges en fin de liste
            var idx = Settings.Current.Categories.FindIndex(c => c.Name is "Utilitaires" or "Outils Windows");
            if (idx < 0) Settings.Current.Categories.Add(cat); else Settings.Current.Categories.Insert(idx, cat);
        }
        else if (cat.Name != name) RenameTheme(cat.Name, name);
        cat.Name = name; cat.Color = _pickedColor; cat.Glyph = _pickedGlyph; cat.Keywords = keywords;
        Settings.Rebuild();
        Settings.Save();
        // Retour d'expérience (avec l'accord) : seuls les mots qui désignent un logiciel installé
        if (addedKeywords.Count > 0 && Feedback.Enabled)
            Feedback.RecordKeywords(name, addedKeywords, AppsInfo(_apps.SelectMany(a => a.IsSuite ? a.Members : new List<AppItem> { a }).Select(a => a.Name)));
        ThemeEditor.Visibility = Visibility.Collapsed;
        await AfterThemesChangedAsync(Loc.F("CategoryEditor.Saved", Settings.DisplayName(name)));
    }

    private void RenameTheme(string oldName, string newName)
    {
        foreach (var k in Settings.Current.Overrides.Where(kv => kv.Value == oldName).Select(kv => kv.Key).ToList())
            Settings.Current.Overrides[k] = newName;
        // Dossier de thème sur le bureau
        try
        {
            var oldDir = System.IO.Path.Combine(AppScanner.UserDesktop, oldName);
            var newDir = System.IO.Path.Combine(AppScanner.UserDesktop, newName);
            if (Directory.Exists(oldDir) && !Directory.Exists(newDir))
            {
                Directory.Move(oldDir, newDir);
                foreach (var b in IconStyler.Backups.Where(b => b.Path.StartsWith(oldDir, StringComparison.OrdinalIgnoreCase)))
                    b.Path = newDir + b.Path.Substring(oldDir.Length);
                foreach (var k in Settings.Current.Stored.Keys.Where(k => k.StartsWith(oldDir + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    var v = Settings.Current.Stored[k];
                    Settings.Current.Stored.Remove(k);
                    Settings.Current.Stored[newDir + k.Substring(oldDir.Length)] = v;
                }
            }
        }
        catch { }
    }

    private async void DeleteTheme_Click(object sender, RoutedEventArgs e)
    {
        var cat = _editingTheme == null ? null : Settings.Find(_editingTheme);
        if (cat == null) return;
        if (MessageBox.Show(Loc.F("CategoryEditor.DeleteConfirm", Settings.DisplayName(cat.Name)), "Centre PC",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Settings.RemoveCategory(cat);
        ThemeEditor.Visibility = Visibility.Collapsed;
        await AfterThemesChangedAsync(Loc.F("CategoryEditor.Deleted", Settings.DisplayName(cat.Name)));
    }

    private async void ResetThemes_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Loc.T("Settings.Categories.DefaultConfirm"),
                Loc.T("App.Name"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Settings.ResetThemes();
        await AfterThemesChangedAsync(Loc.T("Settings.Categories.DefaultDone"));
    }

    private void ExportConfig_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = "CentrePC.config.json", Filter = Loc.T("Settings.Config.Filter"),
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dlg.ShowDialog(this) != true) return;
        try { Settings.Export(dlg.FileName); ShowToast(Loc.T("Settings.Config.Exported")); }
        catch (Exception ex) { ShowToast(Loc.F("Settings.Config.ExportFailed", ex.Message)); }
    }

    private async void ImportConfig_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Loc.T("Settings.Config.Filter") };
        if (dlg.ShowDialog(this) != true) return;
        if (MessageBox.Show(Loc.T("Settings.Config.ImportConfirm"), "Centre PC",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            Settings.Import(dlg.FileName);
            _modeInit = true;
            (DesktopManager.FoldersMode ? ModeFoldersRadio : ModeAppRadio).IsChecked = true;
            _modeInit = false;
            TidyFilesCheck.IsChecked = Settings.Current.TidyFiles;
            StyleFoldersCheck.IsChecked = Settings.Current.StyleFolders;
            await AfterThemesChangedAsync(Loc.T("Settings.Config.Imported"));
        }
        catch (Exception ex) { ShowToast(Loc.F("Settings.Config.ImportFailed", ex.Message)); }
    }

    /// <summary>Après un changement de thèmes : tout est retrié, et les raccourcis rangés suivent en mode « dossiers ».</summary>
    private async Task AfterThemesChangedAsync(string message)
    {
        ReclassifyAll();
        if (DesktopManager.FoldersMode)
        {
            DesktopManager.Refile(_desk.Where(x => x.Location == ItemLocation.Stored).ToList());
            await AfterTidyAsync();
        }
        else RefreshAll();
        RefreshSettingsPage();
        ShowToast(message);
    }

    // ---------- Connexion et mode dégradé
    private bool _online = true;
    private bool _installRunning;

    private void ApplyOnlineState()
    {
        OnlineDot.Fill = _online ? Brushes.MediumSeaGreen : Brushes.Goldenrod;
        FooterText.Text = Loc.F(_online ? "Shell.Footer" : "Shell.FooterOffline", AppUpdater.Current);
        OfflineBanner.Visibility = _online ? Visibility.Collapsed : Visibility.Visible;
        ScanButton.IsEnabled = _online;
        if (!_installRunning) InstallButton.IsEnabled = _online;
    }

    // ---------- Mise à jour de Centre PC
    private ReleaseInfo _latest;
    private DateTime _lastAppUpdateCheck = DateTime.MinValue;
    private bool _appUpdating;

    /// <summary>
    /// Vérification automatique (édition GitHub) : au démarrage, au retour de la connexion, puis toutes les 6 heures
    /// (Centre PC reste souvent des jours près de l'horloge). Fenêtre cachée : la nouvelle version s'installe seule et
    /// redémarre près de l'horloge ; si des conditions sont à accepter, la nouvelle version ouvre sa fenêtre.
    /// Fenêtre ouverte : la nouvelle version est proposée, comme avant.
    /// </summary>
    private async Task AutoAppUpdateAsync(bool force = false)
    {
        if (_appUpdating) return;
        if (!Native.IsPackaged && !Settings.Current.AutoCheckAppUpdate) return;
        if (!force && DateTime.Now - _lastAppUpdateCheck < TimeSpan.FromHours(6)) return;
        _lastAppUpdateCheck = DateTime.Now;
        if (Native.IsPackaged)
        {
            // Version Store : seulement fenêtre cachée (l'installation ferme Centre PC, relancé près de l'horloge)
            if (IsVisible || _installRunning) return;
            _appUpdating = true;
            try { await StoreUpdater.TryInstallSilentlyAsync(() => !IsVisible && !_installRunning); }
            finally { _appUpdating = false; }
            return;
        }
        await CheckAppUpdateAsync(fromUser: false);
        if (!AppUpdater.CanInstallSilently(Settings.Current.AutoCheckAppUpdate, AppUpdater.IsNewer(_latest), IsVisible, _installRunning)) return;
        _appUpdating = true;
        try
        {
            Log.Info($"Mise à jour automatique vers la version {_latest.Version} (Centre PC près de l'horloge)");
            await AppUpdater.InstallAsync(_latest, null, background: () => Dispatcher.Invoke(() => !IsVisible));
            App.ReleaseInstanceLock();
            _quitting = true;   // fermeture réelle : la nouvelle version prend le relais
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Log.Error("Mise à jour automatique de Centre PC", ex);
            _appUpdating = false;
        }
    }

    private async Task CheckAppUpdateAsync(bool fromUser)
    {
        if (Native.IsPackaged)
        {
            // Version Store : c'est le Microsoft Store qui installe les nouvelles versions
            Updates.Open("ms-windows-store://downloadsandupdates");
            return;
        }
        AppUpdateStatus.Text = Loc.T("Settings.AppUpdate.Checking");
        _online = await Network.IsOnlineAsync(force: fromUser);
        ApplyOnlineState();
        if (!_online)
        {
            AppUpdateStatus.Text = Loc.T("Settings.AppUpdate.Offline");
            if (fromUser) ShowToast(Loc.T("Common.NoInternet"));
            return;
        }
        var r = await AppUpdater.GetLatestAsync();
        if (AppUpdater.IsNewer(r))
        {
            _latest = r;
            AppUpdateStatus.Text = Loc.F("Settings.AppUpdate.Available", r.Version);
            AppUpdateButtonText.Text = Loc.F("Settings.AppUpdate.Install", r.Version);
            AppUpdateBadge.Visibility = Visibility.Visible;
            AppUpdateBadgeText.Text = Loc.F("Nav.VersionAvailable", r.Version);
            // Proposée au démarrage, sauf si elle a déjà été refusée (elle reste installable dans Réglages)
            if (fromUser) ShowAppUpdateOverlay();
            else if (Settings.Current.SkippedAppVersion != r.Version.ToString() && !_launchScreen) { _launchScreen = true; ShowAppUpdateOverlay(); }
        }
        else
        {
            AppUpdateStatus.Text = Loc.F("Settings.AppUpdate.UpToDateAt", DateTime.Now);
            AppUpdateButtonText.Text = Loc.T("Settings.CheckUpdate");
            AppUpdateBadge.Visibility = Visibility.Collapsed;
            if (fromUser) ShowToast(Loc.T("Settings.AppUpdate.UpToDate"));
        }
    }

    private void ShowAppUpdateOverlay()
    {
        if (_latest == null) return;
        AppUpdateSubtitle.Text = Loc.F("AppUpdate.Subtitle", _latest.Version, AppUpdater.Current);
        var notes = (_latest.Notes ?? "").Trim();
        AppUpdateNotes.Text = notes.Length > 600 ? notes[..600] + "…" : notes;
        AppUpdateNotes.Visibility = notes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AppUpdateProgress.Visibility = Visibility.Collapsed;
        AppUpdateNowButton.IsEnabled = AppUpdateLaterButton.IsEnabled = true;
        AppUpdateOverlay.Visibility = Visibility.Visible;
    }

    private async void AppUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (AppUpdater.IsNewer(_latest)) ShowAppUpdateOverlay();
        else await CheckAppUpdateAsync(fromUser: true);
    }

    private void AppUpdateLater_Click(object sender, RoutedEventArgs e)
    {
        if (_latest != null) { Settings.Current.SkippedAppVersion = _latest.Version.ToString(); Settings.Save(); }
        AppUpdateOverlay.Visibility = Visibility.Collapsed;
        ShowToast(Settings.Current.AutoCheckAppUpdate
            ? Loc.T("AppUpdate.PostponedAuto")
            : Loc.T("AppUpdate.Postponed"));
    }

    private async void AppUpdateNow_Click(object sender, RoutedEventArgs e)
    {
        if (_latest == null) return;
        AppUpdateNowButton.IsEnabled = AppUpdateLaterButton.IsEnabled = false;
        AppUpdateProgress.Visibility = Visibility.Visible;
        AppUpdateProgress.Value = 0;
        AppUpdateSubtitle.Text = Loc.T("AppUpdate.Downloading");
        try
        {
            await AppUpdater.InstallAsync(_latest, new Progress<double>(v => AppUpdateProgress.Value = v));
            App.ReleaseInstanceLock();
            _quitting = true;   // fermeture réelle (pas de retour dans la zone de notification)
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            AppUpdateSubtitle.Text = Loc.T("AppUpdate.Failed") + ex.Message;
            AppUpdateNowButton.IsEnabled = AppUpdateLaterButton.IsEnabled = true;
            AppUpdateProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void AutoAppUpdate_Changed(object sender, RoutedEventArgs e)
    {
        if (_settingsInit) return;
        Settings.Current.AutoCheckAppUpdate = AutoAppUpdateCheck.IsChecked == true;
        Settings.Save();
    }

    private void OpenRepo_Click(object sender, RoutedEventArgs e) => Updates.Open(AppUpdater.RepoUrl);

    // Textes de référence, publiés avec le code source (toujours à jour, lisibles sans Centre PC)
    // ------------------------------------------------------------------ retours d'expérience
    private void RefreshFeedbackUi()
    {
        FeedbackCheck.IsChecked = Feedback.Enabled;
        FeedbackCheck.IsEnabled = Feedback.Available;
        HoverSpeechCheck.IsChecked = Settings.Current.HoverSpeech;
        int n = Feedback.Enabled ? Feedback.Queue().Count : 0;
        FeedbackStatus.Text = !Feedback.Available ? Loc.T("Settings.Feedback.NotAvailable")
            : !Feedback.Enabled ? Loc.T("Settings.Feedback.Off")
            : (n == 0 ? Loc.T("Settings.Feedback.QueueEmpty") : Loc.Plural("Settings.Feedback.Queue", n))
              + " " + Loc.T(Feedback.CanSend ? "Settings.Feedback.SendDaily" : "Settings.Feedback.SendInactive")
              + (Feedback.Enabled && Feedback.LastResult != null ? " " + Feedback.LastResult : "");
        FeedbackSendButton.IsEnabled = Feedback.Enabled && Feedback.CanSend && n > 0;
    }

    private void NavGuideReplay_Click(object sender, RoutedEventArgs e) => PlayNavGuide();

    private void HoverSpeech_Click(object sender, RoutedEventArgs e)
    {
        Settings.Current.HoverSpeech = HoverSpeechCheck.IsChecked == true;
        Settings.Save();
        if (Settings.Current.HoverSpeech) NarratorMouse.Suspend(); else NarratorMouse.Restore();   // celle du Narrateur reprend aussitôt si décoché
    }

    private void Feedback_Click(object sender, RoutedEventArgs e)
    {
        Feedback.SetConsent(FeedbackCheck.IsChecked == true);
        if (!Feedback.Enabled) _ = Feedback.EraseAsync();   // ce qui avait déjà été envoyé
        RefreshFeedbackUi();
        ShowToast(Feedback.Enabled ? Loc.T("Settings.Feedback.Thanks")
                  : Loc.T("Settings.Feedback.Disabled"));
    }

    private void FeedbackView_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(Feedback.QueuePath)) Updates.Open("notepad.exe", $"\"{Feedback.QueuePath}\"");
        else ShowToast(Feedback.Enabled ? Loc.T("Settings.Feedback.PreviewEmpty") : Loc.T("Settings.Feedback.PreviewOff"));
    }

    private async void FeedbackSend_Click(object sender, RoutedEventArgs e)
    {
        FeedbackSendButton.IsEnabled = false;
        int n = await Feedback.SendAsync(DateTime.Now, force: true);
        RefreshFeedbackUi();
        ShowToast(n > 0 ? Loc.Plural("Settings.Feedback.Sent", n) : Feedback.LastResult ?? Loc.T("Settings.Feedback.NothingToSend"));
    }

    private void FeedbackClear_Click(object sender, RoutedEventArgs e)
    {
        Feedback.Clear();
        RefreshFeedbackUi();
        ShowToast(Loc.T("Settings.Feedback.Cleared"));
    }

    private void ResetHiddenNotes_Click(object sender, RoutedEventArgs e)
    {
        int n = Settings.Current.HiddenDeviceNotes.Count;
        Settings.Current.HiddenDeviceNotes.Clear();
        Settings.Save();
        _deviceViews.Clear();
        ShowToast(n == 0 ? Loc.T("Settings.Hints.NoneHidden") : Loc.T("Settings.Hints.Restored"));
    }

    // Conditions, confidentialité, usage professionnel : lus dans l'appli (un seul document), jamais sur GitHub
    private void Terms_Click(object sender, RoutedEventArgs e) => OpenTermsViewer("conditions");
    private void Privacy_Click(object sender, RoutedEventArgs e) => OpenTermsViewer("confidentialite");
    private void ProNotice_Click(object sender, RoutedEventArgs e) => OpenTermsViewer("pro");
    private void Footer_Click(object sender, MouseButtonEventArgs e) => NavSettings.IsChecked = true;

    private void OpenDataDir_Click(object sender, RoutedEventArgs e) => Updates.Open(Settings.DataDir);

    private void LogToggle_Click(object sender, RoutedEventArgs e)
    {
        bool show = LogBox.Visibility != Visibility.Visible;
        LogBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        LogToggle.Content = Loc.T(show ? "Updates.HideDetails" : "Updates.ShowDetails2");
    }
}
