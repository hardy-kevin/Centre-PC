using System.Globalization;

namespace CentrePC.Core;

/// <summary>Un point de la frise : la moyenne de 10 secondes de mesures, avec l'activité la plus présente.</summary>
public sealed record TimelinePoint(
    DateTime Time, string Key, double? CpuTemp, double? GpuTemp, double? FanAvg, double? FanMax, double? CpuUsage, double? GpuUsage,
    double? CpuPower, double? GpuPower, bool Throttled)
{
    public double? Hottest => CpuTemp is double c ? (GpuTemp is double g ? Math.Max(c, g) : c) : GpuTemp;
}

/// <summary>Regroupe les mesures (toutes les 2 secondes) en points de 10 secondes.</summary>
public sealed class TimelineWriter
{
    public const double Step = 10, MaxGap = 30;
    private readonly List<(string Key, UsageSample S)> _buffer = new();
    private DateTime _start, _last;

    /// <summary>Ajoute une mesure ; rend un point quand 10 secondes sont réunies. Un trou (veille) recommence la fenêtre.</summary>
    public TimelinePoint Add(DateTime now, string key, UsageSample s)
    {
        if (_buffer.Count > 0 && (now - _last).TotalSeconds > MaxGap) _buffer.Clear();
        if (_buffer.Count == 0) _start = now;
        _last = now;
        _buffer.Add((key, s));
        return (now - _start).TotalSeconds >= Step - 2 ? Emit(now) : null;
    }

    /// <summary>Fin de la surveillance : les mesures restantes forment un dernier point s'il y en a au moins deux.</summary>
    public TimelinePoint Flush() => _buffer.Count >= 2 ? Emit(_last) : null;

    private TimelinePoint Emit(DateTime time)
    {
        static double? Avg(IEnumerable<double?> v)
        {
            var x = v.Where(d => d.HasValue).Select(d => d.Value).ToList();
            return x.Count > 0 ? x.Average() : null;
        }
        var b = _buffer.ToList();
        _buffer.Clear();
        // Activité la plus présente (à égalité : la plus récente)
        var key = b.Select((x, i) => (x.Key, i)).GroupBy(x => x.Key).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(x => x.i)).First().Key;
        return new TimelinePoint(time, key, Avg(b.Select(x => x.S.CpuTemp)), Avg(b.Select(x => x.S.GpuTemp)), Avg(b.Select(x => x.S.FanAvgRpm)),
            b.Select(x => x.S.FanMaxRpm).Where(v => v.HasValue).Select(v => v.Value).DefaultIfEmpty(double.NaN).Max() is var m && !double.IsNaN(m) ? m : null,
            Avg(b.Select(x => x.S.CpuUsage)), Avg(b.Select(x => x.S.GpuUsage)), Avg(b.Select(x => x.S.CpuPowerW)), Avg(b.Select(x => x.S.GpuPowerW)),
            b.Any(x => x.S.CpuThrottled || x.S.GpuThrottled));
    }
}

