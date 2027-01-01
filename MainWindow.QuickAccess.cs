using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using CentrePC.Core;
using Microsoft.Win32;

namespace CentrePC;

/// <summary>
/// Accès rapide : icône près de l'horloge + raccourci clavier ouvrant un petit lanceur d'applications.
/// Proposé une fois, désactivable dans Réglages. Fermer la fenêtre garde alors Centre PC disponible en arrière-plan ;
/// « Quitter » (clic droit sur l'icône) l'arrête vraiment.
/// </summary>
public partial class MainWindow
{
    private TrayHost _tray;
    private LauncherWindow _launcher;
    private bool _quitting;

    private static HotkeyCombo CurrentHotkey => HotkeyCombo.Deserialize(Settings.Current.QuickAccessHotkey);

    /// <summary>Met en place (ou retire) l'icône, le raccourci et le lanceur selon les réglages.</summary>
    private void ApplyQuickAccess()
    {
        var cfg = Settings.Current;
        if (cfg.QuickAccess)
        {
            try
            {
                _launcher ??= new LauncherWindow(() => _apps.Where(a => !Settings.IsHidden(a.Name)), Launch, ShowMainWindow) { Capture = CaptureFromLauncher, RunAction = RunLauncherAction };
                if (_tray == null)
                {
                    _tray = new TrayHost();
                    _tray.LeftClick += () => _launcher.Toggle(nearTray: true);
                    _tray.OpenLauncher += () => _launcher.ShowLauncher(nearTray: true);
                    _tray.Hotkey += () => _launcher.Toggle(nearTray: false);
                    _tray.OpenMain += ShowMainWindow;
                    _tray.Quit += QuitApp;
                    _tray.BalloonClick += OnBalloonClick;
                    _tray.Add();
                }
                StartDownloadWatch();
                var hk = CurrentHotkey;
                bool ok = _tray.SetHotkey(hk);
                _launcher.HotkeyLabel = ok && !hk.IsNone ? hk.Label : null;
                if (!ok) ShowToast(Loc.F("QuickAccess.ShortcutAlreadyUsedAnother", hk.Label));
            }
            catch (Exception ex) { Log.Error("Accès rapide", ex); }
        }
        else
        {
            StopDownloadWatch();
            _tray?.Dispose();
            _tray = null;
            _launcher?.Close();
            _launcher = null;
        }
        ApplyStartWithWindows();
    }

    /// <summary>
    /// Lancement à l'ouverture de session, sans fenêtre : clé « Run » avec « --tray » pour la copie installée, tâche de
    /// démarrage du paquet pour la version Microsoft Store. <paramref name="fromUser"/> : choix fait à l'instant, un refus
    /// de Windows est alors expliqué (jamais à chaque lancement).
    /// </summary>
    private void ApplyStartWithWindows(bool fromUser = false)
    {
        if (Native.IsPackaged) { _ = ApplyPackagedStartupAsync(fromUser); return; }
        if (!SelfInstall.IsInstalledCopy) return;
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (Settings.Current.QuickAccess && Settings.Current.StartWithWindows)
            {
                run.SetValue("CentrePC", $"\"{Environment.ProcessPath}\" --tray");
                // Choix explicite dans Centre PC : une désactivation antérieure dans le Gestionnaire des tâches (Applications de démarrage) est levée
                using var approved = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
                if (approved.GetValue("CentrePC") is byte[] b && b.Length > 0 && (b[0] & 1) == 1)
                    approved.SetValue("CentrePC", new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
            }
            else if (run.GetValue("CentrePC") != null)
                run.DeleteValue("CentrePC", false);
        }
        catch (Exception ex) { Log.Error("Démarrage avec Windows", ex); }
    }

    private async Task ApplyPackagedStartupAsync(bool fromUser)
    {
        var message = await PackagedStartup.SetAsync(Settings.Current.QuickAccess && Settings.Current.StartWithWindows);
        if (message != null && fromUser) ShowToast(message);
    }

