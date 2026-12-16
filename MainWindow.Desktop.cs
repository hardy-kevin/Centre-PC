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

/// <summary>Page Bureau : rangement des raccourcis, remise sur le bureau, apparence des icônes.</summary>
public partial class MainWindow
{
    // =====================================================================================
    //  Page Bureau
    // =====================================================================================
    // ---------- Historique
    private int _historyMax = 8;

    private void RefreshHistory()
    {
        var items = History.Recent(_historyMax);
        HistoryList.ItemsSource = items;
        HistoryBox.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryMoreButton.Visibility = items.Count >= _historyMax && _historyMax < 200 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HistoryMore_Click(object sender, RoutedEventArgs e)
    {
        _historyMax = 200;
        RefreshHistory();
    }

    private async void HistoryUndo_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not HistoryEntry h) return;
        var err = await Task.Run(() => History.Undo(h));
        if (err != null) { ShowToast($"{h.Name} : {err}"); RefreshHistory(); return; }
        ShowToast(Loc.F("Desktop.RestoredPreviousLocation", h.Name));
        await AfterTidyAsync();
        RefreshDocuments();
    }

    private async void Tidy_Click(object sender, RoutedEventArgs e)
    {
        // Icônes déjà rangées remises sur le bureau par un installateur : pas de second exemplaire « (2) »
        // Raccourcis communs à tous les comptes (bureau Public) : ramenés sur le bureau de l'utilisateur si celui-ci accepte
        await OfferPublicTidyAsync();
        var dup = await Task.Run(() => ShortcutGuard.CleanDuplicates());
        if (dup.Total > 0) { await ReloadAsync(); }
        // Raccourcis → rangement de Centre PC. Fichiers et dossiers → Documents, Images… (assistant ci-dessous)
        // Raccourcis communs à tous les comptes (bureau Public) : réservés aux administrateurs, ils restent sur le bureau
        var items = _desk.Where(d => d.Location == ItemLocation.Desktop && !d.Keep && d.IsShortcut).ToList();
        int shared = _desk.Count(d => d.Location == ItemLocation.PublicDesktop && !d.Keep && d.IsShortcut);   // restés après la proposition
        var stored = _desk.Where(d => d.Location == ItemLocation.Stored).ToList();
        int n = dup.Total + await Task.Run(() => DesktopManager.Store(items) + DesktopManager.Refile(stored));
        await AfterTidyAsync();
        var files = Settings.Current.TidyFiles ? DocumentLibrary.Pending() : new List<DocItem>();
        if (files.Count > 0)
        {
            ShowToast((n > 0 ? Loc.F("Desktop.IconPutAway", n) : "") + Loc.F("Desktop.NowOrganizeFileInto", files.Count));
            OpenDocSorter(files);
        }
        else ShowToast((n == 0 ? Loc.T("Desktop.DesktopAlreadyTidy") : Loc.F("Desktop.ItemPutAway", n)) + SharedNote(shared));
    }

    /// <summary>Raccourcis communs à tous les comptes du PC laissés sur le bureau (proposition refusée ou désactivée).</summary>
    private static string SharedNote(int shared) => shared == 0 ? ""
        : (shared == 1 ? Loc.T("Desktop.1ShortcutSharedAll")
                       : Loc.F("Desktop.ShortcutsSharedAllAccounts", shared))
          + Loc.T("Desktop.PutThemAwayToo");

    /// <summary>
    /// Propose de ramener les raccourcis du bureau Public sur le bureau de l'utilisateur (une autorisation de Windows),
    /// pour qu'ils soient rangés et colorés comme les autres. « Non » : la question n'est plus posée (réglable dans les options).
    /// </summary>
    private async Task OfferPublicTidyAsync()
    {
        if (!Settings.Current.TidyPublicAsk) return;
        var shared = _desk.Where(d => d.Location == ItemLocation.PublicDesktop && !d.Keep && d.IsShortcut).ToList();
        if (shared.Count == 0) return;
        var names = string.Join("\n", shared.Take(6).Select(d => "• " + d.Name)) + (shared.Count > 6 ? Loc.F("Desktop.More", shared.Count - 6) : "");
        var answer = MessageBox.Show(
            (shared.Count == 1 ? Loc.T("Desktop.ShortcutSharedAllAccounts") : Loc.F("Desktop.TheseShortcutsSharedAll", shared.Count)) +
            Loc.F("Desktop.PutThemDesktopSo", names) +
            Loc.T("Desktop.WindowsWillAskPermission") +
            Loc.T("Desktop.NoTheyStayWhere"),
            Loc.T("App.Name"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            Settings.Current.TidyPublicAsk = false;
            Settings.Save();
            TidyPublicCheck.IsChecked = false;
            return;
        }
        int moved = await Task.Run(() => DesktopManager.MovePublicShortcutsToUser());
        if (moved < 0) { ShowToast(Loc.T("Desktop.PermissionDeniedSharedShortcuts")); return; }
        if (moved > 0) await ReloadAsync();
    }

    private void TidyPublic_Changed(object sender, RoutedEventArgs e)
    {
        Settings.Current.TidyPublicAsk = TidyPublicCheck.IsChecked == true;
        Settings.Save();
    }

    /// <summary>Après un rangement : supprime les dossiers de catégorie vides, stylise les nouveaux, recharge.</summary>
    private async Task AfterTidyAsync()
    {
        DesktopManager.RemoveEmptyThemeFolders();
        if (DesktopManager.FoldersMode && IconStyler.IsStyled && Settings.Current.StyleFolders)
        {
            var newFolders = DesktopManager.ThemeFolders()
                .Where(d => !IconStyler.Backups.Any(b => b.Path.Equals(d, StringComparison.OrdinalIgnoreCase)))
                .Select(d => new StyleTarget { Path = d, Name = System.IO.Path.GetFileName(d), IsFolder = true }).ToList();
            if (newFolders.Count > 0) await IconStyler.ApplyAsync(newFolders);
        }
        IconLoader.ClearCache();
        await ReloadAsync();
        UpdateStyleStatus();
    }

    private bool _modeInit;
    private async void TidyMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_modeInit) return;
        var mode = (string)((FrameworkElement)sender).Tag;
        if (mode == Settings.Current.TidyMode) return;
        Settings.Current.TidyMode = mode;
        Settings.Save();
        var stored = _desk.Where(d => d.Location == ItemLocation.Stored).ToList();
        if (stored.Count > 0 && MessageBox.Show(
                mode == DesktopManager.ModeFolders
                    ? Loc.F("Desktop.PutItemAlreadyPut", stored.Count)
                    : Loc.F("Desktop.BringItemCategoryFolders", stored.Count),
                Loc.T("App.Name"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            int n = await Task.Run(() => DesktopManager.Refile(stored));
            await AfterTidyAsync();
            ShowToast(Loc.F("Desktop.ItemMoved", n));
        }
        else RefreshAll();
    }

    private async Task StoreAsync(IEnumerable<AppItem> items)
    {
        var all = items.ToList();
        // Les fichiers ne vont plus dans le rangement caché : ils se rangent dans Documents, Images…
        var files = all.Where(i => !i.IsShortcut && i.FilePath != null)
            .Select(i => new DocItem { Path = i.FilePath, IsFolder = Directory.Exists(i.FilePath), Origin = i.Location == ItemLocation.Stored ? Loc.T("Desktop.FormerCentrePcStorage") : Loc.T("Desktop.Desktop2") })
            .ToList();
        if (files.Count > 0) { OpenDocSorter(files); if (files.Count == all.Count) return; }
        var list = all.Where(i => i.IsShortcut).ToList();
        int shared = list.Count(i => i.Location == ItemLocation.PublicDesktop);
        int n = await Task.Run(() => DesktopManager.Store(list));
        await AfterTidyAsync();
        ShowToast((n == 0 ? Loc.T("Desktop.NoItemCouldPut") : Loc.F("Desktop.ItemPutAwayCentre", n)) + SharedNote(shared));
    }

    private async void RestoreAll_Click(object sender, RoutedEventArgs e)
    {
        var items = _desk.Where(d => d.Location == ItemLocation.Stored).ToList();
        if (items.Count == 0) { ShowToast(Loc.T("Desktop.NoPutAwayItems")); return; }
        await RestoreAsync(items);
    }

    private async Task RestoreAsync(IEnumerable<AppItem> items)
    {
        var list = items.ToList();
        int n = await Task.Run(() => DesktopManager.Restore(list));
        await AfterTidyAsync();
        ShowToast(Loc.F("Desktop.ItemPutBackDesktop", n));
    }

    private async void Legacy_Click(object sender, RoutedEventArgs e)
    {
        int n = DesktopManager.RemoveEmptyThemeFolders();
        await ReloadAsync();
        ShowToast(Loc.F("Desktop.EmptyFolderDeleted", n));
    }

    private void OpenStore_Click(object sender, RoutedEventArgs e) => Updates.Open(Settings.StoreDir);

    private void TidyFiles_Changed(object sender, RoutedEventArgs e)
    {
        Settings.Current.TidyFiles = TidyFilesCheck.IsChecked == true;
        Settings.Save();
    }

    // ---------- Apparence des icônes ----------
    private List<StyleTarget> StyleTargets()
    {
        // Raccourcis communs à tous les comptes (bureau Public) exclus : les modifier demande les droits administrateur
        var list = _desk.Where(d => d.Location == ItemLocation.Desktop && d.IsShortcut && d.FilePath != null &&
                                    (d.FilePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || d.FilePath.EndsWith(".url", StringComparison.OrdinalIgnoreCase)))
            .Where(d => !IconStyler.IsOwnShortcut(d.FilePath))
            .Select(d => new StyleTarget { Path = d.FilePath, Name = d.Name, Theme = d.Theme })
            .OrderBy(t => Settings.Order(t.Theme)).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (Settings.Current.StyleFolders)
        {
            try
            {
                foreach (var dir in Directory.GetDirectories(AppScanner.UserDesktop))
                {
                    var di = new DirectoryInfo(dir);
                    if ((di.Attributes & FileAttributes.Hidden) != 0) continue;
                    list.Add(new StyleTarget { Path = dir, Name = di.Name, IsFolder = true });
                }
            }
            catch { }
        }
        return list;
    }

    private void UpdateStyleStatus()
    {
        int n = IconStyler.Backups.Count;
        StyleStatus.Text = n > 0 ? Loc.F("Desktop.StyleAppliedIconOriginal", n) : Loc.T("Desktop.OriginalWindowsIcons");
        RevertStyleButton.IsEnabled = n > 0;
        UpdateDeskOptions();
    }

    // ---------- Organisation du bureau (options repliées sous la carte principale)
    private void DeskOptionsToggle_Click(object sender, RoutedEventArgs e)
    {
        bool show = DeskOptionsPanel.Visibility != Visibility.Visible;
        DeskOptionsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DeskOptionsToggle.Content = show ? Loc.T("Desktop.Collapse") : Loc.T("Desktop.Customize");
    }

    /// <summary>
    /// Résumé d'une ligne et options adaptées au mode de rangement : l'apparence des icônes n'a d'intérêt que
    /// lorsque des icônes restent sur le bureau (dossiers de catégorie), ou pour revenir en arrière si elle a déjà été appliquée.
    /// </summary>
    private void UpdateDeskOptions()
    {
        if (DeskOptionsSummary == null) return;
        bool folders = DesktopManager.FoldersMode, styled = IconStyler.IsStyled;
        var parts = new List<string> { folders ? Loc.T("Desktop.PutAwayCategoryFolders") : Loc.T("Desktop.PutAwayCentrePc") };
        if (styled) parts.Add(Loc.T("Desktop.StyledIcons"));
        DeskOptionsSummary.Text = string.Join(" · ", parts);

        StyleSection.Visibility = folders || styled ? Visibility.Visible : Visibility.Collapsed;
        StyleIntro.Text = folders
            ? Loc.T("Desktop.EachIconTakesCategory")
            : Loc.T("Desktop.SinceDesktopPutAway");
        OpenStoreButton.Visibility = folders ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        var targets = StyleTargets();
        if (targets.Count == 0) { ShowToast(Loc.T("Desktop.NoIconsDesktopStyle")); return; }
        PreviewButton.IsEnabled = false;
        try
        {
            PreviewList.ItemsSource = await IconStyler.PreviewAsync(targets);
            PreviewPanel.Visibility = Visibility.Visible;
        }
        catch (Exception ex) { ShowToast(Loc.T("Desktop.PreviewFailed") + ex.Message); }
        finally { PreviewButton.IsEnabled = true; }
    }

    private async void ApplyStyle_Click(object sender, RoutedEventArgs e)
    {
        var targets = StyleTargets();
        if (targets.Count == 0) { ShowToast(Loc.T("Desktop.NoIconsDesktopStyle")); return; }
        ApplyStyleButton.IsEnabled = false;
        try
        {
            // Rend son icône d'origine au raccourci de Centre PC s'il avait été stylisé
            await IconStyler.RevertAsync(b => IconStyler.IsOwnShortcut(b.Path));
            int n = await IconStyler.ApplyAsync(targets);
            IconLoader.ClearCache();
            await ReloadAsync();
            UpdateStyleStatus();
            ShowToast(Loc.F("Desktop.NewStyleAppliedIcon", n));
        }
        catch (Exception ex) { ShowToast(Loc.T("Desktop.Error") + ex.Message); }
        finally { ApplyStyleButton.IsEnabled = true; }
    }

    private async void RevertStyle_Click(object sender, RoutedEventArgs e)
    {
        RevertStyleButton.IsEnabled = false;
        try
        {
            int n = await IconStyler.RevertAsync();
            IconLoader.ClearCache();
            await ReloadAsync();
            PreviewPanel.Visibility = Visibility.Collapsed;
            ShowToast(Loc.F("Desktop.IconRestoredOriginal", n));
        }
        catch (Exception ex) { ShowToast(Loc.T("Desktop.Error") + ex.Message); }
        finally { UpdateStyleStatus(); }
    }

    private void StyleFolders_Changed(object sender, RoutedEventArgs e)
    {
        Settings.Current.StyleFolders = StyleFoldersCheck.IsChecked == true;
        Settings.Save();
    }
}
