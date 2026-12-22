using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Ouverture des applications avec Windows : pour chaque application, « Ne pas ouvrir », « Ouvrir en fenêtre » (à la
/// position et à la taille exactes retenues) ou « Ouvrir réduite dans la barre des tâches ». Centre PC, démarré avec
/// Windows, lance les applications choisies (sauf celles qui démarrent déjà d'elles-mêmes) puis place leurs fenêtres.
/// </summary>
public partial class MainWindow
{
    private List<AppStartupSetting> AppStartups => Settings.Current.AppStartups;

    /// <summary>Résumé pour une application : « Au démarrage : en fenêtre (place retenue) »…</summary>
    private string StartupLabel(AppItem app, List<StartupEntry> entries)
    {
        var s = AppStartup.Find(AppStartups, app);
        if (s != null)
            return s.Mode == AppStartMode.Minimized ? Loc.T("AppStartup.LabelMinimized")
                 : s.HasPlace ? Loc.T("AppStartup.LabelWindowPlace") : Loc.T("AppStartup.LabelWindow");
        var own = entries == null ? new List<StartupEntry>() : AppStartup.OwnEntries(app, entries);
        if (!own.Any(e => e.Enabled)) return Loc.T("AppStartup.LabelNone");
        return AppStartup.OwnStyle(own) switch
        {
            OwnStartStyle.Minimized => Loc.T("AppStartup.LabelOwnMinimized"),
            OwnStartStyle.Tray => Loc.T("AppStartup.LabelOwnTray"),
            _ => Loc.T("AppStartup.LabelOwn")
        };
    }

    /// <summary>Menu de choix d'ouverture pour une application ; <paramref name="changed"/> est appelé après chaque changement.</summary>
    private ContextMenu AppStartupMenu(AppItem app, List<StartupEntry> entries, Action changed)
    {
        var s = AppStartup.Find(AppStartups, app);
        var own = entries == null ? new List<StartupEntry>() : AppStartup.OwnEntries(app, entries);
        bool ownOn = own.Any(e => e.Enabled);
        const string check = "\uE73E";
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = Loc.F("AppStartup.MenuTitle", app.Label), IsEnabled = false });
        menu.Items.Add(MakeItem(Loc.T("AppStartup.None"), s == null && !ownOn ? check : null, () =>
        {
            AppStartups.RemoveAll(x => x == s);
            // L'application démarrait d'elle-même : son entrée de Windows est désactivée (réversible, comme le Gestionnaire des tâches)
            foreach (var e in own.Where(e => e.Enabled))
            {
                if (StartupPrograms.SetEnabled(e, false) is string err)
                {
                    ShowToast(err);
                    if (e.Machine || e.Packaged) Updates.Open("ms-settings:startupapps");
                }
            }
            Settings.Save();
            changed?.Invoke();
            ShowToast(Loc.F("AppStartup.WillNotOpen", app.Label));
        }));
        if (ownOn)
            menu.Items.Add(MakeItem(AppStartup.OwnStyle(own) switch
            {
                OwnStartStyle.Minimized => Loc.T("AppStartup.OwnMinimized"),
                OwnStartStyle.Tray => Loc.T("AppStartup.OwnTray"),
                _ => Loc.T("AppStartup.Own")
            }, s == null ? check : null, s == null ? null : () =>
            {
                // Revenir au réglage de l'application : Centre PC ne place plus sa fenêtre
                AppStartups.Remove(s);
                Settings.Save();
                changed?.Invoke();
                ShowToast(Loc.F("AppStartup.BackToOwn", app.Label));
            }));
        menu.Items.Add(MakeItem(Loc.T("AppStartup.Window"), s?.Mode == AppStartMode.Window ? check : null, () => SetMode(AppStartMode.Window)));
        menu.Items.Add(MakeItem(Loc.T("AppStartup.Minimized"), s?.Mode == AppStartMode.Minimized ? check : null, () => SetMode(AppStartMode.Minimized)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem(Loc.T("AppStartup.RememberPlace"), "\uE7C4", () =>
        {
            var setting = s ?? NewSetting(AppStartMode.Window);
            if (!AppStartup.Capture(app, setting))
            {
                Log.Info($"Position non retenue : aucune fenêtre reconnue (identifiant {(app.Aumid != null ? "d'application" : "absent")}, "
                         + $"programme {(app.Target != null ? Path.GetFileName(app.Target) : "inconnu")}, dossier {(app.InstallRoot != null ? "connu" : "inconnu")}) ; "
                         + "fenêtres visibles : " + AppStartup.VisibleProgramsForLog());
                MessageBox.Show(Loc.F("AppStartup.OpenFirst", app.Label), Loc.T("App.Name"), MessageBoxButton.OK, MessageBoxImage.Information);
                if (s == null) AppStartups.Remove(setting);
                return;
            }
            setting.Mode = AppStartMode.Window;
            Settings.Save();
            changed?.Invoke();
            EnsureStartsWithWindows();
            ShowToast(Loc.F(setting.Maximized ? "AppStartup.PlaceRememberedMax" : "AppStartup.PlaceRemembered", app.Label));
        }));
        if (s?.HasPlace == true)
            menu.Items.Add(MakeItem(Loc.T("AppStartup.ForgetPlace"), "\uE711", () =>
            {
                s.HasPlace = false;
                Settings.Save();
                changed?.Invoke();
            }));
        return menu;

        AppStartupSetting NewSetting(AppStartMode mode)
        {
            var n = new AppStartupSetting { Key = AppStartup.KeyOf(app), Name = app.Label, Mode = mode };
            AppStartups.Add(n);
            return n;
        }
        void SetMode(AppStartMode mode)
        {
            var setting = s ?? NewSetting(mode);
            setting.Mode = mode;
            Settings.Save();
            changed?.Invoke();
            EnsureStartsWithWindows();
            ShowToast(mode == AppStartMode.Minimized ? Loc.F("AppStartup.WillOpenMinimized", app.Label)
                : setting.HasPlace ? Loc.F("AppStartup.WillOpenPlace", app.Label) : Loc.F("AppStartup.WillOpenWindow", app.Label));
        }
    }

    /// <summary>Les applications ne s'ouvrent que si Centre PC démarre avec Windows : proposé, jamais imposé.</summary>
    private void EnsureStartsWithWindows()
    {
        var cfg = Settings.Current;
        if (cfg.QuickAccess && cfg.StartWithWindows) return;
        if (!CanStartWithWindows)
        {
            ShowToast(Loc.T("AppStartup.NeedsInstalledCopy"));
            return;
        }
        if (MessageBox.Show(Loc.T("AppStartup.EnableStartWithWindows"), Loc.T("App.Name"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        cfg.QuickAccess = true;
        cfg.QuickAccessAsked = true;
        cfg.StartupAsked = true;
        cfg.StartWithWindows = true;
        Settings.Save();
        ApplyQuickAccess();
        InitQuickAccessSettings();
    }

    /// <summary>
    /// À l'ouverture de session (Centre PC lancé par Windows) : chaque application choisie est ouverte, réduite ou en
    /// fenêtre, puis sa fenêtre est placée. Une application qui démarre déjà d'elle-même n'est pas relancée.
    /// </summary>
    private async Task RunAppStartupAsync()
    {
        var list = AppStartups.ToList();
        if (list.Count == 0) return;
        var since = Stopwatch.StartNew();
        await Task.Delay(4000);   // laisser Windows finir d'ouvrir la session
        List<StartupEntry> entries;
        try { entries = await Task.Run(StartupPrograms.List); } catch { entries = new(); }
        var resolved = list.Select(s => (s, app: _apps.FirstOrDefault(a => string.Equals(AppStartup.KeyOf(a), s.Key, StringComparison.OrdinalIgnoreCase))))
                           .Where(x => { if (x.app == null) Log.Info("Ouverture au démarrage : application introuvable (désinstallée ?)"); return x.app != null; })
                           .Select(x => (x.s, x.app, own: AppStartup.OwnEntries(x.app, entries).Any(e => e.Enabled))).ToList();
        // Celles qui démarrent d'elles-mêmes : pas relancées, seulement placées dès que leur fenêtre arrive. Si l'utilisateur
        // les veut en fenêtre et qu'elles restent cachées près de l'horloge, leur raccourci est ouvert une fois : l'application,
        // déjà lancée, montre alors sa fenêtre (elle ne s'ouvre pas une seconde fois)
        foreach (var (s, app, _) in resolved.Where(x => x.own))
            _ = Track(OwnAsync(s, app));
        // Les autres : un peu plus tard (un démarrage que Windows ne déclare pas, tâche planifiée ou réglage interne, a pu
        // les ouvrir entre-temps), et seulement si elles ne tournent pas déjà
        var wait = TimeSpan.FromSeconds(15) - since.Elapsed;
        if (wait > TimeSpan.Zero) await Task.Delay(wait);
        foreach (var (s, app, _) in resolved.Where(x => !x.own))
        {
            bool running = await Task.Run(() => AppStartup.IsRunning(app));
            bool hidden = running && s.Mode == AppStartMode.Window && AppStartup.Windows(app).Count == 0;
            if (!running || hidden)
            {
                if (!StartForStartup(app, s)) continue;
                await Task.Delay(1500);   // une application à la fois
            }
            _ = Track(AppStartup.ArrangeAsync(app, s, TimeSpan.FromSeconds(90), CancellationToken.None));
        }

        async Task<bool> OwnAsync(AppStartupSetting s, AppItem app)
        {
            if (await AppStartup.ArrangeAsync(app, s, TimeSpan.FromSeconds(s.Mode == AppStartMode.Window ? 40 : 150), CancellationToken.None)) return true;
            if (s.Mode != AppStartMode.Window || !await Task.Run(() => AppStartup.IsRunning(app))) return false;
            if (!StartForStartup(app, s)) return false;
            return await AppStartup.ArrangeAsync(app, s, TimeSpan.FromSeconds(60), CancellationToken.None);
        }
        static Task Track(Task t) => t.ContinueWith(x => { if (x.IsFaulted) Log.Error("Placement d'une fenêtre au démarrage", x.Exception); }, TaskScheduler.Default);
    }

    /// <summary>Ouvre l'application par son raccourci (réduite si c'est le choix) ; faux si Windows refuse.</summary>
    private static bool StartForStartup(AppItem app, AppStartupSetting s)
    {
        try
        {
            if (app.FilePath != null)
                Process.Start(new ProcessStartInfo(app.FilePath)
                {
                    UseShellExecute = true,
                    WindowStyle = s.Mode == AppStartMode.Minimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal
                });
            else if (app.Aumid != null)
                Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\" + app.Aumid) { UseShellExecute = true });
            else return false;
            return true;
        }
        catch (Exception ex) { Log.Error("Ouverture au démarrage", ex); return false; }
    }
}
