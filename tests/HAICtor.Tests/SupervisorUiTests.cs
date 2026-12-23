using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.Activity;
using HAICtor.Core.Localization;
using HAICtor.Core.Providers.Codex;
using HAICtor.Core.Settings;
using HAICtor.Core.Speech;
using HAICtor.Core.Storage;
using HAICtor.Core.Supervision;
using HAICtor.Dialogs;
using HAICtor.Panels;
using HAICtor.Settings;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>Superviseur vocal dans l'interface : réglages, annonces dérivées du niveau, panneau du tableau de bord.</summary>
public sealed class SupervisorUiTests
{
    [Fact]
    public void Supervisor_is_off_by_default_and_its_settings_are_saved()
    {
        using var temp = new TempDirectory();
        UiThread.Run(() =>
        {
            var paths = new AppPaths(temp.Path);
            var settings = AppSettings.Load(paths);
            Assert.Equal((false, SupervisorActionLevel.Transmit, SupervisorInterruptLevel.Important, TimeSpan.FromMinutes(2)),
                (settings.GetSupervisor().Enabled, settings.GetSupervisor().Action, settings.GetSupervisor().Interrupt, settings.GetSupervisor().IdleLimit));
            var content = new SettingsContent(settings, new StartupRegistration(@"Software\HAICtor.Tests.Supervisor"));
            Assert.False(content.SupervisorBox!.IsChecked);
            content.SupervisorBox.IsChecked = true;
            content.SupervisorActionBox.SelectedIndex = 2;
            content.SupervisorInterruptBox.SelectedIndex = 0;
            content.SupervisorIdleBox.Text = "5";
            content.Apply();
            settings.Save(paths);
            var read = AppSettings.Load(paths).GetSupervisor();
            Assert.Equal((true, SupervisorActionLevel.Pilot, SupervisorInterruptLevel.OnRequest, TimeSpan.FromMinutes(5)),
                (read.Enabled, read.Action, read.Interrupt, read.IdleLimit));
        });
    }

    [Theory]
    [InlineData(SupervisorInterruptLevel.OnRequest, AnnounceMode.None)]
    [InlineData(SupervisorInterruptLevel.Important, AnnounceMode.Waits)]
    [InlineData(SupervisorInterruptLevel.All, AnnounceMode.WaitsAndTurnEnds)]
    public void Announcements_follow_the_interrupt_level_only_when_enabled(SupervisorInterruptLevel level, AnnounceMode expected)
    {
        var settings = new AppSettings { SupervisorInterrupt = level };
        Assert.Equal(settings.Announce, settings.GetAnnounce());
        settings.SupervisorEnabled = true;
        Assert.Equal(expected, settings.GetAnnounce());
    }

    [Fact]
    public void Panel_shows_the_watches_and_is_hidden_when_off()
    {
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var now = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
                var enabled = false;
                var memory = new SupervisorMemory(null);
                memory.Add(new SupervisorWatch("w1", Guid.NewGuid(), "Export", now));
                memory.Add(new SupervisorEntry(now, SupervisorEntryKind.User, "Où en est Chariot ?"));
                memory.Add(new SupervisorEntry(now, SupervisorEntryKind.Event, "Chariot a fini."));
                var supervisor = new Supervisor(new SupervisorTests.FakeHost(), memory,
                    () => new SupervisorSettings(enabled, SupervisorActionLevel.Transmit, SupervisorInterruptLevel.Important, "", "", TimeSpan.Zero),
                    new ChatViewModelTests.TestClock(now), action => action()) { CreateVoice = () => new SupervisorTests.FakeVoice() };
                var view = new SupervisorPanel { DataContext = supervisor };
                UiThread.Render(view, 760, 400);
                Assert.Equal(Visibility.Collapsed, ((Border)view.FindName("Frame")).Visibility);

                enabled = true;
                supervisor.OnPlan(new CodexPlanUsage(new CodexGauge(20, now.AddHours(2)), null, null));
                supervisor.Refresh();
                ((Expander)view.FindName("JournalExpander")).IsExpanded = true;
                var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES");
                UiThread.Render(view, 760, 400, captures is null ? null : Path.Combine(captures, "supervisor_dark.png"));
                Assert.Equal(Visibility.Visible, ((Border)view.FindName("Frame")).Visibility);
                Assert.True(((Button)view.FindName("TalkButton")).IsEnabled);
                Assert.Single(((ItemsControl)view.FindName("WatchList")).Items);
                Assert.Equal(2, ((ItemsControl)view.FindName("JournalList")).Items.Count);
                ((CheckBox)view.FindName("SilenceBox")).Command.Execute(null);
                Assert.True(memory.IsSilent);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
