using System.Management;
using System.Text.Json;
using Microsoft.Win32;

namespace CentrePC.Core;

/// <summary>
/// État figé de l'installation à la date d'un bilan : Windows (version, mises à jour), BIOS, matériel, pilotes, applications
/// et leurs versions, mesures de performance et de stabilité. Deux instantanés comparés montrent ce qui a changé entre deux bilans.
/// Enregistrés en JSON dans Documents\Centre PC\Bilans (lisibles, transportables).
/// </summary>
public sealed class MachineSnapshot
{
    public DateTime Date { get; set; }
    public string Level { get; set; }
    public string Machine { get; set; }
    public string Windows { get; set; }
    public string Build { get; set; }
    public string Bios { get; set; }
    public string Board { get; set; }
    public string Cpu { get; set; }
    public string Ram { get; set; }
    public List<string> Gpus { get; set; } = new();
    public List<string> Disks { get; set; } = new();
    /// <summary>Applications installées : nom → version.</summary>
    public Dictionary<string, string> Apps { get; set; } = new();
    /// <summary>Pilotes : périphérique → « version (date) ».</summary>
    public Dictionary<string, string> Drivers { get; set; } = new();
    /// <summary>Mises à jour de Windows installées : numéro KB → date.</summary>
    public Dictionary<string, string> Updates { get; set; } = new();
    /// <summary>Mesures : nom → valeur (GFLOPS, températures, débits…).</summary>
    public Dictionary<string, double> Metrics { get; set; } = new();
    /// <summary>Constats du bilan (niveau et texte), pour suivre leur évolution.</summary>
    public List<string> Findings { get; set; } = new();
    public string Verdict { get; set; }

