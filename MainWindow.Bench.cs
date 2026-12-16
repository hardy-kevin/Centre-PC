using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Test « Processeur et carte graphique » : mesure des performances (1 minute) ou test d'endurance (5, 15 ou 30 minutes)
/// en charge maximale, avec températures, ventilateurs, fréquences et bridage en direct, vérification des calculs,
/// arrêt automatique en cas de danger, verdict clair et historique. Aucun pilote ajouté par Centre PC : la température
/// du processeur et les ventilateurs viennent de LibreHardwareMonitor ou HWiNFO si l'utilisateur les a (installables d'ici).
/// </summary>
public partial class MainWindow
{
    private int _benchMinutes = 15;
    private bool _benchCpu = true, _benchGpu = true;
    private long _benchGpuLuid;
    private DispatcherTimer _monitorWatch;

    // ================================================================== préparation
    private void BuildBenchTest()
    {
        DeviceTestHost.Children.Add(TestText(Loc.T("Bench.PushesPc100Measure")
            + Loc.T("Bench.TestStopsOwnIf")));

        var measures = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        DeviceTestHost.Children.Add(Section(Loc.T("Bench.WhatWillMeasured")));
        DeviceTestHost.Children.Add(measures);
        var gpus = Gpu.Adapters();
        if (_benchGpuLuid == 0 || gpus.All(g => g.Luid != _benchGpuLuid)) _benchGpuLuid = gpus.FirstOrDefault()?.Luid ?? 0;
        _ = FillMeasuresAsync(measures, gpus);

        // Carte graphique testée (si plusieurs : portable avec puce intégrée et carte dédiée…)
        if (gpus.Count > 1)
        {
            DeviceTestHost.Children.Add(Section(Loc.T("Bench.GraphicsCardTest")));
            DeviceTestHost.Children.Add(Choices(gpus.Select(g => (g.Name + (g.DedicatedMemory > 512L << 20 ? $" · {g.DedicatedMemory / 1073741824.0:0} {Loc.T("Unit.GB")}" : Loc.T("Bench.Integrated")), (object)g.Luid)).ToList(),
                                                _benchGpuLuid, v => _benchGpuLuid = (long)v));
        }

        DeviceTestHost.Children.Add(Section(Loc.T("Bench.ChooseTest")));
        _testRows.Clear();
        DeviceTestHost.Children.Add(TestRow(Loc.T("Bench.MeasurePerformance"), Loc.T("Bench.Processor1CoreAll"), "1 min", null,
            Loc.T("Bench.Measure"), () => StartBench(endurance: false)));
        DeviceTestHost.Children.Add(TestRow(Loc.T("Bench.Endurance"), Loc.T("Bench.ContinuousMaximumLoadTemperatures"), Loc.T("Bench.530Min"), box =>
        {
            box.Children.Add(Choices(new List<(string, object)> { (Loc.F("Common.MinutesN", 5), 5), (Loc.F("Common.MinutesN", 15), 15), (Loc.F("Common.MinutesN", 30), 30) }, _benchMinutes, v => _benchMinutes = (int)v));
            var what = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            what.Children.Add(Check(Loc.T("Common.Processor"), _benchCpu, v => _benchCpu = v));
            if (gpus.Count > 0) what.Children.Add(Check(Loc.T("Bench.GraphicsCard"), _benchGpu, v => _benchGpu = v));
            box.Children.Add(what);
        }, Loc.T("Bench.Start"), () => StartBench(endurance: true)));
        DeviceTestHost.Children.Add(TestRow(Loc.T("Bench.CoreCore"), Loc.T("Bench.EachCoreAloneMaximum"), Loc.T("Bench.110Min"), box =>
            box.Children.Add(Choices(new List<(string, object)> { (Loc.T("Bench.10PerCore"), 10), (Loc.T("Bench.30PerCore"), 30), (Loc.T("Bench.1MinPerCore"), 60) }, _coreSeconds, v => _coreSeconds = (int)v)),
            Loc.T("Bench.Start"), StartCoreTest));
        if (gpus.Count > 0)
            DeviceTestHost.Children.Add(TestRow(Loc.T("Bench.GraphicsStress"), Loc.T("Bench.ChecksGraphicsCardHolds"), Loc.T("Bench.5Or20Min"), box =>
                box.Children.Add(Choices(new List<(string, object)> { (Loc.T("Bench.10Loops30"), 10), (Loc.T("Bench.20Loops60Like"), 20) }, _stressLoops, v => _stressLoops = (int)v)),
                Loc.T("Bench.Start"), StartGraphicsStress));
        DeviceTestHost.Children.Add(TestRow(Loc.T("Bench.MemoryProcessorStability"), Loc.T("Bench.ChecksMemoryProcessorMake"), Loc.T("Bench.15Min2H"), box =>
        {
            box.Children.Add(Choices(new List<(string, object)> { ("15 min", 15), ("30 min", 30), (Loc.T("Common.Hour1"), 60), (Loc.F("Common.HoursN", 2), 120) }, _stabMinutes, v => _stabMinutes = (int)v));
            box.Children.Add(Choices(new List<(string, object)> { (Loc.T("Bench.MemoryProcessor"), "both"), (Loc.T("Bench.MemoryOnly"), "mem"), (Loc.T("Bench.ProcessorOnly"), "cpu") }, _stabMode, v => _stabMode = (string)v));
        }, Loc.T("Bench.Start"), StartStabilityTest));
        if (ThirdPartyTools) DeviceTestHost.Children.Add(TestRow(Loc.T("Bench.ExpertTools"), Loc.T("Bench.CpuZGpuZ"), Loc.T("Bench.WhenDoubt"), box =>
        {
            box.Children.Add(TestText(Loc.T("Bench.OpeningThemAcceptTheir"), 12.5));
            var tools = new WrapPanel();
            foreach (var t in ToolSession.Tools)
            {
                var tool = t;
                var b = TestButton("\uE8A7", t.Name, () =>
                {
                    var err = ToolSession.Open(tool);
                    ShowToast(err ?? Loc.F("Bench.OpeningAcceptWindowsPermission", tool.Name));
                });
                b.ToolTip = t.Purpose;
                tools.Children.Add(b);
            }
            box.Children.Add(tools);
        }, null, null));

        var history = Settings.Current.BenchHistory;
        if (history.Any(h => h.Method == BenchResult.CurrentMethod))
        {
            DeviceTestHost.Children.Add(Section(Loc.T("Bench.PreviousResults")));
            foreach (var r in history.Where(h => h.Method == BenchResult.CurrentMethod).Reverse().Take(6))
                DeviceTestHost.Children.Add(TestText($"{r.Date:d MMM yyyy HH:mm} · {r.Kind} · " + Summary(r), 12.5));
        }
    }

