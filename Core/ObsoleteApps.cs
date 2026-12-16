using System.Text.RegularExpressions;

namespace CentrePC.Core;

/// <summary>Pourquoi une application est obsolète et par quoi la remplacer.</summary>
public record ObsoleteInfo(string Reason, string Replacement);

/// <summary>
/// Applications retirées ou abandonnées par leur éditeur : elles ne reçoivent plus de correctifs (failles de sécurité
/// comprises) et peuvent être désinstallées. Reconnues par leur nom exact ou par leur paquet du Microsoft Store.
/// </summary>
public static class ObsoleteApps
{
    private record Rule(Regex Name, string Package, Regex Target, ObsoleteInfo Info);

    private static Rule R(string namePattern, string package, string reason, string replacement, string targetPattern = null) => new(
        namePattern == null ? null : new Regex("^(" + namePattern + ")$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        package,
        targetPattern == null ? null : new Regex(targetPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new ObsoleteInfo(reason, replacement));

    private static readonly Rule[] Rules =
    {
        R("Cartes|Maps|Windows Maps|Cartes Windows", "Microsoft.WindowsMaps_",
          Loc.T("Obsolete.MicrosoftRetiredMapsApp"), Loc.T("Obsolete.BingMapsGoogleMaps")),
        R("Cortana", "Microsoft.549981C3F5F10_",
          Loc.T("Obsolete.MicrosoftDiscontinuedCortanaApp"), "Copilot"),
        R("Paint 3D", "Microsoft.MSPaint_",
          Loc.T("Obsolete.MicrosoftRemovedPaint3d"), "Paint"),
        R("Visionneuse 3D|3D Viewer|Visionneuse de réalité mixte|Mixed Reality Viewer", "Microsoft.Microsoft3DViewer_",
          Loc.T("Obsolete.MicrosoftDiscontinued3dViewer"), Loc.T("Obsolete.Blender3dSoftwareChoice")),
        R("WordPad", null,
          Loc.T("Obsolete.MicrosoftRemovedWordpadWindows"), Loc.T("Obsolete.NotepadWord")),
        R("Courrier et calendrier|Mail and Calendar", "microsoft.windowscommunicationsapps_",
          Loc.T("Obsolete.MicrosoftEndedMailCalendar"), "Outlook"),
        R("Skype|Skype for Desktop|Skype pour bureau", "Microsoft.SkypeApp_",
          Loc.T("Obsolete.MicrosoftShutDownSkype"), "Microsoft Teams"),
        R("Internet Explorer", null,
          Loc.T("Obsolete.MicrosoftRetiredInternetExplorer"), "Microsoft Edge"),
        R("Microsoft Teams \\(classic\\)|Microsoft Teams classique|Teams classique|Teams \\(classic\\)", null,
          Loc.T("Obsolete.ClassicTeamsWasRetired"), Loc.T("Obsolete.NewMicrosoftTeams")),
        R(null, "Microsoft.RemoteDesktop_",
          Loc.T("Obsolete.MicrosoftEndedRemoteDesktop"), "Windows App (Microsoft Store)"),
        R("Origin", null,
          Loc.T("Obsolete.EaShutDownOrigin"), "EA app", targetPattern: @"\\Origin\\Origin\.exe|Electronic Arts"),
        R("GeForce Experience|NVIDIA GeForce Experience", null,
          Loc.T("Obsolete.NvidiaReplacedGeforceExperience"), "NVIDIA App"),
        R("Adobe Flash Player.*|Flash Player.*", null,
          Loc.T("Obsolete.FlashPlayerHasBeen"), Loc.T("Obsolete.NoneUninstall")),
        R("Microsoft Silverlight", null,
          Loc.T("Obsolete.SilverlightHasBeenUnsupported"), Loc.T("Obsolete.NoneUninstall")),
        R("QuickTime Player|QuickTime", null,
          Loc.T("Obsolete.AppleHasnTUpdated"), Loc.T("Obsolete.VlcMediaPlayer")),
        R("Enregistreur d'actions|Steps Recorder|Enregistreur d'actions utilisateur", null,
          Loc.T("Obsolete.MicrosoftDiscontinuedStepsRecorder"), Loc.T("Obsolete.SnippingToolScreenRecording")),
    };

    /// <summary>Renvoie la raison si l'application est obsolète, sinon null.</summary>
    public static ObsoleteInfo Find(string name, string aumid, string target)
    {
        var n = Settings.Normalize(name ?? "");
        foreach (var r in Rules)
        {
            if (r.Package != null && aumid != null && aumid.StartsWith(r.Package, StringComparison.OrdinalIgnoreCase)) return r.Info;
            if (r.Name == null || !r.Name.IsMatch(n)) continue;
            // Nom ambigu (« Origin » est aussi un logiciel scientifique) : la cible doit confirmer
            if (r.Target != null && !r.Target.IsMatch(target ?? "")) continue;
            // Une appli du Store au nom identique mais d'un autre paquet n'est pas concernée
            if (r.Package != null && aumid != null && aumid.Contains('!')) continue;
            return r.Info;
        }
        return null;
    }

    public static ObsoleteInfo Find(AppItem a) => a == null ? null : Find(a.Name, a.Aumid, a.Target);

    /// <summary>Marque les applications obsolètes d'une liste.</summary>
    public static void Mark(IEnumerable<AppItem> apps)
    {
        foreach (var a in apps) a.Obsolete = Find(a);
    }
}