    public static string Folder
    {
        get
        {
            var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Centre PC", "Bilans");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string Save()
    {
        var path = Path.Combine(Folder, $"Instantané {Machine} {Date:yyyy-MM-dd HH-mm}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
        return path;
    }

    /// <summary>Dernier instantané de cette machine (avant celui en cours).</summary>
    public static MachineSnapshot Latest(string machine)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Folder, "Instantané *.json").OrderByDescending(File.GetLastWriteTime))
            {
                var s = JsonSerializer.Deserialize<MachineSnapshot>(File.ReadAllText(f));
                if (s != null && string.Equals(s.Machine, machine, StringComparison.OrdinalIgnoreCase)) return s;
            }
        }
        catch (Exception ex) { Log.Error("Instantanés", ex); }
        return null;
    }

    /// <summary>Tous les instantanés enregistrés, du plus récent au plus ancien (fichiers illisibles ignorés).</summary>
    public static List<MachineSnapshot> All()
    {
        var list = new List<MachineSnapshot>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(Folder, "Instantané *.json"))
                try { if (JsonSerializer.Deserialize<MachineSnapshot>(File.ReadAllText(f)) is { } s) list.Add(s); } catch { }
        }
        catch (Exception ex) { Log.Error("Instantanés", ex); }
        return list.OrderByDescending(s => s.Date).ToList();
    }


    // Noms des mesures : identifiants stables en français (gardés dans les instantanés), affichés dans la langue de l'interface
    private static readonly Dictionary<string, string> MetricKeys = new()
    {
        ["Arrêts brutaux (30 j)"] = "Metric.Shutdowns",
        ["Carte graphique TFLOPS"] = "Metric.GpuTflops",
        ["Carte graphique en charge °C"] = "Metric.GpuLoadTemp",
        ["Contrainte graphique images/s"] = "Metric.GpuStressFps",
        ["Contrainte graphique stabilité %"] = "Metric.GpuStressStability",
        ["Internet téléchargement Mbit/s"] = "Metric.InternetDown",
        ["Mémoire Go/s"] = "Metric.MemoryGbps",
        ["Mémoire vidéo Go/s"] = "Metric.VramGbps",
        ["Processeur 1 cœur GFLOPS"] = "Metric.Cpu1Core",
        ["Processeur au repos °C"] = "Metric.CpuIdleTemp",
        ["Processeur en charge °C"] = "Metric.CpuLoadTemp",
        ["Processeur tous les cœurs GFLOPS"] = "Metric.CpuAllCores",
        ["Stabilité : erreurs"] = "Metric.StabilityErrors",
        ["Écrans bleus (30 j)"] = "Metric.BlueScreens"
    };

    /// <summary>Nom affiché d'une mesure enregistrée (identifiant français stable).</summary>
    public static string MetricLabel(string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name ?? "", @"^Disque (\S+) (4K Q1 )?lecture Mo/s$");
        if (m.Success) return Loc.F(m.Groups[2].Success ? "Metric.Disk4kRead" : "Metric.DiskRead", m.Groups[1].Value);
        return name != null && MetricKeys.TryGetValue(name, out var k) ? Loc.T(k) : name;
    }

    private static string LevelName(string level) => string.IsNullOrEmpty(level) ? "" : Loc.T("Checkup.Level." + level);
    /// <summary>
    /// Rapport de comparaison entre deux instantanés au choix (le plus ancien sert de référence, quel que soit l'ordre donné) :
    /// changements d'installation, pilotes, mises à jour et évolution des mesures.
    /// </summary>
    public static CheckupReport Compare(MachineSnapshot a, MachineSnapshot b)
    {
        var (old, now) = a.Date <= b.Date ? (a, b) : (b, a);
        var report = new CheckupReport
        {
            Machine = now.Machine, Level = "Comparaison", End = DateTime.Now,
            Title = Loc.F("Snapshot.ComparisonTwoCheckups", now.Machine),
            Subtitle = Loc.F("Snapshot.CompareSubtitle", old.Date, LevelName(old.Level), now.Date, LevelName(now.Level))
        };
        if (!string.Equals(old.Machine, now.Machine, StringComparison.OrdinalIgnoreCase))
            report.Add(DeviceStatus.Warning, Loc.T("Snapshot.Machines"), Loc.T("Snapshot.TheseTwoCheckupsDon"),
                       $"{old.Machine} → {now.Machine}");
        now.CompareTo(old, report);
        return report;
    }

    // ------------------------------------------------------------------ relevé de l'installation
    /// <summary>Applications (registre « Programmes et fonctionnalités »), pilotes (WMI) et mises à jour de Windows.</summary>
    public void CaptureInstallation()
    {
        foreach (var (hive, path) in new[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        })
            try
            {
                using var root = hive.OpenSubKey(path);
                if (root == null) continue;
                foreach (var name in root.GetSubKeyNames())
                    try
                    {
                        using var k = root.OpenSubKey(name);
                        var display = (k?.GetValue("DisplayName") as string)?.Trim();
                        if (string.IsNullOrEmpty(display) || k.GetValue("SystemComponent") is int sc && sc == 1 || k.GetValue("ParentKeyName") != null) continue;
                        Apps[display] = (k.GetValue("DisplayVersion") as string)?.Trim() ?? "";
                    }
                    catch { }
            }
            catch { }

        try
        {
            using var s = new ManagementObjectSearcher("SELECT DeviceName, DriverVersion, DriverDate, DeviceClass FROM Win32_PnPSignedDriver");
            foreach (ManagementBaseObject o in s.Get())
            {
                var dev = o["DeviceName"]?.ToString()?.Trim();
                var cls = o["DeviceClass"]?.ToString();
                if (string.IsNullOrEmpty(dev) || cls is "SYSTEM" or "VOLUME" or "VOLUMESNAPSHOT" or "LEGACYDRIVER" or "SOFTWARECOMPONENT") continue;
                string date = null;
                try { date = ManagementDateTimeConverter.ToDateTime(o["DriverDate"]?.ToString()).ToString("yyyy-MM-dd"); } catch { }
                Drivers[dev] = $"{o["DriverVersion"]}" + (date != null ? $" ({date})" : "");
            }
        }
        catch (Exception ex) { Log.Error("Instantané : pilotes", ex); }

        try
        {
            using var s = new ManagementObjectSearcher("SELECT HotFixID, InstalledOn FROM Win32_QuickFixEngineering");
            foreach (ManagementBaseObject o in s.Get())
            {
                var id = o["HotFixID"]?.ToString();
                if (!string.IsNullOrEmpty(id)) Updates[id] = o["InstalledOn"]?.ToString() ?? "";
            }
        }
        catch (Exception ex) { Log.Error("Instantané : mises à jour", ex); }
    }

    // ------------------------------------------------------------------ comparaison
    /// <summary>Ce qui a changé depuis l'instantané précédent : constats dans le rapport et tableau détaillé.</summary>
    public void CompareTo(MachineSnapshot old, CheckupReport report)
    {
        if (old == null)
        {
            report.Add(DeviceStatus.Info, Loc.T("Snapshot.Tracking"), Loc.T("Snapshot.FirstCheckupMachineWill"),
                       Loc.T("Snapshot.NoPreviousSnapshotDocuments"));
            return;
        }
        var rows = new List<string[]>();
        void Row(string what, string before, string after) => rows.Add(new[] { what, before ?? "—", after ?? "—" });
        int days = Math.Max(0, (int)(Date - old.Date).TotalDays);

        if (old.Windows != Windows || old.Build != Build) Row("Windows", $"{old.Windows} ({old.Build})", $"{Windows} ({Build})");
        if (old.Bios != Bios) Row("BIOS / UEFI", old.Bios, Bios);
        if (old.Cpu != Cpu) Row(Loc.T("Common.Processor"), old.Cpu, Cpu);
        if (old.Ram != Ram) Row(Loc.T("Snapshot.Memory"), old.Ram, Ram);
        if (!old.Gpus.SequenceEqual(Gpus)) Row(Loc.T("Snapshot.GraphicsCards"), string.Join(", ", old.Gpus), string.Join(", ", Gpus));
        if (!old.Disks.SequenceEqual(Disks)) Row(Loc.T("Checkup.Drives"), string.Join(", ", old.Disks), string.Join(", ", Disks));

        var newUpdates = Updates.Keys.Except(old.Updates.Keys).OrderBy(k => k).ToList();
        foreach (var u in newUpdates) Row(Loc.T("Snapshot.WindowsUpdateInstalled"), null, $"{u} ({Updates[u]})");
        var addedApps = Apps.Keys.Except(old.Apps.Keys).OrderBy(k => k).ToList();
        var removedApps = old.Apps.Keys.Except(Apps.Keys).OrderBy(k => k).ToList();
        var updatedApps = Apps.Keys.Intersect(old.Apps.Keys).Where(k => Apps[k] != old.Apps[k]).OrderBy(k => k).ToList();
        foreach (var a in addedApps) Row(Loc.T("Snapshot.AppInstalled"), null, $"{a} {Apps[a]}");
        foreach (var a in removedApps) Row(Loc.T("Snapshot.AppRemoved"), $"{a} {old.Apps[a]}", null);
        foreach (var a in updatedApps) Row(Loc.T("Snapshot.AppUpdated"), $"{a} {old.Apps[a]}", Apps[a]);
        var changedDrivers = Drivers.Keys.Where(k => old.Drivers.TryGetValue(k, out var v) && v != Drivers[k]).OrderBy(k => k).ToList();
        var newDrivers = Drivers.Keys.Except(old.Drivers.Keys).OrderBy(k => k).ToList();
        var goneDrivers = old.Drivers.Keys.Except(Drivers.Keys).OrderBy(k => k).ToList();
        foreach (var d in changedDrivers) Row(Loc.F("Snapshot.DriverUpdated", d), old.Drivers[d], Drivers[d]);
        foreach (var d in newDrivers) Row(Loc.F("Snapshot.NewDeviceDriver", d), null, Drivers[d]);
        foreach (var d in goneDrivers) Row(Loc.F("Snapshot.DeviceRemoved", d), old.Drivers[d], null);

        // Mesures : évolution (une baisse de performance ou une hausse de température est signalée)
        var perfDrops = new List<string>();
        // Performances et températures dépendent du niveau du bilan (durée, charge) : comparées seulement à niveau égal.
        // Les compteurs d'incidents (erreurs, 30 jours) ne dépendent pas du niveau.
        bool skippedLevel = false;
        bool sameLevel = string.IsNullOrEmpty(old.Level) || string.IsNullOrEmpty(Level) || string.Equals(old.Level, Level, StringComparison.OrdinalIgnoreCase);
        foreach (var (name, value) in Metrics)
        {
            if (!old.Metrics.TryGetValue(name, out var before) || before == 0) continue;
            double change = (value / before - 1) * 100;
            if (Math.Abs(change) < 3 && !name.Contains("°C")) continue;
            Row(Loc.F("Snapshot.MeasureN", MetricLabel(name)), before.ToString("0.##"), $"{value:0.##} ({change:+0;-0} %)");
            // Sens de lecture : températures et compteurs d'incidents doivent baisser ; débits et scores doivent monter.
            // Le débit Internet et les accès 4K varient trop d'une mesure à l'autre pour déclencher une alerte.
            bool lowerIsBetter = name.Contains("°C") || name.Contains("erreurs") || name.Contains("(30 j)");
            bool noisy = name.Contains("Internet") || name.Contains("4K");
            if (noisy) continue;
            bool counter = name.Contains("erreurs") || name.Contains("(30 j)");
            if (!counter && !sameLevel) { skippedLevel = true; continue; }
            if (lowerIsBetter ? (name.Contains("°C") ? value - before >= 8 : value > before) : change <= -15)
                perfDrops.Add(name.Contains("°C") ? $"{MetricLabel(name)} : {before:0} → {value:0}" : $"{MetricLabel(name)} : {before:0.##} → {value:0.##} ({change:+0;-0} %)");
        }
        report.Tables.Add((Loc.F("Snapshot.ChangesSinceCheckupDay", old.Date, days), new[] { Loc.T("Snapshot.Item"), Loc.T("Snapshot.Before"), Loc.T("Snapshot.Now") }, rows));

        var summary = new List<string>();
        if (old.Build != Build) summary.Add(Loc.T("Snapshot.WindowsUpdated"));
        if (newUpdates.Count > 0) summary.Add(Loc.F("Snapshot.WindowsUpdate", newUpdates.Count));
        if (old.Bios != Bios) summary.Add(Loc.T("Snapshot.BiosChanged"));
        if (changedDrivers.Count + newDrivers.Count > 0) summary.Add(Loc.F("Snapshot.DriverChangedAdded", changedDrivers.Count + newDrivers.Count));
        if (addedApps.Count > 0) summary.Add(Loc.F("Snapshot.AppInstalled2", addedApps.Count));
        if (updatedApps.Count > 0) summary.Add(Loc.F("Snapshot.AppUpdate", updatedApps.Count));
        if (removedApps.Count > 0) summary.Add(Loc.F("Snapshot.AppRemoved2", removedApps.Count));
        report.Add(DeviceStatus.Info, Loc.T("Snapshot.SinceLastCheckup"),
            summary.Count == 0 ? Loc.F("Snapshot.NoChange", old.Date) : Loc.F("Snapshot.Since", old.Date, string.Join(", ", summary)),
            Loc.F("Snapshot.DifferenceDetailedAppendixPrevious", rows.Count, LevelName(old.Level), old.Verdict));
        if (perfDrops.Count > 0)
            report.Add(DeviceStatus.Warning, Loc.T("Snapshot.Trend"), Loc.F("Snapshot.Down", old.Date, string.Join(" ; ", perfDrops.Take(3))) + (perfDrops.Count > 3 ? "…" : "."),
                string.Join(" · ", perfDrops),
                summary.Count > 0 ? Loc.T("Snapshot.OneChangesAboveDriver") : Loc.T("Snapshot.CleanDustCheckPower"));
        else if (skippedLevel)
            report.Add(DeviceStatus.Info, Loc.T("Snapshot.Trend"), Loc.F("Snapshot.DifferentLevels", LevelName(old.Level), LevelName(Level)), $"{old.Level} → {Level}");
        // Constats apparus depuis
        var appeared = Findings.Except(old.Findings).Where(f => f.StartsWith("Problem") || f.StartsWith("Warning")).ToList();
        if (appeared.Count > 0 && old.Findings.Count > 0)
            report.Tables.Add((Loc.T("Snapshot.NewFindingsSinceLast"), new[] { "Constat" }, appeared.Select(a => new[] { a[(a.IndexOf('|') + 1)..] }).ToList()));
    }
}
