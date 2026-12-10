using System.Collections.ObjectModel;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;

namespace HAICtor.Core.ViewModels;

public enum NodeKind
{
    Group,
    Project,
    Environment,
    Session,
}

/// <summary>Place d'un élément déposé par rapport au noeud survolé : juste avant, dedans ou juste après.</summary>
public enum DropPlacement
{
    Before,
    Inside,
    After,
}

/// <summary>Noeud de la barre latérale : un groupe, un projet, un environnement ou une session.</summary>
public abstract class TreeNode : ObservableObject
{
    private readonly ISet<Guid> _expandedNodes;
    private bool _isSelected;
    private bool _isRevealed;
    private bool _isVisible = true;
    private DropPlacement? _dropMark;
    private bool _isMarked;
    private IReadOnlyList<MenuAction> _actions = [];
    private string? _searchExcerpt;

    protected TreeNode(WorkspaceItem item, TreeNode? parent, ISet<Guid> expandedNodes)
    {
        Item = item;
        Parent = parent;
        _expandedNodes = expandedNodes;
    }

    public WorkspaceItem Item { get; }

    public TreeNode? Parent { get; }

    public abstract NodeKind Kind { get; }

    public string Name => Item.Name;

    /// <summary>Rafraîchit l'affichage après un changement de nom fait sans reconstruire l'arbre.</summary>
    public void RefreshName()
    {
        OnPropertyChanged(nameof(Name));
        RefreshToolTip();
    }

    /// <summary>Info-bulle recalculée juste avant son affichage (heure de dernière activité à jour).</summary>
    public void RefreshToolTip() => OnPropertyChanged(nameof(ToolTip));

    /// <summary>Texte secondaire, affiché atténué après le nom.</summary>
    public virtual string Detail => "";

    /// <summary>Extrait de la conversation trouvé par la recherche, affiché sous le nom ; null sinon.</summary>
    public string? SearchExcerpt
    {
        get => _searchExcerpt;
        set => SetField(ref _searchExcerpt, value);
    }

    /// <summary>Info-bulle du noeud.</summary>
    public virtual string ToolTip => Name;

    public ObservableCollection<TreeNode> Children { get; } = [];

    /// <summary>Menu du noeud ; celui d'une session de la sélection multiple agit sur toute la sélection.</summary>
    public IReadOnlyList<MenuAction> Actions
    {
        get => _actions;
        internal set => SetField(ref _actions, value);
    }

    /// <summary>Actions du menu reprises en boutons sur la fiche de l'élément (sans Renommer ni Supprimer).</summary>
    public IReadOnlyList<MenuAction> MainActions { get; internal set; } = [];

    /// <summary>Bouton "nouvelle session" affiché à droite d'un groupe ou d'un projet ; null ailleurs.</summary>
    public MenuAction? NewSessionAction { get; internal set; }

    /// <summary>Bouton "nouveau dossier" (sous-groupe) affiché à droite d'un groupe ; null ailleurs.</summary>
    public MenuAction? NewGroupAction { get; internal set; }

    /// <summary>Bouton "nouveau projet" affiché à droite d'un groupe ; null ailleurs.</summary>
    public MenuAction? NewProjectAction { get; internal set; }

    /// <summary>Renommer, repris par le crayon de la fiche ; null pour "Non classées" et les sessions.</summary>
    public MenuAction? RenameAction { get; internal set; }

    /// <summary>"Déplacer vers...", repris sur la fiche ; null quand l'élément ne peut aller nulle part.</summary>
    public MenuAction? MoveToAction { get; internal set; }

    /// <summary>"Changer le dossier...", repris sur la fiche à côté de "Ouvrir le dossier" ; null hors projet.</summary>
    public MenuAction? ChangeFolderAction { get; internal set; }

    /// <summary>
    /// État déplié, mémorisé dans les réglages. Un noeud déplié par la recherche ou les filtres
    /// (<see cref="Reveal"/>) l'est sans que les réglages changent.
    /// </summary>
    public bool IsExpanded
    {
        get => _isRevealed || _expandedNodes.Contains(Item.Id);
        set
        {
            if (value == IsExpanded)
                return;
            _isRevealed = false;
            if (value)
                _expandedNodes.Add(Item.Id);
            else
                _expandedNodes.Remove(Item.Id);
            OnPropertyChanged();
            RefreshDotState(false);
        }
    }

