using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Requests;
using HAICtor.Core.Sessions;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.Updates;
using HAICtor.Dialogs;
using HAICtor.Theming;
using HAICtor.Updates;

namespace HAICtor;

public partial class App : Application
{
    private ThemeManager? _themeManager;
    private SingleInstance? _instance;
    private bool _showingError;

    protected override void OnStartup(StartupEventArgs e)
    {
        var paths = new AppPaths();
        var migrated = LegacyDataMigration.Run(paths);
        Log.Current = new Log(paths.LogsDirectory);
        Log.Info($"HAICtor {AboutContent.Version} : démarrage");
        if (migrated)
            Log.Info("Données de l'ancien dossier HAIC reprises dans celui de HAICtor");
        if (UpdateRestartRequest.TryParse(e.Args) is { } update)
        {
            ShowUpdateRestart(paths, update);
            return;
        }
        // Commandes de pilotage : la demande part dans le canal des sessions et la réponse s'imprime sur la console,
        // sans fenêtre ni instance unique. Traité avant la relance non élevée, qui ne reprend pas les arguments.
        if (PilotCommands.IsVersion(e.Args))
        {
            Shutdown(PilotConsole.PrintVersion());
            return;
        }
        if (PilotCommands.Parse(e.Args) is { } pilot)
        {
            if (pilot.Action == PilotCommands.SyncAction)
                SynchronizeThenExitAsync(paths, pilot).Forget();
            else
                Shutdown(PilotConsole.Run(paths, pilot));
            return;
        }
        // Avant la relance non élevée, qui ne reprend pas les arguments.
        PostRequestedFolder(paths, e.Args);
        if (Unelevation.RelaunchIfElevated())
        {
            Shutdown();
            return;
        }
        _instance = SingleInstance.Acquire();
        if (_instance is null)
        {
            Shutdown();
            return;
        }
        var startup = Log.Time("Démarrage jusqu'à la fenêtre prête");
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        base.OnStartup(e);
        var settings = AppSettings.Load(paths);
        if (!settings.HardwareRendering)
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        Localizer.Instance.SetLanguage(settings.Language);
        _themeManager = new ThemeManager(this);
        _themeManager.Apply(settings.Theme);

        AgentAvailability.IsInstalled = provider => provider switch
        {
            SessionProvider.Mistral => ExternalTools.Shared.VibeAcp is not null,
            SessionProvider.Codex => ExternalTools.Shared.Codex is not null,
            _ => ExternalTools.Shared.Claude is not null,
        };
        var window = new MainWindow(paths, settings, _themeManager);
        MainWindow = window;
        _instance.ShowOnRequest(window, window.OpenRequestedFolders);
        window.ContentRendered += (_, _) => startup.Dispose();
        window.Show();
        if (settings.CheckForUpdatesAtStartup)
            window.Updates.CheckAsync(manual: false, settings.IncludeTestVersions).Forget();
    }

    /// <summary>Commande --sync : le fil de l'interface reste libre pendant la synchronisation, qui y applique les réglages reçus.</summary>
    private async Task SynchronizeThenExitAsync(AppPaths paths, PilotCommand command)
    {
        var exitCode = 1;
        try
        {
            exitCode = await PilotConsole.SynchronizeAsync(paths, command);
        }
        finally
        {
            Shutdown(exitCode);
        }
    }

    /// <summary>
    /// Copie de HAICtor qui mène une mise à jour : seulement sa fenêtre, au thème et dans la langue des réglages, sans
    /// instance unique (l'installeur attend la fin de celle de l'ancien HAICtor).
    /// </summary>
    private void ShowUpdateRestart(AppPaths paths, UpdateRestartRequest update)
    {
        var settings = AppSettings.Load(paths);
        Localizer.Instance.SetLanguage(settings.Language);
        _themeManager = new ThemeManager(this);
        _themeManager.Apply(settings.Theme);
        var window = new UpdateRestartWindow(update);
        MainWindow = window;
        window.Show();
    }

    /// <summary>
    /// Dossier passé par le menu contextuel de l'Explorateur (<c>--dossier</c>) : déposé pour l'instance qui le
    /// traitera, celle-ci ou HAICtor déjà ouvert.
    /// </summary>
    private static void PostRequestedFolder(AppPaths paths, string[] args)
    {
        if (FolderRequests.FolderIn(args) is not { } folder)
            return;
        try
        {
            new FolderRequests(paths.FolderRequestsDirectory).Post(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Dossier demandé par l'Explorateur impossible à transmettre : {folder}", exception);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _themeManager?.Dispose();
        _instance?.Dispose();
        UpdateService.LaunchPendingInstaller();
        AppRestart.LaunchIfRequested();
        base.OnExit(e);
        Log.Info("Fermeture");
        Log.Current?.Dispose();
    }

    /// <summary>Exception non attrapée sur le fil de l'IHM : journalisée et signalée, l'application continue.</summary>
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Exception non gérée sur le fil de l'IHM", e.Exception);
        e.Handled = true;
        // Une erreur levée pendant l'affichage du message n'en ouvre pas un second.
        if (_showingError)
            return;
        _showingError = true;
        try
        {
            new WpfDialogs().ShowError("HAICtor", Localizer.Instance.Format(
                "An unexpected error occurred, HAICtor continues. Details are in the log ({0}).\n\n{1}",
                Log.Current?.Folder ?? "", e.Exception.Message));
        }
        finally
        {
            _showingError = false;
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Log.Error("Exception non observée d'une tâche", e.Exception);
        e.SetObserved();
    }

    /// <summary>Exception fatale hors du fil de l'IHM : journalisée et écrite sur le disque avant la fermeture.</summary>
    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Log.Error("Exception fatale, fermeture de HAICtor", e.ExceptionObject as Exception);
        Log.Current?.Dispose();
    }
}
