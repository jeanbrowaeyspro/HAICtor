using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Providers;
using HAICtor.Core.Threading;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>État de la conversation vocale montré par son bouton.</summary>
public enum ConversationState
{
    /// <summary>Au repos.</summary>
    Idle,

    /// <summary>Micro et liaison en cours d'ouverture : on ne peut pas encore parler.</summary>
    Opening,

    /// <summary>L'agent écoute et répond à voix haute.</summary>
    Listening,
}

/// <summary>Conversation vocale de l'agent de la session, telle que le chat la montre et la commande (fil de l'interface).</summary>
public sealed class ChatConversation : ObservableObject
{
    private readonly IVoiceConversation _conversation;
    private readonly string _agent;
    private ConversationState _state;
    private bool _canStart;
    private string? _message;

    /// <param name="agent">Nom de l'agent, dans les messages d'échec.</param>
    public ChatConversation(IVoiceConversation conversation, string agent)
    {
        _conversation = conversation;
        _agent = agent;
        conversation.Changed += (_, _) => Update();
        conversation.Failed += OnFailed;
        conversation.Heard += text => Heard?.Invoke(text);
    }

    /// <summary>On peut parler, l'écoute s'est arrêtée ou la conversation a échoué : signalé par les sons de la dictée.</summary>
    public event Action<DictationCue>? Cue;

    /// <summary>Phrase finie dite par l'utilisateur.</summary>
    public event Action<string>? Heard;

    public ConversationState State
    {
        get => _state;
        private set
        {
            var previous = _state;
            if (!SetField(ref _state, value))
                return;
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(IsAvailable));
            if (value == ConversationState.Listening)
                Cue?.Invoke(DictationCue.Started);
            else if (previous == ConversationState.Listening)
                Cue?.Invoke(DictationCue.Stopped);
        }
    }

    /// <summary>Conversation ouverte ou en cours d'ouverture.</summary>
    public bool IsActive => State != ConversationState.Idle;

    /// <summary>La conversation peut démarrer, ou celle en cours s'arrêter.</summary>
    public bool IsAvailable => IsActive || _canStart;

    /// <summary>Message d'échec montré sous la saisie, null sans échec.</summary>
    public string? Message
    {
        get => _message;
        private set => SetField(ref _message, value);
    }

    /// <summary>L'agent peut converser : session ouverte, aucune dictée en cours.</summary>
    public void Refresh(bool canStart)
    {
        if (_canStart == canStart)
            return;
        _canStart = canStart;
        OnPropertyChanged(nameof(IsAvailable));
    }

    /// <summary>Démarre la conversation, ou arrête celle en cours.</summary>
    public void Toggle()
    {
        if (IsActive)
        {
            Log.Info("Conversation vocale : arrêt demandé.");
            _conversation.StopAsync().Forget();
        }
        else if (IsAvailable)
        {
            Log.Info("Conversation vocale : démarrage.");
            Message = null;
            _conversation.StartAsync().Forget();
        }
    }

    private void Update() => State = _conversation.IsListening ? ConversationState.Listening
        : _conversation.IsActive ? ConversationState.Opening
        : ConversationState.Idle;

    private void OnFailed(string error)
    {
        Log.Warning($"Conversation vocale interrompue : {error}");
        Message = Localizer.Instance.Format("The conversation with {0} stopped: {1}", _agent, error);
        Cue?.Invoke(DictationCue.Failed);
    }
}
