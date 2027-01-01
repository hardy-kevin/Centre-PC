using System.Windows;
using System.Windows.Controls;
using CentrePC.Core;

namespace CentrePC;

/// <summary>Gestionnaire d'applications : applications obsolètes et désinstallation.</summary>
public partial class MainWindow
{
    private List<ManagedAppRow> _managerRows = new();
    private List<ArpEntry> _installed;
    private bool _managerObsolete;
    /// <summary>Vue « Par taille » : toutes les applications, les plus volumineuses d'abord.</summary>
    private bool _managerBySize;
    private CancellationTokenSource _managerMeasure;
    /// <summary>Terminée quand la mesure de la dernière ouverture est finie ou abandonnée (vérification des calculs).</summary>
    private TaskCompletionSource<bool> _managerMeasured = new();

    /// <summary>Applications obsolètes présentes (suites comprises), hors celles que l'utilisateur a choisi de garder.</summary>
    private List<AppItem> ObsoleteToReport() => _apps
        .Where(a => a.IsObsolete && !Settings.Current.ObsoleteKept.Contains(a.Name, StringComparer.OrdinalIgnoreCase))
        .ToList();

    private void UpdateObsoleteBanner()
    {
        var list = ObsoleteToReport();
        bool searching = SearchBox.Text.Trim().Length > 0;
        if (list.Count == 0 || searching || _chip != null) { ObsoleteBanner.Visibility = Visibility.Collapsed; return; }
        ObsoleteBanner.Visibility = Visibility.Visible;
        ObsoleteBannerTitle.Text = list.Count == 1 ? Loc.F("Manager.Outdated3", list[0].Name) : Loc.F("Manager.OutdatedApps", list.Count);
        ObsoleteBannerText.Text = list.Count == 1
            ? list[0].Obsolete.Reason + Loc.T("Manager.Uninstall")
            : Loc.T("Manager.TheyNoLongerUpdated") + string.Join(", ", list.Take(4).Select(a => a.Name)) + (list.Count > 4 ? "…" : "") + ".";
    }

    private void ObsoleteLater_Click(object sender, RoutedEventArgs e)
    {
        foreach (var a in ObsoleteToReport()) Settings.Current.ObsoleteKept.Add(a.Name);
        Settings.Save();
        UpdateObsoleteBanner();
        ShowToast(Loc.T("Manager.TheseAppsWillNo"));
    }

    // « Gérer les applications » : toutes les applications ; le bandeau « Voir » : seulement les applications obsolètes
    private void OpenManager_Click(object sender, RoutedEventArgs e) => OpenManager(null, obsolete: false);
    private void OpenObsolete_Click(object sender, RoutedEventArgs e) => OpenManager(null, obsolete: true);

    private async void OpenManager(string search, bool obsolete, bool bySize = false)
    {
        _managerMeasure?.Cancel();
        var cts = _managerMeasure = new CancellationTokenSource();
        var measured = _managerMeasured = new TaskCompletionSource<bool>();
        // Une ligne par application ou par suite (une suite se désinstalle en une fois)
        _managerRows = NewManagerRows();
        int nObs = _managerRows.Count(r => r.App.IsObsolete);
        ManagerObsoleteText.Text = Loc.F("Manager.Outdated4", nObs);
        ManagerAllText.Text = Loc.F("Manager.AllCount", _managerRows.Count);
        _managerObsolete = obsolete && nObs > 0;
        _managerBySize = bySize && !_managerObsolete;
        (_managerObsolete ? ManagerObsoleteChip : _managerBySize ? ManagerSizeChip : ManagerAllChip).IsChecked = true;
        ManagerSearch.Text = search ?? "";
        ManagerFooter.Text = "";
        FilterManager();
        ManagerOverlay.Visibility = Visibility.Visible;
        if (search != null) ManagerSearch.Focus();

        // Programmes installés (lecture du Registre, en arrière-plan)
        try
        {
            _installed = await Task.Run(() => AppUninstaller.ReadInstalled());
            var rows = _managerRows;
            var installed = _installed;
            var plans = await Task.Run(() => rows.Select(r => PlanFor(r, installed)).ToList());
            for (int i = 0; i < rows.Count; i++) rows[i].Plan = plans[i];
            _managerStartupEntries = await Task.Run(StartupPrograms.List);
            foreach (var r in rows) r.StartupText = StartupLabel(StartupApp(r), _managerStartupEntries);
            int ok = plans.Count(p => p.CanUninstall);
            ManagerFooter.Text = Loc.F("Manager.AppUninstalledHereTools", ok);
            await MeasureManagerRows(rows, cts.Token);
        }
        catch (OperationCanceledException) { measured.TrySetResult(false); }
        catch (Exception ex)
        {
            Log.Error("Gestionnaire d'applications", ex);
            ManagerFooter.Text = Loc.T("Manager.ListInstalledProgramsUnavailable");
        }
        measured.TrySetResult(true);
    }

