using HAICtor.Core.Relay;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Activity;

/// <summary>Ce qu'a écrit HAICtor.Relay pour une session : état tiré des hooks, dernière barre d'état.</summary>
/// <param name="Permissions">Demandes d'autorisation qui attendent une réponse d'HAICtor (<see cref="PermissionRequests"/>).</param>
public sealed record RelaySnapshot(HookSnapshot Hooks, StatusReading? Status, IReadOnlyList<RelayPermission> Permissions);

/// <summary>
/// Suit le dossier d'une session écrit par HAICtor.Relay (voir <see cref="RelayFiles"/>) : hooks ajoutés à events.jsonl,
/// barre d'état remplacée dans status.json, demandes d'autorisation en attente. <see cref="Changed"/> est levé sur un fil de fond, à la première lecture
/// puis à chaque changement.
/// </summary>
public sealed class RelayMonitor : PolledFileMonitor
{
    private readonly string _folder;
    private readonly TranscriptTailReader _events;
    private IReadOnlyList<RelayPermission> _permissions = [];
    private readonly HookActivity _hooks = new();
    private StatusReading? _status;
    private bool _published;

    /// <param name="pollInterval">Intervalle de relecture ; <see cref="Timeout.InfiniteTimeSpan"/> : seulement par <see cref="PolledFileMonitor.Refresh"/>.</param>
    public RelayMonitor(string folder, TimeSpan? pollInterval = null)
        : base(pollInterval)
    {
        _folder = folder;
        _events = new TranscriptTailReader(Path.Combine(folder, RelayFiles.EventsFileName));
        Permissions = new PermissionRequests(folder);
    }

    /// <summary>Demandes d'autorisation du dossier suivi, et réponses d'HAICtor.</summary>
    public PermissionRequests Permissions { get; }

    /// <summary>Nouvel état lu dans le dossier (fil de fond).</summary>
    public event EventHandler<RelaySnapshot>? Changed;

    protected override (string Folder, string Filter)? Target() => (_folder, "*");

    protected override void Read()
    {
        var lines = _events.ReadNewLines();
        if (_events.Restarted)
            _hooks.Reset();
        foreach (var line in lines)
        {
            if (RelayEvent.FromLine(line) is { } hook)
                _hooks.Apply(hook);
        }
        var statusChanged = ReadStatus();
        var permissionsChanged = ReadPermissions();
        if (_published && lines.Count == 0 && !_events.Restarted && !statusChanged && !permissionsChanged)
            return;
        _published = true;
        Changed?.Invoke(this, new RelaySnapshot(_hooks.Snapshot(), _status, _permissions));
    }

    /// <summary>Relit status.json s'il a été remplacé depuis la dernière lecture.</summary>
    private bool ReadStatus()
    {
        if (StatusFile.Read(Path.Combine(_folder, RelayFiles.StatusFileName), _status?.At) is not { } read)
            return false;
        _status = read;
        return true;
    }

    /// <summary>
    /// Relit les demandes d'autorisation ; celles déjà réglées ailleurs sont effacées, leur relais repart sans
    /// décision. Vrai si la liste a changé.
    /// </summary>
    private bool ReadPermissions()
    {
        var read = new List<RelayPermission>();
        foreach (var request in Permissions.Read())
        {
            if (_hooks.Settled(request))
                Permissions.Release(request);
            else
                read.Add(request);
        }
        if (read.Select(request => request.Id).SequenceEqual(_permissions.Select(request => request.Id)))
            return false;
        _permissions = read;
        return true;
    }
}
