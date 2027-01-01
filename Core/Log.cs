namespace CentrePC.Core;

/// <summary>
/// Journal local des erreurs et des événements importants (Journaux\centrepc.log). Le fichier n'est jamais envoyé :
/// il sert à comprendre un problème (« Ouvrir le journal » dans Réglages). Taille limitée à ~1 Mo, et rien n'y reste
/// plus de 90 jours : au premier message de chaque lancement, les entrées plus anciennes sont retirées.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static bool _ageChecked;
    public static string FilePath => Path.Combine(Settings.DataDir, "Journaux", "centrepc.log");

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string context, Exception ex)
    {
        Write("ERREUR", $"{context} : {ex?.GetType().Name} {ex?.Message}{(ex?.InnerException != null ? " → " + ex.InnerException.Message : "")}");
        Feedback.RecordError(context, ex);   // seulement si l'utilisateur a donné son accord (voir Feedback)
    }

    /// <summary>
    /// Erreur avec la pile d'appels de l'exception d'origine (journal local seulement, rien n'est envoyé) : pour les
    /// erreurs qui ne disent pas d'où elles viennent, comme celles des tâches en arrière-plan.
    /// </summary>
    public static void ErrorWithStack(string context, Exception ex)
    {
        var origin = ex is AggregateException ag ? ag.Flatten().InnerExceptions.FirstOrDefault() ?? ex : ex;
        var stack = origin?.ToString() ?? "";
        if (stack.Length > 3000) stack = stack[..3000] + "…";
        Write("ERREUR", $"{context} : {origin?.GetType().Name} {origin?.Message}\n{stack}");
        Feedback.RecordError(context, ex);
    }

    /// <summary>Erreur détaillée (pile d'appels) : pour les plantages.</summary>
    public static void Crash(string context, Exception ex)
    {
        Write("PLANTAGE", $"{context}\n{ex}");
        Feedback.RecordError("Plantage : " + context, ex);
    }

    /// <summary>
    /// Retire du journal les entrées datées d'avant <paramref name="limit"/> (les lignes de suite d'une entrée, comme
    /// une pile d'appels, partent avec elle), dans le journal et dans l'ancien journal (« .1 »).
    /// </summary>
    internal static void Prune(string path, DateTime limit)
    {
        foreach (var file in new[] { path, path + ".1" })
        try
        {
            if (!File.Exists(file)) continue;
            var lines = File.ReadAllLines(file);
            var kept = new List<string>(lines.Length);
            bool keep = true;
            foreach (var line in lines)
            {
                if (line.Length >= 10 && DateTime.TryParseExact(line[..10], "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var d))
                    keep = d >= limit.Date;
                if (keep) kept.Add(line);
            }
            if (kept.Count == 0) File.Delete(file);
            else if (kept.Count < lines.Length) File.WriteAllLines(file, kept);
        }
        catch { }
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var fi = new FileInfo(path);
                if (!_ageChecked) { _ageChecked = true; Prune(path, DateTime.Now.AddDays(-90)); fi.Refresh(); }
                if (fi.Exists && fi.Length > 1_000_000)
                {
                    var old = path + ".1";
                    File.Delete(old);
                    File.Move(path, old);
                }
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch { /* le journal ne doit jamais faire planter l'appli */ }
    }
}
