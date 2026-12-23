using System.Text.Json.Serialization;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Supervision;

/// <summary>Nature d'une ligne du journal du superviseur.</summary>
public enum SupervisorEntryKind
{
    /// <summary>Phrase de l'utilisateur.</summary>
    User,

    /// <summary>Réponse du superviseur.</summary>
    Supervisor,

    /// <summary>Action faite dans HAICtor (consigne transmise, session ouverte...).</summary>
    Action,

    /// <summary>Changement d'état d'une session, suivi ou signal.</summary>
    Event,
}

/// <summary>Ligne du journal du superviseur : heure, session concernée s'il y en a une, texte affiché.</summary>
/// <param name="RequestId">Demande signalée par la ligne, pour savoir plus tard si elle a été traitée.</param>
public sealed record SupervisorEntry(DateTimeOffset At, SupervisorEntryKind Kind, string Text, Guid? SessionId = null, string? RequestId = null)
{
    [JsonIgnore]
    public string Time => At.ToLocalTime().ToString("HH:mm");
}

/// <summary>
/// Suivi demandé : prévenir à la fin du tour de <paramref name="SessionId"/>, puis envoyer <paramref name="ThenText"/> à
/// <paramref name="ThenSessionId"/> si une suite est prévue.
/// </summary>
/// <param name="OnlyIfSuccessful">La suite dépend de la réussite, qu'une fin de tour ne prouve pas : elle est seulement proposée.</param>
public sealed record SupervisorWatch(string Id, Guid SessionId, string Session, DateTimeOffset At, Guid? ThenSessionId = null,
    string? ThenSession = null, string? ThenText = null, bool OnlyIfSuccessful = false);

/// <summary>Ce que le superviseur garde d'un démarrage à l'autre : journal, suivis, mode silence, dernier point.</summary>
public sealed class SupervisorMemory
{
    /// <summary>Lignes gardées au journal.</summary>
    public const int MaxEntries = 500;

    private readonly string? _path;
    private readonly Content _content;

    /// <param name="path">Fichier, null pour ne rien garder.</param>
    public SupervisorMemory(string? path)
    {
        _path = path;
        try
        {
            _content = path is null ? new Content() : JsonFile.Load(path, () => new Content());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Journal du superviseur illisible", exception);
            _content = new Content();
        }
    }

    public IReadOnlyList<SupervisorEntry> Journal => _content.Journal;

    public IReadOnlyList<SupervisorWatch> Watches => _content.Watches;

    /// <summary>Annonces suspendues ("je pars déjeuner").</summary>
    public bool IsSilent
    {
        get => _content.Silent;
        set
        {
            _content.Silent = value;
            Save();
        }
    }

    /// <summary>Heure du dernier bilan : "quoi de neuf" part de là.</summary>
    public DateTimeOffset ReportedAt
    {
        get => _content.ReportedAt;
        set
        {
            _content.ReportedAt = value;
            Save();
        }
    }

    /// <summary>Retour de l'abonnement déjà annoncé : une limite atteinte n'est dite qu'une fois.</summary>
    public DateTimeOffset? AnnouncedLimit
    {
        get => _content.AnnouncedLimit;
        set
        {
            _content.AnnouncedLimit = value;
            Save();
        }
    }

    public void Add(SupervisorEntry entry)
    {
        _content.Journal.Add(entry);
        if (_content.Journal.Count > MaxEntries)
            _content.Journal.RemoveRange(0, _content.Journal.Count - MaxEntries);
        Save();
    }

    public void Add(SupervisorWatch watch)
    {
        _content.Watches.Add(watch);
        Save();
    }

    public bool Remove(SupervisorWatch watch)
    {
        var removed = _content.Watches.Remove(watch);
        if (removed)
            Save();
        return removed;
    }

    private void Save()
    {
        if (_path is null)
            return;
        try
        {
            JsonFile.Save(_path, _content);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Journal du superviseur non enregistré", exception);
        }
    }

    private sealed class Content
    {
        public List<SupervisorEntry> Journal { get; set; } = [];

        public List<SupervisorWatch> Watches { get; set; } = [];

        public bool Silent { get; set; }

        public DateTimeOffset ReportedAt { get; set; }

        public DateTimeOffset? AnnouncedLimit { get; set; }
    }
}
