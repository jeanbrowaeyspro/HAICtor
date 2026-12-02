using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.ViewModels;

/// <summary>
/// Volet des sous-agents de la session affichée : sous-agents (état, temps écoulé) rangés en groupes "En cours" et
/// "Terminés", statistiques de la session,
/// et détail d'un sous-agent ouvert (échanges lus dans son propre fichier). <see cref="Tick"/> fait avancer le temps
/// écoulé des sous-agents en cours et relit le détail ouvert.
/// </summary>
public sealed class SubagentsPanelViewModel : ObservableObject
{
    private readonly Func<DateTimeOffset> _clock;
    private string? _transcriptPath;
    private SubagentItemViewModel? _selected;
    private SubagentDetailViewModel? _detail;

    /// <param name="clock">Heure courante ; par défaut l'heure du système.</param>
    public SubagentsPanelViewModel(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        CloseDetailCommand = new RelayCommand(() => Selected = null);
        Running = new SubagentGroupViewModel("Running", item => item.IsRunning, isExpanded: true, Open);
        Finished = new SubagentGroupViewModel("Finished", item => !item.IsRunning, isExpanded: false, Open);
        Groups = [Running, Finished];
    }

    /// <summary>Tous les sous-agents de la session, dans l'ordre de lancement.</summary>
    public ObservableCollection<SubagentItemViewModel> Subagents { get; } = [];

    /// <summary>Sous-agents en cours, déplié par défaut.</summary>
    public SubagentGroupViewModel Running { get; }

    /// <summary>Sous-agents terminés, en échec ou arrêtés, replié par défaut.</summary>
    public SubagentGroupViewModel Finished { get; }

    /// <summary>Groupes affichés : "En cours" en haut, "Terminés" en bas.</summary>
    public IReadOnlyList<SubagentGroupViewModel> Groups { get; }

    /// <summary>Statistiques de la session affichée, en bas du volet ; null : panneau masqué.</summary>
    public SessionStatsViewModel? Stats { get; init; }

    public bool HasSubagents => Subagents.Count > 0;

    /// <summary>Retour à la liste depuis le détail.</summary>
    public ICommand CloseDetailCommand { get; }

    /// <summary>Sous-agent choisi dans la liste : son détail s'ouvre, null le referme.</summary>
    public SubagentItemViewModel? Selected
    {
        get => _selected;
        set
        {
            if (!SetField(ref _selected, value))
                return;
            foreach (var group in Groups)
                group.ShowSelection(value);
            Detail = value is null || _transcriptPath is null ? null : new SubagentDetailViewModel(value, SubagentFiles.Folder(_transcriptPath));
        }
    }

    /// <summary>Détail du sous-agent ouvert, null quand la liste est affichée.</summary>
    public SubagentDetailViewModel? Detail
    {
        get => _detail;
        private set
        {
            if (SetField(ref _detail, value))
                OnPropertyChanged(nameof(IsDetailOpen));
        }
    }

    public bool IsDetailOpen => _detail is not null;

    /// <summary>
    /// État lu dans le fichier .jsonl de la session affichée ; null quand aucune session active n'est affichée.
    /// Les sous-agents déjà listés gardent leur ligne (et le détail ouvert reste ouvert).
    /// </summary>
    public void Show(TranscriptSnapshot? snapshot, string? transcriptPath)
    {
        if (transcriptPath != _transcriptPath)
        {
            _transcriptPath = transcriptPath;
            Selected = null;
            Subagents.Clear();
        }
        var now = _clock();
        var subagents = snapshot?.Subagents ?? [];
        for (var index = 0; index < subagents.Count; index++)
        {
            var info = subagents[index];
            var existing = Subagents.FirstOrDefault(item => item.Info.ToolUseId == info.ToolUseId);
            if (existing is null)
                Subagents.Insert(Math.Min(index, Subagents.Count), new SubagentItemViewModel(info, now));
            else
                existing.Update(info, now);
        }
        foreach (var removed in Subagents.Where(item => subagents.All(info => info.ToolUseId != item.Info.ToolUseId)).ToList())
            Subagents.Remove(removed);
        if (_selected is not null && !Subagents.Contains(_selected))
            Selected = null;
        foreach (var group in Groups)
        {
            group.Sync(Subagents);
            group.ShowSelection(_selected);
        }

        OnPropertyChanged(nameof(HasSubagents));
        _detail?.Refresh();
    }

    /// <summary>Chaque seconde : temps écoulé des sous-agents en cours, lignes ajoutées au fichier du détail ouvert.</summary>
    public void Tick()
    {
        var now = _clock();
        foreach (var item in Subagents)
            item.Tick(now);
        if (_detail?.Item.IsRunning == true)
            _detail.Refresh();
    }

    private void Open(SubagentItemViewModel item) => Selected = item;
}

/// <summary>
/// Groupe de sous-agents du volet ("En cours" ou "Terminés") : ceux de la session qui répondent à son critère, dans
/// l'ordre de lancement, avec leur nombre et un en-tête qui replie ou déplie le groupe (état gardé tant que l'application
/// est ouverte).
/// </summary>
public sealed class SubagentGroupViewModel : ObservableObject
{
    private readonly Func<SubagentItemViewModel, bool> _accepts;
    private readonly Action<SubagentItemViewModel> _open;
    private bool _isExpanded;
    private SubagentItemViewModel? _selected;

