using System.Text.Json;
using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

// =====================================================================================
//  Mêmes règles dans l'application et dans le service des retours : les cas de
//  Tests/filtres-communs.json sont vérifiés ici et par Outils/verifier-filtres.mjs
// =====================================================================================
public class FiltresCommunsTests
{
    private static JsonElement Cas()
    {
        using var s = typeof(FiltresCommunsTests).Assembly.GetManifestResourceStream("filtres-communs.json");
        Assert.NotNull(s);
        using var doc = JsonDocument.Parse(s);
        var root = doc.RootElement.Clone();
        Sandbox.Reset();
        var l = root.GetProperty("listes");
        string[] Liste(string nom) => l.GetProperty(nom).EnumerateArray().Select(e => e.GetString()).ToArray();
        PersonNames.UseForTests(Liste("prenoms"), Liste("noms"), Liste("editeurs"));
        PlaceNames.UseForTests(Liste("lieux"));
        return root;
    }

    private static IEnumerable<(string texte, JsonElement attendu)> Lignes(JsonElement root, string nom) =>
        root.GetProperty(nom).EnumerateArray().Select(e => (e[0].GetString(), e[1]));

    [Fact]
    public void Applications_comme_le_service()
    {
        var root = Cas();
        var ecarts = Lignes(root, "application")
            .Where(c => Feedback.IsReportableApp(c.texte, "", null, true) == c.attendu.GetBoolean())
            .Select(c => $"« {c.texte} » : attendu {(c.attendu.GetBoolean() ? "retirée" : "gardée")}").ToList();
        Assert.True(ecarts.Count == 0, string.Join("\n", ecarts));
    }

    [Fact]
    public void Editeurs_comme_le_service()
    {
        var root = Cas();
        var ecarts = Lignes(root, "editeur")
            .Where(c => (Feedback.SafePublisher(c.texte) == "") != c.attendu.GetBoolean())
            .Select(c => $"« {c.texte} » : attendu {(c.attendu.GetBoolean() ? "vidé" : "gardé")}").ToList();
        Assert.True(ecarts.Count == 0, string.Join("\n", ecarts));
    }

    [Fact]
    public void Messages_d_erreur_comme_le_service()
    {
        var root = Cas();
        var ecarts = Lignes(root, "erreur")
            .Select(c => (c.texte, attendu: c.attendu.GetString(), obtenu: Feedback.Clean(c.texte, "", "", "")))
            .Where(c => c.obtenu != c.attendu)
            .Select(c => $"« {c.texte} » : attendu « {c.attendu} », obtenu « {c.obtenu} »").ToList();
        Assert.True(ecarts.Count == 0, string.Join("\n", ecarts));
    }
}