/// <summary>Frise du comportement : un fichier par jour (« frise-AAAA-MM-JJ.csv »), sur le PC seulement.</summary>
public static class UsageTimeline
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string PathFor(DateTime day, string folder = null) => Path.Combine(folder ?? UsageWatch.Folder, "frise-" + day.ToString("yyyy-MM-dd") + ".csv");

    public static string Format(TimelinePoint p)
    {
        static string F(double? v) => v is double x ? Math.Round(x, 1).ToString(Inv) : "";
        return string.Join(";", p.Time.ToString("HH:mm:ss", Inv), (p.Key ?? "").Replace(';', ',').Replace('\n', ' '), F(p.CpuTemp), F(p.GpuTemp), F(p.FanAvg), F(p.FanMax),
            F(p.CpuUsage), F(p.GpuUsage), F(p.CpuPower), F(p.GpuPower), p.Throttled ? "1" : "0");
    }

    public static TimelinePoint Parse(DateTime day, string line)
    {
        var f = line.Split(';');
        if (f.Length < 11 || !TimeSpan.TryParseExact(f[0], @"hh\:mm\:ss", Inv, out var t)) return null;
        static double? N(string s) => double.TryParse(s, NumberStyles.Float, Inv, out var v) ? v : null;
        return new TimelinePoint(day.Date + t, f[1], N(f[2]), N(f[3]), N(f[4]), N(f[5]), N(f[6]), N(f[7]), N(f[8]), N(f[9]), f[10] == "1");
    }

    public static void Append(TimelinePoint p, string folder = null)
    {
        var dir = folder ?? UsageWatch.Folder;
        Directory.CreateDirectory(dir);
        using var fs = new FileStream(PathFor(p.Time, folder), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        using var w = new StreamWriter(fs);
        w.Write(Format(p) + "\n");
    }

    private static readonly Dictionary<string, (DateTime Stamp, List<TimelinePoint> Points)> Cache = new();

    /// <summary>Points d'une journée, dans l'ordre (lus une seule fois tant que le fichier ne change pas).</summary>
    public static List<TimelinePoint> Load(DateTime day, string folder = null)
    {
        var path = PathFor(day, folder);
        try
        {
            if (!File.Exists(path)) return new();
            var stamp = File.GetLastWriteTimeUtc(path);
            lock (Cache)
                if (Cache.TryGetValue(path, out var c) && c.Stamp == stamp) return c.Points;
            var pts = UsageWatch.ReadShared(path).Split('\n').Select(l => Parse(day, l.TrimEnd('\r'))).Where(p => p != null).OrderBy(p => p.Time).ToList();
            lock (Cache) Cache[path] = (stamp, pts);
            return pts;
        }
        catch (Exception ex) { Log.Info("Comportement : frise illisible (" + ex.Message + ")"); return new(); }
    }

    /// <summary>Jours qui ont une frise, du plus récent au plus ancien.</summary>
    public static List<DateTime> DaysWithData(DateTime today, int days, string folder = null) =>
        Enumerable.Range(0, days).Select(i => today.Date.AddDays(-i)).Where(d => File.Exists(PathFor(d, folder))).ToList();

    /// <summary>Périodes de surveillance continues (moins d'une minute sans point), quelle que soit l'activité.</summary>
    public static List<List<TimelinePoint>> Sessions(IReadOnlyList<TimelinePoint> pts, double gap = 60)
    {
        var res = new List<List<TimelinePoint>>();
        foreach (var p in pts)
        {
            if (res.Count == 0 || (p.Time - res[^1][^1].Time).TotalSeconds > gap) res.Add(new());
            res[^1].Add(p);
        }
        return res;
    }

    /// <summary>Suites de points de la même activité, sans trou de plus de 30 secondes.</summary>
    public static List<List<TimelinePoint>> Runs(IReadOnlyList<TimelinePoint> pts)
    {
        var res = new List<List<TimelinePoint>>();
        foreach (var p in pts)
        {
            if (res.Count == 0 || res[^1][^1].Key != p.Key || (p.Time - res[^1][^1].Time).TotalSeconds > TimelineWriter.MaxGap) res.Add(new());
            res[^1].Add(p);
        }
        return res;
    }
}

/// <summary>Point de fonctionnement stable : 2 minutes de la même activité sans que la température du processeur bouge de plus de 2 °C.</summary>
public sealed record OperatingPoint(string Key, DateTime Time, double CpuTemp, double CpuPower, double Fan, double? CpuUsage, double? GpuPower, double? GpuUsage);

/// <summary>Résistance thermique du refroidissement du processeur (°C par watt) pour une tranche de vitesse des ventilateurs.</summary>
public sealed record Resistance(double Fan, double R, int Count);

/// <summary>Réponse mesurée d'un usage : ce qu'il demande, son inertie, et la ventilation qui suffit pour rester sous l'objectif.</summary>
public sealed record UsageResponse(
    int Points, double? CpuPower, double? CpuUsage, double? GpuPower, double? GpuUsage, double? CpuTemp, double? Fan, double? TauMinutes,
    double? NeededFan, string Need);

