using System.Collections.Generic;
using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

/// <summary>
/// RGPD : identifiants techniques retirés des erreurs, logiciels sensibles jamais cités ni cherchés en ligne,
/// effacement de ce qui a été envoyé quand l'accord est retiré, durées de conservation, recherche en ligne au choix.
/// </summary>
public class PrivacyTests
{
    [Theory]
    [InlineData("Hôte 192.168.1.20:443 injoignable", "Hôte %IP%:443 injoignable")]
    [InlineData("Adresse locale 127.0.0.1 refusée", "Adresse locale 127.0.0.1 refusée")]
    [InlineData("Build 10.0.26100.1 inconnu", "Build 10.0.26100.1 inconnu")]
    [InlineData("Passerelle 2001:0db8:85a3:0000:0000:8a2e:0370:7334", "Passerelle %IP%")]
    [InlineData("Lien fe80::1ff:fe23:4567:890a", "Lien %IP%")]
    [InlineData("Arrêt à 12:30:45", "Arrêt à 12:30:45")]
    [InlineData(@"HKEY_USERS\S-1-5-21-123456789-1234567890-123456789-1001\Software", @"HKEY_USERS\%SID%\Software")]
    [InlineData("Volume{3f2504e0-4f89-11d3-9a0c-0305e82c3301} absent", "Volume%GUID% absent")]
    [InlineData("Carte 00-1A-2B-3C-4D-5E", "Carte %MAC%")]
    [InlineData("GET https://api.github.com/repos/a/b?token=abc échoue", "GET https://api.github.com/… échoue")]
    [InlineData("Site https://example.com joignable", "Site https://example.com joignable")]
    public void Les_identifiants_techniques_sont_retires(string text, string expected)
        => Assert.Equal(expected, Feedback.MaskIdentifiers(text));

    [Theory]
    [InlineData("Appelez le +33 6 12 34 56 78 ou le 06.12.34.56.78", "Appelez le %TELEPHONE% ou le %TELEPHONE%")]
    [InlineData("US: +1 (555) 123-4567", "US: %TELEPHONE%")]
    [InlineData("IBAN FR76 3000 6000 0112 3456 7890 189 refusé", "IBAN %IBAN% refusé")]
    [InlineData("Carte 4111 1111 1111 1111 invalide", "Carte %CARTE% invalide")]
    [InlineData("Carte 4970 1012 3456 7890 invalide", "Carte %NUMERO% invalide")]
    [InlineData("NIR 1 85 05 78 006 084 36", "NIR %NIR%")]
    [InlineData("Livraison au 12 rue de la Paix, Paris", "Livraison au %ADRESSE%, Paris")]
    [InlineData("Ship to 221B Baker Street London", "Ship to %ADRESSE% London")]
    [InlineData("Ship to 10 Downing Street", "Ship to %ADRESSE%")]
    [InlineData("Lieferung: Hauptstraße 3", "Lieferung: %ADRESSE%")]
    [InlineData("Indirizzo Via Roma 10, Milano", "Indirizzo %ADRESSE%, Milano")]
    [InlineData("Kunde 12345678901234 unbekannt", "Kunde %NUMERO% unbekannt")]
    // Ce qui doit rester : codes d'erreur, dates, heures, versions, mises à jour de Windows, textes ordinaires
    [InlineData("HRESULT -2147024891 (0x80070005)", "HRESULT -2147024891 (0x80070005)")]
    [InlineData("Le 2026-12-11 à 12:30:45, build 10.0.26100.1", "Le 2026-12-11 à 12:30:45, build 10.0.26100.1")]
    [InlineData("2 places restantes", "2 places restantes")]
    [InlineData("KB5034441 a échoué", "KB5034441 a échoué")]
    [InlineData("Version 1.2.17 ; code 404", "Version 1.2.17 ; code 404")]
    [InlineData("Step 3 Way Forward", "Step 3 Way Forward")]
    public void Les_numeros_et_adresses_personnels_sont_retires(string text, string expected)
        => Assert.Equal(expected, Feedback.MaskIdentifiers(text));

    [Fact]
    public void Un_nom_de_logiciel_avec_un_numero_personnel_n_est_ni_signale_ni_cherche()
    {
        Sandbox.Reset();
        Assert.False(Feedback.IsReportableApp("Contact 06 12 34 56 78", "Exemple", null, packaged: true));
        Assert.False(OnlineClassifier.IsSearchable("Contact 06 12 34 56 78", @"C:\Program Files\X\x.exe"));
    }

