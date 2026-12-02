using HAICtor.Core.Diagnostics;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Transcripts;

/// <summary>
/// Suit le fichier .jsonl d'une session (voir <see cref="PolledFileMonitor"/>).
/// <see cref="Changed"/> est levé sur un fil de fond, à la première lecture puis à chaque nouvelle ligne.
/// </summary>
public sealed class TranscriptMonitor : PolledFileMonitor
{
    private readonly string _projectsRoot;
    private readonly string _workingDirectory;
    private readonly Guid _sessionId;
    private readonly SessionTranscript _transcript = new();
    private TranscriptTailReader? _reader;
    private bool _published;
    private bool _moved;

    /// <param name="pollInterval">Intervalle de relecture ; <see cref="Timeout.InfiniteTimeSpan"/> : seulement par <see cref="PolledFileMonitor.Refresh"/>.</param>
    public TranscriptMonitor(string projectsRoot, string workingDirectory, Guid sessionId, TimeSpan? pollInterval = null)
        : base(pollInterval)
    {
        _projectsRoot = projectsRoot;
        _workingDirectory = workingDirectory;
        _sessionId = sessionId;
    }

    /// <summary>Nouvel état lu dans le fichier (fil de fond).</summary>
    public event EventHandler<TranscriptSnapshot>? Changed;

    /// <summary>Lignes ajoutées au fichier (fil de fond), levé avant <see cref="Changed"/> ; tout le fichier à la première lecture.</summary>
    public event EventHandler<TranscriptLinesRead>? LinesRead;

    /// <summary>Fichier suivi, null tant qu'il n'a pas été cherché.</summary>
    public string? TranscriptPath => _reader?.Path;

    /// <summary>
    /// Fichier recherché tant qu'il n'existe pas, et surveillance de son dossier dès qu'il existe. Fichier déjà lu
    /// qui disparaît : cherché ailleurs, car Claude Code le déplace quand la session change de dossier de travail
    /// (EnterWorktree, ligne "relocated").
    /// </summary>
    protected override (string Folder, string Filter)? Target()
    {
        if (_reader is null || (!File.Exists(_reader.Path) && (!Watching || _reader.HasRead)))
        {
            var path = TranscriptLocator.Locate(_projectsRoot, _workingDirectory, _sessionId);
            if (_reader?.Path != path)
            {
                _moved = _reader?.HasRead == true;
                _reader = new TranscriptTailReader(path);
            }
        }
        return Path.GetDirectoryName(_reader.Path) is { } folder ? (folder, Path.GetFileName(_reader.Path)) : null;
    }

    /// <summary>Lit les lignes ajoutées et publie l'état s'il a pu changer.</summary>
    protected override void Read()
    {
        // Fichier cherché par Target, appelé avant Read.
        var reader = _reader!;
        // Première lecture mesurée : elle relit tout le fichier, les suivantes ne lisent que les ajouts.
        using var timing = _published ? null : Log.Time("Relecture d'un transcript");
        var lines = reader.ReadNewLines();
        // Fichier déplacé : relu en entier à son nouvel emplacement, ce qui a été lu avant ne vaut plus.
        var restarted = reader.Restarted || (_moved && lines.Count > 0);
        if (lines.Count > 0)
            _moved = false;
        if (restarted)
            _transcript.Reset();
        if (_published && lines.Count == 0 && !restarted)
            return;
        foreach (var line in lines)
            _transcript.Apply(line);
        if (lines.Count > 0 || restarted)
            LinesRead?.Invoke(this, new TranscriptLinesRead(lines, restarted));
        _published = true;
        Changed?.Invoke(this, _transcript.Snapshot());
    }
}

/// <summary>Lignes lues dans un fichier .jsonl ; <see cref="Restarted"/> : fichier réécrit, ce qui a été lu avant ne vaut plus.</summary>
public sealed record TranscriptLinesRead(IReadOnlyList<string> Lines, bool Restarted);
