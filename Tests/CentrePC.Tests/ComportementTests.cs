using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

/// <summary>Comportement du PC en usage réel : activités, résumés, diagnostic de la chauffe.</summary>
public class ComportementTests
{
    private static UsageSample S(double? cpuT = 60, double? gpuT = 65, double cpuU = 50, double gpuU = 50, double limit = 100, double? fan = 1000, bool gpuThr = false, double? hot = null) =>
        new(cpuT, gpuT, hot, cpuU, gpuU, limit, null, null, fan, fan, gpuThr);

    [Fact]
    public void Activite_reconnue_et_activites_de_fond_ajoutees()
    {
        Assert.Equal("app:World of Warcraft", UsageWatch.Classify(new("World of Warcraft", false, false, false), S()));
        Assert.Equal("app:World of Warcraft+compile+video", UsageWatch.Classify(new("World of Warcraft", false, true, true), S()));
        Assert.Equal(UsageWatch.Light, UsageWatch.Classify(new("Firefox", false, false, false), S(cpuU: 5, gpuU: 3)));
        Assert.Equal(UsageWatch.Idle, UsageWatch.Classify(new("Firefox", true, false, false), S(cpuU: 2, gpuU: 1)));
        Assert.Equal("compile", UsageWatch.Classify(new(null, true, true, false), S(cpuU: 80)));   // compilation laissée tourner
        var (app, tags) = UsageWatch.Parse("app:World of Warcraft+compile+video");
        Assert.Equal("World of Warcraft", app);
        Assert.Equal(new[] { "compile", "video" }, tags);
    }

    [Fact]
    public void Resume_moyenne_maximum_bridage_et_ventilation_par_temperature()
    {
        var a = new ActivityStats();
        a.Add(S(cpuT: 70, limit: 100, fan: 1000), 2);
        a.Add(S(cpuT: 90, limit: 80, fan: 1600), 2);
        a.Add(S(cpuT: null, limit: 100, fan: null), 2);    // capteur absent : non compté
        a.Add(S(cpuT: 300, limit: 100, fan: 900), 2);      // valeur absurde filtrée à la lecture (Plausible), ici comptée telle quelle
        Assert.Equal(8, a.Seconds);
        Assert.Equal(3, a.CpuTemp.N);
        Assert.Equal(300, a.CpuTemp.Peak);
        Assert.Equal(1, a.CpuThrottled);
        Assert.Equal(0.25, a.CpuThrottleShare);
        Assert.Null(UsageSample.Plausible(300));
        Assert.Null(UsageSample.Plausible(0));
        var b = new ActivityStats();
        b.Add(S(cpuT: 50, fan: 800), 2);
        a.Merge(b);
        Assert.Equal(4, a.CpuTemp.N);
        Assert.Equal(1000 + 1600 + 900 + 800, a.FanAvg.Sum);
        Assert.True(a.FanByTemp.ContainsKey(90));   // tranche de 2 °C de la plus chaude (90 °C processeur)
    }

    [Fact]
    public void Diagnostic_de_la_chauffe()
    {
        ActivityStats Run(Func<int, UsageSample> f) { var a = new ActivityStats(); for (int i = 0; i < 100; i++) a.Add(f(i), 2); return a; }
        Assert.Equal("Usage.Diag.TooShort", UsageWatch.Diagnose(new ActivityStats(), 2000));
        // Chaud, bridé, ventilateurs au maximum
        Assert.Equal("Usage.Diag.CoolingLimit", UsageWatch.Diagnose(Run(i => S(cpuT: 96, limit: i % 5 == 0 ? 70 : 100, fan: 2000)), 2000));
        // Chaud, bridé, ventilateurs lents
        Assert.Equal("Usage.Diag.FansTooSlow", UsageWatch.Diagnose(Run(i => S(cpuT: 95, limit: i % 5 == 0 ? 70 : 100, fan: 900)), 2000));
        // Bridé sans chaleur : limite de puissance
        Assert.Equal("Usage.Diag.PowerLimit", UsageWatch.Diagnose(Run(i => S(cpuT: 65, limit: 60, fan: 900)), 2000));
        // Point chaud de la carte graphique très au-dessus
        Assert.Equal("Usage.Diag.GpuHotspot", UsageWatch.Diagnose(Run(i => S(gpuT: 72, hot: 101)), 2000));
        Assert.Equal("Usage.Diag.Fine", UsageWatch.Diagnose(Run(i => S()), 2000));
        Assert.Equal("Usage.Diag.NoCpuSensor", UsageWatch.Diagnose(Run(i => S(cpuT: null)), 2000));
    }

