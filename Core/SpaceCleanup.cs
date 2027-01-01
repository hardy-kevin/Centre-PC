using System.Runtime.InteropServices;

namespace CentrePC.Core;

/// <summary>Nature d'un fichier, dite simplement (« Programme d'installation », « Archive »…).</summary>
public static class FileKinds
{
    public static string KeyOf(string path)
    {
        var ext = Path.GetExtension(path ?? "").ToLowerInvariant();
        return ext switch
        {
            ".exe" or ".msi" or ".msix" or ".msixbundle" or ".appx" or ".appxbundle" => "Storage.Type.Installer",
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".xz" or ".bz2" or ".cab" => "Storage.Type.Archive",
            ".iso" or ".img" or ".vhd" or ".vhdx" or ".dmg" => "Storage.Type.DiskImage",
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".webm" or ".m4v" or ".mts" => "Storage.Type.Video",
            ".jpg" or ".jpeg" or ".png" or ".heic" or ".gif" or ".bmp" or ".tif" or ".tiff" or ".raw" or ".cr2" or ".nef" or ".arw" or ".dng" => "Storage.Type.Picture",
            ".mp3" or ".flac" or ".wav" or ".m4a" or ".aac" or ".ogg" or ".wma" => "Storage.Type.Audio",
            ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".odt" or ".ods" or ".odp" or ".txt" => "Storage.Type.Document",
            _ => "Storage.Type.Other"
        };
    }
}

/// <summary>Mise à la Corbeille (récupérable), par Windows lui-même.</summary>
public static class Recycler
{
    /// <summary>Met chaque fichier à la Corbeille ; renvoie ceux qui y sont vraiment partis (absents ensuite).</summary>
    public static List<string> Send(IEnumerable<string> files)
    {
        var done = new List<string>();
        foreach (var f in files)
        {
            if (!File.Exists(f)) continue;
            try
            {
                var op = new SHFILEOPSTRUCT
                {
                    wFunc = FO_DELETE, pFrom = Path.GetFullPath(f) + "\0\0",
                    fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT | FOF_WANTNUKEWARNING
                };
                if (SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(f)) done.Add(f);
            }
            catch (Exception ex) { Log.Info("Mise à la Corbeille impossible : " + ex.Message); }
        }
        return done;
    }

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
}

/// <summary>Un groupe de fichiers temporaires sans utilité (« Fichiers temporaires des applications »…).</summary>
public sealed class TempGroup
{
    public string Key { get; init; }
    public string Folder { get; init; }
    public List<(string Path, long Bytes)> Files { get; } = new();
    public long Bytes => Files.Sum(f => f.Bytes);
}

/// <summary>
/// Fichiers temporaires sans utilité, que Centre PC peut retirer lui-même, sans droits administrateur :
/// fichiers temporaires des applications vieux de plus de 7 jours, rapports de plantage et rapports d'erreurs de Windows
/// déjà traités. Jamais les fichiers en cours d'utilisation (ils restent en place), jamais un lien ou une jonction, jamais
/// hors de ces dossiers. Suppression définitive : ces fichiers ne servent plus à rien, la Corbeille n'aurait pas de sens.
/// </summary>
public static class TempCleanup
{
    public static readonly TimeSpan MinAge = TimeSpan.FromDays(7);