    [Fact]
    public void Un_chemin_ecrit_avec_des_barres_obliques_est_nettoye()
    {
        var t = Feedback.Clean("Accès refusé : C:/Users/Lea/Documents/journal intime.docx", @"C:\Users\Lea", "Lea", "PC-SALON");
        Assert.DoesNotContain("journal", t);
        Assert.DoesNotContain("Lea", t);
        var u = Feedback.Clean("Introuvable : file:///D:/Perso/Lettre.txt", @"C:\Users\Lea", "Lea", "PC-SALON");
        Assert.DoesNotContain("Lettre", u);
        Assert.DoesNotContain("Perso", u);
    }

    [Theory]
    [InlineData("MyBible", true)]
    [InlineData("Muslim Pro", true)]
    [InlineData("Grindr", true)]
    [InlineData("Suivi Diabète", true)]
    [InlineData("Psychology Today", true)]
    [InlineData("PSY", true)]
    [InlineData("Schwangerschafts-App", true)]
    [InlineData("Mi Embarazo", true)]
    [InlineData("La Sacra Bibbia", true)]
    [InlineData("Igreja Online", true)]
    [InlineData("Gewerkschaft Info", true)]
    [InlineData("Kalkulator", false)]
    [InlineData("Pogoda", false)]
    [InlineData("Calcolatrice", false)]
    [InlineData("Sex Education", true)]
    [InlineData("Visual Studio Code", false)]
    [InlineData("Updating Tool", false)]
    [InlineData("Essex Maps", false)]
    [InlineData("Steam", false)]
    [InlineData("", false)]
    public void Les_logiciels_sensibles_sont_reconnus(string name, bool sensitive)
        => Assert.Equal(sensitive, Feedback.IsSensitiveName(name));

    [Fact]
    public void Un_logiciel_sensible_n_est_jamais_signale()
    {
        Sandbox.Reset();
        Assert.False(Feedback.IsReportableApp("Muslim Pro", "Bitsmedia", null, packaged: true));
        Assert.False(Feedback.IsReportableApp("Lecteur", "Église adventiste", null, packaged: true));
    }

    [Theory]
    [InlineData("MyBible", @"C:\Program Files\MyBible\mybible.exe", false)]
    [InlineData("contact@exemple.fr", @"C:\Program Files\X\x.exe", false)]
    [InlineData("Facture électricité", @"C:\Users\Lea\Documents\facture.pdf", false)]
    [InlineData("Notepad++", @"C:\Program Files\Notepad++\notepad++.exe", true)]
    public void La_recherche_en_ligne_ecarte_ce_qui_peut_etre_personnel(string name, string target, bool searchable)
    {
        Sandbox.Reset();
        Assert.Equal(searchable, OnlineClassifier.IsSearchable(name, target));
    }

    [Fact]
    public void Retirer_l_accord_prepare_l_effacement_de_tous_les_identifiants_des_trois_derniers_mois()
    {
        Sandbox.Reset();
        Feedback.SetConsent(true);
        var ids = new List<string>();
        foreach (var month in new[] { 8, 9, 10, 11, 12 }) ids.Add(Feedback.InstallId(new DateTime(2026, month, 2)));
        Assert.Equal(3, Settings.Current.FeedbackPastIds.Count);   // la durée de conservation, pas plus

        Feedback.SetConsent(false);
        Assert.Null(Settings.Current.FeedbackInstallId);
        Assert.Empty(Settings.Current.FeedbackPastIds);
        Assert.Equal(new[] { ids[4], ids[1], ids[2], ids[3] }.OrderBy(i => i), Settings.Current.FeedbackEraseIds.OrderBy(i => i));
        Assert.DoesNotContain(ids[0], Settings.Current.FeedbackEraseIds);   // plus de 90 jours : déjà effacé par le service
        Settings.Current.FeedbackEraseIds.Clear();
    }

    [Fact]
    public void Un_retour_jamais_envoye_est_oublie_apres_90_jours()
    {
        var now = new DateTime(2026, 12, 11);
        var events = new[]
        {
            new FeedbackEvent { Type = "erreur", Jour = "2026-12-10" },
            new FeedbackEvent { Type = "erreur", Jour = "2026-09-12" },
            new FeedbackEvent { Type = "erreur", Jour = "2026-09-11" },
        };
        var kept = Feedback.Fresh(events, now);
        Assert.Equal(new[] { "2026-12-10", "2026-09-12" }, kept.Select(e => e.Jour));
    }