    [Fact]
    public void Journees_enregistrees_fusionnees_et_anciennes_supprimees()
    {
        var dir = Path.Combine(Sandbox.Root, "Comportement-" + Guid.NewGuid().ToString("N")[..6]);
        var today = new DateTime(2026, 12, 21);
        for (int i = 0; i < 3; i++)
        {
            var d = new UsageDay { Date = today.AddDays(-i).ToString("yyyy-MM-dd") };
            var a = new ActivityStats();
            a.Add(S(cpuT: 60 + i), 2);
            d.Activities["app:Jeu"] = a;
            UsageWatch.Save(d, dir);
        }
        var old = new UsageDay { Date = today.AddDays(-61).ToString("yyyy-MM-dd") };
        UsageWatch.Save(old, dir);
        Assert.Equal(1, UsageWatch.Period(today, 1, dir)["app:Jeu"].Samples);
        var week = UsageWatch.Period(today, 7, dir)["app:Jeu"];
        Assert.Equal(3, week.Samples);
        Assert.Equal(62, week.CpuTemp.Peak);
        UsageWatch.Prune(today, dir);
        Assert.False(File.Exists(Path.Combine(dir, old.Date + ".json")));
        Assert.True(File.Exists(Path.Combine(dir, today.ToString("yyyy-MM-dd") + ".json")));
    }

    // ---------------------------------------------------------------- tenue en température

    /// <summary>Session simulée : une mesure toutes les 2 s pendant <paramref name="minutes"/>, température selon le temps (s).</summary>
    private static List<(double T, UsageSample S)> Session(double minutes, Func<double, double> temp, double fan = 1200, double start = 0)
    {
        var pts = new List<(double, UsageSample)>();
        for (double t = 0; t <= minutes * 60; t += 2) pts.Add((start + t, S(cpuT: temp(t), gpuT: 50, fan: fan)));
        return pts;
    }

    [Fact]
    public void Palier_et_temps_de_montee()
    {
        // 45 °C → 80 °C en 5 minutes, puis 80 °C pendant 15 minutes
        var h = UsageAnalysis.AnalyzeSession(Session(20, t => t < 300 ? 45 + 35 * t / 300 : 80));
        Assert.NotNull(h);
        Assert.Equal(80, h.Plateau.Value, 1);
        Assert.Equal(80, h.PlateauCpu.Value, 1);
        Assert.Equal(1200, h.PlateauFan.Value, 1);
        Assert.InRange(h.RiseSeconds.Value, 240, 320);
        Assert.True(h.Stable);
        Assert.False(h.StillRising);
        Assert.Equal(0, h.Spikes);
    }

    [Fact]
    public void Deja_chaud_pics_courts_et_montee_continue()
    {
        Assert.Null(UsageAnalysis.AnalyzeSession(Session(20, t => 80)).RiseSeconds);   // déjà chaud au départ
        Assert.Null(UsageAnalysis.AnalyzeSession(Session(8, t => 80)));                 // moins de 10 minutes
        // 70 °C avec trois pics de 20 s à 80 °C
        var spikes = UsageAnalysis.AnalyzeSession(Session(20, t => (t >= 300 && t < 320) || (t >= 600 && t < 620) || (t >= 900 && t < 920) ? 80 : 70));
        Assert.Equal(3, spikes.Spikes);
        Assert.Equal(70, spikes.Plateau.Value, 1);
        // Monte sans s'arrêter : 50 → 90 °C
        Assert.True(UsageAnalysis.AnalyzeSession(Session(20, t => 50 + 40 * t / 1200)).StillRising);
    }

