using HAICtor.Core.Diagnostics;
using HAICtor.Core.Extensions;
using HAICtor.Core.Sessions;

namespace HAICtor.Sessions;

/// <summary>
/// Rechargement des plugins dans les sessions en cours : plugins installés, mis à jour, activés ou retirés (onglet
/// Extensions, ou dossier de config modifié hors de HAICtor). Chaque session recharge dès qu'elle est au repos.
/// </summary>
internal sealed class SessionPluginReloads : IDisposable
{
    private readonly SessionManager _sessions;
    private readonly PluginInstallWatcher _watcher = new();

    public SessionPluginReloads(SessionManager sessions)
    {
        _sessions = sessions;
        _watcher.Changed += configDirectory => sessions.Dispatcher.BeginInvoke(() => Reload(configDirectory));
    }

    /// <summary>Session lancée : son dossier de config est surveillé.</summary>
    public void Watch(ActiveSession active)
    {
        if (active.ConfigDirectory is { } configDirectory)
            _watcher.Watch(configDirectory);
    }

    /// <summary>Toutes les sessions en cours rechargent leurs plugins.</summary>
    public void ReloadAll()
    {
        foreach (var active in _sessions.Active)
            Reload(active);
    }

    /// <summary>Plugins installés changés dans un dossier de config : les sessions qui l'utilisent les rechargent.</summary>
    private void Reload(string configDirectory)
    {
        foreach (var active in _sessions.Active)
            if (string.Equals(active.ConfigDirectory, configDirectory, StringComparison.OrdinalIgnoreCase))
                Reload(active);
    }

    private void Reload(ActiveSession active)
    {
        active.PluginReload.Request();
        Send(active);
    }

    /// <summary>
    /// Commande de rechargement suivante envoyée si la session est au repos ; réponse de /reload-plugins relue à
    /// l'écran peu après (<see cref="PluginReload.CheckAnswer"/>), et commande suivante tentée après l'intervalle.
    /// </summary>
    public void Send(ActiveSession active)
    {
        var now = DateTimeOffset.Now;
        if (_sessions.Find(active.Session) != active || active.PluginReload.Next(active.Activity, active.IsInputReady, now) is not { } command)
            return;
        active.PluginReload.Sent(command, now);
        active.SendQuietCommandAsync(command).Forget();
        if (command == PluginReload.PluginsCommand)
            After(PluginReload.AnswerDelay, () => active.PluginReload.CheckAnswer(active.ScreenText()));
        if (active.PluginReload.Commands.Count > 0)
            After(PluginReload.CommandGap, () => Send(active));
    }

    /// <summary>Action sur le fil de l'interface après le délai.</summary>
    private void After(TimeSpan delay, Action action) =>
        _ = Task.Delay(delay).ContinueWith(_ => _sessions.Dispatcher.BeginInvoke(action), TaskScheduler.Default);

    public void Dispose() => _watcher.Dispose();
}
