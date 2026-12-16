using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace CentrePC.Core;

/// <summary>Sauvegarde de l'état d'origine d'une icône, pour pouvoir revenir en arrière.</summary>
public class IconBackup
{
    public string Path { get; set; }
    public string Kind { get; set; }              // lnk, url, folder
    public string IconLocation { get; set; }      // .lnk : IconLocation d'origine
    public bool HadUrlIcon { get; set; }          // .url : IconFile / IconIndex d'origine
    public string UrlIconFile { get; set; }
    public string UrlIconIndex { get; set; }
    public bool HadDesktopIni { get; set; }       // dossier : desktop.ini d'origine
    public string DesktopIni { get; set; }
    public bool FolderWasReadOnly { get; set; }
}

public class StyleTarget
{
    public string Path { get; set; }
    public string Name { get; set; }
    public string Theme { get; set; }
    public bool IsFolder { get; set; }
}

public class PreviewItem
{
    public string Name { get; set; }
    public ImageSource Image { get; set; }
}

/// <summary>Génère des icônes « tuile colorée par thème » et les applique aux raccourcis du bureau.</summary>
public static class IconStyler
{
    public static readonly string IconsDir = System.IO.Path.Combine(Settings.DataDir, "Icones");
    private static readonly string BackupFile = System.IO.Path.Combine(Settings.DataDir, "icones-sauvegarde.json");
    private const string FolderColor = "#E0A33A";

    public static List<IconBackup> Backups => Settings.Current.IconBackups;
    public static bool IsStyled => Backups.Count > 0;

