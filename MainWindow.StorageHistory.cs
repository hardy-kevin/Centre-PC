using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Historique de la place des disques (sur le PC seulement) : ce qui a grossi, date à laquelle le disque serait plein à ce
/// rythme, notification quand le disque de Windows est presque plein (au plus une tous les 3 jours, jamais pendant un jeu en
/// plein écran), et ligne dans le rapport du bilan.
/// </summary>
public partial class MainWindow
{
    private DispatcherTimer _storageWatch;

    /// <summary>Relevé de la place libre du jour, puis contrôle « presque plein » au démarrage et toutes les heures.</summary>
    private void StartStorageWatch()
    {
        if (_storageWatch != null) return;
        _ = Task.Run(() => { StorageHistory.RecordFree(DateTime.Now); Dispatcher.InvokeAsync(CheckLowDisk); });
        _storageWatch = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        _storageWatch.Tick += (_, _) => CheckLowDisk();
        _storageWatch.Start();
    }

    private void StopStorageWatch()
    {
        _storageWatch?.Stop();
        _storageWatch = null;
    }

    /// <summary>Relevé détaillé après une mesure de « Libérer de l'espace » : familles et vos dossiers (clés de noms, jamais de chemin).</summary>
    private static void RecordStorage(DriveInfo d, List<StoragePart> parts)
    {
        try
        {
            var s = new StorageSnapshot
            {
                Date = DateTime.Now.ToString("yyyy-MM-dd"), Drive = d.Name, Total = d.TotalSize, Free = d.TotalFreeSpace,
                Parts = parts.Where(p => p.Kind != StorageKind.Free).GroupBy(p => p.Kind.ToString()).ToDictionary(g => g.Key, g => g.Sum(p => p.Bytes)),
                Folders = (parts.FirstOrDefault(p => p.Kind == StorageKind.MyFiles)?.Folders ?? new()).GroupBy(f => f.Label).ToDictionary(g => g.Key, g => g.Sum(f => f.Bytes))
            };
            _ = Task.Run(() => StorageHistory.Record(s, DateTime.Now));
        }
        catch (Exception ex) { Log.Info("Stockage : relevé impossible (" + ex.Message + ")"); }
    }

    /// <summary>Sous la carte d'un disque : ce qui a grossi depuis un relevé plus ancien, et la date « plein à ce rythme ».</summary>
    private void AddStorageTrend(StackPanel card, DriveInfo d, bool system)
    {
        var all = StorageHistory.Load();
        var growth = StorageHistory.Growth(all, d.Name, DateTime.Today);
        var full = StorageHistory.FullBy(all, d.Name, DateTime.Today);
        if (growth is { } g && g.Growth.Count > 0)
        {
            var items = g.Growth.Take(4).Select(x => Loc.F("Storage.Trend.Item",
                x.Folder ? Loc.T(x.Key) : (Enum.TryParse<StorageKind>(x.Key, out var k) ? KindName(k, system) : x.Key), AppFootprint.Format(x.Delta)));
            card.Children.Add(new TextBlock { Text = Loc.F("Storage.Trend.Growth", g.Since.ToString("d", Loc.Culture), string.Join(", ", items)), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        }
        if (full is DateTime when)
        {
            var t = new TextBlock { Text = Loc.F("Storage.Trend.FullBy", when.ToString("d", Loc.Culture)), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            if ((when - DateTime.Today).TotalDays < 90) t.Foreground = HexBrush("#F59E0B");   // bientôt : en orange
            card.Children.Add(t);
        }
    }

    /// <summary>
    /// Disque de Windows presque plein (moins de 5 % ou de 5 Go libres, comme le rouge de la carte) : une notification avec
    /// « Libérer de l'espace », au plus une tous les 3 jours, jamais pendant une application en plein écran.
    /// </summary>
    private void CheckLowDisk()
    {
        try
        {
            var d = new DriveInfo(WindowsFiles.SystemRoot);
            if (!d.IsReady) return;
            long free = d.TotalFreeSpace;
            if (!(free < 5e9 || free * 100.0 / d.TotalSize < 5)) return;
            var stamp = Path.Combine(StorageHistory.Folder, "alerte.txt");
            if (File.Exists(stamp) && DateTime.Now - File.GetLastWriteTime(stamp) < TimeSpan.FromDays(3)) return;
            Directory.CreateDirectory(StorageHistory.Folder);
            File.WriteAllText(stamp, DateTime.Now.ToString("O"));
            var full = StorageHistory.FullBy(StorageHistory.Load(), d.Name, DateTime.Today);
            ShowWhenFree(() => WindowsNotify(Loc.F("Storage.Low.Title", d.Name.TrimEnd('\\')), Loc.F("Storage.Low.Text", AppFootprint.Format(free)),
                full is DateTime when ? Loc.F("Storage.Trend.FullBy", when.ToString("d", Loc.Culture)) : null, false,
                (Loc.T("Storage.Low.Open"), () => { ShowMainWindow(); RunLauncherAction("space"); })));
            Log.Info("Stockage : disque de Windows presque plein, notification");
        }
        catch (Exception ex) { Log.Info("Stockage : contrôle de la place impossible (" + ex.Message + ")"); }
    }

    /// <summary>Bilan du PC : place du disque de Windows, ce qui a grossi, et date « plein à ce rythme » si elle approche.</summary>
    private static void AddStorageToReport(CheckupReport report)
    {
        try
        {
            var d = new DriveInfo(WindowsFiles.SystemRoot);
            if (!d.IsReady) return;
            var all = StorageHistory.Load();
            var full = StorageHistory.FullBy(all, d.Name, DateTime.Today);
            var growth = StorageHistory.Growth(all, d.Name, DateTime.Today);
            string area = Loc.T("Checkup.Storage");
            string note = full is DateTime when ? Loc.F("Storage.Trend.FullBy", when.ToString("d", Loc.Culture)) : null;
            report.Measure(area, Loc.F("Checkup.StorageFree", d.Name.TrimEnd('\\')), Loc.F("Storage.UsedOf", AppFootprint.Format(d.TotalSize - d.TotalFreeSpace), AppFootprint.Format(d.TotalSize)), note);
            if (growth is { } g && g.Growth.Count > 0)
                report.Measure(area, Loc.F("Checkup.StorageGrowth", g.Since.ToString("d", Loc.Culture)),
                    string.Join(", ", g.Growth.Take(4).Select(x => Loc.F("Storage.Trend.Item", x.Folder ? Loc.T(x.Key) : Enum.TryParse<StorageKind>(x.Key, out var k) ? KindName(k, true) : x.Key, AppFootprint.Format(x.Delta)))));
            if (full is DateTime soon && (soon - DateTime.Today).TotalDays < 60)
                report.Add(DeviceStatus.Warning, area, Loc.F("Checkup.StorageFullSoon", d.Name.TrimEnd('\\'), soon.ToString("d", Loc.Culture)),
                    Loc.F("Checkup.StorageFullSoonTech", AppFootprint.Format(d.TotalFreeSpace), soon.ToString("d", Loc.Culture)), Loc.T("Checkup.StorageAdvice"));
        }
        catch (Exception ex) { Log.Info("Bilan : place du disque non lue (" + ex.Message + ")"); }
    }
}
