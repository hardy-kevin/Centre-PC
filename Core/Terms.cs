namespace CentrePC.Core;

/// <summary>
/// Conditions d'utilisation : version en vigueur (la même que l'en-tête de CONDITIONS.md) et acceptation enregistrée.
/// Elles sont acceptées explicitement au premier lancement, puis de nouveau quand la version change. L'acceptation
/// reste sur le PC (config.json) : elle n'est envoyée nulle part.
/// </summary>
public static class Terms
{
    /// <summary>Version des conditions (date de CONDITIONS.md). La changer redemande l'accord à tous les utilisateurs.</summary>
    public const string Version = "2026-12-11";

    /// <summary>Résumé des changements depuis la version précédente, montré aux utilisateurs qui avaient déjà accepté.</summary>
    public static readonly string[] Changes =
    {
        "La recherche en ligne des applications inconnues devient un choix : Centre PC vous demande, juste après, si vous l'acceptez. "
            + "Sans votre accord, aucun nom d'application ne part sans que vous le demandiez.",
        "Retours anonymes : retirer votre accord efface aussi, automatiquement, ce qui avait déjà été envoyé. Les logiciels liés à la santé, "
            + "à la religion ou à la vie privée ne sont jamais cités, et les identifiants techniques (adresses IP, identifiants du PC) sont retirés des erreurs.",
        "La page Confidentialité précise qui est responsable des données, où elles sont gardées, combien de temps, et vos droits, dont celui de saisir la CNIL. "
            + "Une adresse dédiée reçoit les demandes sur vos données : centrepc.confidentialite@gmail.com.",
    };

    /// <summary>Vrai si l'utilisateur doit (encore) accepter les conditions : jamais acceptées, ou version différente.</summary>
    public static bool NeedsAcceptance(Config cfg) => cfg == null || cfg.TermsAccepted != Version;

    /// <summary>Vrai si une version précédente avait déjà été acceptée, ou utilisée avant l'acceptation explicite (mise à jour).</summary>
    public static bool IsUpdate(Config cfg) => cfg != null && (cfg.TermsAccepted != null || cfg.OnboardingDone);

    public static void Accept(Config cfg, DateTime now)
    {
        cfg.TermsAccepted = Version;
        cfg.TermsAcceptedOn = now;
    }
}
