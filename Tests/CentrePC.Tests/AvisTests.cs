using System.Text.Json;
using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

// =====================================================================================
//  « Votre avis » : des identifiants fixes seulement, une liste d'améliorations sûre
// =====================================================================================
public class AvisTests
{
    private static EvolutionItem Item(string id, string fr = "Titre", string etat = "prevu") =>
        new() { Id = id, Etat = etat, Titre = new() { ["fr"] = fr, ["en"] = "Title" }, Detail = new() { ["fr"] = "Détail" } };

    [Fact]
    public void Liste_recue_rendue_sure()
    {
        var longText = new string('a', 900);
        var list = Evolutions.Clean(new[]
        {
            Item("recherche-fichiers"),
            Item("recherche-fichiers"),                 // en double
            Item("Avec Majuscule"),                      // identifiant invalide
            Item("../etc"),
            new EvolutionItem { Id = "sans-francais", Titre = new() { ["en"] = "Only English" } },   // pas de titre français
            Item("etat-inconnu", etat: "bientot"),
            new EvolutionItem { Id = "texte-long", Titre = new() { ["fr"] = "Titre\r\n  sur   deux lignes" }, Detail = new() { ["fr"] = longText, ["zz-ZZZ"] = "langue invalide" } },
            null,
        });
        Assert.Equal(new[] { "recherche-fichiers", "etat-inconnu", "texte-long" }, list.Select(e => e.Id));
        Assert.Equal("prevu", list[1].Etat);
        Assert.Equal("Titre sur deux lignes", list[2].Titre["fr"]);
        Assert.Equal(500, list[2].Detail["fr"].Length);
        Assert.False(list[2].Detail.ContainsKey("zz-ZZZ"));
        Assert.Equal(30, Evolutions.Clean(Enumerable.Range(0, 50).Select(i => Item("idee-" + i))).Count);
    }

    [Fact]
    public void Liste_integree_valide_dans_les_deux_langues()
    {
        var builtIn = Evolutions.BuiltIn();
        Assert.NotEmpty(builtIn);
        foreach (var e in builtIn)
        {
            Assert.Matches("^[a-z0-9][a-z0-9-]{0,39}$", e.Id);
            Assert.False(string.IsNullOrWhiteSpace(Evolutions.Text(e.Titre, "fr")));
            Assert.True(e.Titre.ContainsKey("en"), e.Id + " : titre anglais manquant");
            Assert.True(e.Detail.ContainsKey("fr") && e.Detail.ContainsKey("en"), e.Id + " : détail manquant");
        }
        // Un ancien Centre PC lit le même catalogue sans erreur : la liste n'y est qu'un champ de plus
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Catalogue", "catalogue.json");
        if (File.Exists(path))
        {
            var d = JsonSerializer.Deserialize<CatalogData>(File.ReadAllBytes(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            Assert.True(d.Version > 0);
            Assert.Equal(builtIn.Count, Evolutions.Clean(d.Evolutions).Count);
        }
    }

    [Fact]
    public void Texte_dans_la_langue_sinon_en_francais()
    {
        var t = new Dictionary<string, string> { ["fr"] = "Bonjour", ["en"] = "Hello" };
        Assert.Equal("Hello", Evolutions.Text(t, "en"));
        Assert.Equal("Hello", Evolutions.Text(t, "en-GB"));
        Assert.Equal("Bonjour", Evolutions.Text(t, "de"));
        Assert.Equal("", Evolutions.Text(new(), "fr"));
    }

    [Fact]
    public void Seuls_des_identifiants_connus_partent()
    {
        Sandbox.Reset();
        Feedback.SetConsent(true);
        Feedback.RecordFavorite("bureau");
        Feedback.RecordFavorite("Mon logiciel à moi");   // inconnu : rien
        Feedback.RecordInterest("recherche-fichiers", true);
        Feedback.RecordInterest("Idée de Léa Martin", true);   // pas un identifiant : rien
        var q = Feedback.Queue();
        Assert.Equal("bureau", q.Single(e => e.Type == "avis").Donnees["prefere"]);
        var vote = q.Single(e => e.Type == "vote");
        Assert.Equal("recherche-fichiers", vote.Donnees["evolution"]);
        Assert.Equal("oui", vote.Donnees["interet"]);
        Assert.DoesNotContain(q, e => string.Join(" ", e.Donnees.Values).Contains("Léa"));
    }

    [Fact]
    public void Sans_accord_rien_ne_part_et_l_avis_est_renvoye_chaque_mois()
    {
        Sandbox.Reset();
        Settings.Current.OpinionFavorite = "bilan";
        Settings.Current.OpinionInterests = new() { Evolutions.BuiltIn()[0].Id, "retiree-de-la-liste" };
        Feedback.RefreshOpinions(new DateTime(2027, 1, 5));
        Assert.Empty(Feedback.Queue());   // pas d'accord : rien

        Feedback.SetConsent(true);
        Feedback.RefreshOpinions(new DateTime(2027, 1, 5));
        var q = Feedback.Queue();
        Assert.Single(q, e => e.Type == "avis");
        Assert.Single(q, e => e.Type == "vote");   // l'amélioration retirée de la liste ne compte plus
        Feedback.RefreshOpinions(new DateTime(2027, 1, 20));
        Assert.Equal(2, Feedback.Queue().Count(e => e.Type is "avis" or "vote"));   // une fois par mois seulement
        Assert.Equal("2027-01", Settings.Current.OpinionSentMonth);
    }
}
