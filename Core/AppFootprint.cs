using System.Collections.Concurrent;
using Microsoft.Win32;

namespace CentrePC.Core;

/// <summary>
/// Place occupée par une application sur le disque. <see cref="DataBytes"/> : données gardées pour l'utilisateur (applications
/// du Store). <see cref="NestedBytes"/> : applications installées dans son dossier (bibliothèque de jeux d'un lanceur…),
/// comptées à part et retirées de <see cref="Bytes"/>.
/// </summary>
public sealed record Footprint(long Bytes, long DataBytes, bool Estimated, string Folder)
{
    public long NestedBytes { get; init; }
    public int NestedApps { get; init; }
    /// <summary>Bibliothèque de jeux d'un lanceur (Steam : « steamapps ») : tous ses jeux, listés ou non, comptés à part.</summary>
    public string Library { get; init; }
    public long LibraryBytes { get; init; }
    /// <summary>Taille du dossier entier, applications imbriquées et bibliothèque de jeux comprises.</summary>
    public long FolderBytes => Bytes + NestedBytes + LibraryBytes;
}

/// <summary>
/// Place occupée par les applications installées et dernière utilisation connue. Lecture seule : rien n'est modifié,
/// rien n'est gardé ni envoyé (les dates d'utilisation viennent de Windows et restent sur le PC).
/// </summary>
public static class AppFootprint
{
    /// <summary>
    /// Une application installée dans le dossier d'une autre (jeux dans la bibliothèque d'un lanceur) n'est comptée qu'une
    /// fois : sa taille est retirée de celle du dossier qui la contient. Seuls les dossiers mesurés sont concernés.
    /// </summary>
    public static Footprint[] ExcludeNested(IReadOnlyList<Footprint> list)
    {
        static bool Under(string inner, string outer) =>
            inner.Length > outer.Length + 1 && inner.StartsWith(outer.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        var measured = list.Where(f => f is { Estimated: false, Folder: not null }).ToList();
        var result = new Footprint[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            var f = list[i];
            result[i] = f;
            if (f is not { Estimated: false, Folder: not null }) continue;
            // Les jeux de la bibliothèque du lanceur sont déjà retirés de sa taille : pas une seconde fois
            var inside = measured.Where(g => Under(g.Folder, f.Folder)
                                            && !(f.Library != null && (Under(g.Folder, f.Library) || g.Folder.TrimEnd('\\').Equals(f.Library.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))))
                .ToList();
            if (inside.Count == 0) continue;
            // Dossiers imbriqués les plus hauts seulement (un dossier compte déjà ce qu'il contient), chacun une fois
            long nested = inside.Where(g => !inside.Any(h => Under(g.Folder, h.Folder)))
                .GroupBy(g => g.Folder.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase).Sum(grp => grp.First().FolderBytes);
            nested = Math.Min(nested, f.Bytes + f.NestedBytes);
            result[i] = f with { Bytes = f.Bytes + f.NestedBytes - nested, NestedBytes = nested, NestedApps = inside.Count };
        }
        return result;
    }

    /// <summary>Taille lisible, dans la langue de l'interface (« 2,4 Go », « 350 Mo »).</summary>
    public static string Format(long bytes) =>
        bytes >= 1L << 40 ? $"{bytes / (double)(1L << 40):0.##} {Loc.T("Unit.TB")}"
        : bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} {Loc.T("Unit.GB")}"
        : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0} {Loc.T("Unit.MB")}"
        : bytes >= 1L << 10 ? $"{bytes / 1024.0:0} {Loc.T("Unit.KB")}"
        : $"{bytes} {Loc.T("Unit.Bytes")}";

    /// <summary>« Utilisée aujourd'hui », « il y a 12 jours », « il y a 5 mois », « il y a plus d'un an ».</summary>
    public static string LastUseText(DateTime when, DateTime now)
    {
        var days = (now.Date - when.Date).TotalDays;
        if (days < 1) return Loc.T("Models.UsedToday");
        if (days < 2) return Loc.T("Models.UsedYesterday");
        if (days < 60) return Loc.F("Models.UsedDaysAgo", (int)days);
        if (days < 365) return Loc.F("Models.UsedMonthsAgo", (int)(days / 30.4));
        return Loc.T("Models.UsedOverYear");
    }

    /// <summary>Mesures déjà faites pendant la séance (dossier → taille), pour ne pas tout recompter à chaque ouverture.</summary>
    private static readonly ConcurrentDictionary<string, (long size, DateTime at)> Measured = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Taille d'un dossier, sous-dossiers compris. Les liens et jonctions ne sont pas suivis (pas de double comptage),
    /// les fichiers illisibles sont ignorés.
    /// </summary>
    public static long FolderSize(string dir, CancellationToken ct = default)
    {
        if (Measured.TryGetValue(dir, out var m) && DateTime.UtcNow - m.at < TimeSpan.FromMinutes(10)) return m.size;
        var opt = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        long total = 0;
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opt))
        {
            ct.ThrowIfCancellationRequested();
            try { total += f.Length; } catch { }
        }
        Measured[dir] = (total, DateTime.UtcNow);
        return total;
    }

    /// <summary>
    /// Place occupée par une application (ou une suite) : dossier d'installation mesuré, sinon taille déclarée à Windows
    /// (marquée estimée). Null quand rien de fiable n'est connu : on n'invente pas de taille.
    /// </summary>
    public static Footprint Measure(IReadOnlyList<AppItem> items, UninstallPlan plan, CancellationToken ct = default)
    {
        if (plan?.Kind == UninstallKind.Store && !string.IsNullOrEmpty(plan.PackageFamily))
            return StorePackage(plan.PackageFamily, ct);
        // Dossier de l'exécutable réel d'abord, puis dossier d'installation déclaré ; jamais le dossier de l'icône ou du
        // désinstalleur (souvent un cache d'installation, qui donnerait une taille fausse)
        var folder = items.Select(i => i.InstallRoot).FirstOrDefault(d => d != null && Directory.Exists(d))
                     ?? new[] { AppUninstaller.InstallDir(plan?.Entry) }.FirstOrDefault(d => d != null && Directory.Exists(d));
        if (folder != null)
        {
            long total = FolderSize(folder, ct);
            // Lanceur de jeux : sa bibliothèque contient tous les jeux installés (des centaines de Go) ; seul le lanceur est compté
            var lib = GameLibrary(folder);
            if (lib == null) return new Footprint(total, 0, false, folder);
            long games = Math.Min(FolderSize(lib, ct), total);
            return new Footprint(total - games, 0, false, folder) { Library = lib, LibraryBytes = games };
        }
        if (plan?.Entry?.EstimatedKb > 0) return new Footprint(plan.Entry.EstimatedKb * 1024, 0, true, null);
        return null;
    }

    /// <summary>Bibliothèque de jeux rangée dans le dossier d'un lanceur (Steam : « steamapps »), ou null.</summary>
    internal static string GameLibrary(string folder)
    {
        if (string.IsNullOrEmpty(folder)) return null;
        try
        {
            var steam = Path.Combine(folder, "steamapps");
            if (Directory.Exists(steam) && File.Exists(Path.Combine(folder, "steam.exe"))) return steam;
            var ubisoft = Path.Combine(folder, "games");
            if (Directory.Exists(ubisoft) && File.Exists(Path.Combine(folder, "UbisoftConnect.exe"))) return ubisoft;
        }
        catch { }
        return null;
    }

    /// <summary>Application du Store : son paquet, plus les données qu'elle garde pour l'utilisateur.</summary>
    private static Footprint StorePackage(string family, CancellationToken ct)
    {
        try
        {
            string installed = null;
            foreach (var p in new Windows.Management.Deployment.PackageManager().FindPackagesForUser(string.Empty, family))
            {
                try { installed = p.InstalledLocation?.Path; } catch { }
                if (installed != null) break;
            }
            long app = installed != null && Directory.Exists(installed) ? FolderSize(installed, ct) : 0;
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", family);
            long own = Directory.Exists(data) ? FolderSize(data, ct) : 0;
            return app + own > 0 ? new Footprint(app + own, own, false, installed) : null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Log.Info("Taille d'une application du Store indisponible : " + ex.Message); return null; }
    }
}

