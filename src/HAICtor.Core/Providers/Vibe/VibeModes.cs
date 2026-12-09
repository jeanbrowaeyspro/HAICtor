using HAICtor.Core.Sessions;

namespace HAICtor.Core.Providers.Vibe;

/// <summary>
/// Correspondance entre les modes de permission de HAICtor et les modes d'approbation de Mistral Vibe. Plan n'a pas
/// d'équivalent, "auto-approve" (tout accepté) n'est jamais proposé. Seuls les modes de la liste donnée par Vibe sont
/// envoyés : un mode inconnu y est accepté sans erreur et sans effet.
/// </summary>
public static class VibeModes
{
    public const string Ask = "ask";
    public const string AcceptEdits = "accept-edits";
    public const string SmartApprove = "smart-approve";

    /// <summary>Identifiant du réglage de mode dans les options de session (configOptions).</summary>
    public const string ConfigId = "mode";

    /// <summary>Mode Vibe d'un mode HAICtor ; null pour Plan.</summary>
    public static string? ToVibe(PermissionMode mode) => mode switch
    {
        PermissionMode.Manual => Ask,
        PermissionMode.AcceptEdits => AcceptEdits,
        PermissionMode.Auto => SmartApprove,
        _ => null,
    };

    /// <summary>Mode HAICtor d'un mode Vibe ; null pour un mode sans équivalent (auto-approve).</summary>
    public static PermissionMode? FromVibe(string? mode) => mode switch
    {
        Ask => PermissionMode.Manual,
        AcceptEdits => PermissionMode.AcceptEdits,
        SmartApprove => PermissionMode.Auto,
        _ => null,
    };

    /// <summary>Modes HAICtor proposés pour une session dont Vibe annonce <paramref name="available"/>.</summary>
    public static IReadOnlyList<PermissionMode> Offered(IEnumerable<string> available) =>
        available.Select(FromVibe).OfType<PermissionMode>().Distinct().Order().ToArray();

    /// <summary>
    /// Mode à envoyer pour <paramref name="wanted"/> : lui s'il est proposé, sinon Manuel (le plus prudent), null si
    /// Vibe ne propose aucun mode connu.
    /// </summary>
    public static string? Choose(PermissionMode wanted, IReadOnlyCollection<string> available)
    {
        if (ToVibe(wanted) is { } mode && available.Contains(mode))
            return mode;
        return available.Contains(Ask) ? Ask : null;
    }
}
