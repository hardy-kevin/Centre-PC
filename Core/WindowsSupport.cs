using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CentrePC.Core;

/// <summary>
/// « Mon Windows est-il encore protégé ? » : version de Windows, date de fin des mises à jour de sécurité, programme de
/// mises à jour étendues de Windows 10, et compatibilité avec Windows 11 (avec la cause et la façon de corriger).
/// Lecture seule : rien n'est modifié, rien n'est envoyé.
/// Dates : cycle de vie Microsoft (learn.microsoft.com/lifecycle), éditions Famille et Professionnel ; les éditions
/// Entreprise et Éducation ont un an de plus pour les versions « H2 ». À compléter à chaque nouvelle version de Windows.
/// </summary>
public static class WindowsSupport
{
    /// <summary>Versions connues : numéro de build → nom et fin des mises à jour (Famille / Professionnel).</summary>
    internal static readonly (int Build, string Version, DateTime? End)[] Releases =
    {
        (17763, "1809", new DateTime(2020, 11, 10)),
        (18362, "1903", new DateTime(2020, 12, 8)),
        (18363, "1909", new DateTime(2021, 5, 11)),
        (19041, "2004", new DateTime(2021, 12, 14)),
        (19042, "20H2", new DateTime(2022, 5, 10)),
        (19043, "21H1", new DateTime(2022, 12, 13)),
        (19044, "21H2", new DateTime(2023, 6, 13)),
        (19045, "22H2", new DateTime(2025, 10, 14)),
        (22000, "21H2", new DateTime(2023, 10, 10)),
        (22621, "22H2", new DateTime(2024, 10, 8)),
        (22631, "23H2", new DateTime(2025, 11, 11)),
        (26100, "24H2", new DateTime(2026, 10, 13)),
        (26200, "25H2", new DateTime(2027, 10, 12)),
        (28000, "26H1", new DateTime(2028, 3, 14)),
    };

    /// <summary>Fin du programme gratuit de mises à jour de sécurité étendues de Windows 10 (version 22H2, sur inscription).</summary>
    internal static readonly DateTime Windows10EsuEnd = new(2027, 10, 12);

    public sealed class OsInfo
    {
        public int Build;
        public string DisplayVersion;   // « 22H2 », « 25H2 »… (registre)
        public string Edition;          // EditionID : Core, Professional, Enterprise, EnterpriseS (LTSC)…
        public string ProductName;
    }

    public sealed class Win11Check
    {
        public string Cpu;
        public bool? CpuSupported;      // null : pas dans les familles connues, à vérifier
        public bool Sse42 = true;       // exigé par Windows 11 24H2 et suivants
        public double RamGb;
        public double SystemDiskGb;
        public int TpmVersion;          // 0 : aucune puce détectée (souvent désactivée dans le BIOS), 1 : 1.2, 2 : 2.0
        public bool Uefi;
        public bool? SecureBoot;
    }

    public sealed class Verdict
    {
        public DeviceStatus Level;
        public string Headline;
        public List<string> Lines = new();
        public List<DeviceIssue> Issues = new();
    }

    public static bool IsWindows11(int build) => build >= 22000;