    [Fact]
    public void Sessions_decoupees_courte_interruption_gardee_et_retour_au_calme()
    {
        var tracker = new HoldTracker();
        var found = new List<(string Key, HoldRecord Hold)>();
        var busy = S(cpuT: 80, gpuT: 50, cpuU: 60);
        double t = 0;
        for (; t < 400; t += 2) found.AddRange(tracker.Add(t, "app:Jeu", busy, "2026-12-21"));
        for (; t < 420; t += 2) found.AddRange(tracker.Add(t, UsageWatch.Light, busy, "2026-12-21"));   // 20 s ailleurs : même session
        for (; t < 700; t += 2) found.AddRange(tracker.Add(t, "app:Jeu", busy, "2026-12-21"));
        Assert.Empty(found);
        // Fin du jeu : la température redescend de 10 °C au bout de 40 s
        double end = t - 2;
        for (; t < end + 100; t += 2) found.AddRange(tracker.Add(t, UsageWatch.Idle, S(cpuT: t - end >= 40 ? 68 : 78, gpuT: 40, cpuU: 2, gpuU: 1), "2026-12-21"));
        var (key, hold) = Assert.Single(found);
        Assert.Equal("app:Jeu", key);
        Assert.Equal("2026-12-21", hold.Day);
        Assert.Equal(80, hold.Plateau.Value, 1);
        Assert.InRange(hold.CooldownSeconds.Value, 40, 42);
        // Un trou dans les mesures (veille) termine la session
        var t2 = new HoldTracker();
        for (double u = 0; u < 700; u += 2) t2.Add(u, "app:Jeu", busy, "d");
        Assert.Single(t2.Add(800, "app:Jeu", busy, "d"));
        Assert.Empty(t2.Flush("d"));   // la nouvelle session est trop courte
    }

    private static ActivityStats WithHolds(params HoldRecord[] holds)
    {
        var a = new ActivityStats();
        for (int i = 0; i < 200; i++) a.Add(S(), 2);
        a.Holds.AddRange(holds);
        return a;
    }

    private static HoldRecord Hold(double cpu, double fan = 1200, double? rise = 200, double throttle = 0, int spikes = 0) =>
        new() { Seconds = 1200, Plateau = cpu, PlateauCpu = cpu, PlateauGpu = 60, PlateauFan = fan, RiseSeconds = rise, ThrottleShare = throttle, Spikes = spikes, Stable = true };

    [Fact]
    public void Constat_de_tenue_et_sens_du_reglage()
    {
        Assert.Equal("Usage.Hold.NeedLonger", UsageAnalysis.Assess(WithHolds(), 2000).Advice);
        var hot = UsageAnalysis.Assess(WithHolds(Hold(90), Hold(92)), 2000);
        Assert.Equal("Usage.Hold.Raise", hot.Advice);
        Assert.Equal("cpu", hot.Limiting);
        Assert.Equal(-6, hot.Margin.Value, 1);
        Assert.Equal("Usage.Hold.CoolingLimit", UsageAnalysis.Assess(WithHolds(Hold(90, fan: 1950)), 2000).Advice);
        var cool = UsageAnalysis.Assess(WithHolds(Hold(70), Hold(72), Hold(71)), 2000);
        Assert.Equal("Usage.Hold.Lower", cool.Advice);
        Assert.Equal(3, cool.Sessions);
        Assert.Equal(71, cool.Plateau.Value, 1);
        Assert.Equal("Usage.Hold.Balanced", UsageAnalysis.Assess(WithHolds(Hold(80)), 2000).Advice);
        Assert.Equal("Usage.Hold.Raise", UsageAnalysis.Assess(WithHolds(Hold(75, throttle: 0.2)), 2000).Advice);   // bridé : à relever
        Assert.True(UsageAnalysis.Assess(WithHolds(Hold(75, spikes: 6)), 2000).Peaky);
        Assert.True(UsageAnalysis.Assess(WithHolds(Hold(80, rise: null), Hold(80, rise: null)), 2000).WarmStart);
    }

    [Fact]
    public void Pompage_des_ventilateurs()
    {
        var a = new ActivityStats();
        foreach (var f in new[] { 1000, 1100, 1200, 1250, 1100, 1050, 1000, 1200, 1210, 1205 }) a.Add(S(fan: f), 2);
        Assert.Equal(2, a.FanReversals);   // monte, redescend, remonte (les petits écarts sont ignorés)
        var b = new ActivityStats();
        for (int i = 0; i < 300; i++) b.Add(S(fan: i % 20 < 10 ? 1000 : 1300), 2);   // va-et-vient toutes les 20 s
        Assert.True(b.FanReversalsPerMinute >= 2);
        Assert.True(UsageAnalysis.Assess(b, 2000).Pumping);
    }

    // ---------------------------------------------------------------- goulots d'étranglement

