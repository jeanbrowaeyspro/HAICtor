using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using HAICtor.Accounts;
using HAICtor.Core.Accounts;
using HAICtor.Core.Localization;
using HAICtor.Core.Settings;
using HAICtor.Core.Sync;
using HAICtor.Dialogs;
using HAICtor.Settings;
using HAICtor.Sync;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>GitHub CLI factice : aucun programme lancé, aucun accès réseau.</summary>
internal sealed class FakeGitHubCli : IGitHubCli
{
    public string? Account { get; set; }

    public List<string> Repositories { get; } = ["octo/notes", "octo/claude-config"];

    public bool IsAvailable => true;

    public Task<string?> AccountAsync(CancellationToken cancellation = default) => Task.FromResult(Account);

    public Task<string> LoginAsync(Action<string> onCode, CancellationToken cancellation = default)
    {
        onCode("ABCD-1234");
        Account = "octo";
        return Task.FromResult("octo");
    }

    public Task LogoutAsync(string account, CancellationToken cancellation = default)
    {
        Account = null;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> PrivateRepositoriesAsync(CancellationToken cancellation = default) =>
        Task.FromResult<IReadOnlyList<string>>(Repositories.ToList());

    public Task<string> CreatePrivateRepositoryAsync(string name, CancellationToken cancellation = default)
    {
        if (Repositories.Contains("octo/" + name))
            throw new GitHubCliException("name already exists on this account");
        Repositories.Add("octo/" + name);
        return Task.FromResult("octo/" + name);
    }

    /// <summary>Dépôts sur lesquels le compte peut pousser.</summary>
    public List<string> Pushable { get; } = [];

    public Task<bool> CanPushAsync(string repository, CancellationToken cancellation = default) =>
        Task.FromResult(Account is not null && Pushable.Contains(repository));
}

/// <summary>Onglet Synchronisation : connexion, choix du dépôt, synchronisation et rendu hors écran.</summary>
public sealed class ConfigSyncTests
{
    private static ConfigSyncViewModel Create(FakeGitHubCli cli, string root, FolderRepository? repository = null)
    {
        var remote = repository ?? new FolderRepository(Path.Combine(root, "repo"));
        return new ConfigSyncViewModel(cli, _ => remote, Path.Combine(root, "claude"), Path.Combine(root, "sync"),
            () => SharedAppSettings.Export(new AppSettings()), _ => true, null, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task ViewModel_ConnectsChoosesRepository_AndSynchronizes()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        using var temp = new TempDirectory();
        var claude = Path.Combine(temp.Path, "claude");
        Directory.CreateDirectory(Path.Combine(claude, "skills", "outil"));
        File.WriteAllText(Path.Combine(claude, "CLAUDE.md"), "# Consignes\n");
        File.WriteAllText(Path.Combine(claude, "skills", "outil", "SKILL.md"), "jeton " + "gh" + "p_" + new string('a', 36) + "\n");
        var cli = new FakeGitHubCli();
        var repository = new FolderRepository(Path.Combine(temp.Path, "repo"));

        using (var model = Create(cli, temp.Path, repository))
        {
            await model.StartAsync();
            Assert.False(model.IsConnected);
            Assert.True(model.CanConnect);

            var codes = new List<string>();
            model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(model.DeviceCode) && model.DeviceCode is { } code)
                    codes.Add(code);
            };
            await model.ConnectAsync();
            Assert.Equal(["ABCD-1234"], codes);
            Assert.Null(model.DeviceCode);
            Assert.Equal("octo", model.Account);
            Assert.Equal("octo/claude-config", model.SelectedRepository);
            Assert.False(model.HasRepository);

            // Nom déjà pris : l'erreur s'affiche, rien n'est choisi.
            model.NewRepositoryName = "notes";
            await model.CreateRepositoryAsync();
            Assert.Contains("already exists", model.StatusText);
            Assert.Null(model.Repository);

            await model.UseRepositoryAsync(model.SelectedRepository!);
            Assert.True(model.HasRepository);
            Assert.True(File.Exists(Path.Combine(repository.Directory, "claude", "CLAUDE.md")));
            Assert.False(File.Exists(Path.Combine(repository.Directory, "claude", "skills", "outil", "SKILL.md")));
            Assert.Equal(["claude/skills/outil/SKILL.md"], model.ExcludedFiles);
            Assert.Equal(1, repository.Publications);
            Assert.NotEqual(Localizer.Instance["Never synchronized."], model.LastSyncText);
        }

