using System.ComponentModel;
using System.Globalization;
using HAICtor.Core.Activity;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Stats;

namespace HAICtor.Core.ViewModels;

/// <summary>Niveau d'une jauge d'utilisation, qui fixe sa couleur.</summary>
public enum UsageLevel { Normal, Warning, Critical }

/// <summary>Une jauge de la barre d'état : libellé, % consommé et heure de remise à zéro, masquée tant qu'inconnue.</summary>
/// <param name="dateOnly">Remise à zéro donnée au jour près (forfait Mistral Vibe) : date seule.</param>
public sealed class UsageGaugeViewModel(string labelKey, bool dateOnly = false) : ObservableObject
{
    private UsageGauge? _gauge;
    private DateTimeOffset _now;
    private DateTimeOffset? _reachedAt;

    public string Label => Localizer.Instance[labelKey];

    public bool IsVisible => _gauge is not null;

    public double Percent => Math.Clamp(_gauge?.Percent ?? 0, 0, 100);

    /// <summary>Seuil de passage au jaune, en % consommé.</summary>
    public const double WarningPercent = 80;

    /// <summary>Seuil de passage au rouge, en % consommé.</summary>
    public const double CriticalPercent = 90;

    /// <summary>Couleur de la jauge, comme dans l'application Claude : normale, puis jaune, puis rouge vers la fin.</summary>
    public UsageLevel Level => Percent >= CriticalPercent ? UsageLevel.Critical
        : Percent >= WarningPercent ? UsageLevel.Warning
        : UsageLevel.Normal;

    /// <summary>"23 %", vide tant que la jauge est inconnue.</summary>
    public string PercentText => _gauge is { } gauge
        ? Localizer.Instance.Format("{0}%", (int)Math.Round(gauge.Percent, MidpointRounding.AwayFromZero))
        : "";

    /// <summary>"Remise à zéro 14:30" (ou "ven. 14:30" un autre jour), vide si l'heure n'est pas connue ou est passée.</summary>
    public string ResetText => _gauge?.ResetsAt is { } resetsAt
        ? Localizer.Instance.Format("Resets {0}", dateOnly ? resetsAt.ToLocalTime().ToString("d", CultureInfo.CurrentCulture) : TimeText(resetsAt, _now))
        : "";

    /// <summary>"Limite atteinte vers 16:40", vide sans prévision, une fois l'heure passée ou si la remise à zéro arrive avant.</summary>
    public string ReachedText => _reachedAt is { } reachedAt && reachedAt > _now && reachedAt < _gauge?.ResetsAt
        ? Localizer.Instance.Format("Limit reached around {0}", TimeText(reachedAt, _now))
        : "";

    /// <summary>Heure locale de remise à zéro : l'heure seule le jour même, sinon le jour et l'heure (culture courante).</summary>
    public static string TimeText(DateTimeOffset at, DateTimeOffset now)
    {
        var local = at.ToLocalTime();
        var format = local.Date == now.ToLocalTime().Date ? "HH:mm" : "ddd HH:mm";
        return local.ToString(format, CultureInfo.CurrentCulture);
    }

    /// <param name="reachedAt">Heure prévue d'atteinte de la limite, null si elle n'est pas connue.</param>
    public void Update(UsageGauge? gauge, DateTimeOffset now, DateTimeOffset? reachedAt = null)
    {
        _gauge = gauge;
        _reachedAt = reachedAt;
        _now = now;
        Refresh();
    }

    /// <summary>Retraduit les textes (changement de langue ou de jauge).</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(Level));
        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(ResetText));
        OnPropertyChanged(nameof(ReachedText));
    }
}

