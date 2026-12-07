using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using HAICtor.Core.Localization;
using HAICtor.Core.Notifications;
using HAICtor.Core.Reminders;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Dialogs;
using HAICtor.Reminders;
using HAICtor.Settings;
using HAICtor.Theming;
using TestClock = HAICtor.Tests.ChatViewModelTests.TestClock;

namespace HAICtor.Tests;

/// <summary>
/// Rendu hors écran du bandeau des rappels, du formulaire et de l'onglet Rappels, en thème sombre et clair et en
/// français. Aucune fenêtre affichée, aucun son joué.
/// </summary>
public sealed class ReminderRenderTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time");

    private static DateTimeOffset Paris(int hour, int minute) =>
        ReminderRule.ToInstant(new DateTime(2026, 11, 16, hour, minute, 0), Zone);

    /// <summary>Son de cloche compté, jamais joué.</summary>
    private sealed class SilentBell : IBellSound
    {
        public int Count { get; private set; }

        public void Play() => Count++;
    }

    /// <summary>Test dans le thème et en français, puis retour au thème clair et à l'anglais.</summary>
    private static void InTheme(ThemeChoice choice, Action test) => UiThread.Run(() =>
    {
        Localizer.Instance.SetLanguage(LanguageChoice.French);
        using var theme = new ThemeManager(UiThread.Application);
        theme.Apply(choice);
        try
        {
            test();
        }
        finally
        {
            theme.Apply(ThemeChoice.Light);
            Localizer.Instance.SetLanguage(LanguageChoice.English);
        }
    });

    private static Border Host(UIElement child)
    {
        var host = new Border { Child = child };
        host.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
        host.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        return host;
    }

    private static string Capture(TempDirectory temp, string name, ThemeChoice choice) =>
        Path.Combine(Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path, $"{name}_{choice.ToString().ToLowerInvariant()}.png");

    private static T Find<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject =>
        ChatViewRenderTests.Descendants<T>(root).First(match);

    /// <summary>Élément affiché dans le rendu hors écran : lui et ses parents visibles (IsVisible reste faux sans fenêtre).</summary>
    private static bool Shown(UIElement element)
    {
        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: not Visibility.Visible })
                return false;
        }
        return true;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    /// <summary>Deux rappels en retard (au réveil du PC) : à l'heure (1 min) et manqué, avec et sans cloche.</summary>
    private static ReminderStore StoreWithDueReminders(TempDirectory temp)
    {
        var store = new ReminderStore(new AppPaths(temp.Path).RemindersFile);
        store.Save(
        [
            new Reminder { Text = "Relever le courrier", Rule = new DailyRule { Time = new TimeOnly(9, 0) }, NextDue = Paris(9, 0) },
            new Reminder
            {
                Text = "Appeler le fournisseur pour la livraison des lames\nNuméro dans le dossier de l'affaire",
                Rule = new OnceRule { Date = new DateOnly(2026, 11, 16), Time = new TimeOnly(7, 30) },
                NextDue = Paris(7, 30),
                Bell = false,
            },
        ]);
        return store;
    }

    [Theory]
    [InlineData(ThemeChoice.Dark)]
    [InlineData(ThemeChoice.Light)]
    public void Banner_StacksRingingReminders_ThenEachActionRemovesItsOwn(ThemeChoice choice)
    {
        using var temp = new TempDirectory();
        var png = Capture(temp, "reminder_banner", choice);
        InTheme(choice, () =>
        {
            using var scheduler = new ReminderScheduler(StoreWithDueReminders(temp), new TestClock(Paris(9, 1)), Zone);
            var window = new Window();
            var notified = new List<WaitingAlert>();
            var bell = new SilentBell();
            using var ringer = new ReminderRinger(scheduler, window, notified.Add, bell);
            scheduler.Check();
            Assert.Equal(["Rappel de 9 h 00", "Rappel, prévu à 7 h 30"], notified.Select(alert => alert.Title));
            Assert.Equal("Relever le courrier", notified[0].Message);
            Assert.Equal(1, bell.Count);

            var banner = new ReminderBanner { Scheduler = scheduler };
            var host = Host(banner);
            var bitmap = UiThread.Render(host, 1100, 220, png);

            var bars = Enumerable.Range(0, 2).Select(index => banner.Alerts.ItemContainerGenerator.ContainerFromIndex(index)).ToList();
            Assert.DoesNotContain(null, bars);
            var luminance = UiThread.Luminance(bitmap, 4, 4);
            Assert.True(choice == ThemeChoice.Dark ? luminance < 80 : luminance > 200, $"fond du bandeau : {luminance}");
            Assert.Contains(ChatViewRenderTests.Descendants<TextBlock>(banner), text => text.Text == "Rappeler dans");
            Assert.Contains(ChatViewRenderTests.Descendants<TextBlock>(banner), text => text.Text == "Rappel, prévu à 7 h 30");

            Click(Find<Button>(bars[0], button => Equals(button.Content, "C'est fait")));
            Assert.Equal("Appeler le fournisseur pour la livraison des lames\nNuméro dans le dossier de l'affaire", Assert.Single(scheduler.Alerts).Text);
            Click(Find<Button>(banner, button => Equals(button.Content, "15 min")));
            Assert.Empty(scheduler.Alerts);
            Assert.Equal(Paris(9, 16), scheduler.Reminders[1].SnoozedUntil);
            window.Close();
        });
    }

    [Theory]
    [InlineData(ThemeChoice.Dark)]
    [InlineData(ThemeChoice.Light)]
    public void Form_SaveIsEnabledOnlyWhenTheInputIsValid(ThemeChoice choice)
    {
        using var temp = new TempDirectory();
        var png = Capture(temp, "reminder_form", choice);
        InTheme(choice, () =>
        {
            var model = new ReminderFormViewModel(null, () => Paris(10, 0), Zone);
            var dialog = ReminderFormView.CreateDialog(model, model.IsNew);
            Assert.Equal("Nouveau rappel", dialog.Title);
            var layout = (FrameworkElement)dialog.Content;
            dialog.Content = null;
            var host = Host(layout);
            var save = Find<Button>(host, button => Equals(button.Content, "Enregistrer"));
            Assert.False(save.IsEnabled);

            model.Text = "Point hebdomadaire\nPréparer les chiffres";
            model.Repeat = ReminderRepeat.Weekly;
            model.WorkdaysCommand.Execute(null);
            Assert.True(save.IsEnabled);
            var bitmap = UiThread.Render(host, 600, 760, png);

            var luminance = UiThread.Luminance(bitmap, 590, 750);
            Assert.True(choice == ThemeChoice.Dark ? luminance < 80 : luminance > 200, $"fond du formulaire : {luminance}");
            var days = ChatViewRenderTests.Descendants<CheckBox>(host).Where(Shown).Select(box => (string)box.Content).ToList();
            Assert.Equal(["lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi", "dimanche", "Son de cloche"], days);
            Assert.Contains(ChatViewRenderTests.Descendants<TextBlock>(host), text => text.Text == "mardi 17 novembre 2026 à 9 h 00");

            model.Time = "9 h 75";
            Assert.False(save.IsEnabled);
            Assert.Contains(ChatViewRenderTests.Descendants<TextBlock>(host), text => text.Text == "Saisissez une heure comme 09:00." && Shown(text));
            dialog.Close();
        });
    }

    [Fact]
    public void Settings_OpenOnTheRemindersTab_WithTheList()
    {
        using var temp = new TempDirectory();
        var png = Capture(temp, "reminder_settings", ThemeChoice.Dark);
        InTheme(ThemeChoice.Dark, () =>
        {
            using var scheduler = new ReminderScheduler(StoreWithDueReminders(temp), new TestClock(Paris(8, 0)), Zone);
            using var reminders = new RemindersViewModel(scheduler, _ => false, new ScriptedDialogs());
            var content = new SettingsContent(new AppSettings(), new StartupRegistration(@"Software\HAICtor.Tests"), null, reminders);
            var tabs = Assert.IsType<TabControl>(content.CreateContent(showReminders: true));
            Assert.Equal(["Général", "Rappels"], tabs.Items.Cast<TabItem>().Select(tab => (string)tab.Header));
            Assert.Equal(1, tabs.SelectedIndex);
            var host = Host(tabs);
            UiThread.Render(host, 760, 420, png);

            Assert.Contains(ChatViewRenderTests.Descendants<TextBlock>(host), text => text.Text == "Appeler le fournisseur pour la livraison des lames");
            Assert.Contains(ChatViewRenderTests.Descendants<TextBlock>(host), text => text.Text == "Tous les jours à 9 h 00");
            var edit = Find<Button>(host, button => Equals(button.Content, "Modifier"));
            Assert.False(edit.IsEnabled);
            reminders.Selected = reminders.Rows[0];
            Assert.True(edit.IsEnabled);
        });
    }

    [Fact]
    public void Settings_EmptyReminderList_KeepsColumnHeadersAtTheTop()
    {
        using var temp = new TempDirectory();
        var png = Capture(temp, "reminder_settings_empty", ThemeChoice.Dark);
        InTheme(ThemeChoice.Dark, () =>
        {
            var store = new ReminderStore(new AppPaths(temp.Path).RemindersFile);
            using var scheduler = new ReminderScheduler(store, new TestClock(Paris(8, 0)), Zone);
            using var reminders = new RemindersViewModel(scheduler, _ => false, new ScriptedDialogs());
            var content = new SettingsContent(new AppSettings(), new StartupRegistration(@"Software\HAICtor.Tests"), null, reminders);
            var host = Host(content.CreateContent(showReminders: true));
            UiThread.Render(host, 760, 720, png);

            var add = Find<Button>(host, button => Equals(button.Content, "Ajouter"));
            var headers = Find<GridViewHeaderRowPresenter>(host, _ => true);
            var gap = headers.TranslatePoint(new Point(0, 0), host).Y - add.TranslatePoint(new Point(0, add.ActualHeight), host).Y;
            Assert.InRange(gap, 0, 30);
            var list = Find<ListView>(host, _ => true);
            Assert.InRange(list.TranslatePoint(new Point(0, list.ActualHeight), host).Y, 700, 720);
        });
    }

    [Theory]
    [InlineData("bell")]
    [InlineData("dictation-start")]
    [InlineData("dictation-stop")]
    [InlineData("dictation-fail")]
    public void Sounds_are_embedded_wave_files(string name)
    {
        using var stream = HAICtor.Audio.EmbeddedSound.Open(name);
        var header = new byte[12];
        stream.ReadExactly(header);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(header, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(header, 8, 4));
        Assert.InRange(stream.Length, 5_000, 200_000);
    }
}
