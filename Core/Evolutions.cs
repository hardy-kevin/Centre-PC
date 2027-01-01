using System.Text.Json;
using System.Text.RegularExpressions;

namespace CentrePC.Core;

/// <summary>Amélioration prévue, telle que la liste du catalogue la décrit (texte simple, une version par langue).</summary>
public sealed class EvolutionItem
{
    /// <summary>Identifiant stable (minuscules, chiffres, tirets) : c'est lui qui part dans les retours, jamais le texte.</summary>
    public string Id { get; set; }
    /// <summary>« prevu », « en-cours » ou « fait ».</summary>
    public string Etat { get; set; }
    /// <summary>Version de Centre PC qui l'apporte, quand elle est faite (ex. « 1.3.0 »).</summary>
    public string Version { get; set; }
    /// <summary>Titre par langue (« fr », « en »…).</summary>
    public Dictionary<string, string> Titre { get; set; } = new();
    /// <summary>Explication courte par langue.</summary>
    public Dictionary<string, string> Detail { get; set; } = new();
}

/// <summary>
/// « Votre avis » : la fonction que l'utilisateur préfère et les améliorations prévues qui l'intéressent.
/// <list type="bullet">
/// <item>La liste des améliorations est une donnée du catalogue signé : elle change sans nouvelle version de Centre PC.
/// Sans catalogue reçu (hors ligne, réglage coupé), la copie intégrée à l'application est montrée.</item>
/// <item>Seuls des identifiants fixes partent dans les retours (jamais de texte tapé), et seulement avec l'accord aux
/// retours anonymes. Les idées libres se proposent sur GitHub, par l'utilisateur lui-même.</item>
/// </list>
/// </summary>
public static class Evolutions
{
    public static readonly string[] States = { "prevu", "en-cours", "fait" };

    /// <summary>Fonctions qu'on peut désigner comme préférées (identifiant envoyé → clé du texte affiché).</summary>
    public static readonly (string Id, string Key)[] Favorites =
    {
        ("applications", "Opinions.Fav.Apps"),
        ("lanceur", "Opinions.Fav.Launcher"),
        ("bureau", "Opinions.Fav.Desktop"),
        ("documents", "Opinions.Fav.Documents"),
        ("mises-a-jour", "Opinions.Fav.Updates"),
        ("bilan", "Opinions.Fav.Checkup"),
        ("espace", "Opinions.Fav.Space"),
        ("comportement", "Opinions.Fav.Behavior"),
        ("peripheriques", "Opinions.Fav.Devices"),
    };

    /// <summary>
    /// Forum public des idées (catégorie « Ideas » des Discussions GitHub du projet) : l'utilisateur voit les idées déjà
    /// proposées avant d'écrire la sienne, lui-même, s'il le veut.
    /// </summary>
    public const string IdeasUrl = "https://github.com/" + AppUpdater.Owner + "/" + AppUpdater.Repo + "/discussions/categories/ideas";

    private const int MaxItems = 30, MaxTitle = 120, MaxDetail = 500;
    internal static readonly Regex IdRx = new(@"^[a-z0-9][a-z0-9-]{0,39}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex VersionRx = new(@"^\d{1,3}(\.\d{1,4}){0,3}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex LangRx = new(@"^[a-z]{2}(-[A-Z]{2})?$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static bool IsFavorite(string id) => id != null && Favorites.Any(f => f.Id == id);

    /// <summary>
    /// Liste reçue rendue sûre : identifiants valides et uniques, état connu (sinon « prévu »), textes courts et sans
    /// retour chariot, titre français obligatoire, 30 éléments au plus. Tout le reste est écarté.
    /// </summary>
    public static List<EvolutionItem> Clean(IEnumerable<EvolutionItem> items)
    {
        var res = new List<EvolutionItem>();
        var seen = new HashSet<string>();
        static string Short(string v, int max)
        {
            var t = Regex.Replace(v.Trim(), @"\s+", " ", RegexOptions.None, TimeSpan.FromMilliseconds(100));
            return t.Length > max ? t[..max] : t;
        }
        static Dictionary<string, string> Texts(Dictionary<string, string> d, int max) =>
            (d ?? new()).Where(kv => kv.Key != null && LangRx.IsMatch(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                        .Take(20)
                        .ToDictionary(kv => kv.Key, kv => Short(kv.Value, max));
        foreach (var e in items ?? Enumerable.Empty<EvolutionItem>())
        {
            if (e?.Id == null || !IdRx.IsMatch(e.Id) || !seen.Add(e.Id)) continue;
            var titles = Texts(e.Titre, MaxTitle);
            if (!titles.ContainsKey("fr")) continue;
            res.Add(new EvolutionItem
            {
                Id = e.Id,
                Etat = States.Contains(e.Etat) ? e.Etat : "prevu",
                Version = e.Version != null && VersionRx.IsMatch(e.Version) ? e.Version : null,
                Titre = titles,
                Detail = Texts(e.Detail, MaxDetail),
            });
            if (res.Count >= MaxItems) break;
        }
        return res;
    }

    private static List<EvolutionItem> _builtIn;

    /// <summary>Copie intégrée à l'application (Catalogue\catalogue.json au moment de la compilation), déjà fiable.</summary>
    internal static List<EvolutionItem> BuiltIn()
    {
        if (_builtIn != null) return _builtIn;
        try
        {
            using var s = typeof(Evolutions).Assembly.GetManifestResourceStream("catalogue-integre.json");
            var d = s == null ? null : JsonSerializer.Deserialize<CatalogData>(s, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            _builtIn = Clean(d?.Evolutions);
        }
        catch (Exception ex) { Log.Info("Améliorations prévues : copie intégrée illisible : " + ex.Message); _builtIn = new(); }
        return _builtIn;
    }

    /// <summary>Liste à montrer : celle du catalogue reçu s'il en a une, sinon la copie intégrée.</summary>
    public static IReadOnlyList<EvolutionItem> Current =>
        RemoteCatalog.Current?.Evolutions is { Count: > 0 } l ? l : BuiltIn();

    /// <summary>Texte dans la langue de l'interface, sinon en français.</summary>
    public static string Text(Dictionary<string, string> t, string language = null)
    {
        if (t == null || t.Count == 0) return "";
        language ??= Loc.Language;
        return t.TryGetValue(language ?? "", out var v) ? v
             : language?.Length > 2 && t.TryGetValue(language[..2], out v) ? v
             : t.TryGetValue("fr", out v) ? v : t.Values.First();
    }
}