/// <summary>
/// Dernière utilisation des applications, d'après ce que Windows enregistre quand on lance un programme depuis le menu
/// Démarrer, le bureau ou l'Explorateur (« UserAssist »). Lu sur le PC, jamais gardé ni envoyé. Une application absente
/// de cette liste n'est pas pour autant « jamais utilisée » (lancée autrement) : rien n'est affiché dans ce cas.
/// </summary>
public static class UsageHistory
{
    private const string Root = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist";

    /// <summary>Dossiers connus de Windows, écrits sous forme d'identifiant dans les chemins enregistrés.</summary>
    private static readonly (string guid, Func<string> path)[] KnownFolders =
    {
        ("{6D809377-6AF0-444B-8957-A3773F02200E}", () => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
        ("{905E63B6-C1BF-494E-B29C-65B732D3D21A}", () => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
        ("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", () => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)),
        ("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", () => Environment.GetFolderPath(Environment.SpecialFolder.System)),
        ("{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}", () => Environment.GetFolderPath(Environment.SpecialFolder.SystemX86)),
        ("{F38BF404-1D43-42F2-9305-67DE0B28FC23}", () => Environment.GetFolderPath(Environment.SpecialFolder.Windows)),
        ("{0139D44E-6AFE-49F2-8690-3DAFCAE6FFB8}", () => Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)),
        ("{A77F5D77-2E2B-44C3-A6A2-ABA601054A51}", () => Environment.GetFolderPath(Environment.SpecialFolder.Programs)),
        ("{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}", () => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
        ("{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}", () => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)),
        ("{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}", () => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
        ("{C4AA340D-F20F-4863-AFEF-F87EF2E6BA25}", () => Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)),
    };

