namespace HAICtor.Core.Chat.Input;

/// <summary>
/// Listes lues hors du fil de l'interface et gardées un temps par clé (dossier) : les frappes suivantes reprennent la
/// même lecture. Une lecture en échec n'est pas gardée.
/// </summary>
public sealed class TimedCache<T>(TimeSpan lifetime, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, (Task<T> Task, DateTimeOffset At)> _entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Liste de la clé : celle déjà lue si elle a moins de <c>lifetime</c>, sinon <paramref name="load"/> relancé hors du fil de l'interface.</summary>
    public Task<T> GetAsync(string key, Func<Task<T>> load)
    {
        var now = _clock.GetUtcNow();
        lock (_entries)
        {
            if (_entries.TryGetValue(key, out var entry) && !entry.Task.IsFaulted && now - entry.At < lifetime)
                return entry.Task;
            var task = Task.Run(load);
            _entries[key] = (task, now);
            return task;
        }
    }
}
