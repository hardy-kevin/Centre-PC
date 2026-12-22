using System.Windows;
using System.Windows.Controls;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Programmes d'installation téléchargés. Notification « Prêt à installer » (site d'origine, signature) qui reste à
/// l'écran jusqu'au choix : « Installer » lance l'installateur (comme un double-clic : Windows fait ses contrôles), puis une
/// seconde notification propose de le mettre à la Corbeille une fois l'application installée. Dans Centre PC, la ligne
/// « Prêts à installer » propose les mêmes choix. Jamais pendant un jeu en plein écran : la notification attend qu'il en
/// sorte. Rien ne quitte le PC.
/// </summary>
public partial class MainWindow
{
    private FileSystemWatcher _downloadWatch;
    private readonly HashSet<string> _downloadsNotified = new(StringComparer.OrdinalIgnoreCase);
    private Action _balloonAction;
    private DateTime _balloonShown;

    private static string DownloadsFolder() =>
        StorageOverview.UserFolders().FirstOrDefault(f => f.Key == "Storage.Downloads").Path;

    private void StartDownloadWatch()
    {
        StartStorageWatch();
        if (_downloadWatch != null || !Settings.Current.InstallerNotices) return;
        var folder = DownloadsFolder();
        if (folder == null || !Directory.Exists(folder)) return;
        try
        {
            var w = new FileSystemWatcher(folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite };
            w.Created += (_, e) => OnDownload(e.FullPath, false);
            w.Renamed += (_, e) => OnDownload(e.FullPath, true);   // signal de fin : le navigateur renomme « .crdownload » en « .exe »
            w.EnableRaisingEvents = true;
            _downloadWatch = w;
        }
        catch (Exception ex) { Log.Info("Téléchargements : surveillance impossible (" + ex.Message + ")"); }
    }

    private void StopDownloadWatch()
    {
        StopStorageWatch();
        try { _downloadWatch?.Dispose(); } catch { }
        _downloadWatch = null;
    }

