using System.Collections.ObjectModel;
using System.Globalization;
using HAICtor.Core.Localization;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Reminders;

public enum ReminderRepeat
{
    Once,
    Interval,
    Daily,
    Weekly,
    Monthly,
}

/// <summary>Choix d'une liste déroulante : valeur et libellé (clé de traduction).</summary>
public sealed record ReminderChoice<T>(T Value, string TextKey)
{
    public string Text => Localizer.Instance[TextKey];
}

/// <summary>Case d'un jour de la semaine dans le formulaire.</summary>
public sealed class WeekdayChoice(DayOfWeek day, Action changed) : ObservableObject
{
    private bool _isChecked;

    public DayOfWeek Day => day;

    public string Name => ReminderText.Day(day);

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetField(ref _isChecked, value))
                changed();
        }
    }
}

/// <summary>
/// Formulaire d'un rappel : texte, répétition, bornes, son. Vérifié à chaque saisie, avec l'aperçu des trois
/// prochaines échéances ; <see cref="IsValid"/> commande le bouton Enregistrer.
/// </summary>
public sealed class ReminderFormViewModel : ObservableObject
{
    public const int PreviewCount = 3;

    private readonly Reminder _source;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeZoneInfo _zone;
    private string _text;
    private ReminderRepeat _repeat;
    private DateTime? _date;
    private string _time = "09:00";
    private string _count = "30";
    private IntervalUnit _unit;
    private bool _useRange;
    private string _from = "08:00";
    private string _to = "18:00";
    private string _monthDay = "1";
    private DateTime? _startDate;
    private DateTime? _endDate;
    private bool _bell;
    private Reminder? _result;
    private string? _error;
    private IReadOnlyList<string> _preview = [];

    /// <param name="source">Rappel modifié ou dupliqué, null pour un nouveau rappel.</param>
    /// <param name="isNew">Copie d'un rappel existant, enregistrée comme un nouveau rappel.</param>
    public ReminderFormViewModel(Reminder? source, Func<DateTimeOffset> now, TimeZoneInfo zone, bool isNew = false)
    {
        IsNew = source is null || isNew;
        _source = source ?? new Reminder();
        _now = now;
        _zone = zone;
        _text = _source.Text;
        _bell = _source.Bell;
        _startDate = _source.StartDate?.ToDateTime(TimeOnly.MinValue);
        _endDate = _source.EndDate?.ToDateTime(TimeOnly.MinValue);
        Days = new ReadOnlyCollection<WeekdayChoice>(ReminderText.Week.Select(day => new WeekdayChoice(day, Refresh)).ToList());
        WorkdaysCommand = new RelayCommand(() =>
        {
            foreach (var day in Days)
                day.IsChecked = ReminderText.Workdays.Contains(day.Day);
        });
        _date = DateOnly.FromDateTime(ReminderText.Local(now(), zone)).ToDateTime(TimeOnly.MinValue);
        Load(_source.Rule);
        Refresh();
    }

    public static IReadOnlyList<ReminderChoice<ReminderRepeat>> RepeatChoices { get; } =
    [
        new(ReminderRepeat.Once, "Once"),
        new(ReminderRepeat.Interval, "Every X minutes or hours"),
        new(ReminderRepeat.Daily, "Every day"),
        new(ReminderRepeat.Weekly, "Certain days of the week"),
        new(ReminderRepeat.Monthly, "Every month"),
    ];

    public static IReadOnlyList<ReminderChoice<IntervalUnit>> UnitChoices { get; } =
    [
        new(IntervalUnit.Minutes, "minutes"),
        new(IntervalUnit.Hours, "hours"),
    ];

    /// <summary>Nouveau rappel ou copie, par opposition à la modification d'un rappel existant.</summary>
    public bool IsNew { get; }

    public string Text { get => _text; set => Set(ref _text, value); }

    public ReminderRepeat Repeat
    {
        get => _repeat;
        set
        {
            if (!Set(ref _repeat, value))
                return;
            OnPropertyChanged(nameof(IsOnce));
            OnPropertyChanged(nameof(IsInterval));
            OnPropertyChanged(nameof(IsWeekly));
            OnPropertyChanged(nameof(IsMonthly));
            OnPropertyChanged(nameof(HasTime));
        }
    }

    public bool IsOnce => Repeat == ReminderRepeat.Once;

    public bool IsInterval => Repeat == ReminderRepeat.Interval;

    public bool IsWeekly => Repeat == ReminderRepeat.Weekly;

    public bool IsMonthly => Repeat == ReminderRepeat.Monthly;

    /// <summary>Une heure à saisir : toutes les répétitions sauf l'intervalle.</summary>
    public bool HasTime => !IsInterval;

    /// <summary>Date du rappel unique.</summary>
    public DateTime? Date { get => _date; set => Set(ref _date, value); }

    public string Time { get => _time; set => Set(ref _time, value); }

    public string Count { get => _count; set => Set(ref _count, value); }

    public IntervalUnit Unit { get => _unit; set => Set(ref _unit, value); }

    /// <summary>Plage horaire de l'intervalle, en dehors de laquelle rien ne sonne.</summary>
    public bool UseRange { get => _useRange; set => Set(ref _useRange, value); }

