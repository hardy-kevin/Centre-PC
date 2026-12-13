using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

/// <summary>Noms de lieux : une application « Nantes » ou « Mairie de Brest » dit où vit la personne.</summary>
public class PlaceNamesTests
{
    private static void Lieux() => PlaceNames.UseForTests(new[] { "Nantes", "Brest", "Lyon", "Paris", "Saint-Étienne", "L'Abergement-Clémenciat" });

    [Theory]
    [InlineData("NANTES", true)]
    [InlineData("Mairie de Brest", true)]
    [InlineData("Lyon Métropole", true)]
    [InlineData("Saint Etienne", true)]
    [InlineData("L’Abergement Clémenciat", true)]
    [InlineData("Ville de Nantes - App", false)]   // deux formules à la fois : la règle reste prudente
    [InlineData("Paris Games", false)]             // un lieu dans un nom plus long ne compte pas
    [InlineData("Calculatrice", false)]
    [InlineData("", false)]
    public void Un_nom_de_lieu_est_reconnu(string text, bool place)
    {
        Lieux();
        Assert.Equal(place, PlaceNames.IsPlace(text));
    }

    [Fact]
    public void Un_lieu_n_est_ni_signale_ni_cherche_en_ligne_et_un_editeur_lieu_est_retire()
    {
        Sandbox.Reset();
        Lieux();
        Assert.False(Feedback.IsReportableApp("NANTES", "Exemple", null, packaged: true));
        Assert.False(OnlineClassifier.IsSearchable("Mairie de Brest", @"C:\Program Files\X\x.exe"));
        Assert.Equal("", Feedback.SafePublisher("Ville de Lyon"));
    }
}
