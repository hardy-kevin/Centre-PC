using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Comportement du PC en usage réel : mesure toutes les 2 secondes pendant la surveillance lancée par l'utilisateur (jusqu'à
/// « Arrêter » ou la fermeture de Centre PC), rattachée à
/// l'activité en cours (application au premier plan, compilation, vidéo), résumée par jour et par activité. Sert ensuite
/// au diagnostic de la chauffe et au calcul des courbes de ventilation. Tout reste sur le PC.
/// </summary>
public partial class MainWindow
{
    private CancellationTokenSource _usageWatchCts;
    private readonly object _usageLock = new();
    /// <summary>Journée en cours, tenue en mémoire par la mesure (écrite sur le disque toutes les 30 secondes).</summary>
    private UsageDay _usageDay;
    private int _usagePeriod = 1;
    private bool _usagePeriodChosen;
    private DateTime? _usageWatchSince;
    /// <summary>
    /// Édition GitHub : HWiNFO (ou LibreHardwareMonitor) installé pour la durée de la surveillance, puis fermé et retiré à
    /// l'arrêt ou à la fermeture de Centre PC (mêmes règles que pour les tests).
    /// </summary>
    private HwinfoSession _usageSensors;
    private bool UsageWatching => _usageWatchCts != null;

    // ---------------------------------------------------------------- mesure en arrière-plan

    /// <summary>Lancée par l'utilisateur : capteurs gérés si besoin (une autorisation Windows), puis mesure.</summary>
    private void BeginUsageWatch()
    {
        if (UsageWatching) return;
        if (_benchManaged && Sensors.MonitorRunning() == null)
        {
            _usageSensors = HwinfoSession.Start(out var error);
            if (_usageSensors == null) ShowToast(error);
        }
        _usageWatchSince = DateTime.Now;
        StartUsageWatch();
    }

    private void StartUsageWatch()
    {
        if (_usageWatchCts != null) return;
        var cts = _usageWatchCts = new CancellationTokenSource();
        var apps = _apps.ToList();
        _ = Task.Run(() => UsageWatchLoop(apps, cts.Token));
        Dispatcher.ShutdownStarted -= FlushUsageWatch;
        Dispatcher.ShutdownStarted += FlushUsageWatch;
    }

    private void StopUsageWatch()
    {
        _usageWatchCts?.Cancel();
        _usageWatchCts = null;
        _usageWatchSince = null;
        // Capteurs gérés : fermés, réglages remis, désinstallés si Centre PC les avait installés (en arrière-plan)
        _usageSensors?.Stop();
        _usageSensors = null;
        FlushUsageWatch(null, null);
    }

    private void FlushUsageWatch(object sender, EventArgs e)
    {
        lock (_usageLock)
            try { if (_usageDay != null) UsageWatch.Save(_usageDay); } catch (Exception ex) { Log.Error("Comportement : enregistrement", ex); }
    }