    /// <summary>Démarrage avec Windows : tout est chargé, mais seule l'icône près de l'horloge apparaît.</summary>
    public void StartInBackground()
    {
        new WindowInteropHelper(this).EnsureHandle();
        _ = StartupAsync();
    }

    /// <summary>Action choisie dans le lanceur : Centre PC s'ouvre directement au bon endroit.</summary>
    private void RunLauncherAction(string id)
    {
        if (id == "capture") { CaptureFromLauncher("zone"); return; }
        ShowMainWindow();
        if (Overlays.Any(o => o.Visibility == Visibility.Visible)) return;   // une fenêtre est déjà ouverte par-dessus (test en cours…) : on ne la remplace pas
        switch (id)
        {
            case "updates": ShowUpdatesPage(); break;
            case "documents": NavDocuments.IsChecked = true; break;
            case "desktop": NavDesktop.IsChecked = true; break;
            case "devices": NavDevices.IsChecked = true; break;
            case "settings": NavSettings.IsChecked = true; break;
            case "checkup" or "startup" or "space": NavDevices.IsChecked = true; OpenDeviceTest(id); break;
        }
    }

    private void ShowMainWindow()
    {
        _launcher?.HideLauncher();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        Topmost = true;     // contourne la protection de Windows contre le vol du premier plan
        Topmost = false;
        Focus();
    }

