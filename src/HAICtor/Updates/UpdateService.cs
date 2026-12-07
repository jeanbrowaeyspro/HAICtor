using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Updates;
using HAICtor.Dialogs;
using HAICtor.Sessions;

namespace HAICtor.Updates;

/// <summary>
/// Mise à jour de HAICtor : recherche (au démarrage en arrière-plan, ou depuis le menu Aide), proposition à
/// l'utilisateur, téléchargement de l'installeur dans %TEMP%, puis fermeture de HAICtor et installation
/// silencieuse qui relance HAICtor. Rien ne s'installe sans l'accord de l'utilisateur.
/// </summary>
public sealed class UpdateService : INotifyPropertyChanged
{
    // /SILENT et non /VERYSILENT : aucune question, mais la fenêtre de progression de l'installeur reste visible.
    private const string InstallerArguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /LAUNCH=1";

    private static readonly Lazy<HttpClient> SharedHttp = new(() => new HttpClient { Timeout = TimeSpan.FromMinutes(10) });

    private readonly UpdateClient _client;
    private readonly AppVersion _currentVersion;
    private readonly DispatcherTimer _waitTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _busy;
    private string? _waitingInstaller;
    private string _waitingVersion = "";
    private UpdateWait _wait;

    public UpdateService(UpdateClient? client = null, AppVersion? currentVersion = null)
    {
        _client = client ?? new UpdateClient(SharedHttp.Value, UpdateConfiguration.FromAssembly(typeof(UpdateService).Assembly));
        _currentVersion = currentVersion ?? AppVersion.Parse(AboutContent.Version) ?? new AppVersion(0, 0, 0, null);
        _waitTimer.Tick += OnWaitTick;
    }

    /// <summary>Début d'une recherche de mise à jour (démarrage ou menu Aide) : le taux dollar / euro est relu en même temps.</summary>
    public event EventHandler? Checking;

    /// <summary>Installeur téléchargé, lancé à la sortie de HAICtor.</summary>
    public static string? PendingInstaller { get; private set; }

