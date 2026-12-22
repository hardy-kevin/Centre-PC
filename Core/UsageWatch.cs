using System.Text.Json;
using System.Text.Json.Serialization;

namespace CentrePC.Core;

/// <summary>Une mesure (toutes les 2 secondes) réduite à ce qui sert : températures, ventilation, charge, bridage.</summary>
public sealed record UsageSample(
    double? CpuTemp, double? GpuTemp, double? GpuHotspot, double? CpuUsage, double? GpuUsage,
    double? CpuLimit, double? CpuPowerW, double? GpuPowerW, double? FanMaxRpm, double? FanAvgRpm, bool GpuThrottled,
    double? CpuMaxCore = null, double? MemUsedPct = null, double? PageReads = null, double? DiskActivePct = null, double? DiskQueue = null,
    double? DiskReadBps = null, double? DiskWriteBps = null, double? DriverLatencyPct = null, double? VramPct = null,
    IReadOnlyList<string> Background = null, double? DriveTemp = null)
{
    /// <summary>Disque (SSD) au-delà de 70 °C : beaucoup ralentissent d'eux-mêmes pour refroidir.</summary>
    public bool SsdHot => DriveTemp >= 70;
    /// <summary>Tâche de fond de Windows active : plus d'un quart d'un cœur, ou plus de 5 Mo/s de lecture-écriture.</summary>
    public static bool BackgroundActive((double Cpu, double Io) v) => v.Cpu >= 25 || v.Io >= 5e6;

    // Goulots d'étranglement d'une mesure (comptés seulement s'ils durent, voir UsageAnalysis.Bottlenecks)
    /// <summary>Carte graphique pleinement occupée : c'est elle qui fixe les performances (normal en jeu).</summary>
    public bool GpuBound => GpuUsage >= 95;
    /// <summary>Un processeur logique à fond pendant que le reste attend : limité par un seul fil d'exécution.</summary>
    public bool CpuThreadBound => CpuMaxCore >= 95 && (GpuUsage ?? 0) < 80 && (CpuUsage ?? 100) < 70;
    /// <summary>Tout le processeur occupé.</summary>
    public bool CpuAllBound => CpuUsage >= 90;
    /// <summary>Mémoire presque pleine et lectures soutenues dans le fichier d'échange : mémoire insuffisante.</summary>
    public bool MemPaging => PageReads >= 100 && MemUsedPct >= 85;
    /// <summary>Mémoire vidéo pleine.</summary>
    public bool VramFull => VramPct >= 95;
    /// <summary>Disque occupé presque tout le temps, avec des demandes en attente.</summary>
    public bool DiskSaturated => DiskActivePct >= 90 && DiskQueue >= 2;
    /// <summary>Pilotes qui monopolisent un processeur logique (saccades, craquements du son).</summary>
    public bool DriverLatencyHigh => DriverLatencyPct >= 15;

    /// <summary>Bridage du processeur : performance limitée sous 95 % (chaleur ou limite de puissance).</summary>
    public bool CpuThrottled => CpuLimit is double l && l < 95;
    /// <summary>Température qui pilote le plus le bruit : la plus chaude du processeur et de la carte graphique.</summary>
    public double? Hottest => CpuTemp is double c ? (GpuTemp is double g ? Math.Max(c, g) : c) : GpuTemp;

    public static UsageSample From(SensorSnapshot s)
    {
        var gpu = s.Gpus.OrderByDescending(g => g.Usage ?? 0).FirstOrDefault();
        var fans = s.Fans.Where(f => f.Rpm > 0).Select(f => f.Rpm).ToList();
        if (gpu?.FanRpm is double gf && gf > 0) fans.Add(gf);
        return new UsageSample(
            Plausible(s.CpuTemp), Plausible(gpu?.Temp), Plausible(gpu?.Hotspot), s.CpuUsage, gpu?.Usage,
            s.CpuLimit, s.CpuPowerW, gpu?.PowerW, fans.Count > 0 ? fans.Max() : null, fans.Count > 0 ? fans.Average() : null,
            !string.IsNullOrEmpty(gpu?.Throttle),
            s.CpuMaxCore, s.MemUsedPct, s.PageReads, s.DiskActivePct, s.DiskQueue, s.DiskReadBps, s.DiskWriteBps, s.DriverLatencyPct,
            // Mémoire vidéo : seulement pour une vraie mémoire dédiée (les puces intégrées n'en réservent qu'un peu)
            gpu?.VramTotal >= 1e9 && gpu.VramUsed is double vu ? Math.Min(100, vu * 100 / gpu.VramTotal.Value) : null,
            s.Background.Where(kv => BackgroundActive(kv.Value)).Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList(),
            s.DriveTemps.Values.Select(v => Plausible(v)).Where(v => v.HasValue).Select(v => v.Value).DefaultIfEmpty(double.NaN).Max() is var dt && !double.IsNaN(dt) ? dt : null);
    }

    /// <summary>Garde-fou : une valeur de capteur absurde (0, 255 °C…) n'est pas comptée.</summary>
    internal static double? Plausible(double? t) => t is double v && v > 5 && v < 125 ? v : null;
}

