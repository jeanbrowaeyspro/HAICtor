using System.Windows.Input;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>Élément du fil replié par défaut, déplié ou replié d'un clic.</summary>
public abstract class ChatFoldItem : ChatItem
{
    private bool _isExpanded;

    protected ChatFoldItem(DateTimeOffset time, string text)
        : base(time)
    {
        Text = text;
        ToggleCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
    }

    public string Text { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    public ICommand ToggleCommand { get; }
}

/// <summary>
/// Réflexion de Claude avant sa réponse : repliée sous "Réflexion", texte atténué au clic. Affichée ou masquée selon
/// le réglage <see cref="ChatDisplay.ShowThinking"/>.
/// </summary>
public sealed class ChatThinkingItem(DateTimeOffset time, string text) : ChatFoldItem(time, text);
