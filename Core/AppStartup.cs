using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CentrePC.Core;

/// <summary>Comment une application s'ouvre à l'ouverture de Windows (quand Centre PC s'en occupe).</summary>
public enum AppStartMode { Window, Minimized }

/// <summary>Choix de l'utilisateur pour une application : mode d'ouverture et, en fenêtre, position et taille exactes retenues.</summary>
public sealed class AppStartupSetting
{
    /// <summary>Identifiant stable de l'application (identifiant d'application du Store, sinon chemin du programme).</summary>
    public string Key { get; set; }
    public string Name { get; set; }
    public AppStartMode Mode { get; set; }
    /// <summary>Position et taille retenues (coordonnées de Windows pour la fenêtre « normale »), et fenêtre agrandie ou non.</summary>
    public bool HasPlace { get; set; }
    public int Left { get; set; }
    public int Top { get; set; }
    public int Right { get; set; }
    public int Bottom { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>
/// Applications ouvertes à l'ouverture de Windows, en fenêtre (à la place et à la taille exactes retenues) ou réduites dans
/// la barre des tâches. Une application qui démarre déjà d'elle-même avec Windows n'est pas lancée une seconde fois :
/// Centre PC place seulement sa fenêtre. Rien ne sort du PC ; seules les fenêtres de l'application concernée sont touchées.
/// </summary>
public static class AppStartup
{
    public static string KeyOf(AppItem a) => a.Aumid ?? a.Target ?? a.FilePath ?? a.Name;

    public static AppStartupSetting Find(IEnumerable<AppStartupSetting> list, AppItem a)
    {
        var key = KeyOf(a);
        return list.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Entrées de démarrage de Windows (activées ou non) qui lancent cette application.</summary>
    public static List<StartupEntry> OwnEntries(AppItem a, IEnumerable<StartupEntry> entries) => entries.Where(e =>
        e.Packaged ? a.Aumid != null && a.Aumid.StartsWith(e.PackageFamily + "!", StringComparison.OrdinalIgnoreCase)
        : !string.IsNullOrEmpty(e.Exe) && (
            (a.Target != null && string.Equals(e.Exe, a.Target, StringComparison.OrdinalIgnoreCase))
            || (a.InstallRoot != null && StorageOverview.Under(e.Exe, a.InstallRoot)))).ToList();

    /// <summary>Façon de s'ouvrir de l'application quand elle démarre d'elle-même (réduite, près de l'horloge, ou inconnue).</summary>
    public static OwnStartStyle OwnStyle(IEnumerable<StartupEntry> own)
    {
        var on = own.Where(e => e.Enabled).ToList();
        if (on.Any(e => e.Style == OwnStartStyle.Tray)) return OwnStartStyle.Tray;
        return on.Any(e => e.Style == OwnStartStyle.Minimized) ? OwnStartStyle.Minimized : OwnStartStyle.Unknown;
    }

    /// <summary>
    /// L'application tourne-t-elle déjà (fenêtre ou non : une application qui démarre près de l'horloge n'a pas de fenêtre) ?
    /// Vérifié juste avant de la lancer, pour ne jamais l'ouvrir deux fois.
    /// </summary>
    public static bool IsRunning(AppItem a)
    {
        if (Windows(a).Count > 0) return true;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)p.Id);
                    if (h == IntPtr.Zero) continue;
                    try
                    {
                        var sb = new StringBuilder(1024);
                        int size = sb.Capacity;
                        if (QueryFullProcessImageName(h, 0, sb, ref size) && MatchesPath(sb.ToString(), a)) return true;
                        if (a.Aumid != null)
                        {
                            uint len = 512; var b = new StringBuilder((int)len);
                            if (GetApplicationUserModelId(h, ref len, b) == 0 && string.Equals(b.ToString(), a.Aumid, StringComparison.OrdinalIgnoreCase)) return true;
                        }
                    }
                    finally { CloseHandle(h); }
                }
                catch { }
            }
        }
        return false;
    }

    // ------------------------------------------------------------------ fenêtres de l'application

    /// <summary>Fenêtres principales visibles de l'application (pas les infobulles, menus ni fenêtres masquées).</summary>
    public static List<IntPtr> Windows(AppItem a)
    {
        var found = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (IsMain(h) && Belongs(h, a)) found.Add(h);
            return true;
        }, IntPtr.Zero);
        // La plus grande d'abord : la fenêtre principale plutôt qu'un petit écran d'accueil
        return found.OrderByDescending(h => GetWindowRect(h, out var r) ? (long)(r.Right - r.Left) * (r.Bottom - r.Top) : 0).ToList();
    }

    private static bool IsMain(IntPtr h)
    {
        if (!IsWindowVisible(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero) return false;
        long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
        if ((ex & WS_EX_TOOLWINDOW) != 0) return false;
        if (GetWindowTextLength(h) == 0) return false;
        if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return false;
        return GetWindowRect(h, out var r) && r.Right - r.Left >= 120 && r.Bottom - r.Top >= 80;
    }

    /// <summary>
    /// La fenêtre appartient-elle à l'application ? Dans l'ordre : identifiant d'application de la fenêtre ou de son
    /// programme (applications du Store et applications empaquetées), paquet, chemin du programme (même fichier, dossier
    /// d'installation ou dossier du lanceur), et en dernier recours le nom de produit inscrit dans le programme.
    /// </summary>
    private static bool Belongs(IntPtr h, AppItem a)
    {
        if (a.Aumid != null && string.Equals(WindowAumid(h), a.Aumid, StringComparison.OrdinalIgnoreCase)) return true;
        var (exe, aumid, family) = ProcessInfo(h);
        if (a.Aumid != null)
        {
            if (string.Equals(aumid, a.Aumid, StringComparison.OrdinalIgnoreCase)) return true;
            int bang = a.Aumid.IndexOf('!');
            if (bang > 0 && family != null && string.Equals(family, a.Aumid[..bang], StringComparison.OrdinalIgnoreCase)) return true;
        }
        if (exe == null) return false;
        return MatchesPath(exe, a) || MatchesProduct(exe, a);
    }

    /// <summary>Même programme, ou programme rangé dans le dossier de l'application (ou de son lanceur : Update.exe…).</summary>
    internal static bool MatchesPath(string exe, AppItem a)
    {
        if (a.Target != null && string.Equals(exe, a.Target, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.InstallRoot != null && StorageOverview.Under(exe, a.InstallRoot)) return true;
        var launcherDir = a.Target != null ? Path.GetDirectoryName(a.Target) : null;
        // Dossier du lanceur, sauf dossiers communs à beaucoup de programmes (Program Files, System32…)
        return launcherDir != null && launcherDir.Count(c => c == '\\') >= 3 && !IsShared(launcherDir) && StorageOverview.Under(exe, launcherDir);
    }

    private static bool IsShared(string dir)
    {
        foreach (var f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows,
                                  Environment.SpecialFolder.System, Environment.SpecialFolder.SystemX86, Environment.SpecialFolder.LocalApplicationData,
                                  Environment.SpecialFolder.ApplicationData })
        {
            var p = Environment.GetFolderPath(f);
            if (!string.IsNullOrEmpty(p) && StorageOverview.Same(p, dir)) return true;
        }
        var programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        return StorageOverview.Same(programs, dir);
    }

    /// <summary>Nom de produit du programme identique au nom de l'application (« Claude », « Spotify »…), faute de mieux.</summary>
    private static bool MatchesProduct(string exe, AppItem a)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(exe);
            var name = a.Label?.Trim();
            return !string.IsNullOrEmpty(name) && name.Length >= 3
                && (string.Equals(v.ProductName?.Trim(), name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(v.FileDescription?.Trim(), name, StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    /// <summary>Programme d'une fenêtre : chemin, identifiant d'application et famille de paquet (applications empaquetées).</summary>
    private static (string Exe, string Aumid, string Family) ProcessInfo(IntPtr h)
    {
        GetWindowThreadProcessId(h, out uint pid);
        var p = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (p == IntPtr.Zero) return (null, null, null);
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            string exe = QueryFullProcessImageName(p, 0, sb, ref size) ? sb.ToString() : null;
            string aumid = null, family = null;
            try
            {
                uint len = 512; var b = new StringBuilder((int)len);
                if (GetApplicationUserModelId(p, ref len, b) == 0) aumid = b.ToString();
                len = 512; b = new StringBuilder((int)len);
                if (GetPackageFamilyName(p, ref len, b) == 0) family = b.ToString();
            }
            catch { }
            return (exe, aumid, family);
        }
        finally { CloseHandle(p); }
    }

    /// <summary>Programme et identifiant d'application de la fenêtre au premier plan (null si aucune).</summary>
    public static (string Exe, string Aumid) Foreground()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return (null, null);
        var (exe, aumid, _) = ProcessInfo(h);
        return (exe, WindowAumid(h) ?? aumid);
    }

    /// <summary>Fenêtre au premier plan en plein écran (jeu, vidéo) ?</summary>
    public static bool ForegroundFullscreen()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero || !GetWindowRect(h, out var r)) return false;
        var m = MonitorFromWindow(h, 2);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return m != IntPtr.Zero && GetMonitorInfo(m, ref info)
            && r.Left <= info.rcMonitor.Left && r.Top <= info.rcMonitor.Top && r.Right >= info.rcMonitor.Right && r.Bottom >= info.rcMonitor.Bottom;
    }

    /// <summary>Durée depuis la dernière action au clavier, à la souris ou à la manette passant par Windows.</summary>
    public static TimeSpan IdleTime()
    {
        var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref li) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - li.dwTime)) : TimeSpan.Zero;
    }

    /// <summary>Programmes des fenêtres visibles (noms de fichiers seulement), pour le journal quand une fenêtre n'est pas trouvée.</summary>
    public static string VisibleProgramsForLog()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        EnumWindows((h, _) =>
        {
            if (IsMain(h)) { var exe = ProcessInfo(h).Exe; if (exe != null) names.Add(Path.GetFileName(exe)); }
            return true;
        }, IntPtr.Zero);
        return string.Join(", ", names);
    }

    /// <summary>Identifiant d'application d'une fenêtre (applications du Store et applications qui en déclarent un).</summary>
    private static string WindowAumid(IntPtr h)
    {
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(h, ref iid, out var store) != 0 || store == null) return null;
            try
            {
                var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
                if (store.GetValue(ref key, out var pv) != 0) return null;
                try { return pv.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(pv.p) : null; }
                finally { PropVariantClear(ref pv); }
            }
            finally { Marshal.ReleaseComObject(store); }
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ retenir et appliquer la position

    /// <summary>Retient la position et la taille exactes de la fenêtre ouverte de l'application ; faux si aucune n'est ouverte.</summary>
    public static bool Capture(AppItem a, AppStartupSetting s)
    {
        var h = Windows(a).FirstOrDefault();
        if (h == IntPtr.Zero) return false;
        var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(h, ref wp)) return false;
        s.HasPlace = true;
        s.Left = wp.rcNormalPosition.Left; s.Top = wp.rcNormalPosition.Top;
        s.Right = wp.rcNormalPosition.Right; s.Bottom = wp.rcNormalPosition.Bottom;
        s.Maximized = wp.showCmd == SW_SHOWMAXIMIZED || (wp.showCmd == SW_SHOWMINIMIZED && (wp.flags & WPF_RESTORETOMAXIMIZED) != 0);
        return true;
    }

    /// <summary>
    /// Place retenue encore visible ? (écran débranché, définition changée : la fenêtre n'est pas envoyée hors de vue).
    /// </summary>
    public static bool PlaceVisible(AppStartupSetting s)
    {
        if (!s.HasPlace || s.Right - s.Left < 50 || s.Bottom - s.Top < 50) return false;
        var r = new RECT { Left = s.Left, Top = s.Top, Right = s.Right, Bottom = s.Bottom };
        return MonitorFromRect(ref r, MONITOR_DEFAULTTONULL) != IntPtr.Zero;
    }

    /// <summary>Applique le choix à une fenêtre, sans lui donner le focus.</summary>
    public static void Apply(IntPtr h, AppStartupSetting s)
    {
        if (s.Mode == AppStartMode.Minimized) { ShowWindow(h, SW_SHOWMINNOACTIVE); return; }
        if (!PlaceVisible(s)) { ShowWindow(h, SW_SHOWNOACTIVATE); return; }
        var wp = new WINDOWPLACEMENT
        {
            length = Marshal.SizeOf<WINDOWPLACEMENT>(),
            showCmd = s.Maximized ? SW_SHOWMAXIMIZED : SW_SHOWNOACTIVATE,
            rcNormalPosition = new RECT { Left = s.Left, Top = s.Top, Right = s.Right, Bottom = s.Bottom },
            ptMinPosition = new POINT { X = -1, Y = -1 }, ptMaxPosition = new POINT { X = -1, Y = -1 }
        };
        SetWindowPlacement(h, ref wp);
    }

    /// <summary>
    /// Attend les fenêtres de l'application (jusqu'à <paramref name="wait"/>) et leur applique le choix. Une fois la première
    /// placée, les fenêtres suivantes (écran d'accueil puis fenêtre principale) sont surveillées encore un moment, et la
    /// place est réappliquée une fois : certaines applications remettent leur propre position juste après l'ouverture.
    /// </summary>
    public static async Task<bool> ArrangeAsync(AppItem a, AppStartupSetting s, TimeSpan wait, CancellationToken ct)
    {
        var done = new HashSet<IntPtr>();
        var until = DateTime.UtcNow + wait;
        DateTime? settleUntil = null;
        while (DateTime.UtcNow < (settleUntil ?? until))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var h in Windows(a).Where(h => !done.Contains(h)))
            {
                Apply(h, s);
                done.Add(h);
                settleUntil ??= DateTime.UtcNow + TimeSpan.FromSeconds(15);
                var again = h;
                _ = Task.Delay(2500, ct).ContinueWith(t => { if (!t.IsCanceled && IsWindow(again)) Apply(again, s); }, TaskScheduler.Default);
            }
            await Task.Delay(500, ct);
        }
        return done.Count > 0;
    }

    // ------------------------------------------------------------------ Windows

    private const int GW_OWNER = 4, GWL_EXSTYLE = -20, DWMWA_CLOAKED = 14;
    private const long WS_EX_TOOLWINDOW = 0x80;
    private const int SW_SHOWMINIMIZED = 2, SW_SHOWMAXIMIZED = 3, SW_SHOWNOACTIVATE = 4, SW_SHOWMINNOACTIVE = 7;
    private const int WPF_RESTORETOMAXIMIZED = 2;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, MONITOR_DEFAULTTONULL = 0;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT { public int length, flags, showCmd; public POINT ptMinPosition, ptMaxPosition; public RECT rcNormalPosition; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct PROPERTYKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Sequential)] private struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p; public IntPtr p2; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint c);
        [PreserveSig] int GetAt(uint i, out PROPERTYKEY k);
        [PreserveSig] int GetValue(ref PROPERTYKEY k, out PROPVARIANT v);
        [PreserveSig] int SetValue(ref PROPERTYKEY k, ref PROPVARIANT v);
        [PreserveSig] int Commit();
    }

    private delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, int cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr p, int flags, StringBuilder name, ref int size);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr h, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT v);
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO li);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr p, ref uint len, StringBuilder id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetPackageFamilyName(IntPtr p, ref uint len, StringBuilder name);
}