    /// <summary>
    /// Fichier complet, puis une seule bulle par fichier. Le renommage final du navigateur est le signal de fin ; un fichier
    /// simplement créé (copie, navigateur qui écrit directement) est suivi par ses propres modifications jusqu'à ce qu'il
    /// soit relâché.
    /// </summary>
    private async void OnDownload(string path, bool renamed)
    {
        try
        {
            if (!DownloadedInstallers.IsInstaller(path)) return;
            if (!renamed || SpaceFinder.InUse(path))
            {
                // Pas de signal de fin : on attend que plus personne n'écrive dedans (vérifié à chaque modification, 1 h au plus)
                using var changed = new SemaphoreSlim(0);
                using var w = new FileSystemWatcher(Path.GetDirectoryName(path), Path.GetFileName(path)) { NotifyFilter = NotifyFilters.Size | NotifyFilters.LastWrite };
                w.Changed += (_, _) => { try { changed.Release(); } catch { } };
                w.EnableRaisingEvents = true;
                var limit = DateTime.Now.AddHours(1);
                while (SpaceFinder.InUse(path) && DateTime.Now < limit)
                    await changed.WaitAsync(TimeSpan.FromSeconds(5));   // réveillé par une écriture, ou relu toutes les 5 s si le fichier ne bouge plus
            }
            if (!File.Exists(path)) return;
            long size = new FileInfo(path).Length;
            if (size == 0) return;   // fichier réservé par le navigateur : le vrai contenu arrive par un renommage, signalé à part
            lock (_downloadsNotified)
                if (!_downloadsNotified.Add(path + "|" + size)) return;
            var info = await Task.Run(() => DownloadedInstallers.Describe(path));
            if (info == null) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (!Settings.Current.InstallerNotices) return;
                string from = info.Host != null ? Loc.F("Installers.New.From", info.Host) : Loc.T("Installers.New.FromUnknown");
                string sign = info.Signed ? Loc.F("Installers.New.SignedBy", info.Signer ?? "?") : Loc.T("Installers.New.NotSigned");
                ShowWhenFree(() =>
                {
                    bool shown = WindowsNotify(Loc.T("Installers.New.Title"), Path.GetFileName(path), from + " · " + sign, true,
                        (Loc.T("Installers.Recent.Open"), () => InstallFromNotification(path)),
                        (Loc.T("Installers.New.See"), () => { ShowMainWindow(); RunLauncherAction("space"); if (_testKind == "space") ShowInstallersSub(); }));
                    if (!shown && _tray != null)
                    {
                        _balloonAction = () => { RunLauncherAction("space"); if (_testKind == "space") ShowInstallersSub(); };
                        _balloonShown = DateTime.Now;
                        _tray.ShowBalloon(Loc.T("Installers.New.Title"), Loc.F("Installers.New.Text", Path.GetFileName(path), from, sign));
                    }
                });
            });
        }
        catch (Exception ex) { Log.Info("Téléchargements : " + ex.Message); }
    }

    /// <summary>Clic sur une bulle : seulement celle d'un téléchargement, et seulement peu après (pas une ancienne bulle).</summary>
    private void OnBalloonClick()
    {
        var action = _balloonAction;
        _balloonAction = null;
        if (action != null && DateTime.Now - _balloonShown < TimeSpan.FromMinutes(2)) action();
    }

    /// <summary>Installation lancée depuis la ligne « Prêts à installer » : l'avancement s'affiche sous le fichier, puis « Mettre à la Corbeille ».</summary>
    private async void RunDownloadedInstaller(string path, TextBlock status, Panel buttons)
    {
        status.Visibility = Visibility.Visible;
        var installed = await TrackInstallAsync(path, t => status.Text = t);
        if (installed == null) return;
        status.Text = Loc.F("Installers.Run.Done", installed);
        var recycle = SmallButton("\uE74D", Loc.T("Installers.Run.Recycle"), null);
        recycle.Click += (_, _) =>
        {
            status.Text = RecycleInstaller(path) ? Loc.T("Installers.Run.Recycled") : Loc.T("Installers.Run.RecycleFailed");
            recycle.IsEnabled = false;
        };
        buttons.Children.Insert(0, recycle);
    }

    /// <summary>Installation lancée depuis la notification : à la fin, une notification demande s'il faut mettre l'installateur à la Corbeille.</summary>
    private async void InstallFromNotification(string path)
    {
        var installed = await TrackInstallAsync(path, null);
        if (installed == null) return;
        ShowWhenFree(() => WindowsNotify(Loc.F("Installers.Done.Title", installed), Loc.T("Installers.Done.Text"), Path.GetFileName(path), true,
            (Loc.T("Installers.Run.Recycle"), () =>
            {
                bool ok = RecycleInstaller(path);
                WindowsNotify(ok ? Loc.T("Installers.Run.Recycled") : Loc.T("Installers.Run.RecycleFailed"), Path.GetFileName(path), null, false);
            }),
            (Loc.T("Installers.Done.Keep"), () => { })));
    }

    private bool RecycleInstaller(string path)
    {
        var sent = Recycler.Send(new[] { path });
        if (sent.Count > 0) _storageChanged = true;
        Log.Info("Installateur " + (sent.Count > 0 ? "mis à la Corbeille" : "non mis à la Corbeille"));
        return sent.Count > 0;
    }

    /// <summary>
    /// Ouvre l'installateur comme un double-clic (Windows garde ses contrôles : SmartScreen, autorisation) et suit
    /// l'installation par signaux : la liste des applications de Windows change (Registre), l'installateur se ferme, ou
    /// l'utilisateur revient dans Centre PC. Rend le nom de l'application une fois inscrite et l'installateur relâché, sinon
    /// null. Garde-fou : 30 minutes (installateur oublié ouvert).
    /// </summary>
    private async Task<string> TrackInstallAsync(string path, Action<string> report)
    {
        report ??= _ => { };
        System.Diagnostics.Process process;
        try { process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) }); }
        catch (System.ComponentModel.Win32Exception) { report(Loc.T("Installers.Run.Cancelled")); return null; }   // autorisation ou SmartScreen refusés
        catch (Exception ex) { Log.Info("Installateur : " + ex.Message); report(Loc.T("Installers.Run.Cancelled")); return null; }
        report(Loc.F("Installers.Run.Running", Path.GetFileName(path)));
        Log.Info("Installateur ouvert depuis Centre PC");

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using var wake = new SemaphoreSlim(0);
        void Wake() { try { wake.Release(); } catch { } }
        void Watch()
        {
            _ = Task.Run(() =>
            {
                InstalledAppsSignal.WaitForChange(cts.Token);
                if (!cts.IsCancellationRequested) { Wake(); Watch(); }   // réarmé aussitôt : aucun changement manqué
            });
        }
        Watch();
        if (process != null)
            try { process.EnableRaisingEvents = true; process.Exited += (_, _) => Wake(); if (process.HasExited) Wake(); }
            catch (Exception ex) { Log.Info("Installateur : fin non suivie (" + ex.Message + ")"); }
        EventHandler back = (_, _) => Wake();
        Activated += back;
        string installed = null;
        try
        {
            while (true)
            {
                await wake.WaitAsync(cts.Token);
                installed = await Task.Run(() => InstalledFrom(path));
                bool closed = true;
                try { closed = process == null || process.HasExited; } catch { }
                bool free = closed && !SpaceFinder.InUse(path);   // installateur fermé et fichier relâché
                Log.Info("Installateur : application " + (installed != null ? "reconnue" : "pas encore reconnue") + ", fichier " + (free ? "libéré" : "encore ouvert"));
                if (installed != null && free) break;
                report(installed != null ? Loc.F("Installers.Run.Finishing", installed)
                       : free ? Loc.T("Installers.Run.NotFound") : Loc.F("Installers.Run.Running", Path.GetFileName(path)));
            }
        }
        catch (OperationCanceledException) { installed = null; }
        finally { cts.Cancel(); Activated -= back; process?.Dispose(); }
        if (installed == null) report(Loc.T("Installers.Run.NotFound"));
        return installed;
    }

    // ---------------------------------------------------------------- notifications de Windows

    private const string ToastAppId = "KevinHardy.CentrePC";
    private global::Windows.UI.Notifications.ToastNotifier _notifier;
    private readonly List<global::Windows.UI.Notifications.ToastNotification> _toasts = new();   // gardées en vie pour recevoir les clics

    /// <summary>
    /// Notification de Windows. Avec <paramref name="insist"/>, elle reste à l'écran jusqu'à ce que l'utilisateur choisisse
    /// (rappel), sans jamais prendre le clavier ni la souris. Les boutons ne font rien d'autre que ce qu'ils disent. Rend faux
    /// si Windows ne l'accepte pas (la bulle prend alors le relais).
    /// </summary>
    private bool WindowsNotify(string title, string line1, string line2, bool insist, params (string Label, Action Run)[] buttons)
    {
        try
        {
            if (_notifier == null)
            {
                if (Native.IsPackaged) _notifier = global::Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier();
                else
                {
                    // Identité de Centre PC pour les notifications (édition GitHub) : clé propre à Centre PC, retirée à la désinstallation
                    using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + ToastAppId))
                        k.SetValue("DisplayName", Loc.T("App.Name"));
                    _notifier = global::Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier(ToastAppId);
                }
            }
            static string X(string t) => System.Security.SecurityElement.Escape(t ?? "");
            var xml = new System.Text.StringBuilder();
            xml.Append("<toast").Append(insist && buttons.Length > 0 ? " scenario=\"reminder\"" : "").Append("><visual><binding template=\"ToastGeneric\">");
            xml.Append("<text>").Append(X(title)).Append("</text>");
            if (line1 != null) xml.Append("<text>").Append(X(line1)).Append("</text>");
            if (line2 != null) xml.Append("<text>").Append(X(line2)).Append("</text>");
            xml.Append("</binding></visual>");
            if (buttons.Length > 0)
            {
                xml.Append("<actions>");
                for (int i = 0; i < buttons.Length; i++)
                    xml.Append("<action content=\"").Append(X(buttons[i].Label)).Append("\" arguments=\"").Append(i).Append("\" activationType=\"foreground\"/>");
                xml.Append("</actions>");
            }
            xml.Append("</toast>");
            var doc = new global::Windows.Data.Xml.Dom.XmlDocument();
            doc.LoadXml(xml.ToString());
            var toast = new global::Windows.UI.Notifications.ToastNotification(doc);
            toast.Activated += (_, e) =>
            {
                var arg = (e as global::Windows.UI.Notifications.ToastActivatedEventArgs)?.Arguments;
                Dispatcher.InvokeAsync(() =>
                {
                    lock (_toasts) _toasts.Remove(toast);
                    if (int.TryParse(arg, out var i) && i >= 0 && i < buttons.Length) buttons[i].Run();
                });
            };
            toast.Dismissed += (_, _) => { lock (_toasts) _toasts.Remove(toast); };
            lock (_toasts) _toasts.Add(toast);
            _notifier.Show(toast);
            return true;
        }
        catch (Exception ex) { Log.Info("Notification de Windows impossible (" + ex.Message + ")"); return false; }
    }

    // ---------------------------------------------------------------- jamais pendant un jeu en plein écran

    private readonly List<Action> _afterFullscreen = new();
    private IntPtr _foregroundHook;
    private ForegroundEvents.Proc _foregroundProc;

    /// <summary>
    /// Une notification qui attend une réponse ne s'affiche pas pendant une application en plein écran (jeu, vidéo) : elle
    /// est gardée et montrée dès que l'utilisateur en sort (signal de Windows : changement de fenêtre au premier plan).
    /// </summary>
    private void ShowWhenFree(Action show)
    {
        if (!AppStartup.ForegroundFullscreen()) { show(); return; }
        _afterFullscreen.Add(show);
        if (_foregroundHook != IntPtr.Zero) return;
        _foregroundProc = (_, _, _, _, _, _, _) =>
        {
            if (AppStartup.ForegroundFullscreen()) return;
            var pending = _afterFullscreen.ToList();
            _afterFullscreen.Clear();
            ForegroundEvents.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
            foreach (var a in pending) a();
        };
        // EVENT_SYSTEM_FOREGROUND, hors processus : reçu sur ce fil (celui de la fenêtre)
        _foregroundHook = ForegroundEvents.SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, _foregroundProc, 0, 0, 0);
    }

    /// <summary>Signal de Windows « une autre fenêtre passe au premier plan ».</summary>
    private static class ForegroundEvents
    {
        public delegate void Proc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, Proc proc, uint process, uint thread, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool UnhookWinEvent(IntPtr hook);
    }

    /// <summary>Application installée qui correspond à l'installateur (mêmes règles que « déjà utilisés »), sinon null.</summary>
    private static string InstalledFrom(string path)
    {
        string product = null;
        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            try { product = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductName; } catch { }
        // Lecture fraîche du Registre : la liste gardée en mémoire (2 minutes) ne contient pas encore l'application qu'on vient d'installer
        var names = AppUninstaller.ReadInstalled().Select(e => e.DisplayName).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        return SpaceFinder.MatchInstalled(Path.GetFileName(path), product, names);
    }

    /// <summary>Section « Téléchargés récemment » de la piste programmes d'installation, et le choix d'être prévenu.</summary>
    private async Task AddRecentDownloadsAsync(StackPanel host)
    {
        var names = AppUninstaller.ReadInstalled().Select(e => e.DisplayName).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        List<DownloadedInstaller> recents;
        try { recents = await Task.Run(() => DownloadedInstallers.Recents(DownloadsFolder(), names, DateTime.Now, CancellationToken.None)); }
        catch (Exception ex) { Log.Info("Téléchargements récents : " + ex.Message); recents = new(); }
        host.Children.Clear();
        if (recents.Count > 0)
        {
            host.Children.Add(new TextBlock { Text = Loc.T("Installers.Recent.Title"), FontWeight = FontWeights.SemiBold, FontSize = 13.5, Margin = new Thickness(0, 0, 0, 4) });
            host.Children.Add(TestText(Loc.T("Installers.Recent.Intro"), 12));
            foreach (var r in recents)
            {
                var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var path = r.Path;
                var status = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
                Button open = null;
                open = SmallButton("\uE768", Loc.T("Installers.Recent.Open"), (_, _) => { open.IsEnabled = false; RunDownloadedInstaller(path, status, buttons); }, tip: Loc.T("Installers.Recent.OpenTip"));
                buttons.Children.Add(open);
                buttons.Children.Add(SmallButton("\uE8B7", Loc.T("Storage.Files.Show"), (_, _) => DocumentLibrary.ShowInExplorer(path)));
                DockPanel.SetDock(buttons, Dock.Right);
                row.Children.Add(buttons);
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = Path.GetFileName(r.Path) + "  ·  " + AppFootprint.Format(r.Bytes), FontWeight = FontWeights.SemiBold, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
                string from = r.Host != null ? Loc.F("Installers.New.From", r.Host) : Loc.T("Installers.New.FromUnknown");
                string sign = r.Signed ? Loc.F("Installers.New.SignedBy", r.Signer ?? "?") : Loc.T("Installers.New.NotSigned");
                text.Children.Add(new TextBlock { Text = from + " · " + sign, FontSize = 12, Style = (Style)FindResource("Subtle"), TextWrapping = TextWrapping.Wrap });
                text.Children.Add(status);
                row.Children.Add(text);
                host.Children.Add(new Border { Background = (System.Windows.Media.Brush)FindResource("Surface2"), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8), Child = row });
            }
        }
        host.Children.Add(Check(Loc.T("Installers.Notify"), Settings.Current.InstallerNotices, v =>
        {
            Settings.Current.InstallerNotices = v;
            Settings.Save();
            if (v) StartDownloadWatch();
            else { try { _downloadWatch?.Dispose(); } catch { } _downloadWatch = null; }   // la surveillance de la place continue
        }));
    }
}