    internal static bool IsLtsc(string edition) => (edition ?? "").EndsWith("S", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(edition ?? "", "EnterpriseS|IoTEnterpriseS", RegexOptions.IgnoreCase);

    internal static bool IsBusiness(string edition) => Regex.IsMatch(edition ?? "", "Enterprise|Education", RegexOptions.IgnoreCase) && !IsLtsc(edition);

    /// <summary>Version de Windows et date de fin des mises à jour (null : version plus récente que celles connues, ou préversion).</summary>
    internal static (string name, DateTime? end) Lookup(OsInfo os)
    {
        var known = Releases.FirstOrDefault(r => r.Build == os.Build);
        var name = known.Version ?? os.DisplayVersion ?? "";
        DateTime? end = known.Version == null ? null : known.End;
        // Entreprise / Éducation : un an de plus pour les versions « H2 » de Windows 11 (Windows 10 : même fin en 2025)
        if (end != null && IsWindows11(os.Build) && IsBusiness(os.Edition) && name.EndsWith("H2", StringComparison.OrdinalIgnoreCase))
            end = end.Value.AddYears(1);
        return (name, end);
    }

    private static string Date(DateTime d) => d.ToString("d MMMM yyyy", new System.Globalization.CultureInfo("fr-FR"));

    /// <summary>Le verdict, sans rien lire sur le PC : testable avec n'importe quelle situation.</summary>
    /// <summary>Pays de l'Espace économique européen : l'inscription aux mises à jour étendues de Windows 10 y est gratuite sans condition.</summary>
    private static readonly HashSet<string> Eea = new(StringComparer.OrdinalIgnoreCase)
    {
        "AT", "BE", "BG", "HR", "CY", "CZ", "DK", "EE", "FI", "FR", "DE", "GR", "HU", "IE", "IT", "LV", "LT", "LU", "MT", "NL", "PL", "PT",
        "RO", "SK", "SI", "ES", "SE", "IS", "LI", "NO",
        // Départements et régions d'outre-mer (codes de région parfois renvoyés par Windows)
        "GP", "MQ", "GF", "RE", "YT",
    };

    /// <summary>Pays ou région réglé dans Windows (code à deux lettres), lu sur le PC seulement.</summary>
    internal static string CurrentRegion()
    {
        try { return System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName; } catch { return ""; }
    }

    public static bool InEea(string region) => !string.IsNullOrEmpty(region) && Eea.Contains(region);

    public static Verdict Evaluate(OsInfo os, Win11Check hw, DateTime today, string biosUrl = null, string region = null)
    {
        var v = new Verdict();
        var (name, end) = Lookup(os);
        bool w11 = IsWindows11(os.Build);
        var label = $"Windows {(w11 ? "11" : "10")} {name}".Trim();
        v.Lines.Add($"{label} · build {os.Build}{(string.IsNullOrWhiteSpace(os.Edition) ? "" : " · " + EditionName(os.Edition))}");
        var update = new DeviceAction { Label = "Windows Update", Glyph = "", Uri = "ms-settings:windowsupdate", Primary = true };

        if (IsLtsc(os.Edition))
        {
            v.Level = DeviceStatus.Ok;
            v.Headline = $"{label} LTSC : édition à support long, mises à jour de sécurité assurées.";
            return v;
        }

        if (w11)
        {
            if (end == null)
            {
                v.Level = DeviceStatus.Ok;
                v.Headline = $"{label} : version récente, mises à jour de sécurité assurées.";
            }
            else if (end.Value.Date < today.Date)
            {
                v.Level = DeviceStatus.Problem;
                v.Headline = $"{label} ne reçoit plus de mises à jour de sécurité.";
                v.Issues.Add(new DeviceIssue
                {
                    Level = DeviceStatus.Problem,
                    Text = $"Cette version de Windows 11 n'est plus protégée depuis le {Date(end.Value)}. La version suivante est gratuite : installez-la depuis Windows Update.",
                    Actions = { update }
                });
            }
            else
            {
                v.Lines.Add($"Mises à jour de sécurité jusqu'au {Date(end.Value)}");
                bool soon = (end.Value - today).TotalDays <= 90;
                v.Level = soon ? DeviceStatus.Info : DeviceStatus.Ok;
                v.Headline = soon ? $"{label} : plus de mises à jour de sécurité dans {(int)(end.Value - today).TotalDays} jours." : $"{label} : à jour et protégé.";
                if (soon)
                    v.Issues.Add(new DeviceIssue
                    {
                        Level = DeviceStatus.Info,
                        Text = $"Cette version ne sera plus protégée après le {Date(end.Value)}. Installez la version suivante de Windows 11 (gratuite) d'ici là.",
                        Actions = { update }
                    });
            }
            return v;
        }

        // Windows 10
        bool is22H2 = os.Build == 19045;
        if (!is22H2)
        {
            v.Level = DeviceStatus.Problem;
            v.Headline = $"{label} ne reçoit plus aucune mise à jour de sécurité.";
            v.Issues.Add(new DeviceIssue
            {
                Level = DeviceStatus.Problem,
                Text = "Cette version de Windows 10 n'est plus protégée et ne peut pas recevoir les mises à jour de sécurité étendues. "
                     + "Installez d'abord la dernière version de Windows 10 (22H2) depuis Windows Update, ou passez directement à Windows 11 si le PC est compatible.",
                Actions = { update }
            });
        }
        else
        {
            bool esuOver = today.Date > Windows10EsuEnd;
            v.Level = esuOver ? DeviceStatus.Problem : DeviceStatus.Warning;
            v.Headline = esuOver ? $"{label} ne reçoit plus aucune mise à jour de sécurité." : $"{label} : la prise en charge de Windows 10 est terminée.";
            v.Issues.Add(new DeviceIssue
            {
                Level = v.Level,
                Text = esuOver
                    ? $"Windows 10 n'est plus protégé, même avec les mises à jour étendues (fin le {Date(Windows10EsuEnd)}). Passez à Windows 11 ou à un autre système."
                    : InEea(region ?? CurrentRegion())
                    ? $"Windows 10 n'est plus mis à jour depuis le 14 octobre 2025. Le programme gratuit de mises à jour de sécurité étendues le protège jusqu'au {Date(Windows10EsuEnd)}, "
                      + "à condition de s'y inscrire : dans Windows Update, lien « S'inscrire maintenant » (un compte Microsoft est demandé). Si le lien n'apparaît pas, le PC est peut-être déjà inscrit."
                    // Hors de l'Espace économique européen, Microsoft pose des conditions à l'inscription
                    : $"Windows 10 n'est plus mis à jour depuis le 14 octobre 2025. Le programme de mises à jour de sécurité étendues le protège jusqu'au {Date(Windows10EsuEnd)}, "
                      + "à condition de s'y inscrire : dans Windows Update, lien « S'inscrire maintenant ». Dans votre pays, l'inscription est gratuite si vous sauvegardez vos réglages avec "
                      + "Sauvegarde Windows (compte Microsoft) ; sinon elle s'obtient avec 1 000 points Microsoft Rewards ou un paiement unique (environ 30 dollars). "
                      + "Si le lien n'apparaît pas, le PC est peut-être déjà inscrit.",
                Actions = { update }
            });
        }

        // Peut-il passer à Windows 11 ?
        if (hw != null) AddWin11(v, hw, biosUrl);
        return v;
    }

    private static void AddWin11(Verdict v, Win11Check hw, string biosUrl)
    {
        var blockers = new List<string>();
        var bios = biosUrl == null ? null : new DeviceAction { Label = "Page du BIOS (fabricant)", Glyph = "", Uri = biosUrl };

        if (!hw.Sse42 || hw.CpuSupported == false) blockers.Add("processeur");
        if (hw.RamGb > 0 && hw.RamGb < 3.8) blockers.Add("mémoire");
        if (hw.SystemDiskGb > 0 && hw.SystemDiskGb < 60) blockers.Add("disque");

        bool tpmFix = hw.TpmVersion == 0;
        bool tpmOld = hw.TpmVersion == 1;
        bool sbFix = hw.Uefi && hw.SecureBoot == false;
        bool legacy = !hw.Uefi;

        v.Lines.Add("Compatibilité Windows 11 : "
            + $"processeur {(hw.Sse42 && hw.CpuSupported == true ? "oui" : hw.CpuSupported == null && hw.Sse42 ? "à vérifier" : "non")} · "
            + $"puce TPM 2.0 {(hw.TpmVersion == 2 ? "oui" : tpmOld ? "1.2 seulement" : "non détectée")} · "
            + $"démarrage sécurisé {(legacy ? "impossible (BIOS ancien mode)" : hw.SecureBoot == true ? "oui" : "désactivé")} · "
            + $"mémoire {hw.RamGb:0} Go · disque {hw.SystemDiskGb:0} Go");

        if (blockers.Count > 0)
        {
            v.Issues.Add(new DeviceIssue
            {
                Level = DeviceStatus.Info,
                Text = $"Ce PC ne peut pas passer à Windows 11 ({string.Join(", ", blockers)} insuffisant{(blockers.Count > 1 ? "s" : "")}). "
                     + "Restez sur Windows 10 inscrit aux mises à jour étendues, et prévoyez un autre PC ou un autre système avant leur fin.",
            });
            return;
        }

        if (tpmFix)
            v.Issues.Add(new DeviceIssue
            {
                Level = DeviceStatus.Info,
                Text = "La puce de sécurité TPM n'est pas détectée. Sur les PC de moins de 8 ans, elle est presque toujours présente mais désactivée : "
                     + "activez-la dans le BIOS (option « Intel PTT », « AMD fTPM » ou « TPM »), puis redémarrez.",
                Actions = bios == null ? new() : new() { bios }
            });
        else if (tpmOld)
            v.Issues.Add(new DeviceIssue { Level = DeviceStatus.Info, Text = "La puce TPM est en version 1.2 : Windows 11 demande la 2.0. Certains fabricants proposent une mise à jour dans le BIOS.", Actions = bios == null ? new() : new() { bios } });

        if (sbFix)
            v.Issues.Add(new DeviceIssue
            {
                Level = DeviceStatus.Info,
                Text = "Le démarrage sécurisé (Secure Boot) est désactivé : activez-le dans le BIOS (menu « Boot » ou « Sécurité »).",
                Actions = bios == null ? new() : new() { bios }
            });
        if (legacy)
            v.Issues.Add(new DeviceIssue
            {
                Level = DeviceStatus.Info,
                Text = "Le PC démarre en mode BIOS ancien (« Legacy ») : Windows 11 demande le mode UEFI. La conversion est possible sans tout réinstaller (outil MBR2GPT de Windows), "
                     + "mais elle est délicate : faites une sauvegarde complète et, si besoin, faites-vous aider."
            });

        if (hw.CpuSupported == null)
            v.Issues.Add(new DeviceIssue
            {
                Level = DeviceStatus.Info,
                Text = $"Processeur à vérifier dans la liste de Microsoft : {hw.Cpu}.",
                Actions = { new DeviceAction { Label = "Liste des processeurs", Glyph = "", Uri = "https://learn.microsoft.com/windows-hardware/design/minimum/windows-processor-requirements" } }
            });

        if (!tpmFix && !tpmOld && !sbFix && !legacy && hw.CpuSupported == true)
            v.Issues.Add(new DeviceIssue
            {
                Level = DeviceStatus.Info,
                Text = "Bonne nouvelle : ce PC peut passer à Windows 11, gratuitement. La mise à jour est proposée dans Windows Update ; vos fichiers et applications sont conservés.",
                Actions = { new DeviceAction { Label = "Passer à Windows 11", Glyph = "", Uri = "ms-settings:windowsupdate", Primary = true } }
            });
    }

    private static string EditionName(string edition) => edition switch
    {
        var e when e.StartsWith("Core", StringComparison.OrdinalIgnoreCase) => "Famille",
        var e when e.StartsWith("Professional", StringComparison.OrdinalIgnoreCase) => "Professionnel",
        var e when e.StartsWith("Education", StringComparison.OrdinalIgnoreCase) => "Éducation",
        var e when IsLtsc(e) => "Entreprise LTSC",
        var e when e.StartsWith("Enterprise", StringComparison.OrdinalIgnoreCase) => "Entreprise",
        _ => edition
    };

    /// <summary>
    /// Processeur dans les familles reconnues par Windows 11 ? Intel Core 8e génération et suivantes (et Core Ultra),
    /// AMD Ryzen 3000 et suivants ; Ryzen 1000 non. null : famille non tranchée ici (Ryzen 2000, Pentium, Celeron, Xeon…).
    /// </summary>
    internal static bool? CpuSupported(string cpu)
    {
        if (string.IsNullOrWhiteSpace(cpu)) return null;
        if (Regex.IsMatch(cpu, @"Core\(?T?M?\)?\s*Ultra", RegexOptions.IgnoreCase)) return true;
        var intel = Regex.Match(cpu, @"Core\(TM\)\s*i[3579]-(\d{4,5})|Core\s*i[3579]-(\d{4,5})", RegexOptions.IgnoreCase);
        if (intel.Success)
        {
            var num = intel.Groups[1].Success ? intel.Groups[1].Value : intel.Groups[2].Value;
            // 5 chiffres (i5-10400) ou 4 chiffres commençant par 1 (portables : i7-1165G7, i5-1235U) : génération sur 2 chiffres
            int gen = num.Length == 5 || num[0] == '1' ? int.Parse(num[..2]) : int.Parse(num[..1]);
            return gen >= 8;
        }
        if (Regex.IsMatch(cpu, @"Ryzen\s*AI|Core\s*[3579]\s+\d{3}[A-Z]*\b", RegexOptions.IgnoreCase)) return true;   // Ryzen AI, Intel Core 5 / 7 (série 1 et suivantes)
        var amd = Regex.Match(cpu, @"Ryzen\s*\d\s+(?:PRO\s+)?(\d)\d{3}", RegexOptions.IgnoreCase);
        if (amd.Success)
        {
            int series = int.Parse(amd.Groups[1].Value);
            return series == 1 ? false : series == 2 ? null : true;
        }
        return null;
    }

    // ------------------------------------------------------------------ lecture sur le PC
    public static OsInfo ReadOs()
    {
        var os = new OsInfo { Build = Environment.OSVersion.Version.Build };
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (int.TryParse(k?.GetValue("CurrentBuildNumber") as string, out var b)) os.Build = b;
            os.DisplayVersion = k?.GetValue("DisplayVersion") as string;
            os.Edition = k?.GetValue("EditionID") as string;
            os.ProductName = k?.GetValue("ProductName") as string;
        }
        catch (Exception ex) { Log.Error("Version de Windows", ex); }
        return os;
    }

