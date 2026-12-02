namespace HAICtor.Core.Chat.Input;

/// <summary>
/// Messages déjà envoyés dans la session, repris dans la saisie par les flèches (du plus récent au plus ancien) ou
/// cherchés (Ctrl+R). Le brouillon en cours est gardé et revient après le message le plus récent.
/// </summary>
/// <param name="messages">Messages de la session, du plus ancien au plus récent.</param>
public sealed class PromptHistory(Func<IEnumerable<string>> messages)
{
    /// <summary>Rang du message repris en partant du plus récent, -1 hors de l'historique.</summary>
    private int _index = -1;
    private IReadOnlyList<string> _messages = [];
    private string _draft = "";

    public bool IsBrowsing => _index >= 0;

    /// <summary>Message précédent, null s'il n'y en a plus ; <paramref name="draft"/> est gardé au premier appui.</summary>
    public string? Previous(string draft)
    {
        if (_index < 0)
        {
            _messages = Distinct();
            _draft = draft;
        }
        if (_index + 1 >= _messages.Count)
            return null;
        _index++;
        return _messages[_index];
    }

    /// <summary>Message suivant, puis le brouillon gardé ; null hors de l'historique.</summary>
    public string? Next()
    {
        if (_index < 0)
            return null;
        _index--;
        return _index < 0 ? _draft : _messages[_index];
    }

    /// <summary>La saisie a été modifiée à la main : les flèches repartent du message le plus récent.</summary>
    public void Reset() => _index = -1;

    /// <summary>Messages de la session, du plus récent au plus ancien, sans les répétitions.</summary>
    public IReadOnlyList<string> Distinct() =>
        messages().Where(message => message.Trim().Length > 0).Reverse().Distinct().ToList();
}
