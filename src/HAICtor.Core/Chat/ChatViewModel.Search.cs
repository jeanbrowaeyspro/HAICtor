namespace HAICtor.Core.Chat;

/// <summary>Recherche dans le fil (Ctrl+F).</summary>
public sealed partial class ChatViewModel
{
    private ChatSearch? _search;

    /// <summary>Barre de recherche du fil, en haut à droite du chat.</summary>
    public ChatSearch Search => _search ??= new ChatSearch(Items);
}
