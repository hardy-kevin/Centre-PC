using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CentrePC.Core;

/// <summary>Un retour d'expérience en attente (tel qu'il serait envoyé, lisible par l'utilisateur).</summary>
public sealed class FeedbackEvent
{
    /// <summary>« erreur », « classement »…</summary>
    public string Type { get; set; }
    /// <summary>Jour seulement (pas l'heure).</summary>
    public string Jour { get; set; }
    public string Version { get; set; }
    public string Windows { get; set; }
    public Dictionary<string, string> Donnees { get; set; } = new();
    /// <summary>Empreinte du contenu : sert à ne pas enregistrer deux fois la même chose le même jour.</summary>
    public string Empreinte { get; set; }
}

/// <summary>
/// Retours d'expérience anonymes, sur accord explicite uniquement (désactivé par défaut ; refuser ne retire aucune fonction).
/// <list type="bullet">
/// <item>Rien n'est enregistré sans l'accord de l'utilisateur ; retirer l'accord vide la file.</item>
/// <item>Chaque texte est nettoyé avant d'entrer dans la file : dossier personnel, nom d'utilisateur, nom du PC, adresses e-mail.</item>
/// <item>La file est un fichier lisible (retours.json) : l'utilisateur voit exactement ce qui partirait, et peut tout effacer.</item>
/// <item>Ni nom de fichier, ni contenu de document, ni adresse IP conservée côté serveur ; identifiant d'installation aléatoire, renouvelé chaque mois.</item>
/// </list>
/// Envoi groupé une fois par jour au plus vers <see cref="Endpoint"/> ; en cas d'échec, la file reste sur le PC pour la fois suivante.
/// </summary>
public static partial class Feedback
{
    /// <summary>Point d'entrée HTTPS (Cloudflare Workers, code dans Serveur/). Vide : aucun envoi.</summary>
    public static string Endpoint { get; internal set; } = "https://centre-pc-retours.centre-pc.workers.dev/v1/retours";

    private const int MaxEvents = 200, MaxText = 600;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string QueuePath => Path.Combine(Settings.DataDir, "retours.json");
    /// <summary>Durée de conservation, sur le PC comme sur le service : au-delà, un retour non envoyé est oublié.</summary>
    public const int KeepDays = 90;
    public static bool Enabled => Settings.Current?.FeedbackConsent == true && Available;

    // ------------------------------------------------------------------ pays
    /// <summary>
    /// Pays où les retours sont proposés : seulement ceux dont les règles de protection des données ont été vérifiées.
    /// Partout ailleurs, Centre PC fonctionne pareil, sans retours (« dans le doute, rien »).
    /// </summary>
    private static readonly HashSet<string> AllowedRegions = new(StringComparer.OrdinalIgnoreCase)
    {
        // Union européenne et Espace économique européen (RGPD), régions ultrapériphériques et collectivités françaises
        "AT", "BE", "BG", "HR", "CY", "CZ", "DK", "EE", "FI", "FR", "DE", "GR", "HU", "IE", "IT", "LV", "LT", "LU", "MT", "NL",
        "PL", "PT", "RO", "SK", "SI", "ES", "SE", "IS", "LI", "NO",
        "GP", "MQ", "GF", "RE", "YT", "MF", "BL", "PM", "NC", "PF", "WF",
        // Autres pays vérifiés
        "CH", "CA", "BM", "KY"
    };
    private static string[] _regions;
    /// <summary>Tests : pays simulés.</summary>
    internal static string[] RegionsForTests { get; set; }