    private void QuitApp()
    {
        _quitting = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Accès rapide actif : fermer la fenêtre la cache, Centre PC reste disponible près de l'horloge
        if (!_quitting && _tray != null && Settings.Current.QuickAccess)
        {
            e.Cancel = true;
            Hide();
            if (!Settings.Current.TrayHintShown)
            {
                var hk = _launcher?.HotkeyLabel;
                _tray.ShowBalloon(Loc.T("QuickAccess.CentrePcStillAvailable"),
                    Loc.T("QuickAccess.ClickIcon") + (hk != null ? Loc.F("QuickAccess.Press", hk) : "") + Loc.T("QuickAccess.OpenAppsRightClick"));
                Settings.Current.TrayHintShown = true;
                Settings.Save();
            }
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        StopDownloadWatch();
        StopDesktopWatch();
        _tray?.Dispose();
        _tray = null;
        base.OnClosed(e);
    }

    /// <summary>Applications lancées récemment (affichées en tête du lanceur).</summary>
    private static void RememberLaunch(AppItem a)
    {
        var recent = Settings.Current.RecentApps;
        recent.RemoveAll(n => n.Equals(a.Name, StringComparison.OrdinalIgnoreCase));
        recent.Insert(0, a.Name);
        if (recent.Count > 12) recent.RemoveRange(12, recent.Count - 12);
        Settings.Save();
    }

    // ------------------------------------------------------------------ proposition (une seule fois)
    /// <summary>
    /// Premier lancement depuis l'arrivée de l'accès rapide : on demande à l'utilisateur s'il le veut (une seule fois,
    /// après l'accueil, et seulement quand la fenêtre est affichée).
    /// </summary>
    /// <summary>« startup » : l'accès rapide est déjà utilisé, seule la proposition de démarrer avec Windows est faite.</summary>
    private bool _offerStartupOnly;

    private static bool CanStartWithWindows => Native.IsPackaged || SelfInstall.IsInstalledCopy;

    /// <summary>
    /// Un seul écran proposé par lancement (accueil, accès rapide ou mise à jour de Centre PC) : les autres attendent le
    /// lancement suivant, pour ne pas enchaîner les fenêtres devant l'utilisateur.
    /// </summary>
    private bool _launchScreen;

    /// <summary>
    /// Raccourci proposé au lanceur : le premier vraiment libre, Alt + Espace d'abord (Alt + Espace est aussi celui de
    /// ChatGPT, Ctrl + Alt + Espace celui de Claude…). Rien ne change si aucun n'est libre.
    /// </summary>
    private void ProposeFreeHotkey()
    {
        try
        {
            var scanned = HotkeyConflicts.ScanKnownApps();
            var names = InstalledNames();
            var candidates = new[] { new HotkeyCombo(HotkeyCombo.Alt, 0x20), new HotkeyCombo(HotkeyCombo.Ctrl | HotkeyCombo.Alt, 0x20), new HotkeyCombo(HotkeyCombo.Ctrl | HotkeyCombo.Shift, 0x20),
                               new HotkeyCombo(HotkeyCombo.Alt | HotkeyCombo.Shift, 0x20), new HotkeyCombo(HotkeyCombo.Ctrl | HotkeyCombo.Alt | HotkeyCombo.Shift, 0x20) };
            // Lecteur d'écran actif : Ctrl + Maj + Espace d'abord, et jamais de combinaison proche de celles de Windows
            // (Alt + Espace ouvre le menu de la fenêtre, Alt + Maj change la langue du clavier) qui ferait perdre le fil.
            // Le raccourci choisi ensuite par la personne est gardé tel quel.
            if (Accessibility.ScreenReaderRunning)
                candidates = new[] { new HotkeyCombo(HotkeyCombo.Ctrl | HotkeyCombo.Shift, 0x20), new HotkeyCombo(HotkeyCombo.Ctrl | HotkeyCombo.Alt | HotkeyCombo.Shift, 0x20),
                                     new HotkeyCombo(HotkeyCombo.Ctrl | HotkeyCombo.Alt, 0x20) };
            var free = candidates
                .FirstOrDefault(c => HotkeyConflicts.Check(c, null, scanned, names).State is HotkeyState.Free or HotkeyState.Note);
            if (free != null) Settings.Current.QuickAccessHotkey = free.Serialize();
        }
        catch (Exception ex) { Log.Error("Raccourci proposé", ex); }
    }

    private void MaybeOfferQuickAccess()
    {
        var cfg = Settings.Current;
        if (_launchScreen) return;
        if (!cfg.OnboardingDone || !IsVisible || WelcomeOverlay.Visibility == Visibility.Visible || QuickOfferOverlay.Visibility == Visibility.Visible) return;
        if (cfg.SetupDone) return;   // déjà réglé dans l'écran d'accueil (démarrage, raccourci, retours)
        // Accès rapide déjà actif mais Centre PC ne démarre pas avec Windows : on le propose une fois (jamais si l'accès rapide a été refusé)
        _offerStartupOnly = cfg.QuickAccessAsked;
        if (_offerStartupOnly && (!cfg.QuickAccess || cfg.StartWithWindows || cfg.StartupAsked || !CanStartWithWindows)) return;
        if (!_offerStartupOnly) ProposeFreeHotkey();
        FillQuickOffer();
        _launchScreen = true;
        QuickOfferOverlay.Visibility = Visibility.Visible;
    }

    /// <summary>Textes de la proposition d'accès rapide (aussi utilisé par la photographie des écrans, sans rien régler).</summary>
    private void FillQuickOffer()
    {
        var hk = CurrentHotkey;
        QuickOfferBadge.Text = _offerStartupOnly ? Loc.T("QuickAccess.New") : Loc.T("QuickAccess.QuickAccess");
        QuickOfferTitle.Text = _offerStartupOnly ? Loc.T("QuickAccess.LauncherReadySoonPc") : Loc.T("QuickAccess.CentrePcAlwaysHand");
        QuickOfferText.Text = _offerStartupOnly
            ? Loc.T("QuickAccess.CentrePcStartWindows")
            : Loc.T("QuickAccess.NoNeedKeepWindow");
        FillKeyCaps(QuickOfferKeys, hk);
        QuickOfferStartupRow.Visibility = CanStartWithWindows ? Visibility.Visible : Visibility.Collapsed;
        QuickOfferStartup.IsChecked = true;
        QuickOfferStartup.Visibility = _offerStartupOnly ? Visibility.Collapsed : Visibility.Visible;   // décision portée par le bouton
        QuickOfferYesButton.Content = _offerStartupOnly ? Loc.T("QuickAccess.StartWindows") : Loc.T("QuickAccess.Turn");
        QuickOfferNoButton.Content = _offerStartupOnly ? Loc.T("QuickAccess.NoThanks") : Loc.T("QuickAccess.LaterSettings");
    }

    private void QuickOfferYes_Click(object sender, RoutedEventArgs e)
    {
        var cfg = Settings.Current;
        cfg.QuickAccess = true;
        cfg.QuickAccessAsked = true;
        cfg.StartupAsked = true;
        cfg.StartWithWindows = CanStartWithWindows && (_offerStartupOnly || QuickOfferStartup.IsChecked == true);
        Settings.Save();
        QuickOfferOverlay.Visibility = Visibility.Collapsed;
        ApplyQuickAccess();
        InitQuickAccessSettings();
        var hk = _launcher?.HotkeyLabel;
        ShowToast(cfg.StartWithWindows
            ? Loc.T("QuickAccess.AllSetNextTime") + (hk != null ? Loc.F("QuickAccess.TryRightNow", hk) : ".")
            : Loc.T("QuickAccess.QuickAccessTurned") + (hk != null ? Loc.F("QuickAccess.TryHotkey", hk) : Loc.T("QuickAccess.ClickIconNotificationArea")));
        // Montrer où Centre PC se trouve désormais
        _tray?.ShowBalloon(Loc.T("QuickAccess.CentrePcHere"), (hk != null ? Loc.F("QuickAccess.OpensLauncher", hk) : "") + Loc.T("QuickAccess.ClickIconLauncherRight"));
    }

    private void QuickOfferNo_Click(object sender, RoutedEventArgs e)
    {
        var cfg = Settings.Current;
        if (_offerStartupOnly) cfg.StartupAsked = true; else cfg.QuickAccessAsked = true;
        Settings.Save();
        QuickOfferOverlay.Visibility = Visibility.Collapsed;
        ShowToast(Loc.T("QuickAccess.OkTurnAnyTime"));
    }

    // ------------------------------------------------------------------ Réglages : raccourci, conflits
    private bool _quickInit;
    private bool _capturing;
    private Button _captureButton;

    private void InitQuickAccessSettings()
    {
        _quickInit = true;
        var cfg = Settings.Current;
        QuickAccessCheck.IsChecked = cfg.QuickAccess;
        bool canStartup = CanStartWithWindows;
        StartWithWindowsCheck.IsChecked = cfg.StartWithWindows;
        StartWithWindowsCheck.IsEnabled = cfg.QuickAccess && canStartup;
        StartWithWindowsCheck.ToolTip = canStartup ? null : Loc.T("QuickAccess.AvailableInstalledVersionCentre");
        QuickOptions.IsEnabled = cfg.QuickAccess;
        QuickOptions.Opacity = cfg.QuickAccess ? 1 : 0.5;
        _quickInit = false;
        BuildHotkeyList();
    }

    /// <summary>
    /// Liste des raccourcis avec leur état : vert disponible, orange utilisé par une application connue (libérable) ou
    /// probablement utilisé, rouge réservé ou pris. Plus un raccourci au choix, saisi au clavier.
    /// </summary>
    private void BuildHotkeyList()
    {
        QuickHotkeys.Children.Clear();
        if (!Settings.Current.QuickAccess) return;
        var current = CurrentHotkey;
        List<HotkeyOwner> scanned;
        try { scanned = HotkeyConflicts.ScanKnownApps(); } catch (Exception ex) { Log.Error("Raccourcis", ex); scanned = new(); }
        var names = InstalledNames();
        var list = HotkeyConflicts.Suggestions.ToList();
        if (!current.IsNone && !list.Contains(current)) list.Insert(0, current);   // raccourci personnalisé en cours
        foreach (var k in list.Append(HotkeyCombo.None))
            QuickHotkeys.Children.Add(HotkeyRow(k, HotkeyConflicts.Check(k, current, scanned, names), k == current));

        // Raccourci au choix
        var custom = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        custom.ColumnDefinitions.Add(new ColumnDefinition());
        custom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        custom.Children.Add(new TextBlock { Text = Loc.T("QuickAccess.AnotherShortcutClickRecord"),
                                            Style = (Style)FindResource("Subtle"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        _captureButton = new Button { Style = (Style)FindResource("BaseButton"), Content = Loc.T("QuickAccess.RecordShortcut"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(12, 0, 0, 0) };
        _captureButton.Click += (_, _) => StartCapture();
        _captureButton.PreviewKeyDown += Capture_KeyDown;
        _captureButton.LostKeyboardFocus += (_, _) => StopCapture();
        Grid.SetColumn(_captureButton, 1);
        custom.Children.Add(_captureButton);
        QuickHotkeys.Children.Add(custom);

        int freed = Settings.Current.HotkeyBackups.Count;
        if (freed > 0)
            QuickHotkeys.Children.Add(new TextBlock
            {
                Text = Loc.F("QuickAccess.OtherAppsChanged", string.Join(", ", Settings.Current.HotkeyBackups.Select(b => b.App).Distinct())) + " "
                     + Loc.T("QuickAccess.TheyWillRestoredExactly"),
                Style = (Style)FindResource("Subtle"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0)
            });
    }

    private FrameworkElement HotkeyRow(HotkeyCombo k, HotkeyCheck check, bool selected)
    {
        var (color, glyph) = check.State switch
        {
            HotkeyState.Free => ("#10B981", ""),
            HotkeyState.Note => ("#10B981", ""),
            HotkeyState.Freeable => ("#F59E0B", ""),
            HotkeyState.LikelyUsed => ("#F59E0B", ""),
            _ => ("#EF4444", "")
        };
        var brush = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(color);
        bool blocked = check.State == HotkeyState.Blocked;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // Pastille de sélection
        grid.Children.Add(new Border
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(selected ? 5 : 1.5), VerticalAlignment = VerticalAlignment.Center,
            BorderBrush = selected ? (System.Windows.Media.Brush)FindResource("Accent") : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x5A, 0x5A, 0x6E))
        });
        var name = new TextBlock { Text = k.Label, FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(name, 1); grid.Children.Add(name);
        var state = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        state.Children.Add(new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), FontSize = 12, Foreground = brush, VerticalAlignment = VerticalAlignment.Center });
        var status = new TextBlock { Text = selected && check.State is HotkeyState.Free or HotkeyState.Note ? Loc.T("QuickAccess.UsedCentrePc") + (check.State == HotkeyState.Note ? " · " + check.Text : "") : check.Text,
                                     Foreground = brush, FontSize = 12.5, Margin = new Thickness(8, 0, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
        state.Children.Add(status);
        Grid.SetColumn(state, 2); grid.Children.Add(state);
        if (check.UnknownOwner)
        {
            // Propriétaire inconnu : l'utilisateur peut le faire identifier en déclenchant le raccourci
            var identify = new Button { Style = (Style)FindResource("BaseButton"), Content = Loc.T("QuickAccess.Identify"), Padding = new Thickness(12, 4, 12, 4), Cursor = Cursors.Hand,
                                        Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                                        ToolTip = Loc.T("QuickAccess.ChecksWhoUsesShortcut") };
            identify.Click += (_, _) => IdentifyHotkey(k, status, identify);
            Grid.SetColumn(identify, 3); grid.Children.Add(identify);
        }

        var row = new ClickBorder
        {
            Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 2), Child = grid,
            Background = selected ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x30, 0x7C, 0x5C, 0xFF)) : System.Windows.Media.Brushes.Transparent,
            Cursor = blocked ? Cursors.No : Cursors.Hand, Opacity = blocked && !check.UnknownOwner ? 0.55 : 1,
            ToolTip = blocked ? check.Text + Loc.T("QuickAccess.ShortcutNotOffered") : null
        };
        if (!blocked && !selected) row.MouseLeftButtonUp += (_, _) => ChooseHotkey(k);
        else row.Focusable = false;   // rien à faire sur cette ligne : le clavier passe à la suivante
        return row;
    }

