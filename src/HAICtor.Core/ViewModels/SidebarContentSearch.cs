using System.ComponentModel;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Stats;

namespace HAICtor.Core.ViewModels;

/// <summary>
/// Recherche du texte de la barre latérale dans les conversations des sessions (base des statistiques), en tâche de
/// fond : lancée <see cref="Delay"/> après la dernière frappe, à partir de <see cref="MinLength"/> caractères, et refaite
/// quand l'indexation a lu de nouveaux messages (<see cref="Refresh"/>). Le résultat revient sur le fil de l'interface.
/// </summary>
public sealed class SidebarContentSearch : IDisposable
{
    public const int MinLength = 3;

    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(300);

    private static readonly IReadOnlyDictionary<Guid, SidebarFilter.TextHitView> NoHits = new Dictionary<Guid, SidebarFilter.TextHitView>();

    private readonly SidebarFilter _filter;
    private readonly Func<string, IReadOnlyList<TextHit>> _search;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private CancellationTokenSource? _pending;

    /// <param name="search">Recherche dans la base, appelée hors du fil de l'interface.</param>
    public SidebarContentSearch(SidebarFilter filter, Func<string, IReadOnlyList<TextHit>> search)
    {
        _filter = filter;
        _search = search;
        _filter.PropertyChanged += OnFilterChanged;
    }

    /// <summary>Refait la recherche en cours (nouveaux messages indexés), sans attendre.</summary>
    public void Refresh()
    {
        if (_filter.ContentSearchText.Length >= MinLength)
            Start(TimeSpan.Zero);
    }

    public void Dispose()
    {
        _filter.PropertyChanged -= OnFilterChanged;
        _pending?.Cancel();
    }

    private void OnFilterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SidebarFilter.SearchText))
            Start(Delay);
    }

    private void Start(TimeSpan delay)
    {
        _pending?.Cancel();
        var text = _filter.ContentSearchText;
        if (text.Length < MinLength)
        {
            _pending = null;
            _filter.SetContentHits(text, NoHits);
            return;
        }
        var pending = _pending = new CancellationTokenSource();
        RunAsync(text, delay, pending.Token).Forget();
    }

    private async Task RunAsync(string text, TimeSpan delay, CancellationToken cancellation)
    {
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, cancellation).ConfigureAwait(false);
            var hits = await Task.Run(() => _search(text), cancellation).ConfigureAwait(false);
            var byId = new Dictionary<Guid, SidebarFilter.TextHitView>();
            foreach (var hit in hits)
                if (Guid.TryParse(hit.SessionId, out var id))
                    byId[id] = new SidebarFilter.TextHitView(hit.Excerpt, hit.At);
            Post(() =>
            {
                if (!cancellation.IsCancellationRequested)
                    _filter.SetContentHits(text, byId);
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            Log.Error("Recherche dans les conversations en échec", exception);
        }
    }

    private void Post(Action action)
    {
        if (_context is null)
            action();
        else
            _context.Post(_ => action(), null);
    }
}