    /// <summary>
    /// Pays réglés dans Windows, lus sur le PC seulement (jamais envoyés) : celui du format régional et celui de
    /// « Pays ou région ». Les deux doivent être des pays autorisés pour que les retours soient proposés.
    /// </summary>
    public static IReadOnlyList<string> CurrentRegions()
    {
        if (RegionsForTests != null) return RegionsForTests;
        if (_regions != null) return _regions;
        var list = new List<string>();
        try { list.Add(System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName); } catch { }
        try
        {
            var sb = new StringBuilder(16);
            if (GetUserDefaultGeoName(sb, sb.Capacity) > 0) list.Add(sb.ToString());
        }
        catch { }   // Windows trop ancien : le format régional suffit
        return _regions = list.ToArray();
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetUserDefaultGeoName(StringBuilder geoName, int geoNameCount);

    /// <summary>
    /// Vrai si au moins un pays est connu et que tous les pays connus sont autorisés. Les codes qui ne désignent pas un
    /// pays (« IV » de la culture invariante, codes numériques de régions du monde) sont ignorés ; aucun pays connu : non.
    /// </summary>
    public static bool RegionAllowed(IEnumerable<string> regions)
    {
        var known = (regions ?? Array.Empty<string>())
            .Where(r => !string.IsNullOrWhiteSpace(r) && r.Length == 2 && char.IsLetter(r[0]) && char.IsLetter(r[1]) && !r.Equals("IV", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return known.Count > 0 && known.All(AllowedRegions.Contains);
    }

    /// <summary>Les retours peuvent-ils être proposés sur ce PC (pays réglé dans Windows) ?</summary>
    public static bool Available => RegionAllowed(CurrentRegions());

    /// <summary>
    /// Accord donné alors que le pays est exclu (pays changé dans Windows, ou version antérieure) : retiré, file vidée, et
    /// effacement demandé au service pour ce qui avait déjà été envoyé. Vrai si l'accord a été retiré.
    /// </summary>
    public static bool EnforceRegion()
    {
        if (Settings.Current?.FeedbackConsent != true || Available) return false;
        SetConsent(false);
        Log.Info("Retours : non proposés dans le pays réglé dans Windows ; accord retiré et effacement demandé");
        return true;
    }
    public static bool CanSend => !string.IsNullOrEmpty(Endpoint) && Endpoint.StartsWith("https://", StringComparison.Ordinal);

    /// <summary>
    /// Donne ou retire l'accord. Le retirer efface la file et les identifiants, et met de côté les identifiants des trois
    /// derniers mois pour demander au service d'effacer ce qui avait déjà été envoyé (<see cref="EraseAsync"/>).
    /// </summary>
    public static void SetConsent(bool on)
    {
        var c = Settings.Current;
        c.FeedbackConsent = on;
        if (!on)
        {
            var ids = new List<string>();
            if (!string.IsNullOrEmpty(c.FeedbackInstallId)) ids.Add(c.FeedbackInstallId);
            ids.AddRange(c.FeedbackPastIds ?? new());
            if (ids.Count > 0) c.FeedbackEraseIds = (c.FeedbackEraseIds ?? new()).Concat(ids).Distinct().TakeLast(12).ToList();
            c.FeedbackInstallId = null; c.FeedbackIdMonth = null; c.FeedbackPastIds = new(); c.FeedbackReported?.Clear(); c.OpinionSentMonth = null; Clear();
        }
        Settings.Save();
        // L'effacement lui-même est demandé par l'appelant (EraseAsync), et refait à chaque démarrage jusqu'à confirmation
    }

    // ------------------------------------------------------------------ nettoyage
    /// <summary>
    /// Retire d'un texte ce qui identifie la personne ou la machine : chemins de fichiers, nom d'utilisateur, nom du PC,
    /// adresses e-mail ; le texte est ensuite limité en longueur.
    /// </summary>
    public static string Clean(string text) => Clean(text, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName);

    public static string Clean(string text, string profile, string user, string machine)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var t = Regex.Replace(text, @"[\w.+-]+@[\w-]+(\.[\w-]+)+", "%EMAIL%");
        t = MaskIdentifiers(t);
        // Chemins : jamais de nom de fichier ni de dossier personnel. Seuls les dossiers de Windows et des programmes sont gardés
        // (ils ne disent rien de la personne et aident à comprendre l'erreur) ; tout le reste est réduit à son point de départ.
        t = Regex.Replace(t, @"(?i)(?:[a-z]:\\|\\\\)[^""'«»\r\n]*", m =>
        {
            var path = m.Value;
            if (!string.IsNullOrEmpty(profile) && path.StartsWith(profile, StringComparison.OrdinalIgnoreCase)) return @"%PROFIL%\…";
            if (path.StartsWith(@"\\")) return @"\\…";
            var rest = path[3..];
            if (Regex.IsMatch(rest, @"(?i)^(Users|Utilisateurs|Documents and Settings)\\")) return path[..3] + @"Users\%UTILISATEUR%\…";
            if (Regex.IsMatch(rest, @"(?i)^(Windows|Program Files|Program Files \(x86\)|ProgramData)(\\|$)")) return path;
            return path[..3] + "…";
        });
        // Nom de fichier cité sans son chemin (« 'Facture EDF.pdf' ») : retiré aussi
        t = Regex.Replace(t, @"[""'«“‘]\s*[^""'«»“”‘’\r\n\\/]{1,200}\.[A-Za-z0-9]{1,6}\s*[""'»”’]", "%FICHIER%");
        if (!string.IsNullOrEmpty(user) && user.Length >= 3) t = Regex.Replace(t, @"(?<![\p{L}\p{N}])" + Regex.Escape(user) + @"(?![\p{L}\p{N}])", "%UTILISATEUR%", RegexOptions.IgnoreCase);
        if (!string.IsNullOrEmpty(machine) && machine.Length >= 3) t = Regex.Replace(t, Regex.Escape(machine), "%PC%", RegexOptions.IgnoreCase);
        // Prénom + nom de famille cité dans le texte (listes de l'Insee) : remplacé, le reste du message est gardé
        t = PersonNames.MaskFullNames(t);
        return t.Length > MaxText ? t[..MaxText] + "…" : t;
    }

    /// <summary>
    /// Identifiants techniques qui désignent ce PC, ce compte ou ce réseau : adresse d'une page (seul le site est
    /// gardé), chemins écrits avec des barres obliques, identifiant de compte Windows (SID), identifiants uniques
    /// (GUID : disque, appareil…), adresses MAC et IP. Ils permettraient de relier entre eux des retours de mois
    /// différents, alors que l'identifiant d'installation change chaque mois.
    /// </summary>
    public static string MaskIdentifiers(string text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        // Adresse d'une page : le site seulement (le chemin et les paramètres peuvent contenir un nom ou un jeton)
        var t = Regex.Replace(text, @"(?i)\b(https?|ftp)://([^/\s""'«»?#]+)[^\s""'«»]*", m =>
            m.Length > m.Groups[1].Length + 3 + m.Groups[2].Length ? $"{m.Groups[1].Value}://{m.Groups[2].Value}/…" : m.Value);
        // « C:/Users/… » et « file:///C:/… » : remis sous la forme habituelle, nettoyée ensuite comme les autres chemins
        t = Regex.Replace(t, @"(?i)(?<![\w/])(?:file:/{2,3})?([a-z]):/([^\s""'«»]*)", m => m.Groups[1].Value + @":\" + m.Groups[2].Value.Replace('/', '\\'));
        t = Regex.Replace(t, @"(?i)\bS-1-\d{1,3}(-\d+){1,14}\b", "%SID%");
        t = Regex.Replace(t, @"\{?\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b\}?", "%GUID%");
        t = Regex.Replace(t, @"(?i)\b[0-9a-f]{2}([-:])[0-9a-f]{2}(\1[0-9a-f]{2}){4}\b", "%MAC%");
        // IPv6 : forme abrégée (« :: ») ou au moins cinq groupes (une heure « 12:30:45 » n'en a que trois)
        t = Regex.Replace(t, @"(?i)(?<![\w:%])(?:[0-9a-f]{0,4}:){2,7}[0-9a-f]{0,4}(?![\w:])", m =>
            m.Value.Contains("::") && m.Length >= 3 || m.Value.Split(':').Length >= 5 ? "%IP%" : m.Value);
        // IPv4 (sauf l'adresse locale 127.0.0.1, qui ne désigne personne)
        t = Regex.Replace(t, @"(?<![\d.])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?![\d.])", m =>
            m.Groups.Values.Skip(1).All(g => int.Parse(g.Value) <= 255) && m.Groups[1].Value != "127" ? "%IP%" : m.Value);
        return MaskPersonalNumbers(t);
    }

    /// <summary>
    /// Numéros et coordonnées qui désignent une personne, en France, en Europe et ailleurs : IBAN, numéro de carte
    /// bancaire (contrôle de Luhn), numéro de sécurité sociale français, téléphone (international « +… » ou national),
    /// adresse postale (formes française, anglaise, allemande, italienne, espagnole, portugaise), et tout autre nombre de 11 chiffres ou plus
    /// (SIRET, numéro de client, de contrat…). Les codes d'erreur (0x…, nombres négatifs) sont gardés.
    /// </summary>
    public static string MaskPersonalNumbers(string text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var t = Regex.Replace(text, @"\b[A-Z]{2}\d{2}(?: ?[A-Z0-9]{4}){3,7}(?: ?[A-Z0-9]{1,3})?\b", "%IBAN%");
        t = Regex.Replace(t, @"(?<![\w.-])\d(?:[ -]?\d){12,18}(?![\w.])", m => Luhn(m.Value) ? "%CARTE%" : m.Value);
        t = Regex.Replace(t, @"(?<![\w.-])[12] ?\d{2} ?(?:0[1-9]|1[0-2]|[2-9]\d) ?(?:\d{2}|2A|2B) ?\d{3} ?\d{3}(?: ?\d{2})?(?![\w.])", "%NIR%");
        // Téléphones : « +33 6 12 34 56 78 », « +1 (555) 123-4567 » (8 à 15 chiffres), « 06 12 34 56 78 », « 0612345678 »
        t = Regex.Replace(t, @"(?<![\w+])\+\d{1,3}(?:[ .-]?\(?\d{1,4}\)?){2,6}(?![\w])", m =>
        {
            int digits = m.Value.Count(char.IsDigit);
            return digits is >= 8 and <= 15 ? "%TELEPHONE%" : m.Value;
        });
        t = Regex.Replace(t, @"(?<![\w.+-])0[1-9](?:[ .-]?\d{2}){4}(?![\w.])", "%TELEPHONE%");
        // Adresse postale à la française : « 12 rue de la Paix », « 3 bis avenue… », suite de la ligne
        t = Regex.Replace(t, @"(?i)(?<![\p{L}\p{N}_])\d{1,4}(?: ?(?:bis|ter|[a-d]))?,? +(?:rue|avenue|av\.|boulevard|bd|chemin|all[ée]e|impasse|place|quai|route|cours|square|lotissement|r[ée]sidence|lieu-dit)(?![\p{L}\p{N}_])[^\r\n,;]{0,60}", "%ADRESSE%");
        // À l'anglaise (« 10 Downing Street »), à l'allemande (« Hauptstraße 3 »), à l'italienne, l'espagnole ou la portugaise (« Via Roma 10 »)
        t = Regex.Replace(t, @"(?<![\p{L}\p{N}_])\d{1,5}[A-Za-z]? +(?:\p{Lu}[\p{L}'-]+ +){1,3}(?:Street|St\.|Road|Rd\.?|Avenue|Ave\.?|Lane|Ln\.?|Drive|Dr\.|Way|Boulevard|Blvd\.?|Court|Ct\.|Place|Square|Terrace|Close|Crescent)(?![\p{L}\p{N}_])", "%ADRESSE%");
        t = Regex.Replace(t, @"(?<![\p{L}\p{N}_])\p{Lu}[\p{L}-]*(?:straße|strasse|str\.|weg|platz|gasse|allee|ring|damm) +\d{1,4}[a-z]?(?![\p{L}\p{N}_])", "%ADRESSE%");
        t = Regex.Replace(t, @"(?<![\p{L}\p{N}_])(?:Via|Viale|Piazza|Corso|Calle|Avenida|Plaza|Carrer|Rua) +[\p{L}' .-]{2,40}?,? +\d{1,4}(?![\p{L}\p{N}_])", "%ADRESSE%");
        // Tout autre long nombre (11 chiffres et plus, espaces permis)
        t = Regex.Replace(t, @"(?<![\w.-])\d(?: ?\d){10,}(?![\w.])", "%NUMERO%");
        return t;
    }

    /// <summary>Contrôle de Luhn (numéros de carte bancaire).</summary>
    internal static bool Luhn(string number)
    {
        var digits = number.Where(char.IsDigit).Select(c => c - '0').ToArray();
        if (digits.Length is < 13 or > 19) return false;
        int sum = 0;
        for (int i = 0; i < digits.Length; i++)
        {
            int d = digits[digits.Length - 1 - i];
            if (i % 2 == 1) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
        }
        return sum % 10 == 0;
    }

    /// <summary>
    /// Pile d'appels réduite aux méthodes de Centre PC (sans chemins de fichiers ni numéros de ligne). Erreur née entièrement
    /// dans .NET ou WPF (aucune méthode de Centre PC) : les 4 premières méthodes de .NET à la place, sinon l'erreur ne
    /// peut pas être localisée. Seuls des noms de méthodes publiques de .NET partent, jamais un chemin ni une donnée.
    /// </summary>
    public static string ShortStack(Exception ex)
    {
        ex = Unwrap(ex);
        if (ex?.StackTrace == null) return "";
        var lines = ex.StackTrace.Split('\n');
        var frames = lines.Select(l => Regex.Match(l, @"(CentrePC\.[\w.<>`]+)\(").Groups[1].Value).Where(f => f.Length > 0).Take(6).ToList();
        if (frames.Count == 0)
            frames = lines.Select(l => Regex.Match(l, @"^\s*\S+\s+((?:System|MS|Microsoft)\.[\w.`]+)\(").Groups[1].Value).Where(f => f.Length > 0).Take(4)
                          .Select(f => "[.NET] " + f).ToList();
        return string.Join(" < ", frames);
    }

    // ------------------------------------------------------------------ enregistrement
    /// <summary>
    /// Erreur réelle derrière une AggregateException (tâche en arrière-plan) : sans cela, le retour ne contient ni le vrai
    /// type, ni la pile, et l'erreur est impossible à localiser.
    /// </summary>
    public static Exception Unwrap(Exception ex)
    {
        while (ex is AggregateException ag && ag.InnerExceptions.Count == 1) ex = ag.InnerExceptions[0];
        return ex;
    }

    public static void RecordError(string context, Exception ex)
    {
        ex = Unwrap(ex);
        if (!Enabled || ex == null || ex is OperationCanceledException) return;
        Record("erreur", new()
        {
            ["etape"] = Clean(context),
            ["type"] = ex.GetType().Name,
            ["message"] = Clean(ex.Message),
            ["pile"] = ShortStack(ex)
        });
    }

    /// <summary>
    /// Applications installées restées sans catégorie : leur nom et leur éditeur aident à les reconnaître chez tout le monde.
    /// Seuls les vrais logiciels installés sont concernés (dossiers de programmes ou Microsoft Store) : jamais un script,
    /// un document, un raccourci vers un site ou un programme rangé dans un dossier personnel. Chaque application n'est
    /// signalée qu'une fois.
    /// </summary>
    public static void RecordUnknownApps(IEnumerable<(string name, string publisher, string target, bool packaged)> apps)
    {
        if (!Enabled) return;
        try
        {
            var reported = Settings.Current.FeedbackReported ??= new();
            bool changed = false;
            foreach (var (name, publisher, target, packaged) in apps)
            {
                if (!IsReportableApp(name, publisher, target, packaged)) continue;
                var clean = Clean(name);
                var print = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("non-reconnue|" + clean.ToLowerInvariant())))[..16];
                if (reported.Contains(print)) continue;
                reported.Add(print);
                changed = true;
                Record("non-reconnue", new() { ["application"] = clean, ["editeur"] = SafePublisher(publisher) });
            }
            if (reported.Count > 3000) reported.RemoveRange(0, reported.Count - 3000);
            if (changed) Settings.Save();
        }
        catch { }
    }

    /// <summary>Programme (.exe) installé dans un dossier de programmes de Windows, et non dans un dossier personnel.</summary>
    public static bool IsInstalledProgram(string target)
    {
        if (string.IsNullOrEmpty(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                                     Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) })
            if (!string.IsNullOrEmpty(root) && target.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static void Record(string type, Dictionary<string, string> data)
    {
        if (!Enabled) return;
        try
        {
            lock (Gate)
            {
                var day = DateTime.Now.ToString("yyyy-MM-dd");
                var print = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(type + "|" + string.Join("|", data.OrderBy(d => d.Key).Select(d => d.Key + "=" + d.Value)))))[..16];
                var queue = LoadLocked();
                if (queue.Any(e => e.Empreinte == print && e.Jour == day)) return;   // déjà noté aujourd'hui
                queue.Add(new FeedbackEvent
                {
                    Type = type, Jour = day, Empreinte = print, Donnees = data,
                    Version = AppUpdater.Current?.ToString(3) ?? "",
                    Windows = Environment.OSVersion.Version.ToString()
                });
                if (queue.Count > MaxEvents) queue.RemoveRange(0, queue.Count - MaxEvents);
                File.WriteAllText(QueuePath, JsonSerializer.Serialize(queue, Json));
            }
        }
        catch { /* les retours ne doivent jamais gêner l'application */ }
    }

