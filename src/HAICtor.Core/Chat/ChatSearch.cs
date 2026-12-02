using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using HAICtor.Core.Localization;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>
/// Occurrence trouvée dans le fil : élément du fil qui la contient, objet affiché qui porte le texte (l'élément, une
/// étape, une ligne de réponse), rang de l'occurrence dans ce texte et position.
/// </summary>
public sealed record ChatSearchMatch(ChatItem Root, object Source, int Rank, int Start, int Length);

/// <summary>
/// Recherche dans le fil d'une session (Ctrl+F) : occurrences du texte cherché dans tout le texte affiché, compteur,
/// passage à la suivante ou à la précédente. Suit le fil tant qu'elle est ouverte.
/// </summary>
public sealed class ChatSearch : ObservableObject
{
    private readonly ObservableCollection<ChatItem> _items;
    private readonly HashSet<ChatStepsItem> _watchedSteps = [];
    private List<ChatSearchMatch> _matches = [];
    private int _currentIndex = -1;

    public ChatSearch(ObservableCollection<ChatItem> items)
    {
        _items = items;
        NextCommand = new RelayCommand(() => Move(1));
        PreviousCommand = new RelayCommand(() => Move(-1));
        CloseCommand = new RelayCommand(Close);
    }

    public ICommand NextCommand { get; }

    public ICommand PreviousCommand { get; }

    public ICommand CloseCommand { get; }

    /// <summary>Occurrence devenue la courante par l'utilisateur (frappe, option, flèches) : la vue s'y rend.</summary>
    public event EventHandler<ChatSearchMatch>? Navigated;

    private bool _isOpen;

    /// <summary>Barre de recherche affichée.</summary>
    public bool IsOpen
    {
        get => _isOpen;
        private set => SetField(ref _isOpen, value);
    }

    private string _query = "";

    public string Query
    {
        get => _query;
        set
        {
            if (SetField(ref _query, value ?? ""))
                Search();
        }
    }

    private bool _matchCase;

    public bool MatchCase
    {
        get => _matchCase;
        set
        {
            if (SetField(ref _matchCase, value))
                Search();
        }
    }

    private bool _wholeWord;

    public bool WholeWord
    {
        get => _wholeWord;
        set
        {
            if (SetField(ref _wholeWord, value))
                Search();
        }
    }

    private bool _ignoreAccents;

    public bool IgnoreAccents
    {
        get => _ignoreAccents;
        set
        {
            if (SetField(ref _ignoreAccents, value))
                Search();
        }
    }

    public TextSearchOptions Options => new(MatchCase, WholeWord, IgnoreAccents);

    /// <summary>
    /// Élément d'où part une nouvelle recherche (première occurrence à partir de lui) : le premier visible du fil,
    /// tenu à jour par la vue quand l'utilisateur fait défiler, ou celui de la dernière occurrence atteinte.
    /// </summary>
    public ChatItem? StartItem { get; set; }

    /// <summary>Occurrences dans l'ordre du fil, vide barre fermée.</summary>
    public IReadOnlyList<ChatSearchMatch> Matches => _matches;

    public ChatSearchMatch? Current => _currentIndex >= 0 ? _matches[_currentIndex] : null;

    /// <summary>"3 / 12", "Aucun résultat", ou vide sans texte cherché.</summary>
    public string Counter => _query.Length == 0 ? ""
        : _matches.Count == 0 ? Localizer.Instance["No results"]
        : Localizer.Instance.Format("{0} / {1}", _currentIndex + 1, _matches.Count);

    /// <summary>Texte cherché sans aucune occurrence.</summary>
    public bool HasNoResults => _query.Length > 0 && _matches.Count == 0;

    /// <summary>Ouvre la barre (ou la garde ouverte) et cherche à nouveau le texte déjà saisi.</summary>
    public void Open()
    {
        if (!IsOpen)
        {
            IsOpen = true;
            _items.CollectionChanged += OnThreadChanged;
            ChatDisplay.Instance.PropertyChanged += OnDisplayChanged;
        }
        Search();
    }