/// <summary>
/// Limites d'un fournisseur d'IA en détail pour la session affichée, en pastille pour les autres.
/// </summary>
/// <param name="readText">Heure de la dernière lecture de ses limites, vide si elle n'est pas connue.</param>
/// <param name="gauges">Jauge unique ou jauges 5 h puis semaine, suivies du plafond de dépense éventuel.</param>
public sealed class ProviderUsageViewModel(SessionProvider provider, string name, Func<string> readText,
    params UsageGaugeViewModel[] gauges) : ObservableObject
{
    public SessionProvider Provider => provider;

    public string Name => name;

    public IReadOnlyList<UsageGaugeViewModel> Gauges => gauges;

    public bool IsVisible => gauges.Any(g => g.IsVisible);

    private UsageGaugeViewModel? Worst => gauges.Where(g => g.IsVisible).MaxBy(g => g.Percent);

    public double Percent => Worst?.Percent ?? 0;

    public UsageLevel Level => Worst?.Level ?? UsageLevel.Normal;

    /// <summary>"Claude 23 % / 62 %" (5 h / semaine) ou "Mistral 18 %".</summary>
    public string ChipText => gauges is [{ IsVisible: true } fiveHour, { IsVisible: true } week, ..]
        ? $"{name} {fiveHour.PercentText} / {week.PercentText}"
        : $"{name} {Worst?.PercentText}";

    /// <summary>Détail de la pastille : une ligne par jauge, puis l'heure de lecture.</summary>
    public string Details => string.Join(Environment.NewLine, gauges.Where(g => g.IsVisible)
        .Select(g => string.Join("  ·  ", new[] { $"{g.Label} {g.PercentText}", g.ResetText, g.ReachedText }.Where(t => t.Length > 0)))
        .Append(readText())
        .Where(line => line.Length > 0)
        .Prepend(name));

    public void Refresh()
    {
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(Level));
        OnPropertyChanged(nameof(ChipText));
        OnPropertyChanged(nameof(Details));
    }
}

/// <summary>
/// Barre d'état en bas de la fenêtre : jauges des limites de 5 h et de la semaine (<see cref="UsageTracker"/>),
/// mises à jour à chaque lecture des limites et à chaque prévision, par <see cref="Refresh"/> (remise à zéro passée) et au changement de langue.
/// </summary>
public sealed class UsageBarViewModel : ObservableObject, IDisposable
{
    private readonly UsageTracker _tracker;
    private readonly Func<DateTimeOffset> _clock;
    private readonly UsageEstimates? _estimates;

    /// <param name="estimates">Prévision de la limite 5 h, null pour ne pas l'afficher.</param>
    public UsageBarViewModel(UsageTracker tracker, Func<DateTimeOffset>? clock = null, UsageEstimates? estimates = null)
    {
        _tracker = tracker;
        _estimates = estimates;
        _clock = clock ?? (() => DateTimeOffset.Now);
        Providers =
        [
            new(SessionProvider.Claude, "Claude", () => ToolTipText, FiveHour, SevenDay),
            new(SessionProvider.Mistral, "Mistral", () => PlanReadText(_mistralReadAt), MistralPlan),
            new(SessionProvider.Codex, "ChatGPT", () => PlanReadText(_codexReadAt), CodexFiveHour, CodexWeek, CodexSpending),
        ];
        _tracker.Changed += OnUsageChanged;
        if (_estimates is not null)
            _estimates.Changed += OnUsageChanged;
        Localizer.Instance.PropertyChanged += OnLanguageChanged;
        Refresh();
    }

    public UsageGaugeViewModel FiveHour { get; } = new("5 h");

    public UsageGaugeViewModel SevenDay { get; } = new("Week");

    /// <summary>Forfait Mistral Vibe, masqué tant qu'aucune session Mistral ne l'a lu.</summary>
    public UsageGaugeViewModel MistralPlan { get; } = new("Vibe plan", dateOnly: true);

    /// <summary>Jauges du forfait ChatGPT, masquées tant qu'elles ne sont pas connues.</summary>
    public UsageGaugeViewModel CodexFiveHour { get; } = new("5 h");

    public UsageGaugeViewModel CodexWeek { get; } = new("Week");

