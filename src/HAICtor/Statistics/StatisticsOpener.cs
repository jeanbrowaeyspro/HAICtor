using System.Windows;
using HAICtor.Core.Settings;
using HAICtor.Core.Stats;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;
using HAICtor.Theming;

namespace HAICtor.Statistics;

/// <summary>
/// Fenêtre Statistiques indépendante (sans propriétaire, dans la barre des tâches), une seule à la fois, ramenée au
/// premier plan si elle est déjà ouverte.
/// </summary>
/// <param name="openSession">Double-clic sur une session : elle s'affiche dans la fenêtre principale.</param>
internal sealed class StatisticsOpener(StatisticsService statistics, WorkspaceStore store, AppSettings settings,
    Action<Guid> openSession, ThemeManager theme)
{
    private StatisticsWindow? _window;

    public void Show()
    {
        if (_window is { IsLoaded: true })
        {
            if (_window.WindowState == WindowState.Minimized)
                _window.WindowState = WindowState.Normal;
            _window.Activate();
            return;
        }
        _window = new StatisticsWindow(statistics, () => new StatsPlaces(store.Workspace, store.Sessions), () => settings.EurosPerDollar,
            openSession, theme);
        _window.Show();
    }

    /// <summary>Dossiers de configuration de Claude Code à indexer : celui par défaut et le CLAUDE_CONFIG_DIR de chaque environnement.</summary>
    public static IEnumerable<string> ConfigDirectories(WorkspaceStore store) =>
        store.Workspace.AllProjects().SelectMany(project => project.Environments)
            .Select(environment => TranscriptLocator.ConfigDirectory(environment.Variables))
            .Prepend(TranscriptLocator.ConfigDirectory());
}
