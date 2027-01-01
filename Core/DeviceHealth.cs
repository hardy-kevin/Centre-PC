using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace CentrePC.Core;

public enum DeviceStatus { Ok, Info, Warning, Problem }

/// <summary>Action proposée : lien (paramètres Windows, outil), opération immédiate, ou page de Centre PC.</summary>
public sealed class DeviceAction
{
    public string Label { get; set; }
    public string Glyph { get; set; } = "\uE8A7";
    public string Tip { get; set; }
    /// <summary>Lien ouvert par Windows (« ms-settings:sound », « devmgmt.msc »…).</summary>
    public string Uri { get; set; }
    /// <summary>Opération ; renvoie le message à afficher (null : rien).</summary>
    public Func<Task<string>> Run { get; set; }
    /// <summary>Page de Centre PC à ouvrir (« updates »).</summary>
    public string Goto { get; set; }
    public bool Primary { get; set; }
}

/// <summary>Point à signaler, avec ses propres actions (« Réactiver le son »).</summary>
public sealed class DeviceIssue
{
    public DeviceStatus Level { get; set; } = DeviceStatus.Warning;
    public string Text { get; set; }
    public List<DeviceAction> Actions { get; set; } = new();
}

/// <summary>Jauge (place utilisée d'un lecteur, charge de la batterie…) : remplie selon <see cref="Fraction"/>, colorée selon <see cref="Level"/>.</summary>
public sealed class DeviceGauge
{
    public string Label { get; set; }
    public string Detail { get; set; }
    public double Fraction { get; set; }
    public DeviceStatus Level { get; set; }
    /// <summary>Lecteur (« C:\\ ») : clic pour l'ouvrir, clic droit pour ses options.</summary>
    public string Path { get; set; }
    public bool External { get; set; }
    public bool IsSystem { get; set; }
}

/// <summary>Un appareil présenté visuellement (un disque et ses lecteurs) : nom, type, état et jauges.</summary>
public sealed class DeviceGroup
{
    public string Title { get; set; }
    public string Subtitle { get; set; }
    public string Glyph { get; set; }
    public DeviceStatus Level { get; set; }
    public string StatusText { get; set; }
    public bool External { get; set; }
    /// <summary>Disque physique (options : gestion des disques, test de vitesse).</summary>
    public bool IsDisk { get; set; }
    public List<DeviceGauge> Gauges { get; } = new();
}

/// <summary>Une famille de périphériques : état, informations, problèmes, et où aller plus loin.</summary>
public sealed class DeviceCard
{
    public string Key { get; set; }
    public string Title { get; set; }
    public string Glyph { get; set; }
    public string Color { get; set; }
    public string Headline { get; set; }
    public List<string> Lines { get; set; } = new();
    public List<DeviceIssue> Issues { get; set; } = new();
    public List<DeviceAction> Actions { get; set; } = new();
    /// <summary>Appareils présentés en tuiles visuelles (disques), en plus des lignes d'information.</summary>
    public List<DeviceGroup> Groups { get; } = new();
    /// <summary>Paramètres de Windows correspondants.</summary>
    public string SettingsUri { get; set; }
    /// <summary>
    /// Logiciels de fabricants proposés s'ils sont installés (noms cherchés dans la liste des applications).
    /// « Logitech G HUB::logitech,VID_046D » : proposé seulement si un périphérique de ce fabricant est branché
    /// (nom, fabricant ou identifiant USB trouvé dans <see cref="Hardware"/> ou les informations de la carte).
    /// </summary>
    public string[] Software { get; set; } = Array.Empty<string>();
    /// <summary>Noms, fabricants et identifiants des périphériques détectés (pour n'afficher que les logiciels utiles).</summary>
    public string Hardware { get; set; } = "";
    /// <summary>Types de périphériques présents (« gamepad », « mic », « speakers ») : l'interface n'affiche que ce qui sert.</summary>
    public HashSet<string> Present { get; } = new();

    /// <summary>Logiciels de la liste qui correspondent au matériel réellement branché.</summary>
    public IEnumerable<string> RelevantSoftware()
    {
        var hay = Hardware + " " + string.Join(" ", Lines);
        foreach (var entry in Software)
        {
            var parts = entry.Split("::");
            if (parts.Length == 1 || parts[1].Split(',').Any(t => hay.Contains(t.Trim(), StringComparison.OrdinalIgnoreCase))) yield return parts[0];
        }
    }
    public DeviceStatus Status => Issues.Count == 0 ? DeviceStatus.Ok : Issues.Max(i => i.Level);
}

/// <summary>
/// Diagnostic primaire des périphériques qui posent le plus souvent problème : son et micro, réseau et Internet, écrans
/// (fréquence d'affichage), disques (place, santé), batterie, imprimantes, Bluetooth, caméra, clavier / souris / manettes,
/// et périphériques en erreur dans Windows. Lecture seule, sauf les corrections proposées et demandées par l'utilisateur.
/// </summary>
public static partial class DeviceHealth
{
    /// <summary>Ordre d'affichage (les cartes en difficulté passent devant à l'affichage).</summary>
    public static readonly string[] Order = { "problems", "windows", "audio", "network", "display", "storage", "memory", "battery", "printers", "bluetooth", "camera", "input" };

    public static Func<Task<DeviceCard>> Collector(string key) => key switch
    {
        "problems" => () => Task.Run(ProblemDevices),
        "windows" => WindowsCard,
        "audio" => () => Task.Run(Audio),
        "network" => Network,
        "display" => () => Task.Run(Displays),
        "storage" => () => Task.Run(Storage),
        "memory" => () => Task.Run(Memory),
        "battery" => () => Task.Run(Battery),
        "printers" => () => Task.Run(Printers),
        "bluetooth" => () => Task.Run(Bluetooth),
        "camera" => () => Task.Run(Camera),
        "input" => () => Task.Run(Input),
        _ => () => Task.FromResult<DeviceCard>(null)
    };

