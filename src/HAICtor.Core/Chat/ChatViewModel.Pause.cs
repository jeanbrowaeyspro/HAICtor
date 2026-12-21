using System.Windows.Input;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Relay;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>
/// Bouton Pause / Reprendre de la saisie. Pause, pendant que l'agent travaille : l'agent s'arrête dès qu'il peut,
/// sans rien couper au milieu (<see cref="RelayPause"/>). Reprendre, sinon : la pause est levée et la session arrêtée
/// relancée, avec le message de reprise des paramètres (<see cref="ChatDisplay.ResumeMessage"/>) s'il n'est pas vide.
/// La saisie n'est pas touchée.
/// </summary>
public sealed partial class ChatViewModel
{
    private bool _isPauseRequested;
    private RelayCommand? _pauseCommand;

    /// <summary>Message de reprise par défaut (traduit), tant qu'il n'est pas réglé dans les paramètres.</summary>
    public const string ResumePrompt = "continue";

    /// <summary>Pause demandée, Claude ne s'est pas encore arrêté : le bouton reste enfoncé, un second clic annule.</summary>
    public bool IsPauseRequested
    {
        get => _isPauseRequested;
        private set
        {
            if (SetField(ref _isPauseRequested, value))
                _responder.Pause(value);
        }
    }

    /// <summary>Pause (ou son annulation) si l'agent travaille, sinon reprise.</summary>
    public ICommand PauseCommand => _pauseCommand ??= new RelayCommand(() => PauseOrResumeAsync().Forget());

    public async Task PauseOrResumeAsync()
    {
        if (IsRunning)
        {
            IsPauseRequested = !IsPauseRequested;
            return;
        }
        await ResumeAsync();
    }

    private async Task ResumeAsync()
    {
        var message = ChatDisplay.Instance.ResumeMessage.Trim();
        if (IsEnded)
        {
            // Relance refusée : la saisie revient telle qu'avant la relance (vue de la session réaffichée).
            var draft = DraftMessage ?? "";
            if (_relaunch?.Invoke(message) != true)
                SetDraft(draft);
            return;
        }
        CancelPause();
        if (message.Length == 0 || !_acceptsInput || _question is not null || _rewind is not null || Switch?.Invoke(message) == true)
            return;
        await SendNowAsync(message);
    }

    /// <summary>Arrêt de Claude Code ou nouveau message : la pause demandée n'a plus lieu d'être.</summary>
    private void CancelPause()
    {
        EndPauseRequest();
        _responder.Pause(false);
    }

    /// <summary>
    /// Session principale arrêtée : le bouton passe à Reprendre, mais la pause reste posée pour les sous-agents en
    /// arrière-plan, jusqu'au prochain message (<see cref="RelayPause.EndsAt"/>).
    /// </summary>
    private void EndPauseRequest() => SetField(ref _isPauseRequested, false, nameof(IsPauseRequested));
}
