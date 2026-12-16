using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Management;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CentrePC.Core;

/// <summary>Un constat du bilan : texte pour le client (clair, sans jargon) et texte technique (valeurs, codes, causes).</summary>
public sealed record CheckupFinding(DeviceStatus Level, string Area, string Client, string Technical, string Advice = null);

/// <summary>Une mesure chiffrée (annexe technique).</summary>
public sealed record CheckupMeasure(string Area, string Name, string Value, string Note = null);

/// <summary>Tout le bilan : inventaire, opérations réalisées, mesures, constats. Converti en rapport HTML imprimable.</summary>
public sealed class CheckupReport
{
    public DateTime Start { get; } = DateTime.Now;
    public DateTime End { get; set; }
    public string Level { get; set; }
    public string Customer { get; set; }
    public string Technician { get; set; }
    /// <summary>Coordonnées du technicien (téléphone, e-mail, société) reprises en tête du rapport.</summary>
    public string Contact { get; set; }
    /// <summary>Titre et sous-titre propres (comparaison de deux bilans) ; sinon ceux d'un bilan.</summary>
    public string Title { get; set; }
    public string Subtitle { get; set; }
    public string Machine { get; set; } = Environment.MachineName;
    public List<(string Section, List<(string Key, string Value)> Rows)> Inventory { get; } = new();
    public List<(DateTime Time, string Step, string Text)> Operations { get; } = new();
    public List<CheckupMeasure> Measures { get; } = new();
    public List<CheckupFinding> Findings { get; } = new();
    /// <summary>Tableaux techniques supplémentaires (cœur par cœur, endurance minute par minute…).</summary>
    public List<(string Title, string[] Head, List<string[]> Rows)> Tables { get; } = new();
    /// <summary>Chiffres clés (en tête du rapport, lisibles par tous).</summary>
    public List<(string Name, string Value)> KeyFigures { get; } = new();
    public bool Interrupted { get; set; }

    public void Op(string step, string text) => Operations.Add((DateTime.Now, step, text));
    public void Add(DeviceStatus level, string area, string client, string technical, string advice = null) =>
        Findings.Add(new CheckupFinding(level, area, client, technical, advice));
    public void Measure(string area, string name, string value, string note = null) => Measures.Add(new CheckupMeasure(area, name, value, note));

    public DeviceStatus Worst => Findings.Count == 0 ? DeviceStatus.Ok : Findings.Max(f => f.Level);

    public string VerdictTitle => Worst switch
    {
        DeviceStatus.Problem => Loc.T("Checkup.ProblemsNeedFixing"),
        DeviceStatus.Warning => Loc.T("Checkup.MachineWorksPointsWatch"),
        _ => Interrupted ? Loc.T("Checkup.PartialCheckupNothingAbnormal") : Loc.T("Checkup.MachineHealthy")
    };

    /// <summary>Résumé texte pour le client (à coller dans un e-mail ou un ticket).</summary>
    public string ClientText()
    {
        var sb = new StringBuilder();
        sb.AppendLine(Loc.F("Checkup.CheckupMachine", Machine, Start) + (string.IsNullOrWhiteSpace(Customer) ? "" : $" — {Customer}"));
        sb.AppendLine(Loc.F("Checkup.Result", VerdictTitle));
        sb.AppendLine();
        foreach (var f in Findings.OrderByDescending(f => f.Level))
            sb.AppendLine($"{Mark(f.Level)} {f.Area} : {f.Client}" + (f.Advice != null ? $" → {f.Advice}" : ""));
        sb.AppendLine();
        sb.AppendLine(Loc.F("Checkup.CheckupDurationMinFull", (End - Start).TotalMinutes, Level));
        return sb.ToString();
    }

