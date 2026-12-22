using System;
using System.Collections.Generic;
using System.Linq;
using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

/// <summary>Ouverture des applications avec Windows (en fenêtre à une place retenue, ou réduites).</summary>
public class OuvertureAuDemarrageTests
{
    [Fact]
    public void Identifiant_stable_d_une_application()
    {
        Assert.Equal("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", AppStartup.KeyOf(new AppItem { Name = "Calculatrice", Aumid = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", FilePath = @"C:\x.lnk" }));
        Assert.Equal(@"C:\Programmes\Outil\outil.exe", AppStartup.KeyOf(new AppItem { Name = "Outil", Target = @"C:\Programmes\Outil\outil.exe", FilePath = @"C:\Outil.lnk" }));
        var list = new List<AppStartupSetting> { new() { Key = @"c:\programmes\outil\OUTIL.exe", Mode = AppStartMode.Minimized } };
        Assert.NotNull(AppStartup.Find(list, new AppItem { Name = "Outil", Target = @"C:\Programmes\Outil\outil.exe" }));
    }

    [Fact]
    public void Application_qui_demarre_deja_d_elle_meme_reconnue()
    {
        var app = new AppItem { Name = "Discord", Target = @"C:\Users\A\AppData\Local\Discord\Update.exe", InstallRoot = @"C:\Users\A\AppData\Local\Discord" };
        var entries = new List<StartupEntry>
        {
            new() { Key = "Discord", Exe = @"C:\Users\A\AppData\Local\Discord\Update.exe", Enabled = true },
            new() { Key = "Autre", Exe = @"C:\Users\A\AppData\Local\DiscordPTB\Update.exe", Enabled = true },   // nom voisin : pas la même
            new() { Key = "Sans", Exe = null, Enabled = true },
        };
        var own = AppStartup.OwnEntries(app, entries);
        Assert.Equal("Discord", Assert.Single(own).Key);
    }

    [Fact]
    public void Fenetre_d_une_application_lancee_par_un_lanceur_reconnue()
    {
        // Raccourci vers le lanceur (Update.exe), fenêtre ouverte par le vrai programme rangé à côté
        var app = new AppItem { Name = "Claude", Target = @"C:\Users\A\AppData\Local\AnthropicClaude\Update.exe" };
        Assert.True(AppStartup.MatchesPath(@"C:\Users\A\AppData\Local\AnthropicClaude\app-1.2.3\claude.exe", app));
        Assert.False(AppStartup.MatchesPath(@"C:\Users\A\AppData\Local\Autre\autre.exe", app));
        // Programme rangé directement dans un dossier commun : le dossier commun n'est pas pris pour celui de l'application
        var shared = new AppItem { Name = "Outil", Target = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\outil.exe" };
        Assert.False(AppStartup.MatchesPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\Autre\autre.exe", shared));
    }

    [Theory]
    [InlineData(@"""C:\Program Files (x86)\Steam\steam.exe"" -silent", OwnStartStyle.Tray)]
    [InlineData(@"C:\Users\A\AppData\Local\Discord\Update.exe --processStart Discord.exe --process-start-args --start-minimized", OwnStartStyle.Minimized)]
    [InlineData(@"""C:\Program Files\Microsoft OneDrive\OneDrive.exe"" /background", OwnStartStyle.Tray)]
    [InlineData(@"""C:\Outils\outil.exe"" /min", OwnStartStyle.Minimized)]
    [InlineData(@"""C:\Jeux\minecraft-launcher.exe""", OwnStartStyle.Unknown)]               // « min » dans le nom : rien
    [InlineData(@"""C:\Outils\outil.exe"" --minecraft-mode", OwnStartStyle.Unknown)]
    public void Facon_de_s_ouvrir_lue_dans_la_ligne_de_commande(string command, OwnStartStyle expected) =>
        Assert.Equal(expected, StartupPrograms.StyleOf(command));

    [Fact]
    public void Demarrage_d_une_application_du_Store_rattache_a_son_paquet()
    {
        var app = new AppItem { Name = "Spotify", Aumid = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify" };
        var entries = new List<StartupEntry>
        {
            new() { Key = "SpotifyStartupTask", PackageFamily = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0", Enabled = true },
            new() { Key = "Autre", PackageFamily = "SpotifyAB.SpotifyMusicBeta_zpdnekdrzrea0", Enabled = true },
        };
        Assert.Equal("SpotifyStartupTask", Assert.Single(AppStartup.OwnEntries(app, entries)).Key);
    }
}
