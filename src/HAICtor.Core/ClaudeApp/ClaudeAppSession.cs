namespace HAICtor.Core.ClaudeApp;

/// <summary>Session de l'onglet Code de l'application Claude, lue dans son fichier local_&lt;identifiant&gt;.json.</summary>
/// <param name="AppSessionId">Identifiant de l'application (local_...), qui est aussi le nom du fichier.</param>
/// <param name="CliSessionId">Identifiant de Claude Code : celui du fichier .jsonl et de --resume.</param>
/// <param name="Cwd">Dossier de travail de la session.</param>
/// <param name="BridgeSessionId">
/// Session Remote Control rattachée (session_...), dernière du champ bridgeSessionIds, null s'il n'y en a pas.
/// </param>
public sealed record ClaudeAppSession(
    string AppSessionId,
    Guid CliSessionId,
    string Cwd,
    string Title,
    DateTime CreatedAt,
    DateTime LastActivityAt,
    bool IsArchived,
    string? Model,
    string? Effort,
    string? BridgeSessionId);

/// <summary>Session de HAICtor à inscrire dans l'application Claude.</summary>
/// <param name="Model">Modèle complet (claude-...) ou null s'il n'est pas connu.</param>
/// <param name="PermissionMode">Mode de permission sous le nom de Claude Code (default, acceptEdits, plan, auto).</param>
/// <param name="BridgeSessionId">Session Remote Control ouverte par Claude Code (session_...), null si elle n'est pas connue.</param>
public sealed record ClaudeAppRegistration(
    Guid CliSessionId,
    string Cwd,
    string Title,
    DateTime CreatedAt,
    DateTime LastActivityAt,
    string? Model,
    string Effort,
    string PermissionMode,
    string? BridgeSessionId);
