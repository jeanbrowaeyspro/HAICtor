using HAICtor.Core.Activity;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Threading;

namespace HAICtor.Core.Usage;

/// <summary>
/// Interroge le service d'utilisation du compte au démarrage, puis toutes les <see cref="Interval"/>, et sur demande
/// (<see cref="RequestRefresh"/>, fin d'une réponse dans une session). Le jeton est relu dans le fichier de Claude Code
/// à chaque fois : absent ou expiré, aucun appel n'est fait. Après une erreur (réseau, 401, 429, réponse illisible),
/// la dernière valeur connue est gardée et l'attente s'allonge (<see cref="FirstRetry"/>, doublée jusqu'à
/// <see cref="MaxRetry"/>, ou le délai demandé par le service s'il est plus long).
/// </summary>
public sealed class AccountUsagePoller : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan MaxRetry = TimeSpan.FromMinutes(30);

    /// <summary>Écart minimal entre deux appels demandés par <see cref="RequestRefresh"/>.</summary>
    public static readonly TimeSpan MinSpacing = TimeSpan.FromSeconds(10);

    private readonly AccountUsageClient _client;
    private readonly Func<OAuthToken?> _readToken;
    private readonly UsageTracker _tracker;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SynchronizationContext? _context;
    private readonly Lock _lock = new();
    private readonly WakeableLoop _loop;
    private TimeSpan _retry = TimeSpan.Zero;
    private DateTimeOffset? _lastCall;
    private DateTimeOffset _blockedUntil = DateTimeOffset.MinValue;

    /// <param name="readToken">Lecture du jeton, à chaque interrogation (par défaut <see cref="ClaudeCredentials"/>).</param>
    /// <param name="context">Fil où le suivi des limites est mis à jour (celui de l'interface) ; null : fil de l'appel.</param>
    public AccountUsagePoller(AccountUsageClient client, UsageTracker tracker, Func<OAuthToken?>? readToken = null,
        Func<DateTimeOffset>? clock = null, SynchronizationContext? context = null)
    {
        _client = client;
        _tracker = tracker;
        _readToken = readToken ?? (() => ClaudeCredentials.Read(ClaudeCredentials.DefaultPath()));
        _clock = clock ?? (() => DateTimeOffset.Now);
        _context = context;
        _loop = new WakeableLoop(StepAsync, TimeSpan.FromSeconds(2));
    }

    /// <summary>Lance les interrogations en tâche de fond (la première tout de suite).</summary>
    public void Start() => _loop.Start();

    /// <summary>Interrogation anticipée, sauf pendant l'attente après une erreur ou juste après un appel.</summary>
    public void RequestRefresh()
    {
        lock (_lock)
        {
            var now = _clock();
            if (now < _blockedUntil || now - _lastCall < MinSpacing)
                return;
        }
        _loop.Wake();
    }

    /// <summary>Une interrogation ; rend l'attente avant la suivante.</summary>
    public async Task<TimeSpan> PollAsync(CancellationToken cancellation = default)
    {
        var token = _readToken();
        if (token is null || token.IsExpired(_clock()))
            return Interval;
        lock (_lock)
            _lastCall = _clock();
        var result = await _client.GetAsync(token.AccessToken, cancellation).ConfigureAwait(false);
        lock (_lock)
        {
            if (result.Usage is { } usage)
            {
                _retry = TimeSpan.Zero;
                _blockedUntil = DateTimeOffset.MinValue;
                var at = _clock();
                _context.Post(() => _tracker.UpdateAccount(usage, at));
                return Interval;
            }
            _retry = _retry == TimeSpan.Zero ? FirstRetry : Min(_retry * 2, MaxRetry);
            var wait = result.RetryAfter is { } asked && asked > _retry ? Min(asked, TimeSpan.FromHours(1)) : _retry;
            _blockedUntil = _clock() + wait;
            return wait;
        }
    }

    public void Dispose() => _loop.Dispose();

    /// <summary>Une passe de la boucle de fond : une interrogation, sans jamais la laisser faire tomber la boucle.</summary>
    private async Task<TimeSpan> StepAsync(CancellationToken cancellation)
    {
        try
        {
            return await PollAsync(cancellation).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log.Error("Lecture de l'utilisation du compte en échec", exception);
            return FirstRetry;
        }
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
