using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HAICtor.Core.Chat;
using HAICtor.Core.Chat.Input;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using Microsoft.Win32;

namespace HAICtor.Chat;

/// <summary>
/// Chat d'une session (<see cref="ChatViewModel"/> en contexte) : fil de la conversation qui suit la fin tant que
/// l'utilisateur n'est pas remonté, demandes d'autorisation et saisie.
/// </summary>
public partial class ChatView : UserControl
{
    private readonly ScrollFollower _follower;
    private readonly ThreadSelection _selection;

    public ChatView()
    {
        InitializeComponent();
        _follower = new ScrollFollower(Thread, "Scroller", BottomButton);
        _selection = new ThreadSelection(Thread, () => Scroller, SelectionMarks);
        CommandManager.AddPreviewCanExecuteHandler(InputBox, OnInputCanPaste);
        CommandManager.AddPreviewExecutedHandler(InputBox, OnInputPaste);
        // Bouton scindé Envoyer | flèche : coins arrondis et bordure seulement à l'extérieur (propriété jointe lue par le gabarit Fluent).
        SendButton.SetValue(Border.CornerRadiusProperty, new CornerRadius(4, 0, 0, 4));
        SendButton.BorderThickness = new Thickness(1, 1, 0, 1);
        SendOptionsButton.SetValue(Border.CornerRadiusProperty, new CornerRadius(0, 4, 4, 0));
        SendOptionsButton.BorderThickness = new Thickness(0, 1, 1, 1);
        AddHandler(ImageViewer.RequestEvent, new RoutedEventHandler(OnImageViewRequest));
        DataContextChanged += OnDictationContextChanged;
        DataContextChanged += OnDraftContextChanged;
        InitializeSearch();
    }

