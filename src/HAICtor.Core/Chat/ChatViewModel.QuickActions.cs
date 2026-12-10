using HAICtor.Core.Chat.QuickActions;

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
    /// un retour en arrière, une question ou le démarrage l'en empêchent ; elle est alors mise dans la saisie.
    /// </summary>
    public async Task RunCommandAsync(string invocation)
    {
        if (Draft.Trim().Length == 0 && Attachments.Count == 0)
        {
            Draft = invocation;
            await SendAsync();
            return;
        }
        if (CanSend)
        {
            await SendNowAsync(invocation);
            return;
        }
        InsertCommand(invocation);
    }

    /// <summary>Commande mise en tête de la saisie, sans partir, pour y ajouter des arguments.</summary>
    public void InsertCommand(string invocation) =>
        Draft = Draft.Trim().Length == 0 ? invocation + " " : invocation + " " + Draft.TrimStart();
}