    private async Task UsageWatchLoop(List<AppItem> apps, CancellationToken ct)
    {
        HoldTracker holds = null;
        TimelineWriter timeline = null;
        try
        {
            UsageWatch.Prune(DateTime.Today);
            lock (_usageLock) _usageDay = UsageWatch.Load(DateTime.Today);
            using var sensors = new Sensors();
            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var cpuTimes = new Dictionary<int, TimeSpan>();
            var clock = Stopwatch.StartNew();
            double last = 0, lastSave = 0, lastProc = -10, lastPower = -60;
            string power = null;
            holds = new HoldTracker();
            timeline = new TimelineWriter();
            bool compiling = false, verifying = false;
            int cores = Environment.ProcessorCount;
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(2000, ct);
                double now = clock.Elapsed.TotalSeconds, secs = Math.Min(5, now - last);   // veille : pas de temps fantôme
                last = now;
                SensorSnapshot snap;
                try { snap = sensors.Read(); } catch (Exception ex) { Log.Info("Comportement : capteurs illisibles (" + ex.Message + ")"); continue; }
                var sample = UsageSample.From(snap);
                if (now - lastProc >= 10)
                {
                    compiling = BuildToolsCpu(cpuTimes, now - lastProc, cores) >= 25;
                    lastProc = now;
                }
                var (exe, aumid) = AppStartup.Foreground();
                var ctx = new UsageContext(ForegroundLabel(exe, aumid, apps, labels), AppStartup.IdleTime() > TimeSpan.FromMinutes(3) && !AppStartup.ForegroundFullscreen(),
                                              compiling, (snap.VideoDecode ?? 0) >= 3);
                var key = UsageWatch.Classify(ctx, sample);
                if (now - lastPower >= 30) { power = PowerContext.Current(); lastPower = now; }
                lock (_usageLock)
                {
                    if (_usageDay.Date != DateTime.Today.ToString("yyyy-MM-dd"))
                    {
                        try { UsageWatch.Save(_usageDay); } catch (Exception ex) { Log.Info("Comportement : journée d'hier non enregistrée (" + ex.Message + ")"); }
                        _usageDay = UsageWatch.Load(DateTime.Today);
                    }
                    // Vérification : copie « avant » sans cette mesure, mesure brute notée, puis ajoutée au résumé
                    var clockNow = DateTime.Now;
                    var point = timeline.Add(clockNow, key, sample);
                    verifying = VerifyUsageSample(verifying, key, secs, sample, now, power, clockNow, point != null);
                    if (point != null)
                        try { UsageTimeline.Append(point); }
                        catch (Exception ex) { Log.Info("Comportement : point de frise non écrit (" + ex.Message + ")"); }
                    if (!_usageDay.Activities.TryGetValue(key, out var a)) _usageDay.Activities[key] = a = new ActivityStats();
                    a.Add(sample, secs);
                    a.AddPower(power);
                    foreach (var (hk, h) in holds.Add(now, key, sample, _usageDay.Date)) AddHold(hk, h, verifying);
                    if (snap.CpuTempSource != null) _usageDay.SensorSource = snap.CpuTempSource;
                    if (now - lastSave >= 30)
                    {
                        // Un enregistrement manqué (fichier occupé) est refait 30 secondes plus tard : la surveillance continue
                        try { UsageWatch.Save(_usageDay); lastSave = now; }
                        catch (Exception ex) { Log.Info("Comportement : enregistrement remis (" + ex.Message + ")"); lastSave = now; }
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("Comportement du PC : mesure arrêtée", ex); }
        finally
        {
            // Session en cours close à l'arrêt : sa tenue en température est gardée si elle a duré 10 minutes
            if (holds != null)
                lock (_usageLock)
                    try
                    {
                        if (_usageDay != null)
                        {
                            bool verifying = File.Exists(Path.Combine(DataLocation.CacheDir, "verifier-comportement"));
                            foreach (var (hk, h) in holds.Flush(_usageDay.Date)) AddHold(hk, h, verifying);
                            if (timeline?.Flush() is TimelinePoint last) UsageTimeline.Append(last);
                            UsageWatch.Save(_usageDay);
                        }
                    }
                    catch (Exception ex) { Log.Error("Comportement : enregistrement", ex); }
        }
    }

    /// <summary>Session terminée : rangée avec son activité (30 au plus par jour et par activité). Appelé sous verrou.</summary>
    private void AddHold(string key, HoldRecord h, bool verifying)
    {
        if (!_usageDay.Activities.TryGetValue(key, out var a)) _usageDay.Activities[key] = a = new ActivityStats();
        a.Holds.Add(h);
        if (a.Holds.Count > 30) a.Holds.RemoveAt(0);
        if (!verifying) return;
        try
        {
            string F(double? v) => v is double x ? x.ToString("R", CultureInfo.InvariantCulture) : "";
            var path = Path.Combine(DataLocation.CacheDir, "VerificationComportement", "paliers.csv");
            if (!File.Exists(path)) File.WriteAllText(path, "Activite;Debut;Fin;Palier;Montee;PalierCpu;PalierGpu;Ventilation;Pics;Stable;MonteEncore\n", new UTF8Encoding(true));
            File.AppendAllText(path, string.Join(";", key.Replace(';', ','), F(h.StartT), F(h.EndT), F(h.Plateau), F(h.RiseSeconds), F(h.PlateauCpu), F(h.PlateauGpu),
                F(h.PlateauFan), h.Spikes.ToString(CultureInfo.InvariantCulture), h.Stable ? "1" : "0", h.StillRising ? "1" : "0") + "\n");
        }
        catch (Exception ex) { Log.Info("Comportement : vérification impossible (" + ex.Message + ")"); }
    }

    /// <summary>Part du processeur prise par les programmes de compilation pendant l'intervalle (%, toute la machine).</summary>
    private static double BuildToolsCpu(Dictionary<int, TimeSpan> previous, double seconds, int cores)
    {
        double used = 0;
        var seen = new HashSet<int>();
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                if (!UsageWatch.BuildTools.Contains(p.ProcessName)) continue;
                try
                {
                    var t = p.TotalProcessorTime;
                    seen.Add(p.Id);
                    if (previous.TryGetValue(p.Id, out var before)) used += (t - before).TotalSeconds;
                    previous[p.Id] = t;
                }
                catch { }
            }
        foreach (var gone in previous.Keys.Where(k => !seen.Contains(k)).ToList()) previous.Remove(gone);
        return seconds > 0 ? used / (seconds * cores) * 100 : 0;
    }

    /// <summary>Nom de l'application au premier plan : celui de Centre PC s'il la connaît, sinon le nom inscrit dans le programme.</summary>
    private static string ForegroundLabel(string exe, string aumid, List<AppItem> apps, Dictionary<string, string> cache)
    {
        if (exe == null) return null;
        var name = Path.GetFileName(exe);
        if (name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("CentrePC.exe", StringComparison.OrdinalIgnoreCase)
            || name.Equals("LockApp.exe", StringComparison.OrdinalIgnoreCase)) return null;
        var key = aumid ?? exe;
        if (cache.TryGetValue(key, out var label)) return label;
        var app = aumid != null ? apps.FirstOrDefault(a => string.Equals(a.Aumid, aumid, StringComparison.OrdinalIgnoreCase)) : null;
        app ??= apps.FirstOrDefault(a => AppStartup.MatchesPath(exe, a));
        if (app != null) label = app.Label;
        else
            try
            {
                var v = FileVersionInfo.GetVersionInfo(exe);
                label = !string.IsNullOrWhiteSpace(v.FileDescription) ? v.FileDescription.Trim() : !string.IsNullOrWhiteSpace(v.ProductName) ? v.ProductName.Trim() : Path.GetFileNameWithoutExtension(exe);
            }
            catch { label = Path.GetFileNameWithoutExtension(exe); }
        if (label?.Length > 60) label = label[..60];
        cache[key] = label;
        return label;
    }

    // ---------------------------------------------------------------- vérification des calculs (Atelier)

    /// <summary>
    /// Outil de vérification (Outils\verifier-comportement.ps1) : tant que le fichier « verifier-comportement » existe dans le
    /// cache, chaque mesure est aussi notée telle quelle ; avant et après, la journée résumée est copiée. Le script refait les
    /// moyennes à partir des mesures brutes et compare. Appelé sous verrou.
    /// </summary>
    private bool VerifyUsageSample(bool verifying, string key, double secs, UsageSample s, double time, string power, DateTime clock, bool point)
    {
        var flag = Path.Combine(DataLocation.CacheDir, "verifier-comportement");
        var dir = Path.Combine(DataLocation.CacheDir, "VerificationComportement");
        bool on = File.Exists(flag);
        try
        {
            if (on && !verifying)
            {
                Directory.CreateDirectory(dir);
                foreach (var f in Directory.GetFiles(dir)) File.Delete(f);
                File.WriteAllText(Path.Combine(dir, "avant.json"), System.Text.Json.JsonSerializer.Serialize(_usageDay));
                File.WriteAllText(Path.Combine(dir, "echantillons.csv"), "Activite;Secondes;CpuTemp;GpuTemp;PointChaud;CpuCharge;GpuCharge;CpuLimite;VentMax;VentMoy;GpuBride;Temps;CoeurMax;Memoire;LecturesEchange;DisqueActif;FileDisque;Lecture;Ecriture;Pilotes;MemoireVideo;Alimentation;Horloge;PuissCpu;PuissGpu;Point;ArrierePlan;DisqueTemp\n", new UTF8Encoding(true));
            }
            if (on)
            {
                string F(double? v) => v is double x ? x.ToString("R", CultureInfo.InvariantCulture) : "";
                File.AppendAllText(Path.Combine(dir, "echantillons.csv"), string.Join(";", key.Replace(';', ','), F(secs), F(s.CpuTemp), F(s.GpuTemp), F(s.GpuHotspot), F(s.CpuUsage),
                    F(s.GpuUsage), F(s.CpuLimit), F(s.FanMaxRpm), F(s.FanAvgRpm), s.GpuThrottled ? "1" : "0", F(time), F(s.CpuMaxCore), F(s.MemUsedPct),
                    F(s.PageReads), F(s.DiskActivePct), F(s.DiskQueue), F(s.DiskReadBps), F(s.DiskWriteBps), F(s.DriverLatencyPct), F(s.VramPct), power ?? "", clock.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), F(s.CpuPowerW), F(s.GpuPowerW), point ? "1" : "0",
                    string.Join(",", s.Background ?? Array.Empty<string>()), F(s.DriveTemp)) + "\n");
            }
            if (!on && verifying)
            {
                // Réponse du refroidissement calculée par Centre PC, que le script recalcule à partir des frises
                var curve = ThermalResponse.Curve(UsageTimeline.DaysWithData(DateTime.Today, UsageWatch.KeepDays).Select(d => UsageTimeline.Load(d)).ToList());
                File.WriteAllText(Path.Combine(dir, "reponse.csv"), "Ventilation;Resistance;Points\n" + string.Concat(curve.Select(r =>
                    string.Join(";", r.Fan.ToString(CultureInfo.InvariantCulture), r.R.ToString("R", CultureInfo.InvariantCulture), r.Count.ToString(CultureInfo.InvariantCulture)) + "\n")), new UTF8Encoding(true));
                File.WriteAllText(Path.Combine(dir, "apres.json"), System.Text.Json.JsonSerializer.Serialize(_usageDay));
            }
        }
        catch (Exception ex) { Log.Info("Comportement : vérification impossible (" + ex.Message + ")"); }
        return on;
    }

    // ---------------------------------------------------------------- écran « Comportement du PC »

    /// <summary>Une phrase, puis le détail (ce qui est mesuré, comment) dans la pastille « i ».</summary>
    private TextBlock UsageIntro() =>
        TestText(Loc.T("Usage.IntroShort") + "\n" + Loc.T("Usage.Intro") + "\n\n" + Loc.T("Usage.HowItWorks"), 13.5, subtle: false);

