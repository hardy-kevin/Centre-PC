using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace CentrePC.Core;

/// <summary>
/// Repère les noms de lieux avant qu'un texte parte dans les retours d'expérience ou dans une recherche en ligne : une
/// application « NANTES » ou « Mairie de Brest » dit où vit la personne.
///
/// Liste : communes de France (geo.api.gouv.fr, licence ouverte) et villes du monde d'au moins 50 000 habitants
/// (Wikidata, CC0), mots courants retirés (fichier lieux.gz fabriqué par Outils\listes-lieux.ps1, embarqué dans Centre PC ;
/// une version plus récente et signée est reprise une fois par mois depuis le catalogue). Le service des retours applique
/// la même règle (Serveur\filtres.js).
///
/// Règle prudente : le texte entier désigne un lieu (« Nantes »), éventuellement précédé de « Mairie de », « Ville de »…
/// ou suivi de « Métropole », « App »… Un lieu dans un nom plus long (« Paris Games ») ne compte pas. Sans liste, rien
/// n'est bloqué par cette règle (les autres filtres restent actifs).
/// </summary>
public static class PlaceNames
{
    public const string Url = "https://raw.githubusercontent.com/" + AppUpdater.Owner + "/" + AppUpdater.Repo + "/main/Catalogue/lieux.gz";
    private const int MaxBytes = 4 * 1024 * 1024;

    /// <summary>Formules qui précèdent un nom de lieu (forme repliée, mots séparés par une espace).</summary>
    internal static readonly string[] Prefixes =
    {
        "mairie de", "mairie d", "ville de", "ville d", "commune de", "commune d", "office de tourisme de", "office de tourisme d",
        "agglo de", "agglomeration de", "metropole de", "communaute de communes de", "communaute d agglomeration de",
        "city of", "town of", "stadt", "gemeinde", "comune di", "ayuntamiento de", "cidade de", "prefeitura de",
    };

    /// <summary>Mots qui suivent un nom de lieu dans le nom d'une application municipale ou touristique.</summary>
    internal static readonly string[] Suffixes =
    {
        "metropole", "agglo", "agglomeration", "mairie", "ville", "city", "app", "appli", "officiel", "officielle", "mobile",
        "info", "infos", "tourisme", "tourism", "transports", "bus",
    };

    private static HashSet<string> _places = new(StringComparer.Ordinal);
    private static int _version;
    private static bool _loaded;
    private static readonly object Gate = new();

    public static bool Available { get { EnsureLoaded(); return _places.Count > 0; } }
    public static int Version { get { EnsureLoaded(); return _version; } }

    /// <summary>Forme comparée : minuscules sans accents, tout ce qui n'est ni lettre ni chiffre devient une espace.</summary>
    public static string Key(string s) => Regex.Replace(PersonNames.Fold(s ?? ""), "[^a-z0-9]+", " ").Trim();

    /// <summary>Vrai si le texte désigne un lieu (voir la règle en tête de classe).</summary>
    public static bool IsPlace(string text)
    {
        EnsureLoaded();
        var k = Key(text);
        if (k.Length < 3 || _places.Count == 0) return false;
        if (_places.Contains(k)) return true;
        foreach (var p in Prefixes)
            if (k.StartsWith(p + " ", StringComparison.Ordinal) && _places.Contains(k[(p.Length + 1)..])) return true;
        foreach (var s in Suffixes)
            if (k.EndsWith(" " + s, StringComparison.Ordinal) && _places.Contains(k[..^(s.Length + 1)])) return true;
        return false;
    }

