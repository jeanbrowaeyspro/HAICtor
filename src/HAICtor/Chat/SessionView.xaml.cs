using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HAICtor.Core.Chat;
using HAICtor.Terminal.Controls;

namespace HAICtor.Chat;

/// <summary>
/// Zone centrale d'une session : le chat par défaut, le terminal brut de Claude Code en secours (bouton ou
/// Ctrl+Maj+T). Le terminal reste dans l'arbre visuel, masqué, pour que la pseudo-console garde sa taille.
/// Sans terminal (session qui n'a pas tourné dans HAICtor), seul le chat est affiché.
/// </summary>
public partial class SessionView : UserControl
{
    /// <param name="runInShell">Exécute une commande dans l'onglet Terminal de la session, null si elle ne tourne pas.</param>
    public SessionView(ChatViewModel chat, TerminalControl? terminal, Func<string, Task>? runInShell = null)
    {
        InitializeComponent();
        Chat = chat;
        Terminal = terminal;
        DataContext = chat;
        TerminalHost.Content = terminal;
        MarkdownRenderer.SetRunInShell(this, runInShell);
        chat.PropertyChanged += OnChatChanged;
        UpdateView();
    }

    public ChatViewModel Chat { get; }

    /// <summary>
    /// Terminal de l'agent, null pour l'historique d'une session qui n'a pas tourné dans HAICtor ou tant que
    /// l'interface texte de Vibe n'a pas été lancée.
    /// </summary>
    public TerminalControl? Terminal { get; private set; }

    /// <summary>Le terminal est lancé à la demande (Vibe) : Ctrl+Maj+T marche avant le premier lancement.</summary>
    public bool LaunchesTerminal { get; init; }

    /// <summary>Nouveau terminal de l'agent (Vibe : un par lancement de son interface texte).</summary>
    public void SetTerminal(TerminalControl? terminal)
    {
        Terminal = terminal;
        TerminalHost.Content = terminal;
        UpdateView();
        FocusContent();
    }

    /// <summary>Chat affiché : la saisie ; terminal affiché : le terminal.</summary>
    public void FocusContent() => Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusContentNow);

    /// <summary><see cref="FocusContent"/> tout de suite, pour y faire suivre une touche déjà tapée.</summary>
    public void FocusContentNow()
    {
        if (TerminalShown)
            Terminal!.Focus();
        else
            ChatPanel.FocusInput();
    }

    private bool TerminalShown => Chat.IsTerminalShown && Terminal is not null;

    /// <summary>Chat à l'écran, cible du raccourci de la dictée ; null quand le terminal est affiché.</summary>
    internal ChatView? ShownChat => TerminalShown ? null : ChatPanel;

    /// <summary>Distance entre le bas de la partie visible du fil et sa fin, en pixels.</summary>
    internal double DistanceFromBottom => ChatPanel.DistanceFromBottom;

    /// <summary>Position de lecture d'un autre fil au même début reprise : même distance de la fin.</summary>
    internal void KeepDistanceFromBottom(double distance) => ChatPanel.KeepDistanceFromBottom(distance);

    /// <summary>Ctrl+Maj+T bascule entre chat et terminal, avant que le terminal ne reçoive la touche.</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if ((Terminal is not null || LaunchesTerminal) && e.Key == Key.T && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            Chat.ToggleViewCommand.Execute(null);
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    private void OnChatChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ChatViewModel.IsTerminalShown))
            return;
        UpdateView();
        FocusContent();
    }

    private void UpdateView()
    {
        var terminal = TerminalShown;
        if (Terminal is not null)
            Terminal.Visibility = terminal ? Visibility.Visible : Visibility.Hidden;
        ChatPanel.Visibility = terminal ? Visibility.Collapsed : Visibility.Visible;
    }
}
