using System.Collections.ObjectModel;
using HAICtor.Core.Localization;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Reminders;

/// <summary>Ligne de la liste des rappels : texte, répétition en clair, prochaine échéance, case Actif.</summary>
public sealed class ReminderRow(Reminder reminder, ReminderScheduler scheduler) : ObservableObject
{
    public Reminder Reminder => reminder;

    /// <summary>Texte sur une ligne (la première du rappel).</summary>
    public string Text => reminder.FirstLine;

    public string Repeat => reminder.Describe();

    /// <summary>Prochaine échéance en clair, ou "Aucune".</summary>
    public string Next => reminder.Due is { } due ? ReminderText.Moment(due, scheduler.Zone) : Localizer.Instance["None"];

    public bool IsActive
    {
        get => reminder.Active;
        set
        {
            if (value != reminder.Active)
                scheduler.SetActive(reminder, value);
        }
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Next));
        OnPropertyChanged(nameof(IsActive));
    }
}

/// <summary>
/// Section Rappels des Paramètres : liste des rappels et boutons Ajouter, Modifier, Dupliquer, Supprimer.
/// Chaque changement est enregistré aussitôt. Le formulaire et la confirmation passent par l'interface.
/// </summary>
public sealed class RemindersViewModel : ObservableObject, IDisposable
{
    private readonly ReminderScheduler _scheduler;
    private readonly Func<ReminderFormViewModel, bool> _edit;
    private readonly IDialogs _dialogs;
    private ReminderRow? _selected;

    /// <param name="edit">Affiche le formulaire, vrai si l'utilisateur enregistre.</param>
    public RemindersViewModel(ReminderScheduler scheduler, Func<ReminderFormViewModel, bool> edit, IDialogs dialogs)
    {
        _scheduler = scheduler;
        _edit = edit;
        _dialogs = dialogs;
        _scheduler.Changed += OnSchedulerChanged;
        AddCommand = new RelayCommand(Add);
        EditCommand = new RelayCommand(() => Edit(duplicate: false));
        DuplicateCommand = new RelayCommand(() => Edit(duplicate: true));
        DeleteCommand = new RelayCommand(Delete);
        Reload();
    }

    public ObservableCollection<ReminderRow> Rows { get; } = [];

    public ReminderRow? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
                OnPropertyChanged(nameof(HasSelection));
        }
    }

    public bool HasSelection => Selected is not null;

    public bool IsEmpty => Rows.Count == 0;

    public RelayCommand AddCommand { get; }

    public RelayCommand EditCommand { get; }

    public RelayCommand DuplicateCommand { get; }

    public RelayCommand DeleteCommand { get; }

    /// <summary>Prochaines échéances et cases Actif relues (rappel qui a sonné, désactivé depuis le bandeau).</summary>
    private void OnSchedulerChanged(object? sender, EventArgs e)
    {
        foreach (var row in Rows)
            row.Refresh();
    }

    /// <summary>Section fermée : plus suivie.</summary>
    public void Dispose() => _scheduler.Changed -= OnSchedulerChanged;

    private void Add() => Create(null);

    /// <summary>Nouveau rappel, vide ou copie active du rappel sélectionné sous un autre identifiant.</summary>
    private void Create(Reminder? model)
    {
        var form = new ReminderFormViewModel(model, () => _scheduler.Now, _scheduler.Zone, isNew: true);
        if (_edit(form) && form.Result is { } reminder)
        {
            _scheduler.Add(reminder);
            Reload(reminder);
        }
    }

    private void Edit(bool duplicate)
    {
        if (Selected?.Reminder is not { } source)
            return;
        if (duplicate)
        {
            var copy = source.Copy();
            copy.Id = Guid.NewGuid();
            copy.Active = true;
            Create(copy);
            return;
        }
        var form = new ReminderFormViewModel(source, () => _scheduler.Now, _scheduler.Zone);
        if (_edit(form) && form.Result is { } reminder)
        {
            _scheduler.Replace(source, reminder);
            Reload(reminder);
        }
    }

    private void Delete()
    {
        if (Selected?.Reminder is not { } reminder
            || !_dialogs.Confirm(Localizer.Instance["Delete"], Localizer.Instance.Format("Delete the reminder \"{0}\"?", Selected.Text)))
            return;
        _scheduler.Remove(reminder);
        Reload();
    }

    private void Reload(Reminder? select = null)
    {
        Rows.Clear();
        foreach (var reminder in _scheduler.Reminders)
            Rows.Add(new ReminderRow(reminder, _scheduler));
        Selected = Rows.FirstOrDefault(row => row.Reminder == select);
        OnPropertyChanged(nameof(IsEmpty));
    }
}