    public static Win11Check ReadHardware(string cpuName)
    {
        var hw = new Win11Check { Cpu = cpuName ?? "" };
        hw.CpuSupported = CpuSupported(cpuName);
        try { hw.Sse42 = IsProcessorFeaturePresent(PF_SSE4_2_INSTRUCTIONS_AVAILABLE); } catch { }
        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem)) hw.RamGb = mem.ullTotalPhys / 1073741824.0;
        }
        catch { }
        try { hw.SystemDiskGb = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)).TotalSize / 1e9; } catch { }
        hw.TpmVersion = TpmVersion();
        try { hw.Uefi = GetFirmwareType(out var fw) && fw == 2; } catch { }
        try
        {
            using var sb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            if (sb?.GetValue("UEFISecureBootEnabled") is int on) hw.SecureBoot = on == 1;
        }
        catch { }
        return hw;
    }

    /// <summary>Version de la puce TPM, lue sans droits administrateur (service TBS de Windows) : 0 si aucune n'est disponible.</summary>
    private static int TpmVersion()
    {
        try
        {
            var info = new TPM_DEVICE_INFO();
            if (Tbsi_GetDeviceInfo((uint)Marshal.SizeOf<TPM_DEVICE_INFO>(), ref info) != 0) return 0;
            return info.tpmVersion == 2 ? 2 : info.tpmVersion == 1 ? 1 : 0;
        }
        catch { return 0; }
    }

    private const uint PF_SSE4_2_INSTRUCTIONS_AVAILABLE = 38;
    [DllImport("kernel32.dll")] private static extern bool IsProcessorFeaturePresent(uint feature);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetFirmwareType(out int firmwareType);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);
    [DllImport("tbs.dll")] private static extern uint Tbsi_GetDeviceInfo(uint size, ref TPM_DEVICE_INFO info);

    [StructLayout(LayoutKind.Sequential)]
    private struct TPM_DEVICE_INFO { public uint structVersion, tpmVersion, tpmInterfaceType, tpmImpRevision; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
}
