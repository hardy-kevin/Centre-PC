using System.Runtime.InteropServices;

namespace CentrePC.Core;

/// <summary>
/// Tenue en température d'une session continue (au moins 10 minutes de la même activité) : où la température se stabilise,
/// en combien de temps, à quelle vitesse de ventilation, avec ou sans pics, et le retour au calme ensuite.
/// </summary>
public sealed class HoldRecord
{
    public string Day { get; set; }
    public double Seconds { get; set; }
    /// <summary>Temps pour atteindre le palier ; null si l'activité a commencé déjà chaude.</summary>
    public double? RiseSeconds { get; set; }
    /// <summary>La température tient (moins de 6 °C d'écart sur la fin de la session).</summary>
    public bool Stable { get; set; }
    /// <summary>La température montait encore en fin de session.</summary>
    public bool StillRising { get; set; }
    /// <summary>Palier : médiane de la température la plus chaude (processeur ou carte graphique) une fois montée.</summary>
    public double? Plateau { get; set; }
    public double? PlateauCpu { get; set; }
    public double? PlateauGpu { get; set; }
    public double? PlateauFan { get; set; }
    public double? PeakAfter { get; set; }
    /// <summary>Pics courts (moins d'une minute) d'au moins 5 °C au-dessus du palier.</summary>
    public int Spikes { get; set; }
    public double ThrottleShare { get; set; }
    /// <summary>Temps pour redescendre de 10 °C sous le palier une fois l'activité finie (null : pas mesuré).</summary>
    public double? CooldownSeconds { get; set; }
    /// <summary>Début et fin de la session (secondes depuis le début de la surveillance) : pour l'outil de vérification.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public double StartT { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double EndT { get; set; }
}

/// <summary>
/// Découpe les mesures en sessions continues d'une même activité et calcule leur tenue en température. Une activité
/// interrompue moins d'une minute (passage sur une autre fenêtre) continue la même session ; un trou dans les mesures
/// (veille, pause) la termine.
/// </summary>
public sealed class HoldTracker
{
    public const double MinSeconds = 600, Grace = 60, Gap = 30, CooldownLimit = 900;
    private string _key;
    private List<(double T, UsageSample S)> _points = new();
    private readonly List<(double T, string Key, UsageSample S)> _other = new();
    private double _lastT = double.NaN;
    private HoldRecord _cooling;
    private double _coolStart, _coolFrom;

    public static bool IsBusy(string key) => key != UsageWatch.Idle && key != UsageWatch.Light;

    /// <summary>Ajoute une mesure ; rend les sessions terminées (activité, résultat).</summary>
    public List<(string Key, HoldRecord Hold)> Add(double t, string key, UsageSample s, string day)
    {
        var done = new List<(string, HoldRecord)>();
        if (_key != null && !double.IsNaN(_lastT) && t - _lastT > Gap) Close(done, day);
        _lastT = t;
        Cool(t, key, s);
        if (_key == key)
        {
            _points.Add((t, s));
            _other.Clear();
        }
        else if (_key != null)
        {
            _other.Add((t, key, s));
            if (t - _other[0].T >= Grace) Close(done, day);
        }
        if (_key == null && IsBusy(key))
        {
            _key = key;
            _points = new() { (t, s) };
            _other.Clear();
        }
        return done;
    }

    /// <summary>Fin de la surveillance : la session en cours est close si elle est assez longue.</summary>
    public List<(string Key, HoldRecord Hold)> Flush(string day)
    {
        var done = new List<(string, HoldRecord)>();
        if (_key != null) Close(done, day);
        _cooling = null;
        return done;
    }

    private void Close(List<(string, HoldRecord)> done, string day)
    {
        var rec = UsageAnalysis.AnalyzeSession(_points);
        var tail = _other.ToList();
        if (rec != null)
        {
            rec.Day = day;
            rec.StartT = _points[0].T; rec.EndT = _points[^1].T;
            done.Add((_key, rec));
            if (rec.Plateau is double p)
            {
                _cooling = rec; _coolStart = _points[^1].T; _coolFrom = p;
                foreach (var (t, k, s) in tail) Cool(t, k, s);
            }
        }
        _key = null;
        _points = new();
        _other.Clear();
    }