    private static List<FeedbackEvent> LoadLocked()
    {
        try { if (File.Exists(QueuePath)) return Fresh(JsonSerializer.Deserialize<List<FeedbackEvent>>(File.ReadAllText(QueuePath)), DateTime.Now); } catch { }
        return new();
    }

    /// <summary>Retours de moins de <see cref="KeepDays"/> jours (un retour jamais envoyé n'est pas gardé indéfiniment).</summary>
    public static List<FeedbackEvent> Fresh(IEnumerable<FeedbackEvent> events, DateTime now)
    {
        var limit = now.Date.AddDays(-KeepDays).ToString("yyyy-MM-dd");
        return (events ?? Enumerable.Empty<FeedbackEvent>()).Where(e => e != null && string.CompareOrdinal(e.Jour ?? "", limit) >= 0).ToList();
    }

    public static List<FeedbackEvent> Queue() { lock (Gate) return LoadLocked(); }

    public static void Clear()
    {
        lock (Gate) { try { File.Delete(QueuePath); } catch { } }
    }

    /// <summary>Identifiant d'installation aléatoire, renouvelé chaque mois (dédoublonnage et demande d'effacement, rien d'autre).</summary>
    public static string InstallId(DateTime now)
    {
        var month = now.ToString("yyyy-MM");
        if (Settings.Current.FeedbackInstallId == null || Settings.Current.FeedbackIdMonth != month)
        {
            // L'ancien identifiant reste connu de ce PC seulement, le temps de la conservation (90 jours) : il permet
            // d'effacer aussi ses retours si l'accord est retiré
            if (Settings.Current.FeedbackInstallId != null)
                Settings.Current.FeedbackPastIds = (Settings.Current.FeedbackPastIds ?? new()).Append(Settings.Current.FeedbackInstallId).TakeLast(3).ToList();
            Settings.Current.FeedbackInstallId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            Settings.Current.FeedbackIdMonth = month;
            Settings.Save();
        }
        return Settings.Current.FeedbackInstallId;
    }