    private void BuildUsageTool()
    {
        DeviceTestHost.Children.Add(UsageIntro());
        if (!UsageWatching)
        {
            if (ThirdPartyTools && Sensors.MonitorRunning() == null) DeviceTestHost.Children.Add(ManagedSensorsChoice());
            var start = TestButton("\uE768", Loc.T("Usage.Start"), () =>
            {
                BeginUsageWatch();
                OpenDeviceTest("usage");
            }, accent: true);
            start.HorizontalAlignment = HorizontalAlignment.Left;
            start.Margin = new Thickness(0, 6, 0, 0);
            DeviceTestHost.Children.Add(start);
            if (HasUsageData()) AddUsageReport();
            return;
        }

        // État : depuis quand, quels capteurs, et quoi faire s'il en manque
        var monitor = Sensors.MonitorRunning();
        DeviceTestHost.Children.Add(TestText(Loc.F("Usage.Active", _usageWatchSince?.ToString("t", Loc.Culture) ?? "?"), 13, subtle: false));
        var sensorText = TestText(SensorStatusText(monitor), 12.5);
        DeviceTestHost.Children.Add(sensorText);
        // Pas de capteurs du processeur : les ajouter à la surveillance en cours (édition GitHub)
        if (monitor == null && _usageSensors == null && ThirdPartyTools)
        {
            DeviceTestHost.Children.Add(ManagedSensorsChoice());
            var add = SmallButton("\uE9D9", Loc.T("Usage.AddSensorsNow"), (_, _) =>
            {
                if (!_benchManaged) { ShowToast(Loc.T("Usage.AcceptLicenseFirst")); return; }
                _usageSensors = HwinfoSession.Start(out var error);
                if (_usageSensors == null) ShowToast(error);
                OpenDeviceTest("usage");
            });
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Margin = new Thickness(0, 4, 0, 6);
            DeviceTestHost.Children.Add(add);
        }
        var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 10) };
        buttons.Children.Add(SmallButton("\uE71A", Loc.T("Usage.Stop"), (_, _) =>
        {
            StopUsageWatch();
            OpenDeviceTest("usage");
        }, tip: Loc.T("Usage.StopTip")));
        buttons.Children.Add(SmallButton("\uE74D", Loc.T("Usage.Erase"), (_, _) =>
        {
            if (MessageBox.Show(Loc.T("Usage.EraseConfirm"), Loc.T("App.Name"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            lock (_usageLock)
            {
                UsageWatch.DeleteAll();
                _usageDay = new UsageDay { Date = DateTime.Today.ToString("yyyy-MM-dd") };
            }
            OpenDeviceTest("usage");
        }));
        DeviceTestHost.Children.Add(buttons);
        var report = AddUsageReport();
        // Mise à jour en direct tant que l'écran est ouvert : état des capteurs et résumés
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        bool hadMonitor = monitor != null;
        timer.Tick += (_, _) =>
        {
            if (_testKind != "usage" || !UsageWatching) { timer.Stop(); return; }
            var now = Sensors.MonitorRunning();
            if (now == null && _usageSensors == null && !hadMonitor) { FillUsageReport(report); return; }
            if ((now != null) != hadMonitor) { timer.Stop(); OpenDeviceTest("usage"); return; }   // capteurs arrivés ou partis : écran refait
            sensorText.Text = SensorStatusText(now);
            FillUsageReport(report);
        };
        timer.Start();
        var previous = _testCleanup;
        _testCleanup = () => { timer.Stop(); previous?.Invoke(); };
    }

    private string SensorStatusText(string monitor) =>
        monitor != null ? Loc.F("Usage.SensorsFrom", monitor) + (_usageSensors != null ? " " + Loc.T("Usage.SensorsRemovedAtStop") : "")
        : _usageSensors != null ? SensorsProgress()
        : Native.IsPackaged ? Loc.T("Usage.NoSensorsStore") : Loc.T("Usage.NoSensors");

    /// <summary>Avancement des capteurs gérés (installation, ouverture…) tel que le script l'écrit.</summary>
    private string SensorsProgress()
    {
        var (state, message) = _usageSensors.Status();
        return state is "error" or "close" or "uninstall" or "done" ? Loc.F("Usage.SensorsFailed", message)
             : string.IsNullOrWhiteSpace(message) ? Loc.T("Usage.SensorsPreparing") : Loc.T("Usage.SensorsPreparing") + " " + message;
    }

    /// <summary>Édition GitHub : accord sur la licence de HWiNFO (le même que pour les tests), avec ses conditions.</summary>
    private FrameworkElement ManagedSensorsChoice()
    {
        var box = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        box.Children.Add(Check(Loc.T("Usage.ManagedSensorsCheck"), _benchManaged, v => _benchManaged = v));
        box.Children.Add(TestText(Loc.T("Usage.ManagedSensors"), 11.5));
        return box;
    }

    private bool HasUsageData() => Directory.Exists(UsageWatch.Folder) && Directory.EnumerateFiles(UsageWatch.Folder, "*.json").Any();

    private StackPanel AddUsageReport()
    {
        DeviceTestHost.Children.Add(Section(Loc.T("Usage.Timeline.Title")));
        _timelineHost = new StackPanel();
        DeviceTestHost.Children.Add(_timelineHost);
        DeviceTestHost.Children.Add(Section(Loc.T("Usage.ByActivity")));
        var report = new StackPanel();
        // Rien aujourd'hui : la période qui contient des mesures est montrée d'office (tant que l'utilisateur n'a pas choisi)
        if (!_usagePeriodChosen)
            try { _usagePeriod = new[] { 1, 7, 30 }.FirstOrDefault(d => UsageWatch.Period(DateTime.Today, d).Any(kv => kv.Value.Seconds >= 60), 1); }
            catch { _usagePeriod = 1; }
        DeviceTestHost.Children.Add(Choices(new List<(string, object)> { (Loc.T("Usage.Today"), 1), (Loc.T("Usage.Days7"), 7), (Loc.T("Usage.Days30"), 30) },
            _usagePeriod, v => { _usagePeriod = (int)v; _usagePeriodChosen = true; FillUsageReport(report); }));
        DeviceTestHost.Children.Add(report);
        FillUsageReport(report);
        return report;
    }

    private void FillUsageReport(StackPanel report)
    {
        report.Children.Clear();
        FlushUsageWatch(null, null);
        FillTimeline();
        Dictionary<string, ActivityStats> period;
        try { period = UsageWatch.Period(DateTime.Today, _usagePeriod); }
        catch (Exception ex) { Log.Error("Comportement : lecture", ex); return; }
        var shown = period.Where(kv => kv.Value.Seconds >= 60).OrderByDescending(kv => kv.Value.Seconds).ToList();
        if (shown.Count == 0)
        {
            report.Children.Add(TestText(Loc.T("Usage.NothingYet"), 12.5));
            return;
        }
        var days = UsageWatch.Days(DateTime.Today, UsageWatch.KeepDays);
        var all = new Dictionary<string, ActivityStats>();
        foreach (var d in days)
            foreach (var (k, v) in d.Activities)
            {
                if (!all.TryGetValue(k, out var m)) all[k] = m = new ActivityStats();
                m.Merge(v);
            }
        double ceiling = UsageWatch.FanCeiling(all.Values);
        foreach (var note in UsageNotes(days, all)) report.Children.Add(note);
        var tuning = WindowsTuning.Advise(period, WindowsTuning.GameMode());
        if (tuning.Count > 0) report.Children.Add(TuningCard(tuning));
        // Réponse du refroidissement : frises des 60 derniers jours
        var frises = UsageTimeline.DaysWithData(DateTime.Today, UsageWatch.KeepDays).Select(d => UsageTimeline.Load(d)).ToList();
        var curve = ThermalResponse.Curve(frises);
        if (frises.Count > 0) report.Children.Add(CoolingCard(curve));
        var settings = FanPlanSettings.Load();
        if (frises.Count > 0)
        {
            bool peaky = all.Where(kv => HoldTracker.IsBusy(kv.Key)).Any(kv => UsageAnalysis.Assess(kv.Value, ceiling).Peaky);
            var plan = FanPlan.Build(curve, frises, all.Keys, ceiling, settings.TargetOffset, peaky);
            report.Children.Add(PlanCard(plan, settings, report));
        }
        DateTime? applied = DateTime.TryParseExact(settings.AppliedOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var ap) ? ap : null;
        foreach (var (key, a) in shown) report.Children.Add(ActivityCard(key, a, ceiling, period, frises, curve, applied, days));
    }

    /// <summary>Réglages de Windows à vérifier, tirés des mesures : texte, activité en cause, bouton vers la page de Windows.</summary>
    private FrameworkElement TuningCard(List<TuningAdvice> advice)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = Loc.T("Usage.Tune.Title"), FontWeight = FontWeights.SemiBold, FontSize = 14 });
        foreach (var t in advice)
        {
            var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            if (t.Target != null)
            {
                var open = SmallButton("\uE713", Loc.T("Usage.Tune.Open"), (_, _) => OpenTarget(t.Target));
                open.VerticalAlignment = VerticalAlignment.Top;
                open.Margin = new Thickness(12, 0, 0, 0);
                DockPanel.SetDock(open, Dock.Right);
                row.Children.Add(open);
            }
            row.Children.Add(new TextBlock { Text = Loc.F(t.Text, ActivityName(t.Activity)), FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(row);
        }
        return UsageCard(sp);
    }

    private string _boardFamily;

    /// <summary>
    /// Courbe proposée pour le processeur : points fixés par les usages, ressenti de l'utilisateur, marche à suivre dans le
    /// BIOS selon la marque de la carte mère, et « J'ai appliqué cette courbe » pour comparer avant / après.
    /// </summary>
    private FrameworkElement PlanCard(FanPlanResult plan, FanPlanSettings settings, StackPanel report)
    {
        var sp = new StackPanel();
        TextBlock Para(string text, double top = 4) => new() { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0), MaxWidth = 840, HorizontalAlignment = HorizontalAlignment.Left };
        sp.Children.Add(new TextBlock { Text = Loc.T("Usage.Plan.Title"), FontWeight = FontWeights.SemiBold, FontSize = 14 });
        if (plan.Missing != null)
        {
            sp.Children.Add(Para(plan.Missing switch
            {
                "Usage.Plan.NeedRest" => Loc.T("Usage.Plan.NeedRest"),
                "Usage.Plan.NeedUsages" => Loc.T("Usage.Plan.NeedUsages"),
                _ => Loc.T("Usage.Plan.NeedCurve")
            }));
            return UsageCard(sp);
        }
        sp.Children.Add(Para(Loc.F("Usage.Plan.Intro", plan.Target.ToString("0"))));
        var table = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var pt in plan.Points)
        {
            string by = pt.Key == "safety" ? Loc.T("Usage.Plan.BySafety") : pt.Key == UsageWatch.Idle ? Loc.T("Usage.Plan.ByRest") : ActivityName(pt.Key);
            table.Children.Add(new TextBlock
            {
                Text = Loc.F("Usage.Plan.Point", pt.Temp.ToString("0"), pt.Rpm.ToString("N0", Loc.Culture), FanPlan.Percent(pt.Rpm, plan.Ceiling), by),
                FontSize = 13, FontFamily = new FontFamily("Consolas"), Margin = new Thickness(0, 1, 0, 1)
            });
        }
        sp.Children.Add(table);
        sp.Children.Add(Para(Loc.F("Usage.Plan.Ceiling", plan.Ceiling.ToString("N0", Loc.Culture))));
        sp.Children.Add(Para(Loc.T("Usage.Plan.Safe")));
        if (plan.SlowReaction) sp.Children.Add(Para(Loc.T("Usage.Plan.Slow")));
        if (plan.CoolingShort) sp.Children.Add(Para(Loc.T("Usage.Plan.Short")));

        // Ressenti : décale l'objectif, la courbe est recalculée aussitôt
        sp.Children.Add(Para(Loc.F("Usage.Plan.Feel", plan.Target.ToString("0")), 10));
        var feel = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        void Feel(bool? noisy)
        {
            if (noisy is bool n)
            {
                settings.Feel(n);
                try { settings.Save(); } catch (Exception ex) { Log.Info("Comportement : réglage non enregistré (" + ex.Message + ")"); }
                FillUsageReport(report);
            }
            else ShowToast(Loc.T("Usage.Plan.Thanks"));
        }
        feel.Children.Add(SmallButton("\uE995", Loc.T("Usage.Plan.TooNoisy"), (_, _) => Feel(true)));
        feel.Children.Add(SmallButton("\uE73E", Loc.T("Usage.Plan.Fine"), (_, _) => Feel(null)));
        feel.Children.Add(SmallButton("\uE9CA", Loc.T("Usage.Plan.Cooler"), (_, _) => Feel(false)));
        sp.Children.Add(feel);

        // Marche à suivre dans le BIOS, selon la marque de la carte mère
        if (_boardFamily == null)
            try { _boardFamily = FanPlan.BoardFamily(DeviceHealth.BoardManufacturer()); } catch { _boardFamily = "other"; }
        sp.Children.Add(Para(_boardFamily switch
        {
            "asus" => Loc.T("Usage.Plan.Bios.Asus"),
            "msi" => Loc.T("Usage.Plan.Bios.Msi"),
            "gigabyte" => Loc.T("Usage.Plan.Bios.Gigabyte"),
            "asrock" => Loc.T("Usage.Plan.Bios.Asrock"),
            _ => Loc.T("Usage.Plan.Bios.Other")
        }, 10));
        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        actions.Children.Add(SmallButton("\uE7E8", Loc.T("Usage.Plan.RestartBios"), async (_, _) =>
        {
            if (MessageBox.Show(Loc.T("Usage.Plan.RestartConfirm"), Loc.T("App.Name"), MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            ShowToast(await DeviceHealth.RestartIntoBios());
        }));
        if (settings.AppliedOn == null)
            actions.Children.Add(SmallButton("\uE73E", Loc.T("Usage.Plan.Applied"), (_, _) =>
            {
                settings.AppliedOn = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                try { settings.Save(); } catch (Exception ex) { Log.Info("Comportement : réglage non enregistré (" + ex.Message + ")"); }
                FillUsageReport(report);
            }));
        else
            actions.Children.Add(SmallButton("\uE711", Loc.T("Usage.Plan.Unapply"), (_, _) =>
            {
                settings.AppliedOn = null;
                try { settings.Save(); } catch (Exception ex) { Log.Info("Comportement : réglage non enregistré (" + ex.Message + ")"); }
                FillUsageReport(report);
            }));
        sp.Children.Add(actions);
        if (DateTime.TryParseExact(settings.AppliedOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var on))
            sp.Children.Add(Para(Loc.F("Usage.Plan.AppliedOn", on.ToString("d", Loc.Culture))));
        return UsageCard(sp);
    }

    private Border UsageCard(UIElement child) =>
        new() { Background = (Brush)FindResource("Surface2"), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8), Child = child };

    /// <summary>Refroidissement du processeur : élévation de température par watt selon la vitesse des ventilateurs.</summary>
    private FrameworkElement CoolingCard(List<Resistance> curve)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = Loc.T("Usage.Cooling.Title"), FontWeight = FontWeights.SemiBold, FontSize = 14 });
        if (curve.Count == 0)
            sp.Children.Add(new TextBlock { Text = Loc.T("Usage.Cooling.NotYet"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), MaxWidth = 840, HorizontalAlignment = HorizontalAlignment.Left });
        else
        {
            var parts = curve.Select(r => Loc.F("Usage.Cooling.Point", (r.Fan + ThermalResponse.FanBin / 2).ToString("N0", Loc.Culture), r.R.ToString("0.00", Loc.Culture)));
            sp.Children.Add(new TextBlock { Text = string.Join(" · ", parts), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), MaxWidth = 840, HorizontalAlignment = HorizontalAlignment.Left });
            sp.Children.Add(new TextBlock { Text = Loc.T("Usage.Cooling.Explain"), FontSize = 12, Style = (Style)FindResource("Subtle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), MaxWidth = 840, HorizontalAlignment = HorizontalAlignment.Left });
            if (ThermalResponse.UselessAbove(curve) is double useless)
                sp.Children.Add(new TextBlock { Text = Loc.F("Usage.Cooling.Useless", (useless + ThermalResponse.FanBin / 2).ToString("N0", Loc.Culture)), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), MaxWidth = 840, HorizontalAlignment = HorizontalAlignment.Left });
        }
        return new Border { Background = (Brush)FindResource("Surface2"), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8), Child = sp };
    }

    // ---------------------------------------------------------------- frise dans le temps

    private StackPanel _timelineHost;
    private DateTime? _timelineDay;
    private int? _timelineSession;
    private static readonly string[] ActivityColors = { "#8B5CF6", "#10B981", "#0EA5E9", "#EC4899", "#F97316", "#84CC16", "#14B8A6", "#A855F7" };

    /// <summary>Choix du jour et de la période de surveillance, puis la frise.</summary>
    private void FillTimeline()
    {
        if (_timelineHost == null) return;
        _timelineHost.Children.Clear();
        var days = UsageTimeline.DaysWithData(DateTime.Today, UsageWatch.KeepDays);
        if (days.Count == 0) { _timelineHost.Children.Add(TestText(Loc.T("Usage.Timeline.Empty"), 12.5)); return; }
        var day = _timelineDay is DateTime chosen && days.Contains(chosen) ? chosen : days[0];
        string DayLabel(DateTime d) => d == DateTime.Today ? Loc.T("Usage.Today") : d == DateTime.Today.AddDays(-1) ? Loc.T("Usage.Timeline.Yesterday") : d.ToString("ddd d MMM", Loc.Culture);
        _timelineHost.Children.Add(Choices(days.Take(7).Select(d => (DayLabel(d), (object)d)).ToList(), day, v => { _timelineDay = (DateTime)v; _timelineSession = null; FillTimeline(); }));
        var sessions = UsageTimeline.Sessions(UsageTimeline.Load(day)).Where(x => x.Count >= 3).ToList();
        if (sessions.Count == 0) { _timelineHost.Children.Add(TestText(Loc.T("Usage.Timeline.Empty"), 12.5)); return; }
        int index = _timelineSession is int i && i >= 0 && i < sessions.Count ? i : sessions.Count - 1;
        if (sessions.Count > 1)
            _timelineHost.Children.Add(Choices(sessions.Select((x, n) => (x[0].Time.ToString("t", Loc.Culture) + " – " + x[^1].Time.ToString("t", Loc.Culture), (object)n)).ToList(),
                index, v => { _timelineSession = (int)v; FillTimeline(); }));
        _timelineHost.Children.Add(TimelineChart(sessions[index]));
    }

    /// <summary>
    /// Frise d'une période : bande des activités, températures du processeur et de la carte graphique (objectif 85 °C en
    /// pointillé), ventilateurs en dessous, bridage en rouge. Le survol donne la valeur exacte à chaque instant.
    /// </summary>
    private FrameworkElement TimelineChart(List<TimelinePoint> pts)
    {
        // Températures graduées à gauche, ventilateurs (tr/min) à droite : les deux échelles ne se touchent jamais
        const double W = 840, L = 44, R = 74, Band = 14, Gap = 10, GapFans = 22, Ht = 200, Hf = 70, Labels = 18;
        double top = Band + Gap, fanTop = top + Ht + GapFans, height = fanTop + Hf + Labels;
        DateTime t0 = pts[0].Time, t1 = pts[^1].Time;
        double span = Math.Max(60, (t1 - t0).TotalSeconds);
        double X(DateTime t) => L + (t - t0).TotalSeconds / span * (W - L - R);
        var temps = pts.SelectMany(p => new[] { p.CpuTemp, p.GpuTemp }).Where(v => v.HasValue).Select(v => v.Value).ToList();
        double lo = temps.Count > 0 ? Math.Max(20, Math.Floor((temps.Min() - 5) / 10) * 10) : 30, hi = temps.Count > 0 ? Math.Max(90, Math.Ceiling((temps.Max() + 3) / 10) * 10) : 90;
        double Y(double v) => top + Ht - (v - lo) / (hi - lo) * Ht;
        double fanMax = Math.Max(500, pts.Select(p => p.FanAvg ?? 0).DefaultIfEmpty(0).Max() * 1.15);
        double YF(double v) => fanTop + Hf - v / fanMax * Hf;
        Brush B(string hex) => (Brush)new BrushConverter().ConvertFromString(hex);
        var canvas = new Canvas { Width = W, Height = height, Background = Brushes.Transparent, ClipToBounds = true };
        TextBlock Tick(string text) => new() { Text = text, FontSize = 10.5, Foreground = Brushes.Gray };
        void Add(UIElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); canvas.Children.Add(e); }

        // Grille des températures et objectif
        for (double v = lo; v <= hi; v += 10)
        {
            canvas.Children.Add(new System.Windows.Shapes.Line { X1 = L, X2 = W - R, Y1 = Y(v), Y2 = Y(v), Stroke = Brushes.Gray, StrokeThickness = 0.5, Opacity = 0.35 });
            Add(Tick(v.ToString("0") + " °C"), 0, Y(v) - 7);
        }
        if (UsageAnalysis.CpuTarget >= lo && UsageAnalysis.CpuTarget <= hi)
            canvas.Children.Add(new System.Windows.Shapes.Line { X1 = L, X2 = W - R, Y1 = Y(UsageAnalysis.CpuTarget), Y2 = Y(UsageAnalysis.CpuTarget), Stroke = B("#EF4444"), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 4 }, Opacity = 0.7 });
        canvas.Children.Add(new System.Windows.Shapes.Line { X1 = L, X2 = W - R, Y1 = fanTop + Hf, Y2 = fanTop + Hf, Stroke = Brushes.Gray, StrokeThickness = 0.5, Opacity = 0.35 });
        Add(Tick((Math.Round(fanMax / 1.15 / 100) * 100).ToString("N0", Loc.Culture) + " " + Loc.T("Usage.Timeline.Rpm")), W - R + 6, YF(fanMax / 1.15) - 7);
        Add(Tick("0"), W - R + 6, fanTop + Hf - 14);

        // Bande des activités (couleur par activité) et bridage
        var keys = pts.Select(p => p.Key).Distinct().ToList();
        Brush KeyBrush(string k) => !HoldTracker.IsBusy(k) ? Brushes.Gray : B(ActivityColors[keys.Where(HoldTracker.IsBusy).ToList().IndexOf(k) % ActivityColors.Length]);
        foreach (var run in UsageTimeline.Runs(pts))
        {
            double x1 = X(run[0].Time) - 5, x2 = X(run[^1].Time) + 5;
            var r = new System.Windows.Shapes.Rectangle { Width = Math.Max(2, x2 - x1), Height = Band, Fill = KeyBrush(run[0].Key), Opacity = HoldTracker.IsBusy(run[0].Key) ? 0.9 : 0.35, ToolTip = ActivityName(run[0].Key) };
            Add(r, Math.Max(L, x1), 0);
        }
        foreach (var p in pts.Where(p => p.Throttled))
            Add(new System.Windows.Shapes.Rectangle { Width = 3, Height = 5, Fill = B("#EF4444") }, X(p.Time) - 1.5, Band + 2);

        // Courbes (coupées aux trous de mesure)
        void Curve(Func<TimelinePoint, double?> value, Func<double, double> y, string color, double thickness, DoubleCollection dash = null)
        {
            System.Windows.Shapes.Polyline line = null;
            TimelinePoint prev = null;
            foreach (var p in pts)
            {
                var v = value(p);
                if (v == null || prev == null || (p.Time - prev.Time).TotalSeconds > TimelineWriter.MaxGap) line = null;
                if (v is double d)
                {
                    if (line == null) { line = new System.Windows.Shapes.Polyline { Stroke = B(color), StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round, StrokeDashArray = dash }; canvas.Children.Add(line); }
                    line.Points.Add(new Point(X(p.Time), y(d)));
                }
                prev = p;
            }
        }
        // Carte graphique en tirets : processeur et carte se distinguent sans la couleur (daltonisme)
        Curve(p => p.GpuTemp, Y, "#F59E0B", 1.6, new DoubleCollection { 5, 3 });
        Curve(p => p.CpuTemp, Y, "#EF4444", 1.8);
        Curve(p => p.FanAvg, YF, "#3B82F6", 1.6);

        // Heures
        double minutes = span / 60;
        double step = new[] { 1, 2, 5, 10, 15, 30, 60, 120, 240 }.First(s => minutes / s <= 8);
        var first = new DateTime(t0.Year, t0.Month, t0.Day, t0.Hour, 0, 0);
        for (var t = first; t <= t1; t = t.AddMinutes(step))
            if (t >= t0) Add(Tick(t.ToString("t", Loc.Culture)), X(t) - 14, fanTop + Hf + 3);

        // Survol : valeurs exactes à l'instant pointé
        var info = new TextBlock { FontSize = 12, Margin = new Thickness(0, 4, 0, 4), Text = Loc.T("Usage.Timeline.Hover"), Style = (Style)FindResource("Subtle") };
        var cursor = new System.Windows.Shapes.Line { Y1 = 0, Y2 = fanTop + Hf, Stroke = Brushes.Gray, StrokeThickness = 1, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        canvas.Children.Add(cursor);
        canvas.MouseMove += (_, e) =>
        {
            double x = e.GetPosition(canvas).X;
            if (x < L) return;
            var t = t0.AddSeconds((x - L) / (W - L - R) * span);
            var p = pts.OrderBy(q => Math.Abs((q.Time - t).TotalSeconds)).First();
            cursor.X1 = cursor.X2 = X(p.Time);
            cursor.Visibility = Visibility.Visible;
            info.Text = PointText(p);
        };
        canvas.MouseLeave += (_, _) => cursor.Visibility = Visibility.Collapsed;

        // Légende
        var legend = new WrapPanel { Margin = new Thickness(L, 4, 0, 0) };
        void Legend(string color, string text, bool dashed = false, bool longDash = false)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 2) };
            item.Children.Add(new System.Windows.Shapes.Line { X1 = 0, X2 = 20, Y1 = 8, Y2 = 8, Stroke = B(color), StrokeThickness = dashed ? 1 : 2.5,
                StrokeDashArray = dashed ? new DoubleCollection { 3, 3 } : longDash ? new DoubleCollection { 2, 1.2 } : null, Margin = new Thickness(0, 0, 5, 0) });
            item.Children.Add(new TextBlock { Text = text, FontSize = 11.5 });
            legend.Children.Add(item);
        }
        Legend("#EF4444", Loc.T("Usage.Timeline.Cpu"));
        Legend("#F59E0B", Loc.T("Usage.Timeline.Gpu"), longDash: true);
        Legend("#3B82F6", Loc.T("Usage.Timeline.Fans"));
        Legend("#EF4444", Loc.F("Usage.Timeline.Target", UsageAnalysis.CpuTarget.ToString("0")), dashed: true);
        foreach (var k in keys.Where(HoldTracker.IsBusy))
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 2) };
            item.Children.Add(new Border { Width = 12, Height = 10, CornerRadius = new CornerRadius(2), Background = KeyBrush(k), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            item.Children.Add(new TextBlock { Text = ActivityName(k), FontSize = 11.5 });
            legend.Children.Add(item);
        }

        var summary = TimelineSummary(pts);
        System.Windows.Automation.AutomationProperties.SetName(canvas, summary);
        var box = new StackPanel();
        box.Children.Add(info);
        box.Children.Add(new ScrollViewer { Content = canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        box.Children.Add(legend);
        box.Children.Add(new TextBlock { Text = summary, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), MaxWidth = 840, HorizontalAlignment = HorizontalAlignment.Left });
        return new Border { Background = (Brush)FindResource("Surface2"), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 6, 0, 8), Child = box };
    }

    private static string UsageNum(double? v, string format = "0") => v is double x ? x.ToString(format, Loc.Culture) : "?";

    /// <summary>« 21:14 · World of Warcraft · processeur 78 °C · carte graphique 70 °C · ventilateurs 1 450 tr/min · bridé ».</summary>
    private static string PointText(TimelinePoint p) =>
        Loc.F("Usage.Timeline.Point", p.Time.ToString("T", Loc.Culture), ActivityName(p.Key), UsageNum(p.CpuTemp), UsageNum(p.GpuTemp), UsageNum(p.FanAvg, "N0"), UsageNum(p.CpuPower))
        + (p.Throttled ? " · " + Loc.T("Usage.Timeline.Throttled") : "");

    /// <summary>Résumé lisible (et lu par le lecteur d'écran) d'une période de la frise.</summary>
    private static string TimelineSummary(List<TimelinePoint> pts)
    {
        var cpu = pts.Where(p => p.CpuTemp.HasValue).Select(p => p.CpuTemp.Value).ToList();
        var fan = pts.Where(p => p.FanAvg.HasValue).Select(p => p.FanAvg.Value).ToList();
        var main = pts.Where(p => HoldTracker.IsBusy(p.Key)).GroupBy(p => p.Key).OrderByDescending(g => g.Count()).FirstOrDefault();
        double throttled = pts.Count(p => p.Throttled) * TimelineWriter.Step / 60;
        return Loc.F("Usage.Timeline.Summary", pts[0].Time.ToString("t", Loc.Culture), pts[^1].Time.ToString("t", Loc.Culture),
                     main != null ? ActivityName(main.Key) : Loc.T("Usage.Act.Light"),
                     cpu.Count > 0 ? cpu.Min().ToString("0") : "?", cpu.Count > 0 ? cpu.Max().ToString("0") : "?",
                     fan.Count > 0 ? fan.Min().ToString("N0", Loc.Culture) : "?", fan.Count > 0 ? fan.Max().ToString("N0", Loc.Culture) : "?",
                     throttled.ToString("0"));
    }

    private UsageNotesCache _usageMemory;
    private sealed class UsageNotesCache { public DeviceHealth.MemoryLayout Layout; }

    /// <summary>
    /// Constats qui valent pour tout le PC : hausse du palier au fil des semaines (poussière) et réglages de la mémoire vive
    /// qui brident les performances (profil XMP / EXPO, une seule barrette, deux barrettes sur le même canal).
    /// </summary>
    private List<FrameworkElement> UsageNotes(List<UsageDay> days, Dictionary<string, ActivityStats> all)
    {
        var notes = new List<FrameworkElement>();
        var trend = all.Keys.Where(HoldTracker.IsBusy).Select(k => (Key: k, Rise: UsageAnalysis.DustTrend(days, k, DateTime.Today)))
                       .Where(x => x.Rise >= 5).OrderByDescending(x => x.Rise).FirstOrDefault();
        if (trend.Key != null)
            notes.Add(NoteCard("#F59E0B", Loc.F("Usage.Dust", ActivityName(trend.Key), trend.Rise.Value.ToString("0"))));
        try { _usageMemory ??= new UsageNotesCache { Layout = DeviceHealth.ReadMemoryLayout() }; }
        catch (Exception ex) { Log.Info("Comportement : mémoire illisible (" + ex.Message + ")"); _usageMemory = new UsageNotesCache(); }
        var mem = _usageMemory.Layout;
        if (mem != null)
        {
            if (mem.SlowerThanRated) notes.Add(NoteCard("#F59E0B", Loc.F("Usage.Config.RamSlow", mem.Configured, mem.Rated)));
            if (mem.SingleModule) notes.Add(NoteCard("#94A3B8", Loc.T("Usage.Config.RamSingle")));
            else if (mem.SameChannel) notes.Add(NoteCard("#F59E0B", Loc.T("Usage.Config.RamSameChannel")));
        }
        return notes;
    }

    private FrameworkElement NoteCard(string color, string text)
    {
        var d = new StackPanel { Orientation = Orientation.Horizontal };
        d.Children.Add(Dot(color));
        d.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, MaxWidth = 820 });
        return new Border { Background = (Brush)FindResource("Surface2"), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8), Child = d };
    }

    private static Border Dot(string color) => new()
    {
        Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = (Brush)new BrushConverter().ConvertFromString(color),
        VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 8, 0)
    };

    /// <summary>« World of Warcraft + compilation + vidéo », « Usage léger », « PC inactif ».</summary>
    private static string ActivityName(string key)
    {
        if (key == UsageWatch.Idle) return Loc.T("Usage.Act.Idle");
        if (key == UsageWatch.Light) return Loc.T("Usage.Act.Light");
        var (app, tags) = UsageWatch.Parse(key);
        var parts = new List<string>();
        if (app != null) parts.Add(app);
        foreach (var t in tags)
            parts.Add(t == UsageWatch.Compile ? Loc.T("Usage.Act.Compile") : t == UsageWatch.Video ? Loc.T("Usage.Act.Video") : t);
        return string.Join(" + ", parts);
    }

    private FrameworkElement ActivityCard(string key, ActivityStats a, double ceiling, Dictionary<string, ActivityStats> period,
                                          List<List<TimelinePoint>> frises, List<Resistance> curve, DateTime? applied, List<UsageDay> days)
    {
        var sp = new StackPanel();
        var head = new DockPanel();
        var dur = new TextBlock { Text = Duration(a.Seconds), Style = (Style)FindResource("Subtle"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(dur, Dock.Right);
        head.Children.Add(dur);
        head.Children.Add(new TextBlock { Text = ActivityName(key), FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
        sp.Children.Add(head);

        TextBlock Para(string text, double top = 3) => new() { Text = text, FontSize = 12.5, Margin = new Thickness(0, top, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 840, HorizontalAlignment = HorizontalAlignment.Left };
        TextBlock SubTitle(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0), Style = (Style)FindResource("Subtle") };
        FrameworkElement Advice(string color, string text)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };
            row.Children.Add(Dot(color));
            row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, MaxWidth = 820 });
            return row;
        }

        // 1. Tenue en température : où elle se stabilise, à quelle ventilation, et ce que ça dit de la courbe
        if (HoldTracker.IsBusy(key))
        {
            sp.Children.Add(SubTitle(Loc.T("Usage.Hold.Title")));
            var h = UsageAnalysis.Assess(a, ceiling);
            if (h.Sessions > 0)
            {
                string fan = h.Fan is double f ? Loc.F("Usage.Hold.AtFan", f.ToString("N0", Loc.Culture)) : "";
                string plateau = h.Plateau.Value.ToString("0");
                sp.Children.Add(Para(h.StillRising ? Loc.F("Usage.Hold.Rising", plateau, fan)
                                   : h.WarmStart || h.RiseMinutes == null ? Loc.F("Usage.Hold.PlateauWarm", plateau, fan)
                                   : Loc.F("Usage.Hold.Plateau", plateau, Math.Max(1, h.RiseMinutes.Value).ToString("0"), fan)));
                if (h.Margin is double m)
                {
                    bool cpu = h.Limiting == "cpu";
                    string target = (cpu ? UsageAnalysis.CpuTarget : UsageAnalysis.GpuTarget).ToString("0");
                    string gap = Math.Abs(m).ToString("0");
                    sp.Children.Add(Para(m >= 0 ? Loc.F(cpu ? "Usage.Hold.MarginCpu" : "Usage.Hold.MarginGpu", gap, target)
                                                : Loc.F(cpu ? "Usage.Hold.OverCpu" : "Usage.Hold.OverGpu", gap, target)));
                }
                sp.Children.Add(Para(h.Peaky ? Loc.T("Usage.Hold.ShapePeaks") : Loc.T("Usage.Hold.ShapeSteady")));
                if (h.CooldownMinutes is double c) sp.Children.Add(Para(Loc.F("Usage.Hold.Cooldown", Math.Max(1, c).ToString("0"))));
                sp.Children.Add(Para(Loc.F("Usage.Hold.Sessions", h.Sessions)));
            }
            var (color, text) = h.Advice switch
            {
                "Usage.Hold.Raise" => ("#EF4444", Loc.T("Usage.Hold.Raise")),
                "Usage.Hold.CoolingLimit" => ("#EF4444", Loc.T("Usage.Hold.CoolingLimit")),
                "Usage.Hold.Lower" => ("#10B981", Loc.T("Usage.Hold.Lower")),
                "Usage.Hold.Balanced" => ("#10B981", Loc.T("Usage.Hold.Balanced")),
                _ => ("#94A3B8", Loc.T("Usage.Hold.NeedLonger"))
            };
            sp.Children.Add(Advice(color, text));
            if (h.Peaky) sp.Children.Add(Advice("#F59E0B", Loc.T("Usage.Hold.AdvicePeaks")));
            if (h.Pumping) sp.Children.Add(Advice("#F59E0B", Loc.T("Usage.Hold.AdvicePumping")));

            // Activité superposée : ce que l'activité de fond ajoute à l'activité seule
            var alone = UsageAnalysis.BaseOf(key);
            if (alone != null && period.TryGetValue(alone, out var baseStats) && UsageAnalysis.Overlay(a, baseStats, ceiling) is { } overlay)
            {
                var (delta, added) = overlay;
                var extra = string.Join(" + ", UsageWatch.Parse(key).Tags.Select(t => t == UsageWatch.Compile ? Loc.T("Usage.Act.Compile") : t == UsageWatch.Video ? Loc.T("Usage.Act.Video") : t));
                if (delta is double dd)
                    sp.Children.Add(Para(Loc.F("Usage.Overlay.Delta", extra, (dd >= 0 ? "+" : "−") + Math.Abs(dd).ToString("0")), 6));
                if (added.Count > 0)
                    sp.Children.Add(Para(Loc.F("Usage.Overlay.Limits", extra, string.Join(", ", added.Select(LimitName))), 3));
            }
        }

        // 1 bis. Réponse mesurée : ce que l'usage demande, son inertie, et la ventilation qui lui suffit
        if (HoldTracker.IsBusy(key) && frises.Count > 0)
        {
            sp.Children.Add(SubTitle(Loc.T("Usage.Resp.Title")));
            var r = ThermalResponse.ForUsage(key, frises, curve);
            if (r.Points == 0) sp.Children.Add(Para(Loc.T("Usage.Resp.NoSteady")));
            else
            {
                sp.Children.Add(Para(Loc.F("Usage.Resp.Demand", UsageNum(r.CpuPower), UsageNum(r.CpuUsage), UsageNum(r.GpuPower), UsageNum(r.GpuUsage))));
                if (r.TauMinutes is double tau) sp.Children.Add(Para(Loc.F("Usage.Resp.Tau", tau.ToString(tau < 1 ? "0.0" : "0", Loc.Culture))));
                string target = ThermalResponse.Target.ToString("0"), current = UsageNum(r.Fan, "N0"), needed = UsageNum(r.NeededFan, "N0");
                var (color, text) = r.Need switch
                {
                    "ok" => (r.NeededFan < r.Fan - 100 ? "#10B981" : r.NeededFan > r.Fan + 100 ? "#F59E0B" : "#10B981", Loc.F("Usage.Resp.NeedOk", target, needed, current)),
                    "lowest" => ("#10B981", Loc.F("Usage.Resp.NeedLowest", target, needed, current)),
                    "light" => ("#10B981", Loc.T("Usage.Resp.NeedLight")),
                    "above" => ("#EF4444", Loc.F("Usage.Resp.NeedAbove", target)),
                    _ => ("#94A3B8", Loc.T("Usage.Resp.NeedUnknown"))
                };
                sp.Children.Add(Advice(color, text));
            }
        }

        // Avant / après la courbe appliquée
        if (applied is DateTime appliedDay && HoldTracker.IsBusy(key) && FanPlan.BeforeAfter(days, key, appliedDay) is { } ba)
            sp.Children.Add(Advice(ba.FanAfter < ba.FanBefore - 50 && ba.PlateauAfter <= ThermalResponse.Target ? "#10B981" : "#F59E0B",
                Loc.F("Usage.BeforeAfter", ba.PlateauBefore.ToString("0"), ba.FanBefore.ToString("N0", Loc.Culture), ba.PlateauAfter.ToString("0"), ba.FanAfter.ToString("N0", Loc.Culture))));

        // 2. Ce qui limite les performances (seulement ce qui dure)
        if (a.Samples >= 30)
        {
            sp.Children.Add(SubTitle(Loc.T("Usage.Limits.Title")));
            var limits = UsageAnalysis.Bottlenecks(a);
            if (limits.Count == 0) sp.Children.Add(Para(Loc.T("Usage.Limit.None")));
            foreach (var (limit, share) in limits)
                sp.Children.Add(Para(Loc.F("Usage.Limit.Line", LimitName(limit), (share * 100).ToString("0"), LimitTip(limit))));
            var background = UsageAnalysis.BackgroundTasks(a);
            if (background.Count > 0)
                sp.Children.Add(Para(Loc.F("Usage.Background.Line", string.Join(", ", background.Select(b => Loc.F("Usage.Background.Item", BackgroundName(b.Task), (b.Share * 100).ToString("0")))))));
            var power = UsageAnalysis.PowerHint(a);
            if (power == "Usage.Power.Saver") sp.Children.Add(Advice("#F59E0B", Loc.T("Usage.Power.Saver")));
            else if (power == "Usage.Power.Battery") sp.Children.Add(Advice("#94A3B8", Loc.T("Usage.Power.Battery")));
        }

        // 3. Diagnostic de la chauffe
        var diag = UsageWatch.Diagnose(a, ceiling);
        string dc = diag is "Usage.Diag.Fine" ? "#10B981" : diag is "Usage.Diag.TooShort" or "Usage.Diag.NoCpuSensor" ? "#94A3B8" : diag == "Usage.Diag.Warm" ? "#F59E0B" : "#EF4444";
        sp.Children.Add(SubTitle(Loc.T("Usage.Diag.Title")));
        sp.Children.Add(Advice(dc, DiagText(diag)));

        // 4. Détail des mesures, replié
        string T(Agg g) => g.N > 0 ? Loc.F("Usage.AvgMaxC", g.Avg.Value.ToString("0"), g.Peak.Value.ToString("0")) : Loc.T("Usage.Unknown");
        string Pct(double share) => (share * 100).ToString(share > 0 && share < 0.01 ? "0.0" : "0");
        string P(Agg g) => g.Avg?.ToString("0") ?? "?";
        var detail = new StackPanel { Visibility = Visibility.Collapsed };
        foreach (var l in new[]
        {
            Loc.F("Usage.CpuLine", T(a.CpuTemp), a.CpuUsage.Avg?.ToString("0") ?? "?", Pct(a.CpuThrottleShare)),
            Loc.F("Usage.GpuLine", T(a.GpuTemp), a.GpuUsage.Avg?.ToString("0") ?? "?", Pct(a.GpuThrottleShare))
                + (a.GpuHotspot.N > 0 ? " " + Loc.F("Usage.Hotspot", a.GpuHotspot.Peak.Value.ToString("0")) : ""),
            a.FanAvg.N > 0 ? Loc.F("Usage.FanLine", a.FanAvg.Avg.Value.ToString("N0", Loc.Culture), a.FanMax.Peak.Value.ToString("N0", Loc.Culture)) : Loc.T("Usage.FanUnknown"),
            Loc.F("Usage.DetailLoad", P(a.CpuMaxCore), P(a.MemUsed), P(a.Vram), P(a.DriverLatency)),
            Loc.F("Usage.DetailDisk", P(a.DiskActive), Mb(a.DiskRead.Avg), Mb(a.DiskWrite.Avg))
        })
            detail.Children.Add(Para(l));
        var toggle = SmallButton("\uE946", Loc.T("Usage.Detail"), null);
        toggle.HorizontalAlignment = HorizontalAlignment.Left;
        toggle.Margin = new Thickness(0, 8, 0, 0);
        toggle.Click += (_, _) => detail.Visibility = detail.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        sp.Children.Add(toggle);
        sp.Children.Add(detail);
        return new Border { Background = (Brush)FindResource("Surface2"), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8), Child = sp };
    }

    private static string Mb(double? bytesPerSecond) => bytesPerSecond is double b ? (b / 1e6).ToString(b < 1e7 ? "0.0" : "0", Loc.Culture) : "?";

    private static string LimitName(string limit) => limit switch
    {
        UsageAnalysis.GpuBound => Loc.T("Usage.Limit.Gpu"),
        UsageAnalysis.CpuThread => Loc.T("Usage.Limit.CpuThread"),
        UsageAnalysis.CpuAll => Loc.T("Usage.Limit.CpuAll"),
        UsageAnalysis.MemPaging => Loc.T("Usage.Limit.Paging"),
        UsageAnalysis.VramFull => Loc.T("Usage.Limit.Vram"),
        UsageAnalysis.DiskSaturated => Loc.T("Usage.Limit.Disk"),
        UsageAnalysis.SsdHot => Loc.T("Usage.Limit.SsdHot"),
        _ => Loc.T("Usage.Limit.Drivers")
    };

    private static string BackgroundName(string task) => task switch
    {
        UsageAnalysis.BgUpdates => Loc.T("Usage.Bg.Updates"),
        UsageAnalysis.BgAntivirus => Loc.T("Usage.Bg.Antivirus"),
        UsageAnalysis.BgIndexing => Loc.T("Usage.Bg.Indexing"),
        _ => Loc.T("Usage.Bg.Sync")
    };

    private static string LimitTip(string limit) => limit switch
    {
        UsageAnalysis.GpuBound => Loc.T("Usage.LimitTip.Gpu"),
        UsageAnalysis.CpuThread => Loc.T("Usage.LimitTip.CpuThread"),
        UsageAnalysis.CpuAll => Loc.T("Usage.LimitTip.CpuAll"),
        UsageAnalysis.MemPaging => Loc.T("Usage.LimitTip.Paging"),
        UsageAnalysis.VramFull => Loc.T("Usage.LimitTip.Vram"),
        UsageAnalysis.DiskSaturated => Loc.T("Usage.LimitTip.Disk"),
        UsageAnalysis.SsdHot => Loc.T("Usage.LimitTip.SsdHot"),
        _ => Loc.T("Usage.LimitTip.Drivers")
    };

    private static string DiagText(string key) => key switch
    {
        "Usage.Diag.TooShort" => Loc.T("Usage.Diag.TooShort"),
        "Usage.Diag.CoolingLimit" => Loc.T("Usage.Diag.CoolingLimit"),
        "Usage.Diag.FansTooSlow" => Loc.T("Usage.Diag.FansTooSlow"),
        "Usage.Diag.CpuThermal" => Loc.T("Usage.Diag.CpuThermal"),
        "Usage.Diag.PowerLimit" => Loc.T("Usage.Diag.PowerLimit"),
        "Usage.Diag.GpuThermal" => Loc.T("Usage.Diag.GpuThermal"),
        "Usage.Diag.GpuHotspot" => Loc.T("Usage.Diag.GpuHotspot"),
        "Usage.Diag.Warm" => Loc.T("Usage.Diag.Warm"),
        "Usage.Diag.NoCpuSensor" => Loc.T("Usage.Diag.NoCpuSensor"),
        _ => Loc.T("Usage.Diag.Fine")
    };

    private static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? Loc.F("Usage.Hours", (int)t.TotalHours, t.Minutes) : Loc.F("Usage.Minutes", Math.Max(1, (int)t.TotalMinutes));
    }
}
