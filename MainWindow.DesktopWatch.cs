using System.IO;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Bureau rangé : une appli mise à jour hors de la page Mises à jour (mise à jour automatique de l'appli, Microsoft Store,
/// lanceur de jeux, installateur ouvert à la main, fin d'installation après le rapport) remet souvent son icône sur le bureau.
/// Tant que Centre PC tourne, l'icône est rangée de nouveau dès qu'elle apparaît. Seules les icônes d'applis déjà rangées
/// sont concernées : une nouvelle appli, ou une icône que l'utilisateur pose lui-même, reste sur le bureau.
/// Rien n'est supprimé : le doublon va dans « Raccourcis remplacés » et s'annule depuis l'historique.
/// </summary>
public partial class MainWindow
{
    private readonly List<FileSystemWatcher> _deskWatch = new();
    private DateTime _deskEvent;
    private bool _deskBusy;
    /// <summary>Icônes du bureau commun déjà proposées : la même icône n'est proposée qu'une fois par lancement.</summary>
    private readonly HashSet<string> _deskPublicAsked = new(StringComparer.OrdinalIgnoreCase);

    private void StartDesktopWatch()
    {
        if (_deskWatch.Count > 0) return;
        var dirs = new[] { AppScanner.UserDesktop, AppScanner.PublicDesktop }
            .Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in dirs)
        {
            try
            {
                var w = new FileSystemWatcher(dir) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName };
                w.Created += (_, e) => OnDesktopShortcut(e.FullPath);
                w.Renamed += (_, e) => OnDesktopShortcut(e.FullPath);
                w.EnableRaisingEvents = true;
                _deskWatch.Add(w);
            }
            catch (Exception ex) { Log.Info("Bureau : surveillance impossible (" + ex.Message + ")"); }
        }
    }

    private void StopDesktopWatch()
    {
        foreach (var w in _deskWatch) { try { w.Dispose(); } catch { } }
        _deskWatch.Clear();
    }

    /// <summary>
    /// Nouvelle icône sur le bureau. Un installateur en pose souvent plusieurs d'affilée : on attend qu'aucune nouvelle icône
    /// n'arrive pendant 3 secondes, puis on traite tout en une fois. Une icône arrivée pendant le traitement relance un passage.
    /// </summary>
    private void OnDesktopShortcut(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".lnk" or ".url")) return;
        Dispatcher.InvokeAsync(async () =>
        {
            _deskEvent = DateTime.Now;
            if (_deskBusy) return;
            _deskBusy = true;
            try
            {
                DateTime handled;
                do
                {
                    while (DateTime.Now - _deskEvent < TimeSpan.FromSeconds(3)) await Task.Delay(500);
                    handled = _deskEvent;
                    // Mise à jour lancée par Centre PC en cours : le bureau est remis en état à la fin (photo prise avant)
                    if (_snapshot != null) return;
                    await TidyUpdatedIconsAsync();
                }
                while (_deskEvent > handled);
            }
            catch (Exception ex) { Log.Error("Bureau : icônes remises par une mise à jour", ex); }
            finally { _deskBusy = false; }
        });
    }

    private async Task TidyUpdatedIconsAsync()
    {
        if (!await Task.Run(() => ShortcutGuard.HasStored())) return;   // bureau jamais rangé : on n'y touche pas
        var r = await Task.Run(() => ShortcutGuard.CleanDuplicates());
        if (r.ToStyle.Count > 0) await IconStyler.ApplyAsync(r.ToStyle);
        if (r.Total > 0)
        {
            Log.Info($"Bureau : {r.Total} icône(s) remise(s) par une mise à jour, rangée(s) de nouveau");
            await AfterTidyAsync();
            ShowToast(r.Total == 1 ? Loc.T("Desktop.Watch.One") : Loc.F("Desktop.Watch.Other", r.Total));
        }

        // Bureau commun à tous les comptes : déplacer demande l'autorisation de Windows, donc Centre PC propose sans rien faire seul
        if (!Settings.Current.TidyPublicAsk) return;
        var pub = (await Task.Run(() => ShortcutGuard.PublicDuplicates())).Where(p => _deskPublicAsked.Add(p)).ToList();
        if (pub.Count == 0) return;
        var names = string.Join(", ", pub.Take(3).Select(Path.GetFileNameWithoutExtension)) + (pub.Count > 3 ? "…" : "");
        ShowWhenFree(() => WindowsNotify(Loc.T("Desktop.Watch.Public.Title"), names, Loc.T("Desktop.Watch.Public.Text"), false,
            (Loc.T("Desktop.Watch.Public.Tidy"), () => Dispatcher.InvokeAsync(() => TidyPublicUpdatedAsync(pub)))));
    }

    /// <summary>Icônes d'applis rangées remises sur le bureau commun : ramenées (autorisation de Windows), puis rangées.</summary>
    private async Task TidyPublicUpdatedAsync(List<string> paths)
    {
        var still = paths.Where(File.Exists).ToList();
        if (still.Count == 0) return;
        int moved = await Task.Run(() => DesktopManager.MovePublicShortcutsToUser(still));
        if (moved < 0) { ShowToast(Loc.T("Desktop.PermissionDeniedSharedShortcuts")); return; }
        if (moved > 0) await TidyUpdatedIconsAsync();
    }
}
