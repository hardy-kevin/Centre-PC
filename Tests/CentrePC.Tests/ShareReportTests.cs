using System.Collections.Generic;
using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

/// <summary>Bilan à partager : utile pour se faire aider, et rien de personnel dedans.</summary>
public class ShareReportTests
{
    private static CheckupReport Sample()
    {
        var r = new CheckupReport { Level = "Rapide", Customer = "Mme Martin", Technician = "Atelier Dupont", Contact = "06 12 34 56 78", Machine = "DESKTOP-K3V1N" };
        r.Inventory.Add(("Système", new List<(string Key, string Value)>
        {
            ("Machine", "DESKTOP-K3V1N · Dell Inc. XPS 13 9310"),
            ("Windows", "Windows 11 Famille 25H2 (build 26200)"),
            ("Installé le", "3 mars 2024"),
            ("Carte mère", "Dell Inc. 0DXP1F")
        }));
        r.Inventory.Add(("Processeur et mémoire", new List<(string Key, string Value)>
        {
            ("Processeur", "11th Gen Intel(R) Core(TM) i7-1185G7 · 4 cœurs, 8 fils"),
            ("Mémoire installée", "16 Go en 2 barrette(s)")
        }));
        r.Inventory.Add(("Disques", new List<(string Key, string Value)> { ("Samsung SSD 980 1TB", "SSD · 1 To · santé : bonne") }));
        r.KeyFigures.Add(("Incidents (30 jours)", "2 écran(s) bleu(s), 0 arrêt(s)"));
        r.Add(DeviceStatus.Warning, "Disques", @"Le dossier C:\Users\Jean\Documents\Factures occupe 40 Go.", "technique", "Faites le tri.");
        r.Add(DeviceStatus.Ok, "Mémoire", "Rien à signaler.", "");
        return r;
    }

    [Fact]
    public void Contient_ce_qui_aide_a_diagnostiquer()
    {
        var text = Sample().ShareText("https://apps.microsoft.com/detail/9PP71HDT2X5S?cid=bilan");
        Assert.Contains("Windows 11 Famille 25H2", text);
        Assert.Contains("Dell Inc. XPS 13 9310", text);
        Assert.Contains("i7-1185G7", text);
        Assert.Contains("Samsung SSD 980 1TB", text);
        Assert.Contains("2 écran(s) bleu(s)", text);
        Assert.Contains("Disques : ", text);
        Assert.Contains("cid=bilan", text);
    }

    [Fact]
    public void Rien_de_personnel()
    {
        var text = Sample().ShareText();
        Assert.DoesNotContain("DESKTOP-K3V1N", text);   // nom du PC
        Assert.DoesNotContain("Martin", text);          // client
        Assert.DoesNotContain("Dupont", text);          // technicien
        Assert.DoesNotContain("06 12", text);           // coordonnées
        Assert.DoesNotContain("Jean", text);            // dossier personnel
        Assert.DoesNotContain("Factures", text);
        Assert.DoesNotContain("Installé le", text);     // seules des lignes choisies de l'inventaire
        Assert.DoesNotContain("technique", text);       // détails techniques internes
    }

    [Fact]
    public void Points_sans_probleme_non_repris()
    {
        var text = Sample().ShareText();
        Assert.DoesNotContain("Rien à signaler", text);
    }
}
