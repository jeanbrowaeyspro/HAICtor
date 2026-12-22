namespace HAICtor.Core.Prerequisites;

/// <summary>
/// Accès à un programme que HAICtor lance et met à jour : ses utilisations courtes attendent la fin d'une mise à jour,
/// et une mise à jour attend la fin de celles en cours (un programme qui tourne ne peut pas être remplacé).
/// </summary>
public sealed class UpdateGate
{
    private readonly Lock _lock = new();
    private int _uses;
    private TaskCompletionSource? _update;
    private TaskCompletionSource? _idle;

    /// <summary>Mise à jour en cours, ou en attente de la fin des utilisations.</summary>
    public bool IsClosed
    {
        get
        {
            lock (_lock)
                return _update is not null;
        }
    }

    /// <summary>Utilisation du programme, après la mise à jour en cours s'il y en a une ; à libérer à la fin.</summary>
    public async Task<IDisposable> EnterAsync()
    {
        while (true)
        {
            Task update;
            lock (_lock)
            {
                if (_update is null)
                {
                    _uses++;
                    return new Release(Leave);
                }
                update = _update.Task;
            }
            await update.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Mise à jour : plus aucune utilisation ne commence jusqu'à la libération. Null si une autre est en cours, ou si
    /// les utilisations ne finissent pas dans le délai.
    /// </summary>
    public async Task<IDisposable?> CloseAsync(TimeSpan timeout)
    {
        Task idle;
        lock (_lock)
        {
            if (_update is not null)
                return null;
            _update = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_uses == 0)
                _idle.SetResult();
            idle = _idle.Task;
        }
        try
        {
            await idle.WaitAsync(timeout).ConfigureAwait(false);
            return new Release(Open);
        }
        catch (TimeoutException)
        {
            Open();
            return null;
        }
    }

    private void Leave()
    {
        lock (_lock)
            if (--_uses == 0)
                _idle?.TrySetResult();
    }

    private void Open()
    {
        lock (_lock)
        {
            _update?.SetResult();
            _update = null;
            _idle = null;
        }
    }

    private sealed class Release(Action action) : IDisposable
    {
        private Action? _action = action;

        public void Dispose() => Interlocked.Exchange(ref _action, null)?.Invoke();
    }
}

/// <summary>
/// Réponse à une demande de mise à jour d'un programme utilisé par HAICtor : refus expliqué, ou accord qui garde le
/// programme libre jusqu'à sa libération.
/// </summary>
public sealed record UpdateClearance(string? Refusal, IDisposable? Hold = null) : IDisposable
{
    public void Dispose() => Hold?.Dispose();
}