    // ------------------------------------------------------------------ effacement
    /// <summary>Adresse du service d'effacement (même service que l'envoi).</summary>
    public static string EraseEndpoint => CanSend ? Endpoint[..Endpoint.LastIndexOf('/')] + "/effacement" : null;

    /// <summary>
    /// Demande au service d'effacer les retours déjà envoyés sous les identifiants en attente (accord retiré). Sans
    /// connexion, la demande est refaite au prochain démarrage ; les identifiants sont oubliés une fois l'effacement confirmé.
    /// </summary>
    public static async Task<bool> EraseAsync()
    {
        var ids = Settings.Current?.FeedbackEraseIds?.ToList();
        if (ids == null || ids.Count == 0 || EraseEndpoint == null) return false;
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var body = JsonSerializer.Serialize(new { installations = ids });
            using var rs = await http.PostAsync(EraseEndpoint, new System.Net.Http.StringContent(body, Encoding.UTF8, "application/json"));
            if (!rs.IsSuccessStatusCode) { Log.Info($"Retours : effacement non confirmé (réponse {(int)rs.StatusCode}), nouvel essai plus tard"); return false; }
            Settings.Current.FeedbackEraseIds = Settings.Current.FeedbackEraseIds.Except(ids).ToList();
            Settings.Save();
            LastResult = Loc.T("Feedback.FeedbackAlreadySentPc");
            Log.Info("Retours : effacement confirmé par le service");
            return true;
        }
        catch (Exception ex)
        {
            Log.Info("Retours : effacement impossible pour l'instant : " + ex.GetType().Name);
            return false;
        }
    }

    // ------------------------------------------------------------------ votre avis
    /// <summary>Fonction préférée (identifiant fixe, jamais de texte tapé) ; rien si l'identifiant n'est pas connu.</summary>
    public static void RecordFavorite(string id)
    {
        if (Evolutions.IsFavorite(id)) Record("avis", new() { ["prefere"] = id });
    }

    /// <summary>Intérêt pour une amélioration prévue (« oui » ou retiré : « non »), par son identifiant seulement.</summary>
    public static void RecordInterest(string id, bool interested)
    {
        if (id != null && Evolutions.IdRx.IsMatch(id)) Record("vote", new() { ["evolution"] = id, ["interet"] = interested ? "oui" : "non" });
    }

    /// <summary>
    /// Une fois par mois, l'avis en cours est renvoyé sous le nouvel identifiant du mois : sans cela, un avis donné une
    /// seule fois disparaîtrait des comptes au bout de 30 jours. Seules les améliorations encore dans la liste comptent.
    /// </summary>
    public static void RefreshOpinions(DateTime now)
    {
        if (!Enabled) return;
        try
        {
            var c = Settings.Current;
            var month = now.ToString("yyyy-MM");
            if (c.OpinionSentMonth == month) return;
            if (c.OpinionFavorite == null && (c.OpinionInterests?.Count ?? 0) == 0) return;
            RecordFavorite(c.OpinionFavorite);
            var listed = Evolutions.Current.Select(e => e.Id).ToHashSet();
            foreach (var id in c.OpinionInterests ?? new()) if (listed.Contains(id)) RecordInterest(id, true);
            c.OpinionSentMonth = month;
            Settings.Save();
        }
        catch { }
    }

    // ------------------------------------------------------------------ envoi
    /// <summary>Résultat du dernier essai d'envoi (affiché dans Réglages), null s'il n'y en a pas eu.</summary>
    public static string LastResult { get; private set; }

    /// <summary>
    /// Envoi groupé, seulement avec l'accord et si un point d'entrée est configuré ; une fois par jour au plus, sauf
    /// <paramref name="now"/> forcé par l'utilisateur (« Envoyer maintenant »). En cas d'échec la file est gardée pour la
    /// fois suivante. Renvoie le nombre d'éléments envoyés.
    /// </summary>
    public static async Task<int> SendAsync(DateTime now, bool force = false)
    {
        if (!Enabled || !CanSend || RemoteCatalog.IsDisabled("retours")) return 0;
        RefreshOpinions(now);
        if (!force && Settings.Current.FeedbackLastSent is DateTime last && (now - last).TotalHours < 24) return 0;
        List<FeedbackEvent> queue;
        lock (Gate) queue = LoadLocked();
        if (queue.Count == 0) return 0;
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var body = JsonSerializer.Serialize(new { installation = InstallId(now), evenements = queue });
            using var rs = await http.PostAsync(Endpoint, new System.Net.Http.StringContent(body, Encoding.UTF8, "application/json"));
            if (!rs.IsSuccessStatusCode)
            {
                // Journal seulement (Log.Error créerait lui-même un retour d'erreur)
                LastResult = Loc.F("Feedback.SendingFailedResponseWill", (int)rs.StatusCode);
                Log.Info("Retours : " + LastResult);
                return 0;
            }
            lock (Gate)
            {
                // Ne retirer que ce qui vient d'être envoyé (d'autres retours ont pu s'ajouter entre-temps)
                var sent = queue.Select(e => e.Empreinte + e.Jour).ToHashSet();
                var rest = LoadLocked().Where(e => !sent.Contains(e.Empreinte + e.Jour)).ToList();
                if (rest.Count == 0) File.Delete(QueuePath); else File.WriteAllText(QueuePath, JsonSerializer.Serialize(rest, Json));
            }
            Settings.Current.FeedbackLastSent = now;
            Settings.Save();
            LastResult = Loc.F("Feedback.FeedbackItemSent", queue.Count, now);
            Log.Info("Retours : " + LastResult);
            return queue.Count;
        }
        catch (Exception ex)
        {
            LastResult = Loc.T("Feedback.TSendNowConnection");
            Log.Info("Retours : envoi impossible : " + ex.GetType().Name + " " + ex.Message);
            return 0;
        }
    }
}
