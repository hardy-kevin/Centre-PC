using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Bilan complet de la machine (hors clavier, souris…) : inventaire, santé, historique de stabilité, mesures au repos,
/// performances et stabilité du processeur (global et cœur par cœur), de la mémoire, de la carte graphique, endurance combinée,
/// refroidissement, disques, Internet ; puis instantané figé de l'installation comparé au bilan précédent.
/// Trois niveaux préréglés (Express, Standard, Approfondi), chaque étape activable. Rapport HTML : synthèse client + annexe technique.
/// </summary>
public partial class MainWindow
{
    private sealed class CkPlan
    {
        public string Level = "Standard";
        public bool Idle = true, Cpu = true, Ram = true, Cores = true, GpuStep = true, Endurance = true, Cooldown = true, Disks = true, AllDisks, Net = true, Mem = true;
        public int IdleSec = 20, CpuSingleSec = 10, CpuAllSec = 15, CoreSec = 10, GpuSec = 20, EnduranceMin = 5, CooldownSec = 30, MemMin = 10, StressLoops = 10;
        public bool Stress = true;

        public static CkPlan For(string level) => level switch
        {
            "Express" => new CkPlan { Level = level, IdleSec = 10, CpuSingleSec = 8, CpuAllSec = 12, Cores = false, GpuSec = 15, Endurance = false, Cooldown = false, Mem = false, Stress = false },
            "Approfondi" => new CkPlan { Level = level, IdleSec = 30, CpuSingleSec = 15, CpuAllSec = 20, CoreSec = 30, GpuSec = 30, EnduranceMin = 20, CooldownSec = 60, AllDisks = true, MemMin = 60, StressLoops = 20 },
            _ => new CkPlan()
        };

        public int EstimateSeconds(int cores, int disks) =>
            25 + (Idle ? IdleSec : 0) + (Cpu ? CpuSingleSec + CpuAllSec : 0) + (Ram ? 6 : 0) + (Cores ? CoreSec * cores : 0) + (GpuStep ? GpuSec : 0)
               + (Endurance ? EnduranceMin * 60 : 0) + (Mem ? MemMin * 60 + 10 : 0) + (Stress ? StressLoops * (StressLoops >= 20 ? 60 : 30) + 5 : 0) + (Endurance && Cooldown ? CooldownSec : 0) + (Disks ? 45 * (AllDisks ? disks : 1) : 0) + (Net ? 25 : 0);
    }

    private CkPlan _ckPlan = CkPlan.For("Standard");
    private string _ckCustomer, _ckTechnician, _ckContact;
    private CancellationTokenSource _ckCts;