    /// <summary>
    /// Bilan à partager (forum, Discord, personne qui aide) : configuration, chiffres clés et points relevés, sans rien
    /// de personnel. Pas de nom du PC, de client, de technicien, de numéro de série, de chemin, d'e-mail, de nom
    /// d'utilisateur ni de nom de personne (filtre des retours d'expérience). Seules des lignes choisies de
    /// l'inventaire sont reprises : jamais la liste des applications, des réseaux ni des fichiers.
    /// </summary>
    public string ShareText(string storeLink = null)
    {
        static string Clean(string s) => Feedback.Clean(s ?? "").Trim();
        string Row(string section, string key) =>
            Inventory.FirstOrDefault(i => i.Section == section).Rows?.FirstOrDefault(r => r.Key == key).Value;

        var sb = new StringBuilder();
        sb.AppendLine(Loc.F("Checkup.Share.Title", Start, Loc.T("Checkup.Level." + Level).ToLowerInvariant()));
        sb.AppendLine(Loc.F("Checkup.Result", VerdictTitle));

        var config = new List<string>();
        // « NOM-DU-PC · Fabricant Modèle » : seul le fabricant et le modèle sont gardés
        var machine = Row(Loc.T("Checkup.System"), "Machine");
        if (machine != null && machine.Contains(" · ")) machine = machine[(machine.IndexOf(" · ", StringComparison.Ordinal) + 3)..].Trim();
        else machine = null;
        void Line(string label, string value) { if (!string.IsNullOrWhiteSpace(value) && value != "—") config.Add($"- {label} : {Clean(value)}"); }
        Line("Windows", Row(Loc.T("Checkup.System"), "Windows"));
        Line(Loc.T("Checkup.Model"), machine);
        Line(Loc.T("Checkup.Motherboard"), Row(Loc.T("Checkup.System"), Loc.T("Checkup.Motherboard")));
        Line(Loc.T("Common.Processor"), Row(Loc.T("Checkup.ProcessorMemory"), Loc.T("Common.Processor")));
        Line(Loc.T("Checkup.Memory2"), Row(Loc.T("Checkup.ProcessorMemory"), Loc.T("Checkup.InstalledMemory")));
        foreach (var (name, value) in Inventory.FirstOrDefault(i => i.Section == Loc.T("Checkup.GraphicsCards")).Rows ?? new()) Line(Loc.T("Checkup.GraphicsCard"), $"{name}, {value}");
        foreach (var (name, value) in Inventory.FirstOrDefault(i => i.Section == Loc.T("Checkup.Drives")).Rows ?? new()) Line(Loc.T("Checkup.Drive"), $"{name}, {value}");
        if (config.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Configuration");
            foreach (var l in config) sb.AppendLine(l);
        }

        if (KeyFigures.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(Loc.T("Checkup.KeyFigures"));
            foreach (var (name, value) in KeyFigures) sb.AppendLine($"- {name} : {Clean(value)}");
        }

        sb.AppendLine();
        sb.AppendLine(Loc.T("Checkup.Findings"));
        var findings = Findings.Where(f => f.Level >= DeviceStatus.Info).OrderByDescending(f => f.Level).ThenBy(f => f.Area).ToList();
        if (findings.Count == 0) sb.AppendLine(Loc.T("Checkup.NoProblemsDetected"));
        foreach (var f in findings)
            sb.AppendLine($"{Mark(f.Level)} {f.Area} : {Clean(f.Client)}" + (f.Advice != null ? $" → {Clean(f.Advice)}" : ""));

        if (!string.IsNullOrEmpty(storeLink))
        {
            sb.AppendLine();
            sb.AppendLine(Loc.F("Checkup.CheckupDoneCentrePc", storeLink));
        }
        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    private static string Mark(DeviceStatus l) => l switch { DeviceStatus.Problem => "✗", DeviceStatus.Warning => "⚠", DeviceStatus.Info => "ℹ", _ => "✓" };

    /// <summary>Rapport HTML autonome et imprimable (PDF depuis le navigateur) : synthèse client, puis annexe technique.</summary>
    public string Html(string version)
    {
        static string E(string s) => WebUtility.HtmlEncode(s ?? "");
        string color(DeviceStatus l) => l switch { DeviceStatus.Problem => "#dc2626", DeviceStatus.Warning => "#d97706", DeviceStatus.Info => "#2563eb", _ => "#059669" };
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"" + Loc.Language + "\"><head><meta charset=\"utf-8\"><title>").Append(E(Title ?? Loc.F("Checkup.Html.TitleTag", Machine, Start))).Append("</title><style>");
        sb.Append(@"*{-webkit-print-color-adjust:exact;print-color-adjust:exact}
.kf{display:grid;grid-template-columns:repeat(auto-fill,minmax(200px,1fr));gap:10px;margin:8px 0 6px}.kf div{border:1px solid #e5e7eb;border-radius:10px;padding:8px 12px}
.kf b{display:block;font-size:17px}.kf span{color:#6b7280;font-size:12px}h4{margin:16px 0 4px;font-size:13px;text-transform:uppercase;letter-spacing:.04em;color:#6b7280}
body{font-family:'Segoe UI',system-ui,sans-serif;color:#1f2937;max-width:960px;margin:32px auto;padding:0 24px;line-height:1.45}
h1{font-size:26px;margin:0 0 4px}h2{font-size:18px;margin:32px 0 10px;border-bottom:2px solid #e5e7eb;padding-bottom:6px}h3{font-size:15px;margin:20px 0 8px}
.meta{color:#6b7280;font-size:13px}.verdict{border-radius:12px;padding:16px 20px;margin:20px 0;color:#fff;font-size:18px;font-weight:600}
.f{display:flex;gap:10px;margin:8px 0;align-items:flex-start}.dot{flex:none;width:10px;height:10px;border-radius:50%;margin-top:6px}
.adv{color:#4b5563;font-size:13px}.tech{color:#6b7280;font-size:12.5px;font-family:Consolas,monospace}
table{border-collapse:collapse;width:100%;font-size:13px;margin:6px 0 14px}td,th{border-bottom:1px solid #e5e7eb;padding:5px 8px;text-align:left;vertical-align:top}
th{background:#f9fafb;font-weight:600}td.k{width:34%;color:#4b5563}.ops td:first-child{white-space:nowrap;color:#6b7280;width:70px}
.bar{position:sticky;top:0;background:#fff;padding:8px 0;border-bottom:1px solid #eee;margin-bottom:10px}.bar button{font:inherit;padding:6px 14px;border-radius:8px;border:1px solid #d1d5db;background:#f9fafb;cursor:pointer;margin-right:6px}
.foot{margin-top:40px;color:#9ca3af;font-size:12px}@media print{.bar{display:none}body{margin:0}h2{break-after:avoid}table{break-inside:auto}tr{break-inside:avoid}}
.client .techonly{display:none}");
        sb.Append("</style></head><body>");
        sb.Append("<div class=\"bar\"><button onclick=\"document.body.classList.remove('client')\">").Append(E(Loc.T("Checkup.Html.TechVersion"))).Append("</button>")
          .Append("<button onclick=\"document.body.classList.add('client')\">").Append(E(Loc.T("Checkup.Html.ClientVersion"))).Append("</button><button onclick=\"print()\">").Append(E(Loc.T("Checkup.Html.Print"))).Append("</button></div>");
        sb.Append("<h1>").Append(E(Title ?? Loc.F("Checkup.Html.Title", Machine))).Append("</h1><div class=\"meta\">")
          .Append(E(Subtitle ?? Loc.F("Checkup.Html.Meta", Start, Start, End, (End - Start).TotalMinutes, Loc.T("Checkup.Level." + Level))));
        if (!string.IsNullOrWhiteSpace(Customer)) sb.Append(" · " + Loc.T("Checkup.Html.Customer") + " ").Append(E(Customer));
        if (!string.IsNullOrWhiteSpace(Technician)) sb.Append(" · " + Loc.T("Checkup.Html.DoneBy") + " ").Append(E(Technician));
        if (!string.IsNullOrWhiteSpace(Contact)) sb.Append(" · ").Append(E(Contact));
        sb.Append("</div>");
        // Une comparaison ne juge pas la machine : pas de verdict, seulement ce qui a changé
        if (Title == null) sb.Append("<div class=\"verdict\" style=\"background:").Append(color(Worst == DeviceStatus.Info ? DeviceStatus.Ok : Worst)).Append("\">").Append(E(VerdictTitle)).Append("</div>");

        // Chiffres clés
        if (KeyFigures.Count > 0)
        {
            sb.Append("<h2>").Append(E(Loc.T("Checkup.KeyFigures"))).Append("</h2><div class=\"kf\">");
            foreach (var (name, value) in KeyFigures) sb.Append("<div><span>").Append(E(name)).Append("</span><b>").Append(E(value)).Append("</b></div>");
            sb.Append("</div>");
        }

        // Synthèse, par degré d'urgence
        sb.Append("<h2>").Append(E(Loc.T("Checkup.Html.Summary"))).Append("</h2>");
        DeviceStatus? group = null;
        foreach (var f in Findings.OrderByDescending(f => f.Level).ThenBy(f => f.Area))
        {
            if (group != f.Level)
            {
                group = f.Level;
                sb.Append("<h4>").Append(f.Level switch { DeviceStatus.Problem => Loc.T("Checkup.Fix"), DeviceStatus.Warning => Loc.T("Checkup.Watch"), DeviceStatus.Info => Loc.T("Checkup.GoodKnow"), _ => Loc.T("Checkup.CheckedCompliant") }).Append("</h4>");
            }
            sb.Append("<div class=\"f\"><div class=\"dot\" style=\"background:").Append(color(f.Level)).Append("\"></div><div><b>").Append(E(f.Area)).Append(" :</b> ").Append(E(f.Client));
            if (f.Advice != null) sb.Append("<div class=\"adv\">→ ").Append(E(f.Advice)).Append("</div>");
            if (!string.IsNullOrEmpty(f.Technical)) sb.Append("<div class=\"tech techonly\">").Append(E(f.Technical)).Append("</div>");
            sb.Append("</div></div>");
        }

        // Opérations
        sb.Append("<h2>").Append(E(Loc.T("Checkup.Html.Operations"))).Append("</h2><table class=\"ops\">");
        foreach (var (time, step, text) in Operations) sb.Append("<tr><td>").Append(time.ToString("HH:mm:ss")).Append("</td><td><b>").Append(E(step)).Append("</b> — ").Append(E(text)).Append("</td></tr>");
        sb.Append("</table>");

        // Annexe technique
        sb.Append("<div class=\"techonly\"><h2>").Append(E(Loc.T("Checkup.Html.Appendix"))).Append("</h2>");
        foreach (var (section, rows) in Inventory)
        {
            sb.Append("<h3>").Append(E(section)).Append("</h3><table>");
            foreach (var (k, v) in rows) sb.Append("<tr><td class=\"k\">").Append(E(k)).Append("</td><td>").Append(E(v)).Append("</td></tr>");
            sb.Append("</table>");
        }
        if (Measures.Count > 0)
        {
            sb.Append($"<h3>{E(Loc.T("Checkup.Html.Measures"))}</h3><table><tr><th>{E(Loc.T("Checkup.Html.Area"))}</th><th>{E(Loc.T("Checkup.Html.Measure"))}</th><th>{E(Loc.T("Checkup.Html.Value"))}</th><th>{E(Loc.T("Checkup.Html.Comment"))}</th></tr>");
            foreach (var m in Measures) sb.Append("<tr><td>").Append(E(m.Area)).Append("</td><td>").Append(E(m.Name)).Append("</td><td><b>").Append(E(m.Value)).Append("</b></td><td>").Append(E(m.Note)).Append("</td></tr>");
            sb.Append("</table>");
        }
        foreach (var (title, head, rows) in Tables)
        {
            sb.Append("<h3>").Append(E(title)).Append("</h3><table><tr>");
            foreach (var h in head) sb.Append("<th>").Append(E(h)).Append("</th>");
            sb.Append("</tr>");
            foreach (var r in rows) { sb.Append("<tr>"); foreach (var c in r) sb.Append("<td>").Append(E(c)).Append("</td>"); sb.Append("</tr>"); }
            sb.Append("</table>");
        }
        sb.Append("<h3>").Append(E(Loc.T("Checkup.Html.Method"))).Append("</h3><p class=\"adv\">").Append(E(Loc.T("Checkup.Html.MethodText"))).Append("</p></div>");
        sb.Append("<div class=\"foot\">").Append(E(Loc.F("Checkup.Html.Footer", version, End))).Append("</div>");
        sb.Append("</body></html>");
        return sb.ToString();
    }
}

/// <summary>Inventaire de la machine (WMI, registre) et éléments utiles au diagnostic.</summary>
public static class SystemInventory
{
    public sealed class Facts
    {
        public string Os, OsVersion, Build, Board, Bios, BiosDate, PowerPlan, SecureBoot;
        public DateTime? BiosReleased, LastBoot, InstallDate, GpuDriverDate;
        public string Cpu; public int Cores, Threads;
        public double RamInstalled, RamUsable; public int RamModules, RamSlots; public long RamConfigured, RamRated; public string RamType;
        public List<(string Name, string Driver, DateTime? Date)> Gpus = new();
        public List<(string Name, string Kind, string Size, string Health)> Disks = new();
        public bool Laptop;
    }

    private static List<ManagementBaseObject> Q(string wql, string scope = null)
    {
        try
        {
            using var s = scope == null ? new ManagementObjectSearcher(wql) : new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql));
            return s.Get().Cast<ManagementBaseObject>().ToList();
        }
        catch { return new(); }
    }

    private static string S(ManagementBaseObject o, string p) { try { return o?[p]?.ToString()?.Trim(); } catch { return null; } }
    private static long N(ManagementBaseObject o, string p) { try { return o == null ? 0 : Convert.ToInt64(o[p] ?? 0); } catch { return 0; } }
    private static DateTime? D(ManagementBaseObject o, string p) { try { var v = S(o, p); return string.IsNullOrEmpty(v) ? null : ManagementDateTimeConverter.ToDateTime(v); } catch { return null; } }
    private static string Gb(double b) => b >= 1e12 ? $"{b / 1e12:0.##} {Loc.T("Unit.TB")}" : $"{b / 1073741824.0:0.#} {Loc.T("Unit.GB")}";

    public static Facts Collect(CheckupReport report)
    {
        var f = new Facts();
        var os = Q("SELECT Caption, Version, BuildNumber, InstallDate, LastBootUpTime FROM Win32_OperatingSystem").FirstOrDefault();
        string display = null; long ubr = 0;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            display = k?.GetValue("DisplayVersion") as string;
            ubr = Convert.ToInt64(k?.GetValue("UBR") ?? 0);
        }
        catch { }
        f.Os = S(os, "Caption"); f.Build = $"{S(os, "BuildNumber")}.{ubr}"; f.OsVersion = display;
        f.LastBoot = os != null ? D(os, "LastBootUpTime") : null; f.InstallDate = os != null ? D(os, "InstallDate") : null;
        var cs = Q("SELECT Manufacturer, Model, PCSystemType FROM Win32_ComputerSystem").FirstOrDefault();
        var bb = Q("SELECT Manufacturer, Product FROM Win32_BaseBoard").FirstOrDefault();
        var bios = Q("SELECT SMBIOSBIOSVersion, ReleaseDate, Manufacturer FROM Win32_BIOS").FirstOrDefault();
        f.Board = $"{S(bb, "Manufacturer")} {S(bb, "Product")}".Trim();
        f.Bios = $"{S(bios, "Manufacturer")} {S(bios, "SMBIOSBIOSVersion")}".Trim();
        f.BiosReleased = bios != null ? D(bios, "ReleaseDate") : null;
        f.Laptop = InputChecks.IsLaptop();
        var cpu = Q("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor");
        f.Cpu = S(cpu.FirstOrDefault(), "Name"); f.Cores = (int)cpu.Sum(c => N(c, "NumberOfCores")); f.Threads = (int)cpu.Sum(c => N(c, "NumberOfLogicalProcessors"));
        var modules = Q("SELECT Capacity, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber, DeviceLocator, SMBIOSMemoryType FROM Win32_PhysicalMemory");
        f.RamModules = modules.Count; f.RamInstalled = modules.Sum(m => (double)N(m, "Capacity"));
        f.RamSlots = (int)Q("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray WHERE Use = 3").Sum(o => N(o, "MemoryDevices"));
        f.RamConfigured = modules.Select(m => N(m, "ConfiguredClockSpeed")).Where(v => v > 0).DefaultIfEmpty(0).Min();
        // Vitesse annoncée : celle de la référence des barrettes (profil XMP / EXPO), WMI ne donnant souvent que la vitesse de base JEDEC
        f.RamRated = modules.Select(m => Math.Max(N(m, "Speed"), DeviceHealth.RatedFromPart(S(m, "PartNumber")))).Where(v => v > 0).DefaultIfEmpty(0).Min();
        f.RamType = N(modules.FirstOrDefault(), "SMBIOSMemoryType") switch { 26 => "DDR4", 34 => "DDR5", 24 => "DDR3", 30 => "LPDDR4", 35 => "LPDDR5", _ => null };
        f.RamUsable = N(Q("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault(), "TotalPhysicalMemory");
        foreach (var g in Q("SELECT Name, DriverVersion, DriverDate, PNPDeviceID FROM Win32_VideoController"))
            if (!(S(g, "PNPDeviceID") ?? "").StartsWith("ROOT", StringComparison.OrdinalIgnoreCase)) f.Gpus.Add((S(g, "Name"), S(g, "DriverVersion"), D(g, "DriverDate")));
        f.GpuDriverDate = f.Gpus.Select(g => g.Date).Where(d => d != null).DefaultIfEmpty(null).Max();
        foreach (var p in Q("SELECT FriendlyName, MediaType, BusType, Size, HealthStatus FROM MSFT_PhysicalDisk", @"\\.\root\Microsoft\Windows\Storage"))
        {
            long bus = N(p, "BusType"), media = N(p, "MediaType");
            f.Disks.Add((S(p, "FriendlyName"), bus == 17 ? Loc.T("Checkup.NvmeSsd") : media == 4 ? "SSD" : media == 3 ? Loc.T("Checkup.HardDrive") : bus == 7 ? "USB" : Loc.T("Checkup.Drive"),
                         Gb(N(p, "Size")), N(p, "HealthStatus") switch { 0 => Loc.T("Checkup.GoodHealth"), 1 => Loc.T("Checkup.HealthWarning"), 2 => Loc.T("Checkup.Failing"), _ => Loc.T("Checkup.HealthUnknown") }));
        }
        f.PowerPlan = PowerPlan();
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            f.SecureBoot = k?.GetValue("UEFISecureBootEnabled") is int sb ? (sb == 1 ? Loc.T("Checkup.On") : Loc.T("Checkup.Off")) : Loc.T("Checkup.SecureBootUnavailable");
        }
        catch { f.SecureBoot = Loc.T("Checkup.Unknown"); }

        report.Inventory.Add((Loc.T("Checkup.System"), new()
        {
            ("Machine", $"{Environment.MachineName} · {S(cs, "Manufacturer")} {S(cs, "Model")}".Trim()),
            ("Windows", $"{f.Os} {f.OsVersion} (build {f.Build})"),
            (Loc.T("Checkup.Inv.Installed"), f.InstallDate is DateTime inst ? Loc.F("Common.DateLong", inst) : "—"),
            (Loc.T("Checkup.Inv.UpSince"), f.LastBoot is DateTime lb ? Loc.F("Checkup.Inv.UpDays", (DateTime.Now - lb).TotalDays, lb) : "—"),
            (Loc.T("Checkup.Motherboard"), string.IsNullOrWhiteSpace(f.Board) ? "—" : f.Board),
            ("BIOS / UEFI", $"{f.Bios}" + (f.BiosReleased is DateTime bd ? Loc.F("Checkup.Inv.BiosOf", bd) : "")),
            (Loc.T("Checkup.SecureBoot"), f.SecureBoot),
            (Loc.T("Checkup.Inv.PowerMode"), f.PowerPlan ?? "—"),
            ("Type", f.Laptop ? Loc.T("Checkup.Laptop") : Loc.T("Checkup.DesktopComputer"))
        }));
        report.Inventory.Add((Loc.T("Checkup.ProcessorMemory"), new List<(string Key, string Value)>
        {
            (Loc.T("Common.Processor"), Loc.F("Checkup.CoresThreads", f.Cpu, f.Cores, f.Threads)),
            ("Microcode", CpuMicrocode.Assess(f.Cpu).tech),
            (Loc.T("Checkup.InstalledMemory"), Loc.F("Checkup.ModuleOutSlot", Gb(f.RamInstalled), f.RamModules, f.RamSlots) + (f.RamType != null ? $" · {f.RamType}" : "")),
            (Loc.T("Checkup.UsableMemory"), f.RamUsable > 0 ? Gb(f.RamUsable) : "—"),
            (Loc.T("Checkup.MemorySpeed"), f.RamConfigured > 0 ? Loc.F("Checkup.MtRatedModulesMt", f.RamConfigured, f.RamRated) : "—")
        }.Concat(modules.Select(m => ($"  {S(m, "DeviceLocator")}", $"{Gb(N(m, "Capacity"))} · {S(m, "Manufacturer")} {S(m, "PartNumber")}".Trim()))).ToList()));
        report.Inventory.Add((Loc.T("Checkup.GraphicsCards"), f.Gpus.Select(g => (g.Name, Loc.F("Checkup.Inv.Driver", g.Driver) + (g.Date is DateTime d ? Loc.F("Checkup.Inv.BiosOf", d) : ""))).ToList()));
        report.Inventory.Add((Loc.T("Checkup.Drives"), f.Disks.Select(d => (d.Name, Loc.F("Checkup.Health", d.Kind, d.Size, d.Health))).ToList()));
        return f;
    }

    private static string PowerPlan()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);   // sortie de powercfg dans la page de code de la console (accents)
            var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powercfg", "/getactivescheme")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage) });
            var o = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            var m = Regex.Match(o, @"\(([^)]+)\)\s*$");
            return m.Success ? m.Groups[1].Value : null;
        }
        catch { return null; }
    }
}

/// <summary>Historique de stabilité (journaux de Windows, 30 derniers jours) : écrans bleus, arrêts brutaux, erreurs matérielles, pilote graphique, disques, plantages.</summary>
public static class StabilityHistory
{
    public sealed class Result
    {
        public List<(DateTime When, string Code)> BlueScreens = new();
        public List<DateTime> UnexpectedShutdowns = new();
        public int WheaErrors, WheaWarnings, GpuDriverResets, DiskErrors;
        public DateTime? LastGpuReset, LastDiskError;
        public List<(string App, int Count)> AppCrashes = new();
        /// <summary>Détail des erreurs matérielles (date, numéro d'événement, début du message).</summary>
        public List<string> WheaDetails = new();
    }

    private static IEnumerable<EventRecord> Read(string log, string filter)
    {
        var list = new List<EventRecord>();
        try
        {
            var q = new EventLogQuery(log, PathType.LogName, $"*[System[{filter} and TimeCreated[timediff(@SystemTime) <= 2592000000]]]");
            using var r = new EventLogReader(q);
            for (var e = r.ReadEvent(); e != null && list.Count < 500; e = r.ReadEvent()) list.Add(e);
        }
        catch { }
        return list;
    }

    public static Result Collect()
    {
        var res = new Result();
        foreach (var e in Read("System", "(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001)"))
            using (e)
            {
                string code = null;
                try { code = Regex.Match(e.FormatDescription() ?? "", @"0x[0-9a-fA-F]{8}").Value; } catch { }
                res.BlueScreens.Add((e.TimeCreated ?? DateTime.MinValue, string.IsNullOrEmpty(code) ? Loc.T("Checkup.UnknownCode") : code));
            }
        foreach (var e in Read("System", "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41)")) using (e) res.UnexpectedShutdowns.Add(e.TimeCreated ?? DateTime.MinValue);
        foreach (var e in Read("System", "Provider[@Name='Microsoft-Windows-WHEA-Logger']"))
            using (e)
            {
                // Niveaux Windows : 1 critique, 2 erreur, 3 avertissement (erreur corrigée) ; 4 et 0 = simple information, ignorée
                if (e.Level is not (1 or 2 or 3)) continue;
                if (e.Level <= 2) res.WheaErrors++; else res.WheaWarnings++;
                string text = null;
                try { text = e.FormatDescription()?.Split('\n')[0].Trim(); } catch { }
                if (res.WheaDetails.Count < 8) res.WheaDetails.Add(Loc.F("Checkup.Event", e.TimeCreated, e.Id) + (string.IsNullOrEmpty(text) ? "" : $" · {(text.Length > 140 ? text[..140] + "…" : text)}"));
            }
        foreach (var e in Read("System", "(Provider[@Name='Display'] and EventID=4101)"))
            using (e) { res.GpuDriverResets++; res.LastGpuReset ??= e.TimeCreated; }
        foreach (var e in Read("System", "((Provider[@Name='disk'] and (EventID=7 or EventID=51 or EventID=153)) or (Provider[@Name='Ntfs'] and EventID=55) or (Provider[@Name='stornvme'] and EventID=11))"))
            using (e) { res.DiskErrors++; res.LastDiskError ??= e.TimeCreated; }
        var crashes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Read("Application", "(Provider[@Name='Application Error'] and EventID=1000)"))
            using (e)
            {
                string app = null;
                try { app = e.Properties.Count > 0 ? e.Properties[0].Value?.ToString() : null; } catch { }
                if (!string.IsNullOrEmpty(app)) crashes[app] = crashes.GetValueOrDefault(app) + 1;
            }
        res.AppCrashes = crashes.OrderByDescending(kv => kv.Value).Take(5).Select(kv => (kv.Key, kv.Value)).ToList();
        return res;
    }
}

/// <summary>Débit de la mémoire vive : copies de grands blocs sur plusieurs fils (lecture + écriture comptées).</summary>
public static class MemoryBench
{
    public static double MeasureGBs(double seconds, CancellationToken ct)
    {
        int threads = Math.Max(2, Environment.ProcessorCount / 2);
        const int size = 64 << 20;
        long bytes = 0;
        var until = DateTime.UtcNow.AddSeconds(seconds);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, _ =>
        {
            var a = GC.AllocateUninitializedArray<byte>(size);
            var b = GC.AllocateUninitializedArray<byte>(size);
            a.AsSpan().Fill(1);
            long local = 0;
            while (DateTime.UtcNow < until && !ct.IsCancellationRequested)
            {
                a.AsSpan().CopyTo(b); b.AsSpan().CopyTo(a);
                local += 4L * size;   // 2 copies, chacune lit et écrit
            }
            Interlocked.Add(ref bytes, local);
        });
        return bytes / sw.Elapsed.TotalSeconds / 1e9;
    }
}