    /// <summary>
    /// Place occupée et dernière utilisation de chaque ligne, en arrière-plan, ligne par ligne (la liste reste utilisable).
    /// Lecture seule ; rien n'est gardé ni envoyé.
    /// </summary>
    private async Task MeasureManagerRows(List<ManagedAppRow> rows, CancellationToken ct)
    {
        ManagerSizeText.Text = Loc.T("Manager.BySizeMeasuring");
        try { await MeasureRowsAsync(rows, null, ct); }
        finally { ManagerSizeText.Text = Loc.T("Manager.BySize"); }
        // Total sans compter deux fois un dossier partagé par plusieurs lignes
        long total = rows.Where(r => r.Footprint != null)
            .GroupBy(r => r.Footprint.Folder ?? r.Name, StringComparer.OrdinalIgnoreCase).Sum(g => g.First().Footprint.Bytes);
        int measured = rows.Count(r => r.Footprint != null);
        if (measured > 0) ManagerFooter.Text = Loc.F("Manager.SizeTotal", AppFootprint.Format(total), measured) + " " + ManagerFooter.Text;
        if (_managerBySize) FilterManager();
    }

    /// <summary>Plan de désinstallation d'une ligne (suite : le premier membre qui a un programme de désinstallation).</summary>
    private static UninstallPlan PlanFor(ManagedAppRow r, List<ArpEntry> installed)
    {
        UninstallPlan first = null;
        foreach (var m in r.Items)
        {
            var p = AppUninstaller.Plan(m, installed);
            first ??= p;
            if (p.CanUninstall) return p;
        }
        return first ?? new UninstallPlan { Reason = Loc.T("Manager.UninstallerNotFound") };
    }

    /// <summary>Lignes du gestionnaire (une par application ou par suite), sans plan ni mesure.</summary>
    private List<ManagedAppRow> NewManagerRows() => AppSuites.Group(_apps)
        .OrderBy(a => a.IsObsolete ? 0 : 1).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
        .Select(a => new ManagedAppRow { App = a, Items = a.IsSuite ? a.Members : new List<AppItem> { a } })
        .ToList();

