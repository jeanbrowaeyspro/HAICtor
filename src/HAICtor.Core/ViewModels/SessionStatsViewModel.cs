using System.Collections.ObjectModel;
using HAICtor.Core.Localization;
using HAICtor.Core.Stats;

namespace HAICtor.Core.ViewModels;

/// <summary>Ligne du panneau de statistiques : libellé à gauche, valeur à droite.</summary>
public sealed record SessionStatsLine(string Label, string Value);

/// <summary>Totaux d'une session lus dans la base, avant mise en forme.</summary>
public sealed record SessionStatsData(
    TokenCounts Tokens,
    long Responses,
    double Cost,
    IReadOnlyList<(string Model, string Effort, TokenCounts Tokens, long Responses)> ModelEfforts,
    IReadOnlyList<(string? AgentType, int Count, TokenCounts Tokens, IReadOnlyList<string> Models)> Subagents,
    double? FiveHourPercent,
    double? WeekPercent)
{
    /// <summary>Lit les totaux de la session ; la part des jauges se calcule sur la fenêtre en cours de chaque limite estimée.</summary>
    public static SessionStatsData? Read(StatsDatabase database, string sessionId, LimitStatus? fiveHour, LimitStatus? week)
    {
        var byAgent = database.Totals(UsageGrouping.Agent, sessionId: sessionId);
        if (byAgent.Count == 0)
            return null;
        var types = database.AgentTypes(sessionId);
        var subagents = byAgent.Where(row => row.Key.Length > 0)
            .GroupBy(row => types.GetValueOrDefault(row.Key))
            .Select(group => (group.Key, group.Select(row => row.Key).Distinct().Count(), TokenCounts.Sum(group.Select(row => row.Tokens)),
                (IReadOnlyList<string>)group.Select(row => ModelPricing.DisplayName(row.Model)).Distinct().ToList()))
            .OrderByDescending(item => item.Item3.Total)
            .ToList();
        var modelEfforts = database.Totals(UsageGrouping.Effort, sessionId: sessionId)
            .GroupBy(row => (Model: ModelPricing.DisplayName(row.Model), Effort: row.Key))
            .Select(group => (group.Key.Model, group.Key.Effort, TokenCounts.Sum(group.Select(row => row.Tokens)), group.Sum(row => row.Responses)))
            .OrderByDescending(item => item.Item3.Total)
            .ToList();
        return new SessionStatsData(TokenCounts.Sum(byAgent.Select(row => row.Tokens)), byAgent.Sum(row => row.Responses),
            byAgent.Sum(row => row.Cost ?? 0), modelEfforts, subagents, Share(fiveHour), Share(week));

        double? Share(LimitStatus? limit) => limit?.WindowStart is { } start
            ? limit.PercentOf(database.Cost(start, start + LimitStatus.Window(limit.Kind), sessionId))
            : null;
    }
}

/// <summary>
/// Statistiques de la session affichée, en bas de l'onglet Sous-agents : tokens par type et taux du cache, modèle et
/// effort, sous-agents, part des jauges 5 h et semaine, coût indicatif en euros. Relues à chaque réponse.
/// </summary>
public sealed class SessionStatsViewModel(StatsDatabase database, UsageEstimates estimates, Func<double> eurosPerDollar) : ObservableObject
{
    private string? _sessionId;
    private SessionStatsData? _data;

    public bool HasData => _data is not null;

    /// <summary>"1,2 M tokens, 34 réponses".</summary>
    public string TotalText => _data is null ? "" : Localizer.Instance.Format("{0} tokens, {1} responses", TokenFormat.Short(_data.Tokens.Total), _data.Responses);

    /// <summary>Tokens par type : entrée, cache lu, cache écrit, sortie dont réflexion, taux du cache.</summary>
    public IReadOnlyList<SessionStatsLine> Tokens { get; private set; } = [];

    /// <summary>Une ligne par modèle et effort.</summary>
    public ObservableCollection<SessionStatsLine> Models { get; } = [];

