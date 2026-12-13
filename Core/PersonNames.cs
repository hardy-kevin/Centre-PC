using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace CentrePC.Core;

/// <summary>
/// Repère les noms de personnes (prénom + nom de famille) avant qu'un texte parte dans les retours d'expérience.
///
/// Listes : prénoms et noms de famille de l'Insee, plus les éditeurs et marques connus (fichier noms.gz fabriqué par
/// Outils\listes-noms.ps1, embarqué dans Centre PC ; une version plus récente et signée est reprise une fois par mois
/// depuis le catalogue). Les mêmes règles sont appliquées par le service des retours (Serveur\retours-worker.js).
///
/// Règles :
/// - un prénom suivi ou précédé d'un nom de famille (particules ignorées : « Jean de La Fontaine ») = un nom de personne ;
/// - un éditeur fait d'un seul mot qui est un nom de famille ou un prénom = une personne, sauf éditeur connu ou forme
///   d'entreprise (« Martin Software », « Dupont SARL »).
/// Sans listes (fichier absent ou illisible), <see cref="Available"/> est faux : les retours qui citent une application,
/// un éditeur ou un mot ne sont pas envoyés du tout. Dans le doute, rien.
/// </summary>
public static class PersonNames
{
    public const string Url = "https://raw.githubusercontent.com/" + AppUpdater.Owner + "/" + AppUpdater.Repo + "/main/Catalogue/noms.gz";
    private const int MaxBytes = 8 * 1024 * 1024;

    /// <summary>Particules : jamais dans les listes, ignorées entre un prénom et un nom (même liste que le script et le serveur).</summary>
    private static readonly HashSet<string> Particles = new(StringComparer.Ordinal)
        { "de", "du", "des", "la", "le", "les", "van", "von", "der", "den", "del", "della", "dos", "das", "da", "di", "el", "al", "ben", "bin", "mac", "mc", "saint", "sainte", "st", "ste" };

    /// <summary>Mots qui désignent une entreprise : un éditeur qui en contient un n'est pas une personne.</summary>
    private static readonly HashSet<string> CompanyWords = new(StringComparer.Ordinal)
    {
        "inc", "ltd", "llc", "llp", "plc", "sa", "sas", "sasu", "sarl", "eurl", "sci", "gmbh", "ag", "kg", "bv", "nv", "srl", "spa", "oy", "ab", "as", "kk",
        "corp", "corporation", "co", "company", "limited", "group", "groupe", "holding", "software", "logiciels", "games", "game", "studio", "studios",
        "technologies", "technology", "tech", "labs", "lab", "interactive", "entertainment", "digital", "media", "systems", "solutions", "services",
        "foundation", "fondation", "association", "project", "team", "community", "electronics", "industries", "international", "network", "networks",
        "incorporated", "pbc", "pty", "private", "fz", "app", "apps", "mobile", "browser", "audio", "video", "music", "laboratories", "laboratory",
        "informatique", "web", "cloud", "security", "soft", "consulting", "design", "works", "productions", "publishing", "editions", "edition",
        "ventures", "partners", "agency", "developer", "developers", "dev"
    };

    private static HashSet<string> _first = new(), _last = new(), _known = new();
    private static int _version;
    private static bool _loaded;
    private static readonly object Gate = new();

    /// <summary>Listes chargées et complètes : les filtres peuvent laisser passer un nom d'application ou d'éditeur.</summary>
    public static bool Available { get { EnsureLoaded(); return _first.Count > 0 && _last.Count > 0; } }
    public static int Version { get { EnsureLoaded(); return _version; } }

    // ------------------------------------------------------------------ règles
    /// <summary>Minuscules sans accents (« Éléonore » → « eleonore »), comme le script et le serveur.</summary>
    public static string Fold(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("Œ", "OE").Replace("œ", "oe").Replace("Æ", "AE").Replace("æ", "ae").Replace("ß", "ss");
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        // Syllabes coréennes recomposées ; sigma final grec ramené au sigma ordinaire (« ΝΙΚΟΣ » = « Νίκος »)
        return sb.ToString().ToLowerInvariant().Normalize(NormalizationForm.FormC).Replace('ς', 'σ');
    }

