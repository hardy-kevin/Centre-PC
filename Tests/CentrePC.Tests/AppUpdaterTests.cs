using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

public class AppUpdaterTests
{
    [Theory]
    [InlineData(true, true, false, false, true)]    // près de l'horloge, nouvelle version : installée seule
    [InlineData(true, true, true, false, false)]    // fenêtre ouverte : proposée, jamais imposée
    [InlineData(false, true, false, false, false)]  // vérification automatique désactivée
    [InlineData(true, false, false, false, false)]  // pas de nouvelle version
    [InlineData(true, true, false, true, false)]    // installation déjà en cours
    public void InstallationSansDemander(bool auto, bool newer, bool visible, bool busy, bool expected) =>
        Assert.Equal(expected, AppUpdater.CanInstallSilently(auto, newer, visible, busy));

    [Fact]
    public void LaNouvelleVersionRestePresDeLHorloge()
    {
        Assert.Equal("--updated --tray", AppUpdater.RestartArguments(background: true));
        Assert.Equal("--updated", AppUpdater.RestartArguments(background: false));
    }
}
