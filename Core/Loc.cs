using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CentrePC.Core;

/// <summary>
/// Textes de l'interface, par langue : Langues\fr.json (référence) et une traduction par fichier (Langues\en.json…),
/// intégrés à l'exe. Une clé stable par texte (« Welcome.Intro.Title ») ; une phrase entière par clé, avec {0}, {1}.
/// Langue : réglage de l'utilisateur, sinon celle de Windows si elle est complète, sinon l'anglais s'il est complet,
/// sinon le français. Texte absent d'une traduction : le français s'affiche (jamais un vide).
/// Pseudo-langue « qps » (essais) : le français transformé et allongé, pour repérer les textes oubliés et les débordements.
/// </summary>
public static class Loc
{
    public const string Reference = "fr";
    public const string PseudoCode = "qps";

    /// <summary>Langues complètes, choisies automatiquement selon Windows. Une langue n'y entre qu'une fois traduite à 100 %.</summary>
    public static readonly string[] Shipped = { "fr", "en" };

    /// <summary>Langues présentes, même incomplètes : seulement sur demande (essais, photographie des écrans).</summary>
    public static readonly string[] Available = { "fr", "en" };

    private static Dictionary<string, string> _reference;
    private static Dictionary<string, string> _current;

    public static string Language { get; private set; } = Reference;
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>Langue choisie au démarrage : « sessionOverride » (photographie des écrans) passe avant le réglage, sans être enregistré.</summary>
    public static void Init(string setting, string sessionOverride = null) =>
        Use(Choose(string.IsNullOrWhiteSpace(sessionOverride) ? setting : sessionOverride, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName));

    public static string Choose(string setting, string windowsLanguage)
    {
        var s = (setting ?? "").Trim().ToLowerInvariant();
        if (s == PseudoCode || Available.Contains(s)) return s;
        var w = (windowsLanguage ?? "").Trim().ToLowerInvariant();
        if (Shipped.Contains(w)) return w;
        return Shipped.Contains("en") ? "en" : Reference;
    }

    public static void Use(string language)
    {
        _reference = Load(Reference);
        Language = language == PseudoCode || Available.Contains(language) ? language : Reference;
        _current = Language is Reference or PseudoCode ? _reference : Load(Language);
        Culture = Language switch
        {
            "en" => CultureInfo.GetCultureInfo("en-US"),
            Reference or PseudoCode => CultureInfo.GetCultureInfo("fr-FR"),
            _ => CultureInfo.GetCultureInfo(Language)
        };
    }

    /// <summary>Texte de la clé dans la langue choisie (français à défaut ; clé entre crochets si elle n'existe pas).</summary>
    public static string T(string key)
    {
        if (_reference == null) Use(Language);
        if (string.IsNullOrEmpty(key)) return "";
        if (Language == PseudoCode)
            return _reference.TryGetValue(key, out var r) ? Pseudo(r) : "⟦" + key + "⟧";
        if (_current.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v)) return v;
        return _reference.TryGetValue(key, out var f) ? f : "⟦" + key + "⟧";
    }

    /// <summary>Texte avec valeurs ({0}, {1:d MMMM yyyy}…), formatées selon la langue choisie.</summary>
    public static string F(string key, params object[] args)
    {
        var text = T(key);
        try { return string.Format(Culture, text, args); }
        catch (FormatException) { return text; }
    }

    /// <summary>Singulier ou pluriel : clés « key.One » et « key.Other » (en français, 0 et 1 sont au singulier).</summary>
    public static string Plural(string key, long n, params object[] args)
    {
        return F(key + (IsOne(Language, n) ? ".One" : ".Other"), new object[] { n }.Concat(args).ToArray());
    }

    /// <summary>États des étapes de mise à jour (codes internes en français, écrits aussi par Scripts\maj.ps1) → texte affiché.</summary>
    private static readonly Dictionary<string, string> StatusKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["OK"] = "Status.Ok", ["À jour"] = "Status.UpToDate", ["ERREUR"] = "Status.Error", ["Échec"] = "Status.Failed",
        ["PARTIEL"] = "Status.Partial", ["À VÉRIFIER"] = "Status.ToCheck", ["À faire"] = "Status.ToDo", ["En cours"] = "Status.InProgress",
        ["IGNORÉ"] = "Status.Skipped", ["Reporté"] = "Status.Postponed", ["En attente"] = "Status.Waiting",
    };

    public static string Status(string code) => code != null && StatusKeys.TryGetValue(code, out var k) ? T(k) : code ?? "";

    public static bool IsOne(string language, long n) => language is Reference or PseudoCode ? n is 0 or 1 : n == 1;

    private static readonly Dictionary<string, IReadOnlyDictionary<string, string>> _cache = new();

    /// <summary>Textes d'une langue, lus une seule fois (lecture seule).</summary>
    public static IReadOnlyDictionary<string, string> Texts(string language)
    {
        lock (_cache)
        {
            if (!_cache.TryGetValue(language, out var t)) _cache[language] = t = Load(language);
            return t;
        }
    }

    public static Dictionary<string, string> Load(string language)
    {
        try
        {
            using var s = typeof(Loc).Assembly.GetManifestResourceStream($"langue-{language}.json");
            if (s == null) return new();
            return JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? new();
        }
        catch (Exception ex)
        {
            Log.Error("Langue " + language, ex);
            return new();
        }
    }

    private static readonly Regex Placeholder = new(@"\{\d+(?::[^}]*)?\}", RegexOptions.Compiled);

    /// <summary>Emplacements {0}, {1:…} d'un texte (pour vérifier qu'une traduction garde les mêmes).</summary>
    public static IEnumerable<string> Placeholders(string text) =>
        Placeholder.Matches(text ?? "").Select(m => Regex.Replace(m.Value, @":.*\}$", "}")).OrderBy(x => x, StringComparer.Ordinal);

    private const string Plain = "aeiouyceAEIOUYCEnN";
    private const string Accented = "áéíóüýçëÅÉÎÓÜÝÇÊñÑ";

    /// <summary>Pseudo-langue : lettres accentuées, texte allongé d'environ 40 %, entre crochets ; les emplacements {0} sont gardés.</summary>
    public static string Pseudo(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var sb = new StringBuilder("[");
        int last = 0;
        foreach (Match m in Placeholder.Matches(text))
        {
            AppendPseudo(sb, text[last..m.Index]);
            sb.Append(m.Value);
            last = m.Index + m.Length;
        }
        AppendPseudo(sb, text[last..]);
        sb.Append(' ').Append(new string('·', Math.Max(2, text.Length * 2 / 5))).Append(']');
        return sb.ToString();
    }

    private static void AppendPseudo(StringBuilder sb, string part)
    {
        foreach (var c in part)
        {
            int i = Plain.IndexOf(c);
            sb.Append(i >= 0 ? Accented[i] : c);
        }
    }
}
