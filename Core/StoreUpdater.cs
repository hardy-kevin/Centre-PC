using Windows.Services.Store;

namespace CentrePC.Core;

/// <summary>
/// Version Microsoft Store : le Store n'installe pas une nouvelle version tant que Centre PC tourne, et Centre PC reste
/// souvent ouvert près de l'horloge des jours durant. Centre PC demande donc lui-même au Store de télécharger puis
/// d'installer la nouvelle version, sans rien afficher. Le Store ferme alors Centre PC et Windows le relance près de
/// l'horloge (RegisterApplicationRestart). Seulement si l'utilisateur a laissé « Mises à jour des applications » activé
/// dans le Store et n'est pas sur une connexion limitée : sinon rien n'est fait, son choix est respecté.
/// </summary>
public static class StoreUpdater
{
    public enum Result { NoUpdate, NotAllowed, Postponed, Installing, Failed }

    /// <param name="canRestartNow">Vérifié juste avant l'installation (qui ferme Centre PC) : fenêtre toujours cachée.</param>
    public static async Task<Result> TryInstallSilentlyAsync(Func<bool> canRestartNow)
    {
        if (!Native.IsPackaged) return Result.NoUpdate;
        try
        {
            var ctx = StoreContext.GetDefault();
            var updates = await ctx.GetAppAndOptionalStorePackageUpdatesAsync();
            if (updates == null || updates.Count == 0) return Result.NoUpdate;
            if (!ctx.CanSilentlyDownloadStorePackageUpdates) return Result.NotAllowed;
            var download = await ctx.TrySilentDownloadStorePackageUpdatesAsync(updates);
            if (download.OverallState != StorePackageUpdateState.Completed) return Result.Failed;
            if (!canRestartNow()) return Result.Postponed;
            Log.Info("Installation de la nouvelle version par le Microsoft Store (Centre PC près de l'horloge)");
            var install = await ctx.TrySilentDownloadAndInstallStorePackageUpdatesAsync(updates);
            return install.OverallState == StorePackageUpdateState.Completed ? Result.Installing : Result.Failed;
        }
        catch (Exception ex)
        {
            Log.Error("Mise à jour par le Microsoft Store", ex);
            return Result.Failed;
        }
    }
}