    /// <summary>Plafond de dépense, si le compte en a un.</summary>
    public UsageGaugeViewModel CodexSpending { get; } = new("Spending limit");

    public bool IsVisible => Providers.Any(p => p.IsVisible) || _totalBytes is not null;

    /// <summary>Tous les fournisseurs, limites connues ou non.</summary>
    public IReadOnlyList<ProviderUsageViewModel> Providers { get; }

    private SessionProvider _shownProvider = SessionProvider.Claude;

    /// <summary>Fournisseur de la session affichée : ses jauges sont en détail, les autres en pastilles.</summary>
    public SessionProvider ShownProvider
    {
        get => _shownProvider;
        set
        {
            if (_shownProvider == value)
                return;
            _shownProvider = value;
            NotifyProviders();
        }
    }

    /// <summary>Fournisseur en détail, null si ses limites ne sont pas connues.</summary>
    public ProviderUsageViewModel? Detailed => Providers.FirstOrDefault(p => p.Provider == _shownProvider && p.IsVisible);

    /// <summary>Pastilles affichées au plus, hors limites en alerte.</summary>
    public const int MaxChips = 3;

    /// <summary>Autres fournisseurs en pastilles, le plus chargé d'abord.</summary>
    public IReadOnlyList<ProviderUsageViewModel> Chips => Split(Providers, _shownProvider).Chips;

    /// <summary>"+2" : fournisseurs sans place pour une pastille, vide s'il n'y en a pas.</summary>
    public string OverflowText => Split(Providers, _shownProvider).Overflow is { Count: > 0 } rest ? $"+{rest.Count}" : "";

    public string OverflowDetails => string.Join(Environment.NewLine + Environment.NewLine,
        Split(Providers, _shownProvider).Overflow.Select(p => p.Details));

    /// <summary>Pastilles et débordement : un fournisseur en jaune ou en rouge garde toujours sa pastille.</summary>
    public static (IReadOnlyList<ProviderUsageViewModel> Chips, IReadOnlyList<ProviderUsageViewModel> Overflow) Split(
        IEnumerable<ProviderUsageViewModel> providers, SessionProvider shown)
    {
        var others = providers.Where(p => p.IsVisible && p.Provider != shown).OrderByDescending(p => p.Percent).ToList();
        var count = Math.Max(Math.Min(others.Count, MaxChips), others.Count(p => p.Level != UsageLevel.Normal));
        return (others.Take(count).ToList(), others.Skip(count).ToList());
    }

    private void NotifyProviders()
    {
        foreach (var provider in Providers)
            provider.Refresh();
        OnPropertyChanged(nameof(Detailed));
        OnPropertyChanged(nameof(Chips));
        OnPropertyChanged(nameof(OverflowText));
        OnPropertyChanged(nameof(OverflowDetails));
    }

    private DateTimeOffset? _mistralReadAt;
    private DateTimeOffset? _codexReadAt;

    /// <summary>Heure de lecture d'un forfait, vide s'il n'est pas connu.</summary>
    private string PlanReadText(DateTimeOffset? readAt) => readAt is { } at
        ? Localizer.Instance.Format("Plan read at {0}", UsageGaugeViewModel.TimeText(at, _clock()))
        : "";

    /// <summary>Forfait ChatGPT relu ou annoncé par une session Codex ; null : jauges masquées.</summary>
    public void UpdateCodexPlan(Providers.Codex.CodexPlanUsage? usage)
    {
        var now = _clock();
        _codexReadAt = usage is null ? null : now;
        CodexFiveHour.Update(GaugeOf(usage?.FiveHours), now);
        CodexWeek.Update(GaugeOf(usage?.Week), now);
        CodexSpending.Update(GaugeOf(usage?.Spending), now);
        NotifyProviders();
        OnPropertyChanged(nameof(IsVisible));

        static UsageGauge? GaugeOf(Providers.Codex.CodexGauge? gauge) => gauge is null ? null : new UsageGauge(gauge.UsedPercent, gauge.ResetsAt);
    }