/// <summary>
/// Réponse thermique tirée de la frise. Avec une courbe de ventilation fixe, la vitesse des ventilateurs dépend de la
/// température : on ne peut donc pas lire « l'effet » des ventilateurs en comparant température et vitesse. On mesure à la
/// place ce qui ne dépend que du refroidissement : l'élévation de température par watt dissipé (résistance thermique), pour
/// chaque vitesse rencontrée. Comme chaque usage chauffe différemment, les usages donnent des points à des vitesses
/// différentes ; on en déduit la vitesse qui suffit à un usage pour rester sous l'objectif.
/// </summary>
public static class ThermalResponse
{
    public const int Window = 12;                 // 12 points de 10 s = 2 minutes
    public const double Stable = 2, MinDeltaPower = 15, FanBin = 200, Target = 80;   // objectif : 85 °C moins 5 °C de marge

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

    /// <summary>Points stables d'une journée : fenêtres de 2 minutes qui se suivent sans se chevaucher, dans chaque suite d'une même activité.</summary>
    public static List<OperatingPoint> Steady(IReadOnlyList<TimelinePoint> day)
    {
        var res = new List<OperatingPoint>();
        foreach (var run in UsageTimeline.Runs(day))
            for (int i = 0; i + Window <= run.Count; i += Window)
            {
                var w = run.GetRange(i, Window);
                if (w.Any(p => p.CpuTemp == null || p.CpuPower == null || p.FanAvg == null)) continue;
                if (w.Max(p => p.CpuTemp.Value) - w.Min(p => p.CpuTemp.Value) > Stable) continue;
                res.Add(new OperatingPoint(w[0].Key, w[Window / 2].Time, Median(w.Select(p => p.CpuTemp.Value)), Median(w.Select(p => p.CpuPower.Value)),
                    Median(w.Select(p => p.FanAvg.Value)), MedianOrNull(w.Select(p => p.CpuUsage)), MedianOrNull(w.Select(p => p.GpuPower)), MedianOrNull(w.Select(p => p.GpuUsage))));
            }
        return res;
    }

    /// <summary>Repère du jour : PC au repos ou en usage léger (température et puissance médianes), s'il y a au moins 2 points stables.</summary>
    public static (double Temp, double Power)? Reference(IEnumerable<OperatingPoint> steady)
    {
        var rest = steady.Where(p => !HoldTracker.IsBusy(p.Key)).ToList();
        return rest.Count >= 2 ? (Median(rest.Select(p => p.CpuTemp)), Median(rest.Select(p => p.CpuPower))) : null;
    }

    /// <summary>Résistance de chaque point chargé (°C au-dessus du repos par watt en plus), avec son jour de repère.</summary>
    public static List<(OperatingPoint Point, double R, double RefTemp, double RefPower)> Loaded(IEnumerable<IReadOnlyList<TimelinePoint>> days)
    {
        var res = new List<(OperatingPoint, double, double, double)>();
        foreach (var day in days)
        {
            var steady = Steady(day);
            if (Reference(steady) is not { } reference) continue;
            var (tRef, pRef) = reference;
            foreach (var p in steady.Where(p => HoldTracker.IsBusy(p.Key)))
            {
                double dp = p.CpuPower - pRef;
                if (dp >= MinDeltaPower && p.CpuTemp > tRef) res.Add((p, (p.CpuTemp - tRef) / dp, tRef, pRef));
            }
        }
        return res;
    }

    /// <summary>Résistance par tranche de 200 tr/min (médiane, au moins 3 points), de la plus lente à la plus rapide.</summary>
    public static List<Resistance> Curve(IEnumerable<IReadOnlyList<TimelinePoint>> days) =>
        Loaded(days).GroupBy(x => Math.Floor(x.Point.Fan / FanBin) * FanBin).Where(g => g.Count() >= 3)
                    .Select(g => new Resistance(g.Key, Median(g.Select(x => x.R)), g.Count())).OrderBy(r => r.Fan).ToList();