    /// <summary>Retour au calme : temps pour perdre 10 °C, tant qu'aucune autre activité chargée ne commence.</summary>
    private void Cool(double t, string key, UsageSample s)
    {
        if (_cooling == null) return;
        if (IsBusy(key) || t - _coolStart > CooldownLimit) { _cooling = null; return; }
        if (s.Hottest is double h && h <= _coolFrom - 10) { _cooling.CooldownSeconds = t - _coolStart; _cooling = null; }
    }
}

/// <summary>Constat de tenue en température d'une activité, et ce qu'il dit de la courbe de ventilation.</summary>
public sealed record HoldAssessment(
    int Sessions, double? Plateau, double? PlateauCpu, double? PlateauGpu, double? Fan, double? RiseMinutes, bool WarmStart, bool StillRising,
    bool Peaky, double? CooldownMinutes, string Limiting, double? Margin, double ThrottleShare, string Advice, bool Pumping);

/// <summary>Analyses du comportement en usage réel : tenue en température, goulots, superposition, tendance, alimentation.</summary>
public static class UsageAnalysis
{
    public const string GpuBound = "gpu", CpuThread = "cputhread", CpuAll = "cpuall", MemPaging = "paging", VramFull = "vram",
                        DiskSaturated = "disk", DriverLatency = "drivers", SsdHot = "ssdhot";
    public const string BgUpdates = "updates", BgAntivirus = "antivirus", BgIndexing = "indexing", BgSync = "sync";
    public const double CpuTarget = 85, GpuTarget = 80;

    // ------------------------------------------------------------------ une session

    private static double Median(IEnumerable<double> values)
    {
        var v = values.OrderBy(x => x).ToList();
        if (v.Count == 0) return double.NaN;
        return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }

    private static double? MedianOrNull(IEnumerable<double?> values)
    {
        var v = values.Where(x => x.HasValue).Select(x => x.Value).ToList();
        return v.Count > 0 ? Median(v) : null;
    }

    /// <summary>
    /// Tenue en température d'une session : moyenne glissante sur une minute, niveau final (médiane des 40 % de fin),
    /// palier atteint quand la moyenne glissante arrive à 2 °C du niveau final, puis médianes après ce point.
    /// Null si la session dure moins de 10 minutes ou si la température est inconnue.
    /// </summary>
    public static HoldRecord AnalyzeSession(IReadOnlyList<(double T, UsageSample S)> points)
    {
        if (points == null || points.Count < 2) return null;
        double t0 = points[0].T, duration = points[^1].T - t0;
        if (duration < HoldTracker.MinSeconds) return null;
        var pts = points.Where(p => p.S.Hottest.HasValue).ToList();
        if (pts.Count < 30 || pts.Count < points.Count * 0.8) return null;

        var smooth = new double[pts.Count];
        for (int i = 0, lo = 0, hi = 0; i < pts.Count; i++)
        {
            while (pts[lo].T < pts[i].T - 30) lo++;
            while (hi + 1 < pts.Count && pts[hi + 1].T <= pts[i].T + 30) hi++;
            double sum = 0;
            for (int j = lo; j <= hi; j++) sum += pts[j].S.Hottest.Value;
            smooth[i] = sum / (hi - lo + 1);
        }
        int tail = pts.FindIndex(p => p.T >= t0 + duration * 0.6);
        if (tail < 0) return null;
        double level = Median(pts.Skip(tail).Select(p => p.S.Hottest.Value));
        double tailMin = smooth.Skip(tail).Min(), tailMax = smooth.Skip(tail).Max();

        var rec = new HoldRecord
        {
            Seconds = duration,
            Stable = tailMax - tailMin <= 6,
            StillRising = smooth[^1] - smooth[tail] >= 4
        };
        int from = 0;
        if (smooth[0] < level - 3)
        {
            from = Array.FindIndex(smooth, v => v >= level - 2);
            if (from < 0) from = tail;
            rec.RiseSeconds = pts[from].T - t0;
        }
        var after = pts.Skip(from).ToList();
        rec.Plateau = Median(after.Select(p => p.S.Hottest.Value));
        rec.PlateauCpu = MedianOrNull(after.Select(p => p.S.CpuTemp));
        rec.PlateauGpu = MedianOrNull(after.Select(p => p.S.GpuTemp));
        rec.PlateauFan = MedianOrNull(after.Select(p => p.S.FanAvgRpm));
        rec.PeakAfter = after.Max(p => p.S.Hottest.Value);
        rec.ThrottleShare = after.Count(p => p.S.CpuThrottled || p.S.GpuThrottled) / (double)after.Count;

        // Pics courts au-dessus du palier
        double? runStart = null;
        for (int i = 0; i < after.Count; i++)
        {
            bool high = after[i].S.Hottest.Value >= rec.Plateau + 5;
            if (high && runStart == null) runStart = after[i].T;
            if ((!high || i == after.Count - 1) && runStart is double rs)
            {
                double end = high ? after[i].T : after[i - 1].T;
                if (end - rs <= 60) rec.Spikes++;
                runStart = null;
            }
        }
        return rec;
    }

