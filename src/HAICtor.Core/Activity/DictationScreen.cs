namespace HAICtor.Core.Activity;

/// <summary>
/// Saisie de Claude Code lue pour la dictée : texte écrit en clair (dicté, ou resté d'une frappe), sans le niveau du
/// micro ; écoute en cours ("listening…") ; niveau du micro, de 0 à 7 (-1 hors écoute) ; fin sans parole reconnue.
/// </summary>
public sealed record DictationScreen(string Text, bool Listening = false, int Level = -1, bool NoSpeech = false)
{
    /// <summary>Saisie vide, sans dictée.</summary>
    public static readonly DictationScreen Empty = new("");
}
