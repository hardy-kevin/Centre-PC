using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CentrePC.Core;

/// <summary>
/// Bibliothèques Steam lues sur le disque (fichiers de Steam, lecture seule) : retrouver un jeu installé même quand Steam
/// ne l'a pas inscrit dans « Applications installées » de Windows. Centre PC ne supprime jamais de fichiers de jeu :
/// la désinstallation est toujours faite par Steam (« steam://uninstall/… »), qui demande lui-même confirmation.
/// </summary>
public static class SteamLibrary
{
    /// <summary>Dossier de Steam, ou null si Steam n'est pas installé.</summary>
    public static string SteamPath()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (k?.GetValue("SteamPath") is not string steam || string.IsNullOrWhiteSpace(steam)) return null;
            var dir = steam.Replace('/', '\\');
            return Directory.Exists(dir) ? dir : null;
        }
        catch { return null; }
    }

    /// <summary>Dossiers « steamapps » de toutes les bibliothèques (disque principal et autres disques).</summary>
    public static List<string> Libraries(string steamPath = null)
    {
        var list = new List<string>();
        steamPath ??= SteamPath();
        if (steamPath == null) return list;
        var main = Path.Combine(steamPath, "steamapps");
        if (Directory.Exists(main)) list.Add(main);
        try
        {
            var vdf = Path.Combine(main, "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (var p in ParseLibraryPaths(File.ReadAllText(vdf)))
                {
                    var apps = Path.Combine(p, "steamapps");
                    if (Directory.Exists(apps) && !list.Contains(apps, StringComparer.OrdinalIgnoreCase)) list.Add(apps);
                }
        }
        catch { }
        return list;
    }

    private static readonly Regex PathLine = new(@"""path""\s+""([^""]{1,260})""", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex Field = new(@"""(appid|installdir|name)""\s+""([^""]{0,260})""", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex AppId = new(@"^\d{1,10}$");

    /// <summary>Chemins des bibliothèques dans « libraryfolders.vdf » (barres obliques doublées par Steam).</summary>
    internal static IEnumerable<string> ParseLibraryPaths(string vdf) =>
        PathLine.Matches(vdf ?? "").Select(m => m.Groups[1].Value.Replace(@"\\", @"\"));

    /// <summary>Numéro, dossier d'installation et nom d'un jeu lus dans son « appmanifest_*.acf ».</summary>
    internal static (string Id, string InstallDir, string Name) ParseManifest(string acf)
    {
        string id = null, dir = null, name = null;
        foreach (Match m in Field.Matches(acf ?? ""))
        {
            var key = m.Groups[1].Value.ToLowerInvariant();
            var v = m.Groups[2].Value;
            if (key == "appid" && id == null) id = v;
            else if (key == "installdir" && dir == null) dir = v.Replace(@"\\", @"\");
            else if (key == "name" && name == null) name = v;
        }
        return (id, dir, name);
    }

    /// <summary>Fichier « appmanifest » d'un jeu installé, ou null (jeu absent de toutes les bibliothèques).</summary>
    public static string Manifest(string appId, IEnumerable<string> libraries = null)
    {
        if (appId == null || !AppId.IsMatch(appId)) return null;
        foreach (var lib in libraries ?? Libraries())
        {
            var f = Path.Combine(lib, $"appmanifest_{appId}.acf");
            if (File.Exists(f)) return f;
        }
        return null;
    }

    /// <summary>
    /// Jeu Steam qui contient ce fichier (« …\steamapps\common\&lt;dossier du jeu&gt;\jeu.exe ») : numéro du jeu et son manifeste.
    /// </summary>
    public static (string Id, string Manifest) FindByPath(string path, IEnumerable<string> libraries = null)
    {
        if (string.IsNullOrEmpty(path)) return (null, null);
        foreach (var lib in libraries ?? Libraries())
        {
            var common = Path.Combine(lib, "common") + "\\";
            if (!path.StartsWith(common, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = path.Substring(common.Length);
            var cut = rest.IndexOf('\\');
            var dir = cut < 0 ? rest : rest.Substring(0, cut);
            if (dir.Length == 0) continue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(lib, "appmanifest_*.acf"))
                {
                    var m = ParseManifest(File.ReadAllText(f));
                    if (m.Id != null && AppId.IsMatch(m.Id) && string.Equals(m.InstallDir, dir, StringComparison.OrdinalIgnoreCase)) return (m.Id, f);
                }
            }
            catch { }
        }
        return (null, null);
    }
}