    [Fact]
    public void Le_journal_ne_garde_rien_plus_de_90_jours()
    {
        var path = Path.Combine(Sandbox.Root, "journal-test.log");
        File.WriteAllLines(path, new[]
        {
            "2026-08-01 10:00:00 [ERREUR] ancien",
            "   à CentrePC.Exemple()",
            "2026-12-01 10:00:00 [INFO] récent",
            "   suite du récent",
        });
        Log.Prune(path, new DateTime(2026, 9, 12));
        Assert.Equal(new[] { "2026-12-01 10:00:00 [INFO] récent", "   suite du récent" }, File.ReadAllLines(path));
        File.Delete(path);
    }

    [Fact]
    public void La_recherche_en_ligne_automatique_demande_une_reponse_explicite()
    {
        Sandbox.Reset();
        Assert.True(Settings.Current.AutoOnline);         // valeur proposée si l'utilisateur dit oui
        Assert.False(Settings.Current.OnlineAllowed);     // mais rien ne part tant qu'il n'a pas répondu
        Settings.Current.OnlineAsked = true;
        Assert.True(Settings.Current.OnlineAllowed);
        Settings.Current.AutoOnline = false;
        Assert.False(Settings.Current.OnlineAllowed);
    }

    [Theory]
    [InlineData(new[] { "FR" }, true)]
    [InlineData(new[] { "FR", "BE" }, true)]
    [InlineData(new[] { "CH", "CA" }, true)]
    [InlineData(new[] { "US" }, false)]
    [InlineData(new[] { "fr", "RE" }, true)]           // La Réunion, casse indifférente
    [InlineData(new[] { "IV", "FR" }, true)]           // culture invariante ignorée
    [InlineData(new[] { "FR", "001" }, true)]          // code numérique de région du monde ignoré
    [InlineData(new[] { "GB" }, false)]
    [InlineData(new[] { "CN" }, false)]
    [InlineData(new[] { "FR", "RU" }, false)]          // format français, pays non couvert
    [InlineData(new[] { "TR" }, false)]
    [InlineData(new[] { "KZ" }, false)]
    [InlineData(new[] { "EG" }, false)]
    [InlineData(new[] { "SA" }, false)]
    [InlineData(new[] { "VN" }, false)]
    [InlineData(new[] { "RS" }, false)]
    [InlineData(new[] { "MA" }, false)]
    [InlineData(new[] { "BR" }, false)]
    [InlineData(new[] { "BM", "KY", "CA" }, true)]
    [InlineData(new[] { "JM" }, false)]
    [InlineData(new[] { "GH" }, false)]
    [InlineData(new[] { "HK" }, false)]
    [InlineData(new[] { "QA" }, false)]
    [InlineData(new[] { "KR" }, false)]
    [InlineData(new[] { "IN" }, false)]
    [InlineData(new[] { "JP" }, false)]
    [InlineData(new[] { "SG" }, false)]
    [InlineData(new[] { "PE" }, false)]
    [InlineData(new[] { "BD" }, false)]                // pays non vérifié
    [InlineData(new string[0], false)]                 // pays illisible : pas de retours
    public void Pays_ou_les_retours_ne_sont_pas_proposes(string[] regions, bool allowed)
        => Assert.Equal(allowed, Feedback.RegionAllowed(regions));

    [Fact]
    public void Dans_un_pays_exclu_l_accord_est_retire_et_l_effacement_demande()
    {
        Sandbox.Reset();
        try
        {
            Feedback.SetConsent(true);
            Feedback.InstallId(DateTime.Now);                  // un identifiant existe : des retours ont pu partir
            Feedback.RecordError("Test", new InvalidOperationException("essai"));
            Assert.True(Feedback.Enabled);
            Feedback.RegionsForTests = new[] { "FR", "CN" };
            Assert.False(Feedback.Available);
            Assert.False(Feedback.Enabled);                   // plus rien n'est enregistré ni envoyé
            Assert.True(Feedback.EnforceRegion());
            Assert.False(Settings.Current.FeedbackConsent);
            Assert.Empty(Feedback.Queue());
            Assert.NotEmpty(Settings.Current.FeedbackEraseIds);   // ce qui avait été envoyé sera effacé
            Assert.False(Feedback.EnforceRegion());               // une seule fois
        }
        finally { Feedback.RegionsForTests = null; Sandbox.Reset(); }
    }
}