    // ------------------------------------------------------------------ constat d'une activité

    /// <summary>
    /// Constat de tenue en température sur toutes les sessions d'une activité, et le sens du réglage de la courbe :
    /// « Usage.Hold.NeedLonger » (pas de session assez longue), « Usage.Hold.CoolingLimit » (chaud alors que les ventilateurs
    /// sont au maximum : la courbe n'y peut rien), « Usage.Hold.Raise » (à accélérer avant le palier), « Usage.Hold.Lower »
    /// (marge : peut tourner moins vite), « Usage.Hold.Balanced ».
    /// </summary>
    public static HoldAssessment Assess(ActivityStats a, double fanCeiling, double cpuTarget = CpuTarget, double gpuTarget = GpuTarget)
    {
        var holds = a.Holds?.Where(h => h.Plateau.HasValue).ToList() ?? new();
        double? perMin = a.FanReversalsPerMinute;
        bool pumping = perMin >= 2;
        if (holds.Count == 0)
            return new HoldAssessment(0, null, null, null, null, null, false, false, false, null, null, null, 0, "Usage.Hold.NeedLonger", pumping);

        double plateau = Median(holds.Select(h => h.Plateau.Value));
        double? cpu = MedianOrNull(holds.Select(h => h.PlateauCpu)), gpu = MedianOrNull(holds.Select(h => h.PlateauGpu));
        double? fan = MedianOrNull(holds.Select(h => h.PlateauFan));
        var rises = holds.Where(h => h.RiseSeconds.HasValue).Select(h => h.RiseSeconds.Value).ToList();
        double? rise = rises.Count > 0 ? Median(rises) / 60 : null;
        bool warm = rises.Count * 2 < holds.Count;
        bool rising = holds.Count(h => h.StillRising) * 2 > holds.Count;
        double minutes = holds.Sum(h => h.Seconds) / 60;
        bool peaky = minutes > 0 && holds.Sum(h => h.Spikes) / (minutes / 10) >= 2;
        var cools = holds.Where(h => h.CooldownSeconds.HasValue).Select(h => h.CooldownSeconds.Value).ToList();
        double? cool = cools.Count > 0 ? Median(cools) / 60 : null;
        double throttle = holds.Average(h => h.ThrottleShare);

        double? cpuMargin = cpu.HasValue ? cpuTarget - cpu : null, gpuMargin = gpu.HasValue ? gpuTarget - gpu : null;
        string limiting = cpuMargin == null && gpuMargin == null ? null
                        : gpuMargin == null || (cpuMargin != null && cpuMargin <= gpuMargin) ? "cpu" : "gpu";
        double? margin = limiting == "cpu" ? cpuMargin : limiting == "gpu" ? gpuMargin : null;

        bool fansHigh = fanCeiling > 0 && fan >= fanCeiling * 0.9;
        string advice;
        if (throttle >= 0.05 || margin < 0 || rising) advice = fansHigh ? "Usage.Hold.CoolingLimit" : "Usage.Hold.Raise";
        else if (margin >= 8 && fan.HasValue) advice = "Usage.Hold.Lower";
        else advice = "Usage.Hold.Balanced";
        return new HoldAssessment(holds.Count, plateau, cpu, gpu, fan, rise, warm, rising, peaky, cool, limiting, margin, throttle, advice, pumping);
    }