    /// <summary>
    /// Recherche une nouvelle version et la propose. Au démarrage (<paramref name="manual"/> faux), rien
    /// n'est affiché si HAICtor est à jour ou si la recherche échoue (hors ligne, par exemple). Les versions
    /// d'essai ne sont proposées que si <paramref name="includeTestVersions"/> est vrai.
    /// </summary>
    public async Task CheckAsync(bool manual, bool includeTestVersions)
    {
        // Mise à jour déjà téléchargée qui attend la fin des tâches : son bandeau est affiché.
        if (_busy || IsWaiting)
            return;
        Checking?.Invoke(this, EventArgs.Empty);
        if (!_client.IsEnabled)
        {
            if (manual)
                ShowMessage(Localizer.Instance["Update checking is not available in this version of HAICtor."]);
            return;
        }
        _busy = true;
        try
        {
            ReleaseInfo? release;
            if (manual)
            {
                // Fenêtre d'attente affichée dès le clic : la recherche est visiblement lancée.
                var bar = new ProgressBar { Height = 8, IsIndeterminate = true, MinWidth = 360, Margin = new Thickness(0, 12, 0, 0) };
                var (found, failure, cancelled) = RunInDialog(Localizer.Instance["Check for updates"],
                    Localizer.Instance["Checking for updates..."], bar,
                    token => _client.FindNewerReleaseAsync(_currentVersion, includeTestVersions, token),
                    ex => ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException);
                if (cancelled)
                    return;
                if (failure is not null)
                {
                    ShowMessage(Localizer.Instance.Format("Could not check for updates: {0}", failure.Message));
                    return;
                }
                release = found;
            }
            else
            {
                try
                {
                    release = await _client.FindNewerReleaseAsync(_currentVersion, includeTestVersions);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
                {
                    return;
                }
            }
            if (release is null)
            {
                if (manual)
                    ShowMessage(Localizer.Instance.Format("HAICtor is up to date (version {0}).", _currentVersion));
                return;
            }
            if (Propose(release) && Download(release) is { } installer)
                InstallWhenFree(installer, release.Version.ToString());
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Sessions de HAICtor qui travaillent, coupées net par l'installation ; fourni par la fenêtre principale.</summary>
    public Func<IReadOnlyList<Session>> WorkingSessions { get; set; } = () => [];

    /// <summary>Saisie en cours dans un chat (texte non envoyé modifié depuis moins d'une minute, dictée) ; fourni par la fenêtre principale.</summary>
    public Func<bool> IsTyping { get; set; } = () => false;

    /// <summary>Installation qui attend la fin des tâches des sessions ou de la saisie : le bandeau de mise à jour est affiché.</summary>
    public bool IsWaiting => _waitingInstaller is not null;

    /// <summary>Texte du bandeau d'attente : version, sessions encore au travail, saisie en cours.</summary>
    public string BannerText => _waitingInstaller is null ? "" : _wait.BannerText(_waitingVersion);

    public event PropertyChangedEventHandler? PropertyChanged;

    private UpdateWait CurrentWait() => new(WorkingSessions().Count, IsTyping());

    /// <summary>
    /// Installe tout de suite si aucune session ne travaille et qu'aucune saisie n'est en cours. Sessions au travail :
    /// demande s'il faut les couper, attendre la fin de leurs tâches (et de la saisie) ou renoncer. Saisie seule :
    /// attente sans question.
    /// </summary>
    private void InstallWhenFree(string installer, string version)
    {
        var wait = CurrentWait();
        if (wait.IsFree)
        {
            InstallAndExit(installer);
            return;
        }
        if (wait.WorkingSessions > 0)
        {
            switch (WorkingSessionsDialog.AskBeforeUpdate(version, WorkingSessions()))
            {
                case UpdateWhileWorking.RestartNow:
                    InstallAndExit(installer);
                    return;
                case UpdateWhileWorking.WaitForTasks:
                    break;
                default:
                    return;
            }
        }
        _waitingInstaller = installer;
        _waitingVersion = version;
        _wait = CurrentWait();
        _waitTimer.Start();
        OnWaitChanged();
    }

    /// <summary>Relevé de l'attente : installation dès qu'aucune session ne travaille et qu'aucune saisie n'est en cours.</summary>
    private void OnWaitTick(object? sender, EventArgs e)
    {
        var wait = CurrentWait();
        if (wait.IsFree)
        {
            RestartNow();
            return;
        }
        if (wait != _wait)
        {
            _wait = wait;
            OnWaitChanged();
        }
    }

    /// <summary>Bouton du bandeau : installation tout de suite, sessions coupées.</summary>
    public void RestartNow()
    {
        if (_waitingInstaller is not { } installer)
            return;
        CancelWait();
        InstallAndExit(installer);
    }

    /// <summary>Bouton du bandeau : l'installation attendue est abandonnée.</summary>
    public void CancelWait()
    {
        _waitTimer.Stop();
        _waitingInstaller = null;
        OnWaitChanged();
    }

    private void OnWaitChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsWaiting)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BannerText)));
    }

    private bool Propose(ReleaseInfo release)
    {
        var text = Localizer.Instance.Format("Version {0} of HAICtor is available (installed version: {1}).", release.Version, _currentVersion)
            + Environment.NewLine + Environment.NewLine
            + Localizer.Instance["Download and install it now? HAICtor will close during the installation and restart afterwards."];
        DialogButton[] buttons = [new("Install", IsDefault: true), new("Later", IsCancel: true)];
        return new HaictorDialog(Localizer.Instance["Update available"], HaictorDialog.MessageText(text), buttons).ShowModal() == 0;
    }

    /// <summary>Téléchargement avec sa progression ; null si annulé ou en échec (message affiché).</summary>
    private string? Download(ReleaseInfo release)
    {
        var bar = new ProgressBar { Height = 8, Minimum = 0, Maximum = 1, MinWidth = 360, Margin = new Thickness(0, 12, 0, 0) };
        var (installer, failure, cancelled) = RunInDialog(Localizer.Instance["Update available"],
            Localizer.Instance.Format("Downloading version {0}...", release.Version), bar,
            token => _client.DownloadAsync(release, Path.GetTempPath(), new Progress<double>(v => bar.Value = v), token),
            ex => ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException);
        if (failure is not null)
            ShowMessage(Localizer.Instance.Format("Could not download the update: {0}", failure.Message));
        return cancelled ? null : installer;
    }

    /// <summary>
    /// Fenêtre d'attente (texte, barre, bouton Annuler) qui lance le travail à son ouverture et se ferme à sa fin.
    /// Renvoie le résultat, l'erreur prévue par <paramref name="handled"/>, ou l'annulation par l'utilisateur.
    /// </summary>
    private static (T? Result, Exception? Failure, bool Cancelled) RunInDialog<T>(string title, string text, ProgressBar bar,
        Func<CancellationToken, Task<T>> work, Func<Exception, bool> handled)
    {
        var panel = new StackPanel();
        panel.Children.Add(HaictorDialog.MessageText(text));
        panel.Children.Add(bar);
        var dialog = new HaictorDialog(title, panel, [DialogButton.Cancel]);

        using var cancellation = new CancellationTokenSource();
        T? result = default;
        Exception? failure = null;
        var finished = false;
        dialog.Closed += (_, _) =>
        {
            if (!finished)
                cancellation.Cancel();
        };
        dialog.Loaded += async (_, _) =>
        {
            try
            {
                result = await work(cancellation.Token);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (handled(ex))
            {
                failure = ex;
            }
            finished = true;
            if (dialog.IsVisible)
                dialog.Close();
        };
        dialog.ShowModal();
        return cancellation.IsCancellationRequested ? (default, null, true) : (result, failure, false);
    }

    /// <summary>Ferme HAICtor ; l'installeur est lancé à la sortie de l'application.</summary>
    private static void InstallAndExit(string installer)
    {
        PendingInstaller = installer;
        var window = Application.Current?.MainWindow;
        window?.Close();
        if (window is { IsVisible: true })
            PendingInstaller = null;
    }

    /// <summary>Lance l'installeur téléchargé, à appeler à la sortie de HAICtor.</summary>
    public static void LaunchPendingInstaller()
    {
        if (PendingInstaller is not { } installer || !File.Exists(installer))
            return;
        PendingInstaller = null;
        ShellLauncher.TryStart(installer, InstallerArguments);
    }

    private static void ShowMessage(string text) =>
        new HaictorDialog(Localizer.Instance["Check for updates"], HaictorDialog.MessageText(text), [DialogButton.Ok]).ShowModal();
}
