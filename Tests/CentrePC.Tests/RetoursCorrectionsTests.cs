using System;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

/// <summary>Corrections tirées des retours d'expérience (novembre 2026).</summary>
public class RetoursCorrectionsTests
{
    [Fact]
    public void Identifiant_de_paquet_reconnu_seulement_s_il_remplace_le_nom()
    {
        const string aumid = "32739DavidXanatos.UpdateManagerforWindows_abcd1234efgh!App";
        Assert.True(AppScanner.LooksLikePackageId("32739DavidXanatos.UpdateManagerforWindows", aumid));
        // Un vrai nom contenant un point n'est jamais concerné
        Assert.False(AppScanner.LooksLikePackageId("Paint.NET", "dotPDN.PaintDotNet_h55e3w7q8jbva!dotPDN.PaintDotNet"));
        Assert.False(AppScanner.LooksLikePackageId("Update Manager for Windows", aumid));
        Assert.False(AppScanner.LooksLikePackageId("Calculatrice", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"));
    }

    [Theory]
    [InlineData("32739DavidXanatos.UpdateManagerforWindows", "Update Manager for Windows")]
    [InlineData("Microsoft.MixedReality.Portal", "Portal")]
    [InlineData("Contoso.PDFReader", "PDF Reader")]
    public void Identifiant_rendu_lisible(string id, string expected) => Assert.Equal(expected, AppScanner.ReadablePackageName(id));

    [Fact]
    public async Task Liste_des_cartes_reseau_refusee_par_Windows()
    {
        int calls = 0;
        // Windows refuse deux fois (carte qui change d'état), puis répond : la liste est obtenue
        var list = await DeviceHealth.ActiveAdaptersAsync(() =>
        {
            if (++calls < 3) throw new NetworkInformationException(1236);
            return Array.Empty<NetworkInterface>();
        });
        Assert.NotNull(list);
        Assert.Empty(list);
        Assert.Equal(3, calls);
        // Refus persistant : pas de plantage, la liste est simplement indisponible
        Assert.Null(await DeviceHealth.ActiveAdaptersAsync(() => throw new NetworkInformationException(1236)));
    }

    [Fact]
    public void Programme_ouvert_en_exclusivite_ignore_sans_erreur()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "centrepc-test-" + Guid.NewGuid().ToString("N") + ".exe");
        System.IO.File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        try
        {
            // Un autre logiciel tient le fichier sans partage (mise à jour en cours, antivirus) : indice ignoré
            using (new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
                Assert.Null(OnlineClassifier.ReadProgram(path));
            Assert.Equal(new byte[] { 1, 2, 3 }, OnlineClassifier.ReadProgram(path));
            // Programme en cours d'exécution ou ouvert en lecture partagée : lu normalement
            using (new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read))
                Assert.Equal(3, OnlineClassifier.ReadProgram(path).Length);
            Assert.Null(OnlineClassifier.ReadProgram(path + ".absent"));
        }
        finally { System.IO.File.Delete(path); }
    }

