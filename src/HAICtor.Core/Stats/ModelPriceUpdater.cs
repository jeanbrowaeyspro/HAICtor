using HAICtor.Core.Diagnostics;
using HAICtor.Core.Storage;
using HAICtor.Core.Threading;

namespace HAICtor.Core.Stats;

/// <summary>
/// Tient <see cref="ModelPricing"/> à jour : tarifs gardés sur le poste repris au démarrage, puis relus en ligne une fois
/// par jour en tâche de fond. Échec : tarifs précédents gardés, nouvel essai une heure après, rien d'affiché.
/// </summary>
public sealed class ModelPriceUpdater : IDisposable
{
    private static readonly TimeSpan MaximumAge = TimeSpan.FromDays(1);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    private readonly string _file;
    private readonly ModelPriceClient _client;
    private readonly Func<DateTimeOffset> _now;
    private readonly WakeableLoop _loop;
    private ModelPriceList? _list;

    /// <param name="file">Derniers tarifs lus (<see cref="AppPaths.ModelPricesFile"/>).</param>
    public ModelPriceUpdater(string file, ModelPriceClient client, Func<DateTimeOffset>? now = null)
    {
        _file = file;
        _client = client;
        _now = now ?? (() => DateTimeOffset.Now);
        _loop = new WakeableLoop(StepAsync, TimeSpan.FromSeconds(2));
    }

    /// <summary>Un tarif a changé ou s'est ajouté : les coûts sont à refaire. Levé depuis le fil de la boucle.</summary>
    public event EventHandler? Changed;

    /// <summary>Applique les tarifs gardés sur le poste, puis lance la lecture quotidienne.</summary>
    public void Start()
    {
        LoadSaved();
        _loop.Start();
    }

    public void Dispose() => _loop.Dispose();

    internal void LoadSaved()
    {
        try
        {
            _list = JsonFile.Load<ModelPriceList?>(_file, () => null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Tarifs des modèles gardés sur le poste illisibles.", exception);
        }
        if (_list?.Prices is { } prices)
            ModelPricing.UseOnline(prices);
    }

    /// <summary>Une passe : relit les tarifs s'ils ont plus d'un jour (ou une date à venir, horloge changée).</summary>
    internal async Task<TimeSpan> StepAsync(CancellationToken cancellation)
    {
        var now = _now();
        if (_list is { } last && now >= last.ReadAt && now - last.ReadAt < MaximumAge)
            return CheckInterval;
        if (await _client.GetAsync(cancellation).ConfigureAwait(false) is not { } read)
            return CheckInterval;

        // Un modèle retiré de la liste en ligne garde son dernier tarif : ses sessions passées restent chiffrées.
        var previous = _list?.Prices ?? [];
        var prices = new Dictionary<string, ModelPrice>(previous, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, price) in read)
            prices[id] = price;
        var changed = read.Any(entry => !previous.TryGetValue(entry.Key, out var price) || price != entry.Value);
        _list = new ModelPriceList(now, prices);
        ModelPricing.UseOnline(prices);
        try
        {
            JsonFile.Save(_file, _list);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Tarifs des modèles non enregistrés.", exception);
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
        return CheckInterval;
    }
}
