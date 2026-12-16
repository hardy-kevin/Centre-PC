namespace CentrePC.Core;

public static partial class DeviceHealth
{
    /// <summary>
    /// Carte « Windows » : le système est-il encore protégé (mises à jour de sécurité), jusqu'à quand, et, pour
    /// Windows 10, le PC peut-il passer à Windows 11 (sinon pourquoi, et comment corriger). Voir <see cref="WindowsSupport"/>.
    /// </summary>
    private static async Task<DeviceCard> WindowsCard()
    {
        var c = new DeviceCard
        {
            Key = "windows", Title = Loc.T("DeviceHealth.WindowsSecurity"), Glyph = "", Color = "#0EA5E9", SettingsUri = "ms-settings:windowsupdate"
        };
        var os = WindowsSupport.ReadOs();
        WindowsSupport.Win11Check hw = null;
        string biosUrl = null;
        if (!WindowsSupport.IsWindows11(os.Build))
        {
            // Compatibilité Windows 11 : utile seulement sous Windows 10
            HardwareInfo info = null;
            try { info = await Updates.ScanHardwareAsync(); } catch (Exception ex) { Log.Error("Windows 11 : matériel", ex); }
            hw = await Task.Run(() => WindowsSupport.ReadHardware(info?.CpuName));
            biosUrl = info?.SupportUrl;
        }
        var v = WindowsSupport.Evaluate(os, hw, DateTime.Today, biosUrl);
        c.Headline = v.Headline;
        c.Lines.AddRange(v.Lines);
        c.Issues.AddRange(v.Issues);
        return c;
    }
}
