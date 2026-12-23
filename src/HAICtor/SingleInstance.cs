using System.Windows;
using HAICtor.Core.Diagnostics;

namespace HAICtor;

/// <summary>
/// Une seule instance de HAICtor par session Windows : un second lancement rappelle la fenêtre de la première
/// (restaurée, au premier plan) puis se ferme. Le nom du verrou est repris par AppMutex dans installer\HAICtor.iss.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string Name = @"Local\HAICtor-3A7ED961-E422-4D3A-8D6F-B98B3243C23E";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showRequest;
    private RegisteredWaitHandle? _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle showRequest)
    {
        _mutex = mutex;
        _showRequest = showRequest;
    }

    /// <summary>
    /// Verrou pris par la première instance ; null si HAICtor est déjà ouvert : sa fenêtre est alors rappelée et
    /// l'instance en cours doit se fermer.
    /// </summary>
    public static SingleInstance? Acquire()
    {
        var mutex = new Mutex(true, Name, out var first);
        var showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, Name + "-Afficher");
        if (first)
            return new SingleInstance(mutex, showRequest);
        Log.Info("HAICtor déjà ouvert : fenêtre existante rappelée, fermeture");
        NativeMethods.AllowSetForegroundWindow(NativeMethods.AnyProcess);
        showRequest.Set();
        showRequest.Dispose();
        mutex.Dispose();
        return null;
    }

    /// <summary>HAICtor est ouvert dans cette session Windows.</summary>
    public static bool IsRunning()
    {
        if (!Mutex.TryOpenExisting(Name, out var mutex))
            return false;
        mutex.Dispose();
        return true;
    }

    /// <summary>
    /// Rappel de <paramref name="window"/> à chaque nouveau lancement de HAICtor, puis <paramref name="shown"/> (demandes
    /// déposées par ce lancement).
    /// </summary>
    public void ShowOnRequest(Window window, Action shown) =>
        _wait = ThreadPool.RegisterWaitForSingleObject(_showRequest, (_, _) => window.Dispatcher.BeginInvoke(() =>
        {
            window.Show();
            window.BringToFront();
            shown();
        }), null, Timeout.Infinite, executeOnlyOnce: false);

    /// <summary>Verrou rendu (sur le fil qui l'a pris), avant le lancement d'une mise à jour qui le vérifie.</summary>
    public void Dispose()
    {
        _wait?.Unregister(null);
        _showRequest.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