    /// <summary>Raccourci de Centre PC lui-même : son icône est déjà une tuile, on ne le stylise pas.</summary>
    public static bool IsOwnShortcut(string path)
    {
        if (AppScanner.OwnNames.Any(n => System.IO.Path.GetFileNameWithoutExtension(path).Equals(n, StringComparison.OrdinalIgnoreCase))) return true;
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return false;
        return Shortcuts.GetTargetPath(path).EndsWith("CentrePC.exe", StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ Aperçu
    public static Task<List<PreviewItem>> PreviewAsync(List<StyleTarget> targets) => Native.RunSta(() =>
        targets.Select(t => new PreviewItem { Name = t.Name, Image = Render(t, null, 112) }).ToList());

    /// <summary>Raccourci : tuile colorée. Dossier : dossier à la couleur du thème avec son symbole.</summary>
    private static BitmapSource Render(StyleTarget t, ImageSource src, int size) => t.IsFolder
        ? RenderFolder(ColorOf(t), FolderGlyph(t), size)
        : RenderTile(src ?? SourceIcon(t), ColorOf(t), size, t.Name);

    // ------------------------------------------------------------------ Appliquer
    public static Task<int> ApplyAsync(List<StyleTarget> targets) => Native.RunSta(() =>
    {
        Directory.CreateDirectory(IconsDir);
        int n = 0;
        foreach (var t in targets)
        {
            try
            {
                var src = t.IsFolder ? null : SourceIcon(t);
                var ico = System.IO.Path.Combine(IconsDir, $"{Math.Abs(t.Path.ToLowerInvariant().GetHashCode()):x8}_{DateTime.Now.Ticks:x}.ico");
                WriteIco(ico, new[] { 256, 64, 48, 32, 24, 16 }.Select(s => Render(t, src, s)).ToList());

                var kind = t.IsFolder ? "folder" : System.IO.Path.GetExtension(t.Path).ToLowerInvariant() == ".url" ? "url" : "lnk";
                var backup = Backups.FirstOrDefault(b => b.Path.Equals(t.Path, StringComparison.OrdinalIgnoreCase));
                bool isNew = backup == null;
                backup ??= new IconBackup { Path = t.Path, Kind = kind };

                bool ok = kind switch
                {
                    "lnk" => ApplyLnk(t.Path, ico + ",0", backup, isNew),
                    "url" => ApplyUrl(t.Path, ico, backup, isNew),
                    _ => ApplyFolder(t.Path, ico, backup, isNew)
                };
                if (ok) { if (isNew) Backups.Add(backup); n++; }
            }
            catch { }
        }
        SaveBackups();
        NotifyShell(targets.Select(t => t.Path));
        CleanIcons();
        // Dossiers : le bureau affiche sinon l'ancienne miniature (aperçu du contenu) gardée par Windows
        if (targets.Any(t => t.IsFolder)) ResetIconCache();
        return n;
    });

    // ------------------------------------------------------------------ Revenir en arrière
    public static Task<int> RevertAsync(Func<IconBackup, bool> filter = null) => Native.RunSta(() =>
    {
        int n = 0;
        var paths = new List<string>();
        foreach (var b in Backups.Where(b => filter == null || filter(b)).ToList())
        {
            var path = Locate(b);
            if (path == null) { Backups.Remove(b); continue; }   // fichier supprimé entre-temps
            try
            {
                switch (b.Kind)
                {
                    case "lnk":
                        try { Shortcuts.SetIconLocation(path, b.IconLocation ?? ""); }
                        catch when (DesktopManager.IsPublicDesktop(System.IO.Path.GetDirectoryName(path)))
                        {
                            // Raccourci commun à tous les comptes stylisé par une version précédente : le modifier demande
                            // les droits administrateur, que Centre PC ne demande plus. Sa sauvegarde est abandonnée.
                            Log.Info("Icône d'origine non rétablie (raccourci commun à tous les comptes) : " + path);
                            Backups.Remove(b);
                            continue;
                        }
                        break;
                    case "url":
                        RevertUrl(path, b);
                        break;
                    case "folder":
                        RevertFolder(path, b);
                        break;
                }
                Backups.Remove(b); paths.Add(path); n++;
            }
            catch { }
        }
        SaveBackups();
        NotifyShell(paths);
        CleanIcons();
        if (paths.Any(Directory.Exists)) ResetIconCache();   // dossiers : miniatures à refaire (voir ApplyAsync)
        return n;
    });

    /// <summary>Suit les déplacements (rangement / remise sur le bureau) pour pouvoir toujours revenir en arrière.</summary>
    public static void OnMoved(string from, string to)
    {
        foreach (var b in Backups.Where(b => b.Path.Equals(from, StringComparison.OrdinalIgnoreCase))) b.Path = to;
    }

    /// <summary>
    /// Les icônes de Centre PC ont changé de dossier (données d'une version précédente reprises, voir PreviousInstall) :
    /// les raccourcis et dossiers stylisés pointent vers le nouveau dossier. Renvoie le nombre d'éléments corrigés.
    /// </summary>
    public static int RetargetIcons(string oldIconsDir)
    {
        if (string.IsNullOrEmpty(oldIconsDir)) return 0;
        var prefix = oldIconsDir.TrimEnd('\\') + "\\";
        string Fix(string loc) => loc != null && loc.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? System.IO.Path.Combine(IconsDir, loc.Substring(prefix.Length)) : null;
        int n = 0;
        foreach (var b in Backups)
        {
            try
            {
                var p = Locate(b);
                if (p == null) continue;
                if (Directory.Exists(p))
                {
                    var ini = System.IO.Path.Combine(p, "desktop.ini");
                    if (!File.Exists(ini)) continue;
                    var lines = File.ReadAllLines(ini).ToList();
                    var res = Ini.Get(lines, ".ShellClassInfo", "IconResource");
                    var to = Fix(res);
                    if (to == null) continue;
                    Ini.Set(lines, ".ShellClassInfo", "IconResource", to);
                    var attr = File.GetAttributes(ini);
                    File.SetAttributes(ini, FileAttributes.Normal);
                    File.WriteAllLines(ini, lines, System.Text.Encoding.Unicode);
                    File.SetAttributes(ini, attr);
                    n++;
                }
                else if (p.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                {
                    var lines = File.ReadAllLines(p).ToList();
                    var to = Fix(Ini.Get(lines, "InternetShortcut", "IconFile"));
                    if (to == null) continue;
                    Ini.Set(lines, "InternetShortcut", "IconFile", to);
                    WriteKeepingAttributes(p, lines);
                    n++;
                }
                else if (p.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    var to = Fix(Shortcuts.GetIconLocation(p));
                    if (to == null) continue;
                    Shortcuts.SetIconLocation(p, to);
                    n++;
                }
            }
            catch (Exception ex) { Log.Error("Icône déplacée " + b.Path, ex); }
        }
        if (n > 0) NotifyShell(Backups.Select(b => b.Path).ToList());
        return n;
    }

    public static void SaveBackups()
    {
        Settings.Save();
        try { File.WriteAllText(BackupFile, JsonSerializer.Serialize(Backups, new JsonSerializerOptions { WriteIndented = true })); } catch { }
    }

    private static string Locate(IconBackup b)
    {
        if (File.Exists(b.Path) || Directory.Exists(b.Path)) return b.Path;
        var name = System.IO.Path.GetFileName(b.Path);
        foreach (var dir in new[] { AppScanner.UserDesktop, AppScanner.PublicDesktop, Settings.StoreDir })
        {
            var p = System.IO.Path.Combine(dir, name);
            if (File.Exists(p) || Directory.Exists(p)) return p;
        }
        return null;
    }

    // ------------------------------------------------------------------ .lnk
    private static bool ApplyLnk(string path, string location, IconBackup backup, bool isNew)
    {
        if (isNew) backup.IconLocation = Shortcuts.GetIconLocation(path);
        try { Shortcuts.SetIconLocation(path, location); return true; }
        catch { return false; }   // raccourci que Windows refuse de modifier (commun à tous les comptes…) : laissé tel quel
    }

    // ------------------------------------------------------------------ .url
    private static bool ApplyUrl(string path, string ico, IconBackup backup, bool isNew)
    {
        var lines = File.ReadAllLines(path).ToList();
        if (isNew)
        {
            backup.UrlIconFile = Ini.Get(lines, "InternetShortcut", "IconFile");
            backup.UrlIconIndex = Ini.Get(lines, "InternetShortcut", "IconIndex");
            backup.HadUrlIcon = backup.UrlIconFile != null;
        }
        Ini.Set(lines, "InternetShortcut", "IconFile", ico);
        Ini.Set(lines, "InternetShortcut", "IconIndex", "0");
        WriteKeepingAttributes(path, lines);
        return true;
    }

    private static void RevertUrl(string path, IconBackup b)
    {
        var lines = File.ReadAllLines(path).ToList();
        Ini.Set(lines, "InternetShortcut", "IconFile", b.HadUrlIcon ? b.UrlIconFile : null);
        Ini.Set(lines, "InternetShortcut", "IconIndex", b.HadUrlIcon ? b.UrlIconIndex : null);
        WriteKeepingAttributes(path, lines);
    }

    // ------------------------------------------------------------------ Dossiers (desktop.ini)
    private static bool ApplyFolder(string dir, string ico, IconBackup backup, bool isNew)
    {
        var ini = System.IO.Path.Combine(dir, "desktop.ini");
        var di = new DirectoryInfo(dir);
        if (isNew)
        {
            backup.HadDesktopIni = File.Exists(ini);
            backup.DesktopIni = backup.HadDesktopIni ? File.ReadAllText(ini) : null;
            backup.FolderWasReadOnly = (di.Attributes & FileAttributes.ReadOnly) != 0;
        }
        var lines = File.Exists(ini) ? File.ReadAllLines(ini).ToList() : new List<string>();
        Ini.Set(lines, ".ShellClassInfo", "IconResource", ico + ",0");
        if (File.Exists(ini)) File.SetAttributes(ini, FileAttributes.Normal);
        File.WriteAllLines(ini, lines, System.Text.Encoding.Unicode);
        File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
        di.Attributes |= FileAttributes.ReadOnly;   // requis pour que Windows lise desktop.ini
        return true;
    }

    private static void RevertFolder(string dir, IconBackup b)
    {
        var ini = System.IO.Path.Combine(dir, "desktop.ini");
        if (File.Exists(ini)) File.SetAttributes(ini, FileAttributes.Normal);
        if (b.HadDesktopIni)
        {
            File.WriteAllText(ini, b.DesktopIni ?? "", System.Text.Encoding.Unicode);
            File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
        }
        else if (File.Exists(ini)) File.Delete(ini);
        if (!b.FolderWasReadOnly)
        {
            var di = new DirectoryInfo(dir);
            di.Attributes &= ~FileAttributes.ReadOnly;
        }
    }

    private static void WriteKeepingAttributes(string path, List<string> lines)
    {
        var attr = File.GetAttributes(path);
        if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
        File.WriteAllLines(path, lines);
        File.SetAttributes(path, attr);
    }

    // ------------------------------------------------------------------ Rendu des tuiles
    /// <summary>Thème d'un dossier : son nom s'il correspond à un thème (Jeux, Bureautique…), sinon aucun.</summary>
    public static string FolderTheme(string name)
    {
        // Dossier nommé dans la langue de l'interface (« Games ») ou par l'identifiant (« Jeux »)
        return Settings.AllCategoryNames.Append(Settings.FilesCategory)
            .FirstOrDefault(c => Settings.NamesInAllLanguages(c).Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)));
    }

    private static string FolderGlyph(StyleTarget t)
    {
        var theme = FolderTheme(t.Name);
        if (theme == null) return null;
        if (theme == Settings.FilesCategory) return "\uE8A5";
        if (theme == Settings.Current.DefaultCategory) return "\uE712";
        return Settings.GlyphOf(theme);
    }

    private static Color ColorOf(StyleTarget t)
    {
        string hex;
        if (t.IsFolder)
        {
            var theme = FolderTheme(t.Name);
            hex = theme == null ? FolderColor
                : theme == Settings.FilesCategory ? "#64748B"
                : theme == Settings.Current.DefaultCategory ? "#6B7280"
                : Settings.Find(theme)?.Color ?? FolderColor;
        }
        else hex = Settings.Find(t.Theme)?.Color ?? "#6B7280";
        try { return (Color)ColorConverter.ConvertFromString(hex); } catch { return Colors.SlateGray; }
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static BitmapSource RenderTile(ImageSource icon, Color color, int size, string name)
    {
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        using (var dc = dv.RenderOpen())
        {
            double s = size, m = Math.Max(1, s * 0.035), r = s * 0.23;
            var rect = new Rect(m, m, s - 2 * m, s - 2 * m);
            var fill = new LinearGradientBrush(Mix(color, Colors.White, 0.22), Mix(color, Colors.Black, 0.30), new Point(0, 0), new Point(1, 1));
            dc.DrawRoundedRectangle(fill, null, rect, r, r);

            // reflet doux en haut
            dc.PushClip(new RectangleGeometry(rect, r, r));
            var gloss = new LinearGradientBrush(Color.FromArgb(70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90);
            dc.DrawRectangle(gloss, null, new Rect(rect.X, rect.Y, rect.Width, rect.Height * 0.55));
            dc.Pop();
            if (s >= 32)
                dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(55, 255, 255, 255)), Math.Max(1, s / 110)), rect, r, r);

            if (icon != null)
            {
                double isz = s * 0.60;
                var ir = new Rect((s - isz) / 2, (s - isz) / 2, isz, isz);
                if (s >= 32)
                {
                    var sh = ir; sh.Offset(0, s * 0.03);
                    dc.PushOpacityMask(new ImageBrush(icon) { Stretch = Stretch.Uniform });
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(80, 0, 0, 0)), null, sh);
                    dc.Pop();
                }
                dc.DrawImage(icon, ir);
            }
            else
            {
                var letter = string.IsNullOrEmpty(name) ? "?" : name.Substring(0, 1).ToUpperInvariant();
                var ft = new FormattedText(letter, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                    s * 0.46, Brushes.White, 1.0);
                dc.DrawText(ft, new Point((s - ft.Width) / 2, (s - ft.Height) / 2));
            }
        }
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>Dossier dessiné à la couleur du thème, sans contour, avec le symbole du thème sur la face avant.</summary>
    public static BitmapSource RenderFolder(Color color, string glyph, int size)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            double s = size;
            Rect R(double x1, double y1, double x2, double y2) => new(x1 * s, y1 * s, (x2 - x1) * s, (y2 - y1) * s);
            double r = s * 0.07;

            // Ombre douce sous le dossier
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(55, 0, 0, 0)), null, R(0.07, 0.24, 0.95, 0.91), r, r);

            // Dos du dossier + onglet (teinte plus foncée)
            var back = new CombinedGeometry(GeometryCombineMode.Union,
                new RectangleGeometry(R(0.05, 0.20, 0.95, 0.86), r, r),
                new RectangleGeometry(R(0.05, 0.13, 0.43, 0.27), r * 0.8, r * 0.8));
            dc.DrawGeometry(new LinearGradientBrush(Mix(color, Colors.Black, 0.18), Mix(color, Colors.Black, 0.38), 90), null, back);

            // Feuille qui dépasse (donne du relief)
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(235, 245, 245, 250)), null, R(0.11, 0.24, 0.89, 0.50), r * 0.6, r * 0.6);

            // Face avant
            var front = R(0.05, 0.31, 0.95, 0.88);
            dc.DrawRoundedRectangle(new LinearGradientBrush(Mix(color, Colors.White, 0.18), Mix(color, Colors.Black, 0.12), 90), null, front, r, r);
            // reflet en haut de la face avant
            dc.PushClip(new RectangleGeometry(front, r, r));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), null, new Rect(front.X, front.Y, front.Width, Math.Max(1, s * 0.018)));
            dc.Pop();

            // Symbole du thème
            if (!string.IsNullOrEmpty(glyph) && s >= 20)
            {
                var face = new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                var ft = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, s * 0.42, Brushes.White, 1.0);
                var pos = new Point(front.X + (front.Width - ft.Width) / 2, front.Y + (front.Height - ft.Height) / 2);
                if (s >= 48)
                {
                    var shadow = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, s * 0.42,
                        new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)), 1.0);
                    dc.DrawText(shadow, new Point(pos.X, pos.Y + s * 0.015));
                }
                dc.DrawText(ft, pos);
            }
        }
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>Icône d'origine (jamais l'icône déjà stylisée), pour ne pas empiler les tuiles.</summary>
    private static ImageSource SourceIcon(StyleTarget t)
    {
        if (t.IsFolder) return Native.GetIcon(Settings.DataDir, 256);   // icône de dossier standard
        var backup = Backups.FirstOrDefault(b => b.Path.Equals(t.Path, StringComparison.OrdinalIgnoreCase));
        var ext = System.IO.Path.GetExtension(t.Path).ToLowerInvariant();
        try
        {
            if (ext == ".lnk")
            {
                var loc = backup != null ? backup.IconLocation : Shortcuts.GetIconLocation(t.Path);
                var fromLoc = FromLocation(loc);
                if (fromLoc != null) return fromLoc;
                var target = Shortcuts.GetTargetPath(t.Path);
                if (!string.IsNullOrEmpty(target) && File.Exists(target) && Regex.IsMatch(target, @"\.(exe|dll|ico)$", RegexOptions.IgnoreCase))
                    return Native.ExtractIcon(target, 0, 256) ?? Native.GetIcon(target, 256);
                if (!string.IsNullOrEmpty(target) && (File.Exists(target) || Directory.Exists(target))) return Native.GetIcon(target, 256);
                return backup == null ? Native.GetIcon(t.Path, 256) : null;
            }
            if (ext == ".url")
            {
                if (backup != null) return backup.HadUrlIcon ? FromLocation($"{backup.UrlIconFile},{backup.UrlIconIndex}") : null;
                var lines = File.ReadAllLines(t.Path).ToList();
                var f = Ini.Get(lines, "InternetShortcut", "IconFile");
                return FromLocation($"{f},{Ini.Get(lines, "InternetShortcut", "IconIndex") ?? "0"}") ?? Native.GetIcon(t.Path, 256);
            }
        }
        catch { }
        return Native.GetIcon(t.Path, 256);
    }

    private static ImageSource FromLocation(string loc)
    {
        if (string.IsNullOrWhiteSpace(loc)) return null;
        int comma = loc.LastIndexOf(',');
        var file = Environment.ExpandEnvironmentVariables((comma > 0 ? loc[..comma] : loc).Trim().Trim('"'));
        int idx = 0;
        if (comma > 0) int.TryParse(loc[(comma + 1)..].Trim(), out idx);
        if (string.IsNullOrEmpty(file) || !File.Exists(file)) return null;
        return Native.ExtractIcon(file, idx, 256) ?? Native.GetIcon(file, 256);
    }

    // ------------------------------------------------------------------ Fichier .ico
    /// <summary>
    /// Écrit un .ico : PNG pour 256 px, image BMP 32 bits + masque pour les petites tailles.
    /// Windows dessine les superpositions (flèche de raccourci) et ses listes d'icônes avec le masque :
    /// une petite taille en PNG y apparaît comme un carré noir.
    /// </summary>
    public static void WriteIco(string path, IList<BitmapSource> images)
    {
        var data = images.Select(img => img.PixelWidth >= 256 ? Png(img) : Dib(img)).ToList();
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((short)0); w.Write((short)1); w.Write((short)images.Count);
        int offset = 6 + 16 * images.Count;
        for (int i = 0; i < images.Count; i++)
        {
            int sz = images[i].PixelWidth;
            w.Write((byte)(sz >= 256 ? 0 : sz)); w.Write((byte)(sz >= 256 ? 0 : sz));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);
            w.Write(data[i].Length); w.Write(offset);
            offset += data[i].Length;
        }
        foreach (var d in data) w.Write(d);
    }

    private static byte[] Png(BitmapSource img)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(img));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>Image d'icône « classique » : en-tête BITMAPINFOHEADER, pixels BGRA de bas en haut, masque 1 bit.</summary>
    private static byte[] Dib(BitmapSource img)
    {
        var src = img.Format == PixelFormats.Bgra32 ? img : new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
        int wd = src.PixelWidth, ht = src.PixelHeight, stride = wd * 4;
        var px = new byte[stride * ht];
        src.CopyPixels(px, stride, 0);
        int maskStride = ((wd + 31) / 32) * 4;
        var mask = new byte[maskStride * ht];
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(40); w.Write(wd); w.Write(ht * 2);          // hauteur doublée : image + masque
        w.Write((short)1); w.Write((short)32);
        w.Write(0); w.Write(stride * ht + mask.Length); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        for (int y = ht - 1; y >= 0; y--) w.Write(px, y * stride, stride);
        for (int y = 0; y < ht; y++)
            for (int x = 0; x < wd; x++)
                if (px[y * stride + x * 4 + 3] == 0)                 // pixel transparent → bit du masque à 1
                    mask[(ht - 1 - y) * maskStride + x / 8] |= (byte)(0x80 >> (x % 8));
        w.Write(mask);
        return ms.ToArray();
    }

    /// <summary>Le fichier .ico contient-il une petite image en PNG (ancien format de Centre PC) ?</summary>
    internal static bool HasSmallPng(string ico)
    {
        try
        {
            var d = File.ReadAllBytes(ico);
            int n = BitConverter.ToInt16(d, 4);
            for (int i = 0; i < n; i++)
            {
                int e = 6 + 16 * i, size = d[e] == 0 ? 256 : d[e], off = BitConverter.ToInt32(d, e + 12);
                if (size < 256 && off + 4 <= d.Length && d[off] == 0x89 && d[off + 1] == 0x50) return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Réparation (versions ≤ 1.2.1) : tuiles colorées enregistrées en PNG pour les petites tailles, réécrites au bon
    /// format, puis cache d'icônes vidé. Sans droits administrateur. Renvoie vrai si une réparation a eu lieu.
    /// </summary>
    public static bool RepairIconFormats()
    {
        bool repaired = false;
        try
        {
            if (Directory.Exists(IconsDir))
                foreach (var ico in Directory.GetFiles(IconsDir, "*.ico").Where(HasSmallPng))
                {
                    try
                    {
                        var frames = Native.RunSta(() =>
                        {
                            var dec = new IconBitmapDecoder(new Uri(ico), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                            return dec.Frames.Select(f => (BitmapSource)f).ToList();
                        }).Result;
                        Native.RunSta(() => { WriteIco(ico, frames); return 0; }).Wait();
                        repaired = true;
                    }
                    catch { }
                }
        }
        catch { }
        if (repaired) ResetIconCache();
        return repaired;
    }

    /// <summary>
    /// Vide les caches d'icônes et de miniatures de l'Explorateur (sinon les anciennes images restent affichées :
    /// un dossier du bureau garde par exemple l'aperçu de son contenu au lieu de son icône colorée).
    /// L'Explorateur est fermé puis relancé : le bureau et la barre des tâches disparaissent un instant.
    /// </summary>
    public static void ResetIconCache()
    {
        try
        {
            // Outil de Windows qui rafraîchit le cache d'icônes sans rien supprimer
            try { Process.Start(new ProcessStartInfo(Native.SystemTool("ie4uinit.exe"), "-show") { UseShellExecute = false, CreateNoWindow = true })?.WaitForExit(5000); } catch { }
            foreach (var p in Process.GetProcessesByName("explorer")) { try { p.Kill(); } catch { } }
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dir = System.IO.Path.Combine(local, @"Microsoft\Windows\Explorer");
            // Les fichiers se libèrent quand l'Explorateur est fermé (d'autres applis peuvent les garder ouverts : on insiste un peu)
            for (int i = 0; i < 8; i++)
            {
                Thread.Sleep(400);
                var files = (Directory.Exists(dir) ? Directory.GetFiles(dir, "iconcache_*.db").Concat(Directory.GetFiles(dir, "thumbcache_*.db")).ToArray() : Array.Empty<string>())
                    .Append(System.IO.Path.Combine(local, "IconCache.db")).Where(File.Exists).ToList();
                foreach (var f in files) { try { File.Delete(f); } catch { } }
                if (!files.Any(File.Exists)) break;
            }
            if (Process.GetProcessesByName("explorer").Length == 0)
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
        }
        catch { }
    }

    /// <summary>Supprime les icônes générées qui ne servent plus.</summary>
    private static void CleanIcons()
    {
        try
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in Backups)
            {
                var p = Locate(b);
                if (p == null) continue;
                try
                {
                    if (b.Kind == "lnk") used.Add((Shortcuts.GetIconLocation(p) ?? "").Split(',')[0]);
                    else if (b.Kind == "url") used.Add(Ini.Get(File.ReadAllLines(p).ToList(), "InternetShortcut", "IconFile") ?? "");
                    else
                    {
                        var ini = System.IO.Path.Combine(p, "desktop.ini");
                        if (File.Exists(ini)) used.Add((Ini.Get(File.ReadAllLines(ini).ToList(), ".ShellClassInfo", "IconResource") ?? "").Split(',')[0]);
                    }
                }
                catch { used.Add("*"); }
            }
            if (used.Contains("*")) return;
            foreach (var f in Directory.GetFiles(IconsDir, "*.ico"))
                if (!used.Contains(f)) { try { File.Delete(f); } catch { } }
        }
        catch { }
    }

    // ------------------------------------------------------------------ Rafraîchissement de l'Explorateur
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(int eventId, uint flags, string item1, IntPtr item2);
    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    private static void NotifyShell(IEnumerable<string> paths)
    {
        try
        {
            foreach (var p in paths) SHChangeNotify(0x00002000 /*UPDATEITEM*/, 0x0005 /*PATHW*/, p, IntPtr.Zero);
            SHChangeNotify(0x08000000 /*ASSOCCHANGED*/, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
    }
}

/// <summary>Lecture / écriture minimale de fichiers .ini (desktop.ini, .url).</summary>
public static class Ini
{
    public static string Get(List<string> lines, string section, string key)
    {
        bool inSec = false;
        foreach (var raw in lines)
        {
            var l = raw.Trim();
            if (l.StartsWith("[")) { inSec = l.Equals($"[{section}]", StringComparison.OrdinalIgnoreCase); continue; }
            if (inSec && l.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)) return l[(key.Length + 1)..];
        }
        return null;
    }

    /// <summary>Définit une clé (value null = supprime la clé).</summary>
    public static void Set(List<string> lines, string section, string key, string value)
    {
        int secStart = lines.FindIndex(l => l.Trim().Equals($"[{section}]", StringComparison.OrdinalIgnoreCase));
        if (secStart < 0)
        {
            if (value == null) return;
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add($"[{section}]");
            lines.Add($"{key}={value}");
            return;
        }
        int end = lines.FindIndex(secStart + 1, l => l.Trim().StartsWith("["));
        if (end < 0) end = lines.Count;
        for (int i = secStart + 1; i < end; i++)
        {
            if (lines[i].Trim().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
            {
                if (value == null) lines.RemoveAt(i); else lines[i] = $"{key}={value}";
                return;
            }
        }
        if (value != null) lines.Insert(secStart + 1, $"{key}={value}");
    }
}
