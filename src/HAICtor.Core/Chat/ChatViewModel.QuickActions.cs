using HAICtor.Core.Chat.QuickActions;
using HAICtor.Core.Model;

namespace HAICtor.Core.Chat;

/// <summary>Actions rapides : commandes personnalisées envoyées d'un clic, sans les taper.</summary>
public sealed partial class ChatViewModel
{
    private QuickActionsMenu? _quickActions;

    /// <summary>Menu du bouton éclair de la saisie.</summary>
    public QuickActionsMenu QuickActions => _quickActions ??= new QuickActionsMenu(this);

    /// <summary>
    /// Envoie une commande comme un message tapé. Saisie vide : elle passe par la saisie (relance d'une session
    /// arrêtée, attente du démarrage, file si l'agent travaille). Saisie en cours : elle part sans y toucher, sauf si
    /// elle ne contient que la commande cliquée, alors vidée après l'envoi comme après un envoi normal.
    /// <paramref name="typedCommand"/> est l'appel tapé quand <paramref name="invocation"/> est son prompt développé.
    /// Sans envoi possible, la commande est mise dans la saisie.
    /// </summary>
    public async Task RunCommandAsync(string invocation, string? typedCommand = null)
    {
        if (Draft.Trim().Length == 0 && Attachments.Count == 0)
        {
            Draft = invocation;
            await SendAsync();
            return;
        }
        if (CanSend)
        {
            var draft = Draft;
            await SendNowAsync(invocation);
            if (Draft == draft && Attachments.Count == 0
                && string.Equals(draft.Trim(), (typedCommand ?? invocation).Trim(), StringComparison.OrdinalIgnoreCase))
                ClearDraft();
            return;
        }
        InsertCommand(invocation);
    }

    /// <summary>Commande mise en tête de la saisie, sans partir, pour y ajouter des arguments.</summary>
    public void InsertCommand(string invocation) =>
        Draft = Draft.Trim().Length == 0 ? invocation + " " : invocation + " " + Draft.TrimStart();

    /// <summary>
    /// Commande "/nom args" d'une session d'un autre agent remplacée par les instructions de la commande connue, suivies de ses
    /// arguments sur une nouvelle ligne : seul Claude Code a ces commandes "/". Tout autre texte (session
    /// Claude, texte qui ne commence pas par "/", commande inconnue) est rendu tel quel.
    /// </summary>
    public async Task<string> ExpandCommandAsync(string text)
    {
        if (!SendsToOtherAgent)
            return text;
        var trimmed = text.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] != '/')
            return text;
        var end = trimmed.IndexOfAny([' ', '\t', '\r', '\n']);
        var invocation = end < 0 ? trimmed : trimmed[..end];
        var arguments = end < 0 ? "" : trimmed[(end + 1)..].TrimStart();
        var commands = await Task.Run(() => CustomCommands.Read(Input.ConfigDirectory, Input.ProjectDirectory));
        var command = commands.FirstOrDefault(candidate =>
            string.Equals(candidate.Invocation, invocation, StringComparison.OrdinalIgnoreCase));
        if (command is null)
            return text;
        var instructions = CustomCommands.Instructions(command);
        return arguments.Length == 0 ? instructions : instructions + "\n" + arguments;
    }

    /// <summary>Texte envoyé pour une commande cliquée : son prompt si le message part à un autre agent que Claude Code, sinon son appel "/nom".</summary>
    public string CommandText(CustomCommand command) => SendsToOtherAgent ? CustomCommands.Instructions(command) : command.Invocation;

    /// <summary>Le prochain message part à un autre agent, qui n'a pas les commandes "/" de Claude Code.</summary>
    private bool SendsToOtherAgent => Input.Controls is { NextProvider: not SessionProvider.Claude };
}