    // ------------------------------------------------------------------ goulots d'étranglement

    /// <summary>Part du temps minimale pour qu'une limite compte : elle doit durer, un pic ne suffit pas.</summary>
    public static double Threshold(string limit) => limit switch
    {
        GpuBound or CpuThread or CpuAll => 0.2,
        DriverLatency or SsdHot => 0.05,
        _ => 0.1
    };

    /// <summary>Ce qui limite l'activité (de la plus fréquente à la moins fréquente), avec la part du temps.</summary>
    public static List<(string Limit, double Share)> Bottlenecks(ActivityStats a)
    {
        if (a.Samples < 30) return new();
        return new[] { GpuBound, CpuThread, CpuAll, MemPaging, VramFull, DiskSaturated, DriverLatency, SsdHot }
            .Select(l => (l, a.LimitShare(l))).Where(x => x.Item2 >= Threshold(x.l)).OrderByDescending(x => x.Item2).ToList();
    }

    /// <summary>Tâches de fond de Windows pendant l'activité, présentes au moins 3 % du temps (de la plus fréquente à la moins fréquente).</summary>
    public static List<(string Task, double Share)> BackgroundTasks(ActivityStats a)
    {
        if (a.Samples < 30 || a.Background == null) return new();
        return a.Background.Select(kv => (kv.Key, (double)kv.Value / a.Samples)).Where(x => x.Item2 >= 0.03).OrderByDescending(x => x.Item2).ToList();
    }

    // ------------------------------------------------------------------ activités superposées

    /// <summary>Activité seule correspondant à une activité superposée (« app:WoW+compile » → « app:WoW »), sinon null.</summary>
    public static string BaseOf(string key)
    {
        var (app, tags) = UsageWatch.Parse(key);
        return app != null && tags.Count > 0 ? "app:" + app : null;
    }

    /// <summary>
    /// Ce que l'activité de fond ajoute à l'activité seule : écart de palier (°C) et goulots qui n'apparaissent qu'ensemble.
    /// Null si l'une des deux n'a pas assez de mesures.
    /// </summary>
    public static (double? PlateauDelta, List<string> NewLimits)? Overlay(ActivityStats combined, ActivityStats alone, double fanCeiling)
    {
        if (combined == null || alone == null || combined.Samples < 30 || alone.Samples < 30) return null;
        var c = Assess(combined, fanCeiling); var b = Assess(alone, fanCeiling);
        double? delta = c.Plateau.HasValue && b.Plateau.HasValue ? c.Plateau - b.Plateau : null;
        var before = Bottlenecks(alone).Select(x => x.Limit).ToHashSet();
        var added = Bottlenecks(combined).Select(x => x.Limit).Where(l => !before.Contains(l)).ToList();
        return (delta, added);
    }

    // ------------------------------------------------------------------ tendance (poussière)

    /// <summary>Température au repos d'une journée : repère de la température de la pièce.</summary>
    public static double? IdleReference(UsageDay d)
    {
        foreach (var k in new[] { UsageWatch.Idle, UsageWatch.Light })
            if (d.Activities.TryGetValue(k, out var a) && a.Samples >= 30)
            {
                double? c = a.CpuTemp.Avg, g = a.GpuTemp.Avg;
                if (c.HasValue || g.HasValue) return Math.Max(c ?? double.MinValue, g ?? double.MinValue);
            }
        return null;
    }

