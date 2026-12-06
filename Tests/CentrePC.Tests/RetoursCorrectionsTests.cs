using System;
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
}