    // ------------------------------------------------------------------ chargement
    private static string CachePath => Path.Combine(Settings.DataDir, "lieux.gz");

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        lock (Gate)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                using var s = typeof(PlaceNames).Assembly.GetManifestResourceStream("lieux.gz");
                if (s != null) { using var ms = new MemoryStream(); s.CopyTo(ms); Load(ms.ToArray()); }
            }
            catch (Exception ex) { Log.Info("Liste des lieux embarquée illisible : " + ex.Message); }
            try
            {
                if (File.Exists(CachePath) && File.Exists(CachePath + ".sig")
                    && RemoteCatalog.Verify(File.ReadAllBytes(CachePath), File.ReadAllText(CachePath + ".sig"), RemoteCatalog.PublicKeys))
                {
                    var bytes = File.ReadAllBytes(CachePath);
                    if (ReadVersion(bytes) > _version) Load(bytes);
                }
            }
            catch (Exception ex) { Log.Info("Liste des lieux reçue illisible : " + ex.Message); }
        }
    }

    private static string Decompress(byte[] gz)
    {
        using var z = new GZipStream(new MemoryStream(gz), CompressionMode.Decompress);
        using var r = new StreamReader(z, Encoding.UTF8);
        return r.ReadToEnd();
    }

    private static int ReadVersion(byte[] gz)
    {
        try
        {
            var head = Decompress(gz);
            if (!head.StartsWith("CentrePC-lieux 1\n", StringComparison.Ordinal)) return 0;
            var m = Regex.Match(head[..Math.Min(200, head.Length)], @"\nversion=(\d{8})\n");
            return m.Success ? int.Parse(m.Groups[1].Value) : 0;
        }
        catch { return 0; }
    }

    /// <summary>Lit un fichier lieux.gz ; remplace la liste seulement s'il est complet.</summary>
    private static bool Load(byte[] gz)
    {
        var text = Decompress(gz);
        if (!text.StartsWith("CentrePC-lieux 1\n", StringComparison.Ordinal)) return false;
        var places = new HashSet<string>(StringComparer.Ordinal);
        bool inList = false;
        int version = 0;
        foreach (var raw in text.Split('\n'))
        {
            var l = raw.Trim();
            if (l.Length == 0) continue;
            if (l.StartsWith("version=")) { int.TryParse(l[8..], out version); continue; }
            if (l[0] == '[') { inList = l == "[lieux]"; continue; }
            if (inList && l.Length >= 3 && l.Length <= 80) places.Add(l);
        }
        if (places.Count < 1000) return false;
        (_places, _version) = (places, version);
        return true;
    }

    /// <summary>Tests : liste réduite.</summary>
    internal static void UseForTests(IEnumerable<string> places)
    {
        lock (Gate) { _places = places.Select(Key).ToHashSet(StringComparer.Ordinal); _version = 1; _loaded = true; }
    }

    // ------------------------------------------------------------------ mise à jour mensuelle
    /// <summary>Une fois par mois au plus (si le catalogue est activé) : reprend la liste publiée si elle est signée et plus récente.</summary>
    public static async Task<bool> RefreshAsync(DateTime now)
    {
        if (!RemoteCatalog.Active || !Settings.Current.RemoteCatalog) return false;
        if (Settings.Current.PlacesChecked is DateTime last && (now - last).TotalDays < 30) return false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = MaxBytes };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"CentrePC/{AppUpdater.Current}");
            var signature = (await http.GetStringAsync(Url + ".sig")).Trim();
            var content = await http.GetByteArrayAsync(Url);
            Settings.Current.PlacesChecked = now;
            Settings.Save();
            if (!RemoteCatalog.Verify(content, signature, RemoteCatalog.PublicKeys)) { Log.Info("Liste des lieux : signature refusée"); return false; }
            int v = ReadVersion(content);
            EnsureLoaded();
            if (v <= _version) return false;
            lock (Gate) { if (!Load(content)) return false; }
            File.WriteAllBytes(CachePath, content);
            File.WriteAllText(CachePath + ".sig", signature);
            Log.Info($"Liste des lieux : version {v} reçue");
            return true;
        }
        catch (Exception ex) { Log.Info("Liste des lieux : téléchargement impossible : " + ex.GetType().Name + " " + ex.Message); return false; }
    }
}
