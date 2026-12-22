using System.ComponentModel;
using System.Globalization;
using HAICtor.Core.Activity;
using HAICtor.Core.Localization;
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

    public bool IsVisible => FiveHour.IsVisible || SevenDay.IsVisible || MistralPlan.IsVisible || _totalBytes is not null;

    /// <summary>Forfait Mistral Vibe relu (démarrage, tous les quarts d'heure, fin d'un tour d'une session Mistral) ; null : jauge masquée.</summary>
    public void UpdateMistralPlan(Providers.Vibe.VibePlanUsage? usage)
    {
        var resets = usage?.ResetsOn is { } day ? new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue)) : (DateTimeOffset?)null;
        MistralPlan.Update(usage is null ? null : new UsageGauge(usage.Percent, resets), _clock());
        OnPropertyChanged(nameof(IsVisible));
    }

    private long? _totalBytes;
    private long? _shownBytes;

    /// <summary>"RAM totale 3,4 Go" : HAICtor et tous les processus de Claude Code et de Claude.</summary>
    public string TotalMemoryText => _totalBytes is { } bytes ? Localizer.Instance.Format("RAM total {0}", MemoryText(bytes)) : "";

    /// <summary>"RAM session 820 Mo" : session affichée, vide s'il n'y en a pas.</summary>
    public string ShownMemoryText => _shownBytes is { } bytes ? Localizer.Instance.Format("RAM session {0}", MemoryText(bytes)) : "";

    public string TotalMemoryToolTip => Localizer.Instance["RAM used by HAICtor and all Claude Code and Claude processes"];

    public string ShownMemoryToolTip => Localizer.Instance["RAM used by the session shown, terminal included"];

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
        OnPropertyChanged(nameof(TotalMemoryText));
        OnPropertyChanged(nameof(ShownMemoryText));
        OnPropertyChanged(nameof(TotalMemoryToolTip));
        OnPropertyChanged(nameof(ShownMemoryToolTip));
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
        MistralPlan.Refresh();
        ToolTipText = current is null ? ""
            : Localizer.Instance.Format(current.Source == UsageSource.Account
                    ? "Usage limits of the account, read at {0}"
                    : "Usage limits of the account, read at {0} in the Claude Code status line",
                UsageGaugeViewModel.TimeText(current.At, now));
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
