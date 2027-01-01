using System.Text.RegularExpressions;
using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

// =====================================================================================
//  Traduction : chaque texte existe dans chaque langue, avec les mêmes emplacements {0},
//  et les écrans déjà traduits n'ont plus de texte français écrit en dur
// =====================================================================================
public class TranslationTests
{
    /// <summary>Écrans entièrement traduits : partie du XAML (du début à la fin indiqués) et fichiers de code entiers.</summary>
    private static readonly (string File, string Start, string End)[] TranslatedXaml =
    {
        ("MainWindow.xaml", "<Window", "</Window>"),
        ("LauncherWindow.xaml", "<Window", "</Window>"),
    };
    private static readonly string[] TranslatedCode =
    {
        "App.xaml.cs", "LauncherWindow.xaml.cs",
        "MainWindow.xaml.cs", "MainWindow.Apps.cs", "MainWindow.AppWatch.cs", "MainWindow.CoreTest.cs", "MainWindow.Desktop.cs",
        "MainWindow.DeviceTests.cs", "MainWindow.Devices.cs", "MainWindow.DevicesLive.cs", "MainWindow.DiskUsage.cs", "MainWindow.DocPlan.cs",
        "MainWindow.Documents.cs", "MainWindow.GraphicsStress.cs", "MainWindow.Groups.cs", "MainWindow.KeyboardNav.cs", "MainWindow.Manager.cs",
        "MainWindow.Modal.cs", "MainWindow.QuickAccess.cs", "MainWindow.Screenshot.cs", "MainWindow.Settings.cs", "MainWindow.Stability.cs",
        "MainWindow.Startup.cs", "MainWindow.Welcome.cs", "MainWindow.Opinions.cs", "Core/Evolutions.cs",
        "Core/AppFootprint.cs", "Core/AppUpdater.cs", "Core/AudioDevices.cs", "Core/Converters.cs", "Core/DataLocation.cs", "Core/DesktopManager.cs",
        "Core/DeviceHealth.Windows.cs", "Core/DeviceTests.cs", "Core/DiskUsage.cs", "Core/GpuRender.cs", "Core/History.cs", "Core/HotkeyCombo.cs",
        "Core/HotkeyProbe.cs", "Core/HwinfoSession.cs", "Core/LauncherActions.cs", "Core/MarkdownLite.cs", "Core/PackagedStartup.cs",
        "Core/Recommend.cs", "Core/StartupPrograms.cs", "Core/StoreUpdater.cs", "Core/Terms.cs", "Core/ToolSession.cs", "Core/TrayHost.cs",
    };

    /// <summary>Textes laissés tels quels dans toutes les langues (nom du produit).</summary>
    private static readonly HashSet<string> Untranslated = new()
    {
        "Centre PC", " · Microsoft Store",
        // Noms des catégories par défaut : données enregistrées dans les réglages, traduites avec leur identifiant stable (étape à part)
        "Outils Windows",
        // Chemin du Registre (jamais affiché)
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData",
    };