    /// <summary>Mot replié : lettres a-z s'il est en écriture latine, sinon ses lettres dans son écriture (« Иван » → « иван »).</summary>
    public static string FoldWord(string word)
    {
        var f = Fold(word);
        return Regex.IsMatch(f, "[a-z]") ? Regex.Replace(f, "[^a-z]", "") : Regex.Replace(f, @"[^\p{L}\p{M}]", "");
    }

    /// <summary>Lettre d'une écriture non latine : cyrillique, grec, arabe, hébreu, écritures indiennes, chinois, japonais, coréen…</summary>
    private static bool IsOtherScript(char c) =>
        c >= 0x370 && char.IsLetter(c) && !(c >= 0x1E00 && c <= 0x1EFF) && !(c >= 0x2C60 && c <= 0x2C7F)
        && !(c >= 0xA720 && c <= 0xA7FF) && !(c >= 0xAB30 && c <= 0xAB6F) && !(c >= 0xFF21 && c <= 0xFF5A);

    /// <summary>Le texte contient-il des lettres d'une autre écriture que l'alphabet latin ?</summary>
    public static bool HasOtherScript(string text) => !string.IsNullOrEmpty(text) && Fold(text).Any(IsOtherScript);

    /// <summary>Idéogrammes chinois, kana japonais, syllabes coréennes : noms écrits sans espace.</summary>
    private static bool IsCjk(char c) => (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF) || (c >= 0x3040 && c <= 0x30FF) || (c >= 0xAC00 && c <= 0xD7AF);
    private static bool IsCjkWord(string w) => w.Length > 0 && w.All(IsCjk);

    /// <summary>
    /// Nom complet écrit d'un seul tenant en chinois, japonais ou coréen, au début du mot : nom de famille (1 ou 2 signes)
    /// puis prénom (« 김민준 », « 山田太郎 », aussi suivi d'une particule : « 김민준의 »). Renvoie sa longueur, 0 sinon.
    /// </summary>
    private static int CjkNameLength(string w)
    {
        if (!IsCjkWord(w)) return 0;
        // Nom chinois de 2 ou 3 idéogrammes commençant par un nom de famille très courant (« 王伟 », « 李娜 ») : les prénoms
        // chinois, trop variés, manquent aux listes. Un mot ordinaire qui commence ainsi est écarté aussi, par prudence.
        if ((w.Length == 2 || w.Length == 3) && w.All(IsHan) && ChineseSurnames.Contains(w[0])) return w.Length;
        bool korean = w[0] >= 0xAC00;
        for (int n = Math.Min(w.Length, 5); n >= 2; n--)
            for (int k = 1; k <= 2 && k < n; k++)
            {
                int p = n - k;
                if (p < (korean ? 2 : 1) || p > 3) continue;
                if (_last.Contains(w[..k]) && _first.Contains(w.Substring(k, p))) return n;
            }
        return 0;
    }

    /// <summary>Noms de famille chinois les plus portés (même liste que NOMS_CHINOIS dans Serveur/filtres.js).</summary>
    private const string ChineseSurnames = "王李张刘陈杨黄赵吴周徐孙马朱胡郭何高林罗郑梁谢宋唐许韩冯邓曹彭曾肖田董袁潘于蒋蔡余杜叶程苏魏吕丁任沈姚卢姜崔钟谭陆汪范金石廖贾夏韦付方白邹孟熊秦邱江尹薛闫段雷侯龙史陶黎贺顾毛郝龚邵万钱严覃武戴莫孔向汤";
    private static bool IsHan(char c) => (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF);

    /// <summary>Prénom au possessif (« Emma's Photos ») ; famille suivie d'un nom (« Compta famille Martin »).</summary>
    private static readonly Regex Possessive = new(@"(?<!\p{L})(\p{Lu}\p{Ll}+)['’]s(?!\p{L})", RegexOptions.None, TimeSpan.FromSeconds(1));
    private static readonly Regex Family = new(@"(?<!\p{L})(?:[Ff]amille|[Ff]amily|[Ff]amilie|[Ff]amilia|[Ff]amiglia)\s+(\p{Lu}\p{Ll}+)", RegexOptions.None, TimeSpan.FromSeconds(1));

