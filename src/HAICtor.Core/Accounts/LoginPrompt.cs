using System.Text.RegularExpressions;

namespace HAICtor.Core.Accounts;

/// <summary>
/// Repère dans la sortie du terminal de Claude Code le message de connexion absente ou expirée
/// ("Not logged in · Run /login", "Login expired · Please run /login"). Les séquences d'échappement sont retirées et
/// la fin du morceau précédent est gardée, le message pouvant arriver en plusieurs morceaux.
/// </summary>
public sealed partial class LoginPrompt
{
    private const int CarryLength = 64;

    private static readonly string[] Markers = ["Not logged in", "Login expired", "Please run /login", "· Run /login"];

    private string _carry = "";
    private volatile bool _stopped;

    /// <summary>Le message a été vu.</summary>
    public bool Detected { get; private set; }

    /// <summary>Plus rien n'est analysé (fenêtre de démarrage passée, conversation commencée).</summary>
    public void Stop() => _stopped = true;

    /// <summary>Analyse un morceau de sortie ; vrai la première fois que le message apparaît.</summary>
    public bool Feed(string output)
    {
        if (_stopped || Detected)
            return false;
        var text = _carry + Escapes().Replace(CursorForward().Replace(output, " "), "");
        _carry = text.Length > CarryLength ? text[^CarryLength..] : text;
        if (!Markers.Any(marker => text.Contains(marker, StringComparison.Ordinal)))
            return false;
        Detected = true;
        return true;
    }

    // Déplacement du curseur vers la droite, utilisé par le terminal à la place d'espaces.
    [GeneratedRegex(@"\x1B\[\d*C")]
    private static partial Regex CursorForward();

    // Séquences CSI et OSC du terminal, puis caractères de contrôle.
    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(\x07|\x1B\\)|\x1B[@-_]|[\x00-\x08\x0B-\x1F]")]
    private static partial Regex Escapes();
}