    // ================================================================== préparation
    private void BuildCheckupTest()
    {
        var p = _ckPlan;
        int cores = Math.Max(1, CpuTopology.Cores().Count);
        var fixedDrives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToList();
        DeviceTestHost.Children.Add(TestText(Loc.T("Checkup.ChecksWholePcProduces")
            + Loc.T("Checkup.EachCheckupAlsoKeeps")));

        DeviceTestHost.Children.Add(Section(Loc.T("Checkup.Level")));
        DeviceTestHost.Children.Add(Choices(new List<(string, object)>
        {
            ($"{Loc.T("Checkup.Level.Express")} · ≈ {CkPlan.For("Express").EstimateSeconds(cores, fixedDrives.Count) / 60 + 1} min", "Express"),
            ($"{Loc.T("Checkup.Level.Standard")} · ≈ {CkPlan.For("Standard").EstimateSeconds(cores, fixedDrives.Count) / 60 + 1} min", "Standard"),
            ($"{Loc.T("Checkup.Level.Approfondi")} · ≈ {CkPlan.For("Approfondi").EstimateSeconds(cores, fixedDrives.Count) / 60 + 1} min", "Approfondi")
        }, p.Level, v => { _ckPlan = CkPlan.For((string)v); OpenDeviceTest("checkup"); }));
        DeviceTestHost.Children.Add(TestText(p.Level switch
        {
            "Express" => Loc.T("Checkup.QuickCheckHealthHistory"),
            "Approfondi" => Loc.T("Checkup.NewUnstablePcEach")
                          + Loc.T("Checkup.MemoryProcessorStability1"),
            _ => Loc.T("Checkup.RecommendedEveryPartPc")
        }, 12.5));

        DeviceTestHost.Children.Add(Section(Loc.T("Checkup.Steps")));
        var steps = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var estimate = TestText("", 13, subtle: false);
        void Refresh() => estimate.Text = Loc.F("Checkup.EstimatedDurationAboutMinutes", p.EstimateSeconds(cores, fixedDrives.Count) / 60 + 1);
        void Step(string text, bool value, Action<bool> set) { var c = Check(text, value, v => { set(v); Refresh(); }); c.Margin = new Thickness(0, 0, 18, 8); steps.Children.Add(c); }
        steps.Children.Add(new TextBlock { Text = Loc.T("Checkup.AlwaysIncludedInventoryDevice"), Opacity = 0.75, Margin = new Thickness(0, 0, 0, 8), Width = 900, TextWrapping = TextWrapping.Wrap });
        Step(Loc.F("Checkup.IdleMeasurements", p.IdleSec), p.Idle, v => p.Idle = v);
        Step(Loc.T("Common.Processor"), p.Cpu, v => p.Cpu = v);
        Step(Loc.T("Checkup.RamThroughput"), p.Ram, v => p.Ram = v);
        Step(Loc.F("Checkup.EachCore", p.CoreSec, cores), p.Cores, v => p.Cores = v);
        Step(Loc.T("Checkup.GraphicsCard"), p.GpuStep, v => p.GpuStep = v);
        Step(Loc.F("Checkup.GraphicsStressLoops3dmark", p.StressLoops), p.Stress, v => p.Stress = v);
        Step(Loc.F("Checkup.MemoryProcessorStabilityMin", p.MemMin), p.Mem, v => p.Mem = v);
        Step(Loc.T("Checkup.ProcessorGraphicsCardEndurance"), p.Endurance, v => p.Endurance = v);
        Step(Loc.T("Checkup.CoolingLoad"), p.Cooldown, v => p.Cooldown = v);
        Step(fixedDrives.Count > 1 ? Loc.T("Checkup.Drives") : Loc.T("Checkup.Drive"), p.Disks, v => p.Disks = v);
        if (fixedDrives.Count > 1) Step(Loc.F("Checkup.AllDrives", fixedDrives.Count), p.AllDisks, v => p.AllDisks = v);
        Step(Loc.T("Checkup.Internet"), p.Net, v => p.Net = v);
        DeviceTestHost.Children.Add(steps);
        DeviceTestHost.Children.Add(TestText(Loc.T("Checkup.DurationMemoryProcessorStability"), 12.5));
        DeviceTestHost.Children.Add(Choices(new List<(string, object)> { ("10 min", 10), ("30 min", 30), (Loc.T("Common.Hour1"), 60), (Loc.F("Common.HoursN", 2), 120) }, p.MemMin, v => { p.MemMin = (int)v; OpenDeviceTest("checkup"); }));
        DeviceTestHost.Children.Add(TestText(Loc.T("Checkup.EnduranceDuration"), 12.5));
        DeviceTestHost.Children.Add(Choices(new List<(string, object)> { ("5 min", 5), ("10 min", 10), ("20 min", 20), ("30 min", 30) }, p.EnduranceMin, v => { p.EnduranceMin = (int)v; Refresh(); }));
        var managed = Check(Loc.T("Checkup.MeasureTemperatureFansHwinfo"), _benchManaged, v => _benchManaged = v);
        managed.Margin = new Thickness(0, 4, 0, 10);
        if (ThirdPartyTools) DeviceTestHost.Children.Add(managed);
        else DeviceTestHost.Children.Add(TestText(Loc.T("Checkup.IncludeProcessorTemperatureOpen"), 12.5));

        DeviceTestHost.Children.Add(Section(Loc.T("Checkup.Report")));
        var who = new WrapPanel();
        TextBox Field(string label, string value, Action<string> set)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 16, 8) };
            sp.Children.Add(new TextBlock { Text = label, Opacity = 0.75, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) });
            var t = new TextBox { Text = value ?? "", Width = 280 };
            System.Windows.Automation.AutomationProperties.SetName(t, label);
            t.TextChanged += (_, _) => set(t.Text);
            sp.Children.Add(t);
            who.Children.Add(sp);
            return t;
        }
        Field(Loc.T("Checkup.CustomerMachineOptional"), _ckCustomer, v => _ckCustomer = v);
        // Mode technicien : nom et coordonnées mémorisés d'un bilan à l'autre (le client, lui, change à chaque machine)
        _ckTechnician ??= Settings.Current.TechnicianName;
        _ckContact ??= Settings.Current.TechnicianContact;
        Field(Loc.T("Checkup.DoneOptionalRemembered"), _ckTechnician, v => _ckTechnician = v);
        Field(Loc.T("Checkup.ContactDetailsReportOptional"), _ckContact, v => _ckContact = v);
        DeviceTestHost.Children.Add(who);
        Refresh();
        DeviceTestHost.Children.Add(estimate);
        DeviceTestHost.Children.Add(TestText(Loc.T("Checkup.CloseGamesHeavyApps"), 12));
        DeviceTestHost.Children.Add(TestButton("", Loc.T("Checkup.StartCheckup"), StartCheckup, accent: true));

        // Bilans précédents
        try
        {
            var reports = Directory.EnumerateFiles(MachineSnapshot.Folder, "Bilan *.html").OrderByDescending(File.GetLastWriteTime).Take(5).ToList();
            if (reports.Count > 0)
            {
                DeviceTestHost.Children.Add(Section(Loc.T("Checkup.PreviousCheckups")));
                foreach (var r in reports)
                {
                    var path = r;
                    var row = new WrapPanel();
                    row.Children.Add(new TextBlock { Text = Path.GetFileNameWithoutExtension(r), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 8) });
                    row.Children.Add(TestButton("", Loc.T("Checkup.Open"), () => OpenTarget(path)));
                    DeviceTestHost.Children.Add(row);
                }
                DeviceTestHost.Children.Add(TestButton("", Loc.T("Checkup.OpenCheckupsFolder"), () => OpenTarget(MachineSnapshot.Folder)));
            }
            BuildCompareSection();
        }
        catch { }
    }

    private void StartCheckup()
    {
        _monitorWatch?.Stop();
        if ((_ckTechnician ?? "") != (Settings.Current.TechnicianName ?? "") || (_ckContact ?? "") != (Settings.Current.TechnicianContact ?? ""))
        {
            Settings.Current.TechnicianName = string.IsNullOrWhiteSpace(_ckTechnician) ? null : _ckTechnician.Trim();
            Settings.Current.TechnicianContact = string.IsNullOrWhiteSpace(_ckContact) ? null : _ckContact.Trim();
            Settings.Save();
        }
        var plan = _ckPlan;
        if (_benchManaged && _hwinfo == null && Sensors.MonitorRunning() == null) { _ = PrepareHwinfoAsync(() => _ = RunCheckupAsync(plan)); return; }
        _ = RunCheckupAsync(plan);
    }

    // ================================================================== déroulement
    private sealed class PhaseStats
    {
        public List<double> Cpu = new(), Gpu = new(), CpuT = new(), GpuT = new(), Hot = new(), Pow = new(), Use = new(), MHz = new(), Usage = new();
        public double? LimitMin;
        public int Limited, Seconds;
        public Dictionary<string, double> FanMax = new();
        public HashSet<string> FanStopped = new();
        public long Errors;
        public string FirstError, Aborted;
        public List<string[]> Minutes = new();
        public Dictionary<int, double> CoreMHz = new();
        public List<double> Vrm = new(), Chip = new(), CpuPow = new();
        public Dictionary<string, double> DriveMax = new();
        public double? Pl1, Pl2;

        public static double Avg(List<double> l) => l.Count == 0 ? 0 : l.Average();
        public static double Steady(List<double> l) => l.Count == 0 ? 0 : l.Skip(l.Count / 4).Average();
        public static double? Max(List<double> l) => l.Count == 0 ? null : l.Max();
    }

    private async Task RunCheckupAsync(CkPlan plan)
    {
        _ckCts?.Cancel();
        var cts = _ckCts = new CancellationTokenSource();
        var ct = cts.Token;
        var report = new CheckupReport { Level = plan.Level, Customer = _ckCustomer, Technician = _ckTechnician, Contact = _ckContact };
        var snap = new MachineSnapshot { Date = report.Start, Level = plan.Level, Machine = report.Machine };
        var cores = CpuTopology.Cores();
        var adapter = Gpu.Adapters().FirstOrDefault(g => g.Luid == _benchGpuLuid) ?? Gpu.Adapters().FirstOrDefault();
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.AvailableFreeSpace > 2L << 30)
                              .OrderBy(d => string.Equals(d.Name, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
        if (!plan.AllDisks) drives = drives.Take(1).ToList();

        // Liste des étapes affichée, avec leur état
        var names = new List<string> { Loc.T("Checkup.InventorySnapshot"), Loc.T("Checkup.DeviceHealth"), Loc.T("Checkup.StabilityHistory") };
        if (plan.Idle) names.Add(Loc.T("Checkup.IdleMeasurements2"));
        if (plan.Cpu) names.Add(Loc.T("Common.Processor"));
        if (plan.Ram) names.Add(Loc.T("Checkup.Ram"));
        if (plan.Cores && cores.Count > 0) names.Add(Loc.T("Checkup.EachCore2"));
        if (plan.GpuStep && adapter != null) names.Add(Loc.T("Checkup.GraphicsCard"));
        if (plan.Stress && adapter != null) names.Add(Loc.T("Checkup.GraphicsStress"));
        if (plan.Mem) names.Add(Loc.T("Checkup.MemoryProcessorStability"));
        if (plan.Endurance) names.Add($"Endurance ({plan.EnduranceMin} min)");
        if (plan.Endurance && plan.Cooldown) names.Add(Loc.T("Checkup.Cooling"));
        if (plan.Disks && drives.Count > 0) names.Add(drives.Count > 1 ? Loc.T("Checkup.Drives") : Loc.T("Checkup.Drive"));
        if (plan.Net) names.Add(Loc.T("Checkup.Internet"));

        DeviceTestHost.Children.Clear();
        var title = TestText(Loc.F("Checkup.Running", Loc.T("Checkup.Level." + plan.Level).ToLowerInvariant()), 15, subtle: false);
        DeviceTestHost.Children.Add(title);
        DeviceTestHost.Children.Add(Bar(out var progress, "#7C5CFF", 8));
        var live = TestText("", 13, subtle: false);
        live.Margin = new Thickness(0, 10, 0, 8);
        DeviceTestHost.Children.Add(live);
        var list = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var rows = new Dictionary<string, (TextBlock icon, TextBlock text)>();
        foreach (var n in names)
        {
            var dp = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var icon = new TextBlock { Text = "", Style = (Style)FindResource("Glyph"), Opacity = 0.4, Width = 22, Margin = new Thickness(0, 2, 6, 0) };
            DockPanel.SetDock(icon, Dock.Left);
            dp.Children.Add(icon);
            var t = new TextBlock { Text = n, TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
            dp.Children.Add(t);
            list.Children.Add(dp);
            rows[n] = (icon, t);
        }
        DeviceTestHost.Children.Add(list);
        var temps = new LiveChart(Loc.T("Checkup.TemperaturesC")) { Height = 130, Margin = new Thickness(0, 0, 0, 10) };
        DeviceTestHost.Children.Add(temps);
        DeviceTestHost.Children.Add(TestButton("", Loc.T("Checkup.StopCheckupReportCovers"), () => cts.Cancel()));
        _testCleanup = () => { cts.Cancel(); };

        Sensors sensors = null;
        try { sensors = new Sensors(); sensors.Read(); } catch (Exception ex) { Log.Error("Capteurs", ex); }
        SetThreadExecutionState(0x80000000 | 0x1 | 0x2);
        int total = plan.EstimateSeconds(cores.Count, drives.Count);
        var started = DateTime.Now;

        void Progress() => progress.Width = Math.Min(1, (DateTime.Now - started).TotalSeconds / Math.Max(1, total)) * Math.Max(0, ((FrameworkElement)progress.Parent).ActualWidth);
        void Begin(string n) { if (rows.TryGetValue(n, out var r)) { r.icon.Text = ""; r.icon.Opacity = 1; r.icon.Foreground = (Brush)FindResource("Accent"); r.text.Opacity = 1; r.text.FontWeight = FontWeights.SemiBold; } live.Text = n + "…"; Progress(); }
        void End(string n, string result, DeviceStatus level = DeviceStatus.Ok)
        {
            if (!rows.TryGetValue(n, out var r)) return;
            var (_, c, glyph) = StatusLook(level);
            r.icon.Text = glyph; r.icon.Foreground = BrushOfStatic(c); r.text.FontWeight = FontWeights.Normal;
            r.text.Text = $"{n} — {result}";
            report.Op(n, result);
            Accessibility.Announce(r.text, $"{n} : {result}", interrupt: false);   // chaque étape terminée est lue
        }

        // Charge mesurée seconde par seconde (capteurs, débits, sécurité)
        async Task<PhaseStats> Phase(int seconds, CpuLoad cpu, GpuLoad gpu, string label, bool minutes = false, MemTest mem = null)
        {
            var st = new PhaseStats();
            long lf = 0, lg = 0; double ls = 0, lc = 0;
            var phaseStart = DateTime.Now;
            try
            {
                for (int i = 0; i < seconds && !ct.IsCancellationRequested; i++)
                {
                    try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
                    var s = sensors != null ? await Task.Run(() => { try { return sensors.Read(); } catch { return null; } }) : null;
                    st.Seconds++;
                    double cr = 0, gr = 0;
                    if (cpu != null) { var f = cpu.Flops; var fs = cpu.FmaSeconds; cr = fs > ls ? (f - lf) / (fs - ls) * cpu.Threads / 1e9 : 0; lf = f; ls = fs; if (i >= 2) st.Cpu.Add(cr); }
                    if (gpu != null) { var f = gpu.Flops; var c = gpu.ComputeSeconds; gr = c > lc ? (f - lg) / (c - lc) / 1e12 : 0; lg = f; lc = c; if (i >= 2 && gr > 0) st.Gpu.Add(gr); }
                    var g = s?.Gpus.FirstOrDefault(x => adapter != null && x.Luid == adapter.Luid) ?? s?.Gpus.FirstOrDefault();
                    if (s?.CpuTemp is double t) st.CpuT.Add(t);
                    if (g?.Temp is double gt) st.GpuT.Add(gt);
                    if (g?.Hotspot is double h) st.Hot.Add(h);
                    if (g?.PowerW is double pw) st.Pow.Add(pw);
                    if (g?.Usage is double gu) st.Use.Add(gu);
                    if (s?.CpuUsage is double cu) st.Usage.Add(cu);
                    if (s?.CpuMHz is double m) st.MHz.Add(m);
                    if (s?.VrmTemp is double vr) st.Vrm.Add(vr);
                    if (s?.ChipsetTemp is double chp) st.Chip.Add(chp);
                    if (s?.CpuPowerW is double cpw) st.CpuPow.Add(cpw);
                    st.Pl1 ??= s?.CpuPl1; st.Pl2 ??= s?.CpuPl2;
                    if (s != null) foreach (var (dn, dtv) in s.DriveTemps) st.DriveMax[dn] = Math.Max(st.DriveMax.GetValueOrDefault(dn), dtv);
                    if (s != null) foreach (var (lp, mhz) in s.CoreMHz) st.CoreMHz[lp] = mhz;
                    if (s?.CpuLimit is double lim && cpu != null && cpu.Threads > 1) { st.LimitMin = Math.Min(st.LimitMin ?? 100, lim); if (lim < 99) st.Limited++; }
                    if (s != null)
                        foreach (var fan in s.Fans)
                        {
                            if (fan.Rpm > st.FanMax.GetValueOrDefault(fan.Name)) st.FanMax[fan.Name] = fan.Rpm;
                            if (fan.Rpm < 1 && st.FanMax.GetValueOrDefault(fan.Name) > 200) st.FanStopped.Add(fan.Name);
                        }
                    st.Errors = (cpu?.Errors ?? 0) + (gpu?.Errors ?? 0) + (mem?.Errors ?? 0);
                    st.FirstError ??= cpu?.FirstError ?? (mem?.Errors > 0 ? Loc.T("Checkup.Memory") + mem.FirstError : null);
                    if (minutes && st.Seconds % 60 == 0)
                        st.Minutes.Add(new[] { $"{st.Seconds / 60} min", s?.CpuTemp is double a ? $"{a:0} °C" : "—", s?.CpuMHz is double b ? $"{b:0} MHz" : "—", $"{cr:0}",
                                               g?.Temp is double c2 ? $"{c2:0} °C" : "—", g?.Hotspot is double d ? $"{d:0} °C" : "—", g?.PowerW is double e ? $"{e:0} W" : "—", gpu != null ? $"{gr:0.00}" : "—" });
                    temps.Add(Loc.T("Common.Processor"), "#F59E0B", s?.CpuTemp);
                    if (adapter != null) temps.Add(Loc.T("Checkup.GraphicsCard"), "#22C55E", g?.Temp);
                    temps.Redraw();
                    live.Text = $"{label} · {st.Seconds / 60} min {st.Seconds % 60:00} s / {seconds / 60} min" + (mem != null ? Loc.F("Checkup.MemoryGbTbVerified", mem.BytesTested / 1073741824.0, mem.Verified / 1e12) : "")
                              + (cpu != null ? Loc.F("Checkup.ProcessorGflops", cr) : "") + (gpu != null ? Loc.F("Checkup.GraphicsCardTflops", gr) : "")
                              + (s?.CpuTemp is double t3 ? $" · {t3:0} °C" : "") + (g?.Temp is double t4 && gpu != null ? $" · GPU {t4:0} °C" : "") + (st.Errors > 0 ? " · " + Loc.Plural("Common.Errors", st.Errors) + " !" : "");
                    Progress();
                    if (gpu?.Failure != null) { st.Aborted = Loc.T("Checkup.GraphicsCard2") + gpu.Failure; break; }
                    if (s?.CpuTemp >= 98) { st.Aborted = Loc.F("Checkup.SafetyStopProcessorC", s.CpuTemp); break; }
                    if (g?.Temp is double gt2 && gpu != null && gt2 >= (g.TempMax is double gm ? gm - 2 : 95)) { st.Aborted = Loc.F("Checkup.SafetyStopGraphicsCard", gt2); break; }
                    if (st.Errors > 0 && (cpu?.Threads > 1 || gpu != null || mem != null)) { st.Aborted = mem?.Errors > 0 ? Loc.T("Checkup.MemoryError") : Loc.T("Checkup.CalculationError"); break; }
                    if (s?.VrmTemp >= 120) { st.Aborted = Loc.F("Checkup.SafetyStopVrmC", s.VrmTemp); break; }
                }
            }
            finally { cpu?.Dispose(); gpu?.Dispose(); mem?.Dispose(); }
            return st;
        }

        // Températures de la carte mère et des disques, consommation du processeur face à ses limites : relevés « dans la norme »
        var thermalDone = new HashSet<string>();
        void Thermals(PhaseStats st)
        {
            if (PhaseStats.Max(st.Vrm) is double v)
            {
                report.Measure(Loc.T("Checkup.Temperatures"), Loc.T("Checkup.PowerStageVrmMax"), $"{v:0} °C");
                if (thermalDone.Add("vrm") || v >= 95)
                    report.Add(v >= 110 ? DeviceStatus.Problem : v >= 95 ? DeviceStatus.Warning : DeviceStatus.Ok, Loc.T("Checkup.Motherboard"),
                        v >= 95 ? Loc.F("Checkup.ProcessorPowerStageVrm", v) : Loc.F("Checkup.PowerStageVrmC", v),
                        Loc.T("Checkup.ThresholdsUsed95C"),
                        v >= 95 ? Loc.T("Checkup.ImproveAirflowAroundSocket") : null);
                report.KeyFigures.Add((Loc.T("Checkup.VrmMax"), $"{v:0} °C"));
            }
            if (PhaseStats.Max(st.Chip) is double c) report.Measure(Loc.T("Checkup.Temperatures"), Loc.T("Checkup.ChipsetMax"), $"{c:0} °C", c >= 85 ? Loc.T("Checkup.High") : "normal");
            foreach (var (d, t) in st.DriveMax)
            {
                report.Measure(Loc.T("Checkup.Temperatures"), Loc.F("Checkup.DriveMax", d), $"{t:0} °C", t >= 80 ? Loc.T("Checkup.CriticalDriveSlowsDown") : t >= 70 ? Loc.T("Checkup.High") : "normal");
                if (t >= 70 && thermalDone.Add("ssd" + d))
                    report.Add(t >= 80 ? DeviceStatus.Problem : DeviceStatus.Warning, Loc.T("Checkup.Drives"), Loc.F("Checkup.DriveRunningHotC", d, t), Loc.T("Checkup.NvmeAutomaticSlowdownAround"), Loc.T("Checkup.AddHeatsinkSsdImprove"));
            }
            if (PhaseStats.Max(st.CpuPow) is double w)
            {
                report.Measure(Loc.T("Common.Processor"), Loc.T("Checkup.MaximumPowerDraw"), $"{w:0} W", st.Pl1 is double l1 ? Loc.F("Checkup.LimitsPl1WPl2", l1, st.Pl2) : null);
                if (st.Pl1 is double pl1 && thermalDone.Add("pl"))
                    report.Add(w > (st.Pl2 ?? pl1) * 1.05 ? DeviceStatus.Warning : DeviceStatus.Ok, Loc.T("Common.Processor"),
                        w > (st.Pl2 ?? pl1) * 1.05 ? Loc.F("Checkup.ProcessorDrawsWBeyond", w, pl1, st.Pl2)
                                                    : Loc.F("Checkup.ProcessorPowerDrawWithin", w, pl1, st.Pl2),
                        Loc.T("Checkup.HwinfoCpuPackagePower"), w > (st.Pl2 ?? pl1) * 1.05 ? Loc.T("Checkup.ApplyIntelAmdLimits") : null);
            }
        }

        var facts = (SystemInventory.Facts)null;
        try
        {
            // 1. Inventaire et instantané
            var n = names[0]; Begin(n);
            facts = await Task.Run(() => SystemInventory.Collect(report));
            await Task.Run(snap.CaptureInstallation);
            snap.Windows = $"{facts.Os} {facts.OsVersion}"; snap.Build = facts.Build; snap.Bios = facts.Bios + (facts.BiosReleased is DateTime br ? $" ({br:yyyy-MM-dd})" : "");
            snap.Board = facts.Board; snap.Cpu = facts.Cpu; snap.Ram = Loc.F("Checkup.GbMtModule", facts.RamInstalled / 1073741824.0, facts.RamType, facts.RamConfigured, facts.RamModules);
            snap.Gpus = facts.Gpus.Select(g => $"{g.Name} {g.Driver}").ToList(); snap.Disks = facts.Disks.Select(d => $"{d.Name} {d.Size}").ToList();
            if (sensors?.Read().CpuTemp == null)
                report.Add(DeviceStatus.Info, Loc.T("Checkup.Sensors"), Loc.T("Checkup.ProcessorTemperatureFansWere"),
                           _sensorIssue ?? (_benchManaged ? Loc.T("Checkup.HwinfoDidnTProvide") : Loc.T("Checkup.NoMonitoringProgramOpen")),
                           ThirdPartyTools ? Loc.T("Checkup.CheckProcessorTemperatureFans")
                                           : Loc.T("Checkup.OpenHwinfoLibrehardwaremonitorBefore"));
            if (facts.PowerPlan != null && facts.PowerPlan.Contains("conomi", StringComparison.OrdinalIgnoreCase) && !facts.Laptop)
                report.Add(DeviceStatus.Warning, Loc.T("Checkup.Power"), Loc.T("Checkup.PcPowerSaverMode"),
                           Loc.F("Checkup.ActivePowerMode", facts.PowerPlan), Loc.T("Checkup.SwitchBalancedHighPerformance"));
            if (facts.LastBoot is DateTime lb && (DateTime.Now - lb).TotalDays > 30)
                report.Add(DeviceStatus.Info, Loc.T("Checkup.System"), Loc.F("Checkup.PcHasnTRestarted", (DateTime.Now - lb).TotalDays), Loc.T("Checkup.WindowsFastStartupShut"),
                           Loc.T("Checkup.RestartingNotShuttingDown"));
            if (facts.BiosReleased is DateTime bd && (DateTime.Now - bd).TotalDays > 3 * 365)
                report.Add(DeviceStatus.Info, "BIOS", Loc.F("Checkup.BiosDatesNewerVersions", bd),
                           Loc.F("Checkup.Motherboard2", facts.Bios, bd, facts.Board), Loc.T("Checkup.CheckMotherboardManufacturerWebsite"));
            if (facts.GpuDriverDate is DateTime gd && (DateTime.Now - gd).TotalDays > 365)
                report.Add(DeviceStatus.Info, Loc.T("Checkup.GraphicsCard"), Loc.F("Checkup.GraphicsDriverDates", gd), string.Join(" · ", facts.Gpus.Select(g => $"{g.Name} {g.Driver}")),
                           Loc.T("Checkup.UpdateCentrePcUpdates"));
            var micro = CpuMicrocode.Assess(facts.Cpu);
            if (CpuMicrocode.Affected(facts.Cpu))
                report.Add(micro.level, Loc.T("Common.Processor"), micro.text, micro.tech,
                           micro.level == DeviceStatus.Ok ? null : Loc.T("Checkup.UpdateBiosMotherboardManufacturer"));
            if (facts.SecureBoot == Loc.T("Checkup.Off"))
                report.Add(DeviceStatus.Info, Loc.T("Checkup.Security"), Loc.T("Checkup.SecureBootTurnedOff"), "UEFISecureBootEnabled = 0.", Loc.T("Checkup.TurningBiosProtectsAgainst"));
            End(n, Loc.F("Checkup.GbGraphicsCardDrive", facts.Cpu, facts.RamInstalled / 1073741824.0, facts.Gpus.Count, facts.Disks.Count, snap.Apps.Count, snap.Drivers.Count, snap.Updates.Count));

            // 2. Santé des périphériques
            n = names[1]; Begin(n);
            int healthIssues = 0;
            foreach (var key in new[] { "windows", "problems", "storage", "memory", "display", "network", "battery", "audio" })
            {
                if (ct.IsCancellationRequested) break;
                DeviceCard card = null;
                try { card = await DeviceHealth.Collector(key)(); } catch { }
                if (card == null) continue;
                report.Inventory.Add((Loc.F("Checkup.Status", card.Title), card.Lines.Select(l => ("", l)).Concat(card.Groups.SelectMany(g => g.Gauges.Select(x => ($"{g.Title} {x.Label}", x.Detail)))).ToList()));
                foreach (var issue in card.Issues.Where(i => !i.Text.StartsWith(Loc.T("Checkup.FixedCentrePc"))))
                {
                    report.Add(issue.Level, card.Title, issue.Text, "");
                    if (issue.Level >= DeviceStatus.Warning) healthIssues++;
                }
            }
            End(n, healthIssues == 0 ? Loc.T("Checkup.NoProblems") : Loc.F("Checkup.ItemCheck", healthIssues), healthIssues == 0 ? DeviceStatus.Ok : DeviceStatus.Warning);

            // 3. Historique de stabilité
            n = names[2]; Begin(n);
            var h = await Task.Run(StabilityHistory.Collect);
            snap.Metrics["Écrans bleus (30 j)"] = h.BlueScreens.Count;
            snap.Metrics["Arrêts brutaux (30 j)"] = h.UnexpectedShutdowns.Count;
            report.KeyFigures.Insert(0, (Loc.T("Checkup.Incidents30Days"), h.BlueScreens.Count + h.UnexpectedShutdowns.Count + h.WheaErrors == 0 ? Loc.T("Checkup.NoneM") : Loc.F("Checkup.BlueScreenShutdown", h.BlueScreens.Count, h.UnexpectedShutdowns.Count)));
            report.Measure(Loc.T("Checkup.Stability30Days"), Loc.T("Checkup.BlueScreens"), h.BlueScreens.Count.ToString(), string.Join(", ", h.BlueScreens.Take(5).Select(b => Loc.F("Checkup.CodeShortDate", b.When, b.Code))));
            report.Measure(Loc.T("Checkup.Stability30Days"), Loc.T("Checkup.UnexpectedShutdownsKernelPower"), h.UnexpectedShutdowns.Count.ToString());
            report.Measure(Loc.T("Checkup.Stability30Days"), Loc.T("Checkup.WheaHardwareErrors"), Loc.F("Checkup.ErrorCorrected", h.WheaErrors, h.WheaWarnings));
            report.Measure(Loc.T("Checkup.Stability30Days"), Loc.T("Checkup.GraphicsDriverResetsDisplay"), h.GpuDriverResets.ToString());
            report.Measure(Loc.T("Checkup.Stability30Days"), Loc.T("Checkup.DiskErrorsDiskNtfs"), h.DiskErrors.ToString());
            AddStorageToReport(report);
            if (h.AppCrashes.Count > 0) report.Measure(Loc.T("Checkup.Stability30Days"), Loc.T("Checkup.AppsCrash"), string.Join(", ", h.AppCrashes.Select(a => $"{a.App} ({a.Count})")));
            var hl = DeviceStatus.Ok;
            if (h.BlueScreens.Count > 0)
            {
                hl = DeviceStatus.Problem;
                report.Add(DeviceStatus.Problem, Loc.T("Checkup.Stability"), Loc.F("Checkup.BlueScreenLast30", h.BlueScreens.Count),
                    Loc.T("Checkup.StopCodes") + string.Join(", ", h.BlueScreens.Select(b => Loc.F("Checkup.CodeOn", b.Code, b.When))),
                    Loc.T("Checkup.CodesIndicateCauseDriver"));
            }
            if (h.UnexpectedShutdowns.Count > h.BlueScreens.Count)
            {
                hl = (DeviceStatus)Math.Max((int)hl, (int)DeviceStatus.Warning);
                report.Add(DeviceStatus.Warning, Loc.T("Checkup.Stability"), Loc.F("Checkup.UnexpectedShutdownPcTurned", h.UnexpectedShutdowns.Count),
                    "Kernel-Power 41 : " + string.Join(", ", h.UnexpectedShutdowns.Take(5).Select(d => d.ToString("g"))),
                    Loc.T("Checkup.PowerCutButtonHeld"));
            }
            if (h.WheaErrors > 0 || h.WheaWarnings > 0)
            {
                var lvl = h.WheaErrors > 0 ? DeviceStatus.Problem : DeviceStatus.Warning;
                hl = (DeviceStatus)Math.Max((int)hl, (int)lvl);
                report.Add(lvl, Loc.T("Checkup.Hardware"), Loc.F("Checkup.HardwareReportedErrorWindows", h.WheaErrors + h.WheaWarnings),
                    Loc.F("Checkup.WheaLoggerSeriousError", h.WheaErrors, h.WheaWarnings) + string.Join(" | ", h.WheaDetails), Loc.T("Checkup.OftenUnstableOverclockXmp"));
            }
            if (h.GpuDriverResets > 0)
            {
                hl = (DeviceStatus)Math.Max((int)hl, (int)DeviceStatus.Warning);
                report.Add(DeviceStatus.Warning, Loc.T("Checkup.GraphicsCard"), Loc.F("Checkup.GraphicsDriverStoppedResponding", h.GpuDriverResets),
                    Loc.F("Checkup.Display4101Last", h.LastGpuReset), Loc.T("Checkup.UpdateReinstallGraphicsDriver"));
            }
            if (h.DiskErrors > 0)
            {
                hl = DeviceStatus.Problem;
                report.Add(DeviceStatus.Problem, Loc.T("Checkup.Drives"), Loc.F("Checkup.WindowsRecordedReadWrite", h.DiskErrors),
                    Loc.F("Checkup.DiskNtfsStornvmeLogs", h.LastDiskError), Loc.T("Checkup.BackUpImportantFiles"));
            }
            if (h.AppCrashes.Count > 0)
                report.Add(DeviceStatus.Info, Loc.T("Checkup.Apps"), Loc.F("Checkup.AppCrashes", string.Join(", ", h.AppCrashes.Take(3).Select(a => a.App))),
                    string.Join(", ", h.AppCrashes.Select(a => Loc.F("Checkup.Text", a.App, a.Count))));
            if (hl == DeviceStatus.Ok) report.Add(DeviceStatus.Ok, Loc.T("Checkup.Stability"), Loc.T("Checkup.NoBlueScreenUnexpected"), Loc.T("Checkup.SystemLogsWer1001"));
            End(n, hl == DeviceStatus.Ok ? Loc.T("Checkup.NoIncidents30Days") : Loc.T("Checkup.IncidentsRecorded"), hl);

            // 4. Repos
            if (plan.Idle && !ct.IsCancellationRequested)
            {
                n = Loc.T("Checkup.IdleMeasurements2"); Begin(n);
                var st = await Phase(plan.IdleSec, null, null, Loc.T("Checkup.IdleNothingShouldRunning"));
                double use = PhaseStats.Avg(st.Usage);
                report.Measure(Loc.T("Checkup.Idle"), Loc.T("Checkup.ProcessorUsage"), $"{use:0} %");
                if (st.CpuT.Count > 0) { report.Measure(Loc.T("Checkup.Idle"), Loc.T("Checkup.ProcessorTemperature"), $"{PhaseStats.Avg(st.CpuT):0} °C"); snap.Metrics["Processeur au repos °C"] = Math.Round(PhaseStats.Avg(st.CpuT)); }
                if (st.GpuT.Count > 0) report.Measure(Loc.T("Checkup.Idle"), Loc.T("Checkup.GraphicsCardTemperature"), $"{PhaseStats.Avg(st.GpuT):0} °C");
                foreach (var (fan, rpm) in st.FanMax) report.Measure(Loc.T("Checkup.Idle"), Loc.F("Checkup.FanN", fan), $"{rpm:0} {Loc.T("Unit.Rpm")}");
                var lvl = DeviceStatus.Ok;
                if (use > 20)
                {
                    lvl = DeviceStatus.Warning;
                    report.Add(DeviceStatus.Warning, Loc.T("Common.Processor"), Loc.F("Checkup.WithoutLaunchingAnythingProcessor", use),
                        Loc.F("Checkup.AverageProcessorUtilityOver", st.Seconds, use), Loc.T("Checkup.CheckTaskManagerProcesses"));
                }
                if (PhaseStats.Avg(st.CpuT) > 60 && !facts.Laptop)
                {
                    lvl = DeviceStatus.Warning;
                    report.Add(DeviceStatus.Warning, Loc.T("Checkup.Cooling"), Loc.F("Checkup.ProcessorAlreadyCIdle", PhaseStats.Avg(st.CpuT)),
                        Loc.F("Checkup.AverageOverUsage", st.Seconds, use), Loc.T("Checkup.CheckCpuCoolerFirmly"));
                }
                End(n, Loc.F("Checkup.Processor", use) + (st.CpuT.Count > 0 ? $", {PhaseStats.Avg(st.CpuT):0} °C" : ""), lvl);
            }

            // 5. Processeur
            double single = 0, all = 0;
            if (plan.Cpu && !ct.IsCancellationRequested)
            {
                n = Loc.T("Common.Processor"); Begin(n);
                // Fixée sur un cœur de performance : sinon Windows peut placer la mesure sur un cœur d'efficacité, bien plus lent
                int fastCore = CpuTopology.FastestLogical();
                var s1 = await Phase(plan.CpuSingleSec, fastCore >= 0 ? new CpuLoad(1, fastCore) : new CpuLoad(1), null, Loc.T("Checkup.Processor1Core"));
                var cpuAll = new CpuLoad(Environment.ProcessorCount);
                var s2 = await Phase(plan.CpuAllSec, cpuAll, null, Loc.F("Checkup.ProcessorThreadsN", Environment.ProcessorCount));
                single = PhaseStats.Steady(s1.Cpu); all = PhaseStats.Steady(s2.Cpu);
                report.Measure(Loc.T("Common.Processor"), Loc.T("Checkup.SingleCoreCalculation"), $"{single:0} GFLOPS", PhaseStats.Max(s1.MHz) is double m1 ? Loc.F("Checkup.UpMhz", m1) : null);
                report.Measure(Loc.T("Common.Processor"), Loc.F("Checkup.CalculationThreads", Environment.ProcessorCount), $"{all:0} GFLOPS", PhaseStats.Avg(s2.MHz) > 0 ? Loc.F("Checkup.MhzAverage", PhaseStats.Avg(s2.MHz)) : null);
                report.Measure(Loc.T("Common.Processor"), Loc.T("Checkup.Sha256HashingAll"), $"{cpuAll.HashRate / 1e9:0.0} {Loc.T("Unit.GBps")}");
                report.Measure(Loc.T("Common.Processor"), Loc.T("Checkup.BrotliCompressionAllThreads"), $"{cpuAll.CompressRate / 1e6:0} {Loc.T("Unit.MBps")}");
                if (PhaseStats.Max(s2.CpuT) is double tmax) report.Measure(Loc.T("Common.Processor"), Loc.T("Checkup.MaximumTemperatureShortLoad"), $"{tmax:0} °C");
                snap.Metrics["Processeur 1 cœur GFLOPS"] = Math.Round(single); snap.Metrics["Processeur tous les cœurs GFLOPS"] = Math.Round(all);
                long errs = s1.Errors + s2.Errors;
                if (errs > 0) report.Add(DeviceStatus.Problem, Loc.T("Common.Processor"), Loc.T("Checkup.ProcessorMadeCalculationErrors"),
                                         Loc.F("Checkup.ErrorsDetail", Loc.Plural("Common.Errors", errs), s1.FirstError ?? s2.FirstError), Loc.T("Checkup.GoBackBiosFactory"));
                report.KeyFigures.Add((Loc.T("Checkup.Processor1Core"), $"{single:0} GFLOPS"));
                report.KeyFigures.Add((Loc.T("Checkup.ProcessorAllCores"), $"{all:0} GFLOPS"));
                End(n, Loc.F("Checkup.Gflops1CoreGflops", single, all) + (errs > 0 ? ", " + Loc.Plural("Common.Errors", errs) : Loc.T("Checkup.CorrectCalculations")), errs > 0 ? DeviceStatus.Problem : DeviceStatus.Ok);
            }

            // 6. Mémoire vive
            if (plan.Ram && !ct.IsCancellationRequested)
            {
                n = Loc.T("Checkup.Ram"); Begin(n);
                double gbs = await Task.Run(() => MemoryBench.MeasureGBs(5, ct));
                double theory = facts.RamConfigured * 8.0 * Math.Max(1, Math.Min(2, facts.RamModules)) / 1000;
                report.Measure(Loc.T("Checkup.Ram"), Loc.T("Checkup.CopyThroughputReadWrite"), $"{gbs:0} {Loc.T("Unit.GBps")}", theory > 0 ? Loc.F("Checkup.TheoreticalMaximumGbChannel", theory, Math.Min(2, Math.Max(1, facts.RamModules)), facts.RamConfigured) : null);
                report.KeyFigures.Add((Loc.T("Checkup.Ram"), $"{gbs:0} {Loc.T("Unit.GBps")}"));
                if (facts.RamRated > facts.RamConfigured + 150 && facts.RamConfigured > 0)
                    report.Measure(Loc.T("Checkup.Ram"), Loc.T("Checkup.XmpExpoProfile"), Loc.F("Checkup.GbTheoretical", facts.RamRated * 8.0 * Math.Max(1, Math.Min(2, facts.RamModules)) / 1000),
                                   Loc.F("Checkup.ModulesRatedMtThroughput", facts.RamRated, (facts.RamRated / (double)facts.RamConfigured - 1) * 100));
                snap.Metrics["Mémoire Go/s"] = Math.Round(gbs);
                End(n, $"{gbs:0} {Loc.T("Unit.GBps")}" + (theory > 0 ? Loc.F("Checkup.TheoreticalGb", theory) : ""));
            }

            // 7. Chaque cœur
            if (plan.Cores && cores.Count > 0 && !ct.IsCancellationRequested)
            {
                n = Loc.T("Checkup.EachCore2"); Begin(n);
                bool hybrid = cores.Select(c => c.Efficiency).Distinct().Count() > 1;
                int perf = cores.Max(c => c.Efficiency);
                var res = new List<(CpuCore core, double gflops, double mhz, long errors)>();
                foreach (var c in cores)
                {
                    if (ct.IsCancellationRequested) break;
                    var st = await Phase(plan.CoreSec, new CpuLoad(1, c.FirstLogical), null, Loc.F("Checkup.Core", c.Index + 1, cores.Count) + (hybrid ? (c.Efficiency == perf ? " (P)" : " (E)") : ""));
                    res.Add((c, PhaseStats.Steady(st.Cpu), st.CoreMHz.GetValueOrDefault(c.FirstLogical), st.Errors));
                }
                var table = res.Select(r => new[] { Loc.F("Checkup.Core2", r.core.Index + 1), hybrid ? (r.core.Efficiency == perf ? "performance" : Loc.T("Checkup.Efficiency")) : "—", $"{r.core.FirstLogical}",
                                                   $"{r.gflops:0}", r.mhz > 0 ? $"{r.mhz:0}" : "—", r.errors == 0 ? Loc.T("Checkup.NoneF") : r.errors.ToString() }).ToList();
                report.Tables.Add((Loc.T("Checkup.CoreCoreTest"), new[] { Loc.T("Checkup.Core3"), Loc.T("Checkup.Col.Type"), Loc.T("Checkup.LogicalProcessor"), "GFLOPS", "MHz", Loc.T("Checkup.Col.Errors") }, table));
                var bad = res.Where(r => r.errors > 0).ToList();
                var slow = new List<string>();
                foreach (var grp in res.Where(r => r.errors == 0 && r.gflops > 0).GroupBy(r => r.core.Efficiency))
                {
                    var l = grp.OrderBy(r => r.gflops).ToList();
                    if (l.Count < 2) continue;
                    double med = l[l.Count / 2].gflops;
                    slow.AddRange(l.Where(r => r.gflops < med * 0.85).Select(r => Loc.F("Checkup.CoreSlower", r.core.Index + 1, (1 - r.gflops / med) * 100)));
                }
                if (bad.Count > 0)
                    report.Add(DeviceStatus.Problem, Loc.T("Common.Processor"), Loc.F("Checkup.CoreMakeCalculationErrors", bad.Count),
                        string.Join(", ", bad.Select(b => Loc.F("Checkup.CoreLogicalError", b.core.Index + 1, b.core.FirstLogical, b.errors))), Loc.T("Checkup.PerCoreVoltageSetting"));
                else if (slow.Count > 0)
                    report.Add(DeviceStatus.Warning, Loc.T("Common.Processor"), Loc.T("Checkup.OneMoreCoresClearly"), string.Join(", ", slow), Loc.T("Checkup.RunTestAgainIf"));
                else if (res.Count == cores.Count)
                    report.Add(DeviceStatus.Ok, Loc.T("Common.Processor"), Loc.F("Checkup.CoresStableConsistent", res.Count), string.Join(" · ", res.GroupBy(r => r.core.Efficiency).OrderByDescending(g => g.Key)
                        .Select(g => Loc.F("Checkup.CoreGroup", hybrid ? (g.Key == perf ? "P" : "E") : Loc.T("Checkup.Cores"), g.Min(r => r.gflops), g.Max(r => r.gflops), g.Where(r => r.mhz > 0).Select(r => r.mhz).DefaultIfEmpty(0).Max()))));
                End(n, bad.Count > 0 ? Loc.F("Checkup.UnstableCore", bad.Count) : slow.Count > 0 ? Loc.F("Checkup.SlowerCore", slow.Count) : Loc.F("Checkup.StableCores", res.Count),
                    bad.Count > 0 ? DeviceStatus.Problem : slow.Count > 0 ? DeviceStatus.Warning : DeviceStatus.Ok);
            }

            // 8. Carte graphique
            if (plan.GpuStep && adapter != null && !ct.IsCancellationRequested)
            {
                n = Loc.T("Checkup.GraphicsCard"); Begin(n);
                var gl = new GpuLoad(adapter);
                var st = await Phase(plan.GpuSec, null, gl, adapter.Name);
                double tf = PhaseStats.Steady(st.Gpu);
                report.Measure(Loc.T("Checkup.GraphicsCard"), Loc.T("Checkup.Calculation"), $"{tf:0.00} TFLOPS", adapter.Name);
                report.Measure(Loc.T("Checkup.GraphicsCard"), Loc.T("Checkup.VideoMemory"), $"{gl.MemoryRate / 1e9:0} {Loc.T("Unit.GBps")}");
                if (st.Use.Count > 0) report.Measure(Loc.T("Checkup.GraphicsCard"), Loc.T("Checkup.AverageLoad"), $"{PhaseStats.Avg(st.Use):0} %");
                if (PhaseStats.Max(st.Pow) is double pw) report.Measure(Loc.T("Checkup.GraphicsCard"), Loc.T("Checkup.MaximumPowerDraw"), $"{pw:0} W");
                if (PhaseStats.Max(st.GpuT) is double gt) report.Measure(Loc.T("Checkup.GraphicsCard"), Loc.T("Checkup.MaximumTemperatureShortLoad"), $"{gt:0} °C" + (PhaseStats.Max(st.Hot) is double hh ? Loc.F("Checkup.HotSpotC", hh) : ""));
                snap.Metrics["Carte graphique TFLOPS"] = Math.Round(tf, 2); snap.Metrics["Mémoire vidéo Go/s"] = Math.Round(gl.MemoryRate / 1e9);
                if (st.Errors > 0 || st.Aborted != null)
                    report.Add(DeviceStatus.Problem, Loc.T("Checkup.GraphicsCard"), Loc.T("Checkup.GraphicsCardMadeCalculation"), Loc.F("Checkup.ErrorsAborted", Loc.Plural("Common.Errors", st.Errors), st.Aborted),
                               Loc.T("Checkup.GoBackFactoryFrequencies"));
                report.KeyFigures.Add((Loc.T("Checkup.GraphicsCard"), $"{tf:0.0} TFLOPS"));
                End(n, Loc.F("Checkup.TflopsMemoryGb", tf, gl.MemoryRate / 1e9) + (st.Use.Count > 0 ? Loc.F("Checkup.Loaded", PhaseStats.Avg(st.Use)) : ""), st.Errors > 0 ? DeviceStatus.Problem : DeviceStatus.Ok);
            }

            // 8 ter. Test de contrainte graphique (façon 3DMark : stabilité = pire boucle / meilleure boucle, réussi à 97 %)
            if (plan.Stress && adapter != null && !ct.IsCancellationRequested)
            {
                n = Loc.T("Checkup.GraphicsStress"); Begin(n);
                int loopSec = plan.StressLoops >= 20 ? 60 : 30;
                var sr = await GraphicsStressAsync(adapter, plan.StressLoops, loopSec, sensors, (loop, fps, g) =>
                {
                    live.Text = Loc.F("Checkup.GraphicsStressLoopFrames", loop + 1, plan.StressLoops, fps) + (g?.Temp is double t ? $" · {t:0} °C" : "") + (g?.PowerW is double p ? $" · {p:0} W" : "");
                    temps.Add(Loc.T("Checkup.GraphicsCard"), "#22C55E", g?.Temp);
                    temps.Redraw();
                    Progress();
                }, ct);
                if (sr.LoopFps.Count > 0)
                    report.Tables.Add((Loc.T("Checkup.GraphicsStressLoopLoop"), new[] { Loc.T("Checkup.Loop"), Loc.T("Checkup.FramesPerSecond"), Loc.T("Checkup.Best") },
                        sr.LoopFps.Select((f, i) => new[] { $"{i + 1}", $"{f:0.0}", $"{f / sr.LoopFps.Max() * 100:0.0} %" }).ToList()));
                report.Measure(Loc.T("Checkup.GraphicsCard"), Loc.T("Checkup.StressStability"), sr.LoopFps.Count >= 2 ? $"{sr.Stability:0.0} %" : "—", Loc.F("Checkup.Loops25601440Passed", sr.LoopFps.Count, loopSec));
                if (sr.LoopFps.Count > 0) report.Measure(Loc.T("Checkup.GraphicsCard"), Loc.T("Checkup.StressFramesPerSecond"), $"{sr.LoopFps.Average():0.0}", Loc.F("Checkup.FromTo", sr.LoopFps.Min(), sr.LoopFps.Max()));
                if (sr.GpuTempMax is double sgt) report.Measure(Loc.T("Checkup.GraphicsCard"), Loc.T("Checkup.StressMaxTemperature"), $"{sgt:0} °C" + (sr.HotspotMax is double sh ? Loc.F("Checkup.HotSpotC", sh) : ""));
                if (sr.PowerMax is double spw) report.Measure(Loc.T("Checkup.GraphicsCard"), Loc.T("Checkup.StressMaxPowerDraw"), $"{spw:0} W", sr.ClockAvg is double sca ? Loc.F("Checkup.AverageFrequencyMhz", sca) : null);
                snap.Metrics["Contrainte graphique stabilité %"] = Math.Round(sr.Stability, 1);
                if (sr.LoopFps.Count > 0) snap.Metrics["Contrainte graphique images/s"] = Math.Round(sr.LoopFps.Average(), 1);
                DeviceStatus lvl = sr.Failure != null ? DeviceStatus.Problem : sr.LoopFps.Count < 2 ? DeviceStatus.Info : sr.Stability >= 97 ? DeviceStatus.Ok : sr.Stability >= 90 ? DeviceStatus.Warning : DeviceStatus.Problem;
                if (sr.Failure != null)
                    report.Add(DeviceStatus.Problem, Loc.T("Checkup.GraphicsCard"), Loc.F("Checkup.GraphicsStressTestFailed", sr.Failure), Loc.F("Checkup.LoopCompleted", sr.LoopFps.Count),
                               Loc.T("Checkup.GraphicsDriverReinstallCard"));
                else if (sr.LoopFps.Count >= 2)
                    report.Add(lvl, Loc.T("Checkup.GraphicsCard"), sr.Stability >= 97
                            ? Loc.F("Checkup.GraphicsStressTestPassed", sr.Stability)
                            : Loc.F("Checkup.GraphicsStressTestFailed2", sr.Stability),
                        Loc.F("Checkup.LoopsFrames", sr.LoopFps.Count, loopSec, sr.LoopFps.Min(), sr.LoopFps.Max()) + (sr.GpuTempMax is double t1 ? $", {t1:0} °C max" : "") + (sr.PowerMax is double p1 ? $", {p1:0} W max" : ""),
                        sr.Stability >= 97 ? null : Loc.T("Checkup.UsualCauseHeatCase"));
                report.KeyFigures.Add((Loc.T("Checkup.GraphicsStress"), sr.LoopFps.Count >= 2 ? $"{sr.Stability:0.0} %" : "—"));
                End(n, sr.LoopFps.Count >= 2 ? Loc.F("Checkup.StabilityOverLoops", sr.Stability, sr.LoopFps.Count) : sr.Failure ?? Loc.T("Checkup.Interrupted"), lvl);
            }

            // 8 bis. Stabilité mémoire + processeur (façon OCCT)
            if (plan.Mem && !ct.IsCancellationRequested)
            {
                n = Loc.T("Checkup.MemoryProcessorStability"); Begin(n);
                int th = Environment.ProcessorCount;
                var mt = new MemTest(Math.Max(2, th / 2));
                var st = await Phase(plan.MemMin * 60, new CpuLoad(Math.Max(1, th - th / 2)), null, Loc.T("Checkup.MemoryProcessorStability"), minutes: true, mem: mt);
                double pct = facts.RamUsable > 0 ? mt.BytesTested * 100.0 / facts.RamUsable : 0;
                report.Measure(Loc.T("Checkup.Stability"), Loc.T("Checkup.MemoryTested"), $"{mt.BytesTested / 1073741824.0:0.#} {Loc.T("Unit.GB")}", Loc.F("Checkup.MemoryRestUsedWindows", pct));
                report.Measure(Loc.T("Checkup.Stability"), Loc.T("Checkup.DataWrittenVerified"), $"{mt.Verified / 1e12:0.##} {Loc.T("Unit.TB")}", Loc.F("Checkup.FullPassEs4", mt.Passes));
                report.Measure(Loc.T("Checkup.Stability"), Loc.T("Checkup.Duration"), $"{st.Seconds / 60} min {st.Seconds % 60:00} s", Loc.F("Checkup.TargetMin", plan.MemMin));
                if (st.Minutes.Count > 0) report.Tables.Add((Loc.T("Checkup.MemoryProcessorStabilityMinute"), new[] { Loc.T("Checkup.Col.Time"), Loc.T("Common.Processor"), Loc.T("Checkup.Frequency"), "GFLOPS", "—", "—", "—", "—" }, st.Minutes));
                snap.Metrics["Stabilité : erreurs"] = st.Errors;
                DeviceStatus lvl;
                if (st.Errors > 0 || st.Aborted != null)
                {
                    lvl = DeviceStatus.Problem;
                    bool memErr = mt.Errors > 0;
                    report.Add(DeviceStatus.Problem, Loc.T("Checkup.Stability"), memErr ? Loc.F("Checkup.MemoryMadeErrorsMin", st.Seconds / 60)
                                                                         : Loc.F("Checkup.StabilityFailed", st.Aborted ?? Loc.T("Checkup.CalculationError")),
                        Loc.F("Checkup.MemoryErrorCalculationError", mt.Errors, mt.FirstError, st.Errors - mt.Errors, mt.BytesTested / 1073741824.0),
                        memErr ? Loc.T("Checkup.TurnOffXmpExpo")
                               : Loc.T("Checkup.GoBackBiosFactory2"));
                }
                else
                {
                    lvl = DeviceStatus.Ok;
                    report.Add(DeviceStatus.Ok, Loc.T("Checkup.Stability"), Loc.F("Checkup.NoErrorsMinutesMemory", st.Seconds / 60, mt.BytesTested / 1073741824.0),
                        Loc.F("Checkup.TbVerifiedPassEs", mt.Verified / 1e12, mt.Passes));
                    if (plan.MemMin < 60)
                        report.Add(DeviceStatus.Info, Loc.T("Checkup.Stability"), Loc.F("Checkup.MinTestFullValidation", plan.MemMin), "");
                }
                report.KeyFigures.Add((Loc.T("Checkup.MemoryProcessorStability"), st.Errors == 0 && st.Aborted == null ? Loc.F("Checkup.0ErrorsMin", st.Seconds / 60) : Loc.T("Checkup.Failed")));
                Thermals(st);
                End(n, st.Errors == 0 && st.Aborted == null ? Loc.F("Checkup.NoErrorsMinGb", st.Seconds / 60, mt.BytesTested / 1073741824.0) : st.Aborted ?? Loc.Plural("Common.Errors", st.Errors), lvl);
            }

            // 9. Endurance + 10. Refroidissement
            if (plan.Endurance && !ct.IsCancellationRequested)
            {
                n = $"Endurance ({plan.EnduranceMin} min)"; Begin(n);
                GpuLoad gl = adapter != null ? new GpuLoad(adapter) : null;
                var st = await Phase(plan.EnduranceMin * 60, new CpuLoad(Environment.ProcessorCount), gl, Loc.T("Checkup.ProcessorGraphicsCardEndurance"), minutes: true);
                Thermals(st);
                if (st.Minutes.Count > 0) report.Tables.Add((Loc.T("Checkup.EnduranceMinuteMinute"), new[] { Loc.T("Checkup.Col.Time"), Loc.T("Common.Processor"), Loc.T("Checkup.Frequency"), "GFLOPS", Loc.T("Checkup.GraphicsCard"), Loc.T("Checkup.HotSpot"), Loc.T("Checkup.Col.Power"), "TFLOPS" }, st.Minutes));
                var lvl = DeviceStatus.Ok;
                var tech = new List<string>();
                double cStart = st.Cpu.Take(Math.Max(1, st.Cpu.Count / 6)).DefaultIfEmpty(0).Average(), cEnd = st.Cpu.Skip(st.Cpu.Count * 5 / 6).DefaultIfEmpty(0).Average();
                double gStart = st.Gpu.Take(Math.Max(1, st.Gpu.Count / 6)).DefaultIfEmpty(0).Average(), gEnd = st.Gpu.Skip(st.Gpu.Count * 5 / 6).DefaultIfEmpty(0).Average();
                double cDrop = cStart > 0 ? (1 - cEnd / cStart) * 100 : 0, gDrop = gStart > 0 ? (1 - gEnd / gStart) * 100 : 0;
                double limitedPct = st.Seconds > 0 ? st.Limited * 100.0 / st.Seconds : 0;
                tech.Add(Loc.F("Checkup.DurationProcessorGflopsThrottled", st.Seconds, cStart, cEnd, -cDrop, limitedPct, st.LimitMin));
                if (gl != null) tech.Add(Loc.F("Checkup.GraphicsCardTflops2", gStart, gEnd, -gDrop));
                if (PhaseStats.Max(st.CpuT) is double ct1) { tech.Add(Loc.F("Checkup.ProcessorMaxC", ct1)); snap.Metrics["Processeur en charge °C"] = Math.Round(ct1); report.KeyFigures.Add((Loc.T("Checkup.ProcessorUnderLoadMax"), $"{ct1:0} °C")); }
                if (PhaseStats.Max(st.GpuT) is double gt1) { tech.Add(Loc.F("Checkup.GraphicsCardMaxC", gt1)); snap.Metrics["Carte graphique en charge °C"] = Math.Round(gt1); report.KeyFigures.Add((Loc.T("Checkup.GraphicsCardUnderLoad"), $"{gt1:0} °C")); }
                if (PhaseStats.Max(st.Hot) is double hs1) tech.Add(Loc.F("Checkup.HotSpotMaxC", hs1));
                if (PhaseStats.Max(st.Pow) is double pw1) tech.Add(Loc.F("Checkup.GraphicsCardUpW", pw1));
                foreach (var (fan, rpm) in st.FanMax) report.Measure(Loc.T("Checkup.Endurance"), Loc.F("Checkup.FanNMax", fan), $"{rpm:0} {Loc.T("Unit.Rpm")}");
                bool amd = (facts.Cpu ?? "").Contains("Ryzen", StringComparison.OrdinalIgnoreCase);
                double tj = amd ? 95 : 100;   // température maximale de fonctionnement (Ryzen 7000 / 9000 : 95 °C ; Intel : 100 °C)
                if (st.Aborted != null || st.Errors > 0)
                {
                    lvl = DeviceStatus.Problem;
                    report.Add(DeviceStatus.Problem, Loc.T("Checkup.Endurance"), Loc.F("Checkup.LoadNotHeld", st.Aborted ?? Loc.T("Checkup.CalculationError")), string.Join(" · ", tech),
                               Loc.T("Checkup.InstabilityOverheatingCheckCooling"));
                }
                else
                {
                    if (PhaseStats.Max(st.CpuT) is double cmax && cmax >= tj - 5)
                    {
                        bool thermal = limitedPct > 20;
                        lvl = thermal ? DeviceStatus.Problem : DeviceStatus.Warning;
                        report.Add(lvl, Loc.T("Checkup.Cooling"),
                            Loc.F("Checkup.ProcessorReachesCMaximum", cmax, tj) + (thermal ? Loc.T("Checkup.ThrottlesProtectItself") : Loc.T("Checkup.LittleHeadroomEvenIf")),
                            string.Join(" · ", tech),
                            thermal ? Loc.T("Checkup.ImproveCoolingBetterCpu")
                                    : Loc.T("Checkup.AcceptableExtremeLoadReal"));
                    }
                    if (limitedPct > 20 || cDrop > 10)
                    { lvl = DeviceStatus.Warning; report.Add(DeviceStatus.Warning, Loc.T("Common.Processor"), Loc.F("Checkup.ProcessorThrottlesUnderLoad", Math.Max(cDrop, 0)), string.Join(" · ", tech),
                        PhaseStats.Max(st.CpuT) is double c2 && c2 >= 88 ? Loc.T("Checkup.ProbableCauseHeat") : Loc.T("Checkup.ProbableCausePowerLimit")); }
                    if (PhaseStats.Max(st.Hot) is double hot && hot >= 105)
                    { lvl = DeviceStatus.Warning; report.Add(DeviceStatus.Warning, Loc.T("Checkup.GraphicsCard"), Loc.F("Checkup.GraphicsCardHotSpot", hot), string.Join(" · ", tech), Loc.T("Checkup.CardThermalPasteAirflow")); }
                    if (gl != null && gDrop > 10)
                    { lvl = DeviceStatus.Warning; report.Add(DeviceStatus.Warning, Loc.T("Checkup.GraphicsCard"), Loc.F("Checkup.GraphicsCardLosesPerformance", gDrop), string.Join(" · ", tech), Loc.T("Checkup.HeatPowerLimitCard")); }
                    if (st.FanStopped.Count > 0)
                    { lvl = DeviceStatus.Problem; report.Add(DeviceStatus.Problem, Loc.T("Checkup.Ventilation"), Loc.F("Checkup.FanStopped", string.Join(", ", st.FanStopped)), string.Join(" · ", tech), Loc.T("Checkup.CheckConnectionCurveBios")); }
                    if (lvl == DeviceStatus.Ok)
                        report.Add(DeviceStatus.Ok, Loc.T("Checkup.Endurance"), Loc.F("Checkup.MachineHoldsMinutesMaximum", st.Seconds / 60), string.Join(" · ", tech));
                }
                End(n, lvl == DeviceStatus.Ok ? Loc.T("Checkup.HeldWithoutWeakness") : st.Aborted ?? Loc.T("Checkup.PointsWatch"), lvl);

                if (plan.Cooldown && !ct.IsCancellationRequested)
                {
                    n = Loc.T("Checkup.Cooling"); Begin(n);
                    var cool = await Phase(plan.CooldownSec, null, null, Loc.T("Checkup.CoolDown"));
                    if (cool.CpuT.Count > 1)
                    {
                        double from = st.CpuT.LastOrDefault(), to = cool.CpuT.Last();
                        report.Measure(Loc.T("Checkup.Cooling"), Loc.F("Checkup.ProcessorRest", cool.Seconds), $"{from:0} → {to:0} °C", Loc.F("Checkup.DropC", from - to));
                        if (from - to < 10 && from > 75)
                            report.Add(DeviceStatus.Info, Loc.T("Checkup.Cooling"), Loc.T("Checkup.ProcessorCoolsDownSlowly"), Loc.F("Checkup.CoolDownDetail", from, to, cool.Seconds), Loc.T("Checkup.CheckAirflowCleanlinessFans"));
                        End(n, Loc.F("Checkup.CoolDownEnd", from, to, cool.Seconds));
                    }
                    else End(n, Loc.T("Checkup.ProcessorTemperatureNotMeasured"), DeviceStatus.Info);
                }
            }

            // 11. Disques
            if (plan.Disks && drives.Count > 0 && !ct.IsCancellationRequested)
            {
                n = drives.Count > 1 ? Loc.T("Checkup.Drives") : Loc.T("Checkup.Drive"); Begin(n);
                var parts = new List<string>();
                var diskRows = new List<string[]>();
                // Lien PCI Express des SSD NVMe : un SSD sur un lien réduit plafonne sous sa vitesse
                foreach (var l in await Task.Run(DiskMark.PcieLinks))
                {
                    report.Measure(Loc.T("Checkup.Drives"), Loc.F("Checkup.PcieLink", l.Disk), Loc.F("Checkup.Pcie0", l.Gen, l.Width), l.Degraded ? Loc.F("Checkup.MaximumPossiblePcie0", l.MaxGen, l.MaxWidth) : Loc.T("Checkup.Maximum"));
                    if (l.Degraded)
                        report.Add(DeviceStatus.Warning, Loc.T("Checkup.Drives"), Loc.F("Checkup.SsdRunsPcie0", l.Disk, l.Gen, l.Width, l.MaxGen, l.MaxWidth),
                                   $"DEVPKEY_PciDevice_CurrentLinkSpeed / Width = Gen{l.Gen} x{l.Width}, maximum Gen{l.MaxGen} x{l.MaxWidth}.",
                                   Loc.T("Checkup.PutM2Slot"));
                }
                // Santé SMART (comme CrystalDiskInfo), relevée par la session HWiNFO en administrateur
                var health = _hwinfo?.DiskHealth() ?? new List<HwinfoSession.DiskHealthInfo>();
                if (health.Count > 0)
                {
                    report.Tables.Add((Loc.T("Checkup.DriveHealthMR"), new[] { Loc.T("Checkup.Drive"), Loc.T("Checkup.Status2"), Loc.T("Checkup.Temperature"), Loc.T("Checkup.Wear"), Loc.T("Checkup.HoursUse"), Loc.T("Checkup.UncorrectedErrors") },
                        health.Select(dh => new[] { dh.Name, dh.Health ?? "—", dh.Temp is double t ? $"{t:0} °C" : "—", dh.Wear is double w ? $"{w:0} %" : "—",
                                                    dh.Hours is double hr ? $"{hr:0} h" : "—", $"{(dh.ReadErrors ?? 0) + (dh.WriteErrors ?? 0):0}" }).ToList()));
                    foreach (var dh in health)
                    {
                        if (dh.Wear is double w && w >= 70)
                            report.Add(w >= 90 ? DeviceStatus.Problem : DeviceStatus.Warning, Loc.T("Checkup.Drives"), Loc.F("Checkup.DriveHasUsedExpected", dh.Name, w),
                                       Loc.F("Checkup.MRTPercentage", w, dh.Hours), Loc.T("Checkup.PlanReplacementBackUp"));
                        if ((dh.ReadErrors ?? 0) + (dh.WriteErrors ?? 0) > 0)
                            report.Add(DeviceStatus.Problem, Loc.T("Checkup.Drives"), Loc.F("Checkup.DriveRecordedUncorrectedRead", dh.Name),
                                       Loc.F("Checkup.UncorrectedErrorsReadWrite", dh.ReadErrors, dh.WriteErrors), Loc.T("Checkup.BackUpWithoutDelay"));
                    }
                    if (health.All(dh => (dh.Wear ?? 0) < 70 && (dh.ReadErrors ?? 0) + (dh.WriteErrors ?? 0) == 0))
                        report.Add(DeviceStatus.Ok, Loc.T("Checkup.Drives"), Loc.F("Checkup.DisksHealthy", health.Max(dh => dh.Wear ?? 0)),
                                   string.Join(" · ", health.Select(dh => Loc.F("Checkup.DriveWear", dh.Name, dh.Wear, dh.Hours))));
                }
                foreach (var d in drives)
                {
                    if (ct.IsCancellationRequested) break;
                    var letter = d.Name.TrimEnd('\\');
                    var prog = new Progress<string>(t => live.Text = $"{letter} : {t}");
                    try
                    {
                        var r = await DiskMark.RunAsync(d.Name, 1L << 30, plan.Level == "Express" ? 3 : 5, prog, ct);
                        diskRows.Add(new[] { letter, $"{r.SeqReadMBs:0}", $"{r.SeqWriteMBs:0}", $"{r.RndQ32ReadMBs:0}", $"{r.RndQ32WriteMBs:0}", $"{r.RndQ1ReadMBs:0}", $"{r.RndQ1WriteMBs:0}" });
                        snap.Metrics[$"Disque {letter} lecture Mo/s"] = Math.Round(r.SeqReadMBs);
                        snap.Metrics[$"Disque {letter} 4K Q1 lecture Mo/s"] = Math.Round(r.RndQ1ReadMBs, 1);
                        parts.Add($"{letter} {r.SeqReadMBs:0} / {r.SeqWriteMBs:0} {Loc.T("Unit.MBps")}");
                        report.KeyFigures.Add((Loc.F("Checkup.DriveReadWrite", letter), $"{r.SeqReadMBs:0} / {r.SeqWriteMBs:0} {Loc.T("Unit.MBps")}"));
                        if (r.SeqReadMBs < 300 && string.Equals(d.Name, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase))
                            report.Add(DeviceStatus.Info, Loc.T("Checkup.Drives"), Loc.T("Checkup.WindowsInstalledSlowDrive"),
                                       Loc.F("Checkup.MbSequentialReadMb", letter, r.SeqReadMBs, r.RndQ1ReadMBs), Loc.T("Checkup.MovingWindowsSsdRadically"));
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex) { parts.Add($"{letter} : {ex.Message}"); }
                }
                if (diskRows.Count > 0)
                    report.Tables.Add((Loc.T("Checkup.DrivesCrystaldiskmarkStyleMeasurements"), new[] { Loc.T("Checkup.Drive2"), Loc.T("Checkup.Seq1mQ8t1Read"), Loc.T("Checkup.Seq1mQ8t1Write"), Loc.T("Checkup.Rnd4kQ32t1Read"), Loc.T("Checkup.Rnd4kQ32t1Write"), Loc.T("Checkup.Rnd4kQ1t1Read"), Loc.T("Checkup.Rnd4kQ1t1Write") }, diskRows));
                End(n, string.Join(" · ", parts));
            }

            // 12. Internet
            if (plan.Net && !ct.IsCancellationRequested)
            {
                n = Loc.T("Checkup.Internet"); Begin(n);
                try
                {
                    var r = await DeviceTests.NetBenchAsync(new Progress<string>(t => live.Text = Loc.T("Checkup.Internet2") + t), ct);
                    report.Measure(Loc.T("Checkup.Internet"), Loc.T("Checkup.LatencyJitter"), $"{r.PingMs:0} ms / {r.JitterMs:0} ms");
                    report.Measure(Loc.T("Checkup.Internet"), Loc.T("Checkup.DownloadUpload"), $"{r.DownMbps:0} / {r.UpMbps:0} Mbit/s");
                    snap.Metrics["Internet téléchargement Mbit/s"] = Math.Round(r.DownMbps);
                    report.KeyFigures.Add((Loc.T("Checkup.Internet"), $"{r.DownMbps:0} / {r.UpMbps:0} Mbit/s"));
                    End(n, $"{r.DownMbps:0} Mbit/s descendant, {r.UpMbps:0} montant, {r.PingMs:0} ms");
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { End(n, Loc.T("Checkup.TestFailed") + ex.Message, DeviceStatus.Info); }
            }
        }
        catch (Exception ex) { Log.Error("Bilan", ex); report.Op("Erreur", ex.Message); }
        finally
        {
            sensors?.Dispose();
            SetThreadExecutionState(0x80000000);
            _hwinfo?.Stop(); _hwinfo = null;
        }

        // Fin : instantané comparé au précédent, rapport enregistré
        report.Interrupted = ct.IsCancellationRequested;
        if (report.Interrupted) report.Op(Loc.T("Checkup.Interruption"), Loc.T("Checkup.CheckupStoppedBeforeEnd"));
        report.End = DateTime.Now;
        string htmlPath = null;
        try
        {
            snap.Findings = report.Findings.Select(f => $"{f.Level}|{f.Area} : {f.Client}").ToList();
            snap.Verdict = report.VerdictTitle;
            // Visite de photographie des écrans : bilan fait sur un PC occupé, ni gardé ni comparé plus tard
            bool tour = _tourDir != null;
            if (facts != null)
            {
                snap.CompareTo(MachineSnapshot.Latest(report.Machine), report);
                if (!report.Interrupted && !tour) report.Op(Loc.T("Checkup.Snapshot"), Loc.T("Checkup.SystemStateSaved") + Path.GetFileName(snap.Save()));
            }
            snap.Verdict = report.VerdictTitle;
            var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
            htmlPath = Path.Combine(MachineSnapshot.Folder, $"Bilan {report.Machine} {report.Start:yyyy-MM-dd HH-mm}.html");
            if (tour) htmlPath = null;
            else File.WriteAllText(htmlPath, report.Html(version), new System.Text.UTF8Encoding(true));
        }
        catch (Exception ex) { Log.Error("Rapport du bilan", ex); }
        _ = UpdateCheckupTileAsync();
        if (_testKind == "checkup") ShowCheckupResult(report, htmlPath);
        else if (htmlPath != null) ShowToast(Loc.T("Checkup.CheckupFinishedReportSaved"));
    }

    /// <summary>Comparer deux bilans au choix (et pas seulement le dernier avec le précédent) : rapport ouvert dans le navigateur.</summary>
    private void BuildCompareSection()
    {
        var snaps = MachineSnapshot.All();
        if (snaps.Count < 2) return;
        DeviceTestHost.Children.Add(Section(Loc.T("Checkup.CompareTwoCheckups")));
        DeviceTestHost.Children.Add(TestText(Loc.T("Checkup.WhatChangedBetweenTwo"), 12.5));
        string Label(MachineSnapshot s) => Loc.F("Checkup.SnapshotLabel", s.Date, string.IsNullOrEmpty(s.Level) ? "" : Loc.T("Checkup.Level." + s.Level)) + (string.Equals(s.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase) ? "" : $" · {s.Machine}");
        var row = new WrapPanel();
        ComboBox Pick(int selected)
        {
            var c = new ComboBox { Width = 250, Margin = new Thickness(0, 0, 10, 10) };
            foreach (var s in snaps) c.Items.Add(new ComboBoxItem { Content = Label(s), Tag = s });
            c.SelectedIndex = selected;
            row.Children.Add(c);
            return c;
        }
        var first = Pick(snaps.Count - 1);   // le plus ancien
        var second = Pick(0);                // le plus récent
        System.Windows.Automation.AutomationProperties.SetName(first, Loc.T("Checkup.FirstCheckupCompare"));
        System.Windows.Automation.AutomationProperties.SetName(second, Loc.T("Checkup.SecondCheckupCompare"));
        row.Children.Add(TestButton("\uE8F4", Loc.T("Checkup.Compare"), () =>
        {
            if ((first.SelectedItem as ComboBoxItem)?.Tag is not MachineSnapshot a || (second.SelectedItem as ComboBoxItem)?.Tag is not MachineSnapshot b) return;
            if (ReferenceEquals(a, b)) { ShowToast(Loc.T("Checkup.ChooseTwoDifferentCheckups")); return; }
            try
            {
                var report = MachineSnapshot.Compare(a, b);
                var (old, now) = a.Date <= b.Date ? (a, b) : (b, a);
                var path = Path.Combine(MachineSnapshot.Folder, $"Comparaison {now.Machine} {old.Date:yyyy-MM-dd HH-mm} - {now.Date:yyyy-MM-dd HH-mm}.html");
                File.WriteAllText(path, report.Html(typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? ""), new System.Text.UTF8Encoding(true));
                OpenTarget(path);
            }
            catch (Exception ex) { Log.Error("Comparaison de bilans", ex); ShowToast("La comparaison n'a pas pu être créée."); }
        }));
        DeviceTestHost.Children.Add(row);
    }

    // ================================================================== résultat
    private void ShowCheckupResult(CheckupReport report, string htmlPath)
    {
        _testCleanup = null;
        Accessibility.Announce(DeviceTestHost, Loc.F("Checkup.CheckupFinishedItemHandle", report.VerdictTitle, report.Findings.Count(f => f.Level >= DeviceStatus.Warning)), interrupt: false);
        DeviceTestHost.Children.Clear();
        var color = report.Worst switch { DeviceStatus.Problem => "#EF4444", DeviceStatus.Warning => "#F59E0B", _ => "#10B981" };
        DeviceTestHost.Children.Add(new TextBlock { Text = report.VerdictTitle, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = BrushOfStatic(color), Margin = new Thickness(0, 0, 0, 4), TextWrapping = TextWrapping.Wrap });
        DeviceTestHost.Children.Add(TestText(Loc.F("Checkup.Summary", Loc.T("Checkup.Level." + report.Level).ToLowerInvariant(), (report.End - report.Start).TotalMinutes, report.Findings.Count(f => f.Level >= DeviceStatus.Warning)), 12.5));
        var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
        if (htmlPath != null)
        {
            buttons.Children.Add(TestButton("", Loc.T("Checkup.OpenFullReport"), () => OpenTarget(htmlPath), accent: true));
            buttons.Children.Add(TestButton("", Loc.T("Checkup.CheckupsFolder"), () => OpenTarget(MachineSnapshot.Folder)));
        }
        if (htmlPath != null)
        {
            Button pdfButton = null;
            pdfButton = TestButton("\uEA90", Loc.T("Checkup.SavePdf"), async () =>
            {
                pdfButton.IsEnabled = false;
                var pdf = await ReportPdf.ExportAsync(htmlPath);
                pdfButton.IsEnabled = true;
                if (pdf != null) { ShowToast(Loc.T("Checkup.PdfSavedCheckupsFolder")); DocumentLibrary.ShowInExplorer(pdf); }
                else ShowToast(Loc.T("Checkup.TCreatePdfHere"));
            });
            buttons.Children.Add(pdfButton);
        }
        buttons.Children.Add(TestButton("", Loc.T("Checkup.CopyCustomerSummary"), () =>
        {
            try { Clipboard.SetText(report.ClientText()); ShowToast(Loc.T("Checkup.SummaryCopiedPasteInto")); } catch { ShowToast(Loc.T("Checkup.CouldnTCopy")); }
        }));
        // Bilan à partager : sans rien de personnel, à coller sur un forum ou à envoyer à la personne qui aide
        buttons.Children.Add(TestButton("\uE72D", Loc.T("Checkup.CopyCheckupShare"), () =>
        {
            try
            {
                Clipboard.SetText(report.ShareText(Recommend.StoreLink("bilan")));
                ShowToast(Loc.T("Checkup.CheckupCopiedWithoutAny"));
            }
            catch { ShowToast(Loc.T("Checkup.CouldnTCopy")); }
        }));
        buttons.Children.Add(TestButton("", Loc.T("Checkup.NewCheckup"), () => OpenDeviceTest("checkup")));
        DeviceTestHost.Children.Add(buttons);
        foreach (var f in report.Findings.OrderByDescending(f => f.Level).ThenBy(f => f.Area))
        {
            var (_, c, glyph) = StatusLook(f.Level);
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var icon = new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), Foreground = BrushOfStatic(c), Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = $"{f.Area} : {f.Client}", TextWrapping = TextWrapping.Wrap });
            if (f.Advice != null) sp.Children.Add(new TextBlock { Text = "→ " + f.Advice, TextWrapping = TextWrapping.Wrap, Style = (Style)FindResource("Subtle"), FontSize = 12.5 });
            row.Children.Add(sp);
            DeviceTestHost.Children.Add(row);
        }
    }
}
