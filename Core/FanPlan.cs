using System.Text.Json;

namespace CentrePC.Core;

/// <summary>Un point de la courbe proposée : température, vitesse, et ce qui le fixe (un usage, le repos ou la sécurité).</summary>
public sealed record CurvePoint(double Temp, double Rpm, string Key);

/// <summary>Courbe de ventilation proposée pour le processeur, ou la raison pour laquelle elle ne peut pas encore l'être.</summary>
public sealed record FanPlanResult(List<CurvePoint> Points, double Target, double Ceiling, bool SlowReaction, bool CoolingShort, string Missing);

/// <summary>Choix de l'utilisateur pour la courbe : ressenti (objectif décalé) et date où il a appliqué la courbe.</summary>
public sealed class FanPlanSettings
{
    /// <summary>Décalage de l'objectif en °C : positif = « trop bruyant » (plus chaud accepté), négatif = « plus frais ».</summary>
    public int TargetOffset { get; set; }
    /// <summary>Jour où l'utilisateur a dit avoir appliqué la courbe (« AAAA-MM-JJ »), pour comparer avant / après.</summary>
    public string AppliedOn { get; set; }

    public const int MinOffset = -10, MaxOffset = 5, Step = 3;

    public static string PathIn(string folder) => Path.Combine(folder ?? UsageWatch.Folder, "reglage.json");

    public static FanPlanSettings Load(string folder = null)
    {
        try { var p = PathIn(folder); if (File.Exists(p)) return JsonSerializer.Deserialize<FanPlanSettings>(File.ReadAllText(p)) ?? new(); }
        catch (Exception ex) { Log.Info("Comportement : réglage illisible (" + ex.Message + ")"); }
        return new();
    }

    public void Save(string folder = null)
    {
        var p = PathIn(folder);
        Directory.CreateDirectory(Path.GetDirectoryName(p));
        File.WriteAllText(p + ".tmp", JsonSerializer.Serialize(this));
        File.Move(p + ".tmp", p, true);
    }

    /// <summary>Ressenti : « trop bruyant » accepte 3 °C de plus (jusqu'à l'objectif de 85 °C), « plus frais » en retire 3.</summary>
    public void Feel(bool tooNoisy) => TargetOffset = Math.Clamp(TargetOffset + (tooNoisy ? Step : -Step), MinOffset, MaxOffset);
}

/// <summary>
/// Courbe de ventilation du processeur calculée sur les usages réels. Pour chaque usage, la vitesse qui suffit à rester
/// sous l'objectif (réponse mesurée) donne un point : la température où l'usage se stabilise à cette vitesse. La courbe
/// passe par ces points (jamais décroissante), part de la vitesse du repos et finit à la vitesse la plus haute vue au-delà de
/// 85 °C, puis au maximum à 90 °C. Elle ne descend jamais sous la vitesse la plus basse mesurée.
/// </summary>
public static class FanPlan
{
    public const double Safety = 85, Critical = 90, Merge = 2;

    private static double Median(IEnumerable<double> values)
    {
        var v = values.OrderBy(x => x).ToList();
        if (v.Count == 0) return double.NaN;
        return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }

    /// <summary>Repère moyen du repos sur toutes les journées (température, puissance, vitesse des ventilateurs).</summary>
    public static (double Temp, double Power, double Fan)? Rest(IEnumerable<IReadOnlyList<TimelinePoint>> days)
    {
        var refs = new List<(double T, double P)>();
        var fans = new List<double>();
        foreach (var d in days)
        {
            var steady = ThermalResponse.Steady(d);
            if (ThermalResponse.Reference(steady) is { } r) refs.Add(r);
            fans.AddRange(steady.Where(p => !HoldTracker.IsBusy(p.Key)).Select(p => p.Fan));
        }
        if (refs.Count == 0 || fans.Count == 0) return null;
        return (Median(refs.Select(r => r.T)), Median(refs.Select(r => r.P)), Median(fans));
    }