/// <summary>Moyenne et maximum d'une mesure, sans garder chaque valeur.</summary>
public sealed class Agg
{
    public long N { get; set; }
    public double Sum { get; set; }
    public double Max { get; set; } = double.MinValue;
    [JsonIgnore] public double? Avg => N > 0 ? Sum / N : null;
    [JsonIgnore] public double? Peak => N > 0 ? Max : null;

    public void Add(double? v)
    {
        if (v is not double x || double.IsNaN(x)) return;
        N++; Sum += x;
        if (x > Max) Max = x;
    }

    public void Merge(Agg o)
    {
        if (o == null || o.N == 0) return;
        N += o.N; Sum += o.Sum;
        if (o.Max > Max) Max = o.Max;
    }
}

/// <summary>Résumé d'une activité (sur une journée, ou plusieurs une fois fusionnées).</summary>
public sealed class ActivityStats
{
    public double Seconds { get; set; }
    public long Samples { get; set; }
    public Agg CpuTemp { get; set; } = new();
    public Agg GpuTemp { get; set; } = new();
    public Agg GpuHotspot { get; set; } = new();
    public Agg CpuUsage { get; set; } = new();
    public Agg GpuUsage { get; set; } = new();
    public Agg CpuPower { get; set; } = new();
    public Agg GpuPower { get; set; } = new();
    public Agg FanMax { get; set; } = new();
    public Agg FanAvg { get; set; } = new();
    public long CpuThrottled { get; set; }
    public long GpuThrottled { get; set; }
    /// <summary>Vitesse des ventilateurs selon la température la plus chaude (tranches de 2 °C) : base des courbes.</summary>
    public Dictionary<int, Agg> FanByTemp { get; set; } = new();

    // Goulots d'étranglement : valeurs et nombre de mesures où chaque limite est atteinte
    public Agg CpuMaxCore { get; set; } = new();
    public Agg MemUsed { get; set; } = new();
    public Agg PageReads { get; set; } = new();
    public Agg DiskActive { get; set; } = new();
    public Agg DiskRead { get; set; } = new();
    public Agg DiskWrite { get; set; } = new();
    public Agg DriverLatency { get; set; } = new();
    public Agg Vram { get; set; } = new();
    public Dictionary<string, long> Limits { get; set; } = new();
    /// <summary>Tâches de fond de Windows pendant l'activité (catégorie : nombre de mesures).</summary>
    public Dictionary<string, long> Background { get; set; } = new();
    public Agg DriveTemp { get; set; } = new();
    /// <summary>Contexte d'alimentation (« ac|balanced|performance ») : nombre de mesures.</summary>
    public Dictionary<string, long> Power { get; set; } = new();
    /// <summary>Changements de sens des ventilateurs (écart d'au moins 150 tr/min) : le « pompage ».</summary>
    public long FanReversals { get; set; }
    /// <summary>Sessions continues d'au moins 10 minutes : tenue en température.</summary>
    public List<HoldRecord> Holds { get; set; } = new();

    [JsonIgnore] private int _fanDir;
    [JsonIgnore] private double? _fanExtreme;
    public const double FanSwing = 150;

    /// <summary>Repère un changement de sens des ventilateurs (avec une marge, pour ignorer le bruit de mesure).</summary>
    internal void TrackFan(double? rpm)
    {
        if (rpm is not double v) return;
        if (_fanExtreme is not double e) { _fanExtreme = v; return; }
        if (_fanDir == 0)
        {
            if (v >= e + FanSwing) { _fanDir = 1; _fanExtreme = v; }
            else if (v <= e - FanSwing) { _fanDir = -1; _fanExtreme = v; }
        }
        else if (_fanDir == 1)
        {
            if (v > e) _fanExtreme = v;
            else if (v <= e - FanSwing) { _fanDir = -1; _fanExtreme = v; FanReversals++; }
        }
        else
        {
            if (v < e) _fanExtreme = v;
            else if (v >= e + FanSwing) { _fanDir = 1; _fanExtreme = v; FanReversals++; }
        }
    }

