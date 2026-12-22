using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using CentrePC.Core;

namespace CentrePC;

/// <summary>Page Mises à jour : recherche, applications, pilotes, installation, avancement et rapport.</summary>
public partial class MainWindow
{
    // =====================================================================================
    //  Page Mises à jour
    // =====================================================================================
    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        _online = await Network.IsOnlineAsync();
        ApplyOnlineState();
        if (!_online) { if (sender != this) ShowToast(Loc.T("Updates.NoInternetConnectionT")); return; }
        bool follow = ScanButton.IsKeyboardFocused;
        ScanButton.IsEnabled = false;
        ScanButtonText.Text = Loc.T("Updates.Searching");
        if (sender != this) Accessibility.Announce(ScanButton, Loc.T("Updates.SearchingUpdatesMayTake"), interrupt: false);
        SumApps.Text = SumWu.Text = SumDrivers.Text = "…";
        SumAppsSub.Text = SumWuSub.Text = SumDriversSub.Text = Loc.T("Updates.Searching2");
        DriversEmpty.Text = Loc.T("Updates.SearchingDrivers");
        DriversEmpty.Visibility = Visibility.Visible;
        _drivers.Clear();
        WingetEmpty.Text = Loc.T("Updates.SearchingAppsUpdate");
        WuEmpty.Text = Loc.T("Updates.QueryingWindowsUpdateMay");
        WingetEmpty.Visibility = WuEmpty.Visibility = Visibility.Visible;
        _winget.Clear(); _wu.Clear();

        // Le matériel d'abord : il indique quel pilote graphique est géré par le logiciel du fabricant
        try { _hw = await Updates.ScanHardwareAsync(); ShowHardware(); } catch { }
        var tWinget = Updates.ScanWingetAsync();
        var tWu = Updates.ScanWindowsUpdateAsync(_hw);

        try
        {
            foreach (var u in await tWinget) _winget.Add(u);
            _wingetScanned = true;
            ShowWingetSummary();
            WingetEmpty.Text = Loc.T("Updates.AllAppsUpDate");
        }
        catch (Exception ex) { SumApps.Text = "!"; SumAppsSub.Text = Loc.T("Updates.WingetUnavailable"); WingetEmpty.Text = ex.Message; }
        WingetEmpty.Visibility = _winget.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AllAppsCheck.IsChecked = true;

