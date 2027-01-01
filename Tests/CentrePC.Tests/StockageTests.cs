using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

/// <summary>Place occupée par les applications et dernière utilisation (gestionnaire d'applications).</summary>
public class StockageTests
{
    [Fact]
    public void Taille_d_un_dossier_avec_ses_sous_dossiers()
    {
        var dir = Path.Combine(Sandbox.Root, "Taille-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(Path.Combine(dir, "bin", "fr"));
        File.WriteAllBytes(Path.Combine(dir, "app.exe"), new byte[3000]);
        File.WriteAllBytes(Path.Combine(dir, "bin", "lib.dll"), new byte[2000]);
        File.WriteAllBytes(Path.Combine(dir, "bin", "fr", "textes.dat"), new byte[500]);
        Assert.Equal(5500, AppFootprint.FolderSize(dir));
    }

    [Fact]
    public void Sans_dossier_ni_taille_declaree_aucune_taille_n_est_inventee()
    {
        var app = new AppItem { Name = "Inconnue" };
        var plan = new UninstallPlan { Kind = UninstallKind.Program, Entry = new ArpEntry { DisplayName = "Inconnue", UninstallString = "x" } };
        Assert.Null(AppFootprint.Measure(new[] { app }, plan));
    }

    [Fact]
    public void Taille_declaree_seulement_si_le_dossier_est_introuvable_et_signalee_comme_estimee()
    {
        var app = new AppItem { Name = "Outil" };
        var plan = new UninstallPlan { Kind = UninstallKind.Program, Entry = new ArpEntry { DisplayName = "Outil", UninstallString = "x", EstimatedKb = 2048 } };
        var f = AppFootprint.Measure(new[] { app }, plan);
        Assert.NotNull(f);
        Assert.True(f.Estimated);
        Assert.Equal(2048L * 1024, f.Bytes);
        var row = new ManagedAppRow { App = app, Items = new() { app }, Footprint = f };
        Assert.Equal(Loc.F("Models.SizeAbout", AppFootprint.Format(f.Bytes)), row.SizeText);
    }

    [Fact]
    public void Dossier_d_installation_mesure_plutot_que_la_taille_declaree()
    {
        var dir = Path.Combine(Sandbox.Root, "Install-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "outil.exe"), new byte[4096]);
        var app = new AppItem { Name = "Outil" };
        var plan = new UninstallPlan
        {
            Kind = UninstallKind.Program,
            Entry = new ArpEntry { DisplayName = "Outil", InstallLocation = dir, UninstallString = "\"" + Path.Combine(dir, "unins.exe") + "\"", EstimatedKb = 999999 }
        };
        var f = AppFootprint.Measure(new[] { app }, plan);
        Assert.False(f.Estimated);
        Assert.Equal(4096, f.Bytes);
        Assert.Equal(dir, f.Folder, ignoreCase: true);
    }

    [Theory]
    [InlineData(0, "Models.UsedToday")]
    [InlineData(1, "Models.UsedYesterday")]
    [InlineData(400, "Models.UsedOverYear")]
    public void Derniere_utilisation_en_mots(int days, string key)
    {
        var now = new DateTime(2026, 12, 20, 15, 0, 0);
        Assert.Equal(Loc.T(key), AppFootprint.LastUseText(now.AddDays(-days), now));
    }

    [Fact]
    public void Derniere_utilisation_en_jours_puis_en_mois()
    {
        var now = new DateTime(2026, 12, 20);
        Assert.Equal(Loc.F("Models.UsedDaysAgo", 12), AppFootprint.LastUseText(now.AddDays(-12), now));
        Assert.Equal(Loc.F("Models.UsedMonthsAgo", 5), AppFootprint.LastUseText(now.AddDays(-155), now));
    }

    [Fact]
    public void Noms_enregistres_par_Windows_decodes()
    {
        Assert.Equal("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", UsageHistory.Rot13(UsageHistory.Rot13("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App")));
        Assert.Equal("{6Q809377-6NS0-444O-8957-N3773S02200R}", UsageHistory.Rot13("{6D809377-6AF0-444B-8957-A3773F02200E}"));
    }

    [Fact]
    public void Dossier_connu_remplace_dans_le_chemin()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        Assert.Equal(pf.TrimEnd('\\') + @"\Git\git-bash.exe", UsageHistory.Expand(@"{6D809377-6AF0-444B-8957-A3773F02200E}\Git\git-bash.exe"));
        Assert.Equal(@"C:\Outils\a.exe", UsageHistory.Expand(@"C:\Outils\a.exe"));
    }

    [Fact]
    public void Date_de_lancement_lue_et_valeurs_douteuses_ignorees()
    {
        var when = new DateTime(2026, 11, 3, 10, 0, 0, DateTimeKind.Utc);
        var data = new byte[72];
        BitConverter.GetBytes(when.ToFileTimeUtc()).CopyTo(data, 60);
        Assert.Equal(when.ToLocalTime(), UsageHistory.LastRun(data));
        Assert.Null(UsageHistory.LastRun(new byte[72]));     // jamais lancé
        Assert.Null(UsageHistory.LastRun(new byte[16]));     // ancien format, sans date
    }

    [Fact]
    public void Derniere_utilisation_d_une_suite_la_plus_recente_de_ses_applications()
    {
        var map = new System.Collections.Generic.Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\Suite\a.exe"] = new DateTime(2026, 1, 1),
            ["Contoso.B_abc!App"] = new DateTime(2026, 6, 1),
        };
        var items = new[] { new AppItem { Name = "A", Target = @"c:\suite\A.EXE" }, new AppItem { Name = "B", Aumid = "Contoso.B_abc!App" }, new AppItem { Name = "C" } };
        Assert.Equal(new DateTime(2026, 6, 1), UsageHistory.LastUse(items, map));
        Assert.Null(UsageHistory.LastUse(new[] { new AppItem { Name = "C" } }, map));
        Assert.Equal("Contoso.B_abc!App", UsageHistory.LastUseEntry(items, map)?.Key);   // repris par l'outil de vérification
    }

