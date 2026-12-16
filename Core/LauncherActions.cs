using System.Globalization;

namespace CentrePC.Core;

/// <summary>Actions de Centre PC proposées dans la recherche du lanceur, à côté des applications.</summary>
public static class LauncherActions
{
    private static readonly CompareInfo Cmp = CultureInfo.GetCultureInfo("fr-FR").CompareInfo;
    private const CompareOptions CmpOpts = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    /// <summary>Identifiant, libellé, icône, mots qui la font trouver (en plus du libellé).</summary>
    /// <summary>Libellé : clé « Launcher.Action.&lt;id&gt; » ; mots : « Launcher.Action.&lt;id&gt;.Words » (dans la langue affichée).</summary>
    public static (string id, string label, string glyph, string words)[] All =>
        new[]
        {
            ("checkup", "\uE9D9"), ("updates", "\uE895"), ("capture", "\uE722"), ("startup", "\uE7E8"), ("space", "\uEDA2"),
            ("documents", "\uE8B7"), ("desktop", "\uE7F4"), ("devices", "\uE772"), ("settings", "\uE713"),
        }.Select(a => (a.Item1, Loc.T("Launcher.Action." + a.Item1), a.Item2, Loc.T("Launcher.Action." + a.Item1 + ".Words"))).ToArray();

    /// <summary>Actions correspondant à la recherche (tous les mots, sans tenir compte des accents ni de la casse).</summary>
    public static List<(string id, string label, string glyph)> Find(string query)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || words.All(w => w.Length < 2)) return new();
        return All.Where(a => words.All(w => Cmp.IndexOf(a.label + " " + a.words, w, CmpOpts) >= 0))
                      .OrderBy(a => Cmp.IsPrefix(a.label, words[0], CmpOpts) ? 0 : Cmp.IndexOf(a.label, words[0], CmpOpts) >= 0 ? 1 : 2)
                      .Take(3).Select(a => (a.id, a.label, a.glyph)).ToList();
    }
}