    /// <summary>
    /// Hausse du palier d'une activité au fil des semaines, à ventilation au moins égale et corrigée de la température de la
    /// pièce (écart avec le repos du même jour) : sessions des 10 derniers jours contre celles d'il y a plus de 21 jours,
    /// au moins 3 de chaque côté. Null si pas assez de recul. Une hausse de 5 °C ou plus évoque la poussière.
    /// </summary>
    public static double? DustTrend(IEnumerable<UsageDay> days, string key, DateTime today)
    {
        var recent = new List<(double Delta, double? Fan)>();
        var old = new List<(double Delta, double? Fan)>();
        foreach (var d in days)
        {
            if (!DateTime.TryParseExact(d.Date, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var date)) continue;
            if (!d.Activities.TryGetValue(key, out var a) || a.Holds == null) continue;
            var idle = IdleReference(d);
            if (idle == null) continue;
            double age = (today.Date - date).TotalDays;
            var list = age <= 10 ? recent : age > 21 ? old : null;
            if (list == null) continue;
            foreach (var h in a.Holds.Where(h => h.Plateau.HasValue)) list.Add((h.Plateau.Value - idle.Value, h.PlateauFan));
        }
        if (recent.Count < 3 || old.Count < 3) return null;
        var fr = recent.Where(x => x.Fan.HasValue).Select(x => x.Fan.Value).ToList();
        var fo = old.Where(x => x.Fan.HasValue).Select(x => x.Fan.Value).ToList();
        if (fr.Count > 0 && fo.Count > 0 && Median(fr) < Median(fo) * 0.95) return null;   // ventilateurs plus lents : pas comparable
        return Median(recent.Select(x => x.Delta)) - Median(old.Select(x => x.Delta));
    }

    // ------------------------------------------------------------------ alimentation

    /// <summary>Contexte le plus fréquent d'une activité et sa part du temps.</summary>
    public static (string Context, double Share)? MainPower(ActivityStats a)
    {
        if (a.Power == null || a.Power.Count == 0) return null;
        long total = a.Power.Values.Sum();
        var top = a.Power.OrderByDescending(kv => kv.Value).First();
        return (top.Key, total > 0 ? (double)top.Value / total : 0);
    }

    /// <summary>Activité chargée faite surtout en économie d'énergie ou sur batterie : performances bridées par réglage.</summary>
    public static string PowerHint(ActivityStats a)
    {
        if (a.Power == null || a.Power.Count == 0 || a.Samples < 30) return null;
        long total = a.Power.Values.Sum();
        double Share(Func<string, bool> f) => (double)a.Power.Where(kv => f(kv.Key)).Sum(kv => kv.Value) / total;
        if (Share(k => k.Split('|') is var p && p.Length == 3 && (p[1] == "saver" || p[2] == "efficiency")) >= 0.5) return "Usage.Power.Saver";
        if (Share(k => k.StartsWith("battery|")) >= 0.5) return "Usage.Power.Battery";
        return null;
    }
}

/// <summary>Contexte d'alimentation : secteur ou batterie, mode de gestion de l'alimentation et mode d'alimentation de Windows.</summary>
public static class PowerContext
{
    private static readonly Dictionary<Guid, string> Plans = new()
    {
        [new Guid("381b4222-f694-41f0-9685-ff5bb260df2e")] = "balanced",
        [new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c")] = "high",
        [new Guid("a1841308-3541-4fab-bc81-f71556f20b4a")] = "saver",
        [new Guid("e9a42b02-d5df-448d-aa00-03f14749eb61")] = "ultimate"
    };
    private static readonly Dictionary<Guid, string> Overlays = new()
    {
        [new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a")] = "efficiency",
        [Guid.Empty] = "balanced",
        [new Guid("3af9b8d9-7c97-431d-ad78-34a8bfea439f")] = "balanced",
        [new Guid("ded574b5-45a0-4f42-8737-46345c09c238")] = "performance"
    };

    /// <summary>« ac|balanced|performance » : source, mode de gestion (connu ou « other »), mode d'alimentation.</summary>
    public static string Current()
    {
        try
        {
            string source = "unknown";
            if (GetSystemPowerStatus(out var st))
                source = (st.BatteryFlag & 128) != 0 || st.ACLineStatus == 1 ? "ac" : st.ACLineStatus == 0 ? "battery" : "unknown";
            string plan = "other";
            if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) == 0 && ptr != IntPtr.Zero)
            {
                var g = Marshal.PtrToStructure<Guid>(ptr);
                LocalFree(ptr);
                plan = Plans.GetValueOrDefault(g, "other");
            }
            string overlay = "none";
            try { if (PowerGetEffectiveOverlayScheme(out var o) == 0) overlay = Overlays.GetValueOrDefault(o, "none"); } catch { }
            return $"{source}|{plan}|{overlay}";
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out POWER_STATUS status);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
}
