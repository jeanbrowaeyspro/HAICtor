using System.Collections.ObjectModel;
using System.Windows.Input;
using HAICtor.Core.Chat;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;

namespace HAICtor.Core.ViewModels;

/// <summary>Session de l'arbre vue par le tableau de bord : place (groupe / projet), mémoire et contexte connus.</summary>
public sealed record DashboardEntry(Session Session, string Place, long? MemoryBytes, double? ContextPercent);

/// <summary>
/// Tableau de bord : les sessions vivantes en trois bandes, la plus urgente en haut. "À toi" (en attente, de la plus
/// ancienne attente à la plus récente), "En cours" et "Terminées, non lues" (dans l'ordre de l'arbre). Les cartes
/// gardent leur instance d'une mise à jour à l'autre : seules celles qui changent de bande bougent.
/// </summary>
public sealed class DashboardViewModel : ObservableObject
{
    private readonly Action<Session> _open;
    private readonly TimeProvider _clock;
    private readonly Dictionary<Guid, DashboardCard> _cards = [];
    private SessionState? _dotState;
    private bool _isBriefing;
    private string? _briefing;

    /// <param name="open">Ouvre la session (clic sur une carte, bouton "Ouvrir").</param>
    public DashboardViewModel(Action<Session> open, TimeProvider? clock = null)
    {
        _open = open;
        _clock = clock ?? TimeProvider.System;
        BriefCommand = new RelayCommand(() => _ = BriefAsync());
    }

    /// <summary>Modèle du résumé de fin de tour (Paramètres), vide pour aucun : "Fais le point" est alors masqué.</summary>
    public Func<string> BriefingModel { get; set; } = () => "";

    /// <summary>Demande au modèle donné, sans session ni outils ; réponse brute, null sur un échec ou un délai dépassé.</summary>
    public Func<string, string, Task<string?>> Ask { get; set; } = (_, _) => Task.FromResult<string?>(null);

    /// <summary>Lecture à voix haute du point de situation, si l'annonce vocale est active.</summary>
    public Action<string> Speak { get; set; } = _ => { };

    /// <summary>Bouton "Fais le point" visible : un modèle de résumé est choisi.</summary>
    public bool CanBrief => BriefingModel().Length > 0;

    /// <summary>Point de situation en cours de calcul : bouton grisé, pastille verte pulsée.</summary>
    public bool IsBriefing
    {
        get => _isBriefing;
        private set
        {
            if (!SetField(ref _isBriefing, value))
                return;
            OnPropertyChanged(nameof(BriefingDot));
            OnPropertyChanged(nameof(CanPressBrief));
        }
    }

    /// <summary>Bouton "Fais le point" actif : aucun calcul en cours.</summary>
    public bool CanPressBrief => !IsBriefing;

    /// <summary>Pastille du bouton pendant le calcul (état "en cours"), null sinon.</summary>
    public SessionState? BriefingDot => IsBriefing ? SessionState.Running : null;

    /// <summary>Dernier point de situation, affiché sous le bouton jusqu'au prochain appui.</summary>
    public string? Briefing
    {
        get => _briefing;
        private set => SetField(ref _briefing, value);
    }

    /// <summary>"Fais le point" (bouton, Ctrl+Maj+0).</summary>
    public ICommand BriefCommand { get; }

    /// <summary>
    /// Point de situation : "Aucune session en cours" sans appel si le tableau est vide, sinon l'état des cartes envoyé au
    /// modèle du résumé. Échec ou délai dépassé : rien de dit ni d'affiché.
    /// </summary>
    public async Task BriefAsync()
    {
        if (IsBriefing || BriefingModel() is not { Length: > 0 } model)
            return;
        Briefing = null;
        if (IsEmpty)
        {
            Briefing = Localizer.Instance["No session in progress"];
            Speak(Briefing);
            return;
        }
        IsBriefing = true;
        try
        {
            var prompt = DashboardBriefing.Prompt([.. Waiting, .. Running, .. Finished], _clock.GetUtcNow());
            if (DashboardBriefing.Clean(await Ask(model, prompt)) is { } text)
            {
                Briefing = text;
                Speak(text);
            }
        }
        catch (Exception exception)
        {
            Diagnostics.Log.Error("Point de situation en échec", exception);
        }
        finally
        {
            IsBriefing = false;
        }
    }

    /// <summary>Chat d'une session en cours, null si elle ne tourne pas ; donné par la zone centrale.</summary>
    public Func<Guid, ChatViewModel?> ChatOf { get; set; } = _ => null;

