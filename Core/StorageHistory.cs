using System.Text.Json;

namespace CentrePC.Core;

/// <summary>Relevé d'un disque un jour donné : place totale et libre, et (si mesuré) la place de chaque famille et de vos dossiers.</summary>
public sealed class StorageSnapshot
{
    public string Date { get; set; }
    public string Drive { get; set; }
    public long Total { get; set; }
    public long Free { get; set; }
    /// <summary>Familles de la vue d'ensemble (MyFiles, Apps, AppData, System) : octets. Vide si seulement la place libre a été relevée.</summary>
    public Dictionary<string, long> Parts { get; set; } = new();
    /// <summary>Vos dossiers (clé du nom affiché, ex. « Storage.Videos ») : octets. Jamais de chemin ni de nom de fichier.</summary>
    public Dictionary<string, long> Folders { get; set; } = new();
}

/// <summary>
/// Historique de la place des disques, sur le PC seulement (%LOCALAPPDATA%\CentrePC\Stockage\historique.json, 400 jours) :
/// un relevé de la place libre par jour (au démarrage de Centre PC) et, quand l'utilisateur ouvre « Libérer de l'espace »,
/// la place de chaque famille et de ses dossiers. Sert à dire ce qui a grossi et quand le disque sera plein à ce rythme.
/// </summary>
public static class StorageHistory
{
    public const int KeepDays = 400;
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CentrePC", "Stockage");
    private static readonly object Gate = new();

    public static List<StorageSnapshot> Load(string folder = null)
    {
        var path = Path.Combine(folder ?? Folder, "historique.json");
        try
        {
            lock (Gate)
                if (File.Exists(path)) return JsonSerializer.Deserialize<List<StorageSnapshot>>(UsageWatch.ReadShared(path)) ?? new();
        }
        catch (Exception ex) { Log.Info("Stockage : historique illisible (" + ex.Message + ")"); }
        return new();
    }

    /// <summary>Ajoute ou complète le relevé du jour d'un disque (un relevé de place libre seule garde le détail déjà mesuré ce jour-là).</summary>
    public static void Record(StorageSnapshot s, DateTime today, string folder = null)
    {
        var dir = folder ?? Folder;
        lock (Gate)
        {
            var all = Load(dir);
            var same = all.FirstOrDefault(x => x.Date == s.Date && string.Equals(x.Drive, s.Drive, StringComparison.OrdinalIgnoreCase));
            if (same != null)
            {
                if (s.Parts.Count == 0) { s.Parts = same.Parts; s.Folders = same.Folders; }
                all.Remove(same);
            }
            all.Add(s);
            all.RemoveAll(x => !DateTime.TryParseExact(x.Date, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var d) || (today.Date - d).TotalDays > KeepDays);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "historique.json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(all.OrderBy(x => x.Date).ThenBy(x => x.Drive).ToList()));
            File.Move(path + ".tmp", path, true);
        }
    }

    /// <summary>Relevé de la place libre de tous les disques internes (un par jour suffit).</summary>
    public static void RecordFree(DateTime now, string folder = null)
    {
        foreach (var d in DriveInfo.GetDrives())
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                Record(new StorageSnapshot { Date = now.ToString("yyyy-MM-dd"), Drive = d.Name, Total = d.TotalSize, Free = d.TotalFreeSpace }, now, folder);
            }
            catch (Exception ex) { Log.Info("Stockage : relevé impossible (" + ex.Message + ")"); }
    }

    private static DateTime Day(StorageSnapshot s) => DateTime.ParseExact(s.Date, "yyyy-MM-dd", null);

    /// <summary>
    /// Ce qui a grossi : relevé détaillé le plus récent comparé au plus ancien relevé détaillé d'au moins 7 jours avant
    /// (90 jours au plus). Seules les hausses d'au moins 1 Go comptent, de la plus forte à la plus faible. Null sans recul.
    /// </summary>
    public static (DateTime Since, List<(string Key, bool Folder, long Delta)> Growth)? Growth(IEnumerable<StorageSnapshot> all, string drive, DateTime today)
    {
        var detailed = all.Where(s => string.Equals(s.Drive, drive, StringComparison.OrdinalIgnoreCase) && s.Parts.Count > 0).OrderBy(s => s.Date).ToList();
        if (detailed.Count < 2) return null;
        var last = detailed[^1];
        var first = detailed.FirstOrDefault(s => (Day(last) - Day(s)).TotalDays >= 7 && (today.Date - Day(s)).TotalDays <= 90);
        if (first == null) return null;
        var growth = new List<(string, bool, long)>();
        foreach (var (k, v) in last.Parts) if (first.Parts.TryGetValue(k, out var o) && v - o >= 1L << 30) growth.Add((k, false, v - o));
        foreach (var (k, v) in last.Folders) if (first.Folders.TryGetValue(k, out var o) && v - o >= 1L << 30) growth.Add((k, true, v - o));
        return (Day(first), growth.OrderByDescending(g => g.Item3).ToList());
    }

    /// <summary>
    /// Date à laquelle le disque serait plein (95 % occupés) au rythme des 90 derniers jours : droite des moindres carrés
    /// sur la place occupée, au moins 5 relevés sur 14 jours, à moins d'un an. Null si la place occupée ne monte pas.
    /// </summary>
    public static DateTime? FullBy(IEnumerable<StorageSnapshot> all, string drive, DateTime today)
    {
        var pts = all.Where(s => string.Equals(s.Drive, drive, StringComparison.OrdinalIgnoreCase) && s.Total > 0 && (today.Date - Day(s)).TotalDays <= 90)
                     .Select(s => (X: (Day(s) - today.Date).TotalDays, Y: (double)(s.Total - s.Free), s.Total)).ToList();
        if (pts.Count < 5 || pts.Max(p => p.X) - pts.Min(p => p.X) < 14) return null;
        double mx = pts.Average(p => p.X), my = pts.Average(p => p.Y);
        double sxx = pts.Sum(p => (p.X - mx) * (p.X - mx)), sxy = pts.Sum(p => (p.X - mx) * (p.Y - my));
        if (sxx <= 0) return null;
        double slope = sxy / sxx;                    // octets par jour
        if (slope <= 0) return null;
        double total = pts[^1].Total, usedNow = my + slope * (0 - mx);
        double days = (total * 0.95 - usedNow) / slope;
        if (days < 0) return today.Date;
        return days <= 365 ? today.Date.AddDays(Math.Ceiling(days)) : null;
    }
}
