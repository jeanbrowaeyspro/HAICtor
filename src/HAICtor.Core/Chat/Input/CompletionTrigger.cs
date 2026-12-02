namespace HAICtor.Core.Chat.Input;

public enum TriggerKind
{
    /// <summary>"/" en début de saisie : commandes et skills.</summary>
    Command,

    /// <summary>"@" en début de mot : fichiers et dossiers du projet.</summary>
    Mention,

    /// <summary>Ctrl+R : messages déjà envoyés, cherchés d'après toute la saisie.</summary>
    History,
}

/// <summary>Mot de la saisie qui ouvre la liste : de <see cref="Start"/> à <see cref="End"/>, texte cherché <see cref="Query"/>.</summary>
public readonly record struct CompletionTrigger(TriggerKind Kind, int Start, int End, string Query)
{
    /// <summary>
    /// Mot sous le curseur qui ouvre une liste : "/commande" en début de saisie tant que le curseur n'a pas passé
    /// d'espace, ou "@chemin" (@"chemin" commencé) en début de mot. Null sinon.
    /// </summary>
    public static CompletionTrigger? Find(string text, int caret)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        if (text.StartsWith('/') && caret > 0 && !text[..caret].Any(char.IsWhiteSpace))
            return new(TriggerKind.Command, 0, WordEnd(text, caret), text[1..caret]);

        var start = caret;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1]))
            start--;
        if (start == caret || text[start] != '@')
            return null;
        var query = text[(start + 1)..caret];
        if (query.StartsWith('"'))
            query = query[1..];
        return query.Contains('"') ? null : new(TriggerKind.Mention, start, WordEnd(text, caret), query);
    }

    /// <summary>Saisie avec le mot remplacé par <paramref name="replacement"/> et position du curseur juste après.</summary>
    public (string Text, int Caret) Replace(string text, string replacement)
    {
        var rest = text[Math.Min(End, text.Length)..];
        if (replacement.EndsWith(' ') && rest.StartsWith(' '))
            rest = rest[1..];
        return (text[..Start] + replacement + rest, Start + replacement.Length);
    }

    private static int WordEnd(string text, int caret)
    {
        var end = caret;
        while (end < text.Length && !char.IsWhiteSpace(text[end]))
            end++;
        return end;
    }
}