    /// <summary>Délai de relance d'une attente (Paramètres), zéro pour jamais : au-delà, le temps d'attente passe en rouge.</summary>
    public Func<TimeSpan> WaitReminder { get; set; } = () => TimeSpan.Zero;

    public ObservableCollection<DashboardCard> Waiting { get; } = [];

    public ObservableCollection<DashboardCard> Running { get; } = [];

    public ObservableCollection<DashboardCard> Finished { get; } = [];

    public bool HasWaiting => Waiting.Count > 0;

    public bool HasRunning => Running.Count > 0;

    public bool HasFinished => Finished.Count > 0;

    public bool IsEmpty => !HasWaiting && !HasRunning && !HasFinished;

    public string WaitingHeader => Localizer.Instance.Format("Your turn ({0})", Waiting.Count);

    public string RunningHeader => Localizer.Instance.Format("Working ({0})", Running.Count);

    public string FinishedHeader => Localizer.Instance.Format("Finished, unread ({0})", Finished.Count);

    /// <summary>Pastille de la ligne "Tableau de bord" : état le plus urgent de toutes les sessions, null sans session.</summary>
    public SessionState? DotState
    {
        get => _dotState;
        private set
        {
            if (SetField(ref _dotState, value))
                OnPropertyChanged(nameof(DotToolTip));
        }
    }

    public string? DotToolTip => SessionStateRollup.ToolTip(DotState);

    /// <summary>Range les sessions de l'arbre (dans son ordre) dans les bandes ; les autres cartes disparaissent.</summary>
    public void Update(IReadOnlyList<DashboardEntry> entries)
    {
        var now = _clock.GetUtcNow();
        DotState = SessionStateRollup.MostUrgent(entries.Select(e => e.Session.State));
        var shown = new List<DashboardCard>();
        foreach (var entry in entries)
        {
            if (entry.Session.State is not (SessionState.WaitingForInput or SessionState.Running or SessionState.Finished))
                continue;
            if (!_cards.TryGetValue(entry.Session.Id, out var card))
                _cards[entry.Session.Id] = card = new DashboardCard(entry.Session, _open);
            card.Update(entry, ChatOf(entry.Session.Id), now, WaitReminder());
            shown.Add(card);
        }
        foreach (var id in _cards.Keys.Except(shown.Select(c => c.Session.Id)).ToList())
            _cards.Remove(id);
        Waiting.SyncTo([.. shown.Where(c => c.State == SessionState.WaitingForInput).OrderBy(c => c.Since)]);
        Running.SyncTo([.. shown.Where(c => c.State == SessionState.Running)]);
        Finished.SyncTo([.. shown.Where(c => c.State == SessionState.Finished)]);
        OnPropertyChanged(nameof(HasWaiting));
        OnPropertyChanged(nameof(HasRunning));
        OnPropertyChanged(nameof(HasFinished));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanBrief));
        OnPropertyChanged(nameof(WaitingHeader));
        OnPropertyChanged(nameof(RunningHeader));
        OnPropertyChanged(nameof(FinishedHeader));
    }

    /// <summary>La session a une carte dans l'une des bandes.</summary>
    public bool Shows(Guid sessionId) => _cards.ContainsKey(sessionId);

    /// <summary>Mémoire et contexte d'une session relus, sans reconstruire les autres cartes.</summary>
    public void UpdateResources(Guid sessionId, long? memoryBytes, double? contextPercent)
    {
        if (_cards.TryGetValue(sessionId, out var card))
            card.UpdateResources(memoryBytes, contextPercent);
    }

    /// <summary>Temps d'attente et durées relus (minuterie de la vue).</summary>
    public void Tick()
    {
        var now = _clock.GetUtcNow();
        var reminder = WaitReminder();
        foreach (var card in _cards.Values)
            card.RefreshElapsed(now, reminder);
    }
}

/// <summary>Carte d'une session du tableau de bord.</summary>
public sealed class DashboardCard : ObservableObject
{
    private string _place = "";
    private SessionState _state;
    private DateTimeOffset _since;
    private string _elapsed = "";
    private bool _isOverdue;
    private string? _resources;
    private ChatViewModel? _chat;

    internal DashboardCard(Session session, Action<Session> open)
    {
        Session = session;
        OpenCommand = new RelayCommand(() => open(session));
    }

    public Session Session { get; }

