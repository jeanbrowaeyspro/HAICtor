using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Stats;

namespace HAICtor.Core.ViewModels;

/// <summary>Ligne de l'arborescence affichée : nom décalé selon son niveau.</summary>
public sealed record StatsTreeLine(double Indent, string Name, string Tokens, string Weighted, string Cost, bool IsTop);

/// <summary>Ligne modèle et effort affichée.</summary>
public sealed record StatsEffortLine(string Model, string Effort, string Tokens, string Responses, string OutputPerResponse);

/// <summary>Session du classement affichée ; <see cref="HaictorId"/> null : session lancée hors de HAICtor, pas ouvrable.</summary>
public sealed record StatsSessionLine(Guid? HaictorId, string Name, string Place, string Tokens, string Weighted, string Cost);

/// <summary>
/// Fenêtre Statistiques : barres par période et famille de modèles, arborescence de HAICtor, modèle et effort, sessions
/// les plus lourdes, courbes des jauges 5 h et semaine. Lu en tâche de fond à l'ouverture, au changement de période et à
/// chaque indexation.
/// </summary>
public sealed class StatisticsViewModel(StatsDatabase database, Func<StatsPlaces> places, Func<double> eurosPerDollar,
    Func<DateTimeOffset>? clock = null) : ObservableObject
{
    /// <summary>Décalage d'un niveau de l'arborescence, en pixels.</summary>
    public const double IndentStep = 16;

    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.Now);
    private StatsPeriod _period = StatsPeriod.Day;
    private StatisticsReport? _report;
    private int _version;

    public StatsPeriod Period
    {
        get => _period;
        set
        {
            if (SetField(ref _period, value))
                RefreshAsync().Forget();
        }
    }

    /// <summary>Dernier relevé de la base, null avant la première lecture.</summary>
    public StatisticsReport? Report
    {
        get => _report;
        private set => SetField(ref _report, value);
    }

    public bool HasData => _report is { Tokens: > 0 };

    /// <summary>"12,3 M tokens, ≈ 4,5 M tokens équivalents, coût indicatif 123,45 €".</summary>
    public string TotalText => _report is null ? "" : Localizer.Instance.Format("{0} tokens, ≈ {1} equivalent tokens, API value {2}",
        TokenFormat.Short(_report.Tokens), TokenFormat.Short(_report.Weighted), Euros(_report.Cost));

    public IReadOnlyList<StatsTreeLine> Tree { get; private set; } = [];

    public IReadOnlyList<StatsEffortLine> Efforts { get; private set; } = [];

    public IReadOnlyList<StatsSessionLine> Sessions { get; private set; } = [];

    /// <summary>Relit la période en cours ; une lecture plus récente l'emporte sur une plus ancienne encore en route.</summary>
    public async Task RefreshAsync()
    {
        var version = ++_version;
        var (period, snapshot, now) = (_period, places(), _clock());
        StatisticsReport report;
        try
        {
            report = await Task.Run(() => StatisticsReport.Read(database, snapshot, period, now));
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            return;
        }
        if (version == _version)
            Apply(report);
    }

    /// <summary>Retraduit les textes (changement de langue, de taux).</summary>
    public void Refresh()
    {
        if (_report is not null)
            Apply(_report);
    }

    private void Apply(StatisticsReport report)
    {
        Tree = report.Tree.Select(row => new StatsTreeLine(row.Level * IndentStep, row.Name, TokenFormat.Short(row.Tokens),
            TokenFormat.Short(row.Weighted), Euros(row.Cost), row.Level == 0)).ToList();
        Efforts = report.Efforts.Select(row => new StatsEffortLine(row.Model, row.Effort.Length == 0 ? "-" : row.Effort,
            TokenFormat.Short(row.Tokens), row.Responses.ToString("N0"), TokenFormat.Short(row.OutputPerResponse))).ToList();
        Sessions = report.Sessions.Select(row => new StatsSessionLine(row.HaictorId, row.Name, row.Place, TokenFormat.Short(row.Tokens),
            TokenFormat.Short(row.Weighted), Euros(row.Cost))).ToList();
        _report = null;
        Report = report;
        OnPropertyChanged(nameof(HasData));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(Tree));
        OnPropertyChanged(nameof(Efforts));
        OnPropertyChanged(nameof(Sessions));
    }

    private string Euros(double dollars) => TokenFormat.Euros(dollars, eurosPerDollar());
}
