using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace CentrePC.Core;

/// <summary>Programme d'installation dont l'application est déjà installée.</summary>
public sealed record UsedInstaller(string Path, long Bytes, string InstalledAs);

/// <summary>Fichiers identiques (même contenu, octet pour octet).</summary>
public sealed class DuplicateGroup
{
    public long Size { get; init; }
    public string Hash { get; init; }
    public List<string> Paths { get; } = new();
    /// <summary>Place gagnée en ne gardant qu'un exemplaire.</summary>
    public long Waste => Size * (Paths.Count - 1);
}

/// <summary>
/// Recherche de place gagnable dans les fichiers de l'utilisateur : programmes d'installation déjà utilisés, fichiers en
/// double. Lecture seule : rien n'est supprimé ici, l'utilisateur choisit ensuite ce qui part à la Corbeille.
/// </summary>
public static class SpaceFinder
{
    public const long MinDuplicate = 50L << 20;
    private const FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x400000 | (FileAttributes)0x40000;

    // ------------------------------------------------------------------ programmes d'installation déjà utilisés

    private static readonly string[] InstallerExt = { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle" };

    /// <summary>Mots qui ne désignent pas une application (« setup », « x64 », version…), retirés avant comparaison.</summary>
    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "setup", "install", "installer", "installation", "x64", "x86", "amd64", "arm64", "win", "win32", "win64", "windows",
        "full", "offline", "online", "web", "latest", "release", "stable", "user", "system", "portable", "bit", "64bit", "32bit",
        "en", "us", "fr", "fr-fr", "en-us", "multi", "lang", "msi", "exe", "x", "v", "beta", "final", "update"
    };