    /// <param name="title">Titre (clé de traduction).</param>
    /// <param name="accepts">Critère d'appartenance au groupe.</param>
    /// <param name="open">Ouvre le détail du sous-agent choisi dans le groupe.</param>
    public SubagentGroupViewModel(string title, Func<SubagentItemViewModel, bool> accepts, bool isExpanded,
        Action<SubagentItemViewModel> open)
    {
        Title = title;
        _accepts = accepts;
        _isExpanded = isExpanded;
        _open = open;
        ToggleCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
        Items.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Count));
            OnPropertyChanged(nameof(HasItems));
        };
    }

    public string Title { get; }

    public ObservableCollection<SubagentItemViewModel> Items { get; } = [];

    public int Count => Items.Count;

    public bool HasItems => Items.Count > 0;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    /// <summary>Clic sur l'en-tête : replie ou déplie le groupe.</summary>
    public ICommand ToggleCommand { get; }

    /// <summary>Sous-agent choisi dans la liste du groupe : son détail s'ouvre.</summary>
    public SubagentItemViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value) && value is not null)
                _open(value);
        }
    }

    /// <summary>Reprend les sous-agents de la session qui répondent au critère, dans leur ordre, en déplaçant les lignes existantes.</summary>
    internal void Sync(IEnumerable<SubagentItemViewModel> subagents)
    {
        Items.SyncTo(subagents.Where(_accepts).ToList());
    }

    /// <summary>Reflète le sous-agent ouvert dans la liste du groupe, sans rouvrir son détail.</summary>
    internal void ShowSelection(SubagentItemViewModel? item) =>
        SetField(ref _selected, item is not null && Items.Contains(item) ? item : null, nameof(Selected));
}

/// <summary>Ligne d'un sous-agent : description, état, temps écoulé.</summary>
public sealed class SubagentItemViewModel : ObservableObject
{
    private SubagentInfo _info;
    private TimeSpan _elapsed;

    public SubagentItemViewModel(SubagentInfo info, DateTimeOffset now)
    {
        _info = info;
        _elapsed = WholeSeconds(info.Elapsed(now));
    }

    public SubagentInfo Info => _info;

    public string Description => _info.Description;

    public SubagentState State => _info.State;

    public bool IsRunning => _info.State == SubagentState.Running;

    /// <summary>Temps écoulé : m:ss, ou h:mm:ss au-delà d'une heure.</summary>
    public string ElapsedText => FormatElapsed(_elapsed);

    public void Update(SubagentInfo info, DateTimeOffset now)
    {
        var stateChanged = info.State != _info.State;
        _info = info;
        if (stateChanged)
        {
            OnPropertyChanged(nameof(State));
            OnPropertyChanged(nameof(IsRunning));
        }
        OnPropertyChanged(nameof(Info));
        SetElapsed(info.Elapsed(now));
    }

    public void Tick(DateTimeOffset now)
    {
        if (IsRunning)
            SetElapsed(_info.Elapsed(now));
    }

    public static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        return elapsed.TotalHours >= 1
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", (int)elapsed.TotalHours, elapsed.Minutes, elapsed.Seconds)
            : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", elapsed.Minutes, elapsed.Seconds);
    }

    private void SetElapsed(TimeSpan elapsed)
    {
        var whole = WholeSeconds(elapsed);
        if (whole == _elapsed)
            return;
        _elapsed = whole;
        OnPropertyChanged(nameof(ElapsedText));
    }

    /// <summary>Seules les secondes entières s'affichent : pas de notification pour un changement invisible.</summary>
    private static TimeSpan WholeSeconds(TimeSpan elapsed) => TimeSpan.FromSeconds(Math.Floor(elapsed.TotalSeconds));
}

/// <summary>
/// Détail d'un sous-agent, en lecture seule : ses échanges et outils lus dans son propre fichier .jsonl,
/// et son résultat. Relu par <see cref="Refresh"/> (lignes ajoutées seulement) tant qu'il tourne.
/// </summary>
public sealed class SubagentDetailViewModel : ObservableObject
{
    private readonly string _folder;
    private readonly SubagentTranscript _transcript = new();
    private TranscriptTailReader? _reader;
    private SubagentMeta? _meta;

    public SubagentDetailViewModel(SubagentItemViewModel item, string folder)
    {
        Item = item;
        _folder = folder;
        Refresh();
    }

    public SubagentItemViewModel Item { get; }

    public ObservableCollection<TranscriptEntry> Entries { get; } = [];

    /// <summary>Type d'agent et modèle (fichier .meta.json), vide s'ils ne sont pas connus.</summary>
    public string AgentType => string.Join(" - ", new[] { _meta?.AgentType, _meta?.Model }.Where(text => !string.IsNullOrEmpty(text)));

    /// <summary>Compte rendu du sous-agent, une fois terminé.</summary>
    public string? Result => Item.IsRunning ? null : _transcript.Result;

    public bool HasResult => Result is not null;

    /// <summary>Le fichier du sous-agent n'a pas été trouvé.</summary>
    public bool IsFileMissing => _reader is null;

    /// <summary>Lit les lignes ajoutées au fichier du sous-agent (cherché tant qu'il n'est pas trouvé).</summary>
    public void Refresh()
    {
        if (_reader is null)
        {
            if (SubagentFiles.Find(_folder, Item.Info) is not { } path)
                return;
            _reader = new TranscriptTailReader(path);
            _meta = SubagentFiles.ReadMeta(path);
            OnPropertyChanged(nameof(IsFileMissing));
            OnPropertyChanged(nameof(AgentType));
        }
        var lines = _reader.ReadNewLines();
        if (_reader.Restarted)
        {
            _transcript.Reset();
            Entries.Clear();
        }
        foreach (var line in lines)
        {
            var added = _transcript.Apply(line);
            for (var index = _transcript.Entries.Count - added; index < _transcript.Entries.Count; index++)
                Entries.Add(_transcript.Entries[index]);
        }
        OnPropertyChanged(nameof(Result));
        OnPropertyChanged(nameof(HasResult));
    }
}
