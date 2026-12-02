using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HAICtor.Core.Chat;

namespace HAICtor.Chat;

/// <summary>
/// Recherche dans le fil (Ctrl+F) : barre en haut à droite, occurrences surlignées par <see cref="ChatSearchHighlighter"/>,
/// Entrée suivante, Maj+Entrée précédente, Échap ferme.
/// </summary>
public partial class ChatView
{
    private ChatSearch? _search;
    private bool _navigating;

    private void InitializeSearch()
    {
        Thread.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnThreadScrolled));
        DataContextChanged += (_, _) => AttachSearch();
        Loaded += (_, _) => AttachSearch();
    }

    /// <summary>Ouvre la recherche, texte déjà saisi sélectionné ; faux sans chat.</summary>
    public bool OpenSearch()
    {
        if (DataContext is not ChatViewModel chat)
            return false;
        AttachSearch();
        if (!chat.Search.IsOpen)
            chat.Search.StartItem = SearchMarks.FirstVisibleItem();
        chat.Search.Open();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        });
        return true;
    }

    private void AttachSearch()
    {
        var search = (DataContext as ChatViewModel)?.Search;
        if (search != _search)
        {
            if (_search is not null)
            {
                _search.Navigated -= OnSearchNavigated;
                _search.PropertyChanged -= OnSearchChanged;
            }
            _search = search;
            if (search is not null)
            {
                search.Navigated += OnSearchNavigated;
                search.PropertyChanged += OnSearchChanged;
            }
        }
        SearchMarks.Attach(Thread, Scroller, search);
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (_search is null)
            return;
        switch (e.Key, Keyboard.Modifiers)
        {
            case (Key.Enter, ModifierKeys.None):
                _search.NextCommand.Execute(null);
                break;
            case (Key.Enter, ModifierKeys.Shift):
                _search.PreviousCommand.Execute(null);
                break;
            case (Key.Escape, ModifierKeys.None):
                CloseSearch();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnSearchCloseClick(object sender, RoutedEventArgs e) => CloseSearch();

    private void CloseSearch()
    {
        _search?.Close();
        FocusInput();
    }

    private void OnSearchNavigated(object? sender, ChatSearchMatch match)
    {
        if (DataContext is not ChatViewModel chat)
            return;
        _navigating = true;
        try
        {
            SearchMarks.BringIntoView(match, chat.Items);
        }
        finally
        {
            _navigating = false;
        }
    }

    private void OnSearchChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChatSearch.Matches) or nameof(ChatSearch.Current) or nameof(ChatSearch.IsOpen))
            SearchMarks.Refresh();
    }

    /// <summary>Fil défilé : surlignage suivi ; défilé par l'utilisateur, la prochaine recherche part du haut visible.</summary>
    private void OnThreadScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (_search is not { IsOpen: true })
            return;
        if (e.VerticalChange != 0 && !_navigating)
            _search.StartItem = SearchMarks.FirstVisibleItem();
        SearchMarks.Refresh();
    }
}
