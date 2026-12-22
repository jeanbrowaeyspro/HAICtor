namespace HAICtor.Core.Threading;

/// <summary>
/// Boucle de fond qui répète une étape puis attend le délai qu'elle rend, ou un réveil anticipé (<see cref="Wake"/>).
/// L'étape gère ses propres erreurs : seule l'annulation (<see cref="Dispose"/>) arrête la boucle.
/// </summary>
public sealed class WakeableLoop : IDisposable
{
    private readonly Func<CancellationToken, Task<TimeSpan>> _step;
    private readonly TimeSpan _stopWait;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;
    private bool _disposed;

    /// <param name="step">Une passe ; rend l'attente avant la suivante.</param>
    /// <param name="stopWait">Durée maximale d'attente de la fin de la passe en cours à l'arrêt.</param>
    public WakeableLoop(Func<CancellationToken, Task<TimeSpan>> step, TimeSpan stopWait)
    {
        _step = step;
        _stopWait = stopWait;
    }

    /// <summary>Lance la boucle en tâche de fond (la première passe tout de suite) ; sans effet si elle tourne déjà ou est arrêtée.</summary>
    public void Start()
    {
        if (!_disposed)
            _loop ??= Task.Run(RunAsync);
    }

    /// <summary>Passe anticipée : la boucle n'attend plus.</summary>
    public void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0)
                _wake.Release();
        }
        catch (Exception exception) when (exception is SemaphoreFullException or ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// Annule la boucle et attend la fin de la passe en cours, au plus la durée d'arrêt. Une passe plus longue garde ses
    /// signaux, libérés à sa fin réelle.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _stop.Cancel();
        try
        {
            _loop?.Wait(_stopWait);
        }
        catch (AggregateException)
        {
        }
        if (_loop is { IsCompleted: false } running)
            running.ContinueWith(_ => ReleaseSignals(), TaskScheduler.Default);
        else
            ReleaseSignals();
    }

    private void ReleaseSignals()
    {
        _stop.Dispose();
        _wake.Dispose();
    }

    private async Task RunAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var wait = await _step(_stop.Token).ConfigureAwait(false);
                await _wake.WaitAsync(wait, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
