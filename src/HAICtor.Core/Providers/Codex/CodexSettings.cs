using System.Text.Json.Nodes;
using HAICtor.Core.Sessions;

namespace HAICtor.Core.Providers.Codex;

/// <summary>Réglages d'une session Codex, envoyés avec chaque tour.</summary>
/// <param name="Model">Identifiant du modèle, vide pour celui de Codex.</param>
/// <param name="Effort">Niveau de réflexion, vide pour celui du modèle.</param>
public sealed record CodexSettings(PermissionMode Mode, string Model, string Effort)
{
    /// <summary>Codex demande avant toute commande.</summary>
    private const string Untrusted = "untrusted";

    /// <summary>Codex demande ce que son bac à sable interdit.</summary>
    private const string OnRequest = "on-request";

    /// <summary>
    /// Plan : lecture seule sans demande pour chaque lecture. L'accès total n'est jamais demandé.
    /// </summary>
    private bool ReadsOnly => Mode is PermissionMode.Manual or PermissionMode.Plan;

    private string ApprovalPolicy => Mode == PermissionMode.Manual ? Untrusted : OnRequest;

    /// <summary>Toujours envoyé : Codex peut avoir "auto_review" par défaut.</summary>
    private string Reviewer => Mode == PermissionMode.Auto ? "auto_review" : "user";

    /// <summary>Réglages d'ouverture d'un fil (thread/start, thread/resume), ajoutés à <paramref name="parameters"/>.</summary>
    public JsonObject ForThread(JsonObject parameters)
    {
        parameters["approvalPolicy"] = ApprovalPolicy;
        parameters["approvalsReviewer"] = Reviewer;
        parameters["sandbox"] = ReadsOnly ? "read-only" : "workspace-write";
        if (Model.Length > 0)
            parameters["model"] = Model;
        return parameters;
    }

    /// <summary>Réglages d'un tour (turn/start) ou des tours suivants (thread/settings/update), ajoutés à <paramref name="parameters"/>.</summary>
    public JsonObject ForTurn(JsonObject parameters)
    {
        parameters["approvalPolicy"] = ApprovalPolicy;
        parameters["approvalsReviewer"] = Reviewer;
        parameters["sandboxPolicy"] = ReadsOnly
            ? new JsonObject { ["type"] = "readOnly", ["networkAccess"] = false }
            : new JsonObject
            {
                ["type"] = "workspaceWrite",
                ["writableRoots"] = new JsonArray(),
                ["networkAccess"] = false,
                ["excludeTmpdirEnvVar"] = false,
                ["excludeSlashTmp"] = false,
            };
        parameters["summary"] = "auto";
        if (Model.Length == 0)
            return parameters;
        parameters["model"] = Model;
        if (Effort.Length > 0)
            parameters["effort"] = Effort;
        // Envoyé aussi hors du mode plan : le fil garde sinon le mode du tour précédent.
        parameters["collaborationMode"] = new JsonObject
        {
            ["mode"] = Mode == PermissionMode.Plan ? "plan" : "default",
            ["settings"] = new JsonObject
            {
                ["model"] = Model,
                ["reasoning_effort"] = Effort.Length > 0 ? Effort : null,
                ["developer_instructions"] = null,
            },
        };
        return parameters;
    }
}