    [Fact]
    public void Jeux_dans_la_bibliotheque_d_un_lanceur_comptes_une_seule_fois()
    {
        var list = new[]
        {
            new Footprint(700, 0, false, @"C:\Program Files (x86)\Steam"),
            new Footprint(400, 0, false, @"C:\Program Files (x86)\Steam\steamapps\common\Jeu A"),
            new Footprint(100, 0, false, @"C:\Program Files (x86)\Steam\steamapps\common\Jeu B\"),
            new Footprint(30, 0, false, @"C:\Program Files (x86)\Steam\steamapps\common\Jeu A\Outil"),   // déjà compté dans Jeu A
            new Footprint(50, 0, false, @"C:\Program Files (x86)\SteamTools"),                               // nom voisin : pas dedans
            new Footprint(999, 0, true, null),
        };
        var r = AppFootprint.ExcludeNested(list);
        Assert.Equal(200, r[0].Bytes);
        Assert.Equal(700, r[0].FolderBytes);
        Assert.Equal(3, r[0].NestedApps);
        Assert.Equal(370, r[1].Bytes);        // Jeu A sans son outil
        Assert.Equal(100, r[2].Bytes);
        Assert.Equal(50, r[4].Bytes);
        Assert.Equal(999, r[5].Bytes);
        Assert.Equal(200 + 370 + 100 + 30 + 50, r.Take(5).Sum(f => f.Bytes));   // total sans double comptage
    }

    [Fact]
    public void Vue_d_ensemble_dossiers_comptes_une_seule_fois_et_sur_le_bon_disque()
    {
        var kept = StorageOverview.OnDrive(new[]
        {
            ("Storage.Documents", @"C:\Users\A\OneDrive\Documents"),   // sauvegardé dans OneDrive : compté dans OneDrive
            ("Storage.Videos", @"D:\Videos"),                         // autre disque
            ("Storage.OneDrive", @"C:\Users\A\OneDrive"),
            ("Storage.Downloads", @"C:\Users\A\Downloads\"),
            ("Storage.Desktop", @"c:\users\a\downloads"),             // même dossier
        }, @"C:\");
        Assert.Equal(new[] { "Storage.OneDrive", "Storage.Downloads" }, kept.Select(k => k.Key));
    }

    [Fact]
    public void Vue_d_ensemble_dossier_compte_ailleurs_saute()
    {
        var dir = Path.Combine(Sandbox.Root, "Vue-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(Path.Combine(dir, "Jeux"));
        File.WriteAllBytes(Path.Combine(dir, "photo.jpg"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(dir, "Jeux", "jeu.pak"), new byte[7000]);
        Assert.Equal(8000, StorageOverview.Measure(dir, default));
        Assert.Equal(1000, StorageOverview.Measure(dir, default, new[] { Path.Combine(dir, "Jeux") }));
        Assert.Equal(0, StorageOverview.Measure(Path.Combine(dir, "absent"), default));
    }

    [Theory]
    [InlineData(@"D:\SteamLibrary", true)]
    [InlineData(@"E:\Program Files", true)]
    [InlineData(@"D:\XboxGames", true)]
    [InlineData(@"D:\Photos de vacances", false)]
    [InlineData(@"D:\Sauvegardes", false)]
    public void Dossier_de_jeux_ou_de_programmes_sur_un_autre_disque(string path, bool expected) =>
        Assert.Equal(expected, StorageOverview.LooksLikeAppsFolder(path));

    [Fact]
    public void Fichiers_temporaires_seulement_les_anciens_et_seulement_dans_leur_dossier()
    {
        var temp = Path.Combine(Sandbox.Root, "Nettoyage-" + Guid.NewGuid().ToString("N")[..6], "Temp");
        Directory.CreateDirectory(Path.Combine(temp, "setup"));
        var now = new DateTime(2026, 12, 20, 12, 0, 0);
        string Make(string rel, int bytes, int daysOld)
        {
            var p = Path.Combine(temp, rel);
            File.WriteAllBytes(p, new byte[bytes]);
            File.SetCreationTime(p, now.AddDays(-daysOld));
            File.SetLastWriteTime(p, now.AddDays(-daysOld));
            return p;
        }
        var oldFile = Make(@"setup\ancien.tmp", 3000, 30);
        var recent = Make("recent.tmp", 1000, 2);
        var sources = new List<(string, string, TimeSpan)> { ("Storage.Temp.Apps", temp, TempCleanup.MinAge) };
        var groups = TempCleanup.Scan(now, default, sources);
        Assert.Single(groups);
        Assert.Equal(3000, groups[0].Bytes);
        // Un fichier hors du dossier prévu glissé dans la liste n'est jamais supprimé
        var outside = Path.Combine(Sandbox.Root, "dehors-" + Guid.NewGuid().ToString("N")[..6] + ".txt");
        File.WriteAllBytes(outside, new byte[10]);
        groups[0].Files.Add((outside, 10));
        var (freed, kept) = TempCleanup.Clean(groups, now, default, sources);
        Assert.Equal(3000, freed);
        Assert.Equal(1, kept);
        Assert.False(File.Exists(oldFile));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(outside));
    }

    // ----- Nettoyage des fichiers temporaires : ce qui n'est jamais supprimé
    private static (string Temp, DateTime Now, Func<string, int, string> Make) TempSandbox()
    {
        var temp = Path.Combine(Sandbox.Root, "Jamais-" + Guid.NewGuid().ToString("N")[..6], "Temp");
        Directory.CreateDirectory(temp);
        var now = new DateTime(2026, 12, 20, 12, 0, 0);
        string Make(string path, int daysOld)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, new byte[100]);
            File.SetCreationTime(path, now.AddDays(-daysOld));
            File.SetLastWriteTime(path, now.AddDays(-daysOld));
            return path;
        }
        return (temp, now, Make);
    }

    [Fact]
    public void Nettoyage_jamais_un_fichier_redevenu_recent_depuis_l_analyse()
    {
        var (temp, now, make) = TempSandbox();
        var file = make(Path.Combine(temp, "a.tmp"), 30);
        var sources = new List<(string, string, TimeSpan)> { ("Storage.Temp.Apps", temp, TempCleanup.MinAge) };
        var groups = TempCleanup.Scan(now, default, sources);
        Assert.Single(groups);
        File.SetLastWriteTime(file, now.AddHours(-1));   // une application s'en sert de nouveau
        var (freed, kept) = TempCleanup.Clean(groups, now, default, sources);
        Assert.Equal(0, freed);
        Assert.Equal(1, kept);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Nettoyage_jamais_un_fichier_d_un_autre_groupe_ou_d_un_autre_dossier()
    {
        var (temp, now, make) = TempSandbox();
        var dumps = Path.Combine(Path.GetDirectoryName(temp), "CrashDumps");
        var dump = make(Path.Combine(dumps, "app.dmp"), 30);
        var sibling = make(Path.Combine(Path.GetDirectoryName(temp), "TempAutre", "b.tmp"), 30);   // nom qui commence pareil
        var sources = new List<(string, string, TimeSpan)> { ("Storage.Temp.Apps", temp, TempCleanup.MinAge), ("Storage.Temp.CrashDumps", dumps, TimeSpan.Zero) };
        var forged = new TempGroup { Key = "Storage.Temp.Apps", Folder = temp };
        forged.Files.Add((dump, 100));      // fichier d'un autre dossier glissé dans le groupe
        forged.Files.Add((sibling, 100));
        forged.Files.Add((Path.Combine(temp, "..", "CrashDumps", "app.dmp"), 100));   // remontée par « .. »
        var (freed, kept) = TempCleanup.Clean(new[] { forged }, now, default, sources);
        Assert.Equal(0, freed);
        Assert.Equal(3, kept);
        Assert.True(File.Exists(dump));
        Assert.True(File.Exists(sibling));
    }

    [Fact]
    public void Nettoyage_jamais_a_travers_une_jonction()
    {
        var (temp, now, make) = TempSandbox();
        var outside = Path.Combine(Sandbox.Root, "Precieux-" + Guid.NewGuid().ToString("N")[..6]);
        var precious = make(Path.Combine(outside, "photo.jpg"), 400);
        var link = Path.Combine(temp, "lien");
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{outside}\"") { CreateNoWindow = true, UseShellExecute = false });
        p.WaitForExit();
        Assert.True(Directory.Exists(link), "jonction non créée");
        var sources = new List<(string, string, TimeSpan)> { ("Storage.Temp.Apps", temp, TempCleanup.MinAge) };
        // L'analyse ne descend pas dans la jonction
        Assert.DoesNotContain(TempCleanup.Scan(now, default, sources).SelectMany(g => g.Files), f => f.Path.Contains("photo.jpg"));
        // Et même glissé dans la liste, le fichier vu à travers la jonction n'est pas supprimé
        var forged = new TempGroup { Key = "Storage.Temp.Apps", Folder = temp };
        forged.Files.Add((Path.Combine(link, "photo.jpg"), 100));
        var (freed, _) = TempCleanup.Clean(new[] { forged }, now, default, sources);
        Assert.Equal(0, freed);
        Assert.True(File.Exists(precious));
        Directory.Delete(link);   // retire la jonction seulement
    }

    [Fact]
    public void Nettoyage_ne_retire_que_les_dossiers_vides_et_anciens()
    {
        var (temp, now, make) = TempSandbox();
        var oldEmpty = Path.Combine(temp, "vieux-vide");
        var recentEmpty = Path.Combine(temp, "recent-vide");
        var full = Path.Combine(temp, "plein");
        Directory.CreateDirectory(oldEmpty); Directory.CreateDirectory(recentEmpty);
        var kept = make(Path.Combine(full, "en-cours.tmp"), 1);
        Directory.SetLastWriteTime(oldEmpty, now.AddDays(-30));
        Directory.SetLastWriteTime(recentEmpty, now.AddDays(-1));
        Directory.SetLastWriteTime(full, now.AddDays(-30));
        var sources = new List<(string, string, TimeSpan)> { ("Storage.Temp.Apps", temp, TempCleanup.MinAge) };
        TempCleanup.Clean(Array.Empty<TempGroup>(), now, default, sources);
        Assert.False(Directory.Exists(oldEmpty));
        Assert.True(Directory.Exists(recentEmpty));
        Assert.True(File.Exists(kept));
        Assert.True(Directory.Exists(temp));   // le dossier prévu lui-même n'est jamais retiré
    }

    [Theory]
    [InlineData(@"C:\Users\A\AppData\Local\Temp", true)]
    [InlineData(@"C:\Temp", false)]                  // trop large
    [InlineData(@"C:\Users\A", false)]               // variable TEMP détournée
    [InlineData(@"D:\Outils\Tmp\", true)]
    public void Dossier_temporaire_jamais_un_dossier_large(string dir, bool expected) => Assert.Equal(expected, TempCleanup.IsSafeTemp(dir));

    [Theory]
    [InlineData(@"C:\x\setup.EXE", "Storage.Type.Installer")]
    [InlineData(@"C:\x\photos.zip", "Storage.Type.Archive")]
    [InlineData(@"C:\x\win.iso", "Storage.Type.DiskImage")]
    [InlineData(@"C:\x\film.mkv", "Storage.Type.Video")]
    [InlineData(@"C:\x\notes", "Storage.Type.Other")]
    public void Nature_d_un_fichier(string path, string key) => Assert.Equal(key, FileKinds.KeyOf(path));

    [Theory]
    [InlineData("ChromeSetup.exe", null, "Google Chrome")]
    [InlineData("Firefox Setup 120.0.exe", null, "Mozilla Firefox (x64 fr)")]
    [InlineData("VLC-3.0.20-win64.exe", "VLC media player", "VLC media player")]
    [InlineData("DiscordSetup.exe", "Discord", "Discord")]
    [InlineData("winrar-x64-730.exe", null, "WinRAR 7.30 (x64)")]       // « WinRAR » ne doit pas être coupé en « Win RAR »
    [InlineData("winrar-x64-730 (1).exe", "WinRAR", "WinRAR 7.30 (x64)")]
    [InlineData("driver_update_x64.exe", null, null)]                 // mots trop généraux : aucune correspondance
    [InlineData("Facture_2026.pdf.exe", null, null)]                  // rien d'installé de ce nom
    [InlineData("vlc.exe", null, null)]                               // trop court pour conclure seul
    public void Programme_d_installation_reconnu_seulement_avec_certitude(string file, string product, string expected) =>
        Assert.Equal(expected, SpaceFinder.MatchInstalled(file, product, new[] { "Google Chrome", "Mozilla Firefox (x64 fr)", "VLC media player", "Discord", "Intel Driver & Support Assistant", "Microsoft Update Health Tools", "WinRAR 7.30 (x64)" }));

    [Fact]
    public void Fichiers_en_double_au_contenu_identique_seulement()
    {
        var root = Path.Combine(Sandbox.Root, "Doublons-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(Path.Combine(root, "Photos"));
        Directory.CreateDirectory(Path.Combine(root, "Copie"));
        var a = new byte[300_000]; new Random(1).NextBytes(a);
        var b = (byte[])a.Clone(); b[150_000] ^= 1;                    // même taille, même début et même fin, contenu différent
        File.WriteAllBytes(Path.Combine(root, "Photos", "vacances.mp4"), a);
        File.WriteAllBytes(Path.Combine(root, "Copie", "vacances (1).mp4"), a);
        File.WriteAllBytes(Path.Combine(root, "Copie", "autre.mp4"), b);
        File.WriteAllBytes(Path.Combine(root, "petit.txt"), new byte[10]);
        File.WriteAllBytes(Path.Combine(root, "Copie", "petit.txt"), new byte[10]);   // trop petit : ignoré
        var groups = SpaceFinder.FindDuplicates(new[] { root, root }, 1000, null, default);
        var g = Assert.Single(groups);
        Assert.Equal(2, g.Paths.Count);
        Assert.Equal(300_000, g.Waste);
        Assert.DoesNotContain(g.Paths, p => p.EndsWith("autre.mp4"));
    }

    // ---------------------------------------------------------------- étapes 3 et 4 : fichiers de Windows, déplacements

    [Fact]
    public void Fichiers_de_Windows_regles_de_prudence()
    {
        var root = System.IO.Path.Combine(Sandbox.Root, "Racine-" + Guid.NewGuid().ToString("N")[..6]);
        System.IO.Directory.CreateDirectory(root);
        Assert.Null(WindowsFiles.OldWindows(root));
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "Windows.old"));
        Assert.NotNull(WindowsFiles.OldWindows(root));
        var now = new DateTime(2026, 12, 21);
        Assert.True(WindowsFiles.RecentUpgrade(now.AddDays(-3), now));     // retour en arrière encore possible : on conseille d'attendre
        Assert.False(WindowsFiles.RecentUpgrade(now.AddDays(-30), now));
        Assert.True(WindowsFiles.Succeeded(0));
        Assert.True(WindowsFiles.Succeeded(3010));                          // réussi, redémarrage demandé
        Assert.False(WindowsFiles.Succeeded(null));                         // autorisation refusée
        Assert.False(WindowsFiles.Succeeded(87));
    }

    [Fact]
    public void Deplacement_seulement_vers_un_disque_qui_a_la_place()
    {
        const long G = 1L << 30;
        var drives = new List<(string Name, long Free, bool System)> { (@"C:\", 500 * G, true), (@"D:\", 80 * G, false), (@"E:\", 300 * G, false) };
        Assert.Equal(@"E:\", StorageMoves.BestTarget(drives, 100 * G));     // le plus libre, jamais le disque de Windows
        Assert.Equal(@"E:\", StorageMoves.BestTarget(drives, 40 * G));
        Assert.Null(StorageMoves.BestTarget(drives, 250 * G));                // 250 Go + 20 % + 20 Go de marge : trop juste
        Assert.Null(StorageMoves.BestTarget(drives.Take(1), 10 * G));
        Assert.True(StorageMoves.OnDrive(@"c:\Users\Kevin\Videos", @"C:\"));
        Assert.False(StorageMoves.OnDrive(@"D:\Jeux", @"C:\"));
        Assert.False(StorageMoves.OnDrive(null, @"C:\"));
    }

    // ---------------------------------------------------------------- étape 5 : programmes d'installation téléchargés

    [Fact]
    public void Programme_d_installation_telecharge_origine_et_tri()
    {
        Assert.True(DownloadedInstallers.IsInstaller(@"C:\T\ChromeSetup.exe"));
        Assert.True(DownloadedInstallers.IsInstaller(@"C:\T\outil.MSI"));
        Assert.False(DownloadedInstallers.IsInstaller(@"C:\T\ChromeSetup.exe.crdownload"));
        Assert.False(DownloadedInstallers.IsInstaller(@"C:\T\photo.jpg"));
        Assert.Equal("dl.google.com", DownloadedInstallers.ParseZoneHost("[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://www.google.com/chrome/\r\nHostUrl=https://dl.google.com/chrome/install/ChromeSetup.exe?x=1\r\n"));
        Assert.Equal("www.example.org", DownloadedInstallers.ParseZoneHost("[ZoneTransfer]\nZoneId=3\nReferrerUrl=https://www.example.org/telechargement\n"));
        Assert.Null(DownloadedInstallers.ParseZoneHost("[ZoneTransfer]\nZoneId=3\nHostUrl=about:internet\n"));   // pas un site
        Assert.Null(DownloadedInstallers.ParseZoneHost(null));

        var dir = Path.Combine(Sandbox.Root, "Telech-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SuperOutil-Setup-2.1.exe"), "pas un vrai programme");
        File.WriteAllText(Path.Combine(dir, "Audacity-win-3.4.2-64bit.exe"), "pas un vrai programme");
        File.WriteAllText(Path.Combine(dir, "notes.txt"), "texte");
        var old = Path.Combine(dir, "Ancien-Setup.exe");
        File.WriteAllText(old, "pas un vrai programme");
        File.SetLastWriteTime(old, DateTime.Now.AddDays(-30));
        var recents = DownloadedInstallers.Recents(dir, new[] { "Audacity 3.4.2" }, DateTime.Now, default);
        var r = Assert.Single(recents);                                   // Audacity déjà installé, ancien et texte ignorés
        Assert.EndsWith("SuperOutil-Setup-2.1.exe", r.Path);
        Assert.False(r.Signed);                                            // non signé : signalé
        Assert.Null(r.Host);                                               // pas de marque de téléchargement
    }

    // ---------------------------------------------------------------- historique : ce qui a grossi, disque plein à ce rythme

    [Fact]
    public void Historique_ce_qui_a_grossi_et_date_du_disque_plein()
    {
        const long G = 1L << 30;
        var today = new DateTime(2026, 12, 21);
        var dir = Path.Combine(Sandbox.Root, "Histo-" + Guid.NewGuid().ToString("N")[..6]);
        StorageSnapshot Snap(int ago, long free, long videos = -1, long apps = -1) => new()
        {
            Date = today.AddDays(-ago).ToString("yyyy-MM-dd"), Drive = @"C:\", Total = 1000 * G, Free = free,
            Parts = apps < 0 ? new() : new() { ["Apps"] = apps, ["MyFiles"] = videos + 10 * G },
            Folders = videos < 0 ? new() : new() { ["Storage.Videos"] = videos }
        };
        // Relevé détaillé, puis relevé de place libre seule le même jour : le détail est gardé
        StorageHistory.Record(Snap(30, 600 * G, videos: 100 * G, apps: 200 * G), today, dir);
        StorageHistory.Record(Snap(30, 590 * G), today, dir);
        var all = StorageHistory.Load(dir);
        Assert.Equal(590 * G, Assert.Single(all).Free);
        Assert.Equal(100 * G, all[0].Folders["Storage.Videos"]);

        StorageHistory.Record(Snap(0, 500 * G, videos: 135 * G, apps: 212 * G), today, dir);
        var g = StorageHistory.Growth(StorageHistory.Load(dir), @"C:\", today).Value;
        Assert.Equal(today.AddDays(-30), g.Since);
        Assert.Equal(("MyFiles", false, 35 * G), g.Growth[0]);
        Assert.Contains(("Storage.Videos", true, 35 * G), g.Growth);
        Assert.Contains(("Apps", false, 12 * G), g.Growth);

        // 3 Go de plus par jour depuis 28 jours, 500 Go occupés : 950 Go (95 %) dans 150 jours
        var trend = Enumerable.Range(0, 8).Select(i => Snap(i * 4, (500 + i * 12) * G)).ToList();
        Assert.InRange((StorageHistory.FullBy(trend, @"C:\", today).Value - today).TotalDays, 149, 151);
        Assert.Null(StorageHistory.FullBy(Enumerable.Range(0, 8).Select(i => Snap(i * 4, (500 - i * 12) * G)), @"C:\", today));   // la place libre augmente
        Assert.Null(StorageHistory.FullBy(trend.Take(3), @"C:\", today));                                                   // pas assez de relevés
        Assert.Null(StorageHistory.Growth(trend, @"C:\", today));                                                            // aucun relevé détaillé
    }
}
