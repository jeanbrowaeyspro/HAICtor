using HAICtor.Core.Localization;

namespace HAICtor.Core.Updates;

/// <summary>
/// Ce qui retient une mise à jour téléchargée : sessions au travail, coupées net par l'installation, et saisie en
/// cours (texte non envoyé modifié depuis moins d'une minute, dictée).
/// </summary>
public readonly record struct UpdateWait(int WorkingSessions, bool Typing)
{
    /// <summary>Plus rien ne retient la mise à jour : installation.</summary>
    public bool IsFree => WorkingSessions == 0 && !Typing;

    /// <summary>Texte du bandeau d'attente selon ce qui retient la mise à jour.</summary>
    public string BannerText(string version) => (WorkingSessions, Typing) switch
    {
        (0, true) => Localizer.Instance.Format(
            "The update to version {0} is waiting for you to finish typing. HAICtor will restart on its own 1 min after your last keystroke if the message is not sent. Your text will be put back in the input box.",
            version),
        (_, true) => Localizer.Instance.Format(
            "The update to version {0} is waiting for {1} working session(s) to finish and for you to finish typing. Your text will be put back in the input box.",
            version, WorkingSessions),
        _ => Localizer.Instance.Format(
            "The update to version {0} is waiting for {1} working session(s) to finish. HAICtor will then restart on its own.",
            version, WorkingSessions),
    };
}