    private static UsageSample L(double cpu = 30, double gpu = 50, double? core = 60, double? mem = 50, double? reads = 0, double? disk = 10,
                                 double? queue = 0, double? drivers = 1, double? vram = 40) =>
        new(70, 65, null, cpu, gpu, 100, null, null, 1000, 1000, false, core, mem, reads, disk, queue, 1e6, 1e6, drivers, vram);

    [Fact]
    public void Goulots_qui_durent_seulement()
    {
        Assert.True(L(cpu: 20, gpu: 50, core: 100).CpuThreadBound);
        Assert.False(L(cpu: 20, gpu: 97, core: 100).CpuThreadBound);   // la carte graphique est à fond : c'est elle qui limite
        Assert.True(L(gpu: 97).GpuBound);
        Assert.True(L(mem: 92, reads: 300).MemPaging);
        Assert.False(L(mem: 60, reads: 300).MemPaging);                 // lectures sans manque de mémoire : chargement de fichiers
        Assert.True(L(disk: 99, queue: 4).DiskSaturated);
        Assert.False(L(disk: 99, queue: 0.5).DiskSaturated);
        Assert.True(L(vram: 98).VramFull);
        Assert.True(L(drivers: 22).DriverLatencyHigh);

        var a = new ActivityStats();
        for (int i = 0; i < 100; i++) a.Add(i < 40 ? L(cpu: 20, gpu: 50, core: 100) : i < 45 ? L(disk: 99, queue: 4) : L(), 2);
        var limits = UsageAnalysis.Bottlenecks(a);
        Assert.Equal(UsageAnalysis.CpuThread, Assert.Single(limits).Limit);   // 5 % de disque saturé : un pic, pas un goulot
        Assert.Equal(0.4, limits[0].Share, 3);
        Assert.Empty(UsageAnalysis.Bottlenecks(new ActivityStats()));
    }

    [Fact]
    public void Activite_superposee_comparee_a_l_activite_seule()
    {
        Assert.Equal("app:WoW", UsageAnalysis.BaseOf("app:WoW+compile+video"));
        Assert.Null(UsageAnalysis.BaseOf("app:WoW"));
        Assert.Null(UsageAnalysis.BaseOf("compile"));
        var alone = WithHolds(Hold(74));
        var both = WithHolds(Hold(81));
        for (int i = 0; i < 100; i++) both.Add(L(disk: 99, queue: 4), 2);
        var o = UsageAnalysis.Overlay(both, alone, 2000).Value;
        Assert.Equal(7, o.PlateauDelta.Value, 1);
        Assert.Contains(UsageAnalysis.DiskSaturated, o.NewLimits);
        Assert.Null(UsageAnalysis.Overlay(both, new ActivityStats(), 2000));
    }

    [Fact]
    public void Tendance_du_palier_corrigee_de_la_piece()
    {
        var today = new DateTime(2026, 12, 21);
        UsageDay Day(int ago, double plateau, double idle, double fan = 1200)
        {
            var d = new UsageDay { Date = today.AddDays(-ago).ToString("yyyy-MM-dd") };
            var rest = new ActivityStats();
            for (int i = 0; i < 40; i++) rest.Add(S(cpuT: idle, gpuT: idle - 5, cpuU: 2, gpuU: 1), 2);
            d.Activities[UsageWatch.Idle] = rest;
            d.Activities["app:Jeu"] = WithHolds(Hold(plateau, fan));
            return d;
        }
        var days = new[] { Day(1, 84, 35), Day(3, 85, 36), Day(5, 84, 35), Day(30, 76, 34), Day(35, 77, 35), Day(40, 76, 34) };
        Assert.Equal(7, UsageAnalysis.DustTrend(days, "app:Jeu", today).Value, 1);
        // Même hausse, mais la pièce est plus chaude d'autant : rien à signaler
        var summer = new[] { Day(1, 84, 42), Day(3, 85, 43), Day(5, 84, 42), Day(30, 76, 34), Day(35, 77, 35), Day(40, 76, 34) };
        Assert.True(UsageAnalysis.DustTrend(summer, "app:Jeu", today) < 1);
        // Ventilateurs plus lents aujourd'hui : pas comparable
        var slower = new[] { Day(1, 84, 35, 900), Day(3, 85, 36, 900), Day(5, 84, 35, 900), Day(30, 76, 34), Day(35, 77, 35), Day(40, 76, 34) };
        Assert.Null(UsageAnalysis.DustTrend(slower, "app:Jeu", today));
        Assert.Null(UsageAnalysis.DustTrend(days.Take(3), "app:Jeu", today));   // pas assez de recul
    }