    private void Count(string limit, bool on) { if (on) Limits[limit] = Limits.GetValueOrDefault(limit) + 1; }

    public void Add(UsageSample s, double seconds)
    {
        Seconds += seconds; Samples++;
        CpuTemp.Add(s.CpuTemp); GpuTemp.Add(s.GpuTemp); GpuHotspot.Add(s.GpuHotspot);
        CpuUsage.Add(s.CpuUsage); GpuUsage.Add(s.GpuUsage); CpuPower.Add(s.CpuPowerW); GpuPower.Add(s.GpuPowerW);
        FanMax.Add(s.FanMaxRpm); FanAvg.Add(s.FanAvgRpm);
        if (s.CpuThrottled) CpuThrottled++;
        if (s.GpuThrottled) GpuThrottled++;
        if (s.Hottest is double t && s.FanAvgRpm is double f)
        {
            int bin = (int)Math.Floor(t / 2) * 2;
            if (!FanByTemp.TryGetValue(bin, out var a)) FanByTemp[bin] = a = new Agg();
            a.Add(f);
        }
        CpuMaxCore.Add(s.CpuMaxCore); MemUsed.Add(s.MemUsedPct); PageReads.Add(s.PageReads); DiskActive.Add(s.DiskActivePct);
        DiskRead.Add(s.DiskReadBps); DiskWrite.Add(s.DiskWriteBps); DriverLatency.Add(s.DriverLatencyPct); Vram.Add(s.VramPct);
        Count(UsageAnalysis.GpuBound, s.GpuBound); Count(UsageAnalysis.CpuThread, s.CpuThreadBound); Count(UsageAnalysis.CpuAll, s.CpuAllBound);
        Count(UsageAnalysis.MemPaging, s.MemPaging); Count(UsageAnalysis.VramFull, s.VramFull); Count(UsageAnalysis.DiskSaturated, s.DiskSaturated);
        Count(UsageAnalysis.DriverLatency, s.DriverLatencyHigh);
        Count(UsageAnalysis.SsdHot, s.SsdHot);
        DriveTemp.Add(s.DriveTemp);
        foreach (var b in s.Background ?? Array.Empty<string>()) Background[b] = Background.GetValueOrDefault(b) + 1;
        TrackFan(s.FanAvgRpm);
    }

    /// <summary>Note le contexte d'alimentation de la mesure.</summary>
    public void AddPower(string context)
    {
        if (string.IsNullOrEmpty(context)) return;
        Power[context] = Power.GetValueOrDefault(context) + 1;
    }

    public void Merge(ActivityStats o)
    {
        Seconds += o.Seconds; Samples += o.Samples;
        CpuTemp.Merge(o.CpuTemp); GpuTemp.Merge(o.GpuTemp); GpuHotspot.Merge(o.GpuHotspot);
        CpuUsage.Merge(o.CpuUsage); GpuUsage.Merge(o.GpuUsage); CpuPower.Merge(o.CpuPower); GpuPower.Merge(o.GpuPower);
        FanMax.Merge(o.FanMax); FanAvg.Merge(o.FanAvg);
        CpuThrottled += o.CpuThrottled; GpuThrottled += o.GpuThrottled;
        foreach (var (k, v) in o.FanByTemp)
        {
            if (!FanByTemp.TryGetValue(k, out var a)) FanByTemp[k] = a = new Agg();
            a.Merge(v);
        }
        CpuMaxCore.Merge(o.CpuMaxCore); MemUsed.Merge(o.MemUsed); PageReads.Merge(o.PageReads); DiskActive.Merge(o.DiskActive);
        DiskRead.Merge(o.DiskRead); DiskWrite.Merge(o.DiskWrite); DriverLatency.Merge(o.DriverLatency); Vram.Merge(o.Vram);
        foreach (var (k, v) in o.Limits ?? new()) Limits[k] = Limits.GetValueOrDefault(k) + v;
        foreach (var (k, v) in o.Power ?? new()) Power[k] = Power.GetValueOrDefault(k) + v;
        foreach (var (k, v) in o.Background ?? new()) Background[k] = Background.GetValueOrDefault(k) + v;
        DriveTemp.Merge(o.DriveTemp);
        FanReversals += o.FanReversals;
        Holds.AddRange(o.Holds ?? new());
    }

    /// <summary>Part des mesures où une limite est atteinte (0 à 1).</summary>
    public double LimitShare(string limit) => Samples > 0 ? (double)Limits.GetValueOrDefault(limit) / Samples : 0;