    /// <summary>
    /// Dernière utilisation puis place occupée de chaque ligne, une par une ; <paramref name="done"/> reçoit le nombre de
    /// lignes mesurées. Les applications installées dans le dossier d'une autre sont comptées une seule fois.
    /// </summary>
    private static async Task MeasureRowsAsync(List<ManagedAppRow> rows, Action<int> done, CancellationToken ct)
    {
        var usage = await Task.Run(() => UsageHistory.Read(), ct);
        foreach (var r in rows) r.LastUse = UsageHistory.LastUse(r.Items, usage);
        int n = 0;
        foreach (var r in rows)
        {
            ct.ThrowIfCancellationRequested();
            var plan = r.Plan;
            try { r.Footprint = await Task.Run(() => AppFootprint.Measure(r.Items, plan, ct), ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log.Info("Taille de « " + r.Name + " » indisponible : " + ex.Message); }
            done?.Invoke(++n);
        }
        // Jeux installés dans la bibliothèque d'un lanceur (Steam…) : comptés une seule fois, à part
        var adjusted = AppFootprint.ExcludeNested(rows.Select(r => r.Footprint).ToList());
        for (int i = 0; i < rows.Count; i++) rows[i].Footprint = adjusted[i];
    }

    private void FilterManager()
    {
        if (ManagerList == null) return;
        ManagerTitle.Text = _managerObsolete ? Loc.T("Manager.OutdatedApps2") : Loc.T("Manager.ManageApps");
        var q = ManagerSearch.Text.Trim();
        var rows = _managerRows.Where(r => !_managerObsolete || r.App.IsObsolete);
        if (q.Length > 0)
            rows = rows.Where(r => q.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .All(w => r.Items.Any(m => Cmp.IndexOf(m.Name, w, CmpOpts) >= 0) || Cmp.IndexOf(r.Name, w, CmpOpts) >= 0));
        if (_managerBySize) rows = rows.OrderByDescending(r => r.SizeBytes).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase);
        var list = rows.ToList();
        ManagerList.ItemsSource = list;
        ManagerEmpty.Text = _managerObsolete ? Loc.T("Manager.NoOutdatedAppsPc") : Loc.T("Manager.NoAppMatchesSearch");
        ManagerEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ManagerFilter_Changed(object sender, RoutedEventArgs e)
    {
        _managerObsolete = sender == ManagerObsoleteChip;
        _managerBySize = sender == ManagerSizeChip;
        FilterManager();
    }

    private void ManagerSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        // Une recherche porte sur toutes les applications
        if (ManagerSearch.Text.Trim().Length > 0 && _managerObsolete) ManagerAllChip.IsChecked = true;  // « Par taille » garde son ordre
        FilterManager();
    }

    private void CloseManager_Click(object sender, RoutedEventArgs e)
    {
        _managerMeasure?.Cancel();
        ManagerOverlay.Visibility = Visibility.Collapsed;
    }

    private void ManagerWindowsSettings_Click(object sender, RoutedEventArgs e) => AppUninstaller.OpenWindowsSettings();

    private List<StartupEntry> _managerStartupEntries;

    /// <summary>Application réglée pour une ligne (suite : sa première application).</summary>
    private static AppItem StartupApp(ManagedAppRow r) => r.App.IsSuite && r.Items.Count > 0 ? r.Items[0] : r.App;