    [Fact]
    public void Contexte_d_alimentation_et_enregistrement()
    {
        var a = new ActivityStats();
        for (int i = 0; i < 40; i++) { a.Add(S(), 2); a.AddPower(i < 30 ? "ac|balanced|efficiency" : "ac|balanced|balanced"); }
        Assert.Equal("Usage.Power.Saver", UsageAnalysis.PowerHint(a));
        var b = new ActivityStats();
        for (int i = 0; i < 40; i++) { b.Add(S(), 2); b.AddPower("battery|balanced|balanced"); }
        Assert.Equal("Usage.Power.Battery", UsageAnalysis.PowerHint(b));
        Assert.Equal(("battery|balanced|balanced", 1.0), UsageAnalysis.MainPower(b));

        // Tout est gardé et relu : goulots, alimentation, sessions
        b.Holds.Add(Hold(80));
        b.Add(L(cpu: 20, gpu: 50, core: 100), 2);
        var dir = Path.Combine(Sandbox.Root, "Comportement-" + Guid.NewGuid().ToString("N")[..6]);
        UsageWatch.Save(new UsageDay { Date = "2026-12-21", Activities = { ["app:Jeu"] = b } }, dir);
        var back = UsageWatch.Load(new DateTime(2026, 12, 21), dir).Activities["app:Jeu"];
        Assert.Equal(40, back.Power["battery|balanced|balanced"]);
        Assert.Equal(1, back.Limits[UsageAnalysis.CpuThread]);
        Assert.Equal(80, Assert.Single(back.Holds).Plateau);
        Assert.Equal(100, back.CpuMaxCore.Peak);
        var merged = new ActivityStats();
        merged.Merge(back); merged.Merge(back);
        Assert.Equal(2, merged.Holds.Count);
        Assert.Equal(80, merged.Power["battery|balanced|balanced"]);
        Assert.Single(UsageWatch.Days(new DateTime(2026, 12, 21), 5, dir));
    }

    // ---------------------------------------------------------------- frise et réponse mesurée

    [Fact]
    public void Frise_points_de_10_secondes()
    {
        var w = new TimelineWriter();
        var t = new DateTime(2026, 12, 21, 20, 0, 0);
        Assert.Null(w.Add(t, "app:A", S(cpuT: 60, fan: 1000)));
        Assert.Null(w.Add(t.AddSeconds(2), "app:A", S(cpuT: 62, fan: 1100)));
        Assert.Null(w.Add(t.AddSeconds(4), UsageWatch.Light, S(cpuT: 64, fan: 1200)));
        Assert.Null(w.Add(t.AddSeconds(6), UsageWatch.Light, S(cpuT: 66, fan: 1300, limit: 80)));
        var p = w.Add(t.AddSeconds(8), "app:A", S(cpuT: 68, fan: 1400));
        Assert.NotNull(p);
        Assert.Equal("app:A", p.Key);
        Assert.Equal(64, p.CpuTemp.Value, 3);
        Assert.Equal(1200, p.FanAvg.Value, 3);
        Assert.Equal(1400, p.FanMax);
        Assert.True(p.Throttled);
        // Un trou de plus de 30 secondes recommence la fenêtre
        w.Add(t.AddSeconds(10), "app:A", S());
        Assert.Null(w.Add(t.AddSeconds(50), "app:A", S()));
        Assert.Null(w.Flush());
        // Écrit puis relu à l'identique (au dixième près)
        var back = UsageTimeline.Parse(t.Date, UsageTimeline.Format(p));
        Assert.Equal(p.Time, back.Time);
        Assert.Equal("app:A", back.Key);
        Assert.Equal(64, back.CpuTemp);
        Assert.True(back.Throttled);
        Assert.Null(UsageTimeline.Parse(t.Date, "pas une ligne"));
    }

    private static readonly DateTime Day0 = new(2026, 12, 21, 18, 0, 0);

