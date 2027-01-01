using System;
using System.IO;
using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

/// <summary>Jeux Steam retrouvés dans les bibliothèques (même sans entrée dans les applications de Windows).</summary>
public class SteamLibraryTests
{
    [Fact]
    public void Bibliotheques_lues_dans_libraryfolders()
    {
        var vdf = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t}\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\"D:\\\\SteamLibrary\"\n\t}\n}";
        Assert.Equal(new[] { @"C:\Program Files (x86)\Steam", @"D:\SteamLibrary" }, SteamLibrary.ParseLibraryPaths(vdf));
    }

    [Fact]
    public void Manifeste_lu()
    {
        var acf = "\"AppState\"\n{\n\t\"appid\"\t\t\"1091500\"\n\t\"name\"\t\t\"Cyberpunk 2077\"\n\t\"installdir\"\t\t\"Cyberpunk 2077\"\n}";
        var m = SteamLibrary.ParseManifest(acf);
        Assert.Equal("1091500", m.Id);
        Assert.Equal("Cyberpunk 2077", m.InstallDir);
        Assert.Equal("Cyberpunk 2077", m.Name);
    }

    [Fact]
    public void Jeu_retrouve_par_son_numero_ou_son_programme()
    {
        var lib = Path.Combine(Path.GetTempPath(), "cpc-steam-" + Guid.NewGuid().ToString("N"), "steamapps");
        try
        {
            Directory.CreateDirectory(Path.Combine(lib, "common", "Mon Jeu", "bin"));
            var manifest = Path.Combine(lib, "appmanifest_4242.acf");
            File.WriteAllText(manifest, "\"AppState\"\n{\n\t\"appid\"\t\t\"4242\"\n\t\"installdir\"\t\t\"Mon Jeu\"\n}");
            var libs = new[] { lib };

            Assert.Equal(manifest, SteamLibrary.Manifest("4242", libs));
            Assert.Null(SteamLibrary.Manifest("9999", libs));
            Assert.Null(SteamLibrary.Manifest("..\\x", libs));   // numéro invalide : rien n'est cherché

            var found = SteamLibrary.FindByPath(Path.Combine(lib, "common", "Mon Jeu", "bin", "jeu.exe"), libs);
            Assert.Equal("4242", found.Id);
            Assert.Equal(manifest, found.Manifest);
            Assert.Null(SteamLibrary.FindByPath(Path.Combine(lib, "common", "Autre", "jeu.exe"), libs).Id);
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(lib), true); } catch { } }
    }
}

/// <summary>Steam dans « Gérer les applis » : sa taille sans ses jeux, et jamais confondu avec un de ses jeux.</summary>
public class SteamLauncherTests
{
    [Fact]
    public void Bibliotheque_de_jeux_comptee_a_part_et_jeux_listes_pas_deux_fois()
    {
        var steam = new Footprint(5, 0, false, @"C:\Program Files (x86)\Steam") { Library = @"C:\Program Files (x86)\Steam\steamapps", LibraryBytes = 300 };
        var jeu = new Footprint(19, 0, false, @"C:\Program Files (x86)\Steam\steamapps\common\Wreckfest 2");
        var r = AppFootprint.ExcludeNested(new[] { steam, jeu });
        Assert.Equal(5, r[0].Bytes);          // le lanceur seul
        Assert.Equal(300, r[0].LibraryBytes);
        Assert.Equal(0, r[0].NestedBytes);    // le jeu listé est déjà dans la bibliothèque : pas retiré une seconde fois
        Assert.Equal(19, r[1].Bytes);
    }

    [Fact]
    public void Steam_n_est_pas_pris_pour_un_de_ses_jeux()
    {
        const string root = @"C:\Jeux\Steam";
        var jeu = new ArpEntry
        {
            KeyName = "Steam App 1", DisplayName = "Wreckfest 2",
            InstallLocation = root + @"\steamapps\common\Wreckfest 2",
            UninstallString = "\"" + root + "\\steam.exe\" steam://uninstall/1"
        };
        var lanceur = new ArpEntry { KeyName = "Steam", DisplayName = "Steam", DisplayIcon = root + @"\steam.exe", UninstallString = root + @"\uninstall.exe" };
        var m = AppUninstaller.Match(new[] { jeu, lanceur }, root + @"\steam.exe", "Steam");
        Assert.Same(lanceur, m);
    }
}