    /// <summary>
    /// « Identifier… » : on prévient que la vérification passe par le déclenchement du raccourci (l'action de l'autre
    /// application aura lieu), puis on regarde quelle fenêtre réagit quand l'utilisateur appuie.
    /// </summary>
    private async void IdentifyHotkey(HotkeyCombo k, TextBlock status, Button button)
    {
        if (MessageBox.Show(Loc.F("QuickAccess.FindOutWhichApp", k.Label)
                            + Loc.F("QuickAccess.OkPressOtherApp", k.Label)
                            + Loc.T("QuickAccess.WindowOpeningScreenshotMicrophone"),
                            Loc.T("QuickAccess.CentrePcShortcutCheck"), MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
        button.IsEnabled = false;
        status.Text = Loc.F("QuickAccess.CheckingPressNowAction", k.Label);
        status.Foreground = (System.Windows.Media.Brush)FindResource("Accent");
        var (pressed, app) = await HotkeyProbe.IdentifyAsync(k);
        ShowMainWindow();   // l'autre application a pu passer devant : on revient montrer le résultat
        if (!pressed) ShowToast(Loc.F("QuickAccess.WasNotPressedCheck", k.Label));
        else if (app == null) ShowToast(Loc.F("QuickAccess.NoWindowReactedApp", k.Label));
        else
        {
            Settings.Current.HotkeyIdentified[k.Serialize()] = app;
            Settings.Save();
            ShowToast(Loc.F("QuickAccess.Used", k.Label, app));
        }
        BuildHotkeyList();
    }

    /// <summary>
    /// Choix d'un raccourci : les réglages libérés pour l'ancien sont remis, puis, si une application connue utilise
    /// le nouveau, Centre PC propose de le lui libérer (réglage d'origine sauvegardé).
    /// </summary>
    private void ChooseHotkey(HotkeyCombo k)
    {
        var current = CurrentHotkey;
        if (k == current) return;
        // L'ancien choix est abandonné : les autres applications retrouvent leur réglage d'origine
        int restored = HotkeyConflicts.RestoreAll(keep: k);
        var scanned = HotkeyConflicts.ScanKnownApps();
        var check = HotkeyConflicts.Check(k, current, scanned, InstalledNames());
        string done = null;
        switch (check.State)
        {
            case HotkeyState.Blocked:
                ShowToast($"{k.Label} : {check.Text}.");
                BuildHotkeyList();
                return;
            case HotkeyState.LikelyUsed:
                if (MessageBox.Show(Loc.F("QuickAccess.NNcentrePcT", k.Label, check.Text),
                                    Loc.T("App.Name"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                { BuildHotkeyList(); return; }
                break;
            case HotkeyState.Freeable:
                var apps = string.Join(", ", check.Owners.Select(o => o.App).Distinct());
                bool restarts = check.Owners.Any(o => o.Processes.Length > 0);
                if (MessageBox.Show(Loc.F("QuickAccess.UsedNNfreeShortcut", k.Label, apps, apps)
                                    + (restarts ? Loc.T("QuickAccess.WillRestarted") : "") + Loc.T("QuickAccess.NNitsOriginalSetting")
                                    + Loc.T("QuickAccess.ChooseAnotherShortcutTurn"),
                                    Loc.T("App.Name"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                { BuildHotkeyList(); return; }
                var (changes, error) = HotkeyConflicts.Free(check, k, scanned);
                if (error != null) { ShowToast(Loc.T("QuickAccess.CouldnTFreeShortcut") + error); BuildHotkeyList(); return; }
                done = string.Join(" · ", changes.Select(c => Loc.F("QuickAccess.NowUses", c.app, c.now.Label)));
                break;
        }
        Settings.Current.QuickAccessHotkey = k.Serialize();
        Settings.Save();
        Feedback.RecordHotkey(k.Label, check.State switch { HotkeyState.Freeable => "libere", HotkeyState.LikelyUsed => "accepte", _ => "aucun" },
                              HotkeyConflicts.Suggestions.Contains(k));
        ApplyQuickAccess();
        BuildHotkeyList();
        // L'ancien raccourci est rendu : l'application à qui il revient ne le reprend qu'à son prochain démarrage
        var previousOwner = current.IsNone ? null : HotkeyConflicts.KnownDefaultOwner(current, InstalledNames());
        if (previousOwner != null)
            done = (done != null ? done + ". " : "") + Loc.F("QuickAccess.FreeRestartSoGets", current.Label, previousOwner.Split(' ')[0]);
        ShowToast((k.IsNone ? Loc.T("QuickAccess.NoShortcutLauncherOpens") : Loc.F("QuickAccess.ShortcutN", k.Label))
                  + (done != null ? ". " + done : restored > 0 ? Loc.T("QuickAccess.OriginalSettingRestoredOther") : ""));
    }

    // ------------------------------------------------------------------ saisie d'un raccourci au clavier
    private void StartCapture()
    {
        _capturing = true;
        _tray?.PauseHotkey(true, CurrentHotkey);   // le raccourci actuel ne doit pas ouvrir le lanceur pendant la saisie
        _captureButton.Content = Loc.T("QuickAccess.PressKeyCombinationEsc");
        _captureButton.Focus();
    }

    private void StopCapture()
    {
        if (!_capturing) return;
        _capturing = false;
        _tray?.PauseHotkey(false, CurrentHotkey);
        if (_captureButton != null) _captureButton.Content = Loc.T("QuickAccess.Record");
    }

    private void Capture_KeyDown(object sender, KeyEventArgs e)
    {
        if (!_capturing) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None) { StopCapture(); return; }
        var combo = HotkeyCombo.FromKeyboard(key, Keyboard.Modifiers);
        if (combo == null)
        {
            // Seules des touches de modification sont enfoncées : on les montre en attendant la touche
            var mods = new List<string>();
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) mods.Add(Loc.T("QuickAccess.Windows"));
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mods.Add(Loc.T("QuickAccess.Ctrl"));
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mods.Add(Loc.T("QuickAccess.Alt"));
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mods.Add(Loc.T("QuickAccess.Shift"));
            _captureButton.Content = string.Join(" + ", mods) + " + …";
            return;
        }
        StopCapture();
        ChooseHotkey(combo);
    }

    private void QuickAccess_Changed(object sender, RoutedEventArgs e)
    {
        if (_quickInit) return;
        Settings.Current.QuickAccess = QuickAccessCheck.IsChecked == true;
        Settings.Current.QuickAccessAsked = true;
        Settings.Save();
        // Accès rapide désactivé : les autres applications retrouvent leurs raccourcis d'origine
        if (!Settings.Current.QuickAccess && HotkeyConflicts.RestoreAll() > 0)
            ShowToast(Loc.T("QuickAccess.OriginalSettingsRestoredApps"));
        ApplyQuickAccess();
        InitQuickAccessSettings();
    }

    private void StartWithWindows_Changed(object sender, RoutedEventArgs e)
    {
        if (_quickInit) return;
        Settings.Current.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
        Settings.Save();
        ApplyStartWithWindows(fromUser: true);
    }

    private void QuickTry_Click(object sender, RoutedEventArgs e) => _launcher?.ShowLauncher(nearTray: false);
}