    // ------------------------------------------------------------------ outils communs
    /// <summary>
    /// Comme <see cref="Query"/>, mais renvoie null quand Windows refuse la lecture (« Échec générique », fournisseur en
    /// panne, appel annulé) au lieu de la signaler comme une erreur de Centre PC : l'appelant explique le problème à l'utilisateur.
    /// </summary>
    private static List<ManagementBaseObject> QueryOrNull(string wql)
    {
        for (int attempt = 0; ; attempt++)
            try
            {
                using var s = new ManagementObjectSearcher(wql);
                return s.Get().Cast<ManagementBaseObject>().ToList();
            }
            catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.Failed or ManagementStatus.CallCanceled
                                                  or ManagementStatus.ProviderFailure or ManagementStatus.ProviderLoadFailure)
            {
                if (attempt == 0) { Thread.Sleep(500); continue; }
                Log.Info($"Périphériques : lecture refusée par Windows ({ex.ErrorCode}) : {wql}");
                return null;
            }
            catch (Exception ex) when (IsInterruptedRead(ex))
            {
                Log.Info("Périphériques : lecture interrompue par Windows (" + wql + ")");
                return null;
            }
            catch (Exception ex) { Log.Error("Périphériques : " + wql, ex); return new(); }
    }

    private static List<ManagementBaseObject> Query(string wql, string scope = null)
    {
        for (int attempt = 0; ; attempt++)
            try
            {
                using var s = scope == null ? new ManagementObjectSearcher(wql) : new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql));
                return s.Get().Cast<ManagementBaseObject>().ToList();
            }
            catch (Exception ex) when (IsInterruptedRead(ex))
            {
                // « Appel annulé » : Windows a interrompu la lecture (service redémarré, mise en veille, fermeture de session).
                // Un nouvel essai ; si Windows refuse encore, la carte s'affiche sans ces données, sans erreur à signaler.
                if (attempt == 0) { Thread.Sleep(500); continue; }
                Log.Info("Périphériques : lecture interrompue par Windows (" + wql + ")");
                return new();
            }
            catch (Exception ex) { Log.Error("Périphériques : " + wql, ex); return new(); }
    }

    /// <summary>
    /// Lecture interrompue ou refusée par Windows, et non erreur de Centre PC : « Appel annulé », fournisseur WMI qui ne se
    /// charge pas, appel annulé par le filtre de messages de COM (RPC_E_CALL_CANCELED, PC occupé ou session qui se ferme),
    /// ou Windows en train de s'arrêter (ERROR_SHUTDOWN_IN_PROGRESS : toutes les lectures échouent d'un coup).
    /// </summary>
    internal static bool IsInterruptedRead(Exception ex) => ex switch
    {
        ManagementException m => m.ErrorCode is ManagementStatus.CallCanceled or ManagementStatus.ProviderLoadFailure,
        System.Runtime.InteropServices.COMException c => c.HResult is unchecked((int)0x80010002) or unchecked((int)0x8007045B),
        _ => false
    };

    private static string Str(ManagementBaseObject o, string p) { try { return o[p]?.ToString(); } catch { return null; } }
    private static long Num(ManagementBaseObject o, string p) { try { return Convert.ToInt64(o[p] ?? 0); } catch { return 0; } }

    private static string Size(double bytes) => bytes >= 1e12 ? $"{bytes / 1e12:0.#} {Loc.T("Unit.TB")}" : bytes >= 1e9 ? $"{bytes / 1e9:0} {Loc.T("Unit.GB")}" : $"{bytes / 1e6:0} {Loc.T("Unit.MB")}";

    /// <summary>Lance une commande en administrateur (Windows demande l'autorisation) ; message de résultat.</summary>
    private static async Task<string> Elevated(string file, string args, string done)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo(Native.SystemTool(file), args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            if (p != null) await p.WaitForExitAsync();
            return p == null || p.ExitCode == 0 ? done : Loc.F("DeviceHealth.OperationDidnTComplete", p.ExitCode);
        }
        catch (System.ComponentModel.Win32Exception) { return Loc.T("DeviceHealth.ActionCanceled"); }
        catch (Exception ex) { return Loc.T("DeviceHealth.Failed") + ex.Message; }
    }

    /// <summary>
    /// Périphérique virtuel, créé par un logiciel (identifiant « ROOT\… » ou « SWD\… », adaptateurs VPN et réseaux virtuels) :
    /// son logiciel le désactive quand il ne s'en sert pas, et le désactive de nouveau si on l'active à sa place.
    /// </summary>
    private static bool IsVirtual(string id, string name) =>
        (id ?? "").StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase) || (id ?? "").StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase)
        || System.Text.RegularExpressions.Regex.IsMatch(name ?? "", @"virtual|virtuel", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Active un périphérique désactivé, puis vérifie qu'il l'est resté (sinon, explique pourquoi).</summary>
    private static async Task<string> EnableAsync(string id, string name)
    {
        int exit;
        try
        {
            var p = Process.Start(new ProcessStartInfo(Native.SystemTool("pnputil.exe"), $"/enable-device \"{id}\"") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            if (p == null) return Loc.T("DeviceHealth.CouldnTStartActivation");
            await p.WaitForExitAsync();
            exit = p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return Loc.T("DeviceHealth.ActionCanceledWindowsAsks"); }
        catch (Exception ex) { return Loc.T("DeviceHealth.Failed") + ex.Message; }
        if (exit == 3010) return Loc.F("DeviceHealth.WillTurnedNextPc", name);
        await Task.Delay(1500);
        InvalidateHardware();
        var code = Pnp($"DeviceID = '{id.Replace("\\", "\\\\").Replace("'", "\\'")}'").Select(o => Num(o, "ConfigManagerErrorCode")).DefaultIfEmpty(-1).First();
        if (code == 0) return Loc.F("DeviceHealth.Turned", name);
        if (code == 22)
            return exit == 0
                ? Loc.F("DeviceHealth.WasTurnedButSomething", name)
                : Loc.F("DeviceHealth.WindowsCouldnTTurn", name, exit);
        return code > 0 ? Loc.F("DeviceHealth.TurnedButStillReports", name, code) : Loc.F("DeviceHealth.NoLongerDetected", name);
    }

    /// <summary>L'accès à un capteur est-il refusé dans Confidentialité de Windows (« microphone », « webcam ») ?</summary>
    private static bool PrivacyDenied(string capability)
    {
        foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            try
            {
                using var k = hive.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\{capability}");
                if (string.Equals(k?.GetValue("Value") as string, "Deny", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }
        return false;
    }

    private static readonly Dictionary<long, string> ErrorCodes = new()
    {
        [1] = Loc.T("DeviceHealth.NotConfiguredCorrectly"), [3] = Loc.T("DeviceHealth.HasDamagedDriverMemory"), [10] = Loc.T("DeviceHealth.TStart"),
        [12] = Loc.T("DeviceHealth.LacksResourcesConflictAnother"), [14] = Loc.T("DeviceHealth.WaitingPcRestart"), [18] = Loc.T("DeviceHealth.NeedsDriversReinstalled"),
        [19] = Loc.T("DeviceHealth.HasDamagedConfiguration"), [21] = Loc.T("DeviceHealth.BeingRemoved"), [22] = Loc.T("DeviceHealth.TurnedOff"), [28] = Loc.T("DeviceHealth.HasNoDriverInstalled"),
        [29] = Loc.T("DeviceHealth.TurnedOffFirmwareBios"), [31] = Loc.T("DeviceHealth.IsnTWorkingWindows"), [32] = Loc.T("DeviceHealth.HasDisabledDriver"),
        [37] = Loc.T("DeviceHealth.HasDriverFailedStartup"), [39] = Loc.T("DeviceHealth.HasMissingDamagedDriver"), [41] = Loc.T("DeviceHealth.HasDriverLoadedBut"),
        [43] = Loc.T("DeviceHealth.WasStoppedBecauseReported"), [48] = Loc.T("DeviceHealth.HasBlockedDriverIncompatible"), [52] = Loc.T("DeviceHealth.HasUnsignedUnverifiableDriver")
    };

    /// <summary>
    /// Périphériques Windows (WMI, la lecture la plus lente) gardés en mémoire jusqu'au prochain branchement / retrait
    /// ou à la prochaine action : les réanalyses en direct d'une carte restent instantanées.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<ManagementBaseObject>> PnpCache = new();

    /// <summary>À appeler quand le matériel a pu changer (périphérique branché, activé, analyse complète).</summary>
    public static void InvalidateHardware() => PnpCache.Clear();

    /// <summary>Requête WMI sur le matériel, gardée en mémoire comme <see cref="Pnp"/>.</summary>
    private static List<ManagementBaseObject> CachedQuery(string wql, string scope = null) =>
        PnpCache.GetOrAdd((scope ?? "") + "§" + wql, _ => Query(wql, scope));

    private static List<ManagementBaseObject> Pnp(string where) =>
        PnpCache.GetOrAdd(where, w => Query($"SELECT Name, PNPClass, DeviceID, ConfigManagerErrorCode, Status, Manufacturer FROM Win32_PnPEntity WHERE {w}"));

    // ------------------------------------------------------------------ périphériques en erreur
    private static DeviceCard ProblemDevices()
    {
        var c = new DeviceCard
        {
            Key = "problems", Title = Loc.T("DeviceHealth.DevicesErrors"), Glyph = "\uE7BA", Color = "#EF4444",
            Actions =
            {
                new DeviceAction { Label = Loc.T("DeviceHealth.SearchDrivers"), Glyph = "\uE895", Goto = "updates", Tip = Loc.T("DeviceHealth.DriversOfferedWindowsUpdate") },
                new DeviceAction { Label = Loc.T("DeviceHealth.DetectHardware"), Glyph = "\uE72C", Tip = Loc.T("DeviceHealth.WindowsSearchesAgainConnected"),
                                   Run = () => Elevated("pnputil.exe", "/scan-devices", Loc.T("DeviceHealth.DetectionFinishedRunScan")) },
                new DeviceAction { Label = Loc.T("DeviceHealth.DeviceManager"), Glyph = "\uE7F8", Uri = "devmgmt.msc" }
            }
        };
        var bad = Pnp("ConfigManagerErrorCode <> 0").Where(o => Num(o, "ConfigManagerErrorCode") is not (24 or 45)).ToList();
        var virtualOff = new List<string>();
        foreach (var o in bad.OrderBy(o => Num(o, "ConfigManagerErrorCode") == 22 ? 1 : 0))
        {
            var code = Num(o, "ConfigManagerErrorCode");
            var name = Str(o, "Name") ?? Loc.T("DeviceHealth.UnknownDevice");
            var id = Str(o, "DeviceID");
            var issue = new DeviceIssue
            {
                Level = code == 22 ? DeviceStatus.Info : DeviceStatus.Problem,
                Text = Loc.F("DeviceHealth.DeviceError", name, ErrorCodes.TryGetValue(code, out var why) ? why : Loc.T("DeviceHealth.HasProblem"), code)
            };
            if (code == 22 && IsVirtual(id, name))
            {
                // Périphérique créé par un logiciel (VPN, réseau virtuel…) : c'est ce logiciel qui l'active quand il s'en sert
                virtualOff.Add(name);
                continue;
            }
            if (code == 22)
                issue.Actions.Add(new DeviceAction { Label = Loc.T("DeviceHealth.Turn"), Glyph = "\uE73E", Run = () => EnableAsync(id, name) });
            else if (code is 28 or 18 or 39 or 31 or 37)
                issue.Actions.Add(new DeviceAction { Label = Loc.T("DeviceHealth.LookDriver"), Glyph = "\uE895", Goto = "updates" });
            else
                issue.Actions.Add(new DeviceAction { Label = Loc.T("DeviceHealth.RestartDevice"), Glyph = "\uE72C",
                                                     Run = () => Elevated("pnputil.exe", $"/restart-device \"{id}\"", Loc.F("DeviceHealth.WasRestarted", name)) });
            c.Issues.Add(issue);
        }
        if (virtualOff.Count > 0)
            c.Lines.Add((virtualOff.Count == 1 ? Loc.T("DeviceHealth.TurnedOffSoftwareWhen") : Loc.T("DeviceHealth.TurnedOffTheirSoftware"))
                        + string.Join(", ", virtualOff.Distinct()));
        int real = c.Issues.Count(i => i.Level == DeviceStatus.Problem);
        c.Headline = real == 0 ? (c.Issues.Count == 0 ? Loc.T("DeviceHealth.AllDevicesRecognizedWindows") : Loc.T("DeviceHealth.NoBrokenDevicesSome"))
                   : real == 1 ? Loc.T("DeviceHealth.1DeviceIsnT") : Loc.F("DeviceHealth.DevicesArenTWorking", real);
        return c;
    }

    // ------------------------------------------------------------------ son
    private static DeviceCard Audio()
    {
        var c = new DeviceCard
        {
            Key = "audio", Title = Loc.T("DeviceHealth.SoundMicrophone"), Glyph = "\uE767", Color = "#EC4899", SettingsUri = "ms-settings:sound",
            Software = new[] { "Realtek Audio Console::realtek", "Dolby Access", "Nahimic", "Sonic Studio::asus,xonar,VID_0B05,VEN_1043", "SteelSeries GG::steelseries,VID_1038",
                               "Logitech G HUB::logitech,VID_046D", "Razer Synapse::razer,VID_1532", "Corsair iCUE::corsair,VID_1B1C", "HyperX NGENUITY::hyperx,VID_0951,VID_03F0",
                               "Voicemeeter", "Elgato Wave Link::elgato,VID_0FD9",
                               "Sound Blaster Command::creative,VEN_1102", "Creative App::creative,VEN_1102", "Sound Blaster Connect::creative,VEN_1102",
                               "FiiO::fiio,VID_2972", "Focusrite Control::focusrite,VID_1235", "Universal Audio Console::universal audio,VID_2B5A" }
        };
        var output = CoreAudio.Default(render: true);
        var input = CoreAudio.Default(render: false);
        c.Hardware = string.Join(" ", Pnp("PNPClass = 'MEDIA' OR PNPClass = 'AudioEndpoint'").Select(o => $"{Str(o, "Name")} {Str(o, "Manufacturer")} {Str(o, "DeviceID")}"));
        if (output == null)
            c.Issues.Add(new DeviceIssue { Level = DeviceStatus.Problem, Text = Loc.T("DeviceHealth.NoAudioOutputPlug"),
                                           Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.SoundSettings"), Uri = "ms-settings:sound" } } });
        else
        {
            c.Lines.Add(Loc.F("DeviceHealth.OutputLine", output.Name, output.Volume) + (output.Muted ? Loc.T("DeviceHealth.MutedSuffix") : ""));
            if (output.Muted || output.Volume < 2)
                c.Issues.Add(new DeviceIssue
                {
                    Text = output.Muted ? Loc.F("DeviceHealth.SoundMuted", output.Name) : Loc.F("DeviceHealth.VolumeZero", output.Name),
                    Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.Unmute"), Glyph = "\uE767", Primary = true,
                                                   Run = () => Task.Run(() => CoreAudio.Unmute(render: true) ? Loc.T("DeviceHealth.SoundUnmuted") : Loc.T("DeviceHealth.CouldnTChangeVolume")) } }
                });
        }
        if (input == null) c.Lines.Add(Loc.T("DeviceHealth.MicNone"));
        else
        {
            c.Lines.Add(Loc.F("DeviceHealth.MicLine", input.Name, input.Volume) + (input.Muted ? Loc.T("DeviceHealth.MutedSuffix") : ""));
            if (input.Muted || input.Volume < 2)
                c.Issues.Add(new DeviceIssue
                {
                    Text = input.Muted ? Loc.F("DeviceHealth.MicrophoneMutedPeopleT", input.Name) : Loc.F("DeviceHealth.LevelMicrophoneZero", input.Name),
                    Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.UnmuteMicrophone"), Glyph = "\uE720", Primary = true,
                                                   Run = () => Task.Run(() => CoreAudio.Unmute(render: false) ? Loc.T("DeviceHealth.MicrophoneUnmuted") : Loc.T("DeviceHealth.CouldnTChangeMicrophone")) } }
                });
            if (PrivacyDenied("microphone"))
                c.Issues.Add(new DeviceIssue
                {
                    Text = Loc.T("DeviceHealth.AppsArenTAllowed"),
                    Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.AllowMicrophone"), Glyph = "\uE72E", Uri = "ms-settings:privacy-microphone" } }
                });
        }
        SoundCards(c);
        if (output != null) c.Present.Add("speakers");
        if (input != null) c.Present.Add("mic");
        try { c.Issues.AddRange(InputChecks.Audio()); } catch (Exception ex) { Log.Error("Réglages du son", ex); }
        if (output != null) c.Actions.Add(new DeviceAction { Label = Loc.T("DeviceHealth.FindRightOutput"), Glyph = "\uE767", Goto = "test:speakers", Tip = Loc.T("DeviceHealth.TestsEachConnectedHeadset") });
        if (input != null) c.Actions.Add(new DeviceAction { Label = Loc.T("DeviceHealth.FindRightMicrophone"), Glyph = "\uE720", Goto = "test:mic", Tip = Loc.T("DeviceHealth.ShowsWhichMicrophoneReceives") });
        c.Headline = !c.Issues.Any(i => i.Level >= DeviceStatus.Warning) ? Loc.T("DeviceHealth.SoundMicrophoneActive") : Loc.T("DeviceHealth.SoundMicrophoneNeedsAttention");
        return c;
    }

    // ------------------------------------------------------------------ réseau
    private static readonly System.Text.RegularExpressions.Regex VirtualAdapter = new(
        @"hyper-v|virtualbox|vmware|vethernet|wsl|tap-|tunnel|loopback|bluetooth|wan miniport|npcap|zerotier|tailscale|wireguard|openvpn|nordlynx|pseudo",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Cartes réseau actives (hors cartes virtuelles). Windows peut refuser la liste pendant qu'une carte change d'état
    /// (Wi-Fi qui se reconnecte, VPN, sortie de veille) : nouvel essai, et une carte illisible est ignorée sans bloquer les autres.
    /// Null si la liste reste illisible.
    /// </summary>
    internal static async Task<List<(string kind, string description, string speed)>> ActiveAdaptersAsync(Func<NetworkInterface[]> list = null)
    {
        list ??= NetworkInterface.GetAllNetworkInterfaces;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            NetworkInterface[] all;
            try { all = list(); }
            catch (NetworkInformationException)
            {
                await Task.Delay(400 * (attempt + 1));
                continue;
            }
            var res = new List<(string, string, string)>();
            foreach (var n in all)
            {
                try
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel
                        || VirtualAdapter.IsMatch(n.Description + " " + n.Name)) continue;
                    var kind = n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : n.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? Loc.T("DeviceHealth.CableEthernet") : Loc.T("DeviceHealth.Network");
                    long bps = 0;
                    try { bps = n.Speed; } catch (NetworkInformationException) { }
                    var speed = bps > 0 ? $" · {(bps >= 1_000_000_000 ? $"{bps / 1e9:0.#} Gbit/s" : $"{bps / 1e6:0} Mbit/s")}" : "";
                    res.Add((kind, n.Description, speed));
                }
                catch (NetworkInformationException) { }   // carte qui disparaît ou se reconfigure : ignorée
            }
            return res;
        }
        Log.Info("Réseau : liste des cartes indisponible (Windows occupé), test d'Internet seul");
        return null;
    }

    private static async Task<DeviceCard> Network()
    {
        var c = new DeviceCard { Key = "network", Title = Loc.T("DeviceHealth.NetworkInternet"), Glyph = "\uE701", Color = "#3B82F6", SettingsUri = "ms-settings:network-status" };
        var up = await ActiveAdaptersAsync();
        if (up == null)
            // Windows n'a pas pu lister les cartes (l'une d'elles changeait d'état) : le test d'Internet ci-dessous reste valable
            c.Lines.Add(Loc.T("DeviceHealth.NetworkAdaptersListTemporarily"));
        else foreach (var (kind, description, speed) in up)
            c.Lines.Add($"{kind} : {description}{speed}");
        if (up != null && up.Count == 0)
        {
            c.Issues.Add(new DeviceIssue
            {
                Level = DeviceStatus.Problem, Text = Loc.T("DeviceHealth.NoActiveConnectionWi"),
                Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.WiFiSettings"), Glyph = "\uE701", Uri = "ms-settings:network-wifi" } }
            });
            c.Headline = Loc.T("DeviceHealth.PcIsnTConnected");
            return c;
        }

        // Internet joignable ? Même test que Windows, puis distinction box / DNS
        bool web = false, ip = false, dns = false;
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            web = (await http.GetStringAsync("http://www.msftconnecttest.com/connecttest.txt")).Contains("Microsoft Connect Test");
        }
        catch { }
        if (!web)
        {
            try { using var ping = new Ping(); ip = (await ping.SendPingAsync("1.1.1.1", 2000)).Status == IPStatus.Success; } catch { }
            try { dns = (await System.Net.Dns.GetHostAddressesAsync("www.microsoft.com")).Length > 0; } catch { }
        }
        if (web) c.Headline = Loc.T("DeviceHealth.ConnectedInternet");
        else if (ip && !dns)
        {
            c.Headline = Loc.T("DeviceHealth.InternetRespondsButSite");
            c.Issues.Add(new DeviceIssue
            {
                Level = DeviceStatus.Problem, Text = Loc.T("DeviceHealth.NameResolutionDnsFails"),
                Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.ClearDnsCache"), Glyph = "\uE72C", Primary = true,
                                               Run = () => Task.Run(() => DnsFlushResolverCache() ? Loc.T("DeviceHealth.DnsCacheClearedTry") : Loc.T("DeviceHealth.CouldnTClearDns")) } }
            });
        }
        else if (ip)
        {
            c.Headline = Loc.T("DeviceHealth.ConnectedButWebAccess");
            c.Issues.Add(new DeviceIssue { Level = DeviceStatus.Warning, Text = Loc.T("DeviceHealth.PublicNetworkMayAsk") });
        }
        else
        {
            c.Headline = Loc.T("DeviceHealth.ConnectedNetworkButNot");
            c.Issues.Add(new DeviceIssue
            {
                Level = DeviceStatus.Problem, Text = Loc.T("DeviceHealth.RouterInternetProviderIsn"),
                Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.Troubleshooter"), Glyph = "\uE90F", Uri = "ms-settings:troubleshoot" } }
            });
        }
        return c;
    }

    // ------------------------------------------------------------------ écrans et carte graphique
    private static DeviceCard Displays()
    {
        var c = new DeviceCard
        {
            Key = "display", Title = Loc.T("DeviceHealth.DisplaysGraphicsCard"), Glyph = "\uE7F4", Color = "#8B5CF6", SettingsUri = "ms-settings:display",
            Software = new[] { "NVIDIA App::nvidia", "NVIDIA Control Panel::nvidia", "Panneau de configuration NVIDIA::nvidia", "GeForce Experience::nvidia", "AMD Software::amd,radeon",
                               "Intel Graphics Command Center::intel", "Intel® Graphics Software::intel", "Intel Graphics Software::intel" }
        };
        int n = 0;
        foreach (var d in DisplayModes.Active())
        {
            n++;
            var name = d.Monitor;
            c.Lines.Add(Loc.F("DeviceHealth.Hz", name, d.Width, d.Height, d.Hz));
            if (d.MaxHz > d.Hz + 1)
            {
                var target = d;
                c.Issues.Add(new DeviceIssue
                {
                    Level = DeviceStatus.Warning,
                    Text = Loc.F("DeviceHealth.RunsHzAlthoughDisplay", name, d.Hz, d.MaxHz),
                    Actions = { new DeviceAction { Label = Loc.F("DeviceHealth.SwitchHz", d.MaxHz), Glyph = "\uE7F4", Primary = true,
                                                   Run = () => Task.Run(() => DisplayModes.SetRefresh(target) ? Loc.F("DeviceHealth.NowDisplaysHz", target.Monitor, target.MaxHz) : Loc.T("DeviceHealth.WindowsRefusedSetting")) },
                                new DeviceAction { Label = Loc.T("DeviceHealth.AdvancedSettings"), Uri = "ms-settings:display-advancedgraphics" } }
                });
            }
        }
        foreach (var g in Query("SELECT Name, DriverVersion, DriverDate, PNPDeviceID FROM Win32_VideoController"))
        {
            var gname = Str(g, "Name");
            if (string.IsNullOrEmpty(gname)) continue;
            // Écran virtuel (casque VR, bureau à distance, diffusion) : pas une carte graphique, ignoré
            if (IsVirtual(Str(g, "PNPDeviceID"), gname) || System.Text.RegularExpressions.Regex.IsMatch(gname, @"parsec|remote display|idd|indirect display|spacedesk|virtual display", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                continue;
            DateTime? date = null;
            try { var raw = Str(g, "DriverDate"); if (raw != null) date = ManagementDateTimeConverter.ToDateTime(raw); } catch { }
            c.Lines.Add(Loc.F("DeviceHealth.GraphicsCard", gname) + (date != null ? Loc.F("DeviceHealth.Driver", date) : ""));
            if (gname.Contains("Microsoft Basic Display", StringComparison.OrdinalIgnoreCase))
                c.Issues.Add(new DeviceIssue
                {
                    Level = DeviceStatus.Problem, Text = Loc.T("DeviceHealth.GraphicsCardUsesWindows"),
                    Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.InstallDriver"), Glyph = "\uE895", Goto = "updates", Primary = true } }
                });
            else if (date != null && DateTime.Now - date.Value > TimeSpan.FromDays(365))
                c.Issues.Add(new DeviceIssue
                {
                    Level = DeviceStatus.Info, Text = Loc.F("DeviceHealth.DriverOverYearOld", gname),
                    Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.SeeUpdates"), Glyph = "\uE895", Goto = "updates" } }
                });
        }
        c.Headline = n == 0 ? Loc.T("DeviceHealth.NoDisplayDetected") : n == 1 ? Loc.T("DeviceHealth.1Display") : Loc.F("DeviceHealth.Displays", n);
        return c;
    }

    // ------------------------------------------------------------------ stockage
    private static DeviceCard Storage()
    {
        var c = new DeviceCard
        {
            Key = "storage", Title = Loc.T("DeviceHealth.Drives"), Glyph = "\uEDA2", Color = "#10B981", SettingsUri = "ms-settings:storagesense",
            Software = new[] { "Samsung Magician::samsung", "Crucial Storage Executive::crucial,micron", "WD Dashboard::WDC,WD ,western digital,sandisk", "Western Digital Dashboard::WDC,WD ,western digital,sandisk",
                               "Kingston SSD Manager::kingston", "CrystalDiskInfo", "SeaTools::seagate" }
        };
        // Disques physiques (nom, type, santé) et lettres de lecteur de chacun
        const string ns = @"\\.\root\Microsoft\Windows\Storage";
        var letters = new Dictionary<char, string>();
        foreach (var part in CachedQuery("SELECT DiskNumber, DriveLetter FROM MSFT_Partition", ns))
        {
            var raw = Str(part, "DriveLetter");
            char l = raw?.Length == 1 ? raw[0] : (char)Num(part, "DriveLetter");
            if (char.IsLetter(l)) letters[char.ToUpperInvariant(l)] = Num(part, "DiskNumber").ToString();
        }
        var disks = new Dictionary<string, DeviceGroup>();
        foreach (var p in CachedQuery("SELECT DeviceId, FriendlyName, HealthStatus, MediaType, BusType, Size FROM MSFT_PhysicalDisk", ns))
        {
            var name = Str(p, "FriendlyName") ?? Loc.T("DeviceHealth.Drive");
            long bus = Num(p, "BusType"), media = Num(p, "MediaType"), health = Num(p, "HealthStatus");
            var kind = bus == 17 ? Loc.T("DeviceHealth.NvmeSsd") : media == 4 ? "SSD" : media == 3 ? Loc.T("DeviceHealth.HardDrive") : bus == 7 ? Loc.T("DeviceHealth.UsbDrive") : Loc.T("DeviceHealth.Drive");
            var g = new DeviceGroup
            {
                Title = name, Subtitle = $"{kind} · {Size(Num(p, "Size"))}" + (bus == 7 ? " · externe" : ""),
                Glyph = media == 3 ? "\uEDA2" : bus == 7 ? "\uE88E" : "\uE8B7",
                Level = health switch { 0 => DeviceStatus.Ok, 1 => DeviceStatus.Warning, 2 => DeviceStatus.Problem, _ => DeviceStatus.Info },
                StatusText = health switch { 0 => Loc.T("DeviceHealth.Healthy"), 1 => Loc.T("DeviceHealth.Warning"), 2 => Loc.T("DeviceHealth.Failing"), _ => Loc.T("DeviceHealth.UnknownStatus") },
                External = bus == 7, IsDisk = true
            };
            disks[Str(p, "DeviceId") ?? name] = g;
            c.Hardware += $" {name}";
            if (health is 1 or 2)
                c.Issues.Add(new DeviceIssue
                {
                    Level = health == 2 ? DeviceStatus.Problem : DeviceStatus.Warning,
                    Text = Loc.F("DeviceHealth.ReportsHealthProblemBack", name)
                });
        }
        DeviceGroup others = null;
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).OrderBy(d => d.Name))
        {
            double free = d.AvailableFreeSpace, total = d.TotalSize;
            double pct = total > 0 ? free * 100 / total : 100;
            var letter = d.Name.TrimEnd('\\');
            var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? letter : $"{letter} ({d.VolumeLabel})";
            bool system = string.Equals(d.Name, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);
            var level = pct < 5 || free < 5e9 ? DeviceStatus.Problem : pct < 10 || free < 10e9 ? DeviceStatus.Warning : DeviceStatus.Ok;
            var gauge = new DeviceGauge
            {
                Label = label + (system ? " · Windows" : ""), Detail = Loc.F("DeviceHealth.Free", Size(free), Size(total)),
                Fraction = total > 0 ? 1 - free / total : 0, Level = level, Path = d.Name, IsSystem = system
            };
            if (letters.TryGetValue(char.ToUpperInvariant(letter[0]), out var num) && disks.TryGetValue(num, out var g)) { gauge.External = g.External; g.Gauges.Add(gauge); }
            else (others ??= new DeviceGroup { Title = Loc.T("DeviceHealth.OtherDrives"), Glyph = "\uEDA2", Level = DeviceStatus.Ok }).Gauges.Add(gauge);
            if (level != DeviceStatus.Ok)
                c.Issues.Add(new DeviceIssue
                {
                    Level = level,
                    Text = Loc.F("DeviceHealth.AlmostFullFree", label, Size(free)) + (system ? Loc.T("DeviceHealth.WindowsSlowsDownUpdates") : Loc.T("DeviceHealth.LlSoonUnableSave")),
                    Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.FreeUpSpace"), Glyph = "\uE74D", Goto = "test:space", Primary = system } }
                });
        }
        // Disque système en premier, puis par lettre
        c.Groups.AddRange(disks.Values.OrderBy(g => g.Gauges.Any(x => x.Label.EndsWith("· Windows")) ? 0 : 1)
                               .ThenBy(g => g.Gauges.Count == 0 ? "~" : g.Gauges[0].Label));
        if (others != null) c.Groups.Add(others);
        c.Headline = c.Issues.Count == 0 ? Loc.T("DeviceHealth.SpaceAvailableDrivesHealthy") : Loc.T("DeviceHealth.DriveNeedsAttention");
        return c;
    }

    // ------------------------------------------------------------------ batterie
    private static DeviceCard Battery()
    {
        var bat = Query("SELECT EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery");
        if (bat.Count == 0) return null;   // PC fixe : pas de carte
        var c = new DeviceCard { Key = "battery", Title = Loc.T("DeviceHealth.Battery2"), Glyph = "\uE83F", Color = "#F59E0B", SettingsUri = "ms-settings:batterysaver" };
        var b = bat[0];
        var charge = Num(b, "EstimatedChargeRemaining");
        bool plugged = Num(b, "BatteryStatus") is 2 or 6 or 7 or 8 or 9;
        var group = new DeviceGroup { Title = Loc.T("DeviceHealth.Battery2"), Subtitle = plugged ? Loc.T("DeviceHealth.Plugged") : Loc.T("DeviceHealth.Battery"), Glyph = "\uE83F", Level = DeviceStatus.Ok };
        group.Gauges.Add(new DeviceGauge { Label = Loc.T("DeviceHealth.Charge"), Detail = $"{charge} %", Fraction = charge / 100.0,
                                           Level = charge < 10 && !plugged ? DeviceStatus.Problem : charge < 20 && !plugged ? DeviceStatus.Warning : DeviceStatus.Ok });
        c.Groups.Add(group);
        try
        {
            long design = Query("SELECT DesignedCapacity FROM BatteryStaticData", @"\\.\root\wmi").Select(o => Num(o, "DesignedCapacity")).FirstOrDefault();
            long full = Query("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", @"\\.\root\wmi").Select(o => Num(o, "FullChargedCapacity")).FirstOrDefault();
            if (design > 0 && full > 0)
            {
                var health = Math.Min(100, full * 100.0 / design);
                group.Gauges.Add(new DeviceGauge { Label = Loc.T("DeviceHealth.RemainingCapacity"), Detail = Loc.F("DeviceHealth.OriginalCapacity", health), Fraction = health / 100,
                                                   Level = health < 60 ? DeviceStatus.Warning : DeviceStatus.Ok });
                if (health < 60)
                    c.Issues.Add(new DeviceIssue { Level = DeviceStatus.Warning, Text = Loc.F("DeviceHealth.BatteryOnlyHoldsCapacity", health) });
            }
        }
        catch { }
        c.Actions.Add(new DeviceAction
        {
            Label = Loc.T("DeviceHealth.DetailedReport"), Glyph = "\uE9F9", Tip = Loc.T("DeviceHealth.WindowsReportWearBattery"),
            Run = async () =>
            {
                var file = Path.Combine(Path.GetTempPath(), "rapport-batterie.html");
                var p = Process.Start(new ProcessStartInfo(Native.SystemTool("powercfg.exe"), $"/batteryreport /output \"{file}\"") { CreateNoWindow = true, UseShellExecute = false });
                if (p != null) await p.WaitForExitAsync();
                if (!File.Exists(file)) return Loc.T("DeviceHealth.ReportUnavailablePc");
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
                return null;
            }
        });
        if (charge < 15 && !plugged) c.Issues.Add(new DeviceIssue { Level = DeviceStatus.Warning, Text = Loc.T("DeviceHealth.BatteryLowPlugCharger") });
        c.Headline = c.Issues.Count == 0 ? Loc.T("DeviceHealth.BatteryGoodCondition") : Loc.T("DeviceHealth.BatteryNeedsAttention");
        return c;
    }

    // ------------------------------------------------------------------ imprimantes
    private static readonly System.Text.RegularExpressions.Regex VirtualPrinter = new(
        @"pdf|xps|onenote|fax|send to|envoyer vers|anydesk|snagit|cutepdf|adobe", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static DeviceCard Printers()
    {
        var c = new DeviceCard
        {
            Key = "printers", Title = Loc.T("DeviceHealth.Printers"), Glyph = "\uE749", Color = "#06B6D4", SettingsUri = "ms-settings:printers",
            Software = new[] { "HP Smart::hp", "Epson::epson", "Canon::canon", "Brother::brother", "Samsung Printer::samsung", "Kyocera::kyocera", "Lexmark::lexmark", "Xerox::xerox" }
        };
        var all = QueryOrNull("SELECT Name, Default, WorkOffline, DetectedErrorState, PrinterStatus FROM Win32_Printer");
        if (all == null) return PrintersUnreadable(c);
        var printers = all.Where(p => !VirtualPrinter.IsMatch(Str(p, "Name") ?? "")).ToList();
        if (printers.Count == 0) return null;   // aucune imprimante réelle : pas de carte
        var jobs = Query("SELECT Name FROM Win32_PrintJob").Select(j => Str(j, "Name")?.Split(',')[0].Trim()).Where(n => n != null).ToList();
        foreach (var p in printers)
        {
            var name = Str(p, "Name");
            bool def = Str(p, "Default") == "True";
            int waiting = jobs.Count(j => j.Equals(name, StringComparison.OrdinalIgnoreCase));
            c.Lines.Add($"{name}{(def ? " · par défaut" : "")}{(waiting > 0 ? $" · {waiting} document(s) en attente" : "")}");
            var queue = new DeviceAction { Label = Loc.T("DeviceHealth.Queue"), Glyph = "\uE9F9", Uri = $"rundll32.exe printui.dll,PrintUIEntry /o /n \"{name}\"" };
            if (Str(p, "WorkOffline") == "True" || Num(p, "PrinterStatus") == 7)
                c.Issues.Add(new DeviceIssue { Text = Loc.F("DeviceHealth.OfflineTurnCheckConnection", name), Actions = { queue } });
            var err = Num(p, "DetectedErrorState");
            var errText = err switch { 3 => Loc.T("DeviceHealth.PaperAlmostOut"), 4 => Loc.T("DeviceHealth.OutPaper"), 5 => Loc.T("DeviceHealth.InkTonerAlmostOut"), 6 => Loc.T("DeviceHealth.OutInkToner"),
                                       7 => Loc.T("DeviceHealth.CoverOpen"), 8 => Loc.T("DeviceHealth.PaperJam"), 10 => Loc.T("DeviceHealth.InterventionRequired"), 11 => Loc.T("DeviceHealth.OutputTrayFull"), _ => null };
            if (errText != null) c.Issues.Add(new DeviceIssue { Level = err is 3 or 5 ? DeviceStatus.Info : DeviceStatus.Warning, Text = $"{name} : {errText}.", Actions = { queue } });
            if (waiting > 0 && errText == null)
                c.Issues.Add(new DeviceIssue { Level = DeviceStatus.Info, Text = Loc.F("DeviceHealth.DocumentWaitingIfThey", waiting, name), Actions = { queue } });
        }
        c.Headline = c.Issues.Count == 0 ? (printers.Count == 1 ? Loc.T("DeviceHealth.PrinterReady") : Loc.F("DeviceHealth.PrintersReady", printers.Count)) : Loc.T("DeviceHealth.PrinterNeedsAttention");
        return c;
    }

    /// <summary>
    /// Windows refuse de lister les imprimantes (« Échec générique ») : service d'impression arrêté, ou pilote
    /// d'imprimante défaillant. La carte l'explique au lieu de disparaître comme s'il n'y avait aucune imprimante.
    /// </summary>
    private static DeviceCard PrintersUnreadable(DeviceCard c)
    {
        var spooler = Query("SELECT State, StartMode FROM Win32_Service WHERE Name = 'Spooler'").FirstOrDefault();
        var state = spooler == null ? null : Str(spooler, "State");
        c.Headline = Loc.T("DeviceHealth.CouldnTReadPrinters");
        if (state != null && !state.Equals("Running", StringComparison.OrdinalIgnoreCase))
        {
            bool disabled = string.Equals(Str(spooler, "StartMode"), "Disabled", StringComparison.OrdinalIgnoreCase);
            c.Issues.Add(new DeviceIssue
            {
                Text = Loc.T(disabled ? "DeviceHealth.SpoolerStoppedDisabled" : "DeviceHealth.SpoolerStopped") + " "
                     + (disabled ? Loc.T("DeviceHealth.TurnPrintSpoolerService") : Loc.T("DeviceHealth.RestartPcIfProblem")),
                Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.WindowsServices"), Glyph = "\uE713", Uri = "services.msc" } }
            });
        }
        else
        {
            c.Issues.Add(new DeviceIssue
            {
                Text = Loc.T("DeviceHealth.WindowsTReadList"),
                Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.Printers"), Glyph = "\uE749", Uri = "ms-settings:printers" } }
            });
        }
        return c;
    }

    // ------------------------------------------------------------------ Bluetooth
    private static readonly System.Text.RegularExpressions.Regex BtNoise = new(
        @"service|enumerator|énumérateur|protocol|protocole|rfcomm|generic|générique|transport|attribute|avrcp|hands-free|mains libres|audio gateway|a2dp snk",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static DeviceCard Bluetooth()
    {
        var all = Pnp("PNPClass = 'Bluetooth'");
        var adapters = all.Where(o => (Str(o, "DeviceID") ?? "").StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)
                                      || (Str(o, "DeviceID") ?? "").StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)).ToList();
        if (adapters.Count == 0) return null;   // pas de Bluetooth sur ce PC
        var c = new DeviceCard
        {
            Key = "bluetooth", Title = "Bluetooth", Glyph = "\uE702", Color = "#2563EB", SettingsUri = "ms-settings:bluetooth",
            Software = new[] { "Sena Device Manager::sena", "Sony | Headphones Connect::WH-,WF-,sony", "Galaxy Buds::buds", "Bose Music::bose", "JBL Headphones::jbl" }
        };
        foreach (var a in adapters)
        {
            c.Lines.Add(Loc.F("DeviceHealth.AdapterLine", Str(a, "Name")));
            if (Num(a, "ConfigManagerErrorCode") != 0)
                c.Issues.Add(new DeviceIssue { Level = DeviceStatus.Problem, Text = Loc.F("DeviceHealth.BluetoothFailed", Num(a, "ConfigManagerErrorCode")),
                                               Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.DeviceManager"), Uri = "devmgmt.msc" } } });
        }
        var paired = all.Where(o => !adapters.Contains(o))
            .Select(o => Str(o, "Name")).Where(n => !string.IsNullOrWhiteSpace(n) && !BtNoise.IsMatch(n))
            .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(n => n).ToList();
        if (paired.Count > 0) c.Lines.Add(Loc.F("DeviceHealth.Paired", string.Join(", ", paired.Take(8)) + (paired.Count > 8 ? "…" : "")));
        c.Headline = c.Issues.Count == 0 ? Loc.F("DeviceHealth.BluetoothAvailablePairedDevice", paired.Count) : Loc.T("DeviceHealth.BluetoothIsnTWorking");
        c.Lines.Add(Loc.T("DeviceHealth.DeviceNoLongerConnects"));
        return c;
    }

    // ------------------------------------------------------------------ caméra
    private static DeviceCard Camera()
    {
        var cams = Pnp("PNPClass = 'Camera' OR PNPClass = 'Image'")
            .Where(o => Str(o, "PNPClass") == "Camera" || System.Text.RegularExpressions.Regex.IsMatch(Str(o, "Name") ?? "", "cam|caméra|camera|webcam", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .ToList();
        if (cams.Count == 0) return null;
        var c = new DeviceCard
        {
            Key = "camera", Title = Loc.T("DeviceHealth.Camera"), Glyph = "\uE714", Color = "#14B8A6", SettingsUri = "ms-settings:privacy-webcam",
            Software = new[] { "Logi Tune::logitech,VID_046D", "Logitech Capture::logitech,VID_046D", "Logitech G HUB::logitech,VID_046D", "Razer Synapse::razer,VID_1532", "Elgato Camera Hub::elgato,VID_0FD9" },
            Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.TestCamera"), Glyph = "\uE714", Uri = "microsoft.windows.camera:", Tip = Loc.T("DeviceHealth.OpensWindowsCameraApp") } }
        };
        foreach (var cam in cams)
        {
            c.Lines.Add(Str(cam, "Name"));
            c.Hardware += $" {Str(cam, "Manufacturer")} {Str(cam, "DeviceID")}";
            var code = Num(cam, "ConfigManagerErrorCode");
            if (code == 22)
                c.Issues.Add(new DeviceIssue { Text = Loc.F("DeviceHealth.CameraDisabled", Str(cam, "Name")),
                                               Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.Turn"), Glyph = "\uE73E", Primary = true,
                                                                              Run = () => EnableAsync(Str(cam, "DeviceID"), Str(cam, "Name")) } } });
            else if (code != 0)
                c.Issues.Add(new DeviceIssue { Level = DeviceStatus.Problem, Text = Loc.F("DeviceHealth.DeviceNotWorking", Str(cam, "Name"), code) });
        }
        if (PrivacyDenied("webcam"))
            c.Issues.Add(new DeviceIssue { Text = Loc.T("DeviceHealth.AppsArenTAllowed2"),
                                           Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.AllowCamera"), Glyph = "\uE72E", Uri = "ms-settings:privacy-webcam", Primary = true } } });
        c.Headline = c.Issues.Count == 0 ? Loc.T("DeviceHealth.CameraReady") : Loc.T("DeviceHealth.CameraNeedsAttention");
        return c;
    }

    // ------------------------------------------------------------------ clavier, souris, manettes
    private static DeviceCard Input()
    {
        var c = new DeviceCard
        {
            Key = "input", Title = Loc.T("DeviceHealth.KeyboardMouseControllers"), Glyph = "\uE765", Color = "#64748B", SettingsUri = "ms-settings:mousetouchpad",
            Software = new[] { "Logitech G HUB::logitech,VID_046D", "Logi Options+::logitech,VID_046D", "Logitech Options::logitech,VID_046D", "Razer Synapse::razer,VID_1532",
                               "Corsair iCUE::corsair,VID_1B1C", "SteelSeries GG::steelseries,VID_1038", "HyperX NGENUITY::hyperx,VID_0951,VID_03F0", "ROCCAT Swarm::roccat,VID_1E7D",
                               "Glorious Core::glorious,VID_258A", "Wootility::wooting,VID_31E3", "DS4Windows::VID_054C,dualshock,dualsense",
                               "Xbox Accessories::xbox,VID_045E", "Accessoires Xbox::xbox,VID_045E", "ASUS Armoury Crate::asus,rog,VID_0B05", "Armoury Crate::asus,rog,VID_0B05" }
        };
        var kb = Pnp("PNPClass = 'Keyboard'");
        var mice = Pnp("PNPClass = 'Mouse'");
        var pads = Pnp("PNPClass = 'HIDClass' OR PNPClass = 'XnaComposite' OR PNPClass = 'XboxComposite'")
            .Where(o => System.Text.RegularExpressions.Regex.IsMatch(Str(o, "Name") ?? "", @"game ?controller|manette|xbox|dualsense|dualshock|wireless controller|gamepad|joystick|contrôleur de jeu",
                                                                      System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .ToList();
        static string Names(List<ManagementBaseObject> list) =>
            string.Join(", ", list.Select(o => Str(o, "Name")).Where(n => n != null && !System.Text.RegularExpressions.Regex.IsMatch(n, "^(périphérique|clavier|souris|hid|standard)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                                   .Distinct().Take(4));
        string Line(string label, List<ManagementBaseObject> l) { var n = Names(l); return $"{label} : {l.Count}" + (n.Length > 0 ? $" ({n})" : ""); }
        c.Hardware = string.Join(" ", kb.Concat(mice).Concat(pads).Select(o => $"{Str(o, "Name")} {Str(o, "Manufacturer")} {Str(o, "DeviceID")}"));
        if (pads.Count > 0)
        {
            c.Present.Add("gamepad");
            c.Actions.Add(new DeviceAction { Label = Loc.T("DeviceHealth.TestControllers"), Glyph = "\uE7FC", Goto = "test:gamepad", Tip = Loc.T("DeviceHealth.ButtonsSticksTriggersVibration") });
            c.Actions.Add(new DeviceAction { Label = "Calibrer (Windows)", Glyph = "\uE7FC", Uri = "joy.cpl", Tip = Loc.T("DeviceHealth.WindowsGameControllersCalibration") });
        }
        bool laptop = InputChecks.IsLaptop();
        if (kb.Count > 0) c.Issues.AddRange(InputChecks.Keyboard(laptop));
        if (mice.Count > 0) c.Issues.AddRange(InputChecks.Mouse(laptop));
        c.Lines.Add(Line(Loc.T("DeviceHealth.Keyboards"), kb));
        c.Lines.Add(Line(Loc.T("DeviceHealth.MiceTouchpads"), mice));
        c.Lines.Add(pads.Count == 0 ? Loc.T("DeviceHealth.ControllersNoneConnected") : Line(Loc.T("DeviceHealth.Controllers"), pads));
        foreach (var o in kb.Concat(mice).Concat(pads).Where(o => Num(o, "ConfigManagerErrorCode") is not (0 or 24 or 45)))
            c.Issues.Add(new DeviceIssue { Level = DeviceStatus.Problem, Text = Loc.F("DeviceHealth.DeviceNotWorking", Str(o, "Name"), Num(o, "ConfigManagerErrorCode")),
                                           Actions = { new DeviceAction { Label = Loc.T("DeviceHealth.RestartDevice"), Glyph = "\uE72C",
                                                                          Run = () => Elevated("pnputil.exe", $"/restart-device \"{Str(o, "DeviceID")}\"", Loc.T("DeviceHealth.DeviceRestarted")) } } });
        c.Headline = c.Issues.Any(i => i.Level == DeviceStatus.Problem) ? Loc.T("DeviceHealth.InputDeviceIsnT")
                   : c.Issues.Any(i => i.Level == DeviceStatus.Warning) ? Loc.T("DeviceHealth.SettingGetsWayUsing")
                   : c.Issues.Count > 0 ? Loc.T("DeviceHealth.KeyboardMouseRecognizedFew")
                   : pads.Count > 0 ? Loc.T("DeviceHealth.KeyboardMouseControllersRecognized") : Loc.T("DeviceHealth.KeyboardMouseRecognized");
        return c;
    }

    /// <summary>Nom de la sortie audio et du micro utilisés par défaut (outils de test).</summary>
    public static string CurrentOutput() => CoreAudio.Default(render: true)?.Name;
    public static string CurrentInput() => CoreAudio.Default(render: false)?.Name;

    [DllImport("user32.dll")] private static extern bool MessageBeep(uint type);
    [DllImport("dnsapi.dll")] private static extern bool DnsFlushResolverCache();
}

/// <summary>Volume et coupure du son par l'API audio de Windows (Core Audio).</summary>
internal static partial class CoreAudio
{
    public sealed record Endpoint(string Name, float Volume, bool Muted);

    public static Endpoint Default(bool render)
    {
        try
        {
            var vol = Volume(render, out var name);
            if (vol == null) return null;
            Marshal.ThrowExceptionForHR(vol.GetMasterVolumeLevelScalar(out var level));
            Marshal.ThrowExceptionForHR(vol.GetMute(out var muted));
            Marshal.ReleaseComObject(vol);
            return new Endpoint(name, level * 100, muted);
        }
        catch (Exception ex) { Log.Error("Audio", ex); return null; }
    }

    /// <summary>Réactive le son (ou le micro) ; remonte le volume s'il était à zéro.</summary>
    public static bool Unmute(bool render)
    {
        try
        {
            var vol = Volume(render, out _);
            if (vol == null) return false;
            var ctx = Guid.Empty;
            vol.SetMute(false, ref ctx);
            vol.GetMasterVolumeLevelScalar(out var level);
            if (level < 0.05f) vol.SetMasterVolumeLevelScalar(render ? 0.4f : 0.7f, ref ctx);
            Marshal.ReleaseComObject(vol);
            return true;
        }
        catch (Exception ex) { Log.Error("Audio", ex); return false; }
    }

    private static IAudioEndpointVolume Volume(bool render, out string name)
    {
        name = null;
        var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            // eRender 0 / eCapture 1 ; eMultimedia 1 (eCommunications pour le micro : celui des appels)
            if (en.GetDefaultAudioEndpoint(render ? 0 : 1, render ? 1 : 2, out var dev) != 0 || dev == null) return null;
            name = FriendlyName(dev) ?? (render ? Loc.T("DeviceHealth.AudioOutput") : Loc.T("DeviceHealth.Microphone"));
            var iid = typeof(IAudioEndpointVolume).GUID;
            dev.Activate(ref iid, 0x17, IntPtr.Zero, out var obj);   // CLSCTX_ALL
            Marshal.ReleaseComObject(dev);
            return obj as IAudioEndpointVolume;
        }
        finally { Marshal.ReleaseComObject(en); }
    }

    private static string FriendlyName(IMMDevice dev)
    {
        try
        {
            dev.OpenPropertyStore(0, out var store);   // STGM_READ
            var key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
            store.GetValue(ref key, out var pv);
            var s = pv.vt == 31 ? Marshal.PtrToStringUni(pv.p) : null;   // VT_LPWSTR
            PropVariantClear(ref pv);
            Marshal.ReleaseComObject(store);
            return s;
        }
        catch { return null; }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        void OpenPropertyStore(int access, out IPropertyStore store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out int count);
        void GetAt(int index, out PROPERTYKEY key);
        void GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out int count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(int channel, float levelDb, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(int channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [StructLayout(LayoutKind.Sequential)] private struct PROPERTYKEY { public Guid fmtid; public int pid; }
    [StructLayout(LayoutKind.Sequential)] private struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p, p2; }
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);
}

/// <summary>Écrans actifs, fréquence actuelle et maximale à la même définition ; changement de fréquence.</summary>
internal static class DisplayModes
{
    public sealed record Display(string Device, string Monitor, int Width, int Height, int Hz, int MaxHz);

    public static List<Display> Active()
    {
        var res = new List<Display>();
        var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++, dd.cb = Marshal.SizeOf<DISPLAY_DEVICE>())
        {
            if ((dd.StateFlags & 0x1) == 0) continue;   // DISPLAY_DEVICE_ATTACHED_TO_DESKTOP
            var cur = NewMode();
            if (!EnumDisplaySettings(dd.DeviceName, -1, ref cur)) continue;   // ENUM_CURRENT_SETTINGS
            int max = cur.dmDisplayFrequency;
            var m = NewMode();
            for (int k = 0; EnumDisplaySettings(dd.DeviceName, k, ref m); k++)
                if (m.dmPelsWidth == cur.dmPelsWidth && m.dmPelsHeight == cur.dmPelsHeight && m.dmBitsPerPel == cur.dmBitsPerPel && m.dmDisplayFrequency > max)
                    max = m.dmDisplayFrequency;
            var mon = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            string name = EnumDisplayDevices(dd.DeviceName, 0, ref mon, 0) ? mon.DeviceString : null;
            if (string.IsNullOrWhiteSpace(name) || name.Contains("Generic", StringComparison.OrdinalIgnoreCase) || name.Contains("générique", StringComparison.OrdinalIgnoreCase))
                name = Loc.F("DeviceHealth.Display", res.Count + 1);
            res.Add(new Display(dd.DeviceName, name, cur.dmPelsWidth, cur.dmPelsHeight, cur.dmDisplayFrequency, max));
        }
        return res;
    }

    /// <summary>Passe l'écran à sa fréquence maximale, à la même définition (enregistré par Windows).</summary>
    public static bool SetRefresh(Display d)
    {
        var m = NewMode();
        if (!EnumDisplaySettings(d.Device, -1, ref m)) return false;
        m.dmDisplayFrequency = d.MaxHz;
        m.dmFields = 0x400000;   // DM_DISPLAYFREQUENCY
        return ChangeDisplaySettingsEx(d.Device, ref m, IntPtr.Zero, 0x1, IntPtr.Zero) == 0;   // CDS_UPDATEREGISTRY ; DISP_CHANGE_SUCCESSFUL
    }

    private static DEVMODE NewMode() => new() { dmSize = (short)Marshal.SizeOf<DEVMODE>() };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string device, uint index, ref DISPLAY_DEVICE dd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsEx(string device, ref DEVMODE dm, IntPtr hwnd, uint flags, IntPtr param);
}
