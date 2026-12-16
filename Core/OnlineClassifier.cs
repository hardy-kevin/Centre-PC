using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CentrePC.Core;

/// <summary>Résultat mémorisé d'une recherche en ligne (refaite après un délai : voir <see cref="OnlineClassifier.RetryNotFound"/>).</summary>
public class OnlineResult
{
    public string Category { get; set; }   // null = rien trouvé
    public string Source { get; set; }     // winget, wikidata
    public string Evidence { get; set; }   // ce qui a permis de décider (étiquettes, description)
    public DateTime Date { get; set; }
}

/// <summary>
/// Affine le tri des applis restées dans « Autres » grâce à Internet, sans clé ni compte, du plus fiable au moins fiable :
/// 1) winget (outil d'installation de Windows) : étiquettes et description du logiciel installé
/// 2) Flathub (catalogue d'applis multiplateformes) : catégories normalisées (« InstantMessaging », « IDE », « Game »…)
/// 3) Steam : jeux, et logiciels classés par genre (« Utilities », « Video Production »…)
/// 4) Wikidata (base de Wikipédia) : nature de l'objet (« jeu vidéo », « navigateur web »…), genre et description
/// Seul le nom de l'appli est envoyé. Le nom trouvé doit être identique pour éviter les homonymes.
/// Les résultats sont gardés en cache sur le PC.
/// </summary>
public static class OnlineClassifier
{
    private static readonly string CachePath = Path.Combine(Settings.DataDir, "classement-en-ligne.json");
    private static Dictionary<string, OnlineResult> _cache;
    private static readonly HttpClient Http = CreateHttp();

    /// <summary>Identification demandée par les services publics (Wikimedia notamment) : nom, version et adresse de contact.</summary>
    private const string UserAgent = "CentrePC/1.0 (+https://github.com/hardy-kevin/Centre-PC; outil de rangement d'applications Windows)";

