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

    private async void OpenManager(string search, bool obsolete)
    {
        // Une ligne par application ou par suite (une suite se désinstalle en une fois)
        _managerRows = AppSuites.Group(_apps)
            .OrderBy(a => a.IsObsolete ? 0 : 1).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(a => new ManagedAppRow { App = a, Items = a.IsSuite ? a.Members : new List<AppItem> { a } })
            .ToList();
        int nObs = _managerRows.Count(r => r.App.IsObsolete);
        ManagerObsoleteText.Text = Loc.F("Manager.Outdated4", nObs);
        ManagerAllText.Text = Loc.F("Manager.AllCount", _managerRows.Count);
        _managerObsolete = obsolete && nObs > 0;
        (_managerObsolete ? ManagerObsoleteChip : ManagerAllChip).IsChecked = true;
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
            var plans = await Task.Run(() => rows.Select(r =>
            {
                // Suite : le premier membre qui a un programme de désinstallation
                UninstallPlan first = null;
                foreach (var m in r.Items)
                {
                    var p = AppUninstaller.Plan(m, _installed);
                    first ??= p;
                    if (p.CanUninstall) return p;
                }
                return first ?? new UninstallPlan { Reason = Loc.T("Manager.UninstallerNotFound") };
            }).ToList());
            for (int i = 0; i < rows.Count; i++) rows[i].Plan = plans[i];
            int ok = plans.Count(p => p.CanUninstall);
            ManagerFooter.Text = Loc.F("Manager.AppUninstalledHereTools", ok);
        }
        catch (Exception ex)
        {
            Log.Error("Gestionnaire d'applications", ex);
            ManagerFooter.Text = Loc.T("Manager.ListInstalledProgramsUnavailable");
        }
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
        var list = rows.ToList();
        ManagerList.ItemsSource = list;
        ManagerEmpty.Text = _managerObsolete ? Loc.T("Manager.NoOutdatedAppsPc") : Loc.T("Manager.NoAppMatchesSearch");
        ManagerEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ManagerFilter_Changed(object sender, RoutedEventArgs e)
    {
        _managerObsolete = sender == ManagerObsoleteChip;
        FilterManager();
    }

    private void ManagerSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        // Une recherche porte sur toutes les applications
        if (ManagerSearch.Text.Trim().Length > 0 && _managerObsolete) ManagerAllChip.IsChecked = true;
        FilterManager();
    }

    private void CloseManager_Click(object sender, RoutedEventArgs e) => ManagerOverlay.Visibility = Visibility.Collapsed;

    private void ManagerWindowsSettings_Click(object sender, RoutedEventArgs e) => AppUninstaller.OpenWindowsSettings();

    private async void ManagerUninstall_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ManagedAppRow row || !row.CanAct) return;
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
        if (MessageBox.Show(Loc.F("Manager.Uninstall2", what, name, how), "Centre PC", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;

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
            return;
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
    }
}