    /// <summary>Bouton « Au démarrage : … » d'une ligne : menu des choix d'ouverture avec Windows.</summary>
    private void ManagerStartup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement b || b.Tag is not ManagedAppRow row) return;
        var app = StartupApp(row);
        var menu = AppStartupMenu(app, _managerStartupEntries, () =>
        {
            // Entrées de Windows relues (une a pu être désactivée), puis libellé à jour
            try { _managerStartupEntries = StartupPrograms.List(); } catch { }
            row.StartupText = StartupLabel(app, _managerStartupEntries);
        });
        menu.PlacementTarget = b;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private async void ManagerUninstall_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ManagedAppRow row) await UninstallRowAsync(row);
    }

    /// <summary>Désinstallation d'une ligne, après confirmation ; true si elle a abouti.</summary>
    /// <summary>
    /// Avertissement quand le programme désinstallé garde une bibliothèque de jeux dans son dossier : les jeux restent sur le
    /// compte, mais leurs fichiers sont effacés avec le lanceur. Null si ce n'est pas un lanceur de jeux.
    /// </summary>
    private static async Task<string> LauncherWarningAsync(ManagedAppRow row, UninstallPlan plan)
    {
        var lib = row.Footprint?.Library;
        long bytes = row.Footprint?.LibraryBytes ?? 0;
        if (lib == null)
        {
            var dir = row.Footprint?.Folder ?? AppUninstaller.InstallDir(plan.Entry);
            lib = AppFootprint.GameLibrary(dir);
            if (lib == null) return null;
            try { bytes = await Task.Run(() => AppFootprint.FolderSize(lib)); } catch { bytes = 0; }
        }
        var size = bytes > 0 ? AppFootprint.Format(bytes) : Loc.T("Manager.LauncherWarning.UnknownSize");
        var folder = System.IO.Path.GetDirectoryName(lib.TrimEnd('\\'));
        return System.IO.Path.GetFileName(lib.TrimEnd('\\')).Equals("steamapps", StringComparison.OrdinalIgnoreCase)
            ? Loc.F("Manager.LauncherWarning.Steam", size, folder)
            : Loc.F("Manager.LauncherWarning.Other", size, folder, System.IO.Path.GetFileName(lib.TrimEnd('\\')));
    }

    private async Task<bool> UninstallRowAsync(ManagedAppRow row)
    {
        if (!row.CanAct) return false;
        var plan = row.Plan;
        var what = row.App.IsSuite ? Loc.F("Manager.SuiteApps", row.Name, row.Items.Count) : $"« {row.Name} »";
        var how = plan.Kind switch
        {
            UninstallKind.Store => Loc.T("Manager.AppWillRemovedWindows"),
            UninstallKind.WindowsFeature => Loc.T("Manager.OptionalWindowsFeatureWindows")
                                           + Loc.T("Manager.ReinstalledSettingsSystemOptional"),
            UninstallKind.Steam => Loc.T("Manager.SteamWillAskConfirm"),
            _ => Loc.T("Manager.PublisherUninstallerWillOpen")
        };
        var name = plan.Kind == UninstallKind.Program && plan.Entry.DisplayName != row.Name ? Loc.F("Manager.ProgramConcerned", plan.Entry.DisplayName) : "";
        // Lanceur de jeux (Steam…) : son désinstalleur efface aussi la bibliothèque de jeux rangée dans son dossier
        var warning = plan.Kind == UninstallKind.Program ? await LauncherWarningAsync(row, plan) : null;
        if (MessageBox.Show(Loc.F("Manager.Uninstall2", what, name, how) + (warning ?? ""), Loc.T("App.Name"), MessageBoxButton.OKCancel,
                warning != null ? MessageBoxImage.Warning : MessageBoxImage.Question,
                warning != null ? MessageBoxResult.Cancel : MessageBoxResult.OK) != MessageBoxResult.OK)
            return false;

        row.Busy = true;
        row.Status = plan.Kind switch
        {
            UninstallKind.Store => Loc.T("Manager.Uninstalling"),
            UninstallKind.WindowsFeature => Loc.T("Manager.WindowsRemovingFeatureTake"),
            _ => Loc.T("Manager.FollowUninstallerStepsCentre")
        };
        var error = await AppUninstaller.RunAsync(plan);
        row.Busy = false;
        if (error != null)
        {
            row.Status = error;
            return false;
        }
        row.Done = true;
        row.Status = Loc.T("Manager.Uninstalled");
        ShowToast(Loc.F("Manager.WasUninstalled", row.Name));
        foreach (var m in row.Items)
        {
            Settings.Current.Favorites.RemoveAll(n => n.Equals(m.Name, StringComparison.OrdinalIgnoreCase));
            Settings.Current.ObsoleteKept.RemoveAll(n => n.Equals(m.Name, StringComparison.OrdinalIgnoreCase));
        }
        Settings.Save();
        // Raccourcis rangés devenus inutiles : mis de côté, puis liste à jour
        AppUninstaller.ForgetInstalled();
        await Task.Run(() => ShortcutGuard.RemoveOrphans());
        await ReloadAsync();
        return true;
    }
}