    /// <summary>Initiale(s) suivie(s) d'un nom (« J. Dupont », « J.-P. Martin ») : une personne, même au nom rare.</summary>
    private static readonly Regex Initials = new(@"(?<!\p{L})\p{Lu}\.(?:\s?-?\p{Lu}\.)*\s?\p{Lu}\p{Ll}{2,}", RegexOptions.None, TimeSpan.FromSeconds(1));

    /// <summary>Prénom en fin de nom, après « de », « chez », « pour », « by »… (« Photos de Léa ») : le nom de famille n'est pas utile.</summary>
    private static readonly Regex FirstNameAtEnd = new(@"(?:^|[\s(])(?:de|d['’]|chez|pour|by|von|di|da)\s*(\p{Lu}\p{Ll}+)\s*$", RegexOptions.None, TimeSpan.FromSeconds(1));

    /// <summary>Mots du texte (position, longueur, forme repliée), particules et mots de moins de 3 lettres écartés.</summary>
    private static List<(int index, int length, string word)> Words(string text)
    {
        var res = new List<(int, int, string)>();
        foreach (Match m in Regex.Matches(text ?? "", @"[\p{L}\p{M}]+"))
        {
            var f = FoldWord(m.Value);
            if ((f.Length >= 3 || IsCjkWord(f)) && !Particles.Contains(f)) res.Add((m.Index, m.Length, f));
        }
        return res;
    }

    private static bool IsPair(string a, string b) => (_first.Contains(a) && _last.Contains(b)) || (_last.Contains(a) && _first.Contains(b));

    /// <summary>
    /// Le texte contient-il un nom de personne ? Prénom suivi ou précédé d'un nom de famille (dans toutes les écritures
    /// des listes), nom chinois, japonais ou coréen écrit d'un seul tenant, initiale suivie d'un nom (« J. Dupont »),
    /// ou prénom en fin de nom (« Photos de Léa »).
    /// </summary>
    public static bool HasFullName(string text)
    {
        if (!Available || string.IsNullOrWhiteSpace(text)) return false;
        var w = Words(text);
        for (int i = 0; i + 1 < w.Count; i++)
            if (IsPair(w[i].word, w[i + 1].word)) return true;
        if (w.Any(x => CjkNameLength(x.word) > 0)) return true;
        if (Initials.IsMatch(text)) return true;
        var end = FirstNameAtEnd.Match(text);
        if (end.Success && _first.Contains(FoldWord(end.Groups[1].Value))) return true;
        if (Possessive.Matches(text).Any(m => _first.Contains(FoldWord(m.Groups[1].Value)))) return true;
        return Family.Matches(text).Any(m => _last.Contains(FoldWord(m.Groups[1].Value)));
    }

    /// <summary>Remplace chaque paire prénom + nom par %NOM% ; le reste du texte est gardé.</summary>
    public static string MaskFullNames(string text)
    {
        if (!Available || string.IsNullOrWhiteSpace(text)) return text;
        var w = Words(text);
        var spans = new List<(int start, int end)>();
        for (int i = 0; i < w.Count; i++)
        {
            if (i + 1 < w.Count && IsPair(w[i].word, w[i + 1].word))
            {
                spans.Add((w[i].index, w[i + 1].index + w[i + 1].length));
                i++;
            }
            else if (CjkNameLength(w[i].word) is var n && n > 0) spans.Add((w[i].index, w[i].index + n));
        }
        var sb = new StringBuilder(text);
        foreach (var (start, end) in spans.OrderByDescending(s => s.start))
            sb.Remove(start, end - start).Insert(start, "%NOM%");
        return Initials.Replace(sb.ToString(), "%NOM%");
    }