    public static IEnumerable<object[]> Translations => Loc.Available.Where(l => l != Loc.Reference).Select(l => new object[] { l });

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CONDITIONS.md"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir.FullName;
    }

    private static IEnumerable<string> SourceFiles(string pattern) =>
        Directory.EnumerateFiles(Root(), pattern, SearchOption.AllDirectories)
                 .Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj|Tests|publish|\.git)[\\/]"));

    [Fact]
    public void Le_francais_est_integre()
    {
        Assert.True(Loc.Load(Loc.Reference).Count > 0, "Langues\\fr.json absent des ressources intégrées");
        Assert.Contains(Loc.Reference, Loc.Shipped);
        Assert.All(Loc.Shipped, l => Assert.Contains(l, Loc.Available));
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void Chaque_texte_est_traduit(string language)
    {
        var fr = Loc.Load(Loc.Reference);
        var tr = Loc.Load(language);
        var missing = fr.Keys.Where(k => !tr.TryGetValue(k, out var v) || string.IsNullOrWhiteSpace(v)).ToList();
        Assert.True(missing.Count == 0, $"{language} : {missing.Count} texte(s) à traduire : {string.Join(", ", missing.Take(20))}");
        var extra = tr.Keys.Where(k => !fr.ContainsKey(k)).ToList();
        Assert.True(extra.Count == 0, $"{language} : clés absentes du français (à supprimer) : {string.Join(", ", extra)}");
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void Memes_emplacements_dans_chaque_langue(string language)
    {
        var fr = Loc.Load(Loc.Reference);
        var tr = Loc.Load(language);
        foreach (var (key, text) in fr)
            if (tr.TryGetValue(key, out var t))
                Assert.True(Loc.Placeholders(text).SequenceEqual(Loc.Placeholders(t)), $"{language} : emplacements {{0}} différents pour {key}");
    }

    [Fact]
    public void Chaque_cle_utilisee_existe_et_chaque_cle_existante_sert()
    {
        var fr = Loc.Load(Loc.Reference);
        var code = SourceFiles("*.cs").Select(File.ReadAllText).ToList();
        var xaml = SourceFiles("*.xaml").Select(File.ReadAllText).ToList();
        var used = new HashSet<string>();
        foreach (var x in xaml) foreach (Match m in Regex.Matches(x, @"\{local:Tr ([A-Za-z0-9_.]+)\}")) used.Add(m.Groups[1].Value);
        foreach (var c in code) foreach (Match m in Regex.Matches(c, @"Loc\.(?:T|F)\(\s*""([A-Za-z0-9_.]+)""\s*[,)]")) used.Add(m.Groups[1].Value);
        // Clés construites (Loc.T("Launcher.Action." + id)) : toute clé qui commence par ce préfixe compte comme utilisée
        var prefixes = code.SelectMany(c => Regex.Matches(c, @"Loc\.(?:T|F|Plural)\(\s*""([A-Za-z0-9_.]+\.)""\s*\+").Select(m => m.Groups[1].Value)).ToHashSet();
        var unknown = used.Where(k => !fr.ContainsKey(k)).ToList();
        Assert.True(unknown.Count == 0, "Clés utilisées mais absentes de Langues\\fr.json : " + string.Join(", ", unknown));

        var all = string.Join("\n", code.Concat(xaml));
        var unused = fr.Keys.Where(k =>
        {
            // Pluriels : « Cle.One » et « Cle.Other » servent par Loc.Plural("Cle")
            var plural = Regex.Replace(k, @"\.(One|Other)$", "");
            return !all.Contains("\"" + k + "\"") && !all.Contains("Tr " + k + "}") && !prefixes.Any(k.StartsWith)
                   && !(plural != k && all.Contains("Loc.Plural(\"" + plural + "\""));
        }).ToList();
        Assert.True(unused.Count == 0, "Clés jamais utilisées (à supprimer de chaque langue) : " + string.Join(", ", unused));
    }

    [Fact]
    public void Ecrans_traduits_sans_texte_francais_ecrit_en_dur()
    {
        var root = Root();
        var found = new List<string>();
        foreach (var (file, start, end) in TranslatedXaml)
        {
            var text = File.ReadAllText(Path.Combine(root, file));
            int a = text.IndexOf(start, StringComparison.Ordinal), b = text.IndexOf(end, a < 0 ? 0 : a, StringComparison.Ordinal);
            Assert.True(a >= 0 && b > a, $"Repères introuvables dans {file} : {start}");
            var part = Regex.Replace(text[a..b], "<!--.*?-->", "", RegexOptions.Singleline);
            foreach (Match m in Regex.Matches(part, @"\b(?:Text|Content|ToolTip|Header|Title|AutomationProperties\.Name|AutomationProperties\.HelpText)=""([^""{&][^""]*)"""))
                if (Regex.IsMatch(m.Groups[1].Value, @"\p{L}{2}") && !Untranslated.Contains(m.Groups[1].Value)) found.Add($"{file} : {m.Groups[1].Value}");
            // Tag sert aussi d'identifiant (« apps », « conditions ») : seul un texte de plusieurs mots ou accentué est signalé
            foreach (Match m in Regex.Matches(part, @"\bTag=""([^""{&][^""]*)"""))
                if (Regex.IsMatch(m.Groups[1].Value, @"\p{L}{2,}\s+\p{L}{2,}|[À-ÿ]")) found.Add($"{file} : {m.Groups[1].Value}");
            foreach (Match m in Regex.Matches(part, @">([^<]+)<"))
                if (Regex.IsMatch(m.Groups[1].Value, @"\p{L}{2}")) found.Add($"{file} : {m.Groups[1].Value.Trim()}");
        }
        foreach (var file in TranslatedCode)
        {
            foreach (var line in File.ReadAllLines(Path.Combine(root, file)))
            {
                var l = line.Trim();
                if (l.StartsWith("//") || l.Contains("Log.")) continue;   // journaux : en français, pour le développeur
                foreach (Match m in Regex.Matches(l, @"""((?:[^""\\]|\\.)*)"""))
                {
                    var s = m.Groups[1].Value;
                    if (Untranslated.Contains(s)) continue;
                    if (Regex.IsMatch(s, @"\p{L}{2,}\s+\p{L}{2,}") || Regex.IsMatch(s, @"[À-ÿ]")) found.Add($"{file} : {s}");
                }
            }
        }
        Assert.True(found.Count == 0, "Textes à passer par Langues\\*.json :\n" + string.Join("\n", found.Take(30)));
    }

    [Theory]
    [InlineData(null, "fr", "fr")]
    [InlineData(null, "de", "en")]          // allemand non disponible : anglais (langue terminée la plus répandue)
    [InlineData(null, "en", "en")]
    [InlineData("en", "fr", "en")]          // choix explicite (essais), même incomplet
    [InlineData("qps", "fr", "qps")]
    [InlineData("xx", "fr", "fr")]          // réglage inconnu : ignoré
    [InlineData(" EN ", "fr", "en")]
    public void Choix_de_la_langue(string setting, string windows, string expected) =>
        Assert.Equal(expected, Loc.Choose(setting, windows));

    [Theory]
    [MemberData(nameof(Translations))]
    public void Textes_legaux_traduits_avec_la_meme_version(string language)
    {
        // Les traductions des conditions portent la même date que le texte français de référence
        foreach (var file in new[] { "CONDITIONS", "CONFIDENTIALITE", "USAGE-PROFESSIONNEL" })
        {
            var path = Path.Combine(Root(), $"{file}.{language}.md");
            Assert.True(File.Exists(path), $"{file}.{language}.md manquant");
            // Intégré à l'exe lui-même (et non rangé à part comme ressource de langue)
            Assert.Contains($"{file}.{language}.md", typeof(Loc).Assembly.GetManifestResourceNames());
        }
        var text = File.ReadAllText(Path.Combine(Root(), $"CONDITIONS.{language}.md"));
        var culture = System.Globalization.CultureInfo.GetCultureInfo(language);
        var m = Regex.Match(text, @"\*Version of (\p{L}+ \d{1,2}, \d{4})");
        Assert.True(m.Success, $"En-tête de version introuvable dans CONDITIONS.{language}.md");
        Assert.Equal(Terms.Version, DateTime.ParseExact(m.Groups[1].Value, "MMMM d, yyyy", culture).ToString("yyyy-MM-dd"));
    }

    [Fact]
    public void Nouveautes_de_la_prochaine_version_traduites()
    {
        // Chaque nouveauté « - … » est suivie de sa traduction « EN: … » (publiée sur GitHub et dans la fiche anglaise du Store)
        var lines = File.ReadAllLines(Path.Combine(Root(), "NOUVEAUTES.md"));
        for (int i = 0; i < lines.Length; i++)
            if (Regex.IsMatch(lines[i], @"^\s*-\s+\S"))
                Assert.True(i + 1 < lines.Length && Regex.IsMatch(lines[i + 1], @"^\s+EN\s*:\s*\S"), "Traduction anglaise manquante : " + lines[i]);
    }

    [Fact]
    public void Notes_de_version_dans_la_langue_de_l_interface()
    {
        var body = "## Centre PC 1.3.0\r\n\r\n- Nouveauté\r\n\r\n<!-- en -->\r\n### English\r\n\r\n- New feature\r\n";
        Assert.Equal("## Centre PC 1.3.0\n\n- Nouveauté", AppUpdater.NotesFor(body, "fr"));
        Assert.Equal("- New feature", AppUpdater.NotesFor(body, "en"));
        Assert.Equal("- Ancienne version", AppUpdater.NotesFor("- Ancienne version", "en"));   // notes sans traduction : gardées
    }

    [Fact]
    public void Noms_des_categories_traduits_et_identifiants_stables()
    {
        Assert.Equal("Jeux", Settings.IdOf("Games"));
        Assert.Equal("Maison connectée", Settings.IdOf("Smart home"));
        Assert.Equal("Mon thème", Settings.IdOf("Mon thème"));
        Assert.Contains("Games", Settings.NamesInAllLanguages("Jeux"));
        Assert.Equal("Jeux", Settings.DisplayName("Jeux"));      // interface en français pendant les tests
    }

    [Fact]
    public void Pseudo_langue_garde_les_emplacements_et_allonge()
    {
        var p = Loc.Pseudo("Version du {0:d MMMM yyyy}, acceptée le {1:d MMMM yyyy}.");
        Assert.Contains("{0:d MMMM yyyy}", p);
        Assert.Contains("{1:d MMMM yyyy}", p);
        Assert.StartsWith("[", p);
        Assert.True(p.Length > 60);
        Assert.Equal(new[] { "{0}", "{1}" }, Loc.Placeholders("a {1} b {0:d} c").ToArray());
    }

    [Theory]
    [InlineData("fr", 0, true)]
    [InlineData("fr", 1, true)]
    [InlineData("fr", 2, false)]
    [InlineData("en", 0, false)]
    [InlineData("en", 1, true)]
    public void Singulier_et_pluriel(string language, long n, bool one) => Assert.Equal(one, Loc.IsOne(language, n));
}