    /// <summary>
    /// Vitesse au-delà de laquelle accélérer ne refroidit presque plus : chaque tranche plus rapide gagne moins de 2 % de
    /// résistance. Null si la courbe n'a pas au moins 3 tranches.
    /// </summary>
    public static double? UselessAbove(List<Resistance> curve)
    {
        if (curve.Count < 3) return null;
        for (int i = 0; i + 1 < curve.Count; i++)
            if (curve.Skip(i + 1).All(r => r.R >= curve[i].R * 0.98)) return curve[i].Fan;
        return null;
    }

    /// <summary>
    /// Réponse d'un usage : « unknown » (pas assez de mesures), « light » (il chauffe à peine le processeur : la ventilation
    /// la plus basse suffit), « lowest » (la plus basse vitesse mesurée suffit déjà : peut-être moins), « ok » (vitesse
    /// suffisante trouvée), « above » (plus que tout ce qui a été mesuré).
    /// </summary>
    public static UsageResponse ForUsage(string key, IReadOnlyList<IReadOnlyList<TimelinePoint>> days, List<Resistance> curve, double target = Target)
    {
        var mine = new List<OperatingPoint>();
        var needs = new List<double>();
        bool light = false;
        foreach (var day in days)
        {
            var steady = Steady(day);
            var own = steady.Where(p => p.Key == key).ToList();
            mine.AddRange(own);
            if (Reference(steady) is not { } reference) continue;
            var (tRef, pRef) = reference;
            foreach (var p in own)
            {
                double dp = p.CpuPower - pRef;
                if (dp < MinDeltaPower) { light = true; continue; }
                needs.Add((target - tRef) / dp);
            }
        }
        double? tau = Tau(key, days);
        if (mine.Count == 0) return new UsageResponse(0, null, null, null, null, null, null, tau, null, "unknown");
        double? fan = Median(mine.Select(p => p.Fan));
        string need; double? needed = null;
        if (needs.Count == 0) need = light ? "light" : "unknown";
        else if (curve.Count == 0) need = "unknown";
        else
        {
            double rNeed = Median(needs);
            var ok = curve.Where(r => r.R <= rNeed).OrderBy(r => r.Fan).FirstOrDefault();
            if (ok == null) need = "above";
            else { needed = ok.Fan + FanBin / 2; need = ok == curve[0] ? "lowest" : "ok"; }
        }
        return new UsageResponse(mine.Count, Median(mine.Select(p => p.CpuPower)), MedianOrNull(mine.Select(p => p.CpuUsage)),
            MedianOrNull(mine.Select(p => p.GpuPower)), MedianOrNull(mine.Select(p => p.GpuUsage)), Median(mine.Select(p => p.CpuTemp)), fan, tau, needed, need);
    }

    /// <summary>
    /// Inertie : temps pour faire 63 % de la montée de température au début d'une suite de l'usage (au moins une minute de
    /// points et 8 °C de montée). Médiane, en minutes.
    /// </summary>
    public static double? Tau(string key, IEnumerable<IReadOnlyList<TimelinePoint>> days)
    {
        var taus = new List<double>();
        foreach (var day in days)
            foreach (var run in UsageTimeline.Runs(day).Where(r => r[0].Key == key && r.Count >= 6))
            {
                var temps = run.Where(p => p.CpuTemp.HasValue).ToList();
                if (temps.Count < 6) continue;
                double t0 = temps[0].CpuTemp.Value, end = Median(temps.Skip(temps.Count * 2 / 3).Select(p => p.CpuTemp.Value));
                if (end - t0 < 8) continue;
                var reach = temps.FirstOrDefault(p => p.CpuTemp >= t0 + 0.63 * (end - t0));
                if (reach != null) taus.Add((reach.Time - temps[0].Time).TotalMinutes);
            }
        return taus.Count > 0 ? Median(taus) : null;
    }
}