    private void OnDraftContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ChatViewModel old)
            old.DraftReplaced -= OnDraftReplaced;
        if (e.NewValue is ChatViewModel chat)
            chat.DraftReplaced += OnDraftReplaced;
    }

    /// <summary>Texte remis dans la saisie par le programme : curseur à la fin.</summary>
    private void OnDraftReplaced(object? sender, EventArgs e) => InputBox.CaretIndex = InputBox.Text.Length;

    /// <summary>Image du fil demandée en grand : la visionneuse passera aux autres images de la conversation.</summary>
    private void OnImageViewRequest(object sender, RoutedEventArgs e)
    {
        if (DataContext is ChatViewModel chat)
            ((ImageViewRequestEventArgs)e).Gallery = ChatImages.Paths(chat.Items);
    }

    /// <summary>Clic sur la vignette d'une image jointe : affichée en grand.</summary>
    private void OnAttachmentPreviewClick(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ChatAttachment { HasPreview: true } attachment)
        {
            e.Handled = true;
            ImageViewer.Request((UIElement)sender, attachment.Path);
        }
    }

    /// <summary>Sélection du texte à travers les bulles du fil.</summary>
    internal ThreadSelection Selection => _selection;

    /// <summary>Barre de défilement du fil, créée avec son gabarit.</summary>
    internal ScrollViewer? Scroller => _follower.Scroller;

    /// <summary>Distance entre le bas de la partie visible du fil et sa fin, en pixels.</summary>
    internal double DistanceFromBottom => _follower.DistanceFromBottom;

    /// <summary>Position de lecture d'un autre fil au même début reprise : même distance de la fin.</summary>
    internal void KeepDistanceFromBottom(double distance) => _follower.KeepDistanceFromBottom(distance);

    /// <summary>Place le curseur dans la saisie.</summary>
    public void FocusInput() => InputBox.Focus();

    /// <summary>Entrée seule envoie ; Maj+Entrée (ou toute autre combinaison) reste un passage à la ligne.</summary>
    internal static bool Sends(Key key, ModifierKeys modifiers) => key == Key.Enter && modifiers == ModifierKeys.None;

    /// <summary>Alt+Entrée, que WPF signale comme touche système et que la saisie ignore : passage à la ligne comme Maj+Entrée.</summary>
    internal static bool BreaksLine(Key key, Key systemKey, ModifierKeys modifiers) =>
        key == Key.System && systemKey == Key.Enter && modifiers == ModifierKeys.Alt;

    /// <summary>Passage à la ligne à la place de la sélection, curseur après lui.</summary>
    internal static void InsertNewLine(TextBox box)
    {
        var start = box.SelectionStart;
        box.SelectedText = Environment.NewLine;
        box.CaretIndex = start + Environment.NewLine.Length;
    }

    /// <summary>Entrée envoie ; Tab ou flèche droite dans une saisie vide prend la suggestion, curseur à la fin.</summary>
    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not ChatViewModel chat || chat.Dictation.IsActive)
            return;
        if (ChatInputKeys.From(e.Key, Keyboard.Modifiers) is { } key
            && chat.Input.HandleKey(key, InputBox.Text, InputBox.CaretIndex) is { Handled: true } result)
        {
            e.Handled = true;
            if (result.Caret is { } caret)
                InputBox.CaretIndex = caret;
        }
        else if (Sends(e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
            chat.SendCommand.Execute(null);
        }
        else if (BreaksLine(e.Key, e.SystemKey, Keyboard.Modifiers))
        {
            e.Handled = true;
            InsertNewLine(InputBox);
        }
        else if ((e.Key == Key.Tab || e.Key == Key.Right) && Keyboard.Modifiers == ModifierKeys.None && chat.AcceptSuggestion())
        {
            e.Handled = true;
            InputBox.CaretIndex = InputBox.Text.Length;
        }
        else if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = chat.PressEscape();
        }
    }

    /// <summary>Clic sur un fichier envoyé par Claude (autre qu'une image) : il s'ouvre dans son logiciel.</summary>
    private void OnSentFileClick(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not ChatAttachment file || !File.Exists(file.Path))
            return;
        if (Core.Preview.PreviewKinds.IsRich(file.Path))
            Panels.FilesPanel.Request(this, file.Path);
        else
            ShellLauncher.Open(file.Path);
    }

    /// <summary>"Revenir ici" d'une bulle : menu du retour en arrière (conversation, code, les deux) sous le bouton.</summary>
    private void OnRewindClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button)
            return;
        menu.DataContext = button.DataContext;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>Saisie ou curseur déplacé : la liste "/", "@" ou de l'historique suit le mot sous le curseur.</summary>
    private void OnInputChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is ChatViewModel chat)
            chat.Input.UpdateAsync(InputBox.Text, InputBox.CaretIndex).Forget();
    }

    /// <summary>Clic sur une proposition de la liste : elle est prise, le curseur revient dans la saisie.</summary>
    private void OnCompletionClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not ChatViewModel chat || (e.OriginalSource as FrameworkElement)?.DataContext is not CompletionItem item)
            return;
        e.Handled = true;
        var caret = chat.Input.Accept(item, InputBox.Text);
        InputBox.Focus();
        InputBox.CaretIndex = caret;
    }

    /// <summary>Proposition choisie au clavier : gardée visible dans la liste.</summary>
    private void OnCompletionSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Completions.SelectedItem is { } item)
            Completions.ScrollIntoView(item);
    }

    /// <summary>
    /// Collage possible aussi sans texte dans le presse-papiers (capture d'écran, fichiers copiés) : la saisie seule
    /// refuserait Ctrl+V, et le collage n'arriverait jamais à <see cref="OnInputPaste"/>.
    /// </summary>
    private void OnInputCanPaste(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste || !WithClipboard(AttachmentInput.Accepts))
            return;
        e.CanExecute = true;
        e.Handled = true;
    }

    /// <summary>Collage (Ctrl+V, Maj+Inser, menu) : fichiers copiés ou image sans texte joints, texte collé.</summary>
    private void OnInputPaste(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command == ApplicationCommands.Paste)
            e.Handled = WithClipboard(AttachmentInput.Attach);
    }

    /// <summary>
    /// <paramref name="action"/> sur le chat et le contenu du presse-papiers ; faux sans chat, ou si le presse-papiers
    /// est occupé par un autre programme (collage habituel de la saisie).
    /// </summary>
    private bool WithClipboard(Func<ChatViewModel, IDataObject, bool> action)
    {
        if (DataContext is not ChatViewModel chat)
            return false;
        try
        {
            return Clipboard.GetDataObject() is { } data && action(chat, data);
        }
        catch (ExternalException)
        {
            return false;
        }
    }

    private void OnInputDragOver(object sender, DragEventArgs e)
    {
        if (DataContext is not ChatViewModel chat || !AttachmentInput.Accepts(chat, e.Data))
            return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnInputDrop(object sender, DragEventArgs e)
    {
        if (DataContext is ChatViewModel chat && AttachmentInput.Attach(chat, e.Data))
        {
            e.Handled = true;
            FocusInput();
        }
    }

    /// <summary>Choix de fichiers à joindre au message.</summary>
    private void OnAttachClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ChatViewModel chat)
            return;
        var dialog = new OpenFileDialog { Multiselect = true, Title = Localizer.Instance["Attach files"] };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            chat.AddFiles(dialog.FileNames);
        FocusInput();
    }
}