    /// <summary>Forfait Mistral Vibe relu (démarrage, tous les quarts d'heure, fin d'un tour d'une session Mistral) ; null : jauge masquée.</summary>
    public void UpdateMistralPlan(Providers.Vibe.VibePlanUsage? usage)
    {
        var resets = usage?.ResetsOn is { } day ? new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue)) : (DateTimeOffset?)null;
        _mistralReadAt = usage is null ? null : _clock();
        MistralPlan.Update(usage is null ? null : new UsageGauge(usage.Percent, resets), _clock());
        NotifyProviders();
        OnPropertyChanged(nameof(IsVisible));
    }

    private long? _totalBytes;
    private long? _shownBytes;

    /// <summary>"RAM 820 Mo / 3,4 Go" : session affichée puis total ; le total seul sans session affichée.</summary>
    public string MemorySummary => _totalBytes is not { } total ? ""
        : _shownBytes is { } shown ? Localizer.Instance.Format("RAM {0} / {1}", MemoryText(shown), MemoryText(total))
        : Localizer.Instance.Format("RAM {0}", MemoryText(total));

    public string MemoryToolTip => (_shownBytes is null ? ""
            : Localizer.Instance["RAM used by the session shown, terminal included"] + " / " + Environment.NewLine)
        + Localizer.Instance["RAM used by HAICtor and all Claude Code and Claude processes"];

    public const long BytesPerGigabyte = 1024L * 1024 * 1024;

    /// <summary>En Mo, ou en Go avec une décimale à partir de 1 Go.</summary>
    public static string MemoryText(long bytes) => bytes >= BytesPerGigabyte
        ? GigabytesText((double)bytes / BytesPerGigabyte, "0.0")
        : SessionNode.MemoryText(bytes);

    /// <summary>"3,4 Go" : nombre de Go au format donné.</summary>
    public static string GigabytesText(double gigabytes, string format) =>
        Localizer.Instance.Format("{0} GB", gigabytes.ToString(format, CultureInfo.CurrentCulture));

    /// <summary>Mémoire relevée : total HAICtor + Claude, et session affichée (null s'il n'y en a pas).</summary>
    public void UpdateMemory(long totalBytes, long? shownBytes)
    {
        _totalBytes = totalBytes;
        _shownBytes = shownBytes;
        NotifyMemory();
    }

    private void NotifyMemory()
    {
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(MemorySummary));
        OnPropertyChanged(nameof(MemoryToolTip));
    }

    /// <summary>Infobulle : heure de la dernière lecture des limites, et sa source si c'est la barre d'état de Claude Code.</summary>
    public string ToolTipText { get; private set; } = "";

    /// <summary>Recalcule les jauges à l'heure actuelle.</summary>
    public void Refresh()
    {
        var now = _clock();
        var current = _tracker.Current(now);
        FiveHour.Update(current?.FiveHour, now, _estimates?.FiveHourReachedAt);
        SevenDay.Update(current?.SevenDay, now);
        foreach (var gauge in new[] { MistralPlan, CodexFiveHour, CodexWeek, CodexSpending })
            gauge.Refresh();
        ToolTipText = current is null ? ""
            : Localizer.Instance.Format(current.Source == UsageSource.Account
                    ? "Usage limits of the account, read at {0}"
                    : "Usage limits of the account, read at {0} in the Claude Code status line",
                UsageGaugeViewModel.TimeText(current.At, now));
        NotifyProviders();
        NotifyMemory();
        OnPropertyChanged(nameof(ToolTipText));
    }

    public void Dispose()
    {
        _tracker.Changed -= OnUsageChanged;
        if (_estimates is not null)
            _estimates.Changed -= OnUsageChanged;
        Localizer.Instance.PropertyChanged -= OnLanguageChanged;
    }

    private void OnUsageChanged(object? sender, EventArgs e) => Refresh();

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => Refresh();
}