    /// <summary>Déplie (ou rend à son état mémorisé) un noeud qui mène à un élément trouvé par la recherche ou les filtres.</summary>
    public void Reveal(bool revealed)
    {
        var wasExpanded = IsExpanded;
        _isRevealed = revealed;
        if (IsExpanded != wasExpanded)
        {
            OnPropertyChanged(nameof(IsExpanded));
            RefreshDotState(false);
        }
    }

    /// <summary>
    /// État montré par la pastille : celui de la session, ou pour un élément replié le plus urgent de ses sessions
    /// (en attente, puis en cours, puis terminée). Null sans pastille : élément déplié ou sans session.
    /// </summary>
    public virtual SessionState? DotState => IsExpanded
        ? null
        : SessionStateRollup.MostUrgent(SelfAndDescendants().OfType<SessionNode>().Select(s => s.State));

    /// <summary>Info-bulle de la pastille d'un élément replié (celle d'une session est l'info-bulle de sa ligne).</summary>
    public virtual string? DotToolTip => SessionStateRollup.ToolTip(DotState);

    /// <summary>Signe "déplacement en attente" à côté de la pastille ; seulement pour une session.</summary>
    public virtual bool HasPendingMove => false;

    /// <summary>Rafraîchit la pastille du noeud et, si demandé, celles de ses parents (une session a changé d'état).</summary>
    public void RefreshDotState(bool includeParents = true)
    {
        OnPropertyChanged(nameof(DotState));
        OnPropertyChanged(nameof(DotToolTip));
        if (includeParents)
            Parent?.RefreshDotState();
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    /// <summary>Session choisie par Ctrl+clic ou Maj+clic pour une action groupée (sélection multiple).</summary>
    public bool IsMarked
    {
        get => _isMarked;
        internal set => SetField(ref _isMarked, value);
    }

    /// <summary>Affiché : vrai sans recherche ni filtre, sinon s'il correspond ou mène à un élément qui correspond.</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set => SetField(ref _isVisible, value);
    }

    /// <summary>Place du dépôt accepté quand le noeud est survolé pendant un glisser-déposer, null sinon.</summary>
    public DropPlacement? DropMark
    {
        get => _dropMark;
        set => SetField(ref _dropMark, value);
    }

    /// <summary>Projet auquel le noeud appartient (lui-même s'il s'agit d'un projet).</summary>
    public ProjectNode? OwningProject => this as ProjectNode ?? Parent?.OwningProject;

    /// <summary>Noeud de premier niveau qui contient ce noeud (lui-même s'il n'a pas de parent).</summary>
    public TreeNode Root => Parent?.Root ?? this;

    public IEnumerable<TreeNode> SelfAndDescendants() => Children.SelectMany(c => c.SelfAndDescendants()).Prepend(this);
}

public sealed class GroupNode(Group group, TreeNode? parent, ISet<Guid> expanded) : TreeNode(group, parent, expanded)
{
    public Group Group => group;

    public override NodeKind Kind => NodeKind.Group;
}

public sealed class ProjectNode(Project project, TreeNode? parent, ISet<Guid> expanded) : TreeNode(project, parent, expanded)
{
    public Project Project => project;

    public override NodeKind Kind => NodeKind.Project;

    /// <summary>
    /// Environnement unique du projet, null s'il en a plusieurs. Dans ce cas l'étage environnement n'est pas affiché :
    /// ses sessions et ses actions sont portées par le projet.
    /// </summary>
    public EnvironmentProfile? SingleEnvironment => project.Environments is [var single] ? single : null;

    public override string ToolTip => SingleEnvironment is { Variables.Count: > 0 } single
        ? $"{Name}\n{project.Folder}\n{EnvironmentVariablesText.Format(single.Variables)}"
        : $"{Name}\n{project.Folder}";
}

public sealed class EnvironmentNode(EnvironmentProfile environment, ProjectNode parent, ISet<Guid> expanded)
    : TreeNode(environment, parent, expanded)
{
    public EnvironmentProfile Environment => environment;

    public Project Project => ((ProjectNode)Parent!).Project;

    public override NodeKind Kind => NodeKind.Environment;

    public override string ToolTip => environment.Variables.Count == 0
        ? Name
        : $"{Name}\n{EnvironmentVariablesText.Format(environment.Variables)}";
}

