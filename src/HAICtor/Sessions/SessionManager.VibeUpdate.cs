using System.Diagnostics;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Prerequisites;

namespace HAICtor.Sessions;

/// <summary>
/// Mise à jour de Mistral Vibe : ses programmes ne peuvent pas être remplacés tant qu'ils tournent (uv supprime alors une
/// partie des lanceurs et s'arrête). Ceux de HAICtor sont arrêtés avant, et aucun n'est lancé pendant.
/// </summary>
internal sealed partial class SessionManager
{
    /// <summary>Attente des lectures en cours (modèles, forfait, compte), puis de la fin des processus.</summary>
    private static readonly TimeSpan VibeReadsTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan VibeExitTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Accès à Vibe ; remplaçable pour les tests.</summary>
    internal UpdateGate VibeGate { get; init; } = VibeProcess.Gate;

    /// <summary>Processus de Vibe du poste, lancés par HAICtor ou non ; remplaçable pour les tests.</summary>
    internal Func<IReadOnlyList<int>> VibeProcessIds { get; init; } = FindVibeProcesses;

    /// <summary>
    /// Libère Vibe pour son installation ou sa mise à jour : sessions Mistral au repos arrêtées (le message suivant les
    /// reprend), lancements bloqués jusqu'à la libération de l'accord. Refusé, sans rien arrêter, si une session
    /// travaille ou si Vibe tourne hors de HAICtor.
    /// </summary>
    public async Task<UpdateClearance> FreeVibeAsync()
    {
        if (BusyVibe() is { } busy)
            return busy;
        if (await VibeGate.CloseAsync(VibeReadsTimeout) is not { } hold)
            return Refused(Localizer.Instance["Mistral Vibe is still answering HAICtor (account, models or plan). Try again in a moment."]);
        var kept = false;
        try
        {
            // Les processus des lectures à peine finies peuvent encore être listés.
            if (!await WaitForExitAsync(() => VibeProcessIds().Except(_vibe.Values.SelectMany(vibe => vibe.ProcessIds))))
                return RunningOutside();
            // Un tour a pu commencer pendant l'attente.
            if (BusyVibe() is { } started)
                return started;
            foreach (var vibe in _vibe.Values.ToList())
            {
                Log.Info($"Session Mistral \"{vibe.Session.Name}\" arrêtée pour la mise à jour de Vibe");
                // Affichée : son chat reste en place, avec sa saisie.
                if (_shown == vibe.Session)
                    Stop(vibe.Session);
                else
                    StopKeepingDraft(vibe);
            }
            if (!await WaitForExitAsync(VibeProcessIds))
                return RunningOutside();
            kept = true;
            return new UpdateClearance(null, hold);
        }
        finally
        {
            if (!kept)
                hold.Dispose();
        }
    }

    private UpdateClearance? BusyVibe() => _vibe.Values.FirstOrDefault(vibe => !CanStop(vibe)) is { } busy
        ? Refused(Localizer.Instance.Format("the session \"{0}\" is using Mistral Vibe. Wait until it has finished or stop it, then try again.", busy.Session.Name))
        : null;

    private static UpdateClearance RunningOutside() =>
        Refused(Localizer.Instance["Mistral Vibe is running outside HAICtor. Close it, then try again."]);

    private static UpdateClearance Refused(string reason)
    {
        Log.Info($"Mise à jour de Mistral Vibe refusée : {reason}");
        return new UpdateClearance(reason);
    }

    /// <summary>Vrai dès qu'aucun processus n'est listé, faux s'il en reste après <see cref="VibeExitTimeout"/>.</summary>
    private static async Task<bool> WaitForExitAsync(Func<IEnumerable<int>> processIds)
    {
        var elapsed = Stopwatch.StartNew();
        while (processIds().Any())
        {
            if (elapsed.Elapsed > VibeExitTimeout)
                return false;
            await Task.Delay(100);
        }
        return true;
    }

    private static IReadOnlyList<int> FindVibeProcesses()
    {
        var ids = new List<int>();
        foreach (var name in (string[])["vibe", "vibe-acp", "vibe-app-server"])
            foreach (var process in Process.GetProcessesByName(name))
                using (process)
                    ids.Add(process.Id);
        return ids;
    }
}
