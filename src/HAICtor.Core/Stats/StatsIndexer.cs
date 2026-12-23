using HAICtor.Core.Diagnostics;
using HAICtor.Core.Threading;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Stats;

/// <summary>
/// Indexation des fichiers .jsonl de Claude Code dans la base des statistiques : sessions
/// (&lt;config&gt;\projects\&lt;dossier&gt;\&lt;id&gt;.jsonl) et sous-agents (&lt;id&gt;\subagents\agent-&lt;id&gt;.jsonl).
/// Seule la suite d'un fichier déjà lu est lue ; un fichier inchangé (taille et date) n'est pas ouvert. Premier passage :
/// tout l'historique, en tâche de fond. Ensuite toutes les <see cref="Interval"/> et sur demande (<see cref="RequestScan"/>).
/// </summary>
public sealed class StatsIndexer : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private const string AgentPrefix = "agent-";

    private readonly StatsDatabase _database;
    private readonly Func<IEnumerable<string>> _configDirectories;
    private readonly WakeableLoop _loop;
    private string? _lastFailure;
    private bool _first = true;

    /// <param name="configDirectories">Dossiers de config de Claude Code à lire (relus à chaque passage).</param>
    public StatsIndexer(StatsDatabase database, Func<IEnumerable<string>> configDirectories)
    {
        _database = database;
        _configDirectories = configDirectories;
        _loop = new WakeableLoop(PassAsync, TimeSpan.FromSeconds(5));
    }

    /// <summary>Des réponses ont été ajoutées ou complétées (fil de l'indexation).</summary>
    public event EventHandler? Updated;

    public void Start() => _loop.Start();

    /// <summary>Passage anticipé (fin d'une réponse dans une session).</summary>
    public void RequestScan() => _loop.Wake();

    /// <summary>Un passage sur tous les dossiers ; rend le nombre de réponses lues.</summary>
    public int ScanOnce(CancellationToken cancellation = default)
    {
        var count = 0;
        foreach (var configDirectory in _configDirectories().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var projects = Path.Combine(configDirectory, "projects");
            if (!Directory.Exists(projects))
                continue;
            foreach (var folder in SafeEnumerate(() => Directory.EnumerateDirectories(projects)))
            {
                foreach (var file in SafeEnumerate(() => Directory.EnumerateFiles(folder, "*.jsonl")))
                {
                    cancellation.ThrowIfCancellationRequested();
                    var sessionId = Path.GetFileNameWithoutExtension(file);
                    count += Index(file, configDirectory, sessionId, null);
                    var subagents = SubagentFiles.Folder(file);
                    if (!Directory.Exists(subagents))
                        continue;
                    foreach (var agentFile in SafeEnumerate(() => Directory.EnumerateFiles(subagents, AgentPrefix + "*.jsonl")))
                        count += Index(agentFile, configDirectory, sessionId, Path.GetFileNameWithoutExtension(agentFile)[AgentPrefix.Length..]);
                }
            }
        }
        return count + ScanVibe(cancellation) + ScanCodex(cancellation);
    }

    public void Dispose() => _loop.Dispose();

    /// <summary>Sessions Mistral Vibe : le cumul de chaque résumé changé est comparé à ce que la base en a déjà.</summary>
    private int ScanVibe(CancellationToken cancellation)
    {
        var root = VibeUsageReader.SessionsDirectory();
        if (!Directory.Exists(root))
            return 0;
        var count = 0;
        foreach (var folder in SafeEnumerate(() => Directory.EnumerateDirectories(root)))
        {
            cancellation.ThrowIfCancellationRequested();
            var path = Path.Combine(folder, VibeUsageReader.SummaryFile);
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                    continue;
                var known = _database.GetFile(path);
                if (known is not null && known.Length == info.Length && known.WriteTimeUtc == info.LastWriteTimeUtc)
                    continue;
                var state = new FileState(0, null, info.Length, info.LastWriteTimeUtc);
                if (VibeUsageReader.Read(path) is not { } usage)
                {
                    _database.Save(path, state, []);
                    continue;
                }
                List<UsageRecord> records = usage.Since(_database.TokensWithPrefix(usage.RecordPrefix)) is { } record ? [record] : [];
                if (usage.IsSubagent)
                    _database.Save(path, state, records, agent: (usage.SessionId, usage.RootSessionId!, null));
                else
                    _database.Save(path, state, records, new SessionRow(usage.SessionId, usage.WorkingDirectory, null, usage.Title));
                count += records.Count;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or System.Text.Json.JsonException or Microsoft.Data.Sqlite.SqliteException)
            {
                // Résumé en cours d'écriture par Vibe : relu au passage suivant.
            }
        }
        return count;
    }

    /// <summary>Fils de Codex : chaque journal changé est relu en entier.</summary>
    private int ScanCodex(CancellationToken cancellation)
    {
        var count = 0;
        IReadOnlyDictionary<string, string>? titles = null;
        foreach (var root in CodexUsageReader.SessionsDirectories().Where(Directory.Exists))
        {
            foreach (var path in SafeEnumerate(() => Directory.EnumerateFiles(root, "rollout-*.jsonl", SearchOption.AllDirectories)))
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(path);
                    var known = _database.GetFile(path);
                    if (known is not null && known.Length == info.Length && known.WriteTimeUtc == info.LastWriteTimeUtc)
                        continue;
                    var state = new FileState(0, null, info.Length, info.LastWriteTimeUtc);
                    if (CodexUsageReader.Read(path) is not { } usage)
                        _database.Save(path, state, []);
                    else
                    {
                        if (usage.IsSubagent)
                            _database.Save(path, state, usage.Records, agent: (usage.ThreadId, usage.ParentThreadId!, usage.AgentType));
                        else
                            _database.Save(path, state, usage.Records, new SessionRow(usage.ThreadId, usage.WorkingDirectory, null,
                                (titles ??= CodexUsageReader.Titles()).GetValueOrDefault(usage.ThreadId)));
                        count += usage.Records.Count;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
                {
                    // Journal inaccessible : relu au passage suivant.
                }
            }
        }
        return count;
    }

    private int Index(string path, string configDirectory, string sessionId, string? agentId)
    {
        try
        {
            var info = new FileInfo(path);
            var known = _database.GetFile(path);
            if (known is not null && known.Length == info.Length && known.WriteTimeUtc == info.LastWriteTimeUtc)
                return 0;
            var restart = known is null || info.Length < known.Offset;
            var result = TranscriptUsageReader.Read(path, restart ? 0 : known!.Offset, restart ? null : known!.Effort, sessionId, agentId,
                withTexts: agentId is null);
            var state = new FileState(result.Offset, result.Effort, info.Length, info.LastWriteTimeUtc);
            if (agentId is null)
            {
                var session = new SessionRow(sessionId, result.WorkingDirectory, configDirectory,
                    result.Records.Count > 0 || known is null ? TranscriptTitle.Read(path) : null);
                _database.Save(path, state, result.Records, session, texts: result.Texts, restarted: restart && known is not null);
            }
            else
            {
                _database.Save(path, state, result.Records, agent: (agentId, sessionId, SubagentFiles.ReadMeta(path).AgentType));
            }
            return result.Records.Count;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            return 0;
        }
    }

    private static IEnumerable<string> SafeEnumerate(Func<IEnumerable<string>> enumerate)
    {
        try
        {
            return enumerate().ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Une passe de la boucle de fond ; rend l'attente avant la suivante.</summary>
    private Task<TimeSpan> PassAsync(CancellationToken cancellation)
    {
        try
        {
            // Premier passage seul mesuré : il indexe tout l'historique, les suivants ne lisent que les ajouts.
            using (_first ? Log.Time("Indexation des statistiques") : null)
            {
                _first = false;
                if (ScanOnce(cancellation) > 0)
                    Updated?.Invoke(this, EventArgs.Empty);
            }
            _lastFailure = null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Même erreur à chaque passage : journalisée une seule fois.
            if (exception.Message != _lastFailure)
                Log.Error("Indexation des statistiques en échec", exception);
            _lastFailure = exception.Message;
        }
        return Task.FromResult(Interval);
    }
}