    /// <summary>Une suite de points de 10 s pour un usage, à partir de <paramref name="start"/> minutes.</summary>
    private static IEnumerable<TimelinePoint> Use(string key, double start, double minutes, double cpuT, double power, double fan, Func<double, double> temp = null) =>
        Enumerable.Range(0, (int)(minutes * 6)).Select(i => new TimelinePoint(Day0.AddMinutes(start).AddSeconds(i * 10), key,
            temp != null ? temp(i * 10) : cpuT, 50, fan, fan, 50, 40, power, 80, false));

    /// <summary>Repos (35 °C, 10 W), jeu A (65 °C, 50 W, 900 tr/min), jeu B (70 °C, 70 W, 1 100 tr/min), compilation (80 °C, 110 W, 1 500 tr/min).</summary>
    private static List<TimelinePoint> TypicalDay() =>
        Use(UsageWatch.Idle, 0, 6, 35, 10, 600)
            .Concat(Use("app:A", 6, 10, 65, 50, 900))
            .Concat(Use("app:B", 16, 10, 70, 70, 1100))
            .Concat(Use("compile", 26, 10, 80, 110, 1500))
            .Concat(Use("app:Leger", 36, 4, 40, 20, 600)).ToList();

    [Fact]
    public void Points_stables_et_resistance_du_refroidissement()
    {
        var day = TypicalDay();
        var steady = ThermalResponse.Steady(day);
        Assert.Equal(3 + 5 + 5 + 5 + 2, steady.Count);
        Assert.Equal((35.0, 10.0), ThermalResponse.Reference(steady));
        // Température qui bouge de plus de 2 °C en 2 minutes : pas stable
        Assert.Empty(ThermalResponse.Steady(Use("app:A", 0, 4, 0, 50, 900, t => 60 + (t % 40) / 10).ToList()));

        var curve = ThermalResponse.Curve(new[] { day });
        Assert.Equal(new[] { 800.0, 1000, 1400 }, curve.Select(r => r.Fan));
        Assert.Equal(0.75, curve[0].R, 3);           // (65 - 35) / (50 - 10)
        Assert.Equal(35.0 / 60, curve[1].R, 3);
        Assert.Equal(0.45, curve[2].R, 3);
        Assert.Null(ThermalResponse.UselessAbove(curve));
        var flat = new List<Resistance> { new(800, 0.75, 3), new(1000, 0.6, 3), new(1200, 0.595, 3), new(1400, 0.59, 3) };
        Assert.Equal(1000, ThermalResponse.UselessAbove(flat));
    }

    [Fact]
    public void Ventilation_suffisante_par_usage()
    {
        var days = new List<List<TimelinePoint>> { TypicalDay() };
        var curve = ThermalResponse.Curve(days);
        var compile = ThermalResponse.ForUsage("compile", days, curve);
        Assert.Equal("ok", compile.Need);                         // 45 °C pour 100 W : 0,45 °C/W, atteint vers 1 500 tr/min
        Assert.Equal(1500, compile.NeededFan);
        Assert.Equal(110, compile.CpuPower);
        Assert.Equal(1500, compile.Fan);
        var a = ThermalResponse.ForUsage("app:A", days, curve);
        Assert.Equal("lowest", a.Need);                           // la vitesse la plus basse mesurée suffit déjà
        Assert.Equal(900, a.NeededFan);
        Assert.Equal("above", ThermalResponse.ForUsage("compile", days, curve, target: 70).Need);
        Assert.Equal("light", ThermalResponse.ForUsage("app:Leger", days, curve).Need);
        Assert.Equal("unknown", ThermalResponse.ForUsage("app:Inconnu", days, curve).Need);
        Assert.Equal("unknown", ThermalResponse.ForUsage("compile", days, new List<Resistance>()).Need);
    }

    [Fact]
    public void Inertie_de_la_montee()
    {
        // 40 °C → 80 °C avec une constante de temps de 2 minutes
        var run = Use("app:A", 0, 10, 0, 60, 1000, t => 80 - 40 * Math.Exp(-t / 120)).ToList();
        Assert.InRange(ThermalResponse.Tau("app:A", new[] { run }).Value, 1.8, 2.2);
        Assert.Null(ThermalResponse.Tau("app:A", new[] { Use("app:A", 0, 10, 60, 60, 1000).ToList() }));   // pas de montée
    }