    private static string Summary(BenchResult r)
    {
        var parts = new List<string>();
        if (r.CpuSingleGflops > 0) parts.Add(Loc.F("Bench.1CoreGflops", r.CpuSingleGflops));
        if (r.CpuAllGflops > 0) parts.Add(Loc.F("Bench.AllCoresGflops", r.CpuAllGflops));
        if (r.GpuTflops > 0) parts.Add(Loc.F("Bench.GraphicsCardTflops", r.GpuTflops));
        if (r.CpuTempMax != null) parts.Add(Loc.F("Bench.ProcessorMaxC", r.CpuTempMax));
        if (r.GpuTempMax != null) parts.Add(Loc.F("Bench.GraphicsCardMaxC", r.GpuTempMax));
        parts.Add(r.Errors == 0 ? Loc.T("Bench.Stable") : Loc.Plural("Common.Errors", r.Errors));
        if (!string.IsNullOrEmpty(r.Verdict)) parts.Add(r.Verdict);
        return string.Join(" · ", parts);
    }

    /// <summary>Liste « ✓ disponible / – non disponible », puis les boutons pour ajouter la température du processeur et les ventilateurs.</summary>
    private async Task FillMeasuresAsync(StackPanel panel, List<Gpu.Adapter> gpus)
    {
        panel.Children.Clear();
        panel.Children.Add(TestText(Loc.T("Bench.ReadingSensors"), 12.5));
        SensorSnapshot s = null;
        string monitor = null;
        await Task.Run(() =>
        {
            try
            {
                using var sensors = new Sensors();
                sensors.Read();
                Thread.Sleep(600);   // deux lectures : les compteurs de Windows ont besoin d'un intervalle
                s = sensors.Read();
                monitor = Sensors.MonitorRunning();
            }
            catch (Exception ex) { Log.Error("Capteurs", ex); }
        });
        if (_testKind != "bench" || s == null) { panel.Children.Clear(); return; }
        panel.Children.Clear();
        void Row(bool ok, string text) => panel.Children.Add(new TextBlock
        {
            Text = (ok ? "✓  " : "–  ") + text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2),
            Foreground = ok ? BrushOfStatic("#10B981") : (Brush)FindResource("Text"), Opacity = ok ? 1 : 0.75
        });
        Row(true, Loc.F("Bench.UsageRealFrequencyThrottling", Bench.CpuName()));
        foreach (var g in s.Gpus)
        {
            var got = new List<string>();
            if (g.Temp != null) got.Add(Loc.T("Bench.Temperature"));
            if (g.FanRpm != null || g.FanPercent != null) got.Add(Loc.T("Bench.Fan"));
            if (g.PowerW != null || g.PowerPercent != null) got.Add(Loc.T("Bench.Power"));
            if (g.ClockMHz != null) got.Add(Loc.T("Bench.Frequency"));
            Row(got.Count > 0, $"{g.Name} : " + (got.Count > 0 ? string.Join(", ", got) : Loc.T("Bench.PerformanceOnlyDriverProvides")));
        }
        if (s.CpuTemp != null)
            Row(true, Loc.F("Bench.TempFansFrom", s.Fans.Count, monitor ?? s.CpuTempSource));
        else if (monitor == "HWiNFO")
        {
            Row(false, Loc.T("Bench.ProcessorTemperatureFansHwinfo"));
            panel.Children.Add(MonitorHelp(panel, gpus, monitor));
        }
        else if (monitor == null && !ThirdPartyTools)
            Row(false, Loc.T("Bench.ProcessorTemperatureFansNot"));
        else if (monitor == null)
        {
            // HWiNFO géré par Centre PC le temps du test
            bool installed = Bench.FindMonitor("hwinfo") != null;
            Row(_benchManaged, Loc.T("Bench.ProcessorTemperatureFans") + (_benchManaged
                ? (installed ? Loc.T("Bench.HwinfoWillOpenedCentre") : Loc.T("Bench.HwinfoWillInstalledTest"))
                : Loc.T("Bench.NotMeasuredHwinfoTurned")));
            var box = new StackPanel { Margin = new Thickness(18, 4, 0, 4) };
            box.Children.Add(Check(Loc.T("Bench.MeasureHwinfoDuringTest"), _benchManaged, v => { _benchManaged = v; _ = FillMeasuresAsync(panel, gpus); }));
            box.Children.Add(TestText(Loc.T("Bench.CheckingAcceptHwinfoLicense")
                + Loc.T("Bench.ProfessionalUseRequiresPro")
                + (installed ? Loc.T("Bench.HwinfoSettingsRestoredThey") : Loc.T("Bench.NothingStaysPcAfterwards")) + Loc.T("Bench.IfHwinfoTInstalled")
                + Loc.T("Bench.InstalledRemovedSameWay"), 11.5));
            panel.Children.Add(box);
        }
        else Row(false, Loc.F("Bench.ProcessorTemperatureNotFound", monitor));
    }

    /// <summary>
    /// Ajouter la température du processeur et les ventilateurs : ouvrir le programme de surveillance installé,
    /// ou l'installer (winget). Ces programmes utilisent leur propre pilote : c'est le choix de l'utilisateur, pas de Centre PC.
    /// </summary>
    private FrameworkElement MonitorHelp(StackPanel measures, List<Gpu.Adapter> gpus, string running)
    {
        var box = new StackPanel { Margin = new Thickness(18, 6, 0, 4) };
        var lhm = Bench.FindMonitor("lhm");
        var hw = Bench.FindMonitor("hwinfo");
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var status = TestText("", 12.5);
        if (running == "HWiNFO")
            box.Children.Add(TestText(Loc.T("Bench.HwinfoTurnSharedMemory")
                + Loc.T("Bench.RightClickHwinfoIcon"), 12.5));
        if (lhm != null)
            buttons.Children.Add(TestButton("", Loc.T("Bench.OpenLibrehardwaremonitor"), () => OpenMonitor(lhm, "LibreHardwareMonitor", measures, gpus, status)));
        if (hw != null)
            buttons.Children.Add(TestButton("", Loc.T("Bench.OpenHwinfo"), () => OpenMonitor(hw, "HWiNFO", measures, gpus, status)));
        if (lhm == null && hw == null)
        {
            box.Children.Add(TestText(Loc.T("Bench.InstallOneThesePrograms")
                + Loc.T("Bench.TheseMeasurementsRequireSystem"), 12.5));
            buttons.Children.Add(TestButton("", Loc.T("Bench.InstallLibrehardwaremonitor"), () => _ = InstallMonitorAsync("LibreHardwareMonitor.LibreHardwareMonitor", "lhm", measures, gpus, status)));
            buttons.Children.Add(TestButton("", Loc.T("Bench.InstallHwinfo"), () => _ = InstallMonitorAsync("REALiX.HWiNFO", "hwinfo", measures, gpus, status)));
            box.Children.Add(buttons);
            box.Children.Add(TestText(Loc.T("Bench.LibrehardwaremonitorSimplestFreeOpen")
                + Loc.T("Bench.LibrehardwaremonitorUsesPawnioDriver"), 11.5));
        }
        else box.Children.Add(buttons);
        box.Children.Add(status);
        return box;
    }

    private async Task InstallMonitorAsync(string id, string which, StackPanel measures, List<Gpu.Adapter> gpus, TextBlock status)
    {
        status.Text = Loc.T("Bench.InstallingWindowsMayAsk");
        status.Style = null;
        int code;
        try
        {
            var p = Process.Start(new ProcessStartInfo("winget", $"install --id {id} -e --accept-package-agreements --accept-source-agreements --disable-interactivity")
            { UseShellExecute = false, CreateNoWindow = true });
            await p.WaitForExitAsync();
            code = p.ExitCode;
        }
        catch (Exception ex) { status.Text = Loc.T("Bench.CouldnTInstall") + ex.Message; return; }
        if (_testKind != "bench") return;
        var exe = Bench.FindMonitor(which);
        if (exe == null)
        {
            status.Text = code == 0 ? Loc.T("Bench.InstalledOpenStartMenu") : Loc.F("Bench.InstallationDidnTComplete", code);
            return;
        }
        OpenMonitor(exe, which == "hwinfo" ? "HWiNFO" : "LibreHardwareMonitor", measures, gpus, status);
    }

    /// <summary>Ouvre le programme (Windows demande l'autorisation administrateur), puis attend que ses mesures soient lisibles.</summary>
    private void OpenMonitor(string exe, string name, StackPanel measures, List<Gpu.Adapter> gpus, TextBlock status)
    {
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { status.Text = Loc.T("Bench.OpeningCanceled"); return; }
        catch (Exception ex) { status.Text = Loc.T("Bench.CouldnTOpen") + ex.Message; return; }
        status.Style = null;
        status.Text = name == "HWiNFO"
            ? Loc.T("Bench.HwinfoOpeningClickSettings")
            + Loc.T("Bench.CentrePcDetectsMeasurements")
            : Loc.T("Bench.LibrehardwaremonitorOpeningAcceptPawnio");
        _monitorWatch?.Stop();
        int tries = 0;
        _monitorWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _monitorWatch.Tick += async (_, _) =>
        {
            if (_testKind != "bench" || ++tries > 90) { _monitorWatch.Stop(); return; }
            bool ready = await Task.Run(() =>
            {
                try { using var sn = new Sensors(); return sn.Read().CpuTemp != null; } catch { return false; }
            });
            if (!ready) return;
            _monitorWatch.Stop();
            ShowToast(Loc.F("Bench.DetectedTemperatureFansIncluded", name));
            await FillMeasuresAsync(measures, gpus);
        };
        _monitorWatch.Start();
    }

    // ================================================================== test en cours
    private sealed class BenchRun
    {
        public bool Endurance;
        public CpuLoad Cpu;
        public GpuLoad Gpu;
        public Sensors Sensors;
        public DateTime Start = DateTime.Now, PhaseStart = DateTime.Now;
        public int Phase;   // performances : 0 = 1 cœur, 1 = tous les cœurs, 2 = carte graphique
        public TimeSpan Duration;
        public long LastCpuFlops, LastGpuFlops;
        public double LastComputeSeconds;
        public List<double> GpuUsage = new();
        public double? GpuHotspotMax, GpuPowerMax;
        public double LastFmaSeconds;
        public DateTime LastTick = DateTime.Now;
        public List<double> CpuRates = new(), GpuRates = new(), CpuMHz = new();
        public double? CpuTempMax, GpuTempMax, LimitMin;
        public int LimitedSeconds, Seconds;
        public Dictionary<string, double> FanMax = new();
        public HashSet<string> FanStopped = new();
        public BenchResult Result = new();
        public string Gpuname;
        public double? GpuTempLimit;
        public string GpuThrottle;
        public bool Busy;
    }

    private BenchRun _bench;

    /// <summary>
    /// Édition Microsoft Store : Centre PC n'installe aucun logiciel tiers ni pilote (règles du Store). La température du
    /// processeur y est lue seulement si l'utilisateur a ouvert lui-même HWiNFO ou LibreHardwareMonitor.
    /// </summary>
    private static bool ThirdPartyTools => !Native.IsPackaged;

    /// <summary>HWiNFO géré par Centre PC : seulement après accord explicite sur sa licence (mémorisé).</summary>
    private bool _benchManaged
    {
        get => ThirdPartyTools && Settings.Current.HwinfoAccepted;
        set { Settings.Current.HwinfoAccepted = value; Settings.Save(); }
    }
    private HwinfoSession _hwinfo;

    private void StartBench(bool endurance)
    {
        if (endurance && !_benchCpu && !_benchGpu) { ShowToast(Loc.T("Bench.ChooseLeastProcessorGraphics")); return; }
        _monitorWatch?.Stop();
        if (_benchManaged && _hwinfo == null && Sensors.MonitorRunning() == null) { _ = PrepareHwinfoAsync(() => BeginBench(endurance)); return; }
        BeginBench(endurance);
    }

    /// <summary>Raison pour laquelle la température du processeur manque (reprise dans le rapport du bilan).</summary>
    private string _sensorIssue;

    /// <summary>HWiNFO géré : installation éventuelle, ouverture, puis le test démarre dès que ses mesures arrivent.</summary>
    private async Task PrepareHwinfoAsync(Action begin)
    {
        bool go = false;
        var kind = _testKind;   // test en cours (« bench », « checkup »…) : l'attente s'arrête s'il est fermé
        void Go() { if (go) return; go = true; begin(); }
        _sensorIssue = null;
        var session = HwinfoSession.Start(out var error);
        if (session == null) { _sensorIssue = error; ShowToast(error); Go(); return; }
        _hwinfo = session;
        DeviceTestHost.Children.Clear();
        var title = TestText(Loc.T("Bench.PreparingSensors"), 15, subtle: false);
        var detail = TestText(Loc.T("Bench.AcceptPermissionRequestedWindows"), 13);
        DeviceTestHost.Children.Add(title);
        DeviceTestHost.Children.Add(detail);
        DeviceTestHost.Children.Add(TestButton("\uE768", Loc.T("Bench.StartWithoutProcessorTemperature"), () => { if (_hwinfo == session) { session.Stop(); _hwinfo = null; } Go(); }));
        _testCleanup = () => { if (_hwinfo == session) { session.Stop(); _hwinfo = null; } };
        var started = DateTime.Now;
        while (_hwinfo == session && _testKind == kind && !go)
        {
            var (state, message) = session.Status();
            if (!string.IsNullOrEmpty(message)) detail.Text = message;
            if (state == "error")
            {
                // On ne démarre pas en silence sans température : la raison reste affichée, et l'utilisateur choisit
                Log.Info("HWiNFO géré : " + message);
                _sensorIssue = message;
                session.Stop(); _hwinfo = null;
                title.Text = Loc.T("Bench.ProcessorTemperatureUnavailable");
                detail.Text = message + Loc.T("Bench.TestRunWithoutEverything");
                return;
            }
            // HWiNFO refermé avant que ses mesures arrivent : le test démarre sans lui (le script remet tout en ordre)
            if (state is "close" or "uninstall" or "done")
            {
                Log.Info("Capteurs gérés : fermés avant le test (" + state + ")");
                _sensorIssue = Loc.T("Bench.SensorProgramClosedBefore");
                ShowToast(Loc.T("Bench.SensorsUnavailableTestStarts"));
                _hwinfo = null;
                Go();
                return;
            }
            if (state is "run" or "open")
            {
                bool ready = await Task.Run(() => { try { using var sn = new Sensors(); return sn.Read().CpuTemp != null; } catch { return false; } });
                if (ready && _hwinfo == session) { Go(); return; }
            }
            // Installation comprise : au plus 3 minutes, puis le test démarre quand même
            if (DateTime.Now - started > TimeSpan.FromMinutes(4))
            {
                _sensorIssue = Loc.T("Bench.SensorProgramDidnT");
                ShowToast(Loc.T("Bench.SensorsArenTResponding"));
                Go();
                return;
            }
            await Task.Delay(1000);
        }
    }

    private void BeginBench(bool endurance)
    {
        if (_bench != null) return;
        var gpu = Gpu.Adapters().FirstOrDefault(g => g.Luid == _benchGpuLuid);
        var run = new BenchRun { Endurance = endurance, Duration = endurance ? TimeSpan.FromMinutes(_benchMinutes) : TimeSpan.FromSeconds(12 + 15 + (gpu != null ? 15 : 0)) };
        run.Result.Date = DateTime.Now;
        run.Result.Method = BenchResult.CurrentMethod;
        run.Result.Kind = endurance ? Loc.F("Bench.EnduranceMin", _benchMinutes) : Loc.T("Bench.Performance");
        run.Result.Cpu = Bench.CpuName();
        run.Result.Gpu = gpu?.Name;
        run.Gpuname = gpu?.Name;
        try { run.Sensors = new Sensors(); run.Sensors.Read(); } catch (Exception ex) { Log.Error("Capteurs", ex); }
        if (endurance)
        {
            if (_benchCpu) run.Cpu = new CpuLoad(Environment.ProcessorCount);
            if (_benchGpu && gpu != null) run.Gpu = new GpuLoad(gpu);
        }
        else
        {
            int fast = CpuTopology.FastestLogical();
            run.Cpu = fast >= 0 ? new CpuLoad(1, fast) : new CpuLoad(1);
        }
        _bench = run;
        SetThreadExecutionState(0x80000000 | 0x1 | 0x2);   // pas de mise en veille pendant le test
        BuildBenchRunning(run);
    }

    private void StopBench()
    {
        var run = _bench;
        _bench = null;
        if (run == null) return;
        run.Cpu?.Dispose();
        run.Gpu?.Dispose();
        run.Sensors?.Dispose();
        SetThreadExecutionState(0x80000000);
        // HWiNFO géré : fermé, réglages remis, désinstallé si Centre PC l'avait installé (en arrière-plan)
        _hwinfo?.Stop();
        _hwinfo = null;
    }

    private void BuildBenchRunning(BenchRun run)
    {
        DeviceTestHost.Children.Clear();
        var phase = TestText("", 14, subtle: false);
        DeviceTestHost.Children.Add(phase);
        DeviceTestHost.Children.Add(Bar(out var progress, "#7C5CFF", 8));
        var tiles = new WrapPanel { Margin = new Thickness(0, 12, 0, 6) };
        DeviceTestHost.Children.Add(tiles);
        TextBlock Tile(string title, string glyph)
        {
            var sp = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), FontSize = 14, Margin = new Thickness(0, 1, 8, 0) });
            head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(head);
            var v = new TextBlock { Text = "…", Style = (Style)FindResource("Subtle"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            sp.Children.Add(v);
            tiles.Children.Add(new Border { Width = 260, MinHeight = 96, Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(12),
                                            Background = (Brush)FindResource("Surface2"), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1), Child = sp });
            return v;
        }
        var cpuTile = Tile(Loc.T("Common.Processor"), "");
        var gpuTile = run.Gpuname != null ? Tile(Loc.T("Bench.GraphicsCard"), "") : null;
        var fanTile = Tile(Loc.T("Bench.Fans"), "");
        var stableTile = Tile(Loc.T("Bench.Stability"), "");

        var temps = new LiveChart(Loc.T("Bench.TemperaturesC")) { Height = 150, Margin = new Thickness(0, 4, 0, 10) };
        var perf = new LiveChart(Loc.T("Bench.PerformanceStartTest")) { Height = 120, Margin = new Thickness(0, 0, 0, 10) };
        DeviceTestHost.Children.Add(temps);
        DeviceTestHost.Children.Add(perf);
        DeviceTestHost.Children.Add(TestButton("", Loc.T("Bench.StopTest"), () => FinishBench(run, Loc.T("Bench.Stopped"))));

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        double cpuRef = 0, gpuRef = 0;
        timer.Tick += async (_, _) =>
        {
            if (_bench != run) { timer.Stop(); return; }
            if (run.Busy) return;
            run.Busy = true;
            try
            {
                var now = DateTime.Now;
                double dt = Math.Max(0.2, (now - run.LastTick).TotalSeconds);
                run.LastTick = now;
                run.Seconds++;
                var s = run.Sensors != null ? await Task.Run(() => { try { return run.Sensors.Read(); } catch { return null; } }) : null;
                if (_bench != run) return;

                // Débits instantanés
                double cpuRate = 0, gpuRate = 0;
                if (run.Cpu != null)
                {
                    // Débit mesuré sur le temps réellement passé à calculer (le test alterne calcul, hachage et compression)
                    var f = run.Cpu.Flops; var fs = run.Cpu.FmaSeconds;
                    cpuRate = fs > run.LastFmaSeconds ? (f - run.LastCpuFlops) / (fs - run.LastFmaSeconds) * run.Cpu.Threads / 1e9 : 0;
                    run.LastCpuFlops = f; run.LastFmaSeconds = fs;
                }
                if (run.Gpu != null)
                {
                    // Débit mesuré sur le temps de calcul (le test alterne calcul et passes de mémoire vidéo)
                    var f = run.Gpu.Flops; var cs = run.Gpu.ComputeSeconds;
                    gpuRate = cs > run.LastComputeSeconds ? (f - run.LastGpuFlops) / (cs - run.LastComputeSeconds) / 1e12 : 0;
                    run.LastGpuFlops = f; run.LastComputeSeconds = cs;
                }
                double phaseSec = (now - run.PhaseStart).TotalSeconds;
                if (run.Cpu != null && phaseSec > 3) run.CpuRates.Add(cpuRate);
                if (run.Gpu != null && phaseSec > 3 && gpuRate > 0) run.GpuRates.Add(gpuRate);

                // Mesures
                var g = s?.Gpus.FirstOrDefault(x => x.Name == run.Gpuname) ?? s?.Gpus.FirstOrDefault();
                if (s?.CpuTemp is double ct) run.CpuTempMax = Math.Max(run.CpuTempMax ?? 0, ct);
                if (g?.Temp is double gt && run.Gpu != null) run.GpuTempMax = Math.Max(run.GpuTempMax ?? 0, gt);
                if (run.Gpu != null && phaseSec > 3)
                {
                    if (g?.Usage is double gUse) run.GpuUsage.Add(gUse);
                    if (g?.Hotspot is double gHot) run.GpuHotspotMax = Math.Max(run.GpuHotspotMax ?? 0, gHot);
                    if (g?.PowerW is double gPow) run.GpuPowerMax = Math.Max(run.GpuPowerMax ?? 0, gPow);
                }
                if (g?.TempMax != null) run.GpuTempLimit = g.TempMax;
                if (run.Gpu != null && g?.Throttle != null) run.GpuThrottle = g.Throttle;
                if (s?.CpuMHz is double mhz && run.Cpu != null && run.Cpu.Threads > 1) run.CpuMHz.Add(mhz);
                if (s?.CpuLimit is double lim && run.Cpu != null && run.Cpu.Threads > 1)
                {
                    run.LimitMin = Math.Min(run.LimitMin ?? 100, lim);
                    if (lim < 99) run.LimitedSeconds++;
                }
                if (s != null)
                    foreach (var f in s.Fans)
                    {
                        if (f.Rpm > run.FanMax.GetValueOrDefault(f.Name)) run.FanMax[f.Name] = f.Rpm;
                        if (f.Rpm < 1 && run.FanMax.GetValueOrDefault(f.Name) > 200) run.FanStopped.Add(f.Name);
                    }

                // Affichage
                cpuTile.Text = string.Join("\n", new[]
                {
                    s?.CpuUsage is double u ? Loc.F("Bench.LoadPct", u) : null,
                    s?.CpuMHz is double m ? Loc.F("Bench.FrequencyMhz", m) + (s.CpuBaseMHz is double b ? Loc.F("Bench.BaseMhz", b) : "") : null,
                    s?.CpuTemp is double t ? Loc.F("Bench.TemperatureC", t) : Loc.T("Bench.TemperatureNotAvailable"),
                    s?.CpuLimit is double l ? (l < 99 ? Loc.F("Bench.ThrottledCapacity", l) : Loc.T("Bench.NoThrottling")) : null,
                    s?.CpuPowerW is double w ? Loc.F("Bench.PowerW", w) : null,
                    run.Cpu != null ? $"{cpuRate:0} GFLOPS" : null
                }.Where(x => x != null));
                if (gpuTile != null)
                    gpuTile.Text = string.Join("\n", new[]
                    {
                        g?.Usage is double gu ? Loc.F("Bench.LoadPct", gu) : null,
                        g?.Temp is double gtNow ? Loc.F("Bench.TemperatureC", gtNow) + (g.Hotspot is double hs ? Loc.F("Bench.HotSpotC", hs) : "") + (g.TempMax is double mx ? Loc.F("Bench.LimitC", mx) : "") : Loc.T("Bench.TemperatureNotProvidedDriver"),
                        g?.FanRpm is double r ? Loc.F("Bench.FanRpm", r) : g?.FanPercent is double fp ? Loc.F("Bench.FanPct", fp) : null,
                        g?.PowerW is double pw ? Loc.F("Bench.PowerW", pw) : g?.PowerPercent is double pp ? Loc.F("Bench.PowerPct", pp) : null,
                        g?.ClockMHz is double c ? Loc.F("Bench.FrequencyMhz", c) : null,
                        g?.Throttle != null && run.Gpu != null ? Loc.F("Bench.Throttled", g.Throttle) : null,
                        run.Gpu != null ? $"{gpuRate:0.00} TFLOPS" + (run.Gpu.MemoryRate > 0 ? Loc.F("Bench.MemoryGb", run.Gpu.MemoryRate / 1e9) : "") : Loc.T("Bench.Waiting")
                    }.Where(x => x != null));
                fanTile.Text = s == null || s.Fans.Count == 0
                    ? (s?.CpuTemp == null ? Loc.T("Bench.NotAvailableMonitoringProgram") : Loc.T("Bench.NoFanReported"))
                    : string.Join("\n", s.Fans.OrderByDescending(f => f.Rpm).Take(6).Select(f => Loc.F("Bench.FanNameRpm", f.Name, f.Rpm)));
                long errors = (run.Cpu?.Errors ?? 0) + (run.Gpu?.Errors ?? 0);
                stableTile.Text = errors == 0 ? Loc.T("Bench.NoCalculationErrors") : Loc.F("Bench.CalculationError", errors);
                stableTile.Foreground = errors == 0 ? BrushOfStatic("#10B981") : BrushOfStatic("#EF4444");

                // Courbes
                temps.Add(Loc.T("Common.Processor"), "#F59E0B", s?.CpuTemp);
                if (run.Gpuname != null) temps.Add(Loc.T("Bench.GraphicsCard"), "#22C55E", g?.Temp);
                if (s?.SystemTemp != null) temps.Add(Loc.T("Bench.System"), "#64748B", s.SystemTemp);
                if (cpuRef == 0 && run.CpuRates.Count >= 3 && (run.Endurance || run.Phase == 1)) cpuRef = run.CpuRates.Take(5).Average();
                if (gpuRef == 0 && run.GpuRates.Count >= 3) gpuRef = run.GpuRates.Take(5).Average();
                if (run.Cpu != null && cpuRef > 0) perf.Add(Loc.T("Common.Processor"), "#F59E0B", cpuRate / cpuRef * 100);
                if (run.Gpu != null && gpuRef > 0) perf.Add(Loc.T("Bench.GraphicsCard"), "#22C55E", gpuRate / gpuRef * 100);
                temps.Redraw(); perf.Redraw();

                // Avancement et phases
                var elapsed = now - run.Start;
                progress.Width = Math.Min(1, elapsed.TotalSeconds / run.Duration.TotalSeconds) * Math.Max(0, ((FrameworkElement)progress.Parent).ActualWidth);
                var left = run.Duration - elapsed;
                if (run.Endurance)
                    phase.Text = Loc.F("Bench.EnduranceTestRunningElapsed", elapsed, Math.Max(0, left.TotalMinutes), Math.Max(0, left.Seconds));
                else
                {
                    phase.Text = run.Phase switch { 0 => Loc.T("Bench.Processor1Core"), 1 => Loc.F("Bench.ProcessorAllCores", Environment.ProcessorCount), _ => Loc.T("Bench.GraphicsCard2") };
                    if (run.Phase == 0 && phaseSec >= 12)
                    {
                        run.Result.CpuSingleGflops = Steady(run.CpuRates);
                        run.Cpu.Dispose();
                        run.Cpu = new CpuLoad(Environment.ProcessorCount);
                        run.LastCpuFlops = 0; run.LastFmaSeconds = 0; run.CpuRates.Clear(); run.Phase = 1; run.PhaseStart = now;
                    }
                    else if (run.Phase == 1 && phaseSec >= 15)
                    {
                        run.Result.CpuAllGflops = Steady(run.CpuRates);
                        run.Result.CpuHashGBs = run.Cpu.HashRate / 1e9;
                        run.Result.CpuCompMBs = run.Cpu.CompressRate / 1e6;
                        run.Result.Errors += run.Cpu.Errors;
                        run.Cpu.Dispose(); run.Cpu = null;
                        var gpu = Gpu.Adapters().FirstOrDefault(x => x.Luid == _benchGpuLuid);
                        if (gpu == null) { FinishBench(run, null); return; }
                        run.Gpu = new GpuLoad(gpu); run.Phase = 2; run.PhaseStart = now;
                    }
                    else if (run.Phase == 2 && phaseSec >= 15) { FinishBench(run, null); return; }
                }

                // Sécurité : arrêt immédiat en cas de danger ou d'erreur
                if (run.Gpu?.Failure != null) { FinishBench(run, Loc.T("Bench.GraphicsCard3") + run.Gpu.Failure); return; }
                if (errors > 0 && run.Endurance) { FinishBench(run, Loc.T("Bench.CalculationErrorDetectedPc")); return; }
                if (s?.CpuTemp >= 98) { FinishBench(run, Loc.F("Bench.SafetyStopProcessorC", s.CpuTemp)); return; }
                if (g?.Temp is double gtemp && run.Gpu != null && gtemp >= (g.TempMax is double gmax ? gmax - 2 : 95)) { FinishBench(run, Loc.F("Bench.SafetyStopGraphicsCard", gtemp)); return; }
                if (run.Endurance && elapsed >= run.Duration) { FinishBench(run, null); return; }
            }
            catch (Exception ex) { Log.Error("Test processeur / carte graphique", ex); }
            finally { run.Busy = false; }
        };
        timer.Start();
        _testCleanup = () => { timer.Stop(); _monitorWatch?.Stop(); StopBench(); };
    }

    /// <summary>Débit stable : moyenne après la montée en charge (premier quart ignoré).</summary>
    private static double Steady(List<double> rates) => rates.Count == 0 ? 0 : rates.Skip(rates.Count / 4).DefaultIfEmpty(0).Average();

    // ================================================================== verdict
    private void FinishBench(BenchRun run, string stopReason)
    {
        if (_bench != run) return;
        var r = run.Result;
        if (run.Endurance)
        {
            r.CpuAllGflops = Steady(run.CpuRates);
            if (run.Cpu != null) { r.CpuHashGBs = run.Cpu.HashRate / 1e9; r.CpuCompMBs = run.Cpu.CompressRate / 1e6; }
        }
        if (run.Gpu != null) { r.GpuTflops = Steady(run.GpuRates); r.GpuMemGBs = run.Gpu.MemoryRate / 1e9; }
        if (run.GpuUsage.Count > 0) r.GpuUsageAvg = run.GpuUsage.Average();
        r.Errors += (run.Cpu?.Errors ?? 0) + (run.Gpu?.Errors ?? 0);
        string firstError = run.Cpu?.FirstError;
        r.CpuTempMax = run.CpuTempMax;
        r.GpuTempMax = run.GpuTempMax;
        r.CpuLimitMin = run.LimitMin;
        StopBench();

        // Points du verdict : (niveau, texte)
        var points = new List<(DeviceStatus level, string text)>();
        bool partial = stopReason == Loc.T("Bench.Stopped");
        if (stopReason != null && !partial) points.Add((DeviceStatus.Problem, stopReason + "."));
        if (partial) points.Add((DeviceStatus.Info, Loc.T("Bench.TestStoppedBeforeEnd")));
        points.Add(r.Errors == 0
            ? (DeviceStatus.Ok, Loc.T("Bench.StableNoCalculationErrors"))
            : (DeviceStatus.Problem, Loc.F("Bench.CalcErrors", r.Errors, firstError != null ? $" ({firstError})" : "")));

        // Processeur : bridage et baisse de performance
        if (run.CpuMHz.Count >= 10 || run.LimitMin != null)
        {
            double start = run.CpuMHz.Take(Math.Max(1, run.CpuMHz.Count / 6)).DefaultIfEmpty(0).Average();
            double end = run.CpuMHz.Skip(run.CpuMHz.Count * 5 / 6).DefaultIfEmpty(0).Average();
            double drop = start > 0 ? (1 - end / start) * 100 : 0;
            double limitedPct = run.Seconds > 0 ? run.LimitedSeconds * 100.0 / run.Seconds : 0;
            if (run.CpuTempMax is double ct && ct >= 95)
                points.Add((DeviceStatus.Problem, Loc.F("Bench.ProcessorCLimitThrottles", ct)));
            else if (limitedPct > 20 || drop > 10)
                points.Add((DeviceStatus.Warning, Loc.F("Bench.ProcessorThrottledTime", limitedPct) + (drop > 5 ? Loc.F("Bench.FrequencyDroppingOverTest", drop) : "")
                    + (run.CpuTempMax is double t2 ? (t2 >= 88 ? Loc.F("Bench.HeatCProbablyCause", t2) : Loc.F("Bench.WhileTemperatureStaysFine", t2))
                                                   : Loc.T("Bench.HeatPowerLimitProcessor"))));
            else
                points.Add((DeviceStatus.Ok, Loc.T("Bench.ProcessorNoNotableThrottling") + (start > 0 ? Loc.F("Bench.MhzEndTest", end) : "") + "."));
        }
        if (run.CpuTempMax is double cmax && cmax < 95)
            points.Add((cmax >= 90 ? DeviceStatus.Warning : DeviceStatus.Ok, Loc.F("Bench.MaximumProcessorTemperatureC", cmax) + (cmax >= 90 ? Loc.T("Bench.HighLittleHeadroom") : cmax >= 80 ? Loc.T("Bench.NormalMaximumLoad") : " : excellente.")));
        else if (run.CpuTempMax == null && (r.CpuAllGflops > 0))
            points.Add((DeviceStatus.Info, (Sensors.MonitorRunning() is string mon
                ? Loc.F("Bench.ProcessorTemperatureNotFound2", mon)
                : Loc.T("Bench.ProcessorTemperatureNotMeasured")) + Loc.T("Bench.ThrottlingWasUsedIndicator")));

        // Carte graphique
        if (r.GpuTflops > 0)
        {
            double start = run.GpuRates.Take(Math.Max(1, run.GpuRates.Count / 6)).DefaultIfEmpty(0).Average();
            double end = run.GpuRates.Skip(run.GpuRates.Count * 5 / 6).DefaultIfEmpty(0).Average();
            double drop = start > 0 ? (1 - end / start) * 100 : 0;
            if (run.GpuTempMax is double gt)
            {
                double limit = run.GpuTempLimit ?? 95;
                points.Add((gt >= limit - 5 ? DeviceStatus.Warning : DeviceStatus.Ok,
                    Loc.F("Bench.MaximumGraphicsCardTemperature", gt, limit)
                    + (run.GpuHotspotMax is double hot ? Loc.F("Bench.HotSpotC2", hot) + (hot >= 105 ? Loc.T("Bench.HighCheckThermalPaste") : "") : "")
                    + (gt >= limit - 5 ? Loc.T("Bench.VeryLittleHeadroomCheck") : ".")));
            }
            if (run.GpuUsage.Count >= 5 && run.GpuUsage.Average() < 80)
                points.Add((DeviceStatus.Info, Loc.F("Bench.GraphicsCardWasOnly", run.GpuUsage.Average())));
            if (!run.Endurance)
                points.Add((DeviceStatus.Info, Loc.T("Bench.ShortMeasurementCardDoesn")));
            if (run.Endurance && drop > 10)
                points.Add((DeviceStatus.Warning, Loc.F("Bench.GraphicsCardLostPerformance", drop) + (run.GpuThrottle != null ? Loc.F("Bench.Throttled2", run.GpuThrottle) : Loc.T("Bench.HeatPowerLimit"))));
            else if (run.Endurance)
                points.Add((DeviceStatus.Ok, Loc.T("Bench.GraphicsCardConsistentPerformance")));
        }

        // Ventilateurs
        if (run.FanStopped.Count > 0)
            points.Add((DeviceStatus.Problem, Loc.F("Bench.FanStopped", string.Join(", ", run.FanStopped))));
        else if (run.FanMax.Count > 0)
        {
            var silent = run.FanMax.Where(f => f.Value < 1).Select(f => f.Key).ToList();
            var spinning = run.FanMax.Where(f => f.Value >= 1).OrderByDescending(f => f.Value).Select(f => Loc.F("Bench.FanKeyRpm", f.Key, f.Value)).Take(5);
            points.Add((DeviceStatus.Ok, Loc.T("Bench.Fans2") + string.Join(", ", spinning) + "."));
            if (silent.Count > 0)
                points.Add((DeviceStatus.Info, Loc.F("Bench.FansSilent", string.Join(", ", silent))));
        }

        var worst = points.Max(p => p.level);
        r.Verdict = worst switch { DeviceStatus.Problem => Loc.T("Bench.ProblemDetected"), DeviceStatus.Warning => Loc.T("Bench.Watch"), _ => partial ? Loc.T("Bench.Partial") : Loc.T("Bench.Validated") };
        var history = Settings.Current.BenchHistory;
        // Comparaison avec le dernier test du même type et de la même méthode de mesure (même carte graphique)
        var previous = history.LastOrDefault(h => h.Kind == r.Kind && h.Method == r.Method && h.Gpu == r.Gpu);
        history.Add(r);
        while (history.Count > 30) history.RemoveAt(0);
        Settings.Save();

        // Affichage du verdict
        DeviceTestHost.Children.Clear();
        var (title, color) = worst switch
        {
            DeviceStatus.Problem => (Loc.T("Bench.ProblemDetected2"), "#EF4444"),
            DeviceStatus.Warning => (Loc.T("Bench.WorkingPointsWatch"), "#F59E0B"),
            _ => (partial ? Loc.T("Bench.PartialTest") : run.Endurance ? Loc.T("Bench.BuildValidated") : Loc.T("Bench.MeasurementFinished"), "#10B981")
        };
        DeviceTestHost.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = BrushOfStatic(color), Margin = new Thickness(0, 0, 0, 12) });
        Accessibility.Announce(DeviceTestHost, Loc.T("Bench.TestFinished") + title, interrupt: false);
        foreach (var (level, text) in points)
        {
            var (_, c, glyph) = StatusLook(level);
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var icon = new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), Foreground = BrushOfStatic(c), Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            DeviceTestHost.Children.Add(row);
        }
        DeviceTestHost.Children.Add(Section(Loc.T("Bench.Performance")));
        string Cmp(double now, double? before, string unit, string format) =>
            $"{now.ToString(format, CultureInfo.CurrentCulture)} {unit}" + (before is double b && b > 0 ? Loc.F("Bench.ComparedLastTime", (now / b - 1) * 100) : "");
        if (r.CpuSingleGflops > 0) DeviceTestHost.Children.Add(TestText(Loc.T("Bench.Processor1Core2") + Cmp(r.CpuSingleGflops, previous?.CpuSingleGflops, "GFLOPS", "0"), 13, subtle: false));
        if (r.CpuAllGflops > 0) DeviceTestHost.Children.Add(TestText(Loc.F("Bench.ProcessorLogicalCores", Environment.ProcessorCount) + Cmp(r.CpuAllGflops, previous?.CpuAllGflops, "GFLOPS", "0")
            + Loc.F("Bench.HashingGbCompressionMb", r.CpuHashGBs, r.CpuCompMBs), 13, subtle: false));
        if (r.GpuTflops > 0) DeviceTestHost.Children.Add(TestText($"{r.Gpu} : " + Cmp(r.GpuTflops, previous?.GpuTflops, "TFLOPS", "0.00")
            + (r.GpuMemGBs > 0 ? Loc.F("Bench.VideoMemoryGb", r.GpuMemGBs) : "") + (r.GpuUsageAvg is double ua ? Loc.F("Bench.LoadedAverage", ua) : "")
            + (run.GpuPowerMax is double pm ? Loc.F("Bench.UpW", pm) : ""), 13, subtle: false));
        DeviceTestHost.Children.Add(TestText(Loc.T("Bench.TheseScoresComparingOwn")
            + Loc.T("Bench.GflopsTflopsBillionsTrillions"), 11.5));
        var again = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        again.Children.Add(TestButton("", Loc.T("Bench.RunAnotherTest"), () => OpenDeviceTest("bench"), accent: true));
        DeviceTestHost.Children.Add(again);
        _testCleanup = null;
    }

    // ================================================================== petits éléments
    private readonly List<(StackPanel options, TextBlock chevron)> _testRows = new();

    /// <summary>
    /// Un test = une ligne (nom, une phrase, durée). Les réglages et le bouton de lancement n'apparaissent qu'après le clic,
    /// et une seule ligne est dépliée à la fois : l'écran reste court.
    /// </summary>
    private FrameworkElement TestRow(string title, string text, string duration, Action<StackPanel> options, string launchText, Action launch)
    {
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel();
        texts.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13.5 });
        texts.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("Subtle"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        head.Children.Add(texts);
        var time = new TextBlock { Text = duration, Style = (Style)FindResource("Subtle"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 12, 0) };
        Grid.SetColumn(time, 1); head.Children.Add(time);
        var chevron = new TextBlock { Text = "\uE76C", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
        Grid.SetColumn(chevron, 2); head.Children.Add(chevron);

        var box = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        options?.Invoke(box);
        if (launch != null)
        {
            var go = TestButton("\uE768", launchText, launch, accent: true);
            go.HorizontalAlignment = HorizontalAlignment.Left;
            go.Margin = new Thickness(0, 2, 0, 0);
            box.Children.Add(go);
        }
        var body = new StackPanel();
        var headButton = new Button { Content = head, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Cursor = Cursors.Hand,
                                      HorizontalContentAlignment = HorizontalAlignment.Stretch, Focusable = true };
        headButton.Template = RowTemplate;
        body.Children.Add(headButton);
        body.Children.Add(box);
        _testRows.Add((box, chevron));
        headButton.Click += (_, _) =>
        {
            bool open = box.Visibility != Visibility.Visible;
            foreach (var (o, c) in _testRows) { o.Visibility = Visibility.Collapsed; c.Text = "\uE76C"; }
            if (open) { box.Visibility = Visibility.Visible; chevron.Text = "\uE70D"; }
        };
        return new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 8), Child = body };
    }

    /// <summary>Bouton sans décor (toute la ligne est cliquable, y compris au clavier).</summary>
    private static readonly ControlTemplate RowTemplate = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>"
        + "<Border Background='Transparent'><ContentPresenter/></Border></ControlTemplate>");

    private TextBlock Section(string text)
    {
        var t = new TextBlock { Text = text.ToUpperInvariant(), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Opacity = 0.85, Margin = new Thickness(0, 14, 0, 8) };
        // Annoncé comme titre, et sans les majuscules (épelées lettre à lettre par certains lecteurs d'écran)
        System.Windows.Automation.AutomationProperties.SetHeadingLevel(t, System.Windows.Automation.AutomationHeadingLevel.Level3);
        System.Windows.Automation.AutomationProperties.SetName(t, text);
        return t;
    }

    /// <summary>Choix exclusif sous forme de pastilles.</summary>
    private WrapPanel Choices(List<(string label, object value)> items, object current, Action<object> pick)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var buttons = new List<(Button b, object v)>();
        void Paint() { foreach (var (b, v) in buttons) b.BorderBrush = Equals(v, current) ? (Brush)FindResource("Accent") : (Brush)FindResource("Line"); }
        foreach (var (label, value) in items)
        {
            var b = SmallButton(null, label, null);
            b.Margin = new Thickness(0, 0, 8, 8);
            b.BorderThickness = new Thickness(1.5);
            var v = value;
            b.Click += (_, _) => { current = v; pick(v); Paint(); };
            buttons.Add((b, value));
            panel.Children.Add(b);
        }
        Paint();
        return panel;
    }

    private CheckBox Check(string text, bool value, Action<bool> set)
    {
        var c = new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 0, 18, 0) };
        c.Checked += (_, _) => set(true);
        c.Unchecked += (_, _) => set(false);
        return c;
    }

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
}

