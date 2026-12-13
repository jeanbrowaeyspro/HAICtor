using System.Text.RegularExpressions;
using static HAICtor.Core.ClaudeCode.ClaudeCodeFormat;

namespace HAICtor.Core.Activity;

/// <summary>
/// Écran du retour en arrière de Claude Code (/rewind, Échap Échap) : liste des messages de l'utilisateur, ou
/// confirmation du message choisi avec ses options (restaurer la conversation, le code, les deux...). La ligne choisie
/// commence par le pointeur "❯". Seules les lignes sous le dernier trait sont lues. Lignes comparées par valeur : deux écrans égaux n'en font qu'un.
/// </summary>
/// <param name="Confirm">Écran de confirmation (options numérotées), et non liste des messages.</param>
/// <param name="Empty">Rien à quoi revenir ("Nothing to rewind to yet.").</param>
/// <param name="Focused">Texte de la ligne choisie, sans pointeur ni numéro ; null si aucune ligne ne l'est.</param>
/// <param name="Options">Libellés des options de la confirmation, un par ligne, dans l'ordre.</param>
/// <param name="Body">Lignes non vides de l'écran, mises bout à bout.</param>
public sealed partial record RewindMenu(bool Confirm, bool Empty, string? Focused, string Options, string Body)
{
    [GeneratedRegex(@"^\d+\.\s+")]
    private static partial Regex Number();

    /// <summary>Écran du retour en arrière parmi les lignes visibles du terminal, ou null.</summary>
    public static RewindMenu? Read(IReadOnlyList<ScreenRow> rows)
    {
        // Sous le dernier trait : le menu s'affiche sous la conversation, dont les messages commencent aussi par le pointeur.
        var top = rows.Count - 1;
        while (top >= 0 && !TerminalScreen.IsRule(rows[top]))
            top--;
        var lines = rows.Skip(top + 1).Select(row => row.Text.Trim()).Where(text => text.Length > 0).ToList();
        var confirm = lines.Any(line => Rewind.ConfirmTexts.Any(text => line.Contains(text, StringComparison.Ordinal)));
        var empty = lines.Any(line => line.Contains(Rewind.EmptyText, StringComparison.Ordinal));
        if (!confirm && !empty && !lines.Any(line => line == Rewind.Title || line.Contains(Rewind.Subtitle, StringComparison.Ordinal)))
            return null;
        string? focused = null;
        var options = new List<string>();
        foreach (var line in lines)
        {
            var pointed = line.StartsWith(Screen.Pointer, StringComparison.Ordinal);
            var text = pointed ? line[Screen.Pointer.Length..].TrimStart() : line;
            var number = Number().Match(text);
            if (number.Success)
                text = text[number.Length..];
            if (pointed)
                focused ??= text;
            if (confirm && number.Success)
                options.Add(text);
        }
        return new RewindMenu(confirm, empty, focused, string.Join('\n', options), string.Join('\n', lines));
    }

    /// <summary>Libellés des options de la confirmation.</summary>
    public IReadOnlyList<string> OptionList => Options.Length == 0 ? [] : Options.Split('\n');

    /// <summary>Rang de l'option choisie de la confirmation ; -1 si aucune.</summary>
    public int FocusedOption => Focused is null ? -1 : OptionList.ToList().IndexOf(Focused);
}