    [Fact]
    public void Frise_enregistree_par_jour_et_supprimee_avec_les_resumes()
    {
        var dir = Path.Combine(Sandbox.Root, "Frise-" + Guid.NewGuid().ToString("N")[..6]);
        foreach (var p in TypicalDay().Take(40)) UsageTimeline.Append(p, dir);
        var today = Day0.Date;
        Assert.Equal(40, UsageTimeline.Load(today, dir).Count);
        Assert.Single(UsageTimeline.Sessions(UsageTimeline.Load(today, dir)));
        Assert.Equal(new[] { today }, UsageTimeline.DaysWithData(today, 5, dir));
        var old = new TimelinePoint(today.AddDays(-61).AddHours(12), "app:A", 60, null, null, null, null, null, null, null, false);
        UsageTimeline.Append(old, dir);
        UsageWatch.Prune(today, dir);
        Assert.False(File.Exists(UsageTimeline.PathFor(old.Time, dir)));
        Assert.True(File.Exists(UsageTimeline.PathFor(today, dir)));
    }

    // ---------------------------------------------------------------- courbe proposée

    [Fact]
    public void Courbe_proposee_fixee_par_les_usages()
    {
        var days = new List<List<TimelinePoint>> { TypicalDay() };
        var curve = ThermalResponse.Curve(days);
        var plan = FanPlan.Build(curve, days, new[] { UsageWatch.Idle, "app:A", "app:B", "compile", "app:Leger" }, 2000);
        Assert.Null(plan.Missing);
        Assert.Equal(80, plan.Target);
        Assert.Equal(new[] { (35.0, 600.0, UsageWatch.Idle), (65, 900, "app:A"), (80, 1500, "compile"), (85, 2000, "safety"), (90, 2000, "safety") },
                     plan.Points.Select(p => (p.Temp, p.Rpm, p.Key)));
        Assert.Equal(new[] { 30, 45, 75, 100, 100 }, plan.Points.Select(p => FanPlan.Percent(p.Rpm, plan.Ceiling)));
        Assert.False(plan.CoolingShort);
        // Jamais décroissante, jamais sous la vitesse la plus basse mesurée
        Assert.True(plan.Points.Zip(plan.Points.Skip(1)).All(x => x.Second.Rpm >= x.First.Rpm && x.Second.Temp > x.First.Temp));
        // Plus frais demandé (objectif 74 °C) : la compilation n'y arrive à aucune vitesse mesurée
        var cooler = FanPlan.Build(curve, days, new[] { "app:A", "compile" }, 2000, targetOffset: -6);
        Assert.Equal(74, cooler.Target);
        Assert.True(cooler.CoolingShort);
        Assert.Contains(cooler.Points, p => p.Key == "compile" && p.Rpm == 2000);
        // Données manquantes
        Assert.Equal("Usage.Plan.NeedCurve", FanPlan.Build(new List<Resistance>(), days, new[] { "app:A" }, 2000).Missing);
        var noRest = new List<List<TimelinePoint>> { TypicalDay().Where(p => p.Key != UsageWatch.Idle).ToList() };
        Assert.Equal("Usage.Plan.NeedRest", FanPlan.Build(curve, noRest, new[] { "app:A" }, 2000).Missing);
        Assert.Equal("Usage.Plan.NeedUsages", FanPlan.Build(curve, days, new[] { "app:Leger" }, 2000).Missing);
    }

    [Fact]
    public void Ressenti_avant_apres_et_marque_de_carte_mere()
    {
        var s = new FanPlanSettings();
        s.Feel(tooNoisy: true); s.Feel(tooNoisy: true);
        Assert.Equal(FanPlanSettings.MaxOffset, s.TargetOffset);   // 85 °C au plus
        for (int i = 0; i < 6; i++) s.Feel(tooNoisy: false);
        Assert.Equal(FanPlanSettings.MinOffset, s.TargetOffset);
        var dir = Path.Combine(Sandbox.Root, "Reglage-" + Guid.NewGuid().ToString("N")[..6]);
        s.AppliedOn = "2026-12-20";
        s.Save(dir);
        Assert.Equal("2026-12-20", FanPlanSettings.Load(dir).AppliedOn);
        Assert.Equal(0, FanPlanSettings.Load(Path.Combine(dir, "absent")).TargetOffset);

        UsageDay D(string date, double plateau, double fan) => new() { Date = date, Activities = { ["app:Jeu"] = WithHolds(Hold(plateau, fan)) } };
        var days = new[] { D("2026-12-18", 76, 1450), D("2026-12-19", 78, 1450), D("2026-12-20", 79, 1100), D("2026-12-21", 79, 1150) };
        var ba = FanPlan.BeforeAfter(days, "app:Jeu", new DateTime(2026, 12, 20)).Value;
        Assert.Equal(77, ba.PlateauBefore, 3);
        Assert.Equal(1450, ba.FanBefore, 3);
        Assert.Equal(79, ba.PlateauAfter, 3);
        Assert.Equal(1125, ba.FanAfter, 3);
        Assert.Null(FanPlan.BeforeAfter(days, "app:Jeu", new DateTime(2026, 12, 25)));

        Assert.Equal("asus", FanPlan.BoardFamily("ASUSTeK COMPUTER INC."));
        Assert.Equal("msi", FanPlan.BoardFamily("Micro-Star International Co., Ltd."));
        Assert.Equal("gigabyte", FanPlan.BoardFamily("Gigabyte Technology Co., Ltd."));
        Assert.Equal("asrock", FanPlan.BoardFamily("ASRock"));
        Assert.Equal("other", FanPlan.BoardFamily(null));
    }

