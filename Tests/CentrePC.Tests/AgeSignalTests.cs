using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

/// <summary>
/// Signal d'âge de Windows : tranches reconnues, inconnu jamais interprété, recherche en ligne coupée seulement
/// sous 13 ans, signal gardé en mémoire et jamais écrit.
/// </summary>
public class AgeSignalTests
{
    private static Func<Task<(int lower, int upper)?>> Gives(int lower, int upper) => () => Task.FromResult<(int, int)?>((lower, upper));

    [Theory]
    [InlineData(0, 9, AgeBracket.Under10)]
    [InlineData(10, 12, AgeBracket.From10To12)]
    [InlineData(13, 15, AgeBracket.From13To15)]
    [InlineData(16, 17, AgeBracket.From16To17)]
    [InlineData(18, int.MaxValue, AgeBracket.Adult)]
    [InlineData(5, 9, AgeBracket.Unknown)]
    [InlineData(18, 99, AgeBracket.Unknown)]
    [InlineData(-1, -1, AgeBracket.Unknown)]
    public void Seules_les_cinq_tranches_de_Windows_sont_reconnues(int lower, int upper, AgeBracket expected)
        => Assert.Equal(expected, AgeSignal.FromBounds(lower, upper));

    [Theory]
    [InlineData(0, 9, false)]
    [InlineData(10, 12, false)]
    [InlineData(13, 15, true)]
    [InlineData(16, 17, true)]
    [InlineData(18, int.MaxValue, true)]
    public async Task La_recherche_en_ligne_est_coupee_seulement_sous_13_ans(int lower, int upper, bool allowed)
    {
        Sandbox.Reset();
        AgeSignal.ResetForTests(Gives(lower, upper));
        Assert.Equal(allowed, await AgeSignal.OnlineSearchAllowedAsync());
    }

    [Fact]
    public async Task Un_signal_absent_ou_en_erreur_ne_change_rien()
    {
        Sandbox.Reset();
        Assert.Equal(AgeBracket.Unknown, await AgeSignal.CurrentAsync());
        Assert.True(await AgeSignal.OnlineSearchAllowedAsync());

        AgeSignal.ResetForTests(() => throw new UnauthorizedAccessException("E_ACCESSDENIED"));
        Assert.Equal(AgeBracket.Unknown, await AgeSignal.CurrentAsync());
        Assert.True(await AgeSignal.OnlineSearchAllowedAsync());

        AgeSignal.ResetForTests(() => Task.FromException<(int, int)?>(new InvalidOperationException()));
        Assert.True(await AgeSignal.OnlineSearchAllowedAsync());
    }

    [Fact]
    public async Task Windows_qui_ne_repond_pas_donne_inconnu()
    {
        Sandbox.Reset();
        AgeSignal.ResetForTests(async () => { await Task.Delay(AgeSignal.Timeout + TimeSpan.FromSeconds(2)); return (0, 9); });
        Assert.Equal(AgeBracket.Unknown, await AgeSignal.CurrentAsync());
    }

    [Fact]
    public async Task Le_signal_est_demande_une_fois_par_lancement()
    {
        Sandbox.Reset();
        int calls = 0;
        AgeSignal.ResetForTests(() => { Interlocked.Increment(ref calls); return Task.FromResult<(int, int)?>((10, 12)); });
        AgeSignal.RequestAtLaunch();
        await AgeSignal.CurrentAsync();
        await AgeSignal.OnlineSearchAllowedAsync();
        AgeSignal.RequestAtLaunch();
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Sous_13_ans_aucune_application_n_est_cherchee_en_ligne()
    {
        Sandbox.Reset();
        AgeSignal.ResetForTests(Gives(10, 12));
        var app = new AppItem { Name = "Logiciel inconnu de test", Target = Sandbox.FakeExe("Inconnu") };
        Assert.Equal(0, await OnlineClassifier.ClassifyAsync(new List<AppItem> { app }, null));
        Assert.True(OnlineClassifier.NeverSearched(app.Name));   // rien n'a été demandé ni noté
    }

    [Fact]
    public async Task Le_signal_n_est_jamais_ecrit_sur_le_disque()
    {
        Sandbox.Reset();
        AgeSignal.ResetForTests(Gives(10, 12));
        Assert.Equal(AgeBracket.From10To12, await AgeSignal.CurrentAsync());
        Settings.Flush();
        foreach (var file in Directory.EnumerateFiles(Sandbox.Root, "*", SearchOption.AllDirectories))
        {
            string text;
            try { text = File.ReadAllText(file); } catch { continue; }
            Assert.DoesNotContain("From10To12", text);
            Assert.DoesNotContain("AgeBracket", text);
            Assert.DoesNotContain("AgeRange", text);
        }
    }

    /// <summary>
    /// Les définitions de Windows utilisées pour compiler doivent connaître l'API, sinon le signal reste toujours inconnu.
    /// En cas d'échec : mettre à jour le SDK .NET 8, ou fixer WindowsSdkPackageVersion dans CentrePC.csproj et ici.
    /// </summary>
    // Mis de côté le 15/12/2026 à la demande de Kevin, à réactiver fin décembre : la projection Windows pour .NET 8
    // ne contient pas encore GetUserAgeRangeAsync (piste : .NET 10 et un paquet Microsoft.Windows.SDK.NET.Ref récent).
    [Fact(Skip = "Mis de côté jusqu'à fin décembre 2026 : API d'âge absente de la projection Windows pour .NET 8")]
    public void La_compilation_connait_l_API_d_age_de_Windows()
        => Assert.True(AgeSignal.ApiKnownAtBuild, "Windows.System.User.GetUserAgeRangeAsync absent des définitions de Windows utilisées pour compiler");
}