    /// <summary>Ferme la barre et efface les occurrences ; le texte cherché reste pour la prochaine fois.</summary>
    public void Close()
    {
        if (!IsOpen)
            return;
        IsOpen = false;
        _items.CollectionChanged -= OnThreadChanged;
        ChatDisplay.Instance.PropertyChanged -= OnDisplayChanged;
        foreach (var steps in _watchedSteps)
            steps.Entries.CollectionChanged -= OnThreadChanged;
        _watchedSteps.Clear();
        SetMatches([], -1);
    }

    /// <summary>Recherche nouvelle : occurrence courante à partir du premier élément visible, la vue s'y rend.</summary>
    private void Search()
    {
        if (!IsOpen)
            return;
        var matches = Find();
        var start = StartItem is null ? -1 : _items.IndexOf(StartItem);
        var index = matches.FindIndex(match => _items.IndexOf(match.Root) >= start);
        SetMatches(matches, matches.Count == 0 ? -1 : Math.Max(index, 0));
        GoToCurrent();
    }

    /// <summary>Fil ou affichage changé : occurrences recalculées, la courante gardée si elle existe encore, sans s'y rendre.</summary>
    private void Refresh()
    {
        var current = Current;
        var matches = Find();
        var index = current is null ? -1
            : matches.FindIndex(match => match.Source == current.Source && match.Rank == current.Rank);
        if (index < 0 && matches.Count > 0)
            index = Math.Clamp(_currentIndex, 0, matches.Count - 1);
        SetMatches(matches, index);
    }

    private List<ChatSearchMatch> Find()
    {
        var found = new List<ChatSearchMatch>();
        var showThinking = ChatDisplay.Instance.ShowThinking;
        foreach (var item in _items)
        {
            if (item is ChatStepsItem steps && _watchedSteps.Add(steps))
                steps.Entries.CollectionChanged += OnThreadChanged;
            if (_query.Length == 0)
                continue;
            foreach (var (source, text) in ChatSearchText.Of(item, showThinking))
            {
                var rank = 0;
                foreach (var start in TextFinder.Find(text, _query, Options))
                    found.Add(new ChatSearchMatch(item, source, rank++, start, _query.Length));
            }
        }
        return found;
    }

    private void SetMatches(List<ChatSearchMatch> matches, int currentIndex)
    {
        _matches = matches;
        _currentIndex = currentIndex;
        OnPropertyChanged(nameof(Matches));
        OnCurrentChanged();
        OnPropertyChanged(nameof(HasNoResults));
    }

    private void Move(int step)
    {
        if (_matches.Count == 0)
            return;
        _currentIndex = (_currentIndex + step + _matches.Count) % _matches.Count;
        OnCurrentChanged();
        GoToCurrent();
    }

    private void OnCurrentChanged()
    {
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(Counter));
    }

    /// <summary>Bloc replié qui contient l'occurrence courante déplié, puis la vue avertie.</summary>
    private void GoToCurrent()
    {
        if (Current is not { } match)
            return;
        StartItem = match.Root;
        Expand(match.Root);
        if (match.Source != match.Root && match.Source is ChatItem inner)
            Expand(inner);
        Navigated?.Invoke(this, match);
    }

    private static void Expand(ChatItem item)
    {
        switch (item)
        {
            case ChatPromptItem { IsLong: true } prompt:
                prompt.IsExpanded = true;
                break;
            case ChatFoldItem fold:
                fold.IsExpanded = true;
                break;
            case ChatStepsItem steps:
                steps.IsExpanded = true;
                break;
        }
    }

    private void OnThreadChanged(object? sender, NotifyCollectionChangedEventArgs e) => Refresh();

    private void OnDisplayChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatDisplay.ShowThinking))
            Refresh();
    }
}