    // ---------------------------------------------------------------- tâches de fond, SSD, réglages de Windows

    private static UsageSample Bg(string[] tasks = null, double? drive = null, double gpu = 50, double? core = 60) =>
        new(70, 65, null, 30, gpu, 100, null, null, 1000, 1000, false, core, 50, 0, 10, 0, 1e6, 1e6, 1, 40, tasks, drive);

    [Fact]
    public void Taches_de_fond_et_SSD_chaud()
    {
        Assert.True(UsageSample.BackgroundActive((30, 0)));
        Assert.True(UsageSample.BackgroundActive((0, 8e6)));
        Assert.False(UsageSample.BackgroundActive((10, 1e6)));
        Assert.True(Bg(drive: 74).SsdHot);
        Assert.False(Bg(drive: 55).SsdHot);

        var a = new ActivityStats();
        for (int i = 0; i < 100; i++)
            a.Add(Bg(tasks: i < 10 ? new[] { UsageAnalysis.BgAntivirus } : i < 12 ? new[] { UsageAnalysis.BgSync } : null, drive: i < 8 ? 72 : 50), 2);
        Assert.Equal((UsageAnalysis.BgAntivirus, 0.1), Assert.Single(UsageAnalysis.BackgroundTasks(a)));   // 2 % de synchronisation : ignoré
        Assert.Contains(UsageAnalysis.Bottlenecks(a), l => l.Limit == UsageAnalysis.SsdHot);
        Assert.Equal(72, a.DriveTemp.Peak);
        var m = new ActivityStats(); m.Merge(a); m.Merge(a);
        Assert.Equal(20, m.Background[UsageAnalysis.BgAntivirus]);
    }

    [Fact]
    public void Reglages_de_Windows_tires_des_mesures()
    {
        ActivityStats Act(Func<int, UsageSample> f, string power = "ac|balanced|balanced")
        {
            var a = new ActivityStats();
            for (int i = 0; i < 200; i++) { a.Add(f(i), 2); a.AddPower(power); }
            return a;
        }
        var acts = new Dictionary<string, ActivityStats>
        {
            ["app:Jeu"] = Act(i => Bg(gpu: 98, tasks: i < 20 ? new[] { UsageAnalysis.BgUpdates } : null)),
            ["compile"] = Act(i => Bg(), "ac|balanced|efficiency"),
            [UsageWatch.Idle] = Act(i => Bg(tasks: new[] { UsageAnalysis.BgAntivirus }))   // au repos : sans importance
        };
        var advice = WindowsTuning.Advise(acts, gameMode: false);
        Assert.Contains(advice, t => t.Text == "Usage.Tune.Power" && t.Activity == "compile" && t.Target == WindowsTuning.PowerPage);
        Assert.Contains(advice, t => t.Text == "Usage.Tune.GameMode" && t.Activity == "app:Jeu");
        Assert.Contains(advice, t => t.Text == "Usage.Tune.Updates" && t.Activity == "app:Jeu");
        Assert.DoesNotContain(advice, t => t.Text == "Usage.Tune.Antivirus");
        Assert.DoesNotContain(WindowsTuning.Advise(acts, gameMode: null), t => t.Text == "Usage.Tune.GameMode");   // réglage d'origine : actif
    }
}