/// <summary>
/// Session, rangée sous son environnement, ou directement sous son projet quand il n'a qu'un environnement. Une session
/// libre est rangée directement sous son groupe, son projet est alors le projet caché du groupe.
/// </summary>
public class SessionNode(Session session, TreeNode? parent, Project project, EnvironmentProfile environment, ISet<Guid> expanded)
    : TreeNode(session, parent, expanded)
{
    public Session Session => session;

    public Project Project => project;

    public EnvironmentProfile Environment => environment;

    public override NodeKind Kind => NodeKind.Session;

    /// <summary>Session libre d'un groupe, sans projet (<see cref="Group.FreeSessions"/>), affichée avec sa propre icône.</summary>
    public bool IsFreeSession => project.FreeSessionsGroup is not null;

    private const long BytesPerMegabyte = 1024 * 1024;

    private long? _memoryBytes;
    private double? _contextPercent;

    public SessionState State => session.ShownState();

    public override SessionState? DotState => State;

    public override string? DotToolTip => HasPendingMove ? Localizer.Instance["Move pending"] : null;

    /// <summary>Session à déplacer vers le nouveau dossier de son projet, à la prochaine pause de l'agent : signe sur la pastille.</summary>
    public override bool HasPendingMove => session.PendingMoveFrom is not null;

    /// <summary>Mémoire consommée par les processus de la session, null si elle ne tourne pas.</summary>
    public long? MemoryBytes
    {
        get => _memoryBytes;
        set
        {
            if (SetField(ref _memoryBytes, value))
                RefreshState();
        }
    }

    /// <summary>Remplissage du contexte de Claude en %, null s'il n'est pas connu ou si la session ne tourne pas.</summary>
    public double? ContextPercent
    {
        get => _contextPercent;
        set
        {
            if (SetField(ref _contextPercent, value))
                RefreshState();
        }
    }

    /// <summary>État de la session, suivi de sa mémoire et de son contexte quand ils sont connus.</summary>
    public override string Detail => string.Join(" · ", new[]
    {
        StateText(State),
        _memoryBytes is { } bytes ? MemoryText(bytes) : null,
        _contextPercent is { } percent ? ContextText(percent) : null,
    }.OfType<string>());

    /// <summary>Nom, détail, et dernière activité sauf pendant que l'agent travaille (le détail le dit déjà).</summary>
    public override string ToolTip => State != SessionState.Running && session.LastExchangeAt is { } at
        ? $"{Name}\n{Detail}\n{Localizer.Instance.Format("Last activity: {0}", ActivityTimeText.Format(at, DateTimeOffset.Now))}"
        : $"{Name}\n{Detail}";

    public static string MemoryText(long bytes) =>
        Localizer.Instance.Format("{0} MB", (bytes + BytesPerMegabyte / 2) / BytesPerMegabyte);

    public static string ContextText(double percent) =>
        Localizer.Instance.Format("Context {0}%", (int)Math.Round(percent, MidpointRounding.AwayFromZero));

    public static string StateText(SessionState state) => Localizer.Instance[state switch
    {
        SessionState.Running => "Running",
        SessionState.WaitingForInput => "Waiting for your answer",
        SessionState.Finished => "New reply",
        SessionState.Idle => "Idle",
        _ => "Ended",
    }];

    /// <summary>Rafraîchit l'affichage après un changement d'état de la session.</summary>
    public void RefreshState()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(ToolTip));
    }
}

/// <summary>
/// Session archivée, listée dans la rubrique "Archivées" en bas de la barre latérale, sans parent dans l'arbre. Son
/// détail donne son projet (et son environnement quand le projet en a plusieurs) à la place de son état.
/// </summary>
public sealed class ArchivedSessionNode(Session session, Project project, EnvironmentProfile environment, ISet<Guid> expanded)
    : SessionNode(session, null, project, environment, expanded)
{
    public override string Detail => Project.Environments.Count > 1 ? $"{Project.Name} · {Environment.Name}" : Project.Name;
}