    /// <summary>Éditeur connu (liste du fichier des noms, organismes des documents, catalogue signé).</summary>
    public static bool IsKnownPublisher(string publisher)
    {
        var f = Regex.Replace(Fold(publisher), "[^a-z0-9]+", " ").Trim();
        if (f.Length == 0) return false;
        return _known.Contains(f) || _known.Contains(f.Replace(" ", ""))
               || RemoteCatalog.Publishers.Any(p => Regex.Replace(Fold(p), "[^a-z0-9]+", " ").Trim() == f);
    }

    /// <summary>
    /// Éditeur qui désigne une personne : nom de personne (voir <see cref="HasFullName"/>), un seul mot qui est un prénom
    /// ou un nom de famille, ou 2 à 3 mots qui ont la forme d'un nom (« Greson Parichha », « DavidXanatos »), même absents
    /// des listes ; un éditeur écrit dans une autre écriture que l'alphabet latin, sauf s'il est connu. Un éditeur connu
    /// ou une forme d'entreprise n'est pas une personne. Sans listes : vrai (rien n'est envoyé).
    /// Une entreprise peut être prise pour une personne : son nom n'est alors pas envoyé (moins de données plutôt qu'un risque).
    /// </summary>
    public static bool IsPersonPublisher(string publisher)
    {
        if (string.IsNullOrWhiteSpace(publisher)) return false;
        if (!Available) return true;
        if (HasFullName(publisher)) return true;
        if (HasOtherScript(publisher)) return !IsKnownPublisher(publisher);
        var tokens = Regex.Matches(Fold(publisher), "[a-z0-9]+").Select(m => m.Value).ToList();
        if (tokens.Any(CompanyWords.Contains) || IsKnownPublisher(publisher)) return false;
        var words = tokens.Where(t => t.Length >= 3 && !Particles.Contains(t) && !t.All(char.IsDigit)).ToList();
        if (words.Count == 1 && (_last.Contains(words[0]) || _first.Contains(words[0]))) return true;
        return LooksLikePerson(publisher);
    }

    /// <summary>2 ou 3 mots de lettres, chacun avec une majuscule initiale, sans mot d'un éditeur connu ; nom collé seulement s'il commence par un prénom.</summary>
    private static bool LooksLikePerson(string publisher)
    {
        var split = Regex.Replace(publisher.Trim(), @"(?<=\p{Ll})(?=\p{Lu})", " ");
        var w = split.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        if (w.Length < 2 || w.Length > 3) return false;
        if (!w.All(x => Regex.IsMatch(x, @"^\p{Lu}(?:\p{Ll}+|\p{Lu}+)(?:[-'’]\p{Lu}?\p{Ll}+)*$"))) return false;
        var f = w.Select(FoldWord).ToList();
        if (f.Any(x => CompanyWords.Contains(x) || _known.Contains(x))) return false;
        if (split != publisher.Trim() && !_first.Contains(f[0])) return false;
        return true;
    }