        // Au redémarrage, le dépôt choisi est repris et la synchronisation se fait seule.
        using (var model = Create(cli, temp.Path, repository))
        {
            await model.StartAsync();
            Assert.Equal("octo/claude-config", model.Repository);
            Assert.Equal(2, repository.Publications);

            await model.DisconnectAsync();
            Assert.False(model.IsConnected);
            Assert.False(model.HasRepository);
            Assert.Empty(model.Repositories);
        }
    }

    [Fact]
    public void SettingsTab_RendersDarkAndFrench()
    {
        using var temp = new TempDirectory();
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            using var model = Create(new FakeGitHubCli(), temp.Path);
            try
            {
                var content = new SettingsContent(new AppSettings(), new StartupRegistration(@"Software\HAICtor.Tests"), model);
                var tabs = Assert.IsType<TabControl>(content.CreateContent());
                Assert.Equal(["Général", "Synchronisation"], tabs.Items.Cast<TabItem>().Select(t => (string)t.Header));
                tabs.SelectedIndex = 1;
                var host = new Border { Child = tabs, Padding = new Thickness(16) };
                host.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
                host.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
                var png = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") is { } dir ? Path.Combine(dir, "settings_sync_dark.png") : null;
                var bitmap = UiThread.Render(host, 600, 360, png);

                Assert.True(UiThread.Luminance(bitmap, 590, 350) < 80, "le fond doit être sombre");
                var view = Assert.IsType<ConfigSyncView>(((ScrollViewer)((TabItem)tabs.Items[1]).Content).Content);
                Assert.Equal(Visibility.Visible, view.ConnectButton.Visibility);
                Assert.Equal("Se connecter", view.ConnectButton.Content);
                Assert.Equal("Connectez-vous à GitHub pour synchroniser les réglages de Claude Code entre vos postes.", view.StatusLine.Text);

                // Écran Connexions : Claude Code pas connecté, les deux sections sont mises en avant.
                var claude = new ClaudeAuth(new FakeProcessRunner(_ => (1, """{"loggedIn": false}""")), @"C:\outils\claude.exe");
                var accounts = new AccountsViewModel(claude, model);
                accounts.CheckClaudeAsync().GetAwaiter().GetResult();
                var screen = new AccountsView(accounts);
                UiThread.Render(screen, 600, 600);
                Assert.Equal("Claude Code n'est pas connecté à votre compte, ou la connexion a expiré.", screen.ClaudeStatus.Text);
                Assert.Equal(new Thickness(2), screen.ClaudeSection.BorderThickness);
                Assert.Equal(new Thickness(2), screen.GitHubSection.BorderThickness);
                Assert.IsType<ConfigSyncView>(screen.GitHubHost.Content);
                Assert.Equal(Visibility.Collapsed, screen.ClaudeDisconnectButton.Visibility);

                // Onglet Connexions, compte connecté : bouton de déconnexion, première section détachée des onglets.
                using var connected = new AccountsViewModel(
                    new ClaudeAuth(new FakeProcessRunner(_ => (0, """{"loggedIn": true}""")), @"C:\outils\claude.exe"), null);
                connected.CheckClaudeAsync().GetAwaiter().GetResult();
                var settings = new SettingsContent(new AppSettings(), new StartupRegistration(@"Software\HAICtor.Tests"), accounts: connected);
                var settingsTabs = Assert.IsType<TabControl>(settings.CreateContent());
                settingsTabs.SelectedIndex = 1;
                var settingsHost = new Border { Child = settingsTabs, Padding = new Thickness(16) };
                settingsHost.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
                settingsHost.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
                UiThread.Render(settingsHost, 620, 240,
                    Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") is { } folder ? Path.Combine(folder, "settings_accounts_dark.png") : null);
                var tab = Assert.IsType<AccountsView>(((ScrollViewer)((TabItem)settingsTabs.Items[1]).Content).Content);
                Assert.Equal(Visibility.Visible, tab.ClaudeDisconnectButton.Visibility);
                Assert.Equal(Visibility.Collapsed, tab.ClaudeConnectButton.Visibility);
                Assert.Equal(12, tab.Margin.Top);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
