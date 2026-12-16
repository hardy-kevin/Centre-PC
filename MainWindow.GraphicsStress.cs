using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Test de contrainte graphique (même méthode que les « Stress Tests » de 3DMark) : la même scène 3D rendue en boucles successives ;
/// stabilité = images par seconde de la pire boucle ÷ meilleure boucle. Réussi à partir de 97 %.
/// </summary>
public partial class MainWindow
{
    private int _stressLoops = 20;

    /// <summary>Résultat d'un test de contrainte (aussi utilisé par le bilan).</summary>
    public sealed class StressResult
    {
        public List<double> LoopFps = new();
        public double? GpuTempMax, HotspotMax, PowerMax, ClockAvg;
        public string Failure;
        public double Stability => LoopFps.Count < 2 ? 0 : LoopFps.Min() / LoopFps.Max() * 100;
        public bool Passed => LoopFps.Count >= 2 && Stability >= 97 && Failure == null;
    }

    private void StartGraphicsStress()
    {
        _monitorWatch?.Stop();
        int loops = _stressLoops;
        if (_benchManaged && _hwinfo == null && Sensors.MonitorRunning() == null) { _ = PrepareHwinfoAsync(() => _ = RunGraphicsStressUiAsync(loops)); return; }
        _ = RunGraphicsStressUiAsync(loops);
    }

    /// <summary>
    /// Boucles de rendu mesurées une par une. <paramref name="tick"/> reçoit chaque seconde : boucle en cours, images/s, mesures.
    /// </summary>
    private async Task<StressResult> GraphicsStressAsync(Gpu.Adapter adapter, int loops, int loopSeconds, Sensors sensors,
                                                         Action<int, double, GpuReading> tick, CancellationToken ct)
    {
        var res = new StressResult();
        var clocks = new List<double>();
        using var load = new GpuRenderLoad(adapter);
        await Task.Delay(3000, ct).ContinueWith(_ => { });   // préchauffage : compilation et montée en fréquence
        for (int loop = 0; loop < loops && !ct.IsCancellationRequested; loop++)
        {
            long f0 = load.Frames; double s0 = load.Seconds;
            for (int sec = 0; sec < loopSeconds && !ct.IsCancellationRequested; sec++)
            {
                try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
                var s = sensors != null ? await Task.Run(() => { try { return sensors.Read(); } catch { return null; } }) : null;
                var g = s?.Gpus.FirstOrDefault(x => x.Luid == adapter.Luid) ?? s?.Gpus.FirstOrDefault();
                if (g?.Temp is double t) res.GpuTempMax = Math.Max(res.GpuTempMax ?? 0, t);
                if (g?.Hotspot is double h) res.HotspotMax = Math.Max(res.HotspotMax ?? 0, h);
                if (g?.PowerW is double p) res.PowerMax = Math.Max(res.PowerMax ?? 0, p);
                if (g?.ClockMHz is double c) clocks.Add(c);
                double elapsed = load.Seconds - s0;
                tick(loop, elapsed > 0 ? (load.Frames - f0) / elapsed : 0, g);
                if (load.Failure != null) { res.Failure = load.Failure; break; }
                if (g?.Temp is double gt && gt >= (g.TempMax is double gm ? gm - 2 : 95)) { res.Failure = Loc.F("GraphicsStress.SafetyStopGraphicsCard", gt); break; }
            }
            if (res.Failure != null || ct.IsCancellationRequested) break;
            double dt = load.Seconds - s0;
            if (dt > 0) res.LoopFps.Add((load.Frames - f0) / dt);
        }
        if (clocks.Count > 0) res.ClockAvg = clocks.Average();
        return res;
    }

