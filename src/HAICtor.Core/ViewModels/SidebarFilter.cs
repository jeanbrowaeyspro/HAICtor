using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;

namespace HAICtor.Core.ViewModels;

/// <summary>Entrée d'une liste de filtre : libellé affiché et valeur filtrée (null : pas de filtre).</summary>
public sealed record FilterChoice(string Label, object? Key);

/// <summary>Liste de choix d'un filtre, avec "Tous" en tête ; garde le choix quand la liste est reconstruite.</summary>
public sealed class FilterList : ObservableObject
{
    private FilterChoice _selected = new("", null);
    private bool _replacing;

    public ObservableCollection<FilterChoice> Choices { get; } = [];

    /// <summary>Choix courant. Null est ignoré (envoyé par la liste déroulante pendant la reconstruction).</summary>
    public FilterChoice Selected
    {
        get => _selected;
        set
        {
            if (value is null || _replacing)
                return;
            if (SetField(ref _selected, value))
                Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Valeur filtrée, null si "Tous" est choisi.</summary>
    public object? Key => _selected.Key;

    public event EventHandler? Changed;

    /// <summary>Remplace les choix ; le choix courant est gardé s'il existe encore, sinon "Tous".</summary>
    public void Replace(string allLabel, IEnumerable<FilterChoice> choices)
    {
        var key = Key;
        _replacing = true;
        Choices.Clear();
        Choices.Add(new FilterChoice(allLabel, null));
        foreach (var choice in choices)
            Choices.Add(choice);
        _replacing = false;
        var kept = Choices.FirstOrDefault(c => Equals(c.Key, key)) ?? Choices[0];
        _selected = kept;
        OnPropertyChanged(nameof(Selected));
        if (!Equals(kept.Key, key))
            Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Reset() => Selected = Choices.Count > 0 ? Choices[0] : _selected;
}

/// <summary>
/// Recherche et filtres de la barre latérale : texte libre sur les noms de toute l'arborescence et sur le contenu des
/// conversations (<see cref="SetContentHits"/>, extrait affiché sous la session), état des sessions, groupe, projet et
/// nom d'environnement. Un élément est affiché s'il correspond, s'il est rangé dans un élément trouvé
/// par le texte, ou s'il mène à un élément qui correspond ; les noeuds qui mènent à un élément trouvé sont dépliés.
/// </summary>
public sealed class SidebarFilter : ObservableObject
{
    private const CompareOptions TextComparison = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    private readonly Localizer _text = Localizer.Instance;
    private string _searchText = "";
    private bool _isPanelOpen;
    private string _contentText = "";
    private IReadOnlyDictionary<Guid, TextHitView> _contentHits = new Dictionary<Guid, TextHitView>();

    /// <summary>Texte trouvé dans la conversation d'une session : extrait et heure du message.</summary>
    public readonly record struct TextHitView(string Excerpt, DateTimeOffset At);

    public SidebarFilter()
    {
        foreach (var list in Lists)
            list.Changed += (_, _) => OnChanged();
        ClearCommand = new RelayCommand(Clear);
        TogglePanelCommand = new RelayCommand(() => IsPanelOpen = !IsPanelOpen);
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetField(ref _searchText, value ?? ""))
                OnChanged();
        }
    }

    public FilterList States { get; } = new();

    public FilterList Groups { get; } = new();

    public FilterList Projects { get; } = new();

    public FilterList Environments { get; } = new();

    /// <summary>Volet des listes de filtres affiché sous la zone de recherche.</summary>
    public bool IsPanelOpen
    {
        get => _isPanelOpen;
        set => SetField(ref _isPanelOpen, value);
    }

    public ICommand ClearCommand { get; }

    public ICommand TogglePanelCommand { get; }

    /// <summary>Vrai si un texte est cherché ou si une liste n'est pas sur "Tous".</summary>
    public bool IsActive => Text.Length > 0 || Lists.Any(l => l.Key is not null);

    /// <summary>Recherche ou filtre changé : l'arbre est à filtrer de nouveau.</summary>
    public event EventHandler? Changed;

    private string Text => _searchText.Trim();

    private FilterList[] Lists => [States, Groups, Projects, Environments];

    private void OnChanged()
    {
        OnPropertyChanged(nameof(IsActive));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Texte cherché, sans les espaces autour : celui que la recherche dans les conversations doit chercher.</summary>
    public string ContentSearchText => Text;

    /// <summary>
    /// Sessions dont la conversation contient <paramref name="text"/>, par identifiant de session de Claude Code.
    /// Ignoré si le texte cherché a changé depuis (résultat d'une recherche dépassée).
    /// </summary>
    public void SetContentHits(string text, IReadOnlyDictionary<Guid, TextHitView> hits)
    {
        if (text != Text || (text == _contentText && hits.Count == 0 && _contentHits.Count == 0))
            return;
        _contentText = text;
        _contentHits = hits;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Message trouvé le plus récent de la session (identifiant actuel ou d'avant un /clear ou un compactage).</summary>
    private TextHitView? ContentHit(Session session)
    {
        if (_contentHits.Count == 0 || _contentText != Text)
            return null;
        TextHitView? best = null;
        foreach (var id in session.EarlierClaudeSessionIds.Prepend(session.ClaudeSessionId))
            if (_contentHits.TryGetValue(id, out var hit) && (best is null || hit.At > best.Value.At))
                best = hit;
        return best;
    }

    /// <summary>Efface le texte et remet chaque liste sur "Tous".</summary>
    public void Clear()
    {
        SearchText = "";
        foreach (var list in Lists)
            list.Reset();
    }

    /// <summary>Choix des listes, d'après l'espace de travail et dans la langue courante.</summary>
    public void RefreshChoices(Workspace workspace)
    {
        States.Replace(_text["All states"],
            new[] { SessionState.WaitingForInput, SessionState.Finished, SessionState.Running, SessionState.Idle, SessionState.Ended }
                .Select(s => new FilterChoice(SessionNode.StateText(s), s)));
        Groups.Replace(_text["All folders"], ItemChoices(workspace, workspace.AllGroups()));
        Projects.Replace(_text["All projects"], ItemChoices(workspace, workspace.AllProjects()));
        Environments.Replace(_text["All environments"], workspace.AllProjects()
            .SelectMany(p => p.Environments)
            .Select(e => e.Name)
            .Distinct(TextComparer)
            .Order(TextComparer)
            .Select(name => new FilterChoice(name, name)));
    }

    private static IEnumerable<FilterChoice> ItemChoices(Workspace workspace, IEnumerable<WorkspaceItem> items) => items
        .Select(item => new FilterChoice(workspace.PathOf(item), item.Id))
        .OrderBy(choice => choice.Label, TextComparer);

    /// <summary>Affiche ou masque chaque noeud et déplie ceux qui mènent à un élément trouvé. Faux si rien n'est affiché.</summary>
    public bool Apply(IEnumerable<TreeNode> roots)
    {
        var active = IsActive;
        var anyVisible = false;
        foreach (var root in roots)
            anyVisible |= Apply(root, default, active).Visible;
        return anyVisible;
    }

    /// <summary>Critères déjà remplis par le noeud ou par un de ses ancêtres.</summary>
    private readonly record struct Reach(bool Text, bool Group, bool Project, bool Environment, bool Self);

    private (bool Visible, bool LeadsToHit) Apply(TreeNode node, Reach inherited, bool active)
    {
        var nameHit = Text.Length == 0 || Contains(node.Name, Text);
        var contentHit = !nameHit && node is SessionNode found ? ContentHit(found.Session) : null;
        node.SearchExcerpt = contentHit?.Excerpt;
        var reach = new Reach(
            inherited.Text || nameHit || contentHit is not null,
            inherited.Group || Groups.Key is null || node is GroupNode && Equals(node.Item.Id, Groups.Key),
            inherited.Project || Projects.Key is null || node is ProjectNode && Equals(node.Item.Id, Projects.Key),
            inherited.Environment || Environments.Key is not string environment
                || node is EnvironmentNode && SameText(node.Name, environment)
                || node is ProjectNode { SingleEnvironment: { } single } && SameText(single.Name, environment),
            Self: false);
        var self = reach is { Text: true, Group: true, Project: true, Environment: true }
            && (States.Key is null || node is SessionNode session && Equals(session.State, States.Key));

        var childVisible = false;
        var childLeadsToHit = false;
        foreach (var child in node.Children)
        {
            var (visible, leadsToHit) = Apply(child, reach with { Self = self }, active);
            childVisible |= visible;
            childLeadsToHit |= leadsToHit;
        }
        node.IsVisible = self || childVisible;
        node.Reveal(active && childLeadsToHit);
        // Un élément trouvé dont le parent ne l'est pas : ses ancêtres sont dépliés pour le montrer.
        return (node.IsVisible, (self && !inherited.Self) || childLeadsToHit);
    }

    private static bool Contains(string name, string text) =>
        CultureInfo.CurrentCulture.CompareInfo.IndexOf(name, text, TextComparison) >= 0;

    private static StringComparer TextComparer => StringComparer.Create(CultureInfo.CurrentCulture, TextComparison);

    private static bool SameText(string left, string right) => TextComparer.Equals(left, right);
}