    /// <summary>Mots trop généraux pour reconnaître une application à eux seuls.</summary>
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "driver", "drivers", "tool", "tools", "app", "apps", "client", "launcher", "player", "pro", "free", "the", "for", "and",
        "microsoft", "software", "manager", "service", "services", "runtime", "redistributable", "package", "helper", "studio",
        "center", "centre", "edition", "plus", "lite", "desktop", "pc", "file", "files", "media"
    };

    /// <summary>Mots significatifs d'un nom (« ChromeSetup_120.0.1 x64 » → chrome).</summary>
    internal static List<string> Words(string name, bool splitCamel = true)
    {
        if (string.IsNullOrWhiteSpace(name)) return new();
        var s = Regex.Replace(name, @"\([^)]*\)", " ");                        // « (x64 fr) »
        if (splitCamel) s = Regex.Replace(s, @"(?<=[a-z])(?=[A-Z])", " ");     // ChromeSetup → Chrome Setup (mais WinRAR → Win RAR : voir MatchInstalled)
        s = Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\d]+", " ");
        return s.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(w => !Noise.Contains(w) && !Regex.IsMatch(w, @"^v?\d+[a-z]?$"))
                .ToList();
    }

    /// <summary>
    /// Application installée correspondant à un programme d'installation, ou null. Tous les mots significatifs du nom du
    /// fichier (ou du produit inscrit dans le fichier) doivent se retrouver dans le nom de l'application, et au moins un de
    /// ces mots doit être assez précis (pas « driver », « update »…). Dans le doute, aucune correspondance.
    /// </summary>
    public static string MatchInstalled(string fileName, string productName, IEnumerable<string> installedNames)
    {
        // Chaque nom est lu deux fois : mots coupés aux majuscules (« ChromeSetup » → chrome) et tel quel (« WinRAR » → winrar,
        // que la coupure transformait en « win rar » et qui ne correspondait plus à « winrar-x64-730.exe »).
        var file = System.IO.Path.GetFileNameWithoutExtension(fileName);
        var candidates = new[] { Words(file), Words(file, false), Words(productName), Words(productName, false) }
            .Where(w => w.Count > 0 && w.Any(x => !Generic.Contains(x) && x.Length >= 3) && string.Concat(w).Length >= 4).ToList();
        if (candidates.Count == 0) return null;
        foreach (var name in installedNames)
        {
            var words = Words(name).Concat(Words(name, false)).ToList();
            if (words.Count == 0) continue;
            var set = new HashSet<string>(words);
            if (candidates.Any(c => c.All(set.Contains))) return name;
        }
        return null;
    }

    /// <summary>
    /// Programmes d'installation des dossiers donnés dont l'application est installée, pas en cours d'utilisation et
    /// d'au moins 2 minutes (le temps que le navigateur et l'antivirus le relâchent). Avant : une heure, ce qui cachait
    /// l'installateur qu'on venait d'utiliser.
    /// </summary>
    public static List<UsedInstaller> FindUsedInstallers(IEnumerable<string> folders, IReadOnlyCollection<string> installedNames, DateTime now, CancellationToken ct)
    {
        var found = new List<UsedInstaller>();
        var names = installedNames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var opt = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var folder in folders.Where(Directory.Exists))
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", opt))
            {
                ct.ThrowIfCancellationRequested();
                if (!InstallerExt.Contains(f.Extension.ToLowerInvariant()) || (f.Attributes & CloudOnly) != 0) continue;
                if (now - f.LastWriteTime < TimeSpan.FromMinutes(2) || InUse(f.FullName)) continue;
                string product = null;
                if (f.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    try { product = FileVersionInfo.GetVersionInfo(f.FullName).ProductName; } catch { }
                var match = MatchInstalled(f.Name, product, names);
                if (match != null) found.Add(new UsedInstaller(f.FullName, f.Length, match));
            }
        return found.OrderByDescending(i => i.Bytes).ToList();
    }

    /// <summary>Fichier ouvert par un programme (installation en cours…) : laissé de côté.</summary>
    internal static bool InUse(string path)
    {
        try { using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); return false; }
        catch (IOException) { return true; }
        catch { return false; }
    }

    // ------------------------------------------------------------------ fichiers en double

    /// <summary>Dossiers jamais parcourus pour les doublons : Windows, programmes, données des applications, Corbeille, jeux.</summary>
    internal static bool SkipFolder(DirectoryInfo d)
    {
        if ((d.Attributes & FileAttributes.ReparsePoint) != 0 && d.LinkTarget != null) return true;
        if ((d.Attributes & (FileAttributes.System | FileAttributes.Hidden)) == (FileAttributes.System | FileAttributes.Hidden)) return true;
        var name = d.Name;
        if (name.StartsWith("$") || name.Equals("AppData", StringComparison.OrdinalIgnoreCase) || name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)
            || name.Equals(".git", StringComparison.OrdinalIgnoreCase) || name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
        {
            var p = Environment.GetFolderPath(f);
            if (!string.IsNullOrEmpty(p) && StorageOverview.Same(p, d.FullName)) return true;
        }
        // Bibliothèques de jeux et dossiers de programmes : des fichiers identiques y sont normaux
        return d.Parent?.Parent == null && StorageOverview.LooksLikeAppsFolder(d.FullName);
    }

    /// <summary>
    /// Fichiers identiques d'au moins <paramref name="minSize"/> octets sous les dossiers donnés : même taille, puis même
    /// début et même fin, puis même empreinte SHA-256 du contenu entier. Les fichiers gardés seulement dans le nuage sont
    /// ignorés (ils n'occupent pas le disque).
    /// </summary>
    /// <summary>Avancement : fichiers parcourus, puis octets déjà comparés sur le total à comparer (0 pendant le parcours).</summary>
    public readonly record struct DuplicateProgress(int Files, long Done, long Total);

    public static List<DuplicateGroup> FindDuplicates(IEnumerable<string> roots, long minSize, IProgress<DuplicateProgress> progress, CancellationToken ct)
    {
        var bySize = new Dictionary<long, List<string>>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        var opt = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var root in roots.Where(Directory.Exists))
        {
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(root));
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                IEnumerable<FileSystemInfo> entries;
                try { entries = dir.EnumerateFileSystemInfos("*", opt).ToList(); } catch { continue; }
                foreach (var e in entries)
                {
                    if (e is DirectoryInfo sub) { if (!SkipFolder(sub)) stack.Push(sub); continue; }
                    if (e is not FileInfo f) continue;
                    if (++count % 500 == 0) progress?.Report(new(count, 0, 0));
                    if ((f.Attributes & (CloudOnly | FileAttributes.ReparsePoint)) != 0) continue;
                    long len;
                    try { len = f.Length; } catch { continue; }
                    if (len < minSize || !seen.Add(f.FullName)) continue;
                    if (!bySize.TryGetValue(len, out var l)) bySize[len] = l = new();
                    l.Add(f.FullName);
                }
            }
        }
        progress?.Report(new(count, 0, 0));
        // Quelques extraits répartis dans le fichier d'abord (rapide), contenu entier ensuite, seulement pour les candidats
        var candidates = bySize.Where(kv => kv.Value.Count > 1)
            .Select(kv => (size: kv.Key, quick: kv.Value.GroupBy(p => Sample(p, ct)).Where(g => g.Key != null && g.Count() > 1).ToList()))
            .Where(c => c.quick.Count > 0).ToList();
        long total = candidates.Sum(c => c.size * c.quick.Sum(g => (long)g.Count())), done = 0;
        progress?.Report(new(count, 0, total));
        var groups = new List<DuplicateGroup>();
        foreach (var (size, quicks) in candidates)
        {
            foreach (var quick in quicks)
                foreach (var full in quick.GroupBy(p =>
                         {
                             long start = done, last = done;
                             var h = FullHash(p, ct, n =>
                             {
                                 done += n;
                                 if (done - last >= 128L << 20) { last = done; progress?.Report(new(count, done, total)); }
                             });
                             done = start + size;
                             progress?.Report(new(count, done, total));
                             return h;
                         })
                                          .Where(g => g.Key != null && g.Count() > 1))
                {
                    var g = new DuplicateGroup { Size = size, Hash = full.Key };
                    g.Paths.AddRange(full.OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
                    groups.Add(g);
                }
        }
        return groups.OrderByDescending(g => g.Waste).ToList();
    }

    private static string Sample(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            const int chunk = 1 << 14;
            var buf = new byte[chunk * 5];
            int used = 0;
            long len = s.Length;
            foreach (var at in new[] { 0L, len / 4, len / 2, len * 3 / 4, Math.Max(0, len - chunk) })
            {
                s.Seek(at, SeekOrigin.Begin);
                used += s.Read(buf, used, Math.Min(chunk, buf.Length - used));
            }
            return len + ":" + Convert.ToHexString(SHA256.HashData(buf.AsSpan(0, used)));
        }
        catch { return null; }
    }

    public static string FullHash(string path, CancellationToken ct, Action<int> read = null)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 20];
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); sha.AppendData(buf, 0, n); read?.Invoke(n); }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>Dossiers de l'utilisateur à comparer (sans doublon de dossier), tous disques confondus.</summary>
    public static List<string> UserRoots()
    {
        var kept = new List<string>();
        foreach (var (_, p) in StorageOverview.UserFolders())
        {
            if (string.IsNullOrEmpty(p) || !Directory.Exists(p)) continue;
            if (kept.Any(k => StorageOverview.Same(k, p) || StorageOverview.Under(p, k))) continue;
            kept.RemoveAll(k => StorageOverview.Under(k, p));
            kept.Add(p.TrimEnd('\\'));
        }
        return kept;
    }
}