    /// <summary>Changements de sens des ventilateurs par minute (sur le temps où leur vitesse est connue).</summary>
    [JsonIgnore] public double? FanReversalsPerMinute => FanAvg.N >= 150 && Samples > 0 ? FanReversals / (Seconds * FanAvg.N / Samples / 60) : null;

    /// <summary>Part du temps où le processeur (ou la carte graphique) a bridé (0 à 1).</summary>
    [JsonIgnore] public double CpuThrottleShare => Samples > 0 ? (double)CpuThrottled / Samples : 0;
    [JsonIgnore] public double GpuThrottleShare => Samples > 0 ? (double)GpuThrottled / Samples : 0;
}

/// <summary>Une journée : résumé par activité.</summary>
public sealed class UsageDay
{
    public string Date { get; set; }
    public Dictionary<string, ActivityStats> Activities { get; set; } = new();
    /// <summary>Source des températures du processeur pendant la journée (HWiNFO, LibreHardwareMonitor) : rien si aucune.</summary>
    public string SensorSource { get; set; }
}

/// <summary>Ce que l'utilisateur fait au moment d'une mesure.</summary>
public sealed record UsageContext(string ForegroundApp, bool UserIdle, bool Compiling, bool Video);

/// <summary>
/// Activités et résumés du comportement du PC en usage réel. Les activités s'écrivent avec des clés stables
/// (« app:World of Warcraft », « tag:compile »…) traduites seulement à l'affichage. Rien ne quitte le PC.
/// </summary>
public static class UsageWatch
{
    public const string Idle = "idle", Light = "light", Compile = "compile", Video = "video";

