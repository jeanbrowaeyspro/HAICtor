using HAICtor.Core.Localization;
using HAICtor.Core.Model;

namespace HAICtor.Core.ViewModels;

/// <summary>
/// Urgence des états de session, pour la pastille d'un élément replié : question ou autorisation en attente, puis
/// réponse pas encore vue, puis travail en cours, puis session inactive, puis terminée.
/// </summary>
public static class SessionStateRollup
{
    public static int Urgency(SessionState state) => state switch
    {
        SessionState.WaitingForInput => 4,
        SessionState.Finished => 3,
        SessionState.Running => 2,
        SessionState.Idle => 1,
        _ => 0,
    };

    /// <summary>État le plus urgent, null s'il n'y a aucune session.</summary>
    public static SessionState? MostUrgent(IEnumerable<SessionState> states)
    {
        SessionState? mostUrgent = null;
        foreach (var state in states)
        {
            if (mostUrgent is null || Urgency(state) > Urgency(mostUrgent.Value))
                mostUrgent = state;
            if (state == SessionState.WaitingForInput)
                break;
        }
        return mostUrgent;
    }

    /// <summary>Info-bulle de la pastille d'un élément replié.</summary>
    public static string? ToolTip(SessionState? state) => state switch
    {
        SessionState.WaitingForInput => Localizer.Instance["A session is waiting for your answer"],
        SessionState.Finished => Localizer.Instance["A session has a new reply"],
        SessionState.Running => Localizer.Instance["A session is working"],
        SessionState.Idle => Localizer.Instance["No session is working"],
        SessionState.Ended => Localizer.Instance["No session is running"],
        _ => null,
    };
}
