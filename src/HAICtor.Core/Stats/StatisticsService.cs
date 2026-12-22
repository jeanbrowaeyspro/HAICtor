using HAICtor.Core.Activity;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Sessions;
using HAICtor.Core.Storage;
using HAICtor.Core.Threading;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Stats;

/// <summary>
/// Statistiques d'utilisation de la fenêtre principale : base, indexation des .jsonl en tâche de fond, relevés des
/// jauges, limites estimées, panneau de la session affichée, tarifs des modèles. Créé sur le fil de l'interface :
/// tout ce qu'il signale y revient.
/// </summary>
public sealed class StatisticsService : IDisposable
{
    private readonly Func<IEnumerable<string>> _configDirectories;
    private readonly UsageTracker _tracker;
    private readonly GaugeRecorder _gauges;
    private readonly StatsIndexer _indexer;
    private readonly ModelPriceUpdater _prices;
    private readonly SynchronizationContext? _context;
    private volatile string[] _directories = [];

    /// <param name="configDirectories">Dossiers de configuration de Claude Code à lire, relus à chaque demande sur le fil de l'interface.</param>
    public StatisticsService(AppPaths paths, UsageTracker tracker, Func<IEnumerable<string>> configDirectories, HttpClient http)
    {
        _tracker = tracker;
        _configDirectories = configDirectories;
        _context = SynchronizationContext.Current;
        Database = new StatsDatabase(paths.StatsDatabaseFile);
        _gauges = new GaugeRecorder(Database, tracker, DateTimeOffset.Now);
        Estimates = new UsageEstimates(Database, tracker);
        Session = new SessionStatsViewModel(Database, Estimates);
        _indexer = new StatsIndexer(Database, () => _directories);
        _indexer.Updated += (_, _) => _context.Post(OnCostsChanged);
        _prices = new ModelPriceUpdater(paths.ModelPricesFile, new ModelPriceClient(http));
        _prices.Changed += (_, _) => _context.Post(OnCostsChanged);
        tracker.Changed += OnTrackerChanged;
        Estimates.Changed += OnEstimatesChanged;
        Localizer.Instance.PropertyChanged += OnLanguageChanged;
        // Avant tout lancement : une session dont le modèle n'est pas dans la liste repasserait au modèle par défaut.
        if (ClaudeModelList.Read(Directories()) is { } listed)
            ModelCatalog.SetClaudeListed(listed);
    }

    public StatsDatabase Database { get; }

    public UsageEstimates Estimates { get; }

    /// <summary>Statistiques de la session affichée.</summary>
    public SessionStatsViewModel Session { get; }

    /// <summary>Réponses ajoutées par une indexation ou tarifs changés, sur le fil de l'interface.</summary>
    public event EventHandler? Updated;

    /// <summary>Lance l'indexation (tout l'historique la première fois, puis toutes les 30 s) et la lecture quotidienne des tarifs.</summary>
    public void Start()
    {
        _directories = Directories();
        _prices.Start();
        RefreshModelNamesAsync().Forget();
        _indexer.Start();
    }

    /// <summary>Indexation au plus tôt, après une réponse ou un changement d'environnement.</summary>
    public void RequestScan()
    {
        _directories = Directories();
        _indexer.RequestScan();
    }

    public void Dispose()
    {
        Localizer.Instance.PropertyChanged -= OnLanguageChanged;
        _tracker.Changed -= OnTrackerChanged;
        Estimates.Changed -= OnEstimatesChanged;
        _gauges.Dispose();
        _prices.Dispose();
        _indexer.Dispose();
    }

    private string[] Directories() =>
        _configDirectories().Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Familles et versions des modèles Claude des listes, d'après ceux de Claude Code, ceux qui ont répondu et les tarifs connus.</summary>
    private async Task RefreshModelNamesAsync()
    {
        var directories = Directories();
        var (used, listed) = await Task.Run(() => (Database.UsedModels(), ClaudeModelList.Read(directories)));
        ModelCatalog.SetClaudeUsed(used);
        if (listed is not null)
            ModelCatalog.SetClaudeListed(listed);
    }

    private void OnCostsChanged()
    {
        RefreshModelNamesAsync().Forget();
        Estimates.RefreshAsync().Forget();
        Session.RefreshAsync().Forget();
        Updated?.Invoke(this, EventArgs.Empty);
    }

    private void OnTrackerChanged(object? sender, EventArgs e) => Estimates.RefreshAsync().Forget();

    private void OnEstimatesChanged(object? sender, EventArgs e) => Session.RefreshAsync().Forget();

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Session.Refresh();
}

