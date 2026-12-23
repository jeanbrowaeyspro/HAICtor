using System.Diagnostics;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;

namespace HAICtor.Sessions;

/// <summary>
/// Mise à jour d'un agent sans terminal : ses programmes ne peuvent pas être remplacés tant qu'ils tournent (uv, pour
/// Vibe, supprime alors une partie des lanceurs et s'arrête). Ceux de HAICtor sont arrêtés avant, et aucun n'est lancé pendant.
/// </summary>
internal sealed partial class SessionManager
{
    /// <summary>Attente des lectures en cours (modèles, forfait, compte), puis de la fin des processus.</summary>
    private static readonly TimeSpan AgentReadsTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AgentExitTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Accès à Vibe ; remplaçable pour les tests.</summary>
    internal UpdateGate VibeGate { get; init; } = VibeProcess.Gate;

    /// <summary>Processus de Vibe du poste, lancés par HAICtor ou non ; remplaçable pour les tests.</summary>
    internal Func<IReadOnlyList<int>> VibeProcessIds { get; init; } = FindVibeProcesses;

    /// <summary>
    /// Libère un agent pour son installation ou sa mise à jour : sessions au repos arrêtées (le message suivant les
    /// reprend), lancements bloqués jusqu'à la libération de l'accord. Refusé, sans rien arrêter, si une session
    /// travaille ou si l'agent tourne hors de HAICtor.
    /// </summary>
    public async Task<UpdateClearance> FreeAgentAsync(SessionProvider provider)
    {
        var kind = KindOf(provider);
        if (Busy(kind) is { } busy)
            return busy;
        if (await kind.Gate.CloseAsync(AgentReadsTimeout) is not { } hold)
            return Refused(kind, Localizer.Instance.Format("{0} is still answering HAICtor (account, models or plan). Try again in a moment.", kind.Name));
        var kept = false;
        try
        {
            // Les processus des lectures à peine finies peuvent encore être listés.
            if (!await WaitForExitAsync(() => kind.ProcessIds().Except(SessionsOf(kind).SelectMany(agent => agent.ProcessIds))))
                return RunningOutside(kind);
            // Un tour a pu commencer pendant l'attente.
            if (Busy(kind) is { } started)
                return started;
            foreach (var agent in SessionsOf(kind))
            {
                Log.Info($"Session {kind.Name} \"{agent.Session.Name}\" arrêtée pour la mise à jour de l'agent");
                // Affichée : son chat reste en place, avec sa saisie.
                if (_shown == agent.Session)
                    Stop(agent.Session);
                else
                    StopKeepingDraft(agent);
            }
            if (!await WaitForExitAsync(kind.ProcessIds))
                return RunningOutside(kind);
            kept = true;
            return new UpdateClearance(null, hold);
        }
        finally
        {
            if (!kept)
                hold.Dispose();
        }
    }

    private List<AgentSession> SessionsOf(AgentKind kind) =>
        _agents.Values.Where(agent => agent.Session.Provider == kind.Provider).ToList();

    private UpdateClearance? Busy(AgentKind kind) => SessionsOf(kind).FirstOrDefault(agent => !CanStop(agent)) is { } busy
        ? Refused(kind, Localizer.Instance.Format("the session \"{0}\" is using {1}. Wait until it has finished or stop it, then try again.",
            busy.Session.Name, kind.Name))
        : null;

    private static UpdateClearance RunningOutside(AgentKind kind) =>
        Refused(kind, Localizer.Instance.Format("{0} is running outside HAICtor. Close it, then try again.", kind.Name));

    private static UpdateClearance Refused(AgentKind kind, string reason)
    {
        Log.Info($"Mise à jour de {kind.Name} refusée : {reason}");
        return new UpdateClearance(reason);
    }

    /// <summary>Vrai dès qu'aucun processus n'est listé, faux s'il en reste après <see cref="AgentExitTimeout"/>.</summary>
    private static async Task<bool> WaitForExitAsync(Func<IEnumerable<int>> processIds)
    {
        var elapsed = Stopwatch.StartNew();
        while (processIds().Any())
        {
            if (elapsed.Elapsed > AgentExitTimeout)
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