/// <summary>Courbe en direct (plusieurs séries, 10 dernières minutes), dessinée sans bibliothèque.</summary>
public sealed class LiveChart : FrameworkElement
{
    private readonly string _title;
    private readonly Dictionary<string, (Brush brush, List<double?> values)> _series = new();
    private const int Max = 600;

    public LiveChart(string title) { _title = title; }

    public void Add(string name, string color, double? value)
    {
        if (!_series.TryGetValue(name, out var s))
            _series[name] = s = ((Brush)new BrushConverter().ConvertFromString(color), new List<double?>());
        s.values.Add(value);
        if (s.values.Count > Max) s.values.RemoveAt(0);
    }

    public void Redraw() => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 50 || h < 40) return;
        var text = (Brush)Application.Current.FindResource("Text");
        var line = (Brush)Application.Current.FindResource("Line");
        dc.DrawRoundedRectangle((Brush)Application.Current.FindResource("Surface2"), new Pen(line, 1), new Rect(0, 0, w, h), 10, 10);
        var tf = new Typeface("Segoe UI");
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawText(new FormattedText(_title, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11.5, text, dpi) { }, new Point(12, 8));
        var all = _series.Values.SelectMany(s => s.values).Where(v => v != null).Select(v => v.Value).ToList();
        if (all.Count == 0)
        {
            dc.DrawText(new FormattedText(Loc.T("Bench.NoMeasurement"), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11, text, dpi), new Point(12, h / 2));
            return;
        }
        double lo = Math.Floor(Math.Min(all.Min(), all.Max() - 10) / 10) * 10, hi = Math.Ceiling((all.Max() + 2) / 10) * 10;
        if (hi - lo < 10) hi = lo + 10;
        var area = new Rect(40, 28, w - 52, h - 40);
        for (int i = 0; i <= 2; i++)
        {
            double v = lo + (hi - lo) * i / 2, y = area.Bottom - area.Height * i / 2;
            dc.DrawLine(new Pen(line, 1), new Point(area.Left, y), new Point(area.Right, y));
            dc.DrawText(new FormattedText(v.ToString("0"), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 10, text, dpi), new Point(8, y - 7));
        }
        int n = Math.Max(60, _series.Values.Max(s => s.values.Count));
        double lx = area.Right;
        foreach (var (name, (brush, values)) in _series.Reverse())
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                bool open = false;
                for (int i = 0; i < values.Count; i++)
                {
                    if (values[i] is not double v) { open = false; continue; }
                    var p = new Point(area.Left + area.Width * i / (n - 1), area.Bottom - (v - lo) / (hi - lo) * area.Height);
                    if (!open) { g.BeginFigure(p, false, false); open = true; } else g.LineTo(p, true, true);
                }
            }
            dc.DrawGeometry(null, new Pen(brush, 2), geo);
            var last = values.LastOrDefault(v => v != null);
            var label = new FormattedText(name + (last is double lv ? $" {lv:0}" : ""), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11, brush, dpi);
            lx -= label.Width + 14;
            dc.DrawText(label, new Point(lx + 10, 8));
        }
    }
}