    public static FanPlanResult Build(List<Resistance> curve, IReadOnlyList<IReadOnlyList<TimelinePoint>> days, IEnumerable<string> usages,
                                      double fanCeiling, int targetOffset = 0, bool slowReaction = false)
    {
        double target = Math.Clamp(ThermalResponse.Target + targetOffset, ThermalResponse.Target + FanPlanSettings.MinOffset, Safety);
        double ceiling = Math.Max(fanCeiling, curve.Count > 0 ? curve[^1].Fan + ThermalResponse.FanBin : 0);
        if (curve.Count < 2) return new FanPlanResult(new(), target, ceiling, slowReaction, false, "Usage.Plan.NeedCurve");
        if (Rest(days) is not { } rest) return new FanPlanResult(new(), target, ceiling, slowReaction, false, "Usage.Plan.NeedRest");

        var points = new List<CurvePoint>();
        bool short_ = false;
        foreach (var key in usages.Where(HoldTracker.IsBusy).Distinct())
        {
            var r = ThermalResponse.ForUsage(key, days, curve, target);
            if (r.CpuPower is not double p) continue;
            double dp = p - rest.Power;
            if (r.Need is "ok" or "lowest" && r.NeededFan is double f)
            {
                var bin = curve.First(c => c.Fan + ThermalResponse.FanBin / 2 == f);
                points.Add(new CurvePoint(Math.Round(rest.Temp + bin.R * dp), f, key));
            }
            else if (r.Need == "above")
            {
                short_ = true;
                points.Add(new CurvePoint(Math.Round(target), ceiling, key));
            }
        }
        if (points.Count == 0) return new FanPlanResult(new(), target, ceiling, slowReaction, false, "Usage.Plan.NeedUsages");

        // Repos, puis les usages, puis la sécurité
        double floor = Math.Min(rest.Fan, points.Min(x => x.Rpm));   // jamais sous la vitesse la plus basse mesurée
        points.Add(new CurvePoint(Math.Round(rest.Temp), floor, UsageWatch.Idle));
        points.Add(new CurvePoint(Safety, ceiling, "safety"));
        points.Add(new CurvePoint(Critical, ceiling, "safety"));

        // Jamais décroissante ; points à moins de 2 °C fusionnés (la vitesse la plus haute l'emporte)
        var sorted = points.OrderBy(x => x.Temp).ThenByDescending(x => x.Rpm).ToList();
        var res = new List<CurvePoint>();
        foreach (var x in sorted)
        {
            var pt = x with { Rpm = Math.Max(floor, Math.Max(x.Rpm, res.Count > 0 ? res[^1].Rpm : 0)) };
            if (res.Count > 0 && pt.Temp - res[^1].Temp < Merge && pt.Temp < Safety)
            {
                if (pt.Rpm > res[^1].Rpm || (pt.Rpm == res[^1].Rpm && res[^1].Key == UsageWatch.Idle && pt.Key != UsageWatch.Idle)) res[^1] = pt with { Temp = res[^1].Temp };
                continue;
            }
            if (res.Count > 0 && pt.Rpm == res[^1].Rpm && pt.Key != "safety" && res[^1].Key != UsageWatch.Idle) continue;   // palier inutile
            res.Add(pt);
        }
        return new FanPlanResult(res, target, ceiling, slowReaction, short_, null);
    }

    /// <summary>Pourcentage de la vitesse la plus haute vue, arrondi à 5 % (les BIOS demandent souvent un pourcentage).</summary>
    public static int Percent(double rpm, double ceiling) => ceiling > 0 ? (int)Math.Clamp(Math.Round(rpm / ceiling * 20) * 5, 5, 100) : 100;

    /// <summary>
    /// Avant / après l'application de la courbe pour un usage : palier et vitesse médians des sessions de 10 minutes ou plus
    /// d'avant ce jour et à partir de ce jour. Null s'il manque des sessions d'un côté.
    /// </summary>
    public static (double PlateauBefore, double FanBefore, double PlateauAfter, double FanAfter)? BeforeAfter(IEnumerable<UsageDay> days, string key, DateTime applied)
    {
        var before = new List<HoldRecord>();
        var after = new List<HoldRecord>();
        foreach (var d in days)
        {
            if (!DateTime.TryParseExact(d.Date, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var date)) continue;
            if (!d.Activities.TryGetValue(key, out var a) || a.Holds == null) continue;
            (date < applied.Date ? before : after).AddRange(a.Holds.Where(h => h.Plateau.HasValue && h.PlateauFan.HasValue));
        }
        if (before.Count == 0 || after.Count == 0) return null;
        return (Median(before.Select(h => h.Plateau.Value)), Median(before.Select(h => h.PlateauFan.Value)),
                Median(after.Select(h => h.Plateau.Value)), Median(after.Select(h => h.PlateauFan.Value)));
    }

    /// <summary>Marque de la carte mère ramenée aux guides connus : « asus », « msi », « gigabyte », « asrock », sinon « other ».</summary>
    public static string BoardFamily(string manufacturer)
    {
        var m = (manufacturer ?? "").ToLowerInvariant();
        if (m.Contains("asus")) return "asus";
        if (m.Contains("micro-star") || m.Contains("msi")) return "msi";
        if (m.Contains("gigabyte") || m.Contains("aorus")) return "gigabyte";
        if (m.Contains("asrock")) return "asrock";
        return "other";
    }
}