    public string From { get => _from; set => Set(ref _from, value); }

    public string To { get => _to; set => Set(ref _to, value); }

    public IReadOnlyList<WeekdayChoice> Days { get; }

    /// <summary>Raccourci "Jours ouvrés" : du lundi au vendredi.</summary>
    public RelayCommand WorkdaysCommand { get; }

    public string MonthDay { get => _monthDay; set => Set(ref _monthDay, value); }

    public DateTime? StartDate { get => _startDate; set => Set(ref _startDate, value); }

    public DateTime? EndDate { get => _endDate; set => Set(ref _endDate, value); }

    public bool Bell { get => _bell; set => Set(ref _bell, value); }

    /// <summary>Erreur de saisie à corriger avant d'enregistrer, null si le formulaire est correct.</summary>
    public string? Error { get => _error; private set => SetField(ref _error, value); }

    public bool IsValid => Error is null;

    /// <summary>Trois prochaines échéances en clair.</summary>
    public IReadOnlyList<string> Preview { get => _preview; private set => SetField(ref _preview, value); }

    /// <summary>Rappel saisi (même identifiant que le rappel modifié), null si le formulaire n'est pas correct.</summary>
    public Reminder? Result => _result;

    private bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!SetField(ref field, value, name))
            return false;
        Refresh();
        return true;
    }

    private void Load(ReminderRule rule)
    {
        switch (rule)
        {
            case OnceRule once:
                _repeat = ReminderRepeat.Once;
                _date = once.Date.ToDateTime(TimeOnly.MinValue);
                _time = ReminderText.Input(once.Time);
                break;
            case IntervalRule interval:
                _repeat = ReminderRepeat.Interval;
                _count = interval.Count.ToString(CultureInfo.InvariantCulture);
                _unit = interval.Unit;
                if (interval.From is { } from && interval.To is { } to)
                    (_useRange, _from, _to) = (true, ReminderText.Input(from), ReminderText.Input(to));
                break;
            case DailyRule daily:
                _repeat = ReminderRepeat.Daily;
                _time = ReminderText.Input(daily.Time);
                break;
            case WeeklyRule weekly:
                _repeat = ReminderRepeat.Weekly;
                _time = ReminderText.Input(weekly.Time);
                foreach (var day in Days)
                    day.IsChecked = weekly.Days.Contains(day.Day);
                break;
            case MonthlyRule monthly:
                _repeat = ReminderRepeat.Monthly;
                _time = ReminderText.Input(monthly.Time);
                _monthDay = monthly.Day.ToString(CultureInfo.InvariantCulture);
                break;
        }
    }

    /// <summary>Règle saisie, ou l'erreur de saisie qui l'empêche.</summary>
    private (ReminderRule? Rule, string? Error) BuildRule()
    {
        var text = Localizer.Instance;
        var timeError = text["Enter a time such as 09:00."];
        var numberError = text["Enter a whole number."];
        TimeOnly time = default;
        if (HasTime && !ReminderText.TryParseTime(Time, out time))
            return (null, timeError);
        switch (Repeat)
        {
            case ReminderRepeat.Once:
                return Date is { } date ? (new OnceRule { Date = DateOnly.FromDateTime(date), Time = time }, null) : (null, text["Choose the date."]);
            case ReminderRepeat.Interval:
                if (!int.TryParse(Count, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
                    return (null, numberError);
                if (!UseRange)
                    return (new IntervalRule { Count = count, Unit = Unit }, null);
                return ReminderText.TryParseTime(From, out var from) && ReminderText.TryParseTime(To, out var to)
                    ? (new IntervalRule { Count = count, Unit = Unit, From = from, To = to }, null)
                    : (null, timeError);
            case ReminderRepeat.Weekly:
                return (new WeeklyRule { Days = Days.Where(day => day.IsChecked).Select(day => day.Day).ToArray(), Time = time }, null);
            case ReminderRepeat.Monthly:
                return int.TryParse(MonthDay, NumberStyles.Integer, CultureInfo.InvariantCulture, out var monthDay)
                    ? (new MonthlyRule { Day = monthDay, Time = time }, null)
                    : (null, numberError);
            default:
                return (new DailyRule { Time = time }, null);
        }
    }

    /// <summary>Recalcule le rappel saisi, l'erreur éventuelle et l'aperçu.</summary>
    private void Refresh()
    {
        var (rule, error) = BuildRule();
        _result = null;
        if (rule is not null)
        {
            var reminder = _source.Copy();
            reminder.Text = Text.Trim();
            reminder.Rule = rule;
            reminder.StartDate = StartDate is { } start ? DateOnly.FromDateTime(start) : null;
            reminder.EndDate = EndDate is { } end ? DateOnly.FromDateTime(end) : null;
            reminder.Bell = Bell;
            var now = _now();
            error = reminder.Validate(now, _zone);
            Preview = rule.Validate() is null
                ? reminder.Upcoming(now, _zone, PreviewCount).Select(at => ReminderText.Moment(at, _zone)).ToList()
                : [];
            if (error is null)
                _result = reminder;
        }
        else
        {
            Preview = [];
        }
        Error = error;
        OnPropertyChanged(nameof(IsValid));
    }
}
