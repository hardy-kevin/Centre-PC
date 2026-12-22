using System;
using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

/// <summary>Version anglaise : documents et noms de fichiers anglais reconnus, sans changer le comportement en français.</summary>
public class AnglaisTests
{
    [Theory]
    [InlineData("Invoice 2024-03 Amazon.pdf", @"Administratif\Factures")]
    [InlineData("Bank statement March.pdf", @"Administratif\Banque")]
    [InlineData("Payslip September.pdf", @"Administratif\Emploi et salaires")]
    [InlineData("Tenancy agreement.pdf", @"Administratif\Logement")]
    [InlineData("Driver's license scan.pdf", @"Administratif\Identité")]
    [InlineData("Birth certificate.pdf", @"Administratif\Identité")]
    [InlineData("Tax return 2023.pdf", @"Administratif\Impôts")]
    [InlineData("Lab results.pdf", @"Administratif\Santé")]
    [InlineData("Vehicle registration.pdf", @"Administratif\Véhicule")]
    [InlineData("Booking confirmation Rome.pdf", "Voyages")]
    [InlineData("Car insurance renewal.pdf", @"Administratif\Véhicule")]
    [InlineData("Lecture notes week 3.docx", "Études et formations")]
    // Le français reste reconnu comme avant
    [InlineData("Facture EDF mars.pdf", @"Administratif\Factures")]
    [InlineData("Avis d'imposition 2024.pdf", @"Administratif\Impôts")]
    public void Noms_anglais_et_francais_reconnus(string file, string folder) =>
        Assert.Equal(folder, DocPlanner.RulePathFor(file));

    [Theory]
    // Prénoms ou numéros : pas de faux papiers administratifs
    [InlineData("Bill and Ted.jpg")]
    [InlineData("IMG 1099.jpg")]
    [InlineData("Isa birthday.jpg")]
    public void Pas_de_faux_positif(string file) =>
        Assert.NotEqual(@"Administratif\Factures", DocPlanner.RulePathFor(file) ?? "");

    [Fact]
    public void Facture_anglaise_type_organisme_et_date()
    {
        var s = DocNaming.Suggest("INVOICE\nAmazon EU S.a r.l.\nInvoice date: March 12, 2024\nTotal: 59.99");
        Assert.NotNull(s);
        Assert.Equal("Facture", s.Type);        // identifiant stable (retours, plan de rangement)
        Assert.Equal("Amazon", s.Issuer);
        Assert.Equal("2024-03-12", s.Date);
    }

    [Fact]
    public void Bulletin_anglais_au_mois()
    {
        var s = DocNaming.Suggest("Payslip\nHSBC UK\nPay period: September 2023\nNet pay 2,345.00");
        Assert.NotNull(s);
        Assert.Equal("Bulletin de paie", s.Type);
        Assert.Equal("HSBC", s.Issuer);
        Assert.Equal("2023-09", s.Date);
    }

    [Fact]
    public void Date_anglaise_jour_avant_le_mois()
    {
        var s = DocNaming.Suggest("Tenancy agreement\nDated 5th April 2022");
        Assert.Equal("Bail", s.Type);
        Assert.Equal("2022-04-05", s.Date);
    }

    [Fact]
    public void Dates_en_chiffres_selon_la_region()
    {
        try
        {
            DocNaming.MonthFirst = true;    // région des États-Unis
            Assert.Equal("2024-03-12", DocNaming.Suggest("Invoice\nDate: 03/12/2024").Date);
            Assert.Equal("2024-03-13", DocNaming.Suggest("Invoice\nDate: 13/03/2024").Date);   // 13 ne peut être qu'un jour
            Assert.Equal("2024-12-03", DocNaming.Suggest("Facture\nDate : 03/12/2024").Date);  // document français : jour d'abord
            Assert.Equal("2024-01-02", DocNaming.Suggest("Amazon\nFacture\nBon de commande n° 405-1234 du 02/01/2024").Date);
            DocNaming.MonthFirst = false;   // France, Royaume-Uni
            Assert.Equal("2024-12-03", DocNaming.Suggest("Facture\nDate : 03/12/2024").Date);
            Assert.Equal("2024-03-12", DocNaming.Suggest("Invoice\nDate: 12/03/2024").Date);
        }
        finally { DocNaming.MonthFirst = null; }
    }

    [Fact]
    public void Facture_francaise_inchangee()
    {
        var s = DocNaming.Suggest("FACTURE\nEDF\nFait à Lyon, le 12 mars 2024");
        Assert.Equal("Facture", s.Type);
        Assert.Equal("EDF", s.Issuer);
        Assert.Equal("2024-03-12", s.Date);
    }

    [Fact]
    public void Libelles_anglais_des_types()
    {
        var en = Loc.Texts("en");
        Assert.Equal("Invoice", en["DocNaming.Type26"]);
        Assert.Equal("Payslip", en["DocNaming.Type3"]);
        Assert.Equal("Inconnu", DocNaming.TypeLabel("Inconnu"));   // type hors liste : laissé tel quel
    }
}