    private static HttpClient CreateHttp()
    {
        // Réponses plafonnées : un site qui renverrait une page géante ne doit ni saturer la mémoire ni bloquer l'analyse
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 8 * 1024 * 1024 };
        h.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return h;
    }

    // Vocabulaire des descriptions (anglais + français) → thème
    private static readonly (string category, string[] words)[] Lexicon =
    {
        ("Jeux", new[] { "video game", "jeu vidéo", "jeux vidéo", "jeu de rôle", "game", "games", "rpg", "mmorpg", "mmo", "fps",
            "first-person shooter", "shooter", "roguelike", "roguelite", "battle royale", "survival game", "racing game", "jeu de course",
            "strategy game", "jeu de stratégie", "puzzle game", "platformer", "simulation game", "racing simulator", "sim racing",
            "multiplayer", "multijoueur", "indie game", "early access", "free-to-play", "dedicated server" }),
        ("Lanceurs de jeux", new[] { "game launcher", "lanceur de jeux", "launcher", "game store", "magasin de jeux", "game library",
            "digital distribution", "distribution numérique", "emulator", "émulateur", "cloud gaming" }),
        ("Internet", new[] { "web browser", "navigateur web", "navigateur", "browser", "torrent", "bittorrent", "ftp", "download manager",
            "gestionnaire de téléchargement", "rss", "news reader" }),
        ("Communication", new[] { "instant messaging", "messagerie instantanée", "messagerie", "messaging", "chat", "email client",
            "client de messagerie", "e-mail", "email", "voip", "video call", "visioconférence", "videoconferencing", "video conferencing",
            "social network", "réseau social", "collaboration", "team chat" }),
        ("IA et assistants", new[] { "artificial intelligence", "intelligence artificielle", "ai assistant", "assistant ia", "chatbot",
            "large language model", "llm", "generative ai", "ia générative", "image generation", "machine learning" }),
        ("Musique et audio", new[] { "music", "musique", "audio", "music player", "lecteur de musique", "digital audio workstation",
            "station audio numérique", "podcast", "sound", "son", "equalizer", "égaliseur", "dj", "music notation", "partition" }),
        ("Vidéo et streaming", new[] { "media player", "lecteur multimédia", "video player", "lecteur vidéo", "video editor", "éditeur vidéo",
            "montage vidéo", "video", "vidéo", "streaming", "live streaming", "screen recorder", "enregistrement d'écran", "codec",
            "webcam", "subtitles", "sous-titres", "transcoder" }),
        ("Photo et graphisme", new[] { "photo", "image editor", "éditeur d'images", "retouche photo", "graphics editor", "raster graphics",
            "vector graphics", "graphisme", "image viewer", "visionneuse", "screenshot", "capture d'écran", "3d modeling", "modélisation 3d",
            "3d computer graphics", "drawing", "dessin", "painting", "illustration", "design", "ui design", "desktop publishing", "pao" }),
        ("Bureautique", new[] { "office suite", "suite bureautique", "bureautique", "word processor", "traitement de texte", "spreadsheet",
            "tableur", "presentation", "présentation", "pdf", "note-taking", "prise de notes", "calendar", "calendrier", "productivity",
            "productivité", "e-book", "livre électronique", "ebook reader", "to-do", "task management", "gestion de tâches", "project management",
            "gestion de projet", "dictionary", "dictionnaire", "translation", "traduction", "reference management", "text editor" }),
        ("Gestion et finance", new[] { "accounting", "comptabilité", "finance", "financial", "invoicing", "facturation", "bookkeeping",
            "crm", "customer relationship management", "erp", "enterprise resource planning", "payroll", "paie", "banking", "trading",
            "personal finance", "budget", "cryptocurrency wallet", "electronic signature" }),
        ("Ingénierie et CAO", new[] { "computer-aided design", "conception assistée par ordinateur", "cad", "cao", "engineering", "ingénierie",
            "finite element", "éléments finis", "electronic design automation", "pcb", "circuit", "electronics", "électronique", "3d printing",
            "impression 3d", "slicer", "architecture software", "bim", "gis", "système d'information géographique", "plc" }),
        ("Science et données", new[] { "statistics", "statistique", "statistical", "data analysis", "analyse de données", "data science",
            "data visualization", "visualisation de données", "business intelligence", "scientific", "scientifique", "mathematics",
            "mathématiques", "numerical computing", "calcul numérique", "computer algebra", "typesetting", "latex", "notebook", "astronomy",
            "chemistry", "chimie", "bioinformatics" }),
        ("Éducation", new[] { "education", "éducation", "educational", "éducatif", "learning", "apprentissage", "language learning",
            "flashcard", "school", "école", "e-learning", "typing tutor", "quiz", "learning management system" }),
        ("Développement", new[] { "integrated development environment", "environnement de développement", "ide", "code editor",
            "éditeur de code", "source code editor", "programming", "programmation", "programming language", "langage de programmation",
            "developer", "développeur", "software development", "développement logiciel", "sdk", "compiler", "compilateur", "database",
            "base de données", "sql", "dbms", "sgbd", "version control", "gestion de versions", "git", "debugger", "débogueur",
            "api client", "game engine", "moteur de jeu", "web server", "serveur web", "runtime", "containerization" }),
        ("Administration système et réseau", new[] { "remote desktop", "bureau à distance", "remote access", "accès à distance", "ssh",
            "telnet", "terminal emulator", "émulateur de terminal", "command-line", "ligne de commande", "shell", "network", "réseau",
            "network monitoring", "packet analyzer", "port scanner", "virtualization", "virtualisation", "virtual machine", "machine virtuelle",
            "hypervisor", "hyperviseur", "system administration", "administration système", "sysadmin", "server", "serveur",
            "infrastructure", "devops", "configuration management", "monitoring", "supervision", "active directory" }),
        ("Sécurité", new[] { "antivirus", "anti-malware", "malware", "security", "sécurité", "password manager", "gestionnaire de mots de passe",
            "vpn", "virtual private network", "encryption", "chiffrement", "firewall", "pare-feu", "two-factor", "authenticator",
            "parental control", "contrôle parental", "privacy", "confidentialité" }),
        ("Cloud et sauvegarde", new[] { "cloud storage", "stockage en ligne", "stockage cloud", "file hosting", "hébergement de fichiers",
            "file synchronization", "synchronisation de fichiers", "backup", "sauvegarde", "disk imaging", "image disque", "nas", "sync" }),
        ("Matériel et pilotes", new[] { "device driver", "pilote", "driver", "firmware", "micrologiciel", "hardware", "matériel", "rgb",
            "lighting", "éclairage", "peripheral", "périphérique", "mouse", "souris", "keyboard", "clavier", "headset", "casque", "gamepad",
            "manette", "racing wheel", "volant", "printer", "imprimante", "scanner", "hardware monitoring", "sensor", "capteur", "overclocking",
            "fan control", "ventilateur", "motherboard", "carte mère", "graphics card", "carte graphique", "chipset", "bios", "virtual reality",
            "réalité virtuelle", "vr headset" }),
        ("Utilitaires", new[] { "utility", "utilitaire", "system utility", "utilitaire système", "cleaner", "nettoyage", "file archiver",
            "archiveur", "compression", "file manager", "gestionnaire de fichiers", "uninstaller", "désinstallateur", "disk", "disque",
            "partition", "optimization", "optimisation", "clipboard", "presse-papiers", "package manager", "gestionnaire de paquets",
            "launcher application", "file search", "recherche de fichiers", "customization", "personnalisation", "wallpaper", "fond d'écran",
            "bootable usb", "data recovery", "récupération de données", "duplicate finder", "automation", "automatisation", "macro" }),
        // Catégories du catalogue (créées automatiquement si une application en relève)
        ("Outils pour les jeux", new[] { "mod manager", "gestionnaire de mods", "modding", "addon manager", "game overlay", "game companion",
            "compagnon de jeu", "game helper", "aide de jeu", "game guide", "guide de jeu", "quest helper", "aide aux quêtes", "game tracker",
            "game statistics", "statistiques de jeu", "game trainer", "game booster", "fps counter", "game clips", "game modification" }),
        ("Santé et sport", new[] { "fitness", "workout", "entraînement sportif", "running", "course à pied", "cycling", "cyclisme",
            "health tracking", "suivi de santé", "nutrition", "meditation", "méditation", "sleep tracking", "heart rate", "fréquence cardiaque" }),
        ("Voyages et transports", new[] { "travel", "voyage", "tourism", "tourisme", "gps navigation", "navigation gps", "flight tracking",
            "public transport", "transports en commun", "hotel booking", "route planner" }),
        ("Lecture et bandes dessinées", new[] { "comic book reader", "lecteur de bandes dessinées", "comics", "bande dessinée", "manga reader",
            "audiobook", "livre audio", "epub", "e-reader", "liseuse" }),
        ("Maison connectée", new[] { "home automation", "domotique", "smart home", "maison connectée", "smart lighting", "éclairage connecté",
            "iot", "internet of things", "internet des objets", "thermostat", "zigbee", "z-wave" }),
    };

    private static readonly List<(string category, Regex rx)> LexiconRx = Lexicon
        .Select(l => (l.category, new Regex(@"(?<![\p{L}\d])(" + string.Join("|", l.words.OrderByDescending(w => w.Length).Select(Regex.Escape)) + @")(?![\p{L}\d])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
        .ToList();

    // ------------------------------------------------------------------ cache
    public static void Load()
    {
        try
        {
            _cache = File.Exists(CachePath)
                ? JsonSerializer.Deserialize<Dictionary<string, OnlineResult>>(File.ReadAllText(CachePath))
                : new();
        }
        catch { _cache = new(); }
        _cache = new Dictionary<string, OnlineResult>(_cache ?? new(), StringComparer.OrdinalIgnoreCase);
    }

    private static void Save()
    {
        try { File.WriteAllText(CachePath, JsonSerializer.Serialize(_cache, new JsonSerializerOptions { WriteIndented = true })); } catch { }
    }

    /// <summary>Thème trouvé en ligne pour cette appli (ou null).</summary>
    public static string Lookup(string name)
    {
        if (_cache == null) Load();
        return _cache.TryGetValue(Key(name), out var r) && r.Category != null && Settings.IsAvailable(r.Category) ? r.Category : null;
    }

    /// <summary>Application non trouvée en ligne : nouvel essai après ce délai (les catalogues s'enrichissent).</summary>
    public static readonly TimeSpan RetryNotFound = TimeSpan.FromDays(30);
    /// <summary>Application trouvée : vérifiée de nouveau après ce délai (sa fiche a pu changer).</summary>
    public static readonly TimeSpan RecheckFound = TimeSpan.FromDays(180);
    /// <summary>Applications revues au plus par passage (nouvel essai ou vérification) : jamais une avalanche de requêtes.</summary>
    public const int MaxDuePerRun = 25;

    private static bool Expired(OnlineResult r) => DateTime.Now - r.Date > (r.Category == null ? RetryNotFound : RecheckFound);

    /// <summary>Déjà cherchée, et le résultat n'a pas encore à être revu.</summary>
    public static bool AlreadySearched(string name)
    {
        if (_cache == null) Load();
        return _cache.TryGetValue(Key(name), out var r) && !Expired(r);
    }

    /// <summary>Jamais cherchée en ligne.</summary>
    public static bool NeverSearched(string name)
    {
        if (_cache == null) Load();
        return !_cache.ContainsKey(Key(name));
    }

    /// <summary>Résultat à revoir : non trouvée depuis plus de 30 jours, ou trouvée depuis plus de 6 mois. Date du résultat en sortie.</summary>
    public static bool IsDue(string name, out DateTime searched)
    {
        if (_cache == null) Load();
        searched = DateTime.MinValue;
        if (!_cache.TryGetValue(Key(name), out var r)) return false;
        searched = r.Date;
        return Expired(r);
    }

    public static void Forget()
    {
        _cache = new(StringComparer.OrdinalIgnoreCase);
        Save();
    }

    /// <summary>Oublie les recherches sans résultat et celles des applis données (pour les relancer), garde les autres.</summary>
    public static void Forget(IEnumerable<string> names)
    {
        if (_cache == null) Load();
        foreach (var k in _cache.Where(kv => kv.Value.Category == null).Select(kv => kv.Key).ToList()) _cache.Remove(k);
        foreach (var n in names) _cache.Remove(Key(n));
        Save();
    }

    /// <summary>Source du thème trouvé en ligne (« Steam », « Flathub »…), ou null.</summary>
    /// <summary>Oublie les résultats venant d'une source (ex. « Wikidata ») : ils seront recherchés à nouveau.</summary>
    public static void ForgetSource(string sourcePrefix)
    {
        if (_cache == null) Load();
        foreach (var k in _cache.Where(kv => kv.Value.Source?.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase) == true)
                                .Select(kv => kv.Key).ToList())
            _cache.Remove(k);
        Save();
    }

    public static string SourceOf(string name)
    {
        if (_cache == null) Load();
        if (!_cache.TryGetValue(Key(name), out var r) || r.Category == null) return null;
        var src = (r.Source ?? "").Split(' ')[0];
        return string.IsNullOrEmpty(r.Evidence) ? src : $"{src} : {r.Evidence}";
    }

    private static string Key(string name) => Settings.Normalize(name).ToLowerInvariant();
    private static string Simple(string s) => Regex.Replace(Settings.Normalize(s).ToLowerInvariant(), @"[^\p{L}\d]", "");

    // ------------------------------------------------------------------ confidentialité
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".odt", ".rtf", ".txt", ".md", ".xls", ".xlsx", ".ods", ".csv", ".ppt", ".pptx", ".odp",
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".heic", ".webp", ".mp3", ".mp4", ".mkv", ".avi", ".mov", ".zip", ".7z", ".rar",
    };

    /// <summary>
    /// Nom qu'on peut chercher dans un catalogue public sans rien dire de la personne. Jamais : un prénom suivi d'un nom,
    /// une adresse e-mail ou de page, un nom qui révèle une donnée sensible (santé, religion…), un script personnel,
    /// un raccourci vers un document. Ces éléments restent classés sur le PC seulement.
    /// </summary>
    public static bool IsSearchable(string name, string target)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80) return false;
        if (Regex.IsMatch(name, @"[\w.+-]+@[\w-]+\.|https?://|www\.", RegexOptions.IgnoreCase)) return false;
        if (PersonNames.Available && PersonNames.HasFullName(name)) return false;
        if (Feedback.IsSensitiveName(name)) return false;
        if (Feedback.MaskIdentifiers(name) != name) return false;   // numéro, adresse, identifiant technique
        if (PlaceNames.IsPlace(name)) return false;                  // nom de lieu
        if (AppKinds.IsPersonalScript(target)) return false;
        if (!string.IsNullOrEmpty(target) && DocumentExtensions.Contains(Path.GetExtension(target))) return false;
        return true;
    }

    // ------------------------------------------------------------------ recherche
    /// <summary>Cherche en ligne le type des applis données. Renvoie le nombre d'applis classées.</summary>
    public static async Task<int> ClassifyAsync(IList<AppItem> apps, IProgress<(int done, int total)> progress, CancellationToken ct = default)
    {
        // Windows indique un utilisateur de moins de 13 ans : aucune recherche en ligne pendant la session
        if (!await AgeSignal.OnlineSearchAllowedAsync()) return 0;
        if (_cache == null) Load();
        var todo = apps.Where(a => !AlreadySearched(a.Name) && IsSearchable(a.Name, a.Target)).GroupBy(a => Key(a.Name)).Select(g => g.First()).ToList();
        int done = 0, found = 0;
        progress?.Report((0, todo.Count));

        // Liste des logiciels installés connus de winget (nom → identifiant)
        List<(string name, string id)> wingetList = new();
        try
        {
            wingetList = await Updates.ListWingetAsync()
                         ?? ParseList(await Updates.RunCaptureAsync("winget", "list --accept-source-agreements --disable-interactivity"));
        }
        catch { }

        using var gate = new SemaphoreSlim(3);
        var tasks = todo.Select(async app =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var name = AppKinds.StripShortcutSuffix(app.Name);
                var pkg = AppKinds.AndroidPackage(app.Target);
                var state = new SearchState();
                OnlineResult r;
                if (pkg != null)
                    // Application Android lancée par un émulateur : sa fiche Google Play, et rien d'autre (le nom seul est ambigu)
                    r = await Try(() => FromGooglePlay(pkg), state);
                else
                {
                    // Ce que le programme contient (sites cités, site officiel) : lu sur le PC, sans connexion
                    var embedded = await Task.Run(() => EmbeddedHints(app));
                    var homepage = app.Homepage ?? embedded.homepage;
                    r = await Try(() => FromWinget(name, wingetList), state)
                        ?? await Try(() => FromWebsite(homepage), state)
                        ?? embedded.result
                        ?? await Try(() => FromFlathub(name), state)
                        ?? await Try(() => FromSteam(name, app), state)
                        ?? await Try(() => FromGitHub(name, app, homepage), state)
                        ?? await Try(() => FromWikidata(name), state);
                }
                lock (_cache)
                {
                    if (r == null && state.Incomplete)
                    {
                        // Un service a demandé de patienter : la recherche n'est pas finie. Rien n'est noté (ni « introuvable »,
                        // ni nouvelle date) : l'application sera recherchée en entier au prochain passage.
                        if (_cache.TryGetValue(Key(app.Name), out var kept)) r = kept;
                    }
                    else
                    {
                        // Vérification d'une application déjà trouvée : sans nouvelle réponse, l'ancien résultat est gardé (et redaté)
                        if (r == null && _cache.TryGetValue(Key(app.Name), out var previous) && previous.Category != null) { previous.Date = DateTime.Now; r = previous; }
                        _cache[Key(app.Name)] = r ?? new OnlineResult { Date = DateTime.Now };
                    }
                }
                if (r?.Category != null) Interlocked.Increment(ref found);
            }
            catch { }
            finally
            {
                gate.Release();
                progress?.Report((Interlocked.Increment(ref done), todo.Count));
            }
        });
        await Task.WhenAll(tasks);
        Save();
        return found;
    }

    private static async Task<OnlineResult> FromWinget(string name, List<(string name, string id)> installed)
    {
        var s = Simple(name);
        if (s.Length < 3) return null;
        var match = installed.FirstOrDefault(i => Simple(i.name) == s);
        if (match.id == null)
            match = installed.FirstOrDefault(i => { var x = Simple(i.name); return x.Length >= 4 && (x.StartsWith(s) || s.StartsWith(x)); });
        // Identifiants locaux (ARP\…, MSIX\…) ou tronqués : pas de fiche en ligne
        if (match.id == null || match.id.Contains('\\') || match.id.EndsWith("…")) return null;

        var text = await Updates.RunCaptureAsync("winget", $"show --id \"{match.id}\" --exact --accept-source-agreements --disable-interactivity");
        var cat = Decide(text, out var evidence);
        return cat == null ? null : new OnlineResult { Category = cat, Source = "winget " + match.id, Evidence = evidence, Date = DateTime.Now };
    }

    /// <summary>Recherche d'une application : vrai si une source n'a pas pu répondre parce qu'elle demandait de patienter.</summary>
    private sealed class SearchState { public bool Incomplete; }

    /// <summary>
    /// Une source en panne ou injoignable ne bloque pas les suivantes. Une source qui demande de ralentir n'est pas une panne :
    /// courte attente → elle est réessayée une fois ; attente longue → elle est mise en pause et la recherche sera refaite plus tard.
    /// </summary>
    private static async Task<OnlineResult> Try(Func<Task<OnlineResult>> source, SearchState state)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return await source(); }
            catch (SourceBusyException ex)
            {
                Pause(ex.Service, ex.Wait);
                if (attempt == 0 && ex.Wait <= MaxWait) continue;   // le tour suivant attend la fin de la pause
                state.Incomplete = true;
                return null;
            }
            catch (Exception ex) when (IsNetworkUnavailable(ex))
            {
                // PC hors connexion ou sans accès au service (DNS, pare-feu, délai dépassé) : pas une erreur de Centre PC.
                // Recherche marquée incomplète : rien n'est mis en cache, elle sera refaite plus tard.
                state.Incomplete = true;
                return null;
            }
            catch (Exception ex) { Log.Error("Recherche en ligne", ex); return null; }
        }
    }

    /// <summary>
    /// Échec dû au réseau de l'utilisateur et non à Centre PC : nom d'hôte introuvable (hors connexion, DNS),
    /// réseau ou hôte injoignable, connexion refusée ou coupée, délai dépassé.
    /// </summary>
    internal static bool IsNetworkUnavailable(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is HttpRequestException h && h.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
                    or HttpRequestError.ProxyTunnelError or HttpRequestError.SecureConnectionError) return true;
            if (e is System.Net.Sockets.SocketException s && s.SocketErrorCode is System.Net.Sockets.SocketError.HostNotFound
                    or System.Net.Sockets.SocketError.TryAgain or System.Net.Sockets.SocketError.NoData
                    or System.Net.Sockets.SocketError.NetworkUnreachable or System.Net.Sockets.SocketError.NetworkDown
                    or System.Net.Sockets.SocketError.HostUnreachable or System.Net.Sockets.SocketError.ConnectionRefused
                    or System.Net.Sockets.SocketError.ConnectionReset or System.Net.Sockets.SocketError.TimedOut) return true;
            if (e is TaskCanceledException && e.InnerException is TimeoutException) return true;   // délai de HttpClient dépassé
        }
        return false;
    }

    // ------------------------------------------------------------------ limites des services
    /// <summary>Service qui demande de ralentir (réponse 429 ou 503, quota GitHub épuisé) : attendu, pas une erreur.</summary>
    internal sealed class SourceBusyException : Exception
    {
        public string Service { get; }
        public TimeSpan Wait { get; }
        public SourceBusyException(string source, TimeSpan wait) : base($"{source} demande de patienter {wait.TotalSeconds:0} s")
        { Service = source; Wait = wait; }
    }

    /// <summary>
    /// Intervalle minimal entre deux requêtes vers un même service, pour rester sous ses limites publiées
    /// (GitHub : 10 recherches par minute sans compte ; Steam : environ 200 requêtes par 5 minutes ; Wikimedia : usage modéré).
    /// </summary>
    internal static readonly Dictionary<string, TimeSpan> Spacing = new()
    {
        ["GitHub"] = TimeSpan.FromSeconds(6.5), ["Steam"] = TimeSpan.FromSeconds(1.6), ["Wikidata"] = TimeSpan.FromSeconds(1),
        ["Google Play"] = TimeSpan.FromSeconds(1), ["Flathub"] = TimeSpan.FromSeconds(0.5),
    };
    /// <summary>Au-delà de cette attente, la source est sautée et la recherche refaite au prochain passage.</summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxPause = TimeSpan.FromHours(1);
    private static readonly Dictionary<string, DateTime> NextSlot = new(), PausedUntil = new();
    private static readonly object Pace = new();

    /// <summary>Met un service en pause (durée bornée à une heure) ; signalé une fois dans le journal, sans le compter comme une erreur.</summary>
    internal static void Pause(string source, TimeSpan wait)
    {
        if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
        if (wait > MaxPause) wait = MaxPause;
        bool fresh;
        lock (Pace)
        {
            var until = DateTime.UtcNow + wait;
            fresh = !PausedUntil.TryGetValue(source, out var cur) || cur < DateTime.UtcNow;
            if (!PausedUntil.TryGetValue(source, out cur) || until > cur) PausedUntil[source] = until;
        }
        if (fresh) Log.Info($"Recherche en ligne : {source} demande de patienter, reprise dans {Math.Ceiling(wait.TotalSeconds)} s");
    }

    /// <summary>
    /// Réserve le prochain créneau d'un service et renvoie l'attente nécessaire, ou null si le service est en pause
    /// pour plus de <see cref="MaxWait"/>.
    /// </summary>
    internal static TimeSpan? ReserveTurn(string source, DateTime now)
    {
        lock (Pace)
        {
            var paused = PausedUntil.TryGetValue(source, out var p) ? p : DateTime.MinValue;
            if (paused - now > MaxWait) return null;
            var start = new[] { now, NextSlot.TryGetValue(source, out var n) ? n : DateTime.MinValue, paused }.Max();
            NextSlot[source] = start + (Spacing.TryGetValue(source, out var gap) ? gap : TimeSpan.Zero);
            return start - now;
        }
    }

    /// <summary>Durée demandée par le service (en-tête Retry-After, ou remise à zéro du quota GitHub), une minute par défaut.</summary>
    internal static TimeSpan WaitAsked(HttpResponseMessage resp)
    {
        var ra = resp.Headers.RetryAfter;
        if (ra?.Delta is TimeSpan d) return d;
        if (ra?.Date is DateTimeOffset at) return at - DateTimeOffset.UtcNow;
        if (resp.Headers.TryGetValues("x-ratelimit-reset", out var reset) && long.TryParse(reset.FirstOrDefault(), out var epoch))
            return DateTimeOffset.FromUnixTimeSeconds(epoch) - DateTimeOffset.UtcNow + TimeSpan.FromSeconds(1);
        return TimeSpan.FromMinutes(1);
    }

    /// <summary>Le service demande-t-il de ralentir ? (429, 503, ou 403 de GitHub avec quota épuisé)</summary>
    internal static bool IsBusy(HttpResponseMessage resp) =>
        (int)resp.StatusCode is 429 or 503
        || ((int)resp.StatusCode == 403 && resp.Headers.TryGetValues("x-ratelimit-remaining", out var left) && left.FirstOrDefault() == "0");

    /// <summary>Requête vers un service limité : attend son tour, et signale une demande de ralentir par <see cref="SourceBusyException"/>.</summary>
    private static async Task<HttpResponseMessage> SendAsync(string source, Func<HttpRequestMessage> request)
    {
        var wait = ReserveTurn(source, DateTime.UtcNow);
        if (wait == null)
        {
            TimeSpan left;
            lock (Pace) left = PausedUntil[source] - DateTime.UtcNow;
            throw new SourceBusyException(source, left);
        }
        if (wait > TimeSpan.Zero) await Task.Delay(wait.Value);
        var resp = await Http.SendAsync(request());
        if (IsBusy(resp))
        {
            var asked = WaitAsked(resp);
            resp.Dispose();
            throw new SourceBusyException(source, asked);
        }
        return resp;
    }

    private static async Task<string> GetStringAsync(string source, string url)
    {
        using var resp = await SendAsync(source, () => new HttpRequestMessage(HttpMethod.Get, url));
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync();
    }

    /// <summary>Nom sans « (x64) », « 64-bit »… pour la recherche.</summary>
    private static string Clean(string name) =>
        Regex.Replace(Settings.Normalize(name), @"\s*\(.*?\)\s*|\s+(x64|x86|64-bit|32-bit)$", " ", RegexOptions.IgnoreCase).Trim();

    private static string Valid(string theme) => Settings.IsAvailable(theme) ? theme : null;

    // ------------------------------------------------------------------ Flathub
    // Catégories freedesktop : les sous-catégories (précises) passent avant les catégories principales
    private static readonly (string cat, string theme)[] FlathubSub =
    {
        ("InstantMessaging", "Communication"), ("Chat", "Communication"), ("Email", "Communication"), ("VideoConference", "Communication"),
        ("IRCClient", "Communication"), ("Telephony", "Communication"), ("ContactManagement", "Communication"),
        ("WebBrowser", "Internet"), ("FileTransfer", "Internet"), ("P2P", "Internet"), ("News", "Internet"), ("Feed", "Internet"),
        ("RemoteAccess", "Administration système et réseau"), ("TerminalEmulator", "Administration système et réseau"),
        ("Monitor", "Administration système et réseau"), ("Emulator", "Lanceurs de jeux"),
        ("Finance", "Gestion et finance"), ("WordProcessor", "Bureautique"), ("Spreadsheet", "Bureautique"),
        ("Presentation", "Bureautique"), ("ProjectManagement", "Bureautique"), ("Calendar", "Bureautique"), ("Dictionary", "Bureautique"),
        ("Engineering", "Ingénierie et CAO"), ("Electronics", "Ingénierie et CAO"), ("Robotics", "Ingénierie et CAO"),
        ("Math", "Science et données"), ("Astronomy", "Science et données"), ("DataVisualization", "Science et données"),
        ("Chemistry", "Science et données"), ("Biology", "Science et données"), ("Physics", "Science et données"),
        ("IDE", "Développement"), ("Database", "Développement"), ("Debugger", "Développement"), ("RevisionControl", "Développement"),
        ("WebDevelopment", "Développement"), ("GUIDesigner", "Développement"), ("Translation", "Développement"),
        ("Security", "Sécurité"), ("Archiving", "Utilitaires"), ("Compression", "Utilitaires"), ("FileManager", "Utilitaires"),
        ("HardwareSettings", "Matériel et pilotes"), ("Printing", "Matériel et pilotes"),
        ("Music", "Musique et audio"), ("Audio", "Musique et audio"), ("Midi", "Musique et audio"), ("Mixer", "Musique et audio"),
        ("Sequencer", "Musique et audio"), ("Video", "Vidéo et streaming"), ("TV", "Vidéo et streaming"),
        ("Photography", "Photo et graphisme"), ("3DGraphics", "Photo et graphisme"), ("RasterGraphics", "Photo et graphisme"),
        ("VectorGraphics", "Photo et graphisme"), ("Scanning", "Photo et graphisme"),
    };
    private static readonly (string cat, string theme)[] FlathubMain =
    {
        ("Game", "Jeux"), ("Development", "Développement"), ("Education", "Éducation"), ("Graphics", "Photo et graphisme"),
        ("Office", "Bureautique"), ("Science", "Science et données"), ("Network", "Internet"), ("AudioVideo", "Vidéo et streaming"),
        ("System", "Utilitaires"), ("Utility", "Utilitaires"), ("Settings", "Utilitaires"),
    };

    /// <summary>Catégories freedesktop (Flathub) → thème ; les sous-catégories précises passent avant les principales.</summary>
    internal static string ThemeFromFlathub(IEnumerable<string> categories)
    {
        var cats = categories.ToList();
        return FlathubSub.Concat(FlathubMain)
            .Where(m => cats.Contains(m.cat, StringComparer.OrdinalIgnoreCase))
            .Select(m => Valid(m.theme)).FirstOrDefault(t => t != null);
    }

    /// <summary>Fiche Steam → thème : genre « logiciel » s'il y en a un, sinon jeu (jeu, DLC, démo, mod).</summary>
    internal static string ThemeFromSteam(string type, IEnumerable<string> genreIds)
    {
        var soft = genreIds.Select(g => SteamSoftware.TryGetValue(g, out var t) ? Valid(t) : null).FirstOrDefault(t => t != null);
        return soft ?? (type is "game" or "dlc" or "demo" or "mod" ? Valid("Jeux") : null);
    }

    private static async Task<OnlineResult> FromFlathub(string name)
    {
        var clean = Clean(name);
        if (clean.Length < 3) return null;
        using var resp = await SendAsync("Flathub", () => new HttpRequestMessage(HttpMethod.Post, "https://flathub.org/api/v2/search")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { query = clean }), System.Text.Encoding.UTF8, "application/json")
        });
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        if (!doc.RootElement.TryGetProperty("hits", out var hits) || hits.ValueKind != JsonValueKind.Array) return null;
        foreach (var h in hits.EnumerateArray().Take(10))
        {
            var label = h.TryGetProperty("name", out var n) ? n.GetString() : "";
            if (Simple(label) != Simple(clean)) continue;
            var cats = new List<string>();
            foreach (var field in new[] { "sub_categories", "main_categories", "categories" })
                if (h.TryGetProperty(field, out var v))
                {
                    if (v.ValueKind == JsonValueKind.String) cats.Add(v.GetString());
                    else if (v.ValueKind == JsonValueKind.Array) cats.AddRange(v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()));
                }
            var theme = ThemeFromFlathub(cats);
            if (theme == null)   // catégories inconnues : on tente le résumé
                theme = Decide(h.TryGetProperty("summary", out var sm) ? sm.GetString() : "", out _);
            if (theme != null)
                return new OnlineResult { Category = theme, Source = "Flathub " + (h.TryGetProperty("app_id", out var id) ? id.GetString() : ""),
                                          Evidence = string.Join(", ", cats), Date = DateTime.Now };
        }
        return null;
    }

    // ------------------------------------------------------------------ Steam
    // Genres « logiciels » de Steam (identifiants fixes, indépendants de la langue)
    private static readonly Dictionary<string, string> SteamSoftware = new()
    {
        ["50"] = "Gestion et finance", ["51"] = "Photo et graphisme", ["52"] = "Musique et audio", ["53"] = "Photo et graphisme",
        ["54"] = "Éducation", ["55"] = "Photo et graphisme", ["56"] = "Éducation", ["57"] = "Utilitaires",
        ["58"] = "Vidéo et streaming", ["59"] = "Développement", ["60"] = "Développement",
    };

    private static async Task<OnlineResult> FromSteam(string name, AppItem app = null)
    {
        var clean = Clean(name);
        if (clean.Length < 3) return null;
        using var search = JsonDocument.Parse(await GetStringAsync("Steam",
            $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(clean)}&l=english&cc=FR"));
        if (!search.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return null;
        var hit = items.EnumerateArray().FirstOrDefault(i => i.TryGetProperty("name", out var n) && Simple(n.GetString()) == Simple(clean));
        if (hit.ValueKind == JsonValueKind.Undefined || !hit.TryGetProperty("id", out var idEl)) return null;
        var id = idEl.ToString();

        using var details = JsonDocument.Parse(await GetStringAsync("Steam", $"https://store.steampowered.com/api/appdetails?appids={id}&l=english"));
        if (!details.RootElement.TryGetProperty(id, out var entry) || !entry.TryGetProperty("data", out var data)) return null;
        var genres = data.TryGetProperty("genres", out var g) && g.ValueKind == JsonValueKind.Array
            ? g.EnumerateArray().Select(x => (id: x.TryGetProperty("id", out var gi) ? gi.ToString() : "", label: x.TryGetProperty("description", out var gd) ? gd.GetString() : "")).ToList()
            : new();
        var type = data.TryGetProperty("type", out var ty) ? ty.GetString() : "";
        // Homonymes : un programme qui ne vient pas de Steam doit avoir le même éditeur que la fiche Steam
        if (app != null && !IsSteamInstalled(app))
        {
            var makers = new List<string>();
            foreach (var prop in new[] { "developers", "publishers" })
                if (data.TryGetProperty(prop, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    makers.AddRange(arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()));
            var pub = app.Publisher == null ? null : Affinity.PublisherKey(app.Publisher);
            if (string.IsNullOrEmpty(pub) || !makers.Any(m => { var k = Affinity.PublisherKey(m); return k.Length > 1 && (k.Contains(pub) || pub.Contains(k)); }))
                return null;
        }
        var theme = ThemeFromSteam(type, genres.Select(x => x.id));
        return theme == null ? null : new OnlineResult
        {
            Category = theme, Source = $"Steam {id}", Evidence = string.Join(", ", genres.Select(x => x.label)), Date = DateTime.Now
        };
    }

    private static bool IsSteamInstalled(AppItem app)
    {
        var t = (app.Target ?? "") + " " + (app.InstallRoot ?? "");
        return t.Contains("steam", StringComparison.OrdinalIgnoreCase) || app.LooksLikeGame;
    }

    // ------------------------------------------------------------------ Google Play (applications Android)
    private static readonly (string prefix, string theme)[] PlayCategories =
    {
        ("GAME", "Jeux"), ("COMMUNICATION", "Communication"), ("SOCIAL", "Communication"), ("DATING", "Communication"),
        ("MUSIC_AND_AUDIO", "Musique et audio"), ("VIDEO_PLAYERS", "Vidéo et streaming"), ("ENTERTAINMENT", "Vidéo et streaming"),
        ("PHOTOGRAPHY", "Photo et graphisme"), ("ART_AND_DESIGN", "Photo et graphisme"), ("PRODUCTIVITY", "Bureautique"),
        ("BUSINESS", "Bureautique"), ("FINANCE", "Gestion et finance"), ("EDUCATION", "Éducation"), ("TOOLS", "Utilitaires"),
        ("PERSONALIZATION", "Utilitaires"), ("HEALTH_AND_FITNESS", "Santé et sport"), ("SPORTS", "Santé et sport"),
        ("MEDICAL", "Santé et sport"), ("TRAVEL_AND_LOCAL", "Voyages et transports"), ("MAPS_AND_NAVIGATION", "Voyages et transports"),
        ("AUTO_AND_VEHICLES", "Voyages et transports"), ("BOOKS_AND_REFERENCE", "Lecture et bandes dessinées"),
        ("COMICS", "Lecture et bandes dessinées"), ("HOUSE_AND_HOME", "Maison connectée"), ("NEWS_AND_MAGAZINES", "Internet"),
        ("SHOPPING", "Internet"), ("WEATHER", "Bureautique"),
    };

    /// <summary>Catégorie Google Play (« GAME_RACING », « COMMUNICATION »…) → thème.</summary>
    internal static string ThemeFromPlayCategory(string category)
    {
        if (string.IsNullOrEmpty(category)) return null;
        return PlayCategories.Where(c => category.StartsWith(c.prefix, StringComparison.OrdinalIgnoreCase)).Select(c => Valid(c.theme)).FirstOrDefault(t => t != null);
    }

    /// <summary>
    /// Fiche Google Play d'une application Android : son vrai nom (« PlayStation App » pour com.scee.psxandroid),
    /// sa catégorie et sa description. Le vrai nom est d'abord comparé aux mots-clés (plus précis que la catégorie).
    /// </summary>
    private static async Task<OnlineResult> FromGooglePlay(string package)
    {
        using var resp = await SendAsync("Google Play", () => new HttpRequestMessage(HttpMethod.Get,
            $"https://play.google.com/store/apps/details?id={Uri.EscapeDataString(package)}&hl=fr&gl=FR"));
        if (!resp.IsSuccessStatusCode) return null;
        var html = await resp.Content.ReadAsStringAsync();
        if (html.Length > 3_000_000) html = html.Substring(0, 3_000_000);
        // Données structurées de la page (schema.org SoftwareApplication) : nom et catégorie exacts
        var ld = string.Join("\n", System.Text.RegularExpressions.Regex.Matches(html, @"<script[^>]*application/ld\+json[^>]*>(.*?)</script>",
                     System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                     .Select(m => m.Groups[1].Value));
        string Json(string prop) =>
            System.Text.RegularExpressions.Regex.Match(ld, "\"" + prop + "\"\\s*:\\s*\"([^\"]{1,400})\"").Groups[1].Value;
        var title = System.Net.WebUtility.HtmlDecode(Json("name"));
        var category = Json("applicationCategory");
        var summary = PageSummary(html);
        if (title.Length == 0)
            title = System.Text.RegularExpressions.Regex.Replace(summary.Split('\n').FirstOrDefault() ?? "", @"\s+[–-]\s+.*(Google Play).*$", "").Trim();
        var theme = Settings.ThemeFromName(title);
        string evidence = theme != null ? $"« {title} »" : null;
        if (theme == null && (theme = ThemeFromPlayCategory(category)) != null) evidence = $"« {title} », catégorie {category}";
        if (theme == null && (theme = Decide(summary, out var ev)) != null) evidence = $"« {title} » : {ev}";
        return theme == null ? null : new OnlineResult { Category = theme, Source = "Google Play " + package, Evidence = evidence, Date = DateTime.Now };
    }

    // ------------------------------------------------------------------ indices contenus dans le programme
    private static readonly System.Text.RegularExpressions.Regex HostRx = new(
        // Les chaînes d'un programme se suivent souvent sans séparateur (« …noobs.comhttps://… ») : liste fermée d'extensions
        @"https?://(?:www\.)?((?:[a-z0-9-]+\.)+(?:com|net|org|fr|io|app|gg|tv|de|eu|me|co|dev|info|be|ch|ca|us|jp|uk|xyz|gl|ly|to|es|it|pl|nl|br|ru))(?=[^a-z0-9.-]|https?:|$)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Sites trop généraux pour renseigner sur une application.</summary>
    private static readonly string[] CommonHosts =
    {
        "microsoft.com", "windows.com", "live.com", "google.com", "googleapis.com", "gstatic.com", "github.com", "githubusercontent.com",
        "sentry.io", "sentry-cdn.com", "docs.rs", "crates.io", "npmjs.com", "nodejs.org", "python.org", "w3.org", "whatwg.org", "mozilla.org",
        "apple.com", "youtube.com", "youtu.be", "twitch.tv", "x.com", "twitter.com", "facebook.com", "discord.com", "discord.gg", "reddit.com",
        "digicert.com", "verisign.com", "symantec.com", "globalsign.com", "sectigo.com", "usertrust.com", "comodoca.com", "letsencrypt.org",
        "schemas.microsoft.com", "openssl.org", "codeberg.org", "electronjs.org", "chromium.org", "tauri.app", "example.com", "localhost.com"
    };

    /// <summary>
    /// Sites cités par le programme lui-même (lu sur le PC, 64 Mo au plus) :
    /// - un site qui porte le nom de l'application devient son site officiel ;
    /// - un programme qui n'est pas un jeu mais cite plusieurs sites d'un même jeu (dofusdb.fr, dofuspourlesnoobs.com…)
    ///   est un outil pour ce jeu.
    /// </summary>
    internal static (string homepage, OnlineResult result) EmbeddedHints(AppItem app)
    {
        try
        {
            if (app.LooksLikeGame || AppKinds.IsHosted(app.Target)) return default;
            var exe = app.FilePath != null && app.FilePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Shortcuts.GetTargetPath(app.FilePath)
                    : AppScanner.ResolveAppsFolderPath(app.Aumid);
            exe = AppScanner.NormalizePath(exe);
            if (exe == null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe)) return default;
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrEmpty(win) && exe.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase)) return default;
            var info = new FileInfo(exe);
            if (info.Length > 64L * 1024 * 1024) return default;
            var bytes = ReadProgram(exe);
            if (bytes == null) return default;
            var text = System.Text.Encoding.Latin1.GetString(bytes);
            var hosts = HostRx.Matches(text).Select(m => m.Groups[1].Value.ToLowerInvariant())
                .Where(h => !CommonHosts.Any(c => h == c || h.EndsWith("." + c))).Distinct().Take(400).ToList();
            return AnalyzeHosts(app.Name, hosts);
        }
        // Sans le nom de l'application : il peut avoir été choisi par l'utilisateur
        catch (Exception ex) { Log.Error("Lecture des indices d'une application", ex); return default; }
    }

    /// <summary>
    /// Contenu d'un programme, ou null s'il est ouvert en exclusivité par un autre logiciel (mise à jour, antivirus)
    /// ou interdit en lecture : c'est un cas normal, l'indice est simplement ignoré et rien n'est signalé.
    /// </summary>
    internal static byte[] ReadProgram(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var data = new byte[fs.Length];
            fs.ReadExactly(data);
            return data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Site officiel et éventuel jeu cité, d'après la liste des sites cités par le programme.</summary>
    internal static (string homepage, OnlineResult result) AnalyzeHosts(string appName, IList<string> hosts)
    {
        var simple = Simple(AppKinds.StripShortcutSuffix(appName));
        string homepage = null;
        if (simple.Length >= 4)
        {
            var own = hosts.Where(h => Simple(h.Split('.')[0]).StartsWith(simple) || Simple(h.Replace("-", "")).StartsWith(simple))
                           .OrderBy(h => h.Length).FirstOrDefault();
            if (own != null) homepage = "https://" + own;
        }
        // Jeux cités dans les adresses (« dofusdb.fr » cite Dofus) : au moins deux sites différents
        var games = Settings.GameTitlesIn(hosts);
        var top = games.GroupBy(g => g.game, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).FirstOrDefault();
        OnlineResult result = null;
        if (top != null && top.Count() >= 2 && Settings.IsAvailable(Settings.GameToolsCategory))
            result = new OnlineResult
            {
                Category = Settings.GameToolsCategory, Source = "contenu du programme",
                Evidence = $"cite {top.Count()} sites sur {top.Key} ({string.Join(", ", top.Take(3).Select(g => g.host))})", Date = DateTime.Now
            };
        return (homepage, result);
    }

    // ------------------------------------------------------------------ site de l'éditeur
    /// <summary>
    /// Page d'accueil indiquée par l'application elle-même (programme d'installation, package.json) :
    /// titre et description de la page. C'est la source la plus directe pour les logiciels peu connus.
    /// </summary>
    private static async Task<OnlineResult> FromWebsite(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != "https" && uri.Scheme != "http") || !IsPublicWebHost(uri)) return null;
        HttpResponseMessage resp = null;
        for (int hop = 0; ; hop++)
        {
            if (!await ResolvesPublicAsync(uri)) return null;
            resp = await SiteHttp.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            if ((int)resp.StatusCode is < 300 or > 399) break;
            // Redirection : suivie au plus 3 fois, et seulement vers un site public en http(s)
            var next = resp.Headers.Location;
            resp.Dispose();
            if (hop >= 3 || next == null) return null;
            uri = next.IsAbsoluteUri ? next : new Uri(uri, next);
            if (uri.Scheme != "https" && uri.Scheme != "http") return null;
        }
        using var _resp = resp;
        if (IsBusy(resp)) throw new SourceBusyException("site " + uri.Host, WaitAsked(resp));
        if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentType?.MediaType?.Contains("html") != true) return null;
        using var stream = await resp.Content.ReadAsStreamAsync();
        var buf = new char[200_000];
        using var reader = new StreamReader(stream);
        int n = await reader.ReadBlockAsync(buf, 0, buf.Length);
        var text = PageSummary(new string(buf, 0, n));
        var cat = Decide(text, out var evidence);
        return cat == null ? null : new OnlineResult { Category = cat, Source = "site " + uri.Host, Evidence = evidence, Date = DateTime.Now };
    }

    /// <summary>
    /// Adresse indiquée par un programme installé (donc par n'importe qui) : seulement un site public, sur le port web
    /// habituel. Jamais le PC lui-même, le réseau local (box, imprimante, NAS) ni un port inhabituel.
    /// </summary>
    internal static bool IsPublicWebHost(Uri uri)
    {
        if (uri == null || !uri.IsDefaultPort || uri.IsLoopback || !string.IsNullOrEmpty(uri.UserInfo)) return false;
        var host = uri.IdnHost.TrimEnd('.');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || !host.Contains('.')
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".home", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)) return false;
        return !System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip) || IsPublicAddress(ip);
    }

    /// <summary>Adresse joignable sur Internet : ni le PC, ni le réseau local, ni une plage réservée.</summary>
    internal static bool IsPublicAddress(System.Net.IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            return !(System.Net.IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal
                     || ip.Equals(System.Net.IPAddress.IPv6None) || ip.Equals(System.Net.IPAddress.IPv6Any));
        var b = ip.GetAddressBytes();
        return !(b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                 || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || b[0] >= 224);
    }

    /// <summary>Lecture du site d'un éditeur : sans redirection automatique, chaque étape revérifiée (nom et adresses réelles).</summary>
    private static readonly HttpClient SiteHttp = CreateSiteHttp();

    private static HttpClient CreateSiteHttp()
    {
        var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 8 * 1024 * 1024 };
        h.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return h;
    }

    /// <summary>Le nom du site désigne-t-il vraiment Internet ? (un nom public peut pointer vers une adresse locale)</summary>
    private static async Task<bool> ResolvesPublicAsync(Uri uri)
    {
        if (!IsPublicWebHost(uri)) return false;
        if (System.Net.IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out _)) return true;
        try
        {
            var addresses = await System.Net.Dns.GetHostAddressesAsync(uri.IdnHost);
            return addresses.Length > 0 && addresses.All(IsPublicAddress);
        }
        catch { return false; }
    }

    /// <summary>Titre, description et mots-clés d'une page web (balises title et meta).</summary>
    internal static string PageSummary(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var parts = new List<string>();
        var title = Regex.Match(html, @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (title.Success) parts.Add(title.Groups[1].Value);
        foreach (Match m in Regex.Matches(html, @"<meta\s[^>]*>", RegexOptions.IgnoreCase))
        {
            var tag = m.Value;
            var key = Regex.Match(tag, @"(?:name|property)\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase).Groups[1].Value.ToLowerInvariant();
            if (key is not ("description" or "keywords" or "og:description" or "og:title" or "twitter:description")) continue;
            var content = Regex.Match(tag, @"content\s*=\s*[""']([^""']*)[""']", RegexOptions.IgnoreCase).Groups[1].Value;
            if (content.Length > 0) parts.Add(content);
        }
        return System.Net.WebUtility.HtmlDecode(string.Join("\n", parts.Distinct()));
    }

    // ------------------------------------------------------------------ GitHub
    /// <summary>Logiciels libres et outils de passionnés : description et sujets du dépôt GitHub du même nom.</summary>
    private static async Task<OnlineResult> FromGitHub(string name, AppItem app = null, string homepage = null)
    {
        var clean = Clean(name);
        if (Simple(clean).Length < 4) return null;
        using var resp = await SendAsync("GitHub", () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/search/repositories?q={Uri.EscapeDataString(clean)}+in:name&per_page=8");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            return req;
        });
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        if (!doc.RootElement.TryGetProperty("items", out var items)) return null;
        // Dépôts au nom de l'application (« ganymede », « ganymede-app », « ganymede-desktop »…)
        string Core(string repoName) => System.Text.RegularExpressions.Regex.Replace(Simple(repoName), "(app|desktop|client|launcher|windows|gui)$", "");
        var candidates = items.EnumerateArray().Take(8)
            .Where(it => it.TryGetProperty("name", out var nm) && (Simple(nm.GetString()) == Simple(clean) || Core(nm.GetString()) == Simple(clean)))
            .ToList();
        // Homonymes : plusieurs dépôts possibles → seul celui que confirme le site ou l'éditeur de l'application est retenu
        if (candidates.Count > 1)
        {
            var host = Uri.TryCreate(homepage ?? "", UriKind.Absolute, out var hu) ? hu.Host.Replace("www.", "") : null;
            var pub = app?.Publisher == null ? null : Simple(app.Publisher);
            candidates = candidates.Where(it =>
            {
                var hp = it.TryGetProperty("homepage", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : "";
                var full = it.TryGetProperty("full_name", out var f) ? f.GetString() : "";
                return (host != null && hp.Contains(host, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(pub) && pub.Length >= 3 && Simple(full.Split('/')[0]).Contains(pub));
            }).ToList();
        }
        foreach (var it in candidates)
        {
            var repo = it.TryGetProperty("name", out var nm) ? nm.GetString() : "";
            var parts = new List<string>();
            if (it.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String) parts.Add(d.GetString());
            if (it.TryGetProperty("topics", out var t) && t.ValueKind == JsonValueKind.Array)
                parts.AddRange(t.EnumerateArray().Select(x => x.GetString()?.Replace('-', ' ')));
            var text = string.Join("\n", parts.Where(x => !string.IsNullOrWhiteSpace(x)));
            var cat = Decide(text, out var evidence);
            if (cat != null)
                return new OnlineResult { Category = cat, Source = "GitHub " + (it.TryGetProperty("full_name", out var fn) ? fn.GetString() : repo),
                                          Evidence = evidence, Date = DateTime.Now };
        }
        return null;
    }

    // ------------------------------------------------------------------ Wikidata
    private static async Task<OnlineResult> FromWikidata(string name)
    {
        var clean = Clean(name);
        if (clean.Length < 3) return null;
        foreach (var lang in new[] { "fr", "en" })
        {
            var url = $"https://www.wikidata.org/w/api.php?action=wbsearchentities&format=json&type=item&limit=7&language={lang}&uselang={lang}&search={Uri.EscapeDataString(clean)}";
            using var doc = JsonDocument.Parse(await GetStringAsync("Wikidata", url));
            if (!doc.RootElement.TryGetProperty("search", out var results)) continue;
            // Le libellé doit correspondre au nom de l'appli pour éviter les homonymes
            var ids = results.EnumerateArray()
                .Where(r => r.TryGetProperty("label", out var l) && Simple(l.GetString()) == Simple(clean))
                .Select(r => (id: r.GetProperty("id").GetString(), desc: r.TryGetProperty("description", out var d) ? d.GetString() : ""))
                .ToList();
            foreach (var (qid, desc) in ids)
            {
                // Nature (P31), genre (P136) et usage (P366) : plus fiables que la seule description
                var facts = await WikidataFacts(qid);
                var text = string.Join("\n", new[] { desc }.Concat(facts));
                // Homonymes : « Ganymède » est aussi une lune de Jupiter. Seul un logiciel ou un jeu est retenu.
                if (!LooksLikeSoftware(text)) continue;
                var cat = Decide(text, out var evidence);
                if (cat != null)
                    return new OnlineResult { Category = cat, Source = "Wikidata " + qid, Evidence = evidence, Date = DateTime.Now };
            }
        }
        return null;
    }

    private static async Task<List<string>> WikidataFacts(string qid)
    {
        var res = new List<string>();
        using var doc = JsonDocument.Parse(await GetStringAsync("Wikidata",
            $"https://www.wikidata.org/w/api.php?action=wbgetentities&format=json&props=claims&ids={qid}"));
        if (!doc.RootElement.TryGetProperty("entities", out var ents) || !ents.TryGetProperty(qid, out var ent)
            || !ent.TryGetProperty("claims", out var claims)) return res;
        var values = new List<string>();
        foreach (var prop in new[] { "P31", "P136", "P366" })
            if (claims.TryGetProperty(prop, out var list))
                foreach (var c in list.EnumerateArray())
                    if (c.TryGetProperty("mainsnak", out var ms) && ms.TryGetProperty("datavalue", out var dv)
                        && dv.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Object && v.TryGetProperty("id", out var vid))
                        values.Add(vid.GetString());
        values = values.Distinct().Take(20).ToList();
        if (values.Count == 0) return res;
        using var labels = JsonDocument.Parse(await GetStringAsync("Wikidata",
            $"https://www.wikidata.org/w/api.php?action=wbgetentities&format=json&props=labels&languages=en|fr&ids={string.Join("|", values)}"));
        if (!labels.RootElement.TryGetProperty("entities", out var le)) return res;
        foreach (var e in le.EnumerateObject())
            if (e.Value.TryGetProperty("labels", out var ls))
                foreach (var l in ls.EnumerateObject())
                    if (l.Value.TryGetProperty("value", out var lv)) res.Add(lv.GetString());
        return res;
    }

    private static readonly Regex SoftwareWords = new(
        @"\b(software|logiciel\w*|application\w*|app|apps|program\w*|video ?game|jeu vidéo|jeux vidéo|computer game|mobile game|game engine|"
        + @"web browser|navigateur|client|launcher|lanceur|utility|utilitaire|tool|outil|framework|ide|editor|éditeur de|emulator|émulateur|"
        + @"freeware|shareware|open[- ]source|free software|logiciel libre|operating system|système d'exploitation|driver|pilote|plugin|extension|"
        + @"web service|service en ligne|online service|streaming service|messaging|messagerie|video game console|developer|développeur)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>La fiche décrit-elle un logiciel ou un jeu (et pas un lieu, une personne, un astre…) ?</summary>
    internal static bool LooksLikeSoftware(string text) => !string.IsNullOrWhiteSpace(text) && SoftwareWords.IsMatch(text);

    /// <summary>Compte les termes reconnus par thème ; le thème avec le plus de termes distincts l'emporte.</summary>
    internal static string Decide(string text, out string evidence)
    {
        evidence = null;
        if (string.IsNullOrWhiteSpace(text)) return null;
        // On ignore les liens (sites, licences…) qui faussent le comptage
        text = string.Join("\n", text.Split('\n').Where(l => !l.Contains("http", StringComparison.OrdinalIgnoreCase)));
        var scores = new List<(string cat, int score, string terms)>();
        foreach (var (cat, rx) in LexiconRx)
        {
            if (!Settings.IsAvailable(cat)) continue;
            var terms = rx.Matches(text).Select(m => m.Value.ToLowerInvariant()).Distinct().ToList();
            // Les expressions de plusieurs mots comptent double (plus précises)
            int score = terms.Sum(t => t.Contains(' ') ? 2 : 1);
            if (score > 0) scores.Add((cat, score, string.Join(", ", terms)));
        }
        // Un jeu cité (« Dofus », « video game ») et des mots d'outil (« guide », « aide aux quêtes ») : outil pour ce jeu
        // (un titre de jeu cité seul compte si rien d'autre ne domine : « écrit en Rust » ne fait pas d'un outil de développement un outil de jeu)
        bool game = scores.Any(x => x.cat == "Jeux")
                    || (Settings.MentionsGame(text) && scores.All(x => x.score < 2));
        var tool = Settings.GameToolWords.Match(text);
        if (game && tool.Success && Settings.IsAvailable(Settings.GameToolsCategory) && !scores.Any(x => x.cat == "Lanceurs de jeux" && x.score >= 2))
        {
            evidence = "jeu + « " + tool.Value.ToLowerInvariant() + " »";
            return Settings.GameToolsCategory;
        }
        if (scores.Count == 0) return null;
        var ordered = scores.OrderByDescending(s => s.score).ToList();
        if (ordered.Count > 1 && ordered[0].score == ordered[1].score) return null;   // trop ambigu
        evidence = ordered[0].terms;
        return ordered[0].cat;
    }

    /// <summary>Lit le tableau de « winget list » : nom et identifiant.</summary>
    private static List<(string name, string id)> ParseList(string output)
    {
        var res = new List<(string, string)>();
        var lines = output.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Contains('\r') ? l.Substring(l.LastIndexOf('\r') + 1) : l).ToList();
        int dash = lines.FindIndex(l => Regex.IsMatch(l, @"^-{10,}\s*$"));
        if (dash < 1) return res;
        var header = lines[dash - 1];
        var cols = new List<int>();
        for (int i = 0; i < header.Length; i++)
            if (header[i] != ' ' && (i == 0 || header[i - 1] == ' ')) cols.Add(i);
        if (cols.Count < 3) return res;
        cols[0] = 0;
        for (int i = dash + 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Length < cols[2]) continue;
            var name = line.Substring(0, cols[1]).Trim();
            var id = line.Substring(cols[1], Math.Min(cols[2], line.Length) - cols[1]).Trim();
            if (name.Length > 0 && id.Length > 0 && !id.Contains(' ')) res.Add((name, id));
        }
        return res;
    }
}
