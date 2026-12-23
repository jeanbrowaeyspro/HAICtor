namespace HAICtor.Core.Providers;

/// <summary>Conversation à voix haute avec un agent dans sa session : il écoute, répond et lance le travail demandé.</summary>
public interface IVoiceConversation
{
    /// <summary>Conversation ouverte ou en cours d'ouverture.</summary>
    bool IsActive { get; }

    /// <summary>L'agent écoute : on peut parler.</summary>
    bool IsListening { get; }

    /// <summary><see cref="IsActive"/> ou <see cref="IsListening"/> a changé.</summary>
    event EventHandler? Changed;

    /// <summary>Conversation arrêtée par une erreur, avec son message.</summary>
    event Action<string>? Failed;

    Task StartAsync();

    Task StopAsync();
}