    private async Task RunGraphicsStressUiAsync(int loops)
    {
        var adapter = Gpu.Adapters().FirstOrDefault(g => g.Luid == _benchGpuLuid) ?? Gpu.Adapters().FirstOrDefault();
        if (adapter == null) { ShowToast(Loc.T("GraphicsStress.NoDirect3d11Compatible")); return; }
        int loopSeconds = loops >= 20 ? 60 : 30;
        var cts = new CancellationTokenSource();
        DeviceTestHost.Children.Clear();
        var phase = TestText(Loc.T("GraphicsStress.PreparingScene"), 14, subtle: false);
        DeviceTestHost.Children.Add(phase);
        DeviceTestHost.Children.Add(Bar(out var progress, "#7C5CFF", 8));
        var live = TestText("", 13, subtle: false);
        live.Margin = new Thickness(0, 10, 0, 6);
        DeviceTestHost.Children.Add(live);
        var bars = new WrapPanel { Margin = new Thickness(0, 4, 0, 10) };
        DeviceTestHost.Children.Add(bars);
        var chart = new LiveChart(Loc.T("GraphicsStress.FramesPerSecond")) { Height = 140, Margin = new Thickness(0, 0, 0, 10) };
        DeviceTestHost.Children.Add(chart);
        DeviceTestHost.Children.Add(TestButton("", Loc.T("GraphicsStress.StopTest"), () => cts.Cancel()));
        Sensors sensors = null;
        try { sensors = new Sensors(); sensors.Read(); } catch { }
        SetThreadExecutionState(0x80000000 | 0x1 | 0x2);
        _testCleanup = () => { cts.Cancel(); };
        var start = DateTime.Now;
        int lastLoop = -1;
        var res = await GraphicsStressAsync(adapter, loops, loopSeconds, sensors, (loop, fps, g) =>
        {
            if (loop != lastLoop && lastLoop >= 0)
                bars.Children.Add(new Border { Width = 26, Height = 26, Margin = new Thickness(0, 0, 4, 4), CornerRadius = new CornerRadius(6), Background = BrushOfStatic("#2A10B981"),
                                               Child = new TextBlock { Text = (lastLoop + 1).ToString(), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
            lastLoop = loop;
            phase.Text = Loc.F("GraphicsStress.Loop", loop + 1, loops, adapter.Name);
            live.Text = Loc.F("GraphicsStress.Fps", fps) + (g?.Usage is double u ? Loc.F("GraphicsStress.LoadSuffix", u) : "") + (g?.Temp is double t ? $" · {t:0} °C" : "")
                      + (g?.Hotspot is double h ? Loc.F("GraphicsStress.HotSpotC", h) : "") + (g?.PowerW is double p ? $" · {p:0} W" : "") + (g?.ClockMHz is double c ? $" · {c:0} MHz" : "");
            chart.Add(Loc.T("GraphicsStress.FpsLegend"), "#22C55E", fps);
            chart.Redraw();
            progress.Width = Math.Min(1, (DateTime.Now - start).TotalSeconds / (loops * loopSeconds + 3)) * Math.Max(0, ((FrameworkElement)progress.Parent).ActualWidth);
        }, cts.Token);
        sensors?.Dispose();
        SetThreadExecutionState(0x80000000);
        _hwinfo?.Stop(); _hwinfo = null;
        _testCleanup = null;
        if (_testKind != "bench") return;

        // Verdict
        var points = new List<(DeviceStatus, string)>();
        bool partial = cts.IsCancellationRequested || res.LoopFps.Count < loops;
        if (res.Failure != null) points.Add((DeviceStatus.Problem, Loc.F("GraphicsStress.TestInterrupted", res.Failure)));
        if (res.LoopFps.Count >= 2)
            points.Add((res.Stability >= 97 ? DeviceStatus.Ok : res.Stability >= 90 ? DeviceStatus.Warning : DeviceStatus.Problem,
                Loc.F("GraphicsStress.StabilityFramesOverLoops", res.Stability, res.LoopFps.Min(), res.LoopFps.Max(), res.LoopFps.Count) +
                (res.Stability >= 97 ? Loc.T("GraphicsStress.Passed97Threshold") : Loc.T("GraphicsStress.Below97ThresholdCard"))));
        if (res.GpuTempMax is double gt) points.Add((gt >= 88 ? DeviceStatus.Warning : DeviceStatus.Ok, Loc.F("GraphicsStress.MaximumTemperatureC", gt) + (res.HotspotMax is double hs ? Loc.F("GraphicsStress.HotSpotC2", hs) : "") + "."));
        if (res.PowerMax is double pw) points.Add((DeviceStatus.Info, Loc.F("GraphicsStress.MaximumPowerDrawW", pw) + (res.ClockAvg is double ca ? Loc.F("GraphicsStress.AverageFrequencyMhz", ca) : ".")));
        if (partial && res.Failure == null) points.Add((DeviceStatus.Info, Loc.F("GraphicsStress.TestStoppedBeforeEnd", res.LoopFps.Count, loops)));
        var worst = points.Count > 0 ? points.Max(p => p.Item1) : DeviceStatus.Info;
        var history = Settings.Current.BenchHistory;
        history.Add(new BenchResult { Date = DateTime.Now, Kind = Loc.F("GraphicsStress.GraphicsStressLoops", loops), Method = BenchResult.CurrentMethod, Gpu = adapter.Name, GpuTempMax = res.GpuTempMax,
                                      Verdict = res.LoopFps.Count >= 2 ? Loc.F("GraphicsStress.Stability", res.Stability) : Loc.T("GraphicsStress.Incomplete") });
        while (history.Count > 30) history.RemoveAt(0);
        Settings.Save();

        DeviceTestHost.Children.Clear();
        var (title, color) = res.Passed && !partial ? (Loc.F("GraphicsStress.PassedStability", res.Stability), "#10B981")
                           : res.LoopFps.Count >= 2 && res.Stability >= 97 ? (Loc.F("GraphicsStress.StabilityPartialTest", res.Stability), "#10B981")
                           : res.LoopFps.Count >= 2 ? (Loc.F("GraphicsStress.FailedStability", res.Stability), worst == DeviceStatus.Problem ? "#EF4444" : "#F59E0B")
                           : (Loc.T("GraphicsStress.IncompleteTest"), "#F59E0B");
        DeviceTestHost.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = BrushOfStatic(color), Margin = new Thickness(0, 0, 0, 12) });
        foreach (var (level, text) in points)
        {
            var (_, cl, glyph) = StatusLook(level);
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var icon = new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), Foreground = BrushOfStatic(cl), Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            DeviceTestHost.Children.Add(row);
        }
        var table = new WrapPanel { Margin = new Thickness(0, 6, 0, 10) };
        double best = res.LoopFps.DefaultIfEmpty(1).Max();
        foreach (var (fps, i) in res.LoopFps.Select((f, i) => (f, i)))
            table.Children.Add(new Border { Width = 92, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(8, 4, 8, 4), CornerRadius = new CornerRadius(8),
                                            Background = (Brush)FindResource("Surface2"), BorderThickness = new Thickness(1),
                                            BorderBrush = BrushOfStatic(fps / best >= 0.97 ? "#10B981" : "#F59E0B"),
                                            Child = new TextBlock { Text = Loc.F("GraphicsStress.LoopFps", i + 1, fps), FontSize = 11.5 } });
        DeviceTestHost.Children.Add(table);
        DeviceTestHost.Children.Add(TestText(Loc.T("GraphicsStress.ScoreSpecificCentrePc"), 11.5));
        DeviceTestHost.Children.Add(TestButton("", Loc.T("GraphicsStress.RunAnotherTest"), () => OpenDeviceTest("bench"), accent: true));
    }
}