    /// <summary>Programmes de compilation : leur charge cumulée fait apparaître l'étiquette « Compilation ».</summary>
    public static readonly HashSet<string> BuildTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "msbuild", "dotnet", "vbcscompiler", "csc", "cl", "link", "clang", "clang++", "clang-cl", "lld-link", "gcc", "g++", "cc1", "cc1plus",
        "ld", "rustc", "cargo", "javac", "go", "ninja", "make", "mingw32-make", "cmake", "devenv", "tsc", "esbuild", "gradle", "kotlinc"
    };

    /// <summary>
    /// Clé d'activité : usage léger ou inactivité regroupés ; sinon l'application au premier plan, complétée des activités
    /// de fond (compilation, vidéo). Exemple : « app:World of Warcraft+compile+video ».
    /// </summary>
    public static string Classify(UsageContext c, UsageSample s)
    {
        bool busy = (s.CpuUsage ?? 0) >= 20 || (s.GpuUsage ?? 0) >= 20;
        var tags = new List<string>();
        if (c.Compiling) tags.Add(Compile);
        if (c.Video) tags.Add(Video);
        if (!busy && tags.Count == 0) return c.UserIdle ? Idle : Light;
        string main = c.UserIdle || string.IsNullOrWhiteSpace(c.ForegroundApp) ? null : "app:" + c.ForegroundApp.Trim();
        if (main == null && tags.Count == 0) return Light;
        return string.Join("+", new[] { main }.Concat(tags).Where(x => x != null));
    }

    /// <summary>Parties d'une clé : application (ou null) et étiquettes de fond.</summary>
    public static (string App, List<string> Tags) Parse(string key)
    {
        var parts = key.Split('+');
        string app = parts[0].StartsWith("app:") ? parts[0][4..] : null;
        var tags = parts.Where(p => !p.StartsWith("app:")).ToList();
        return (app, tags);
    }

    // ------------------------------------------------------------------ stockage (un fichier par jour, sur le PC)

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CentrePC", "Comportement");
    public const int KeepDays = 60;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static UsageDay Load(DateTime day, string folder = null)
    {
        var path = Path.Combine(folder ?? Folder, day.ToString("yyyy-MM-dd") + ".json");
        try { if (File.Exists(path)) return JsonSerializer.Deserialize<UsageDay>(ReadShared(path), Json) ?? new UsageDay { Date = day.ToString("yyyy-MM-dd") }; }
        catch (Exception ex) { Log.Info("Comportement : journée illisible, recommencée (" + ex.Message + ")"); }
        return new UsageDay { Date = day.ToString("yyyy-MM-dd") };
    }

    /// <summary>
    /// Lecture qui laisse la mesure écrire en même temps (remplacement du fichier, ajout à la frise) : sans ce partage, la
    /// lecture par l'écran bloquait l'écriture (« accès refusé ») et arrêtait la surveillance.
    /// </summary>
    internal static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs);
        return r.ReadToEnd();
    }

    public static void Save(UsageDay d, string folder = null)
    {
        var dir = folder ?? Folder;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, d.Date + ".json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(d, Json));
        for (int i = 0; ; i++)
            try { File.Move(tmp, path, true); return; }
            catch (Exception ex) when (i < 4 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }   // fichier lu au même moment : on réessaie
    }

    /// <summary>Résumé fusionné des derniers jours (aujourd'hui compris), par activité.</summary>
    public static Dictionary<string, ActivityStats> Period(DateTime today, int days, string folder = null)
    {
        var res = new Dictionary<string, ActivityStats>();
        for (int i = 0; i < days; i++)
            foreach (var (k, v) in Load(today.Date.AddDays(-i), folder).Activities)
            {
                if (!res.TryGetValue(k, out var a)) res[k] = a = new ActivityStats();
                a.Merge(v);
            }
        return res;
    }

    /// <summary>Les journées enregistrées des derniers jours (la plus récente d'abord), pour suivre une tendance.</summary>
    public static List<UsageDay> Days(DateTime today, int days, string folder = null)
    {
        var res = new List<UsageDay>();
        var dir = folder ?? Folder;
        for (int i = 0; i < days; i++)
        {
            var d = today.Date.AddDays(-i);
            if (File.Exists(Path.Combine(dir, d.ToString("yyyy-MM-dd") + ".json"))) res.Add(Load(d, folder));
        }
        return res;
    }

    /// <summary>Supprime les journées plus anciennes que la durée de conservation.</summary>
    public static void Prune(DateTime today, string folder = null)
    {
        var dir = folder ?? Folder;
        if (!Directory.Exists(dir)) return;
        // Résumés (« AAAA-MM-JJ.json ») et frises (« frise-AAAA-MM-JJ.csv »)
        foreach (var f in Directory.GetFiles(dir, "*.json").Concat(Directory.GetFiles(dir, "frise-*.csv")))
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f).Replace("frise-", ""), "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var d)
                && (today.Date - d).TotalDays > KeepDays)
                try { File.Delete(f); } catch { }
    }

    public static void DeleteAll(string folder = null)
    {
        var dir = folder ?? Folder;
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception ex) { Log.Info("Comportement : effacement incomplet (" + ex.Message + ")"); }
    }

    // ------------------------------------------------------------------ diagnostic d'une activité

    /// <summary>
    /// Phrase de diagnostic (clé de texte) selon les règles du plan : chauffe avec ventilation au maximum, ventilation trop
    /// lente, bridage sans chaleur (limite de puissance), point chaud de la carte graphique, ou rien à signaler.
    /// </summary>
    public static string Diagnose(ActivityStats a, double fanCeiling)
    {
        if (a.Samples < 30) return "Usage.Diag.TooShort";
        double cpuPeak = a.CpuTemp.Peak ?? 0, gpuPeak = a.GpuTemp.Peak ?? 0, hot = a.GpuHotspot.Peak ?? 0;
        bool cpuHot = cpuPeak >= 90, gpuHot = gpuPeak >= 85;
        double fanPeak = a.FanMax.Peak ?? 0;
        bool fansHigh = fanCeiling > 0 && fanPeak >= fanCeiling * 0.9;
        bool fansLow = fanCeiling > 0 && fanPeak > 0 && fanPeak < fanCeiling * 0.6;
        if (a.CpuThrottleShare >= 0.05 && cpuHot) return fansHigh ? "Usage.Diag.CoolingLimit" : fansLow ? "Usage.Diag.FansTooSlow" : "Usage.Diag.CpuThermal";
        if (a.CpuThrottleShare >= 0.05 && a.CpuTemp.N > 0 && cpuPeak < 80) return "Usage.Diag.PowerLimit";
        if (a.GpuThrottleShare >= 0.05 && gpuHot) return fansHigh ? "Usage.Diag.CoolingLimit" : "Usage.Diag.GpuThermal";
        if (gpuPeak > 0 && hot - gpuPeak >= 25) return "Usage.Diag.GpuHotspot";
        if ((cpuHot || gpuHot) && fansLow) return "Usage.Diag.FansTooSlow";
        if (cpuHot || gpuHot) return "Usage.Diag.Warm";
        if (a.CpuTemp.N == 0) return "Usage.Diag.NoCpuSensor";
        return "Usage.Diag.Fine";
    }

    /// <summary>Vitesse la plus haute vue tous jours confondus : sert de repère « ventilateurs au maximum ».</summary>
    public static double FanCeiling(IEnumerable<ActivityStats> all) => all.Select(a => a.FanMax.Peak ?? 0).DefaultIfEmpty(0).Max();
}
