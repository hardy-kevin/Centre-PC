using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace CentrePC.Core;

/// <summary>Programme d'installation téléchargé : d'où il vient (site seulement) et qui l'a signé.</summary>
public sealed record DownloadedInstaller(string Path, long Bytes, DateTime When, string Host, bool Signed, string Signer);

/// <summary>
/// Programmes d'installation récemment téléchargés : site d'origine lu dans la marque que Windows pose sur les
/// téléchargements (« Zone.Identifier », nom du site seulement), signature vérifiée par Windows (WinVerifyTrust, sans
/// connexion). Centre PC ne lance jamais l'installation lui-même en administrateur : il ouvre l'installateur comme un
/// double-clic, et Windows (SmartScreen, autorisation) fait ses contrôles habituels. Rien ne quitte le PC.
/// </summary>
public static class DownloadedInstallers
{
    public static readonly string[] Extensions = { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle" };
    private static readonly string[] Partial = { ".crdownload", ".part", ".partial", ".download", ".opdownload", ".tmp" };
    public static readonly TimeSpan Recent = TimeSpan.FromDays(7);

    public static bool IsInstaller(string path) =>
        path != null && Extensions.Contains(Path.GetExtension(path).ToLowerInvariant()) && !Partial.Any(p => path.EndsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>Site d'origine dans le contenu de « Zone.Identifier » : HostUrl, sinon ReferrerUrl ; nom du site seulement (http ou https).</summary>
    public static string ParseZoneHost(string content)
    {
        if (string.IsNullOrEmpty(content)) return null;
        string Value(string key) => content.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))?[(key.Length + 1)..];
        foreach (var url in new[] { Value("HostUrl"), Value("ReferrerUrl") })
            if (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) && !string.IsNullOrEmpty(u.Host))
                return u.Host.ToLowerInvariant();
        return null;
    }

    public static string ZoneHost(string path)
    {
        try { return ParseZoneHost(File.ReadAllText(path + ":Zone.Identifier")); }
        catch { return null; }
    }

    /// <summary>Signature Authenticode valide (vérifiée par Windows, sans connexion) et nom du signataire.</summary>
    public static (bool Signed, string Signer) Signature(string path)
    {
        bool valid = false;
        var file = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        bool written = false;
        try
        {
            Marshal.StructureToPtr(file, pFile, false);
            written = true;
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(), dwUIChoice = 2 /* aucune fenêtre */, fdwRevocationChecks = 0,
                dwUnionChoice = 1 /* fichier */, pFile = pFile, dwStateAction = 0, dwProvFlags = 0x10 | 0x1000 /* pas de vérification en ligne */
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");   // WINTRUST_ACTION_GENERIC_VERIFY_V2
            valid = WinVerifyTrust(IntPtr.Zero, ref action, ref data) == 0;
        }
        catch { valid = false; }
        finally
        {
            if (written) Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
            Marshal.FreeHGlobal(pFile);
        }
        string signer = null;
        if (valid)
            try
            {
#pragma warning disable SYSLIB0057
                using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
                signer = cert.GetNameInfo(X509NameType.SimpleName, false);
            }
            catch { }
        return (valid, signer);
    }

    /// <summary>
    /// Programmes d'installation de moins de 7 jours dans un dossier, entièrement téléchargés (pas ouverts par le navigateur),
    /// dont l'application n'est pas encore installée. Du plus récent au plus ancien.
    /// </summary>
    public static List<DownloadedInstaller> Recents(string folder, IReadOnlyCollection<string> installedNames, DateTime now, CancellationToken ct)
    {
        var res = new List<DownloadedInstaller>();
        if (folder == null || !Directory.Exists(folder)) return res;
        var opt = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", opt))
        {
            ct.ThrowIfCancellationRequested();
            if (!IsInstaller(f.FullName) || now - f.LastWriteTime > Recent || SpaceFinder.InUse(f.FullName)) continue;
            string product = null;
            if (f.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                try { product = System.Diagnostics.FileVersionInfo.GetVersionInfo(f.FullName).ProductName; } catch { }
            if (SpaceFinder.MatchInstalled(f.Name, product, installedNames) != null) continue;   // déjà installée : piste « déjà utilisés »
            res.Add(Describe(f.FullName));
        }
        return res.Where(r => r != null).OrderByDescending(r => r.When).ToList();
    }

    public static DownloadedInstaller Describe(string path)
    {
        try
        {
            var f = new FileInfo(path);
            var (signed, signer) = Signature(path);
            return new DownloadedInstaller(path, f.Length, f.LastWriteTime, ZoneHost(path), signed, signer);
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO { public uint cbStruct; public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct; public IntPtr pPolicyCallbackData; public IntPtr pSIPClientData; public uint dwUIChoice; public uint fdwRevocationChecks;
        public uint dwUnionChoice; public IntPtr pFile; public uint dwStateAction; public IntPtr hWVTStateData; public IntPtr pwszURLReference;
        public uint dwProvFlags; public uint dwUIContext; public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);
}

/// <summary>
/// Signal de Windows « une application a été installée ou désinstallée » : modification des clés de désinstallation du
/// Registre (machine 64 et 32 bits, utilisateur). Pas d'attente fixe : on est réveillé au moment où l'installateur inscrit
/// l'application.
/// </summary>
public static class InstalledAppsSignal
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>Attend la prochaine modification (ou l'annulation). À lancer sur un fil à part : Windows lie l'attente au fil qui la demande.</summary>
    public static void WaitForChange(CancellationToken ct)
    {
        var keys = new List<Microsoft.Win32.RegistryKey>();
        var events = new List<AutoResetEvent>();
        try
        {
            foreach (var (hive, view) in new[] { (Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64),
                                                 (Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32),
                                                 (Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryView.Default) })
                try
                {
                    var root = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view);
                    var k = root.OpenSubKey(Key);
                    root.Dispose();
                    if (k == null) continue;
                    var e = new AutoResetEvent(false);
                    // REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET, sous-clés comprises, signal asynchrone
                    if (RegNotifyChangeKeyValue(k.Handle, true, 0x1 | 0x4, e.SafeWaitHandle, true) == 0) { keys.Add(k); events.Add(e); }
                    else { k.Dispose(); e.Dispose(); }
                }
                catch { }
            if (events.Count == 0) { ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(10)); return; }   // signal indisponible : repli rare
            WaitHandle.WaitAny(events.Cast<WaitHandle>().Append(ct.WaitHandle).ToArray());
        }
        finally
        {
            foreach (var k in keys) k.Dispose();
            foreach (var e in events) e.Dispose();
        }
    }

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(Microsoft.Win32.SafeHandles.SafeRegistryHandle hKey, bool watchSubtree, uint filter,
                                                      Microsoft.Win32.SafeHandles.SafeWaitHandle hEvent, bool asynchronous);
}