        try
        {
            var scan = await tWu;
            foreach (var u in scan.System) _wu.Add(u);
            SumWu.Text = _wu.Count.ToString();
            SumWuSub.Text = _wu.Count == 0 ? Loc.T("Updates.WindowsUpDate") : Loc.T("Updates.SystemUpdate");
            WuEmpty.Text = Loc.T("Updates.WindowsUpDate2");

            foreach (var d in scan.Drivers) _drivers.Add(d);
            int real = _drivers.Count(d => d.CanSelect);
            SumDrivers.Text = real.ToString();
            var managed = _drivers.FirstOrDefault(d => !d.CanSelect)?.ManagedBy;
            SumDriversSub.Text = real == 0 ? (managed != null ? Loc.F("Updates.GraphicsVia2", managed) : Loc.T("Updates.EverythingUpDate"))
                               : managed != null ? Loc.F("Updates.GraphicsVia", managed) : Loc.T("Updates.UpdateAvailable");
            DriversEmpty.Text = Loc.T("Updates.AllDriversOfferedWindows");
            AllDriversCheck.IsChecked = true;
        }
        catch (Exception ex)
        {
            SumWu.Text = SumDrivers.Text = "!"; SumWuSub.Text = SumDriversSub.Text = Loc.T("Updates.ErrorShort");
            WuEmpty.Text = DriversEmpty.Text = Loc.T("Updates.WindowsUpdate2") + ex.Message;
        }
        WuEmpty.Visibility = _wu.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DriversEmpty.Visibility = _drivers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        Settings.Current.LastUpdateCheck = DateTime.Now;
        Settings.Save();
        UpdateLastCheck();
        UpdateBadge();
        ScanButton.IsEnabled = true;
        ScanButtonText.Text = Loc.T("Updates.SearchAgain");
        if (follow) ScanButton.Focus();
        if (sender != this)
            Accessibility.Announce(ScanButton, Loc.F("Updates.SearchFinishedAppsWindows", SumApps.Text, SumAppsSub.Text, SumWu.Text, SumWuSub.Text)
                                               + Loc.F("Updates.DriversSpoken", SumDrivers.Text, SumDriversSub.Text), interrupt: false);
    }

    private void ShowWingetSummary()
    {
        SumApps.Text = _winget.Count.ToString();
        SumAppsSub.Text = _winget.Count == 0 ? Loc.T("Updates.EverythingUpDate") : Loc.T("Updates.UpdateAvailable");
    }

    private void UpdateBadge()
    {
        int n = _winget.Count + _wu.Count(u => !u.Ignored) + _drivers.Count(d => d.CanSelect);
        UpdatesBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdatesBadgeText.Text = n.ToString();
        AutomationProperties.SetName(UpdatesBadgeText, n == 1 ? Loc.T("Updates.1UpdateAvailable") : Loc.F("Updates.UpdatesAvailable", n));
    }

    private void UpdateLastCheck()
    {
        var d = Settings.Current.LastUpdateCheck;
        LastCheckText.Text = d == null ? Loc.T("Updates.ClickSearchScanPc") : Loc.F("Updates.LastCheck", d);
    }

    private void AllApps_Changed(object sender, RoutedEventArgs e)
    {
        foreach (var u in _winget) u.Selected = AllAppsCheck.IsChecked == true;
    }

    private void AllDrivers_Changed(object sender, RoutedEventArgs e)
    {
        // Les firmwares restent à cocher un par un
        foreach (var d in _drivers.Where(d => !d.IsFirmware)) d.Selected = AllDriversCheck.IsChecked == true;
    }

    private void ExcludeDriver_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DriverUpdate d || string.IsNullOrEmpty(d.HardwareId)) return;
        var cfg = Settings.Current;
        if (!cfg.DriverExclusions.Contains(d.HardwareId, StringComparer.OrdinalIgnoreCase)) cfg.DriverExclusions.Add(d.HardwareId);
        cfg.DriverExclusionNames[d.HardwareId] = d.Name;
        Settings.Save();
        _drivers.Remove(d);
        SumDrivers.Text = _drivers.Count(x => x.CanSelect).ToString();
        DriversEmpty.Visibility = _drivers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateBadge();
        RefreshExclusions();
        ShowToast(Loc.F("Updates.DriverHiddenUndoneSettings", d.Name));
    }

    /// <summary>Liste des applications et pilotes exclus des mises à jour (page Réglages).</summary>
    private void RefreshExclusions()
    {
        var cfg = Settings.Current;
        var rows = cfg.WingetExclusions.Select(id => new ExclusionRow { Kind = "app", Key = id, Name = id, Label = Loc.T("Updates.AppWinget") })
            .Concat(cfg.DriverExclusions.Select(h => new ExclusionRow
            {
                Kind = "driver", Key = h, Label = Loc.T("Models.Driver") + " · " + h,
                Name = cfg.DriverExclusionNames.TryGetValue(h, out var n) ? n : h
            }))
            .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        ExclusionsList.ItemsSource = rows;
        ExclusionsEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RestoreExclusion_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ExclusionRow r) return;
        var cfg = Settings.Current;
        if (r.Kind == "app") cfg.WingetExclusions.RemoveAll(x => x.Equals(r.Key, StringComparison.OrdinalIgnoreCase));
        else { cfg.DriverExclusions.RemoveAll(x => x.Equals(r.Key, StringComparison.OrdinalIgnoreCase)); cfg.DriverExclusionNames.Remove(r.Key); }
        Settings.Save();
        RefreshExclusions();
        ShowToast(Loc.F("Updates.WillOfferedAgainNext", r.Name));
    }

    private void ShowHardware()
    {
        if (_hw == null) return;
        GpuInfo.Children.Clear(); BoardInfo.Children.Clear(); PeriphInfo.Children.Clear();

        // ---- Carte graphique
        int? gpuAge = _hw.GpuDriverDate is DateTime gd ? (int)(DateTime.Now - gd).TotalDays : null;
        AddInfo(GpuInfo, _hw.GpuName ?? Loc.T("Updates.NotDetected"), true);
        if (_hw.GpuDriver != null)
            AddInfo(GpuInfo, Loc.F("Updates.DriverN", _hw.GpuDriver) + (_hw.GpuDriverDate is DateTime d1 ? Loc.F("Updates.DatedOn", d1) : ""));
        if (_hw.GpuToolName != null)
            AddInfo(GpuInfo, _hw.GpuToolVersion != null ? $"{_hw.GpuToolName} {_hw.GpuToolVersion}" : Loc.F("Updates.NotInstalled", _hw.GpuToolName));
        foreach (var g in _hw.OtherGpus) AddInfo(GpuInfo, Loc.T("Updates.Also") + g);
        GpuToolButton.Content = _hw.GpuToolName == null ? Loc.T("Updates.GraphicsDrivers")
            : _hw.GpuToolPath != null ? Loc.F("Common.OpenName", _hw.GpuToolName) : Loc.F("Updates.Download", _hw.GpuToolName);
        GpuToolButton.Visibility = _hw.GpuToolName == null && _hw.GpuName == null ? Visibility.Collapsed : Visibility.Visible;
        SumGpu.Text = gpuAge == null ? "?" : gpuAge <= 90 ? Loc.T("Updates.UpDate") : Loc.T("Updates.Check2");
        SumGpuSub.Text = gpuAge == null ? (_hw.GpuName ?? "") : Loc.F("Updates.DriverDaysOld", _hw.GpuVendor switch { "Inconnu" => Loc.T("Checkup.Unknown"), "Autre" => Loc.T("Updates.OtherVendor"), var v => v }, gpuAge);

        // ---- PC / carte mère / BIOS / chipset
        int? biosAge = _hw.BiosDate is DateTime bd ? (int)(DateTime.Now - bd).TotalDays : null;
        BoardTitle.Text = _hw.IsLaptop ? Loc.T("Updates.LaptopBios") : Loc.T("Updates.MotherboardBios");
        bool branded = _hw.IsLaptop || (_hw.SystemMaker != null && !Regex.IsMatch(_hw.SystemMaker, "System manufacturer|To be filled|Default string|O.E.M", RegexOptions.IgnoreCase)
                                        && !string.Equals(_hw.SystemMaker, _hw.BoardMaker, StringComparison.OrdinalIgnoreCase));
        AddInfo(BoardInfo, (branded ? $"{_hw.SystemMaker} {_hw.SystemModel}" : $"{_hw.BoardMaker} {_hw.BoardModel}").Trim(), true);
        if (branded && !string.IsNullOrEmpty(_hw.BoardModel)) AddInfo(BoardInfo, Loc.F("Updates.Motherboard", _hw.BoardMaker, _hw.BoardModel));
        AddInfo(BoardInfo, $"BIOS {_hw.BiosVersion}" + (_hw.BiosDate is DateTime d2 ? Loc.F("Updates.DatedOn", d2) : ""));
        if (_hw.CpuName != null) AddInfo(BoardInfo, _hw.CpuName);
        // Microcode du processeur (livré par le BIOS) : défaut de dégradation des Intel 13e / 14e génération
        var micro = CpuMicrocode.Assess(_hw.CpuName);
        if (micro.text != null) AddInfo(BoardInfo, (micro.level >= DeviceStatus.Warning ? "⚠ " : "") + micro.text, micro.level >= DeviceStatus.Warning);
        if (_hw.ChipsetName != null)
            AddInfo(BoardInfo, _hw.ChipsetVersion != null ? $"{_hw.ChipsetName} {_hw.ChipsetVersion}" : Loc.F("Updates.NotDetected2", _hw.ChipsetName));
        // Page du modèle exact quand elle est connue (carte mère d'un PC monté, numéro de série d'un PC de marque)
        var exact = Updates.ModelSupportUrl(_hw) != null;
        var board = System.Text.RegularExpressions.Regex.Replace(_hw.BoardModel ?? "", @"\s*\((MS|rev)[^)]*\)\s*$", "").Trim();
        BiosButton.Content = exact && !_hw.IsLaptop && board.Length > 0 ? Loc.F("Updates.PageBiosDrivers", _hw.SupportName, board)
                           : exact ? Loc.F("Updates.PagePcBiosDrivers", _hw.SupportName)
                           : _hw.SupportName != null ? Loc.F("Updates.SupportBios", _hw.SupportName) : Loc.T("Updates.LookBiosUpdate");
        SumBios.Text = micro.level == DeviceStatus.Problem ? Loc.T("Updates.NeedsUpdating") : biosAge == null ? "?" : biosAge <= 365 && micro.level == DeviceStatus.Ok ? Loc.T("Updates.Recent") : Loc.T("Updates.Check2");
        SumBiosSub.Text = biosAge == null ? "" : Loc.F("Updates.BiosAgeMonths", _hw.BiosVersion, biosAge / 30);

        // ---- Périphériques et outils du constructeur
        foreach (var p in _hw.MakerTools) AddInfo(PeriphInfo, "• " + p + Loc.T("Updates.ManufacturerTool"));
        foreach (var p in _hw.PeripheralApps) AddInfo(PeriphInfo, "• " + p);
        if (_hw.PeripheralApps.Count == 0 && _hw.MakerTools.Count == 0)
            AddInfo(PeriphInfo, Loc.T("Updates.NoDeviceSoftwareDetected"));
    }

    private static void AddInfo(Panel panel, string text, bool strong = false)
    {
        panel.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4),
            FontSize = strong ? 14.5 : 13, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = (Brush)Application.Current.FindResource(strong ? "Text" : "Text2")
        });
    }

    private void OpenGpuTool_Click(object sender, RoutedEventArgs e)
    {
        if (_hw?.GpuToolPath != null) Updates.Open(_hw.GpuToolPath);
        else if (_hw?.GpuToolUrl != null) Updates.Open(_hw.GpuToolUrl);
        else Updates.Open("ms-settings:windowsupdate");
    }

    private void Bios_Click(object sender, RoutedEventArgs e)
    {
        if (_hw?.SupportUrl != null) { Updates.Open(_hw.SupportUrl); return; }
        var model = _hw?.IsLaptop == true ? $"{_hw.SystemMaker} {_hw.SystemModel}" : $"{_hw?.BoardMaker} {_hw?.BoardModel}";
        Updates.Open("https://www.google.com/search?q=" + Uri.EscapeDataString($"{model} BIOS support".Trim()));
    }

    // ---------- Installation ----------
    private DispatcherTimer _tail;
    private long _logPos;
    private Process _installProc;
    private string _logPath;
    private readonly StringBuilder _partial = new();
    private ShortcutSnapshot _snapshot;
    private readonly List<Updates.ManualAction> _manual = new();

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        _online = await Network.IsOnlineAsync();
        ApplyOnlineState();
        if (!_online) { ShowToast(Loc.T("Updates.NoInternetConnectionT2")); return; }
        var opt = new Updates.InstallOptions
        {
            GpuFilter = _hw?.GpuDriverFilter ?? "",
            RestorePoint = OptRestore.IsChecked == true,
            Apps = OptApps.IsChecked == true,
            WindowsUpdate = OptWu.IsChecked == true,
            Drivers = OptDrivers.IsChecked == true,
            Store = OptStore.IsChecked == true,
            Defender = OptDefender.IsChecked == true,
        };
        InstallButton.IsEnabled = false;   // pas de double clic pendant la préparation
        if (opt.Drivers)
            opt.DriverUpdates = _drivers.Where(d => d.Selected && d.CanSelect && d.UpdateId != null)
                .Select(d => new Updates.PackageRef { Id = d.UpdateId, Name = d.Name }).ToList();
        if (opt.Drivers && opt.DriverUpdates.Count == 0) opt.Drivers = false;
        if (opt.Apps)
        {
            // Chaque application est traitée une par une (vérifications avant / après) : il faut donc la liste
            IEnumerable<WingetUpdate> selected = _winget.Where(u => u.Selected);
            if (!_wingetScanned)
            {
                ShowToast(Loc.T("Updates.SearchingAppsUpdate"));
                try { selected = await Updates.ScanWingetAsync(); } catch { selected = Enumerable.Empty<WingetUpdate>(); }
            }
            opt.Packages = selected.Select(u => new Updates.PackageRef { Id = u.Id, Name = u.Name }).ToList();
        }

        _steps.Clear();
        if (opt.RestorePoint) _steps.Add(new StepItem { Key = "restore", Title = Loc.T("Updates.RestorePoint") });
        if (opt.Apps) _steps.Add(new StepItem { Key = "apps", Title = Loc.T("Updates.Apps") });
        if (opt.WindowsUpdate) _steps.Add(new StepItem { Key = "wu", Title = Loc.T("Updates.WindowsUpdate") });
        if (opt.Drivers) _steps.Add(new StepItem { Key = "drivers", Title = Loc.T("Updates.Drivers") });
        if (opt.Store) _steps.Add(new StepItem { Key = "store", Title = Loc.T("Updates.MicrosoftStore") });
        if (opt.Defender) _steps.Add(new StepItem { Key = "defender", Title = Loc.T("Updates.DefenderAntivirus") });
        if (_steps.Count == 0) { InstallButton.IsEnabled = true; ShowToast(Loc.T("Updates.SelectLeastOneOption")); return; }

        // Photo du bureau avant : les installateurs y remettent des icônes ou cassent les raccourcis rangés
        var snap = await Task.Run(() => ShortcutGuard.Take());
        opt.TidyPublicShortcuts = snap.StoredCount > 0;
        _logPath = Updates.StartInstall(opt, out _installProc);
        if (_logPath == null) { InstallButton.IsEnabled = true; ShowToast(Loc.T("Updates.InstallationCanceledAdministratorPermission")); return; }
        snap.LogPath = _logPath;
        _snapshot = snap;
        ShortcutGuard.Save(snap);
        _manual.Clear();
        _report.Clear();
        _appSteps.Clear();
        var names = _winget.Where(u => u.Id != null).GroupBy(u => u.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var pk in opt.Packages)
            _appSteps.Add(new AppStep
            {
                Key = pk.Id, Title = pk.Name ?? pk.Id,
                Version = names.TryGetValue(pk.Id, out var wu) ? wu.VersionText : null,
                Detail = names.TryGetValue(pk.Id, out var wu2) ? wu2.VersionText : ""
            });
        AppsProgressBox.Visibility = _appSteps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _driverSteps.Clear();
        foreach (var dr in opt.DriverUpdates.Where(_ => opt.Drivers))
        {
            var src = _drivers.FirstOrDefault(x => x.UpdateId == dr.Id);
            _driverSteps.Add(new AppStep { Key = dr.Id, Title = dr.Name, Version = src?.VersionText, Detail = src?.VersionText ?? "" });
        }
        DriversProgressBox.Visibility = _driverSteps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReportCard.Visibility = Visibility.Collapsed;
        InstallHeadline.Text = Loc.T("Updates.Preparing");
        UpdateInstallProgress();

        LogBox.Clear(); _logPos = 0; _partial.Clear();
        InstallPanel.Visibility = Visibility.Visible;
        RebootBanner.Visibility = Visibility.Collapsed;
        InstallProgress.Visibility = Visibility.Visible;
        InstallButton.IsEnabled = false;
        _installRunning = true;
        _tail = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _tail.Tick += (_, _) => TailLog();
        _tail.Start();
        InstallCard.BringIntoView();
        _spokenDone.Clear();
        _lastSpokenNow = InstallHeadline.Text;
        Accessibility.FollowText(InstallHeadline, Loc.F("Updates.Started", string.Join(", ", _steps.Select(s => s.Title))));
    }

    // ------------------------------------------------------------------ suivi parlé
    private readonly HashSet<StepItem> _spokenDone = new();
    private string _lastSpokenNow = "";

    /// <summary>
    /// Annonce, sans couper ce qui est en cours de lecture, chaque élément terminé (« Firefox : à jour ») et l'étape en
    /// cours (« Mise à jour de Chrome, application 2 sur 5 »). Rien à faire pour l'entendre : pas besoin de se déplacer.
    /// </summary>
    private void SpeakInstallProgress()
    {
        if (!_installRunning) return;
        var parts = new List<string>();
        foreach (var s in _steps.Where(s => s.Key is not ("apps" or "drivers")).Concat(_appSteps).Concat(_driverSteps))
        {
            bool final = s is AppStep a ? a.IsDone : s.Status is not ("" or "En attente" or "En cours");
            if (!final || !_spokenDone.Add(s)) continue;
            parts.Add($"{s.Title} : {s.StatusText.ToLowerInvariant()}");
        }
        var counter = InstallCounter.Text.Replace(" / ", " " + Loc.T("Common.Of") + " ");
        var now = InstallHeadline.Text + (counter.Length == 0 ? "" : ", " + (char.IsDigit(counter[0]) ? Loc.T("Updates.Step") + counter : counter));
        if (InstallHeadline.Text != _lastSpokenNow) { _lastSpokenNow = InstallHeadline.Text; parts.Add(now); }
        if (parts.Count > 0) Accessibility.Announce(InstallPanel, string.Join(". ", parts), interrupt: false);
    }

    private void TailLog()
    {
        try
        {
            if (File.Exists(_logPath))
            {
                using var fs = new FileStream(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > _logPos)
                {
                    fs.Seek(_logPos, SeekOrigin.Begin);
                    var buf = new byte[fs.Length - _logPos];
                    int read = fs.Read(buf, 0, buf.Length);
                    int lastNl = Array.LastIndexOf(buf, (byte)'\n', read - 1);
                    if (lastNl >= 0)
                    {
                        _logPos += lastNl + 1;
                        var text = Encoding.UTF8.GetString(buf, 0, lastNl + 1).Replace("﻿", "");
                        foreach (var line in text.Split('\n')) HandleLogLine(line.TrimEnd('\r'));
                    }
                }
            }
            bool exited = false;
            try { exited = _installProc != null && _installProc.HasExited; } catch { }
            if (exited && _tail != null && _tail.IsEnabled)
            {
                // Le script s'est arrêté sans écrire de fin : on lit une dernière fois puis on clôt
                _installProc = null;
                Dispatcher.InvokeAsync(() => { if (_tail?.IsEnabled == true) FinishInstall(false, interrupted: true); }, DispatcherPriority.Background);
            }
        }
        catch { }
    }

    private void HandleLogLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        if (line.StartsWith("##ETAPE|"))
        {
            var p = line.Split('|');
            var step = _steps.FirstOrDefault(s => s.Key == p.ElementAtOrDefault(1));
            if (step != null)
            {
                step.Status = p.ElementAtOrDefault(2) ?? "";
                step.Detail = p.ElementAtOrDefault(3) ?? "";
            }
            UpdateInstallProgress();
            return;
        }
        if (line.StartsWith("##PILOTE|"))
        {
            var p = line.Split('|');
            var drv = _driverSteps.FirstOrDefault(a => a.Key.Equals(p.ElementAtOrDefault(1) ?? "", StringComparison.OrdinalIgnoreCase));
            if (drv != null)
            {
                drv.Status = p.ElementAtOrDefault(2) ?? "";
                var d = p.ElementAtOrDefault(3);
                if (!string.IsNullOrEmpty(d)) drv.Detail = d;
            }
            UpdateInstallProgress();
            return;
        }
        if (line.StartsWith("##APP|"))
        {
            var p = line.Split('|');
            var app = _appSteps.FirstOrDefault(a => a.Key.Equals(p.ElementAtOrDefault(1) ?? "", StringComparison.OrdinalIgnoreCase));
            if (app != null)
            {
                app.Status = p.ElementAtOrDefault(2) ?? "";
                if (app.Status == "À jour")
                    Updates.RememberInstalled(_winget.FirstOrDefault(w => w.Id.Equals(app.Key, StringComparison.OrdinalIgnoreCase)));
                var d = p.ElementAtOrDefault(3);
                app.Detail = string.IsNullOrEmpty(d) ? (app.Status == "À jour" ? app.Version ?? "" : app.Detail) : d;
            }
            UpdateInstallProgress();
            return;
        }
        if (line.StartsWith("##FIN|"))
        {
            FinishInstall(line.EndsWith("1"));
            return;
        }
        if (line.StartsWith("##MANUEL|"))
        {
            var m = Updates.ManualAction.Parse(line);
            if (m != null) _manual.Add(m);
            return;
        }
        LogBox.AppendText(line + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    private async void FinishInstall(bool reboot, bool interrupted = false)
    {
        _tail?.Stop();
        InstallButton.IsEnabled = true;
        _installRunning = false;
        foreach (var s in _steps.Where(s => s.Status is "En attente" or "En cours"))
            s.Status = interrupted ? "ERREUR" : "IGNORÉ";
        foreach (var a in _appSteps.Concat(_driverSteps).Where(a => !a.IsDone))
        {
            a.Status = interrupted ? "Échec" : "Reporté";
            a.Detail = interrupted ? Loc.T("Updates.Interrupted") : Loc.T("Updates.NotProcessed");
        }
        UpdateInstallProgress();
        RebootBanner.Visibility = reboot ? Visibility.Visible : Visibility.Collapsed;
        InstallHeadline.Text = Loc.T("Updates.PuttingDesktopBackOrder");

        // Bureau et raccourcis rangés : retour à l'état d'avant la mise à jour
        var snap = _snapshot; _snapshot = null;
        string desktopText = null;
        if (snap != null)
        {
            try { desktopText = await AfterUpdateShortcutsAsync(snap, reload: true); }
            catch (Exception ex) { desktopText = Loc.F("Updates.DesktopRestoreFailed", ex.Message); Log.Error("Remise en ordre du bureau", ex); }
        }
        ShowReport(reboot, interrupted, desktopText);
        // Pilotes installés : retirés de la liste
        foreach (var st in _driverSteps.Where(a => a.Status == "À jour"))
            foreach (var d in _drivers.Where(d => d.UpdateId == st.Key).ToList()) _drivers.Remove(d);
        SumDrivers.Text = _drivers.Count(d => d.CanSelect).ToString();
        DriversEmpty.Visibility = _drivers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateBadge();
        // Rafraîchit la liste des applications à jour
        if (_wingetScanned)
        {
            try
            {
                var fresh = await Updates.ScanWingetAsync();
                _winget.Clear(); foreach (var u in fresh) _winget.Add(u);
                ShowWingetSummary();
                WingetEmpty.Text = Loc.T("Updates.AllAppsUpDate");
                WingetEmpty.Visibility = _winget.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdateBadge();
            }
            catch { }
        }
    }

    /// <summary>Retire les icônes remises sur le bureau par les installateurs et remplace les raccourcis cassés.</summary>
    /// <returns>Phrase pour le rapport, ou null si rien n'a changé.</returns>
    private async Task<string> AfterUpdateShortcutsAsync(ShortcutSnapshot snap, bool reload)
    {
        var r = await Task.Run(() => ShortcutGuard.Reconcile(snap));
        // Doublons plus anciens encore présents sur le bureau
        var d = await Task.Run(() => ShortcutGuard.CleanDuplicates());
        if (r.ToStyle.Count + d.ToStyle.Count > 0) await IconStyler.ApplyAsync(r.ToStyle.Concat(d.ToStyle).ToList());
        var orphans = await Task.Run(() => ShortcutGuard.RemoveOrphans());
        int replaced = r.Replaced + r.Repaired + d.Replaced + d.Repaired, removed = r.Removed + d.Removed, stored = r.Stored;
        if (replaced + removed + stored + orphans.Count == 0) return null;
        var parts = new List<string>();
        if (orphans.Count > 0) parts.Add(Loc.F("Updates.OrphansRemoved", string.Join(", ", orphans)));
        if (removed > 0) parts.Add(Loc.F("Updates.IconPutBackDesktop", removed));
        if (replaced > 0) parts.Add(Loc.F("Updates.PutAwayShortcutUpdated", replaced));
        if (stored > 0) parts.Add(Loc.F("Updates.NewIconPutAway", stored));
        var text = Loc.T("Updates.DesktopRestoredBefore") + string.Join(", ", parts) + ".";
        LogBox.AppendText(text + Environment.NewLine);
        if (reload) await AfterTidyAsync();
        return text;
    }

    /// <summary>Avancement global : barre, compteur et phrase « ce qui se passe maintenant ».</summary>
    private void UpdateInstallProgress()
    {
        var others = _steps.Where(s => s.Key is not ("apps" or "drivers")).ToList();
        int total = others.Count + Math.Max(_appSteps.Count, _steps.Any(s => s.Key == "apps") ? 1 : 0)
                    + Math.Max(_driverSteps.Count, _steps.Any(s => s.Key == "drivers") ? 1 : 0);
        bool appsStepDone = _steps.FirstOrDefault(s => s.Key == "apps")?.Status is { } st && st is not ("En attente" or "En cours");
        bool driversStepDone = _steps.FirstOrDefault(s => s.Key == "drivers")?.Status is { } st2 && st2 is not ("En attente" or "En cours");
        int done = others.Count(s => s.Status is not ("En attente" or "En cours"))
                   + (_appSteps.Count > 0 ? _appSteps.Count(a => a.IsDone) : appsStepDone ? 1 : 0)
                   + (_driverSteps.Count > 0 ? _driverSteps.Count(a => a.IsDone) : driversStepDone ? 1 : 0);
        InstallProgress.Maximum = Math.Max(1, total);
        InstallProgress.Value = done;

        var app = _appSteps.FirstOrDefault(a => a.Status == "En cours");
        var drvNow = _driverSteps.FirstOrDefault(a => a.Status == "En cours");
        var step = _steps.FirstOrDefault(s => s.Status == "En cours");
        if (app != null)
        {
            int i = _appSteps.IndexOf(app) + 1;
            InstallHeadline.Text = Loc.F("Updates.Updating", app.Title);
            InstallCounter.Text = Loc.F("Updates.App", i, _appSteps.Count);
        }
        else if (drvNow != null)
        {
            int i = _driverSteps.IndexOf(drvNow) + 1;
            InstallHeadline.Text = Loc.F("Updates.DriverNow", drvNow.Title, drvNow.Detail);
            InstallCounter.Text = Loc.F("Updates.Driver", i, _driverSteps.Count);
        }
        else if (step != null)
        {
            InstallHeadline.Text = step.Key switch
            {
                "restore" => Loc.T("Updates.CreatingRestorePoint"),
                "wu" => Loc.T("Updates.WindowsUpdateSearchingInstalling"),
                "store" => Loc.T("Updates.MicrosoftStore2"),
                "defender" => Loc.T("Updates.UpdatingAntivirus"),
                _ => step.Title + "…"
            };
            InstallCounter.Text = $"{done} / {total}";
        }
        else if (_installRunning) InstallCounter.Text = $"{done} / {total}";
        SpeakInstallProgress();
    }

    /// <summary>Rapport de fin : résultat global, compteurs, ce qui reste à faire, bureau.</summary>
    private void ShowReport(bool reboot, bool interrupted, string desktopText)
    {
        int ok = _appSteps.Count(a => a.Status == "À jour"), todo = _appSteps.Count(a => a.Status == "À faire"),
            later = _appSteps.Count(a => a.Status == "Reporté"), failed = _appSteps.Count(a => a.Status == "Échec");
        int dOk = _driverSteps.Count(a => a.Status == "À jour"), dFailed = _driverSteps.Count(a => a.Status == "Échec"),
            dLater = _driverSteps.Count(a => a.Status == "Reporté");
        failed += dFailed;
        int stepErrors = _steps.Count(s => s.Key is not ("apps" or "drivers") && s.Status is "ERREUR" or "PARTIEL");

        _report.Clear();
        foreach (var m in _manual.GroupBy(m => m.Id).Select(g => g.Last()))
            _report.Add(new ReportAction
            {
                Id = m.Id, Name = m.Name, Message = m.Message,
                Installer = m.Installer != null && File.Exists(m.Installer) ? m.Installer : null
            });
        foreach (var a in _driverSteps.Where(a => a.Status == "Échec"))
            _report.Add(new ReportAction { Id = null, Name = a.Title, Message = Loc.F("Updates.DriverCouldnTInstalled", a.Detail) });
        foreach (var a in _appSteps.Where(a => a.Status == "Échec" && !_report.Any(r => r.Id == a.Key)))
            _report.Add(new ReportAction { Id = a.Key, Name = a.Title, Message = Loc.F("Updates.UpdateFailedWillRetried", a.Detail) });

        bool clean = !interrupted && todo + failed + stepErrors == 0;
        ReportGlyph.Text = clean ? "\uE73E" : interrupted || failed + stepErrors > 0 ? "\uE783" : "\uE7BA";
        ReportGlyph.Foreground = clean ? Brushes.MediumSeaGreen : interrupted || failed + stepErrors > 0 ? Brushes.IndianRed : Brushes.Goldenrod;
        ReportTitle.Text = interrupted ? Loc.T("Updates.UpdateInterrupted")
            : clean ? Loc.T("Updates.EverythingUpDate2")
            : _report.Count == 1 ? Loc.T("Updates.UpdatesFinished1Action")
            : Loc.F("Updates.UpdatesFinishedActionsRequired", _report.Count);
        var when = DateTime.Now.ToString("HH:mm");
        ReportSummary.Text = interrupted
            ? Loc.T("Updates.UpdateStoppedBeforeEnd")
            : (clean ? Loc.F("Updates.FinishedNoActionRequired", when) : Loc.F("Updates.FinishedOtherOperationsWent", when))
              + (reboot ? Loc.T("Updates.RestartNeededFinish") : "");

        ReportCounts.Children.Clear();
        void Chip(string text, Brush color)
        {
            var b = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 6),
                                 Background = (Brush)FindResource("Surface"), BorderBrush = color, BorderThickness = new Thickness(1) };
            b.Child = new TextBlock { Text = text, Foreground = color, FontSize = 12.5, FontWeight = FontWeights.SemiBold };
            ReportCounts.Children.Add(b);
        }
        if (_appSteps.Count > 0)
        {
            Chip(Loc.F("Updates.AppUpDate", ok), Brushes.MediumSeaGreen);
            if (todo > 0) Chip(Loc.Plural("Updates.ActionsNeeded", todo), Brushes.Goldenrod);
            if (later > 0) Chip(Loc.F("Updates.Postponed", later), Brushes.Gray);
            if (failed - dFailed > 0) Chip(Loc.F("Updates.AppFailed", failed - dFailed), Brushes.IndianRed);
        }
        if (_driverSteps.Count > 0)
        {
            Chip(Loc.F("Updates.DriverInstalled", dOk), Brushes.MediumSeaGreen);
            if (dLater > 0) Chip(Loc.F("Updates.DriverPostponed", dLater), Brushes.Gray);
            if (dFailed > 0) Chip(Loc.F("Updates.DriverFailed", dFailed), Brushes.IndianRed);
        }
        foreach (var s in _steps.Where(s => s.Key is not ("apps" or "drivers")))
            Chip($"{s.Title} : {(s.Status == "OK" ? (string.IsNullOrEmpty(s.Detail) ? "OK" : s.Detail) : s.StatusText.ToLowerInvariant())}", s.StatusBrush);

        ReportActionsBox.Visibility = _report.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReportDesktop.Text = desktopText ?? "";
        ReportDesktop.Visibility = desktopText == null ? Visibility.Collapsed : Visibility.Visible;
        ShowRecommend(clean);
        ReportCard.Visibility = Visibility.Visible;
        InstallHeadline.Text = interrupted ? Loc.T("Updates.UpdateInterrupted") : Loc.T("Updates.UpdatesFinished");
        InstallCounter.Text = "";
        InstallProgress.Value = InstallProgress.Maximum;
        InstallCard.BringIntoView();
        // Le bilan est lu en entier ; si l'on suivait l'avancement, le focus passe sur le bilan
        var counts = string.Join(", ", ReportCounts.Children.OfType<Border>().Select(b => (b.Child as TextBlock)?.Text).Where(t => !string.IsNullOrEmpty(t)));
        var spoken = $"{ReportTitle.Text}. {ReportSummary.Text} {counts}." + (_report.Count > 0 ? Loc.T("Updates.RequiredActionsDetailedBelow") : "");
        spoken = spoken.Replace("(s)", "");
        if (InstallHeadline.IsKeyboardFocused) Accessibility.FollowText(ReportTitle, spoken);
        else Accessibility.Announce(ReportCard, spoken, interrupt: false);
        ShowToast(ReportTitle.Text);
    }

    /// <summary>Invitation à noter ou recommander Centre PC : une seule fois, après la première mise à jour réussie.</summary>
    private void ShowRecommend(bool clean)
    {
        if (!Recommend.ShouldOffer(clean, Settings.Current.RecommendShown))
        {
            RecommendBox.Visibility = Visibility.Collapsed;
            return;
        }
        Settings.Current.RecommendShown = true;
        Settings.Save();
        bool store = Native.IsPackaged;
        RecommendRate.Visibility = store ? Visibility.Visible : Visibility.Collapsed;
        RecommendText.Text = store
            ? Loc.T("Updates.RatingMicrosoftStoreHelps")
            : Loc.T("Updates.IfReHappyTell");
        RecommendBox.Visibility = Visibility.Visible;
    }

    private async void RecommendRate_Click(object sender, RoutedEventArgs e)
    {
        RecommendBox.Visibility = Visibility.Collapsed;
        if (!await Recommend.RequestStoreRatingAsync(new System.Windows.Interop.WindowInteropHelper(this).Handle))
            Updates.Open("ms-windows-store://review/?ProductId=" + Recommend.StoreId);
    }

    private void RecommendShare_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(Recommend.ShareText()); ShowToast(Loc.T("Updates.MessageCopiedPasteInto")); }
        catch { ShowToast(Loc.T("Updates.CouldnTCopy")); }
    }

    private void RecommendFeedback_Click(object sender, RoutedEventArgs e)
    {
        Updates.Open(Recommend.FeedbackUrl);
        ShowToast(Loc.T("Updates.ThankEveryReviewHelps"));
    }

    private void RecommendClose_Click(object sender, RoutedEventArgs e)
    {
        RecommendBox.Visibility = Visibility.Collapsed;
        InstallButton.Focus();
    }

    private void ReportLaunch_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string path && File.Exists(path)) Updates.Open(path);
        else ShowToast(Loc.T("Updates.InstallerNoLongerAvailable"));
    }

    private void ReportExclude_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string id || string.IsNullOrEmpty(id)) return;
        if (!Settings.Current.WingetExclusions.Contains(id, StringComparer.OrdinalIgnoreCase)) Settings.Current.WingetExclusions.Add(id);
        Settings.Save();
        var item = _report.FirstOrDefault(r => r.Id == id);
        if (item != null) _report.Remove(item);
        ReportActionsBox.Visibility = _report.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var u in _winget.Where(u => u.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList()) _winget.Remove(u);
        ShowToast(Loc.F("Updates.NoLongerOffered", item?.Name ?? id));
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(Log.FilePath)) DocumentLibrary.ShowInExplorer(Log.FilePath);
        else ShowToast(Loc.T("Updates.NoErrorsRecordedYet"));
    }

    private void Reboot_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Loc.T("Updates.RestartPcNowRemember"), "Centre PC",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo(Native.SystemTool("shutdown.exe"), "/r /t 5") { CreateNoWindow = true, UseShellExecute = false });
    }
}