    [Theory]
    [InlineData(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Atelier.lnk", true)]
    [InlineData(@"C:\Users\x\Desktop\Site.url", true)]
    [InlineData(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Nouveau logiciel", true)]
    [InlineData(@"C:\Users\x\Desktop\Facture.pdf", false)]
    [InlineData(@"C:\Users\x\Desktop\desktop.ini", false)]
    [InlineData(@"C:\Users\x\Desktop\~lock", false)]
    [InlineData(null, false)]
    public void Changement_qui_peut_modifier_la_liste_des_applications(string path, bool expected) =>
        Assert.Equal(expected, AppScanner.IsAppListChange(path));

    [Theory]
    [InlineData("Microsoft.ScreenSketch_8wekyb3d8bbwe!App", null, "Outils Windows")]
    [InlineData(null, "Microsoft.YourPhone_8wekyb3d8bbwe!App | Microsoft Corporation", "Communication")]
    [InlineData("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", null, "Musique et audio")]
    [InlineData("Contoso.Microsoft.ScreenSketch_abc!App", null, null)]
    [InlineData("Microsoft.ScreenSketchPro_abc!App", null, null)]
    [InlineData(null, null, null)]
    public void Application_integree_a_Windows_reconnue_quelle_que_soit_la_langue(string target, string context, string expected) =>
        Assert.Equal(expected, Settings.InboxPackageCategory(target, context));

    [Fact]
    public void Pc_hors_connexion_pas_une_erreur_de_recherche()
    {
        var dns = new HttpRequestException("Nieznany host. (flathub.org:443)", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostNotFound));
        Assert.True(OnlineClassifier.IsNetworkUnavailable(dns));
        Assert.True(OnlineClassifier.IsNetworkUnavailable(new HttpRequestException(HttpRequestError.NameResolutionError, "DNS")));
        Assert.True(OnlineClassifier.IsNetworkUnavailable(new TaskCanceledException("délai", new TimeoutException())));
        // Vraies erreurs : toujours signalées
        Assert.False(OnlineClassifier.IsNetworkUnavailable(new HttpRequestException("Response status code does not indicate success: 500")));
        Assert.False(OnlineClassifier.IsNetworkUnavailable(new System.Text.Json.JsonException("réponse illisible")));
    }

    [Theory]
    [InlineData("réponse inattendue : Get-WinGetPackage : An error occurred while connecting to the catalog.", true)]
    [InlineData("réponse inattendue : Get-WinGetPackage : An error occurred while searching for packages: InternalError", true)]
    [InlineData("réponse inattendue : Import-Module : le module est introuvable", false)]
    [InlineData(null, false)]
    public void Panne_connue_du_module_winget(string message, bool expected) =>
        Assert.Equal(expected, Updates.IsKnownModuleFailure(message));

    [Fact]
    public void Version_inconnue_de_winget_lue_dans_le_programme()
    {
        static System.Collections.Generic.List<WingetUpdate> List(string version) => new()
        {
            new WingetUpdate { Name = "Battle.net Setup", Id = "Blizzard.BattleNet", Version = version, Available = "2.0.0.4232" }
        };

        // Programme installé plus récent que la version proposée : à jour, pas montré
        var upToDate = List("Unknown");
        Updates.ResolveUnknownVersions(upToDate, _ => "2.40.1.16044");
        Assert.True(upToDate[0].Phantom);
        Assert.Equal("2.40.1.16044", upToDate[0].Version);

        // Programme plus ancien : la mise à jour reste proposée, avec la vraie version
        var old = List("Unknown");
        Updates.ResolveUnknownVersions(old, _ => "1.22.0.12040");
        Assert.False(old[0].Phantom);
        Assert.Equal("1.22.0.12040", old[0].Version);

        // Programme introuvable : rien ne change
        var unknown = List("Unknown");
        Updates.ResolveUnknownVersions(unknown, _ => null);
        Assert.False(unknown[0].Phantom);
        Assert.Equal("Unknown", unknown[0].Version);

        // Version connue de winget : pas de lecture du programme
        var known = List("1.0.0.1");
        Updates.ResolveUnknownVersions(known, _ => throw new InvalidOperationException("ne doit pas être appelé"));
        Assert.Equal("1.0.0.1", known[0].Version);
    }

    [Theory]
    [InlineData("Battle.net Setup", "Battle.net", true)]
    [InlineData("Microsoft Visual Studio Code", "Microsoft Visual Studio Code (User)", false)]
    [InlineData("Git", "Git", true)]
    public void Noms_rapproches_entre_winget_et_Windows(string a, string b, bool same) =>
        Assert.Equal(same, Updates.NormalizeAppName(a) == Updates.NormalizeAppName(b));

    [Theory]
    [InlineData("2.40.1.16044", "2.0.0.4232", 1)]
    [InlineData("26.212.1029.0006", "26.213.1101.0009", -1)]
    [InlineData("1.148.0", "1.148", 0)]
    public void Comparaison_de_versions(string a, string b, int sign) =>
        Assert.Equal(sign, Math.Sign(Updates.CompareVersions(a, b)));

    [Fact]
    public void Erreur_de_tache_en_arriere_plan_rapportee_avec_sa_vraie_cause()
    {
        // Retour du 13 au 16/12 (1.2.21) : « AggregateException » sans pile, impossible à localiser
        Exception inner;
        try { throw new ArgumentNullException("key"); } catch (Exception e) { inner = e; }
        var unwrapped = Feedback.Unwrap(new AggregateException(new AggregateException(inner)));
        Assert.Same(inner, unwrapped);
        Assert.Contains("RetoursCorrectionsTests", inner.StackTrace);
        Assert.Equal(Feedback.ShortStack(inner), Feedback.ShortStack(new AggregateException(inner)));
        // Plusieurs erreurs à la fois : l'ensemble est gardé tel quel
        var many = new AggregateException(new InvalidOperationException(), new ArgumentException());
        Assert.Same(many, Feedback.Unwrap(many));
    }

    [Fact]
    public void Lecture_WMI_annulee_par_Windows_n_est_pas_une_erreur()
    {
        // Retour du 15/12 (1.2.21, Windows 10) : RPC_E_CALL_CANCELED pendant la lecture des périphériques
        Assert.True(DeviceHealth.IsInterruptedRead(new System.Runtime.InteropServices.COMException("annulé", unchecked((int)0x80010002))));
        // Retour du 31/12 (1.2.25, Windows 10) : « Un arrêt système est en cours », toutes les lectures d'un coup
        Assert.True(DeviceHealth.IsInterruptedRead(new System.Runtime.InteropServices.COMException("arrêt", unchecked((int)0x8007045B))));
        Assert.False(DeviceHealth.IsInterruptedRead(new System.Runtime.InteropServices.COMException("autre", unchecked((int)0x80004005))));
        Assert.False(DeviceHealth.IsInterruptedRead(new InvalidOperationException()));
    }

    [Fact]
    public void Erreur_nee_dans_dotnet_rapportee_avec_les_methodes_de_dotnet()
    {
        // Retours du 22 au 25/12 : plantages de l'interface avec une pile vide (aucune méthode de Centre PC traversée)
        Exception ex = null;
        try { System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "absent-" + Guid.NewGuid().ToString("N"))); }
        catch (Exception e) { ex = e; }
        var stack = Feedback.ShortStack(ex);
        Assert.Contains("CentrePC.Tests", stack);   // méthode de Centre PC traversée : elle seule est donnée
        Assert.DoesNotContain("[.NET]", stack);

        var framework = new FrameworkOnly("   at System.IO.FileSystem.Open(String path) in C:\\Users\\Nom\\src\\a.cs:line 3\n   at MS.Internal.Foo.Bar()\n");
        var s2 = Feedback.ShortStack(framework);
        Assert.Equal("[.NET] System.IO.FileSystem.Open < [.NET] MS.Internal.Foo.Bar", s2);
        Assert.DoesNotContain("Users", s2);   // jamais de chemin
    }

    private sealed class FrameworkOnly(string trace) : Exception("x")
    {
        public override string StackTrace => trace;
    }
}