    // ------------------------------------------------------------------ chargement
    private static string CachePath => Path.Combine(Settings.DataDir, "noms.gz");

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        lock (Gate)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                using var s = typeof(PersonNames).Assembly.GetManifestResourceStream("noms.gz");
                if (s != null) { using var ms = new MemoryStream(); s.CopyTo(ms); Load(ms.ToArray()); }
            }
            catch (Exception ex) { Log.Info("Listes de noms embarquées illisibles : " + ex.Message); }
            // Version plus récente reçue du catalogue (signature revérifiée à chaque lancement)
            try
            {
                if (File.Exists(CachePath) && File.Exists(CachePath + ".sig")
                    && RemoteCatalog.Verify(File.ReadAllBytes(CachePath), File.ReadAllText(CachePath + ".sig"), RemoteCatalog.PublicKeys))
                {
                    var bytes = File.ReadAllBytes(CachePath);
                    if (ReadVersion(bytes) > _version) Load(bytes);
                }
            }
            catch (Exception ex) { Log.Info("Listes de noms reçues illisibles : " + ex.Message); }
        }
    }

    private static string Decompress(byte[] gz)
    {
        using var z = new GZipStream(new MemoryStream(gz), CompressionMode.Decompress);
        using var r = new StreamReader(z, Encoding.UTF8);
        return r.ReadToEnd();
    }

    private static int ReadVersion(byte[] gz)
    {
        try
        {
            var head = Decompress(gz);
            if (!head.StartsWith("CentrePC-noms 1\n", StringComparison.Ordinal)) return 0;
            var m = Regex.Match(head[..Math.Min(200, head.Length)], @"\nversion=(\d{8})\n");
            return m.Success ? int.Parse(m.Groups[1].Value) : 0;
        }
        catch { return 0; }
    }

    /// <summary>Lit un fichier noms.gz ; remplace les listes seulement s'il est complet.</summary>
    private static bool Load(byte[] gz)
    {
        var text = Decompress(gz);
        if (!text.StartsWith("CentrePC-noms 1\n", StringComparison.Ordinal)) return false;
        HashSet<string> first = new(StringComparer.Ordinal), last = new(StringComparer.Ordinal), known = new(StringComparer.Ordinal);
        HashSet<string> current = null;
        int version = 0;
        foreach (var raw in text.Split('\n'))
        {
            var l = raw.Trim();
            if (l.Length == 0) continue;
            if (l.StartsWith("version=")) { int.TryParse(l[8..], out version); continue; }
            current = l switch { "[prenoms]" => first, "[noms]" => last, "[editeurs]" => known, _ => current };
            if (l[0] == '[' || current == null) continue;
            current.Add(l);
        }
        if (first.Count < 1000 || last.Count < 1000) return false;
        // Organismes reconnus dans les documents : éditeurs connus eux aussi
        foreach (var n in DocNaming.IssuerNames) known.Add(Regex.Replace(Fold(n), "[^a-z0-9]+", " ").Trim());
        (_first, _last, _known, _version) = (first, last, known, version);
        return true;
    }

    /// <summary>Tests : listes réduites.</summary>
    internal static void UseForTests(IEnumerable<string> first, IEnumerable<string> last, IEnumerable<string> known = null)
    {
        lock (Gate)
        {
            _first = first.Select(Fold).ToHashSet(StringComparer.Ordinal);
            _last = last.Select(Fold).ToHashSet(StringComparer.Ordinal);
            _known = (known ?? Enumerable.Empty<string>()).Concat(DocNaming.IssuerNames)
                .Select(k => Regex.Replace(Fold(k), "[^a-z0-9]+", " ").Trim()).ToHashSet(StringComparer.Ordinal);
            _version = 1;
            _loaded = true;
        }
    }

    /// <summary>Tests : recharge les listes embarquées (fichier réel).</summary>
    internal static bool ReloadEmbedded()
    {
        lock (Gate) { _first = new(); _last = new(); _known = new(); _version = 0; _loaded = false; }
        return Available;
    }

    // ------------------------------------------------------------------ mise à jour mensuelle
    /// <summary>
    /// Une fois par mois au plus (si le catalogue est activé) : reprend la liste publiée si elle est signée et plus récente.
    /// Simple lecture d'un fichier public : aucune donnée n'est envoyée.
    /// </summary>
    public static async Task<bool> RefreshAsync(DateTime now)
    {
        if (!RemoteCatalog.Active || !Settings.Current.RemoteCatalog) return false;
        if (Settings.Current.NamesChecked is DateTime last && (now - last).TotalDays < 30) return false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = MaxBytes };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"CentrePC/{AppUpdater.Current}");
            var signature = (await http.GetStringAsync(Url + ".sig")).Trim();
            var content = await http.GetByteArrayAsync(Url);
            Settings.Current.NamesChecked = now;
            Settings.Save();
            if (!RemoteCatalog.Verify(content, signature, RemoteCatalog.PublicKeys)) { Log.Info("Listes de noms : signature refusée"); return false; }
            int v = ReadVersion(content);
            EnsureLoaded();
            if (v <= _version) return false;
            lock (Gate) { if (!Load(content)) return false; }
            File.WriteAllBytes(CachePath, content);
            File.WriteAllText(CachePath + ".sig", signature);
            Log.Info($"Listes de noms : version {v} reçue");
            return true;
        }
        catch (Exception ex) { Log.Info("Listes de noms : téléchargement impossible : " + ex.GetType().Name + " " + ex.Message); return false; }
    }
}
