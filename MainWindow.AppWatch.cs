using System.Windows.Threading;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Liste des applications tenue à jour pendant que Centre PC reste ouvert (souvent des jours, près de l'horloge) :
/// une application installée ou désinstallée apparaît ou disparaît sans relancer Centre PC.
/// - Raccourcis du menu Démarrer et du bureau : surveillés, liste rechargée 3 secondes après le dernier changement
///   (une installation crée souvent plusieurs fichiers d'affilée : un seul rechargement).
/// - Applications du Microsoft Store (aucun dossier à surveiller) : vérifiées quand la fenêtre revient au premier plan,
///   au plus toutes les 30 minutes.
/// </summary>
public partial class MainWindow
{
    private readonly List<FileSystemWatcher> _appWatchers = new();
    private DispatcherTimer _appWatchDelay;
    private DateTime _lastAppReload = DateTime.Now;

    private void StartAppWatch()
    {
        if (_appWatchDelay != null) return;
        _appWatchDelay = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _appWatchDelay.Tick += async (_, _) =>
        {
            _appWatchDelay.Stop();
            if (_loading) { _appWatchDelay.Start(); return; }   // liste déjà en cours de rechargement : nouvel essai ensuite
            try { await ReloadAsync(); }
            catch (Exception ex) { Log.Error("Liste des applications (changement détecté)", ex); }
        };

        var folders = new[]
        {
            (Paths.Get(Environment.SpecialFolder.CommonPrograms), true),
            (Paths.Get(Environment.SpecialFolder.Programs), true),
            (AppScanner.UserDesktop, false),
            (AppScanner.PublicDesktop, false)
        };
        foreach (var (dir, subfolders) in folders)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)
                || _appWatchers.Any(w => string.Equals(w.Path, dir, StringComparison.OrdinalIgnoreCase))) continue;
            try
            {
                var w = new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories = subfolders,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    InternalBufferSize = 32 * 1024
                };
                w.Created += (_, e) => AppsMaybeChanged(e.FullPath);
                w.Deleted += (_, e) => AppsMaybeChanged(e.FullPath);
                w.Renamed += (_, e) => { if (AppScanner.IsAppListChange(e.OldFullPath)) AppsMaybeChanged(null); else AppsMaybeChanged(e.FullPath); };
                w.Error += (_, _) => AppsMaybeChanged(null);   // trop de changements d'un coup : rechargement complet
                w.EnableRaisingEvents = true;
                _appWatchers.Add(w);
            }
            catch (Exception ex) { Log.Error("Surveillance des raccourcis", ex); }
        }

        Activated += (_, _) =>
        {
            if (DateTime.Now - _lastAppReload > TimeSpan.FromMinutes(30)) AppsMaybeChanged(null);
        };
    }

    /// <summary>Changement signalé (sur un autre fil) : rechargement différé, regroupé avec les suivants.</summary>
    private void AppsMaybeChanged(string path)
    {
        if (path != null && !AppScanner.IsAppListChange(path)) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_appWatchDelay == null) return;
            _appWatchDelay.Stop();
            _appWatchDelay.Start();
        });
    }
}
