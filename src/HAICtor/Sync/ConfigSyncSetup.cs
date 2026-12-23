using System.Windows;
using HAICtor.Core.Chat.QuickActions;
using HAICtor.Core.Extensions;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Common;
using HAICtor.Core.Providers.Common.Plugins;
using HAICtor.Core.Reminders;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.Sync;
using HAICtor.Core.Transcripts;

namespace HAICtor.Sync;

/// <summary>Synchronisation des réglages de l'application : GitHub CLI et git trouvés dans le PATH, clone dans les données de HAICtor.</summary>
public static class ConfigSyncSetup
{
    /// <summary>
    /// Une synchronisation HAICtor fermé (commande --sync), sans fenêtre : mêmes réglages et mêmes dossiers que
    /// l'application, enregistrés aussitôt.
    /// </summary>
    public static async Task<(bool Succeeded, string Message)> SyncOnceAsync(AppPaths paths, AppSettings settings)
    {
        using var reminders = new ReminderScheduler(new ReminderStore(paths.RemindersFile));
        var source = CommonSourceManager.Create(paths, TranscriptLocator.ConfigDirectory());
        using var sync = Create(paths, settings, () => settings.Save(paths), new WorkspaceStore(paths), () => { }, reminders, source);
        return await SyncOnceAsync(sync, CreateCommonPlugins(paths, source, () => sync.Account));
    }

    /// <summary>Réglages, puis plugins de la source commune s'ils sont partagés. Rend la réussite et le bilan en texte.</summary>
    public static async Task<(bool Succeeded, string Message)> SyncOnceAsync(ConfigSyncViewModel sync, CommonPlugins plugins)
    {
        var (succeeded, message) = await sync.SyncOnceAsync();
        if (!plugins.IsEnabled)
            return (succeeded, message);
        var problems = await plugins.SyncAsync();
        return (succeeded && problems.Count == 0, string.Join(Environment.NewLine, [message, .. problems.Select(problem => "- " + problem)]));
    }

    /// <summary>Plugins de la source commune, avec le GitHub CLI et le git de l'application.</summary>
    public static CommonPlugins CreateCommonPlugins(AppPaths paths, CommonSourceManager source, Func<string?> account)
    {
        var tools = ExternalTools.Shared;
        return CommonPlugins.Create(paths, source, new GitHubCli(tools.Runner, tools.GitHubCli, tools.PathVariable),
            new GitCommand(tools.Runner, tools.Git ?? "git", tools.GitHubCli, account, tools.PathVariable), TranscriptLocator.ConfigDirectory());
    }

    /// <param name="applied">Appelé sur le fil de l'interface après l'import des réglages de HAICtor venus du dépôt.</param>
    /// <param name="workspaceApplied">Appelé sur le fil de l'interface après l'import de l'organisation de la barre latérale.</param>
    public static ConfigSyncViewModel Create(AppPaths paths, AppSettings settings, Action applied, WorkspaceStore store,
        Action workspaceApplied, ReminderScheduler reminders, CommonSourceManager source)
    {
        var tools = ExternalTools.Shared;
        var gh = tools.GitHubCli;
        var git = tools.Git ?? "git";
        var dispatcher = Application.Current?.Dispatcher;
        T OnUi<T>(Func<T> action) => dispatcher is null || dispatcher.CheckAccess() ? action() : dispatcher.Invoke(action);

        byte[] Export() => OnUi(() => SharedAppSettings.Export(settings));
        bool Import(byte[] json) => OnUi(() =>
        {
            if (!SharedAppSettings.Import(settings, json))
                return false;
            applied();
            return true;
        });

        byte[] ExportWorkspace() => OnUi(store.ExportWorkspace);
        bool ImportWorkspace(byte[] json) => OnUi(() =>
        {
            if (!store.ImportWorkspace(json))
                return false;
            workspaceApplied();
            return true;
        });

        byte[] ExportReminders() => OnUi(reminders.ExportDefinitions);
        bool ImportReminders(byte[] json) => OnUi(() => reminders.ImportDefinitions(json));

        return new ConfigSyncViewModel(
            new GitHubCli(tools.Runner, gh, tools.PathVariable),
            account => new GitSyncRepository(tools.Runner, Path.Combine(paths.SyncDirectory, "repo"), git, gh, account, tools.PathVariable),
            TranscriptLocator.ConfigDirectory(),
            paths.SyncDirectory,
            Export,
            Import,
            paths.SettingsFile,
            exportWorkspace: ExportWorkspace,
            importWorkspace: ImportWorkspace,
            workspaceFile: paths.WorkspaceFile,
            exportReminders: ExportReminders,
            importReminders: ImportReminders,
            remindersFile: paths.RemindersFile,
            sourceDirectory: source.Source.Directory,
            refreshSource: source.Refresh);
    }

    /// <summary>Dépôts GitHub des plugins modifiables : un clone par dépôt dans les données locales de HAICtor.</summary>
    public static PluginRepository CreatePlugins(AppPaths paths)
    {
        var tools = ExternalTools.Shared;
        var gh = tools.GitHubCli;
        var git = tools.Git ?? "git";
        return new PluginRepository(
            new GitHubCli(tools.Runner, gh, tools.PathVariable),
            (repository, account) => new GitSyncRepository(tools.Runner,
                Path.Combine([paths.LocalDataDirectory, "plugins", .. repository.Split('/')]), git, gh, () => account, tools.PathVariable),
            new ClaudeExtensions(tools.Runner, tools.Claude, tools.PathVariable));
    }
}
