using System.Globalization;
using System.Text;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;

namespace HAICtor.Core.ViewModels;

/// <summary>
/// Point de situation "Fais le point" du tableau de bord : état des cartes envoyé au modèle du résumé, qui répond en
/// deux ou trois phrases à lire à voix haute.
/// </summary>
public static class DashboardBriefing
{
    /// <summary>Délai maximal de la réponse ; au-delà, rien n'est dit.</summary>
    public static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(30);

    private const string Instructions =
        "You give a spoken status update of the user's Claude Code sessions listed below. Answer in {0} with two or " +
        "three sentences written to be read aloud, at most 50 words in all, and nothing else: no list, no Markdown, no " +
        "path, no code. Start with the sessions waiting for the user, the oldest first, saying why they wait; then " +
        "what the working sessions are doing; mention the finished ones last, briefly. Use the session names as given.";

    /// <summary>Consigne et état des cartes, une ligne par session, dans l'ordre des bandes.</summary>
    public static string Prompt(IEnumerable<DashboardCard> cards, DateTimeOffset now)
    {
        var text = new StringBuilder(string.Format(CultureInfo.InvariantCulture, Instructions,
            Localizer.Instance.IsFrench ? "French" : "English"));
        text.Append("\n\nSessions:");
        foreach (var card in cards)
            text.Append("\n- ").Append(Line(card, now));
        return text.ToString();
    }

    /// <summary>"Name (place): waiting for 12 min, reason: permission; done: ...; left: ...".</summary>
    public static string Line(DashboardCard card, DateTimeOffset now)
    {
        var minutes = (int)(now - card.Since).TotalMinutes;
        var parts = new List<string>
        {
            card.State switch
            {
                SessionState.WaitingForInput => $"waiting for the user for {minutes} min, reason: {Reason(card)}",
                SessionState.Running => $"working for {minutes} min",
                _ => $"finished {minutes} min ago, not read yet",
            },
        };
        if (card.State == SessionState.Running && card.Chat?.Work.Message is { Length: > 0 } action)
            parts.Add("current action: " + action);
        if (card.Session.Summary is { } summary)
        {
            parts.Add("done: " + summary.Done);
            parts.Add("left: " + summary.Left);
            if (card.State == SessionState.WaitingForInput && summary.Say is { Length: > 0 } say)
                parts.Add("waits because it " + say);
        }
        var place = card.Place.Length > 0 ? $" ({card.Place})" : "";
        return $"{card.Name}{place}: {string.Join("; ", parts)}";
    }

    private static string Reason(DashboardCard card) => card.Chat switch
    {
        { Permissions.Count: > 0 } => "permission to use a tool",
        { PendingQuestion: not null } => "question",
        _ => "answer finished",
    };

    /// <summary>Réponse du modèle nettoyée (gras, guillemets, lignes jointes), null si elle est vide.</summary>
    public static string? Clean(string? output)
    {
        if (output is null)
            return null;
        var text = string.Join(" ", output.Split('\n').Select(line => line.Trim().Replace("**", "")).Where(line => line.Length > 0))
            .Trim('"', ' ');
        return text.Length > 0 ? text : null;
    }
}