    /// <summary>Une ligne par type de sous-agent.</summary>
    public ObservableCollection<SessionStatsLine> Subagents { get; } = [];

    public bool HasSubagents => Subagents.Count > 0;

    /// <summary>"≈ 6 % de la limite 5 h, 1 % de la semaine", vide tant que les limites ne sont pas estimées.</summary>
    public string GaugesText
    {
        get
        {
            var parts = new List<string>();
            if (_data?.FiveHourPercent is { } fiveHour)
                parts.Add(Localizer.Instance.Format("{0} of the 5 h limit", TokenFormat.Percent(fiveHour)));
            if (_data?.WeekPercent is { } week)
                parts.Add(Localizer.Instance.Format("{0} of the week", TokenFormat.Percent(week)));
            return parts.Count == 0 ? "" : "≈ " + string.Join(", ", parts);
        }
    }

    public string CostText => _data is null ? "" : Localizer.Instance.Format("API value {0}", TokenFormat.Euros(_data.Cost, eurosPerDollar()));

    /// <summary>Change de session (identifiant de session de Claude Code), null : panneau vide.</summary>
    public Task ShowAsync(string? sessionId)
    {
        if (sessionId != _sessionId)
        {
            _sessionId = sessionId;
            Apply(null);
        }
        return RefreshAsync();
    }

    /// <summary>Relit les totaux de la session affichée en tâche de fond.</summary>
    public async Task RefreshAsync()
    {
        var sessionId = _sessionId;
        if (sessionId is null)
            return;
        var (fiveHour, week) = (estimates.FiveHour, estimates.SevenDay);
        SessionStatsData? data;
        try
        {
            data = await Task.Run(() => SessionStatsData.Read(database, sessionId, fiveHour, week));
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            return;
        }
        if (sessionId == _sessionId)
            Apply(data);
    }

    /// <summary>Retraduit les textes (changement de langue).</summary>
    public void Refresh() => Apply(_data);

    private void Apply(SessionStatsData? data)
    {
        _data = data;
        var localizer = Localizer.Instance;
        Tokens = data is null ? [] :
        [
            new(localizer["Input"], TokenFormat.Short(data.Tokens.Input)),
            new(localizer["Cache read"], TokenFormat.Short(data.Tokens.CacheRead)),
            new(localizer["Cache written"], TokenFormat.Short(data.Tokens.CacheWrite)),
            new(localizer["Output"], data.Tokens.Thinking > 0
                ? localizer.Format("{0} (thinking {1})", TokenFormat.Short(data.Tokens.Output), TokenFormat.Short(data.Tokens.Thinking))
                : TokenFormat.Short(data.Tokens.Output)),
            new(localizer["Cache hit rate"], TokenFormat.Percent(data.Tokens.CacheReadRate * 100)),
        ];
        Replace(Models, data?.ModelEfforts.Select(item => new SessionStatsLine(
            item.Effort.Length == 0 ? item.Model : $"{item.Model} · {item.Effort}",
            localizer.Format("{0} tokens, {1} responses", TokenFormat.Short(item.Tokens.Total), item.Responses))));
        Replace(Subagents, data?.Subagents.Select(item => new SessionStatsLine(
            $"{item.AgentType ?? localizer["Subagent"]} ×{item.Count} ({string.Join(", ", item.Models)})",
            localizer.Format("{0} tokens", TokenFormat.Short(item.Tokens.Total)))));
        OnPropertyChanged(nameof(HasData));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(Tokens));
        OnPropertyChanged(nameof(HasSubagents));
        OnPropertyChanged(nameof(GaugesText));
        OnPropertyChanged(nameof(CostText));
    }

    private static void Replace(ObservableCollection<SessionStatsLine> target, IEnumerable<SessionStatsLine>? lines)
    {
        target.Clear();
        foreach (var line in lines ?? [])
            target.Add(line);
    }
}
