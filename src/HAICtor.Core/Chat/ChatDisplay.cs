using HAICtor.Core.Localization;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>Réglages d'affichage communs aux chats de toutes les sessions, suivis par les vues dès qu'ils changent.</summary>
public sealed class ChatDisplay : ObservableObject
{
    public static ChatDisplay Instance { get; } = new();

    private ChatDisplay() => Localizer.Instance.PropertyChanged += (_, _) => OnPropertyChanged(nameof(DictationShortcutHint));

    private bool _showThinking = true;

    /// <summary>Réflexion de Claude affichée dans le fil (<see cref="ChatThinkingItem"/>), repliée.</summary>
    public bool ShowThinking
    {
        get => _showThinking;
        set => SetField(ref _showThinking, value);
    }

    private DictationGesture _dictationGesture;

    /// <summary>Geste du bouton micro et du raccourci de la dictée.</summary>
    public DictationGesture DictationGesture
    {
        get => _dictationGesture;
        set => SetField(ref _dictationGesture, value);
    }

    private string _dictationShortcut = DictationKeys.Default;

    /// <summary>Touche du raccourci de la dictée (nom de touche WPF), vide pour aucun raccourci.</summary>
    public string DictationShortcut
    {
        get => _dictationShortcut;
        set
        {
            if (SetField(ref _dictationShortcut, value))
                OnPropertyChanged(nameof(DictationShortcutHint));
        }
    }

    /// <summary>Raccourci de la dictée montré dans la bulle du bouton micro, null sans raccourci.</summary>
    public string? DictationShortcutHint =>
        DictationKeys.Choices.FirstOrDefault(key => key.Value.Length > 0 && key.Value == DictationShortcut) is { } key
            ? Localizer.Instance.Format("Keyboard shortcut: {0}", Localizer.Instance[key.Label])
            : null;

    private string _resumeMessage = ChatViewModel.ResumePrompt;

    /// <summary>Message envoyé par le bouton Reprendre, vide pour reprendre sans message.</summary>
    public string ResumeMessage
    {
        get => _resumeMessage;
        set => SetField(ref _resumeMessage, value);
    }
}