    public string Name => Session.Name;

    /// <summary>Groupe et projet de la session ("Client A / Projet A").</summary>
    public string Place
    {
        get => _place;
        private set => SetField(ref _place, value);
    }

    public SessionState State
    {
        get => _state;
        private set => SetField(ref _state, value);
    }

    /// <summary>Début de l'état actuel : attente, tour en cours, fin du tour.</summary>
    public DateTimeOffset Since
    {
        get => _since;
        private set => SetField(ref _since, value);
    }

    /// <summary>"attend 12 min", "travaille depuis 3 min", "finie il y a 20 min".</summary>
    public string Elapsed
    {
        get => _elapsed;
        private set => SetField(ref _elapsed, value);
    }

    /// <summary>Attente plus longue que le délai de relance : temps d'attente en gras rouge.</summary>
    public bool IsOverdue
    {
        get => _isOverdue;
        private set => SetField(ref _isOverdue, value);
    }

    /// <summary>Mémoire et contexte de la session ("850 Mo · Contexte 42 %"), null s'ils ne sont pas connus.</summary>
    public string? Resources
    {
        get => _resources;
        private set => SetField(ref _resources, value);
    }

    /// <summary>Chat de la session : ligne d'activité, autorisations, questions et menus à répondre.</summary>
    public ChatViewModel? Chat
    {
        get => _chat;
        private set => SetField(ref _chat, value);
    }

    /// <summary>"Fait : ..." du résumé de fin de tour, null sans résumé.</summary>
    public string? Done => Session.Summary is { } summary ? Localizer.Instance.Format("Done: {0}", summary.Done) : null;

    /// <summary>"Reste : ..." du résumé de fin de tour, null sans résumé.</summary>
    public string? Left => Session.Summary is { } summary ? Localizer.Instance.Format("Left: {0}", summary.Left) : null;

    /// <summary>Risque de l'autorisation attendue, classé par le modèle du résumé ; null hors attente ou sans classement.</summary>
    public PermissionRisk? Risk => State == SessionState.WaitingForInput ? Session.Summary?.Risk : null;

    /// <summary>Libellé du badge de risque : "Lecture", "Écriture", "Suppression".</summary>
    public string? RiskText => Risk switch
    {
        PermissionRisk.Read => Localizer.Instance["Reading"],
        PermissionRisk.Write => Localizer.Instance["Writing"],
        PermissionRisk.Delete => Localizer.Instance["Deletion"],
        _ => null,
    };

    public ICommand OpenCommand { get; }

    internal void Update(DashboardEntry entry, ChatViewModel? chat, DateTimeOffset now, TimeSpan reminder)
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Done));
        OnPropertyChanged(nameof(Left));
        Place = entry.Place;
        Chat = chat;
        if (entry.Session.State != State || Since == default)
        {
            State = entry.Session.State;
            Since = now;
        }
        OnPropertyChanged(nameof(Risk));
        OnPropertyChanged(nameof(RiskText));
        UpdateResources(entry.MemoryBytes, entry.ContextPercent);
        RefreshElapsed(now, reminder);
    }

    internal void UpdateResources(long? memoryBytes, double? contextPercent)
    {
        var resources = new[]
        {
            memoryBytes is { } bytes ? SessionNode.MemoryText(bytes) : null,
            contextPercent is { } percent ? SessionNode.ContextText(percent) : null,
        }.OfType<string>().ToList();
        Resources = resources.Count == 0 ? null : string.Join(" · ", resources);
    }

    internal void RefreshElapsed(DateTimeOffset now, TimeSpan reminder)
    {
        IsOverdue = State == SessionState.WaitingForInput && reminder > TimeSpan.Zero && now - Since >= reminder;
        var duration = DurationText(now - Since);
        Elapsed = Localizer.Instance.Format(State switch
        {
            SessionState.WaitingForInput => "waiting {0}",
            SessionState.Running => "working for {0}",
            _ => "finished {0} ago",
        }, duration);
    }

    /// <summary>"&lt; 1 min", "12 min", "1 h 05".</summary>
    public static string DurationText(TimeSpan span)
    {
        var text = Localizer.Instance;
        if (span < TimeSpan.FromMinutes(1))
            return text["< 1 min"];
        return span < TimeSpan.FromHours(1)
            ? text.Format("{0} min", (int)span.TotalMinutes)
            : text.Format("{0} h {1:00}", (int)span.TotalHours, span.Minutes);
    }
}
