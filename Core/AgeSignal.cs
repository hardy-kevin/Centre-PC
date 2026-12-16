using System.Reflection;

namespace CentrePC.Core;

/// <summary>Tranche d'âge que Windows indique pour l'utilisateur de la session (comptes Microsoft seulement).</summary>
public enum AgeBracket { Unknown, Under10, From10To12, From13To15, From16To17, Adult }

/// <summary>
/// Signal d'âge de Windows (API « Windows Age » : User.GetUserAgeRangeAsync), demandé une fois à chaque lancement.
/// Le résultat reste en mémoire pendant la session : il n'est jamais écrit sur le disque, ni dans les réglages, un journal,
/// un rapport ou un retour. Seul usage : pas de recherche en ligne quand Windows indique un utilisateur de moins de 13 ans.
/// Signal absent, inconnu ou refusé : rien n'est supposé (ni enfant, ni adulte) et rien ne change.
/// Seule la tranche d'âge est demandée (pas l'état de vérification de l'âge).
/// </summary>
public static class AgeSignal
{
    private static readonly object Lock = new();
    private static Task<AgeBracket> _request;

    /// <summary>Délai maximal d'attente de Windows : au-delà, le signal est « inconnu » pour la session.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>Lecture du signal (bornes incluses), remplaçable par les tests. null = inconnu.</summary>
    internal static Func<Task<(int lower, int upper)?>> Reader = ReadFromWindowsAsync;

    /// <summary>Lance la demande du lancement (sans attendre). Appelé une fois au démarrage de Centre PC.</summary>
    public static void RequestAtLaunch()
    {
        lock (Lock) _request ??= Task.Run(() => ReadAsync());
    }

    /// <summary>Tranche d'âge de la session ; demandée maintenant si elle ne l'a pas encore été.</summary>
    public static Task<AgeBracket> CurrentAsync()
    {
        RequestAtLaunch();
        lock (Lock) return _request;
    }

    /// <summary>Vrai seulement si Windows indique « moins de 10 ans » ou « 10-12 ans ». Inconnu : faux.</summary>
    public static bool IsUnder13(AgeBracket bracket) => bracket is AgeBracket.Under10 or AgeBracket.From10To12;

    /// <summary>Vrai si la recherche en ligne est permise pour cette session (signal inconnu compris).</summary>
    public static async Task<bool> OnlineSearchAllowedAsync() => !IsUnder13(await CurrentAsync());

    /// <summary>Bornes renvoyées par Windows → tranche. Toute valeur hors des cinq tranches documentées : inconnu.</summary>
    public static AgeBracket FromBounds(int lower, int upper) => (lower, upper) switch
    {
        (0, 9) => AgeBracket.Under10,
        (10, 12) => AgeBracket.From10To12,
        (13, 15) => AgeBracket.From13To15,
        (16, 17) => AgeBracket.From16To17,
        (18, int.MaxValue) => AgeBracket.Adult,
        _ => AgeBracket.Unknown,
    };

    /// <summary>Tests : oublie le signal de la session et remplace la lecture.</summary>
    internal static void ResetForTests(Func<Task<(int lower, int upper)?>> reader)
    {
        lock (Lock) { _request = null; Reader = reader ?? (() => Task.FromResult<(int, int)?>(null)); }
    }

    private static async Task<AgeBracket> ReadAsync()
    {
        try
        {
            var read = Reader();
            var done = await Task.WhenAny(read, Task.Delay(Timeout)).ConfigureAwait(false);
            if (done != read) return AgeBracket.Unknown;
            var bounds = await read.ConfigureAwait(false);
            return bounds is { } b ? FromBounds(b.lower, b.upper) : AgeBracket.Unknown;
        }
        catch { return AgeBracket.Unknown; }   // refus d'accès, Windows trop ancien, API désactivée : inconnu
    }

    /// <summary>Vrai si la version de Windows ciblée par la compilation connaît l'API (méthode présente dans la projection).</summary>
    public static bool ApiKnownAtBuild => typeof(Windows.System.User).GetMethod("GetUserAgeRangeAsync", Type.EmptyTypes) != null;

    // L'API est appelée par réflexion : la compilation réussit quelle que soit la version des définitions de Windows
    // installée, et Windows 10 ou un Windows 11 sans l'API donnent simplement « inconnu ».
    private static async Task<(int lower, int upper)?> ReadFromWindowsAsync()
    {
        var userType = typeof(Windows.System.User);
        var getRange = userType.GetMethod("GetUserAgeRangeAsync", Type.EmptyTypes);
        var getDefault = userType.GetMethod("GetDefault", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
        if (getRange == null || getDefault == null) return null;
        if (!Windows.Foundation.Metadata.ApiInformation.IsMethodPresent("Windows.System.User", "GetUserAgeRangeAsync")) return null;

        var user = getDefault.Invoke(null, null);   // utilisateur de la session qui exécute Centre PC
        if (user == null) return null;
        var operation = getRange.Invoke(user, null);
        if (operation == null) return null;

        // IAsyncOperation<UserAgeRange> → Task<UserAgeRange>
        var resultType = getRange.ReturnType.GetGenericArguments()[0];
        var asTask = typeof(WindowsRuntimeSystemExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First(m => m.Name == "AsTask" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1
                        && m.GetParameters()[0].ParameterType.IsGenericType
                        && m.GetParameters()[0].ParameterType.GetGenericTypeDefinition() == typeof(Windows.Foundation.IAsyncOperation<>))
            .MakeGenericMethod(resultType);
        var task = (Task)asTask.Invoke(null, new[] { operation });
        await task.ConfigureAwait(false);
        var range = task.GetType().GetProperty("Result").GetValue(task);
        if (range == null) return null;   // âge inconnu, compte local, API désactivée par une stratégie

        var lower = resultType.GetProperty("Lower")?.GetValue(range);
        var upper = resultType.GetProperty("Upper")?.GetValue(range);
        return lower is int l && upper is int u ? (l, u) : null;
    }
}
