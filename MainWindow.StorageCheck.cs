using System.Globalization;
using System.Text;
using System.Windows;
using CentrePC.Core;

namespace CentrePC;

/// <summary>
/// Vérification des calculs de place occupée (outil de développement, lancé par Outils\verifier-stockage.ps1 depuis
/// l'Atelier) : si le fichier « verifier-stockage » existe dans le cache, Centre PC ouvre « Gérer les applications »
/// par taille, attend la fin des mesures, écrit ce qu'il a calculé dans Cache\VerificationStockage\centre-pc.csv, puis
/// se ferme. Le script refait chaque mesure par une autre méthode et compare. Rien n'est modifié ni envoyé.
/// </summary>
public partial class MainWindow
{
    private async void VerifyStorageIfRequested()
    {
        var flag = Path.Combine(DataLocation.CacheDir, "verifier-stockage");
        if (!File.Exists(flag)) return;
        try { File.Delete(flag); } catch { return; }
        var dir = Path.Combine(DataLocation.CacheDir, "VerificationStockage");
        _appUpdating = true;   // pas de mise à jour de Centre PC pendant la vérification
        var sb = new StringBuilder();
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir)) File.Delete(old);
            Log.Info("Vérification des calculs de place occupée");
            await Task.Delay(3000);   // fin du chargement de la liste
            OpenManager(null, obsolete: false, bySize: true);
            var measured = _managerMeasured.Task;
            if (await Task.WhenAny(measured, Task.Delay(TimeSpan.FromMinutes(40))) != measured) sb.AppendLine("# mesure inachevée après 40 minutes");
            var usage = await Task.Run(() => UsageHistory.Read());
            sb.AppendLine("Nom;Type;Programme;Paquet;Dossier;Octets;OctetsDossier;Imbriquees;Estimee;DonneesOctets;CleUtilisation;DerniereUtilisation;Affiche");
            foreach (var r in _managerRows.OrderByDescending(r => r.SizeBytes))
            {
                var f = r.Footprint;
                var use = UsageHistory.LastUseEntry(r.Items, usage);
                sb.AppendLine(string.Join(";", new[]
                {
                    r.Name, r.Plan?.Kind.ToString() ?? "", r.Plan?.Entry?.DisplayName ?? "", r.Plan?.PackageFamily ?? "",
                    f?.Folder ?? "", f == null ? "" : f.Bytes.ToString(CultureInfo.InvariantCulture),
                    f == null ? "" : f.FolderBytes.ToString(CultureInfo.InvariantCulture), f == null ? "" : f.NestedBytes.ToString(CultureInfo.InvariantCulture),
                    f?.Estimated == true ? "1" : "0",
                    f == null ? "" : f.DataBytes.ToString(CultureInfo.InvariantCulture),
                    use?.Key ?? "", use == null ? "" : use.Value.When.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    ((r.SizeText ?? "") + " | " + (r.LastUseText ?? "")).Trim(' ', '|')
                }.Select(Csv)));
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("# Erreur : " + ex.GetType().Name + " " + ex.Message);
            Log.Error("Vérification des calculs de place occupée", ex);
        }
        // Vue d'ensemble du disque de Windows (« Libérer de l'espace ») : chaque dossier mesuré, avec les dossiers sautés
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            var parts = await Task.Run(() => StorageOverview.Measure(drive, null, CancellationToken.None));
            var programs = parts.First(p => p.Kind == StorageKind.Apps).Folders.Select(f => f.Path).ToList();
            var mine = parts.First(p => p.Kind == StorageKind.MyFiles).Folders.Select(f => f.Path).ToList();
            var cat = new StringBuilder("Part;Libelle;Dossier;Octets;Exclus\n");
            foreach (var part in parts)
            {
                var exclude = part.Kind switch
                {
                    StorageKind.MyFiles => programs,
                    StorageKind.Apps or StorageKind.Other => mine,
                    StorageKind.AppData => programs.Concat(mine).ToList(),
                    _ => new List<string>()
                };
                if (part.Folders.Count == 0)
                    cat.AppendLine(string.Join(";", new[] { part.Kind.ToString(), "", "", part.Bytes.ToString(CultureInfo.InvariantCulture), "" }.Select(Csv)));
                foreach (var (label, path, bytes) in part.Folders)
                    cat.AppendLine(string.Join(";", new[] { part.Kind.ToString(), label, path, bytes.ToString(CultureInfo.InvariantCulture), string.Join("|", exclude) }.Select(Csv)));
            }
            cat.AppendLine(string.Join(";", new[] { "Used", "", drive.Name, (drive.TotalSize - drive.TotalFreeSpace).ToString(CultureInfo.InvariantCulture), "" }.Select(Csv)));
            File.WriteAllText(Path.Combine(dir, "categories.csv"), cat.ToString(), new UTF8Encoding(true));

            // Pistes « Fichiers de Windows » et « Déplacer » : ancienne version de Windows, OneDrive gardé sur le PC, jeux Steam
            var extra = new StringBuilder("Piste;Dossier;Octets\n");
            await Task.Run(() =>
            {
                void Line(string kind, string path) =>
                    extra.AppendLine(string.Join(";", new[] { kind, path, StorageOverview.Measure(path, CancellationToken.None).ToString(CultureInfo.InvariantCulture) }.Select(Csv)));
                if (WindowsFiles.OldWindows() is string old) Line("WindowsOld", old);
                foreach (var f in StorageMoves.OneDriveFolders().Where(f => StorageMoves.OnDrive(f, WindowsFiles.SystemRoot))) Line("OneDrive", f);
                if (StorageMoves.SteamGames() is string steam && StorageMoves.OnDrive(steam, WindowsFiles.SystemRoot)) Line("Steam", steam);
            });
            File.WriteAllText(Path.Combine(dir, "pistes.csv"), extra.ToString(), new UTF8Encoding(true));
        }
        catch (Exception ex) { sb.AppendLine("# Vue d'ensemble : " + ex.GetType().Name + " " + ex.Message); Log.Error("Vérification de la vue d'ensemble", ex); }

        // Fichiers temporaires sans utilité : ce que Centre PC retirerait (rien n'est supprimé ici)
        try
        {
            var now = DateTime.Now;
            var sources = TempCleanup.Sources();
            var temp = new StringBuilder("Cle;Dossier;AgeJours;Octets;Fichiers;Instant\n");
            foreach (var src in sources)
            {
                var g = TempCleanup.Scan(now, CancellationToken.None, new[] { src }).FirstOrDefault();
                temp.AppendLine(string.Join(";", new[] { src.Key, src.Folder, src.MinAge.TotalDays.ToString(CultureInfo.InvariantCulture),
                    (g?.Bytes ?? 0).ToString(CultureInfo.InvariantCulture), (g?.Files.Count ?? 0).ToString(CultureInfo.InvariantCulture),
                    now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) }.Select(Csv)));
            }
            File.WriteAllText(Path.Combine(dir, "temporaires.csv"), temp.ToString(), new UTF8Encoding(true));
        }
        catch (Exception ex) { sb.AppendLine("# Fichiers temporaires : " + ex.GetType().Name + " " + ex.Message); Log.Error("Vérification des fichiers temporaires", ex); }

        // Programmes d'installation déjà utilisés et fichiers en double (vos dossiers) : ce que Centre PC proposerait
        try
        {
            var inst = new StringBuilder("Chemin;Octets;Installe\n");
            foreach (var i in await Task.Run(() => FindUsedInstallers(CancellationToken.None)))
                inst.AppendLine(string.Join(";", new[] { i.Path, i.Bytes.ToString(CultureInfo.InvariantCulture), i.InstalledAs }.Select(Csv)));
            File.WriteAllText(Path.Combine(dir, "installateurs.csv"), inst.ToString(), new UTF8Encoding(true));
            var dup = new StringBuilder("Groupe;Empreinte;Octets;Chemin\n");
            int n = 0;
            foreach (var g in await Task.Run(() => SpaceFinder.FindDuplicates(SpaceFinder.UserRoots(), SpaceFinder.MinDuplicate, null, CancellationToken.None)))
            {
                n++;
                foreach (var path in g.Paths)
                    dup.AppendLine(string.Join(";", new[] { n.ToString(CultureInfo.InvariantCulture), g.Hash, g.Size.ToString(CultureInfo.InvariantCulture), path }.Select(Csv)));
            }
            File.WriteAllText(Path.Combine(dir, "doublons.csv"), dup.ToString(), new UTF8Encoding(true));
        }
        catch (Exception ex) { sb.AppendLine("# Installateurs et doublons : " + ex.GetType().Name + " " + ex.Message); Log.Error("Vérification des installateurs et doublons", ex); }

        // Écrit en dernier : le script attend ce fichier
        try { File.WriteAllText(Path.Combine(dir, "centre-pc.csv"), sb.ToString(), new UTF8Encoding(true)); } catch { }
        _managerMeasure?.Cancel();
        App.ReleaseInstanceLock();
        Application.Current.Shutdown();
    }

    private static string Csv(string v) =>
        v.IndexOfAny(new[] { ';', '"', '\n', '\r' }) < 0 ? v : "\"" + v.Replace("\"", "\"\"").Replace('\r', ' ').Replace('\n', ' ') + "\"";
}