    /// <summary>Chemin ou identifiant d'application → dernière utilisation (heure locale).</summary>
    public static Dictionary<string, DateTime> Read()
    {
        var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(Root);
            if (root == null) return map;
            foreach (var guid in root.GetSubKeyNames())
            {
                using var count = root.OpenSubKey(guid + @"\Count");
                if (count == null) continue;
                foreach (var name in count.GetValueNames())
                {
                    if (count.GetValue(name) is not byte[] data || LastRun(data) is not DateTime when) continue;
                    var key = Expand(Rot13(name));
                    if (!map.TryGetValue(key, out var known) || when > known) map[key] = when;
                }
            }
        }
        catch (Exception ex) { Log.Info("Dernières utilisations indisponibles : " + ex.Message); }
        return map;
    }

    /// <summary>Les noms sont enregistrés avec un simple décalage des lettres (ROT13).</summary>
    internal static string Rot13(string s) => new(s.Select(c =>
        c is >= 'a' and <= 'z' ? (char)('a' + (c - 'a' + 13) % 26) :
        c is >= 'A' and <= 'Z' ? (char)('A' + (c - 'A' + 13) % 26) : c).ToArray());

    /// <summary>Date du dernier lancement (format de Windows 7 et suivants : 72 octets, date à l'octet 60), sinon null.</summary>
    internal static DateTime? LastRun(byte[] data)
    {
        if (data == null || data.Length < 68) return null;
        long ft = BitConverter.ToInt64(data, 60);
        if (ft <= 0) return null;
        try
        {
            var d = DateTime.FromFileTimeUtc(ft).ToLocalTime();
            return d.Year >= 2005 && d <= DateTime.Now.AddDays(1) ? d : null;
        }
        catch { return null; }
    }

    /// <summary>Remplace l'identifiant de dossier connu en tête de chemin par le vrai dossier.</summary>
    internal static string Expand(string path)
    {
        foreach (var (guid, folder) in KnownFolders)
            if (path.StartsWith(guid, StringComparison.OrdinalIgnoreCase))
            {
                var f = folder();
                return string.IsNullOrEmpty(f) ? path : f.TrimEnd('\\') + path.Substring(guid.Length);
            }
        return path;
    }

    /// <summary>Dernière utilisation connue d'une application ou d'une suite (le plus récent de ses éléments), sinon null.</summary>
    public static DateTime? LastUse(IEnumerable<AppItem> items, IReadOnlyDictionary<string, DateTime> map) => LastUseEntry(items, map)?.When;

    /// <summary>Comme <see cref="LastUse"/>, avec le chemin ou l'identifiant retenu (pour la vérification des calculs).</summary>
    public static (string Key, DateTime When)? LastUseEntry(IEnumerable<AppItem> items, IReadOnlyDictionary<string, DateTime> map)
    {
        (string, DateTime)? best = null;
        foreach (var i in items)
            foreach (var k in new[] { i.Aumid, i.FilePath, i.Target })
                if (!string.IsNullOrEmpty(k) && map.TryGetValue(k, out var d) && (best == null || d > best.Value.Item2)) best = (k, d);
        return best;
    }
}
