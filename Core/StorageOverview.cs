using System.Runtime.InteropServices;

namespace CentrePC.Core;

/// <summary>Grande famille de contenu d'un disque, telle qu'un utilisateur non technique la comprend.</summary>
public enum StorageKind { MyFiles, Apps, AppData, Other, System, Free }

/// <summary>Une part du disque : famille, taille, et dossiers mesurés (vide pour « Windows et système » et « Libre », déduits).</summary>
public sealed class StoragePart
{
    public StorageKind Kind { get; init; }
    public long Bytes { get; set; }
    public List<(string Label, string Path, long Bytes)> Folders { get; } = new();
    /// <summary>Encore en cours de mesure.</summary>
    public bool Pending { get; set; }
}

/// <summary>
/// Vue d'ensemble d'un disque : vos fichiers, applications et jeux, données des applications, Windows et système, espace
/// libre. Seuls les dossiers connus sont mesurés (rapide) ; « Windows et système » est le reste de l'espace utilisé.
/// Lecture seule : rien n'est modifié, rien n'est gardé ni envoyé.
/// </summary>
public static class StorageOverview
{
    /// <summary>Dossiers de l'utilisateur, dans l'ordre d'affichage (clé de texte, dossier).</summary>
    public static List<(string Key, string Path)> UserFolders()
    {
        string K(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var list = new List<(string, string)>
        {
            ("Storage.Downloads", KnownFolder(new Guid("374DE290-123F-4565-9164-39C4925E467B")) ?? Path.Combine(K(Environment.SpecialFolder.UserProfile), "Downloads")),
            ("Storage.Videos", K(Environment.SpecialFolder.MyVideos)),
            ("Storage.Pictures", K(Environment.SpecialFolder.MyPictures)),
            ("Storage.Music", K(Environment.SpecialFolder.MyMusic)),
            ("Storage.Documents", K(Environment.SpecialFolder.MyDocuments)),
            ("Storage.Desktop", K(Environment.SpecialFolder.DesktopDirectory)),
        };
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        if (!string.IsNullOrEmpty(oneDrive)) list.Add(("Storage.OneDrive", oneDrive));
        return list;
    }

    /// <summary>Dossiers des applications et jeux sur un disque.</summary>
    public static List<string> AppFolders(string drive)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            string.IsNullOrEmpty(local) ? null : Path.Combine(local, "Programs"),
            Path.Combine(drive, "XboxGames"),
        }.Where(p => !string.IsNullOrEmpty(p)).ToList();
    }

    /// <summary>
    /// Garde les dossiers présents sur ce disque, sans doublon ni dossier compris dans un autre (Documents sauvegardé dans
    /// OneDrive : compté une fois, dans OneDrive).
    /// </summary>
    public static List<(string Key, string Path)> OnDrive(IEnumerable<(string Key, string Path)> folders, string drive)
    {
        var root = Path.GetPathRoot(drive);
        var kept = new List<(string Key, string Path)>();
        foreach (var (key, path) in folders)
        {
            if (string.IsNullOrEmpty(path)) continue;
            var p = path.TrimEnd('\\');
            if (!string.Equals(Path.GetPathRoot(p), root, StringComparison.OrdinalIgnoreCase)) continue;
            if (kept.Any(k => Same(k.Path, p) || Under(p, k.Path))) continue;
            kept.RemoveAll(k => Under(k.Path, p));
            kept.Add((key, p));
        }
        return kept;
    }

    internal static bool Same(string a, string b) => string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    internal static bool Under(string inner, string outer)
    {
        var o = outer.TrimEnd('\\') + "\\";
        return inner.Length > o.Length && inner.StartsWith(o, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Taille d'un dossier telle qu'elle occupe le disque : liens et jonctions non suivis, fichiers gardés seulement dans le
    /// nuage (OneDrive…) non comptés. Les dossiers listés dans <paramref name="exclude"/> sont sautés (comptés ailleurs).
    /// </summary>
    public static long Measure(string dir, CancellationToken ct, IReadOnlyCollection<string> exclude = null)
    {
        if (!Directory.Exists(dir)) return 0;
        const FileAttributes cloudOnly = FileAttributes.Offline | (FileAttributes)0x400000 | (FileAttributes)0x40000;
        var opt = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = 0, ReturnSpecialDirectories = false };
        long total = 0;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(dir));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var d = stack.Pop();
            try
            {
                foreach (var e in d.EnumerateFileSystemInfos("*", opt))
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && e.LinkTarget != null) continue;
                    if (e is FileInfo f) { if ((f.Attributes & cloudOnly) == 0) total += f.Length; }
                    else if (e is DirectoryInfo sub && (exclude == null || !exclude.Any(x => Same(x, sub.FullName)))) stack.Push(sub);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        return total;
    }

    /// <summary>Dossier racine d'un autre disque qui contient des jeux ou des programmes (bibliothèque d'un lanceur…).</summary>
    public static bool LooksLikeAppsFolder(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\'));
        if (System.Text.RegularExpressions.Regex.IsMatch(name,
                @"^(Program Files.*|SteamLibrary|Steam|XboxGames|WindowsApps|Epic Games|GOG Games|GOG Galaxy|Riot Games|EA Games|Ubisoft.*|Battle\.net|Blizzard.*|Games|Jeux)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return true;
        try { return Directory.Exists(Path.Combine(path, "steamapps")); } catch { return false; }
    }

    /// <summary>
    /// Parts d'un disque. <paramref name="update"/> est appelé à chaque part mesurée, pour un affichage progressif.
    /// Disque de Windows : vos fichiers, applications et jeux, données des applications ; le reste de l'espace utilisé
    /// est « Windows et système ». Autre disque : vos fichiers qui s'y trouvent, jeux et programmes, autres dossiers.
    /// </summary>
    public static List<StoragePart> Measure(DriveInfo drive, Action<List<StoragePart>> update, CancellationToken ct)
    {
        var root = drive.Name;
        long used = drive.TotalSize - drive.TotalFreeSpace;
        bool system = string.Equals(root, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);
        var mine = OnDrive(UserFolders(), root);
        var mineDirs = mine.Select(m => m.Path).ToList();
        List<(string Key, string Path)> apps, other = new(), appData = new();
        if (system)
        {
            apps = OnDrive(AppFolders(root).Select(p => ("", p)), root);
            appData = OnDrive(new[]
            {
                ("", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
                ("", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)),
            }, root);
        }
        else
        {
            // Dossiers à la racine du disque (hors dossiers du système et dossiers de l'utilisateur déjà comptés)
            var top = new List<string>();
            try
            {
                foreach (var d in new DirectoryInfo(root).EnumerateDirectories())
                {
                    if ((d.Attributes & (FileAttributes.System | FileAttributes.Hidden)) == (FileAttributes.System | FileAttributes.Hidden)) continue;
                    if (mineDirs.Any(m => Same(m, d.FullName))) continue;
                    top.Add(d.FullName);
                }
            }
            catch { }
            apps = top.Where(LooksLikeAppsFolder).Select(p => ("", p)).ToList();
            other = top.Where(p => !LooksLikeAppsFolder(p)).Select(p => ("", p)).ToList();
        }
        var parts = new List<StoragePart>
        {
            new() { Kind = StorageKind.MyFiles, Pending = mine.Count > 0 },
            new() { Kind = StorageKind.Apps, Pending = apps.Count > 0 },
            new() { Kind = StorageKind.AppData, Pending = appData.Count > 0 },
            new() { Kind = StorageKind.Other, Pending = other.Count > 0 },
            new() { Kind = StorageKind.System, Pending = true },
            new() { Kind = StorageKind.Free, Bytes = drive.TotalFreeSpace },
        };
        update?.Invoke(Snapshot(parts));
        var programs = apps.Select(a => a.Path).ToList();
        void Fill(StoragePart part, List<(string Key, string Path)> folders, List<string> exclude, bool byName)
        {
            foreach (var (key, path) in folders)
            {
                long b = Measure(path, ct, exclude);
                part.Folders.Add((byName ? Path.GetFileName(path) : key, path, b));
                part.Bytes += b;
            }
            part.Folders.Sort((x, y) => y.Bytes.CompareTo(x.Bytes));
            part.Pending = false;
            update?.Invoke(Snapshot(parts));
        }
        Fill(parts[0], mine, programs, byName: false);
        Fill(parts[1], apps, mineDirs, byName: true);
        Fill(parts[2], appData, programs.Concat(mineDirs).ToList(), byName: true);
        Fill(parts[3], other, mineDirs, byName: true);
        parts[4].Bytes = Math.Max(0, used - parts.Take(4).Sum(x => x.Bytes));
        parts[4].Pending = false;
        update?.Invoke(Snapshot(parts));
        return parts;
    }

    /// <summary>Copie pour l'affichage pendant que la mesure continue en arrière-plan.</summary>
    private static List<StoragePart> Snapshot(List<StoragePart> parts) => parts.Select(p =>
    {
        var c = new StoragePart { Kind = p.Kind, Bytes = p.Bytes, Pending = p.Pending };
        if (!p.Pending) c.Folders.AddRange(p.Folders);
        return c;
    }).ToList();

    /// <summary>Place prise par la Corbeille, tous disques confondus (0 si inconnue).</summary>
    public static long RecycleBinBytes()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            return SHQueryRecycleBin(null, ref info) == 0 ? info.i64Size : 0;
        }
        catch { return 0; }
    }

    private static string KnownFolder(Guid id)
    {
        try { return SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) == 0 ? p : null; }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]   // alignement naturel en 64 bits (shellapi.h)
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out string path);
}
