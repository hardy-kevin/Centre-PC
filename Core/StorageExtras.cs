using System.Diagnostics;
using System.Management;
using Microsoft.Win32;

namespace CentrePC.Core;

/// <summary>
/// Fichiers de Windows qui prennent de la place : ancienne version gardée après une mise à niveau (retirée par l'outil de
/// Windows), composants remplacés par des mises à jour (nettoyés par DISM, avec l'accord de l'utilisateur et l'autorisation
/// de Windows), points de restauration (taille affichée, jamais supprimés par Centre PC).
/// </summary>
public static class WindowsFiles
{
    /// <summary>Windows garde 10 jours la possibilité de revenir à la version précédente.</summary>
    public const int RollbackDays = 10;

    public static string SystemRoot => Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\";

    /// <summary>Dossier de l'ancienne version de Windows, ou null s'il n'existe pas.</summary>
    public static string OldWindows(string root = null)
    {
        var p = Path.Combine(root ?? SystemRoot, "Windows.old");
        return Directory.Exists(p) ? p : null;
    }

    /// <summary>Mise à niveau récente (moins de 10 jours) : retirer l'ancienne version empêcherait d'y revenir.</summary>
    public static bool RecentUpgrade(DateTime created, DateTime now) => (now - created).TotalDays < RollbackDays;

    /// <summary>Place réservée aux points de restauration sur tous les disques (octets), si Windows la donne (souvent réservé aux administrateurs).</summary>
    public static long? RestorePointsBytes()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT UsedSpace FROM Win32_ShadowStorage");
            long total = 0; bool any = false;
            foreach (ManagementObject o in s.Get()) using (o) { total += Convert.ToInt64(o["UsedSpace"] ?? 0); any = true; }
            return any ? total : 0;
        }
        catch { return null; }
    }

    /// <summary>
    /// Nettoyage des composants de Windows remplacés par des mises à jour (DISM, outil de Windows), avec l'autorisation de
    /// Windows. Rend le code de sortie, ou null si l'utilisateur a refusé l'autorisation.
    /// </summary>
    public static async Task<int?> CleanComponentsAsync()
    {
        try
        {
            var psi = new ProcessStartInfo(Native.SystemTool("dism.exe"), "/Online /Cleanup-Image /StartComponentCleanup")
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            using var p = Process.Start(psi);
            if (p == null) return -1;
            await p.WaitForExitAsync();
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>DISM a réussi (3010 : réussi, redémarrage demandé).</summary>
    public static bool Succeeded(int? code) => code is 0 or 3010;
}

/// <summary>
/// Déplacements qui libèrent durablement le disque de Windows : fichiers OneDrive gardés sur le PC, dossiers personnels
/// lourds et bibliothèque Steam vers un disque plus libre. Centre PC ne déplace rien : il montre la place en jeu et ouvre
/// l'outil de Windows ou du lanceur qui le fait (et sait le défaire).
/// </summary>
public static class StorageMoves
{
    /// <summary>Taille minimale pour proposer un déplacement.</summary>
    public const long MinMove = 10L << 30;

    /// <summary>
    /// Autre disque qui peut accueillir <paramref name="bytes"/> en gardant de la marge (20 % de plus et 20 Go libres après) :
    /// celui qui a le plus de place. Null s'il n'y en a pas.
    /// </summary>
    public static string BestTarget(IEnumerable<(string Name, long Free, bool System)> drives, long bytes) =>
        drives.Where(d => !d.System && d.Free >= bytes * 1.2 + (20L << 30)).OrderByDescending(d => d.Free).Select(d => d.Name).FirstOrDefault();

    /// <summary>Disques internes prêts : nom, place libre, disque de Windows ou non.</summary>
    public static List<(string Name, long Free, bool System)> Drives()
    {
        var res = new List<(string, long, bool)>();
        foreach (var d in DriveInfo.GetDrives())
            try { if (d.DriveType == DriveType.Fixed && d.IsReady) res.Add((d.Name, d.AvailableFreeSpace, string.Equals(d.Name, WindowsFiles.SystemRoot, StringComparison.OrdinalIgnoreCase))); }
            catch { }
        return res;
    }

    /// <summary>Dossiers OneDrive de l'utilisateur (personnel et professionnel), sans doublon.</summary>
    public static List<string> OneDriveFolders() =>
        new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }.Select(Environment.GetEnvironmentVariable)
            .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p)).Select(p => Path.GetFullPath(p).TrimEnd('\\'))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Jeux de la bibliothèque Steam principale (« steamapps\common »), s'il y en a une.</summary>
    public static string SteamGames()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (k?.GetValue("SteamPath") is not string steam || string.IsNullOrWhiteSpace(steam)) return null;
            var common = Path.Combine(steam.Replace('/', '\\'), "steamapps", "common");
            return Directory.Exists(common) ? common : null;
        }
        catch { return null; }
    }

    /// <summary>Même disque (« C:\… » et « c:\ »).</summary>
    public static bool OnDrive(string path, string drive) =>
        path != null && string.Equals(Path.GetPathRoot(path), drive, StringComparison.OrdinalIgnoreCase);
}
