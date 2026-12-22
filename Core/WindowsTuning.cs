using Microsoft.Win32;

namespace CentrePC.Core;

/// <summary>Un réglage de Windows à vérifier, l'activité qui le justifie, et la page des paramètres qui le change (si elle existe).</summary>
public sealed record TuningAdvice(string Text, string Activity, string Target);

/// <summary>
/// Assistant de configuration, partie Windows : seulement des conseils tirés des mesures réelles (jamais par principe),
/// et l'ouverture de la page de Windows qui permet de changer le réglage. Centre PC ne modifie rien lui-même.
/// </summary>
public static class WindowsTuning
{
    public const string PowerPage = "ms-settings:powersleep", GameModePage = "ms-settings:gaming-gamemode",
                        ActiveHoursPage = "ms-settings:windowsupdate-activehours", TaskScheduler = "taskschd.msc";

    /// <summary>Mode Jeu de Windows : vrai ou faux s'il a été réglé, null s'il garde son réglage d'origine (actif).</summary>
    public static bool? GameMode()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar");
            return k?.GetValue("AutoGameModeEnabled") is int v ? v != 0 : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Conseils pour les activités mesurées au moins 5 minutes :
    /// <list type="bullet">
    /// <item>économie d'énergie pendant une activité chargée → mode d'alimentation ;</item>
    /// <item>mode Jeu désactivé alors qu'un jeu est limité par la carte graphique ou un cœur → mode Jeu ;</item>
    /// <item>mises à jour, analyse antivirus ou synchronisation OneDrive pendant une application au premier plan (3 % du temps ou plus)
    /// → heures d'activité, planification de l'analyse, pause de la synchronisation.</item>
    /// </list>
    /// Chaque conseil n'apparaît qu'une fois, avec l'activité où il pèse le plus.
    /// </summary>
    public static List<TuningAdvice> Advise(IReadOnlyDictionary<string, ActivityStats> activities, bool? gameMode)
    {
        var best = new Dictionary<string, (double Weight, string Activity, string Target)>();
        void Add(string text, double weight, string activity, string target)
        {
            if (!best.TryGetValue(text, out var b) || weight > b.Weight) best[text] = (weight, activity, target);
        }
        foreach (var (key, a) in activities.Where(kv => HoldTracker.IsBusy(kv.Key) && kv.Value.Samples >= 150))
        {
            if (UsageAnalysis.PowerHint(a) == "Usage.Power.Saver") Add("Usage.Tune.Power", a.Seconds, key, PowerPage);
            bool app = UsageWatch.Parse(key).App != null;
            if (!app) continue;
            var limits = UsageAnalysis.Bottlenecks(a).Select(l => l.Limit).ToHashSet();
            if (gameMode == false && (limits.Contains(UsageAnalysis.GpuBound) || limits.Contains(UsageAnalysis.CpuThread)))
                Add("Usage.Tune.GameMode", a.Seconds, key, GameModePage);
            foreach (var (task, share) in UsageAnalysis.BackgroundTasks(a))
                switch (task)
                {
                    case UsageAnalysis.BgUpdates: Add("Usage.Tune.Updates", share, key, ActiveHoursPage); break;
                    case UsageAnalysis.BgAntivirus: Add("Usage.Tune.Antivirus", share, key, TaskScheduler); break;
                    case UsageAnalysis.BgSync: Add("Usage.Tune.Sync", share, key, null); break;
                    case UsageAnalysis.BgIndexing: Add("Usage.Tune.Indexing", share, key, null); break;
                }
        }
        return best.OrderByDescending(kv => kv.Value.Weight).Select(kv => new TuningAdvice(kv.Key, kv.Value.Activity, kv.Value.Target)).ToList();
    }
}
