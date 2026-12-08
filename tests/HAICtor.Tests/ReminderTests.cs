using HAICtor.Core.Localization;
using HAICtor.Core.Reminders;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.Sync;
using TestClock = HAICtor.Tests.ChatViewModelTests.TestClock;

namespace HAICtor.Tests;

/// <summary>
/// Rappels : échéances de chaque répétition, plage horaire, bornes, changement d'heure, rattrapage d'un rappel
/// manqué, report, fichier, formulaire et liste. Heure de Paris, textes en français.
/// </summary>
public sealed class ReminderTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time");

    private static readonly TimeOnly Nine = new(9, 0);

    private static DateTimeOffset Paris(int year, int month, int day, int hour, int minute = 0) =>
        ReminderRule.ToInstant(new DateTime(year, month, day, hour, minute, 0), Zone);

    private static string Local(DateTimeOffset at) => ReminderText.Local(at, Zone).ToString("yyyy-MM-dd HH:mm");

    private static string[] Upcoming(ReminderRule rule, DateTimeOffset after, int count = 3) =>
        [.. new Reminder { Rule = rule }.Upcoming(after, Zone, count).Select(Local)];

    private static void French(Action test)
    {
        Localizer.Instance.SetLanguage(LanguageChoice.French);
        try
        {
            test();
        }
        finally
        {
            Localizer.Instance.SetLanguage(LanguageChoice.English);
        }
    }

    [Fact]
    public void Each_repeat_mode_gives_its_next_occurrences_and_describes_itself_in_french() => French(() =>
    {
        var tuesday = Paris(2026, 11, 17, 10, 7);

        var once = new OnceRule { Date = new DateOnly(2026, 11, 20), Time = new TimeOnly(14, 30) };
        Assert.Equal(["2026-11-20 14:30"], Upcoming(once, tuesday));
        Assert.Empty(Upcoming(once, Paris(2026, 11, 20, 14, 30)));
        Assert.Equal("Une fois, le vendredi 20 novembre 2026 à 14 h 30", once.Describe());

        var daily = new DailyRule { Time = Nine };
        Assert.Equal(["2026-11-18 09:00", "2026-11-19 09:00", "2026-11-20 09:00"], Upcoming(daily, tuesday));
        Assert.Equal("Tous les jours à 9 h 00", daily.Describe());

        var weekly = new WeeklyRule { Days = [DayOfWeek.Friday, DayOfWeek.Monday, DayOfWeek.Wednesday], Time = Nine };
        Assert.Equal(["2026-11-18 09:00", "2026-11-20 09:00", "2026-11-23 09:00"], Upcoming(weekly, tuesday));
        Assert.Equal("Chaque lundi, mercredi et vendredi à 9 h 00", weekly.Describe());
        Assert.Equal("Tous les jours ouvrés à 9 h 00", (weekly with { Days = ReminderText.Workdays }).Describe());
        Assert.Equal("Tous les jours à 9 h 00", (weekly with { Days = ReminderText.Week }).Describe());

        var monthly = new MonthlyRule { Day = 15, Time = new TimeOnly(8, 0) };
        Assert.Equal(["2026-12-15 08:00", "2027-01-15 08:00", "2027-02-15 08:00"], Upcoming(monthly, tuesday));
        Assert.Equal("Tous les mois le 15 à 8 h 00", monthly.Describe());
        Assert.Equal("Tous les mois le 1er à 8 h 00", (monthly with { Day = 1 }).Describe());

        var halfHour = new IntervalRule { Count = 30, Unit = IntervalUnit.Minutes };
        Assert.Equal(["2026-11-17 10:30", "2026-11-17 11:00", "2026-11-17 11:30"], Upcoming(halfHour, tuesday));
        Assert.Equal("Toutes les 30 minutes", halfHour.Describe());
        // Compté depuis minuit chaque jour : 0 h, 7 h, 14 h, 21 h, puis 0 h le lendemain.
        var sevenHours = new IntervalRule { Count = 7, Unit = IntervalUnit.Hours };
        Assert.Equal(["2026-11-18 00:00", "2026-11-18 07:00", "2026-11-18 14:00"], Upcoming(sevenHours, Paris(2026, 11, 17, 22)));
        Assert.Equal("Toutes les 7 heures", sevenHours.Describe());
        Assert.Equal("Toutes les heures", (sevenHours with { Count = 1 }).Describe());
        Assert.Equal("Toutes les minutes", (halfHour with { Count = 1 }).Describe());
    });

    [Fact]
    public void Time_range_bounds_are_included_and_may_cross_midnight() => French(() =>
    {
        var office = new IntervalRule { Count = 2, Unit = IntervalUnit.Hours, From = new TimeOnly(8, 0), To = new TimeOnly(18, 0) };
        Assert.Equal(["2026-11-17 18:00", "2026-11-18 08:00", "2026-11-18 10:00"], Upcoming(office, Paris(2026, 11, 17, 17, 30)));
        Assert.Equal("Toutes les 2 heures, de 8 h 00 à 18 h 00", office.Describe());

        var night = new IntervalRule { Count = 1, Unit = IntervalUnit.Hours, From = new TimeOnly(22, 0), To = new TimeOnly(1, 0) };
        Assert.Equal(["2026-11-18 00:00", "2026-11-18 01:00", "2026-11-18 22:00"], Upcoming(night, Paris(2026, 11, 17, 23, 30)));

        Assert.Equal("La plage horaire ne peut pas commencer et finir à la même heure.", (office with { To = office.From }).Validate());
        Assert.Equal("L'intervalle vaut au moins 1.", (office with { Count = 0 }).Validate());
        Assert.Equal("L'intervalle ne peut pas dépasser 24 heures.", (office with { Count = 25 }).Validate());
    });

    [Fact]
    public void Missing_day_of_the_month_rings_on_the_last_day() => French(() =>
    {
        var last = new MonthlyRule { Day = 31, Time = Nine };
        Assert.Equal(["2027-02-28 09:00", "2027-03-31 09:00", "2027-04-30 09:00"], Upcoming(last, Paris(2027, 1, 31, 10)));
        Assert.Equal(["2028-02-29 09:00"], Upcoming(last, Paris(2028, 2, 1, 0), 1));
        Assert.Equal("Tous les mois le 31 à 9 h 00 (ou le dernier jour du mois)", last.Describe());
        Assert.Equal("Le jour du mois va de 1 à 31.", (last with { Day = 32 }).Validate());
    });

    [Fact]
    public void Date_bounds_limit_the_occurrences_and_the_form_errors_are_in_french() => French(() =>
    {
        var now = Paris(2026, 11, 17, 10);
        var reminder = new Reminder
        {
            Text = "Sauvegarde",
            Rule = new DailyRule { Time = Nine },
            StartDate = new DateOnly(2026, 12, 1),
            EndDate = new DateOnly(2026, 12, 2),
        };
        Assert.Equal(["2026-12-01 09:00", "2026-12-02 09:00"], reminder.Upcoming(now, Zone, 3).Select(Local));
        Assert.Equal("Tous les jours à 9 h 00, à partir du mardi 1 décembre 2026, jusqu'au mercredi 2 décembre 2026", reminder.Describe());
        Assert.Null(reminder.Validate(now, Zone));

        reminder.EndDate = new DateOnly(2026, 11, 30);
        Assert.Equal("La date de fin est avant la date de début.", reminder.Validate(now, Zone));
        reminder.StartDate = null;
        reminder.EndDate = new DateOnly(2026, 11, 16);
        Assert.Equal("Ce rappel ne sonnerait jamais.", reminder.Validate(now, Zone));
        reminder.Text = " ";
        Assert.Equal("Saisissez le texte du rappel.", reminder.Validate(now, Zone));
        Assert.Equal("Cochez au moins un jour.", new WeeklyRule { Time = Nine }.Validate());
    });

    [Fact]
    public void Daylight_saving_keeps_the_local_time_skips_the_missing_hour_and_rings_once_in_the_repeated_one()
    {
        // Passage à l'heure d'été le 29 mars 2026 : 2 h 30 n'existe pas, le rappel sonne à 3 h 30.
        var night = new DailyRule { Time = new TimeOnly(2, 30) };
        Assert.Equal(["2026-03-29 03:30", "2026-03-30 02:30"], Upcoming(night, Paris(2026, 3, 28, 12), 2));
        var nine = new Reminder { Rule = new DailyRule { Time = Nine } }.Upcoming(Paris(2026, 3, 28, 0), Zone, 2);
        Assert.Equal([new DateTimeOffset(2026, 3, 28, 8, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 29, 7, 0, 0, TimeSpan.Zero)], nine);

        // Retour à l'heure d'hiver le 25 octobre 2026 : 2 h 30 est vécue deux fois, le rappel sonne la première.
        var autumn = new Reminder { Rule = night }.Upcoming(Paris(2026, 10, 24, 12), Zone, 2);
        Assert.Equal([new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 26, 1, 30, 0, TimeSpan.Zero)], autumn);
        var hourly = new Reminder { Rule = new IntervalRule { Count = 1, Unit = IntervalUnit.Hours } }.Upcoming(Paris(2026, 10, 25, 1, 30), Zone, 3);
        Assert.Equal(
            [new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 25, 2, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 25, 3, 0, 0, TimeSpan.Zero)],
            hourly);
    }

    private static (ReminderScheduler Scheduler, List<ReminderAlert> Rang) Start(ReminderStore store, TestClock clock)
    {
        var scheduler = new ReminderScheduler(store, clock, Zone);
        var rang = new List<ReminderAlert>();
        scheduler.Rang += (_, alert) => rang.Add(alert);
        scheduler.Start();
        return (scheduler, rang);
    }

    [Fact]
    public void Scheduler_rings_on_time_with_a_single_timer_then_moves_to_the_next_occurrence() => French(() =>
    {
        using var temp = new TempDirectory();
        var store = new ReminderStore(new AppPaths(temp.Path).RemindersFile);
        var clock = new TestClock(Paris(2026, 11, 16, 8, 59));
        var (scheduler, rang) = Start(store, clock);
        Assert.Equal(0, clock.TimerCount);
        scheduler.Add(new Reminder { Text = "Relever le courrier", Rule = new DailyRule { Time = Nine } });
        scheduler.Add(new Reminder { Text = "Réunion", Rule = new DailyRule { Time = new TimeOnly(14, 0) } });
        Assert.Equal(1, clock.TimerCount);
        Assert.Equal("Relever le courrier", scheduler.Next!.Text);

        clock.Advance(TimeSpan.FromMinutes(1));
        var alert = Assert.Single(rang);
        Assert.Same(alert, Assert.Single(scheduler.Alerts));
        Assert.False(alert.Missed);
        Assert.Equal("9 h 00", alert.When);
        Assert.Equal("Rappel de 9 h 00", alert.Notification.Title);
        Assert.Equal("Relever le courrier", alert.Notification.Message);
        Assert.Equal("2026-11-17 09:00", Local(alert.Reminder.NextDue!.Value));
        Assert.Equal("Réunion", scheduler.Next!.Text);
        Assert.Equal(1, clock.TimerCount);

        scheduler.Done(alert);
        Assert.Empty(scheduler.Alerts);
        Assert.True(alert.Reminder.Active);
        Assert.Null(alert.Reminder.Pending);
        scheduler.Dispose();
        Assert.Equal(0, clock.TimerCount);
    });

    [Fact]
    public void Startup_drops_missed_and_unacknowledged_reminders_and_keeps_a_future_snooze() => French(() =>
    {
        using var temp = new TempDirectory();
        var store = new ReminderStore(new AppPaths(temp.Path).RemindersFile);
        var clock = new TestClock(Paris(2026, 11, 16, 8, 0));
        var (first, _) = Start(store, clock);
        first.Add(new Reminder { Text = "Tous les jours", Rule = new DailyRule { Time = Nine } });
        first.Add(new Reminder { Text = "Une fois", Rule = new OnceRule { Date = new DateOnly(2026, 11, 16), Time = new TimeOnly(10, 0) } });
        first.Add(new Reminder { Text = "Toutes les 5 minutes", Rule = new IntervalRule { Count = 5 } });
        first.Dispose();

        // HAICtor fermé trois jours : rien ne sonne au démarrage, chaque rappel repart de sa prochaine échéance.
        clock.Advance(TimeSpan.FromDays(3) + TimeSpan.FromHours(3));
        var (second, rang) = Start(store, clock);
        Assert.Empty(rang);
        Assert.Empty(second.Alerts);
        var reminders = second.Reminders.ToDictionary(reminder => reminder.Text);
        Assert.Equal("2026-11-20 09:00", Local(reminders["Tous les jours"].NextDue!.Value));
        Assert.Equal("2026-11-19 11:05", Local(reminders["Toutes les 5 minutes"].NextDue!.Value));
        Assert.False(reminders["Une fois"].Active);
        Assert.False(store.Load().Single(reminder => reminder.Text == "Une fois").Active);

        // Un rappel qui sonne, puis un autre reporté au-delà du redémarrage.
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal("Toutes les 5 minutes", Assert.Single(rang).Text);
        second.Remove(reminders["Toutes les 5 minutes"]);
        second.Add(new Reminder { Text = "Pause", Rule = new DailyRule { Time = new TimeOnly(11, 6) } });
        clock.Advance(TimeSpan.FromMinutes(1));
        second.Snooze(rang[^1], TimeSpan.FromMinutes(30));
        second.Add(new Reminder { Text = "Café", Rule = new DailyRule { Time = new TimeOnly(11, 7) } });
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("Café", Assert.Single(second.Alerts).Text);
        second.Dispose();

        // Redémarrage : le rappel non acquitté ne ressonne pas, le report à venir sonne à son heure.
        var (third, again) = Start(store, clock);
        Assert.Empty(again);
        Assert.Null(third.Reminders.Single(reminder => reminder.Text == "Café").Pending);
        clock.Advance(TimeSpan.FromMinutes(29));
        Assert.Equal("Pause", Assert.Single(again).Text);
        third.Dispose();
    });

    [Fact]
    public void Snooze_rings_again_after_the_delay_and_disable_stops_the_reminder() => French(() =>
    {
        using var temp = new TempDirectory();
        var store = new ReminderStore(new AppPaths(temp.Path).RemindersFile);
        var clock = new TestClock(Paris(2026, 11, 16, 8, 59));
        var (scheduler, rang) = Start(store, clock);
        scheduler.Add(new Reminder { Text = "Pause", Rule = new DailyRule { Time = Nine } });
        clock.Advance(TimeSpan.FromMinutes(1));

        scheduler.Snooze(rang[0], TimeSpan.FromMinutes(15));
        Assert.Empty(scheduler.Alerts);
        clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Single(rang);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(2, rang.Count);
        Assert.False(rang[1].Missed);
        Assert.Equal("9 h 00", rang[1].When);

        // Veille du PC pendant un report : au réveil, la minuterie (au plus une heure) le fait sonner comme manqué.
        scheduler.Snooze(rang[1], TimeSpan.FromMinutes(5));
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(3, rang.Count);
        Assert.True(rang[2].Missed);
        Assert.Equal("prévu à 9 h 00", rang[2].When);

        scheduler.SetActive(rang[2].Reminder, false);
        Assert.Empty(scheduler.Alerts);
        Assert.Null(scheduler.Next);
        Assert.Equal(0, clock.TimerCount);
        Assert.False(store.Load().Single().Active);
        scheduler.Dispose();
    });

    [Fact]
    public void Reminders_file_is_written_atomically_and_stays_out_of_the_synchronization()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var store = new ReminderStore(paths.RemindersFile);
        Assert.Empty(store.Load());
        var rules = new ReminderRule[]
        {
            new OnceRule { Date = new DateOnly(2026, 12, 24), Time = new TimeOnly(18, 0) },
            new IntervalRule { Count = 2, Unit = IntervalUnit.Hours, From = new TimeOnly(8, 0), To = new TimeOnly(18, 0) },
            new WeeklyRule { Days = [DayOfWeek.Monday, DayOfWeek.Thursday], Time = Nine },
            new MonthlyRule { Day = 31, Time = Nine },
        };
        var saved = rules.Select(rule => new Reminder { Text = "Ligne 1\nLigne 2", Rule = rule, Bell = false, EndDate = new DateOnly(2027, 1, 1) }).ToList();
        store.Save(saved);

        Assert.Equal(Path.Combine(temp.Path, "reminders.json"), paths.RemindersFile);
        Assert.False(File.Exists(paths.RemindersFile + ".tmp"));
        var json = File.ReadAllText(paths.RemindersFile);
        Assert.Contains("\"kind\": \"weekly\"", json);
        var loaded = store.Load();
        Assert.Equal(saved.Select(reminder => reminder.Rule.Describe()), loaded.Select(reminder => reminder.Rule.Describe()));
        Assert.Equal(["monday", "thursday"], ((WeeklyRule)loaded[2].Rule).Days.Select(day => day.ToString().ToLowerInvariant()));
        Assert.All(loaded, reminder => Assert.False(reminder.Bell));
        Assert.Equal("Ligne 1\nLigne 2", loaded[0].Text);

        // Synchronisé dans son propre fichier du dépôt, jamais dans les réglages partagés.
        Assert.True(ConfigSelection.IsSyncedKey("haictor/reminders.json"));
        Assert.DoesNotContain("reminder", System.Text.Encoding.UTF8.GetString(SharedAppSettings.Export(new AppSettings())), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Form_checks_each_input_and_previews_the_next_three_occurrences() => French(() =>
    {
        var now = Paris(2026, 11, 17, 10);
        var form = new ReminderFormViewModel(null, () => now, Zone);
        Assert.Equal(ReminderRepeat.Daily, form.Repeat);
        Assert.Equal("09:00", form.Time);
        Assert.False(form.IsValid);
        Assert.Equal("Saisissez le texte du rappel.", form.Error);
        Assert.Equal(
            ["mercredi 18 novembre 2026 à 9 h 00", "jeudi 19 novembre 2026 à 9 h 00", "vendredi 20 novembre 2026 à 9 h 00"],
            form.Preview);

        form.Text = "  Faire le point  ";
        Assert.True(form.IsValid);
        Assert.Equal("Faire le point", form.Result!.Text);
        form.Time = "25:00";
        Assert.Equal("Saisissez une heure comme 09:00.", form.Error);
        Assert.Empty(form.Preview);
        form.Time = "8 h 15";

        form.Repeat = ReminderRepeat.Weekly;
        Assert.Equal("Cochez au moins un jour.", form.Error);
        form.WorkdaysCommand.Execute(null);
        Assert.True(form.IsValid);
        Assert.Equal("Tous les jours ouvrés à 8 h 15", form.Result!.Rule.Describe());

        form.Repeat = ReminderRepeat.Interval;
        Assert.False(form.HasTime);
        form.UseRange = true;
        form.To = "08:00";
        Assert.Equal("La plage horaire ne peut pas commencer et finir à la même heure.", form.Error);
        form.To = "18:00";
        form.Count = "abc";
        Assert.Equal("Saisissez un nombre entier.", form.Error);
        form.Count = "45";
        // Compté depuis le début de la plage : 8 h 00, 8 h 45, 9 h 30, 10 h 15...
        Assert.Equal(["mardi 17 novembre 2026 à 10 h 15", "mardi 17 novembre 2026 à 11 h 00", "mardi 17 novembre 2026 à 11 h 45"], form.Preview);

        form.Repeat = ReminderRepeat.Once;
        form.Date = new DateTime(2026, 11, 16);
        Assert.Equal("Ce rappel ne sonnerait jamais.", form.Error);
        form.Date = null;
        Assert.Equal("Choisissez la date.", form.Error);

        // Modification : le formulaire reprend le rappel existant, même identifiant.
        var source = new Reminder { Text = "Paie", Rule = new MonthlyRule { Day = 31, Time = new TimeOnly(7, 30) }, Bell = false };
        var edit = new ReminderFormViewModel(source, () => now, Zone);
        Assert.Equal((ReminderRepeat.Monthly, "31", "07:30", false), (edit.Repeat, edit.MonthDay, edit.Time, edit.Bell));
        Assert.Equal(source.Id, edit.Result!.Id);
        Assert.Equal("lundi 30 novembre 2026 à 7 h 30", edit.Preview[0]);
    });

    [Fact]
    public void List_adds_edits_duplicates_and_deletes_after_confirmation() => French(() =>
    {
        using var temp = new TempDirectory();
        var store = new ReminderStore(new AppPaths(temp.Path).RemindersFile);
        var clock = new TestClock(Paris(2026, 11, 17, 10));
        using var scheduler = new ReminderScheduler(store, clock, Zone);
        var dialogs = new ScriptedDialogs();
        var texts = new Queue<string?>(["Arroser", "Arroser les plantes", "Copie", null]);
        using var list = new RemindersViewModel(scheduler, form =>
        {
            if (texts.Dequeue() is not { } text)
                return false;
            form.Text = text;
            return true;
        }, dialogs);
        Assert.True(list.IsEmpty);

        list.AddCommand.Execute(null);
        var row = Assert.Single(list.Rows);
        Assert.Same(row, list.Selected);
        Assert.Equal(("Arroser", "Tous les jours à 9 h 00", "mercredi 18 novembre 2026 à 9 h 00"), (row.Text, row.Repeat, row.Next));

        list.EditCommand.Execute(null);
        Assert.Equal("Arroser les plantes", Assert.Single(list.Rows).Text);
        list.DuplicateCommand.Execute(null);
        Assert.Equal(["Arroser les plantes", "Copie"], list.Rows.Select(r => r.Text));
        Assert.NotEqual(list.Rows[0].Reminder.Id, list.Rows[1].Reminder.Id);
        list.EditCommand.Execute(null);
        Assert.Equal("Copie", list.Rows[1].Text);

        list.Rows[1].IsActive = false;
        Assert.Equal("Aucune", list.Rows[1].Next);
        Assert.False(store.Load()[1].Active);

        dialogs.Answers.Enqueue(false);
        dialogs.Answers.Enqueue(true);
        list.DeleteCommand.Execute(null);
        Assert.Equal(2, list.Rows.Count);
        list.Selected = list.Rows[1];
        list.DeleteCommand.Execute(null);
        Assert.Equal("Supprimer le rappel \"Copie\" ?", dialogs.Questions[^1]);
        Assert.Equal(["Arroser les plantes"], store.Load().Select(reminder => reminder.Text));
    });
}
