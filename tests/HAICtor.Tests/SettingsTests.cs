using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using HAICtor.Core.Compaction;
using HAICtor.Core.Localization;
using HAICtor.Core.Sessions;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.Sync;
using HAICtor.Dialogs;
using HAICtor.Settings;
using HAICtor.Theming;
using Microsoft.Win32;

namespace HAICtor.Tests;

/// <summary>
/// Paramètres et À propos : démarrage avec Windows sur une clé de test (jamais la vraie clé Run),
/// réglage enregistré, rendu hors écran.
/// </summary>
[Collection("ChatDisplay")]
public sealed class SettingsTests
{
    private const string TestKey = @"Software\HAICtor.Tests";

    [Fact]
    public void Settings_ApplyWritesTestRunKeyAndSettings_AndRendersWithAbout()
    {
        using var temp = new TempDirectory();
        Registry.CurrentUser.DeleteSubKeyTree(TestKey, throwOnMissingSubKey: false);
        try
        {
            UiThread.Run(() =>
            {
                Localizer.Instance.SetLanguage(LanguageChoice.French);
                using var theme = new ThemeManager(UiThread.Application);
                theme.Apply(ThemeChoice.Dark);
                try
                {
                    var paths = new AppPaths(temp.Path);
                    var settings = AppSettings.Load(paths);
                    Assert.True(settings.CheckForUpdatesAtStartup);
                    var startup = new StartupRegistration(TestKey);
                    var content = new SettingsContent(settings, startup);
                    Assert.False(content.StartWithWindowsBox.IsChecked);
                    Assert.Equal("Démarrer HAICtor avec Windows", content.StartWithWindowsBox.Content);
                    Assert.True(content.PrerequisitesButton.IsEnabled);
                    Assert.True(content.CheckPrerequisiteUpdatesBox.IsChecked);

                    content.StartWithWindowsBox.IsChecked = true;
                    content.CheckForUpdatesBox.IsChecked = false;
                    Assert.False(content.IncludeTestVersionsBox.IsChecked);
                    Assert.Equal("Inclure les versions d'essai", content.IncludeTestVersionsBox.Content);
                    content.IncludeTestVersionsBox.IsChecked = true;
                    content.CheckPrerequisiteUpdatesBox.IsChecked = false;
                    Assert.True(content.NotifyWhenSessionWaitsBox.IsChecked);
                    content.NotifyWhenSessionWaitsBox.IsChecked = false;
                    Assert.True(content.AutoCompactBox.IsChecked);
                    Assert.Equal("70", content.AutoCompactThresholdBox.Text);
                    content.AutoCompactBox.IsChecked = false;
                    content.AutoCompactThresholdBox.Text = "150 %";
                    content.Apply();
                    settings.Save(paths);

                    Assert.False(AppSettings.Load(paths).NotifyWhenSessionWaits);
                    Assert.Equal(new AutoCompactSettings(false, 99), AppSettings.Load(paths).GetAutoCompact());
                    content.AutoCompactThresholdBox.Text = "abc";
                    content.Apply();
                    Assert.Equal(99, settings.AutoCompactThreshold);

                    Assert.False(AppSettings.Load(paths).CheckForUpdatesAtStartup);
                    Assert.True(AppSettings.Load(paths).IncludeTestVersions);
                    Assert.False(AppSettings.Load(paths).CheckPrerequisiteUpdatesAtStartup);
                    using (var key = Registry.CurrentUser.OpenSubKey(TestKey))
                        Assert.Equal($"\"{Environment.ProcessPath}\"", key!.GetValue("HAICtor"));
                    Assert.True(new SettingsContent(settings, startup).StartWithWindowsBox.IsChecked);

                    content.StartWithWindowsBox.IsChecked = false;
                    content.Apply();
                    Assert.False(startup.IsEnabled);

                    var panel = new StackPanel();
                    panel.Children.Add(new SettingsContent(settings, startup).Panel);
                    panel.Children.Add(AboutContent.CreatePanel());
                    var host = new Border { Child = panel, Padding = new Thickness(16) };
                    host.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
                    host.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
                    var png = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") is { } dir ? Path.Combine(dir, "settings_about_dark.png") : null;
                    var bitmap = UiThread.Render(host, 480, 300, png);
                    Assert.True(UiThread.Luminance(bitmap, 470, 290) < 80, "le fond doit être sombre");
                }
                finally
                {
                    theme.Apply(ThemeChoice.Light);
                    Localizer.Instance.SetLanguage(LanguageChoice.English);
                }
            });
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(TestKey, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Settings_NewSessionOptions_SameChoicesAsSessionBar_SavedAndShared()
    {
        using var temp = new TempDirectory();
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            try
            {
                var paths = new AppPaths(temp.Path);
                var settings = AppSettings.Load(paths);
                // Jamais réglé : comportement d'avant (Manuel, modèle et effort par défaut).
                Assert.Equal(new SessionOptions(), settings.NewSessionOptions);
                var content = new SettingsContent(settings, new StartupRegistration(TestKey));
                Assert.Equal(SessionCommands.PermissionModes.Count, content.PermissionModeBox.Items.Count);
                Assert.Equal("Manuel", ((ComboBoxItem)content.PermissionModeBox.SelectedItem).Content);
                Assert.Equal("Modèle par défaut", ((ComboBoxItem)content.ModelBox.SelectedItem).Content);
                Assert.Equal("Effort par défaut", ((ComboBoxItem)content.EffortBox.SelectedItem).Content);
                Assert.Equal(SessionCommands.Models.Count, content.ModelBox.Items.Count);
                Assert.Equal(SessionCommands.Efforts.Count, content.EffortBox.Items.Count);

                content.PermissionModeBox.SelectedIndex = 3;
                content.ModelBox.SelectedIndex = 2;
                content.EffortBox.SelectedIndex = 3;
                content.Apply();
                settings.Save(paths);

                var expected = new SessionOptions { PermissionMode = PermissionMode.Auto, Model = "opus", Effort = "high" };
                Assert.Equal(expected, AppSettings.Load(paths).NewSessionOptions);
                var reopened = new SettingsContent(AppSettings.Load(paths), new StartupRegistration(TestKey));
                Assert.Equal("Auto", ((ComboBoxItem)reopened.PermissionModeBox.SelectedItem).Content);
                Assert.Equal("Opus", ((ComboBoxItem)reopened.ModelBox.SelectedItem).Content);

                // Réglage partagé entre les postes par la synchronisation.
                var shared = new AppSettings();
                Assert.True(SharedAppSettings.Import(shared, SharedAppSettings.Export(settings)));
                Assert.Equal(expected, shared.NewSessionOptions);
            }
            finally
            {
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    [Fact]
    public void Settings_SessionRequests_Accept_Saved_and_old_path_mappings_ignored()
    {
        using var temp = new TempDirectory();
        UiThread.Run(() =>
        {
            var paths = new AppPaths(temp.Path);
            var settings = AppSettings.Load(paths);
            Assert.True(settings.AcceptSessionRequests);
            var content = new SettingsContent(settings, new StartupRegistration(TestKey));
            content.AcceptSessionRequestsBox.IsChecked = false;
            content.Apply();
            settings.Save(paths);

            Assert.False(AppSettings.Load(paths).AcceptSessionRequests);

            // Ancien settings.json avec la liste des correspondances : lu sans erreur, liste absente à la réécriture.
            File.WriteAllText(paths.SettingsFile, "{\"accept_session_requests\":false,\"path_mappings\":[{\"from\":\"Z:\\\\\",\"to\":\"C:\\\\\"}]}");
            var old = AppSettings.Load(paths);
            Assert.False(old.AcceptSessionRequests);
            old.Save(paths);
            Assert.DoesNotContain("path_mappings", File.ReadAllText(paths.SettingsFile));
        });
    }
}
