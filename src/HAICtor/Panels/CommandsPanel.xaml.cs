using System.Windows.Controls;
using HAICtor.Chat;
using HAICtor.Core.Chat;

namespace HAICtor.Panels;

/// <summary>
/// Onglet Commandes : appels d'outil de la session affichée (<see cref="ChatViewModel.Commands"/>), dépliables au
/// clic. Le chat ne les montre pas.
/// </summary>
public partial class CommandsPanel : UserControl
{
    private readonly ScrollFollower _follower;
    private ChatViewModel? _chat;

    public CommandsPanel()
    {
        InitializeComponent();
        _follower = new ScrollFollower(List, "Scroller", BottomButton);
        DataContext = null;
    }

    /// <summary>Chat de la session affichée, null sans session.</summary>
    public ChatViewModel? Chat
    {
        get => _chat;
        set
        {
            if (value == _chat)
                return;
            _chat = value;
            DataContext = value;
            _follower.ResetToBottom();
        }
    }
}