    /// <summary>Dossiers concernés (clé de texte, dossier, âge minimal des fichiers).</summary>
    public static List<(string Key, string Folder, TimeSpan MinAge)> Sources()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var list = new List<(string, string, TimeSpan)>();
        var temp = Path.GetTempPath().TrimEnd('\\');
        if (IsSafeTemp(temp)) list.Add(("Storage.Temp.Apps", temp, MinAge));
        if (!string.IsNullOrEmpty(local))
        {
            list.Add(("Storage.Temp.CrashDumps", Path.Combine(local, "CrashDumps"), TimeSpan.Zero));
            list.Add(("Storage.Temp.ErrorReports", Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"), TimeSpan.Zero));
            list.Add(("Storage.Temp.ErrorReports", Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue"), MinAge));
        }
        return list;
    }

    /// <summary>
    /// Le dossier temporaire ne doit jamais être un dossier large (variable TEMP détournée vers C:\ ou le profil) :
    /// il doit s'appeler « Temp » (ou « Tmp ») et être assez profond.
    /// </summary>
    internal static bool IsSafeTemp(string dir)
    {
        if (string.IsNullOrEmpty(dir)) return false;
        var name = Path.GetFileName(dir.TrimEnd('\\'));
        int depth = dir.TrimEnd('\\').Count(c => c == '\\');
        return (name.Equals("Temp", StringComparison.OrdinalIgnoreCase) || name.Equals("Tmp", StringComparison.OrdinalIgnoreCase)) && depth >= 2;
    }

    public static List<TempGroup> Scan(DateTime now, CancellationToken ct, IEnumerable<(string Key, string Folder, TimeSpan MinAge)> sources = null)
    {
        var groups = new Dictionary<string, TempGroup>();
        foreach (var (key, folder, minAge) in sources ?? Sources())
        {
            if (!Directory.Exists(folder)) continue;
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = new TempGroup { Key = key, Folder = folder };
            foreach (var f in Files(folder, ct))
            {
                if (now - Latest(f) < minAge) continue;
                g.Files.Add((f.FullName, f.Length));
            }
        }
        return groups.Values.Where(g => g.Files.Count > 0).ToList();
    }

    /// <summary>Supprime les fichiers retenus (de nouveau vérifiés) ; renvoie la place libérée et le nombre laissé en place.</summary>
    public static (long Freed, int Kept) Clean(IEnumerable<TempGroup> groups, DateTime now, CancellationToken ct,
                                               List<(string Key, string Folder, TimeSpan MinAge)> sources = null)
    {
        sources ??= Sources();
        long freed = 0; int kept = 0;
        foreach (var g in groups)
            foreach (var (path, _) in g.Files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    // Chemin normalisé d'abord : « Temp\..\autre » ne doit pas passer pour un fichier de Temp
                    var full = Path.GetFullPath(path);
                    var src = sources.FirstOrDefault(s => s.Key == g.Key && StorageOverview.Under(full, Path.GetFullPath(s.Folder)));
                    var f = new FileInfo(full);
                    // Toujours dans un dossier prévu, pas un lien, et toujours assez ancien
                    if (src.Folder == null || !f.Exists || (f.Attributes & FileAttributes.ReparsePoint) != 0 || ThroughLink(f, src.Folder) || now - Latest(f) < src.MinAge) { kept++; continue; }
                    long len = f.Length;
                    if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
                    f.Delete();
                    freed += len;
                }
                catch (OperationCanceledException) { throw; }
                catch { kept++; }   // en cours d'utilisation : laissé en place
            }
        // Dossiers devenus vides (sous les dossiers prévus seulement)
        foreach (var (_, folder, _) in sources)
            try
            {
                if (!Directory.Exists(folder)) continue;
                foreach (var d in new DirectoryInfo(folder).EnumerateDirectories("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                             .OrderByDescending(d => d.FullName.Length))
                    try { if (now - d.LastWriteTime >= MinAge && !d.EnumerateFileSystemInfos().Any()) d.Delete(); } catch { }
            }
            catch { }
        return (freed, kept);
    }

    /// <summary>Un des dossiers entre le dossier prévu et le fichier est un lien ou une jonction (le fichier serait ailleurs en réalité).</summary>
    private static bool ThroughLink(FileInfo f, string root)
    {
        var top = Path.GetFullPath(root).TrimEnd('\\');
        for (var d = f.Directory; d != null && d.FullName.TrimEnd('\\').Length > top.Length; d = d.Parent)
            if ((d.Attributes & FileAttributes.ReparsePoint) != 0) return true;
        return false;
    }

    private static DateTime Latest(FileInfo f) => f.LastWriteTime > f.CreationTime ? f.LastWriteTime : f.CreationTime;

    private static IEnumerable<FileInfo> Files(string folder, CancellationToken ct)
    {
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        IEnumerator<FileInfo> e;
        try { e = new DirectoryInfo(folder).EnumerateFiles("*", opt).GetEnumerator(); } catch { yield break; }
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { if (!e.MoveNext()) yield break; } catch { yield break; }
            yield return e.Current;
        }
    }
}
