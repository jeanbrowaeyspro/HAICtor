using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.Activity;
using HAICtor.Core.Localization;
using HAICtor.Core.Relay;
using HAICtor.Core.Model;
using HAICtor.Core.Sessions;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.ViewModels;
using HAICtor.Dialogs;
using HAICtor.Panels;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>Rendu hors écran de la fenêtre principale, en thème sombre et en français.</summary>
public sealed class MainWindowRenderTests
{
    [Fact]
    public void MainWindow_RendersDarkAndFrench()
    {
        using var temp = new TempDirectory();
        var png = Path.Combine(Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path, "main_dark.png");
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var paths = new AppPaths(temp.Path);
                var settings = new AppSettings();
                var store = new WorkspaceStore(paths);
                var group = store.AddGroup(null, "Clients");
                var project = store.AddProject(group, "Scierie", @"C:\Travail\Scierie");
                var environment = project.Environments.Single();
                var running = store.AddSession(project, environment, "Réglage axes");
                store.AddSession(project, environment, "Revue IHM");
                settings.ExpandedNodes.UnionWith([group.Id, project.Id, environment.Id]);

                var window = new MainWindow(paths, settings, theme);
                var waiting = window.SidebarModel.AllNodes().OfType<SessionNode>().First(n => n.Item.Id == running.Id);
                Assert.Null(window.TaskbarItemInfo.Overlay);
                window.SidebarModel.UpdateSessionState(waiting.Session, SessionState.WaitingForInput);
                Assert.NotNull(window.TaskbarItemInfo.Overlay);
                window.SidebarModel.Rebuild(running.Id);
                var content = (FrameworkElement)window.Content;
                window.Content = null;
                var host = new Border { Child = content };
                host.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");

                var bitmap = UiThread.Render(host, 1000, 600, png);

                Assert.True(UiThread.Luminance(bitmap, 990, 590) < 80, "le fond doit être sombre");
                // La place d'un dépôt (avant, dedans, après) se lit sur la ligne d'en-tête de l'élément survolé.
                var row = ChatViewRenderTests.Descendants<TreeViewItem>(host).First();
                Assert.True(row.Template.FindName("PART_Header", row) is FrameworkElement { ActualHeight: > 0 });
                var fileMenu = (MenuItem)((Menu)((DockPanel)((Grid)content).Children[0]).Children[0]).Items[0];
                Assert.Equal("_Fichier", fileMenu.Header);
                Assert.Equal("HAICtor - Clients/Scierie", window.Title);
                Assert.Equal(AboutContent.FullName, "Home Artificial Intelligence Cockpit");
                window.Close();
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    [Fact]
    public void RightPanel_FoldsIntoABandAndKeepsItsWidth()
    {
        using var temp = new TempDirectory();
        var png = Path.Combine(Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path, "right_panel_folded.png");
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var settings = new AppSettings { RightPanelCollapsed = true, RightPanelWidth = 360 };
                var window = new MainWindow(new AppPaths(temp.Path), settings, theme);
                var content = (FrameworkElement)window.Content;
                window.Content = null;
                var host = new Border { Child = content };
                host.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
                UiThread.Render(host, 1000, 600, png);

                Assert.Equal(Visibility.Collapsed, window.RightPanel.Visibility);
                Assert.True(window.UnfoldBand.ActualWidth is > 0 and < 30);

                window.UnfoldBand.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.False(settings.RightPanelCollapsed);
                Assert.Equal(360, window.RightPanelColumn.Width.Value);
                Assert.Equal(Visibility.Collapsed, window.UnfoldBand.Visibility);

                window.FoldButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(settings.RightPanelCollapsed);
                window.Close();
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    [Fact]
    public void ProjectCard_ReplacesTheSessionAreaUntilASessionIsSelected()
    {
        using var temp = new TempDirectory();
        var png = Path.Combine(Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path, "project_card_dark.png");
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var paths = new AppPaths(temp.Path);
                var store = new WorkspaceStore(paths);
                var group = store.AddGroup(null, "Clients");
                var project = store.AddProject(group, "Scierie", temp.Path);
                var session = store.AddSession(project, project.Environments.Single(), "Réglage axes");

                var window = new MainWindow(paths, new AppSettings(), theme);
                window.SidebarModel.Select(project.Id);
                var content = (FrameworkElement)window.Content;
                window.Content = null;
                var host = new Border { Child = content };
                host.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");

                var bitmap = UiThread.Render(host, 1400, 800, png);

                Assert.True(UiThread.Luminance(bitmap, 1390, 790) < 80, "le fond doit être sombre");
                Assert.Equal(Visibility.Visible, window.DetailsPanel.Visibility);
                Assert.Equal(Visibility.Hidden, window.SessionArea.Visibility);
                Assert.Equal("Clients / Scierie", window.DetailsPanel.PathText.Text);
                Assert.Equal("Ouvrir le dossier", window.DetailsPanel.OpenFolderButton.Content);
                Assert.True(window.DetailsPanel.OpenFolderButton.IsEnabled);
                Assert.Equal("Projet : Scierie", window.SidebarModel.Details!.Sections[0].Title);
                Assert.Equal(["Nouvelle session", "Modifier l'environnement", "Nouvel environnement"],
                    window.SidebarModel.Details.Actions.Select(a => a.Header));

                // Session sélectionnée : la zone de session revient, la fiche disparaît.
                window.SidebarModel.Select(session.Id);
                UiThread.Render(host, 1000, 600);
                Assert.Equal(Visibility.Collapsed, window.DetailsPanel.Visibility);
                Assert.Equal(Visibility.Visible, window.SessionArea.Visibility);
                window.Close();
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    [Fact]
    public void UsageBar_RendersLimitsInFrench()
    {
        using var temp = new TempDirectory();
        var png = Path.Combine(Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path, "usage_bar_dark.png");
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            var now = DateTimeOffset.Now;
            var tracker = new UsageTracker();
            using var model = new UsageBarViewModel(tracker, () => now);
            try
            {
                var bar = new UsageBar { DataContext = model };
                UiThread.Render(bar, 900, 30);
                Assert.Equal(Visibility.Collapsed, bar.Root.Visibility);

                tracker.Update(new StatusReading(new StatusLineData(null, 40,
                    new UsageWindow(23.4, now.AddHours(2)), new UsageWindow(61.5, now.AddDays(3))), now));
                model.UpdateMistralPlan(new HAICtor.Core.Providers.Vibe.VibePlanUsage(84, null));
                model.UpdateMemory(3600L * 1024 * 1024, 820L * 1024 * 1024);
                var bitmap = UiThread.Render(bar, 900, 30, png);

                Assert.Equal(Visibility.Visible, bar.Root.Visibility);
                Assert.True(UiThread.Luminance(bitmap, 890, 15) < 80, "le fond doit être sombre");
                Assert.Equal("Semaine", model.SevenDay.Label);
                Assert.Equal("23 %", model.FiveHour.PercentText);
                Assert.StartsWith("Remise à zéro ", model.SevenDay.ResetText);

                model.ShownProvider = HAICtor.Core.Model.SessionProvider.Mistral;
                model.UpdateCodexPlan(new(new(88, null), new(14, null), new(95, null)));
                UiThread.Render(bar, 900, 30, Path.ChangeExtension(png, "chips.png"));
                Assert.Equal(["ChatGPT 88 % / 14 %", "Claude 23 % / 62 %"], model.Chips.Select(c => c.ChipText));
                Assert.Equal(UsageLevel.Critical, model.Chips[0].Level);

                model.UpdateCodexPlan(new(null, new(75, null), null));
                Assert.Equal("ChatGPT 75 %", model.Chips[0].ChipText);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    /// <summary>Terminal factice de la barre de session : rien n'est envoyé.</summary>
    private sealed class SilentConsole : ISessionConsole
    {
        public Task SendTextAsync(string text, bool submit) => Task.CompletedTask;
    }

    [Fact]
    public void SessionBar_RendersChoicesAndContextInFrench()
    {
        using var temp = new TempDirectory();
        var png = Path.Combine(Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path, "session_bar_dark.png");
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            using var model = new SessionBarViewModel();
            try
            {
                var bar = new SessionBar { DataContext = model };
                UiThread.Render(bar, 900, 40);
                Assert.Equal(Visibility.Collapsed, bar.Root.Visibility);

                var controls = new SessionControls(new SilentConsole(),
                    new SessionOptions { PermissionMode = PermissionMode.AcceptEdits, Model = "opus[1m]", Effort = "high" })
                {
                    ContextPercent = 42,
                    // Date la plus longue : elle doit tenir dans la largeur fixe du champ.
                    LastExchangeAt = new DateTime(2025, 9, 30, 23, 59, 0, DateTimeKind.Local),
                };
                model.Current = controls;
                var bitmap = UiThread.Render(bar, 900, 40, png);
                var label = bar.ActivityLabel;
                Assert.Equal("le 30/09/2025 à 23:59", label.Text);
                var full = new TextBlock { Text = label.Text, FontFamily = label.FontFamily, FontSize = label.FontSize };
                full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var width = ((FrameworkElement)label.Parent).Width;
                Assert.True(full.DesiredSize.Width <= width, $"{full.DesiredSize.Width} > {width}");
                controls.IsWorking = true;
                Assert.Equal("En cours", label.Text);
                controls.IsWorking = false;

                Assert.Equal(Visibility.Visible, bar.Root.Visibility);
                Assert.True(UiThread.Luminance(bitmap, 450, 2) < 80, "le fond doit être sombre");
                Assert.Equal(PermissionMode.AcceptEdits, bar.PermissionModeBox.SelectedValue);
                Assert.Equal("opus", bar.ModelBox.SelectedValue);
                Assert.Equal("high", bar.EffortBox.SelectedValue);
                Assert.Equal(42, bar.ContextGauge.Value);
                Assert.Equal("Contexte 42 %", bar.ContextLabel.Text);
                Assert.Equal("Compacter", bar.CompactButton.Content);
                Assert.Equal("Accepter les modifications", Localizer.Instance[((SessionChoice<PermissionMode>)bar.PermissionModeBox.SelectedItem).Label]);

                // Choix dans la liste : transmis à la session.
                bar.EffortBox.SelectedValue = "max";
                Assert.Equal("max", controls.Effort);

                // Connexion expirée : bandeau "Se connecter".
                Assert.Equal(Visibility.Collapsed, bar.LoginBanner.Visibility);
                controls.ReportLoginRequired(DateTimeOffset.Now);
                UiThread.Render(bar, 900, 80);
                Assert.Equal(Visibility.Visible, bar.LoginBanner.Visibility);
                Assert.Equal("Se connecter", bar.LoginButton.Content);

                // Ligne de la liste des modèles : pastille du modèle par défaut, absente de la liste fermée.
                var row = new ComboBoxItem
                {
                    Content = new SessionChoice<string>("sonnet", "Sonnet 5.6") { IsDefault = true },
                    ContentTemplate = bar.ModelBox.ItemTemplate,
                };
                UiThread.Render(row, 320, 36, png.Replace(".png", "-modele.png"));
                Assert.Contains(ChatViewRenderTests.Descendants<TextBlock>(row), text => text.Text == "Par défaut" && text.ActualWidth > 0);
                Assert.DoesNotContain(ChatViewRenderTests.Descendants<TextBlock>(bar.ModelBox), text => text.Text == "Par défaut" && text.ActualWidth > 0);

                // Session arrêtée : même barre, Compacter et la bascule terminal grisés.
                model.Current = SessionControls.Stopped(new SessionOptions { Model = "sonnet" });
                UiThread.Render(bar, 900, 40);
                Assert.Equal(Visibility.Visible, bar.Root.Visibility);
                Assert.Equal("sonnet", bar.ModelBox.SelectedValue);
                Assert.False(bar.CompactButton.IsEnabled);
                Assert.False(bar.ViewSwitchButton.IsEnabled);

                model.Current = null;
                UiThread.Render(bar, 900, 40);
                Assert.Equal(Visibility.Collapsed, bar.Root.Visibility);
                Assert.Equal("max", controls.Effort);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
