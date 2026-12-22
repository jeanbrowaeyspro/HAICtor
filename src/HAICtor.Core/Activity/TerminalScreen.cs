using System.Text.RegularExpressions;
using static HAICtor.Core.ClaudeCode.ClaudeCodeFormat;

namespace HAICtor.Core.Activity;

/// <summary>Ligne visible du terminal : son texte, et la position dans ce texte du premier caractère atténué (-1 : aucun).</summary>
public readonly record struct ScreenRow(string Text, int DimStart = -1);

/// <summary>
/// Ce que montre l'écran de Claude Code et qu'aucun hook ni le .jsonl ne donnent : la suggestion de réponse,
/// écrite en atténué dans sa saisie vide à la fin d'un tour (Tab l'accepte), seulement à l'écran avant d'être
/// acceptée ; la saisie visible ou cachée ; un menu qui attend un choix (confiance du dossier, question, autorisation
/// posée dans le terminal, /model...), qui remplace la saisie et finit par une ligne d'aide "... Esc to cancel". Le
/// déroulement d'un tour (étapes, réponse, jetons) ne s'y lit pas : il vient du .jsonl et des hooks.
/// </summary>
public sealed partial record TerminalScreen(string? Suggestion = null, bool InputBox = false, bool Menu = false)
{
    public static readonly TerminalScreen Blank = new();

    /// <summary>Écran du retour en arrière (/rewind), qui remplace la saisie ; null pour tout autre écran.</summary>
    public RewindMenu? Rewind { get; init; }

    /// <summary>Menu à l'écran lu de façon générale, pour une carte qui y répond d'un clic ; null sans menu ou s'il ne se lit pas.</summary>
    public TerminalMenu? Choices { get; init; }

    /// <summary>
    /// Aide en dernière ligne d'un écran pris pour un menu mais sans pointeur ; null sinon. Image passagère ou écran
    /// que HAICtor ne sait pas lire : la session décide s'il s'agit d'un écart de format (<see cref="ClaudeCode.FormatDrift"/>).
    /// </summary>
    public string? PointerlessMenuHelp { get; init; }

    /// <summary>Écran du premier lancement de Claude Code (thème, connexion...), qui attend une réponse dans le terminal.</summary>
    public bool Setup { get; init; }

    /// <summary>Texte écrit dans la saisie et état de la dictée ; null sans saisie, ou saisie vide hors dictée.</summary>
    public DictationScreen? Dictation { get; init; }

    /// <summary>Lit les lignes visibles du terminal, de haut en bas.</summary>
    public static TerminalScreen Read(IReadOnlyList<ScreenRow> rows)
    {
        var input = InputRow(rows);
        var menu = input < 0 && ShowsMenu(rows);
        return new(ReadSuggestion(rows, input), input >= 0, menu)
        {
            Rewind = input < 0 ? RewindMenu.Read(rows) : null,
            Choices = menu ? TerminalMenu.Read(rows) : null,
            PointerlessMenuHelp = menu && TerminalMenu.PointerRow(rows, out _) < 0 ? rows.Last(row => row.Text.Trim().Length > 0).Text.Trim() : null,
            Setup = input < 0 && rows.Any(row => Screen.SetupTexts.Any(text => row.Text.Contains(text, StringComparison.Ordinal))),
            Dictation = ReadDictation(rows, input),
        };
    }

    /// <summary>
    /// Saisie de la ligne <paramref name="input"/> au trait du bas : texte en clair après l'invite puis des lignes en
    /// retrait, raccordées par une espace (celle de la coupure n'est pas affichée), dernier caractère pris pour le
    /// niveau du micro s'il en est un ; message de la dictée au-dessus du trait du haut ou sous le trait du bas.
    /// </summary>
    private static DictationScreen? ReadDictation(IReadOnlyList<ScreenRow> rows, int input)
    {
        if (input < 0)
            return null;
        var first = Clear(rows[input]);
        var parts = new List<string> { first.StartsWith(Screen.Pointer, StringComparison.Ordinal) ? first[Screen.Pointer.Length..].Trim() : "" };
        var bottom = input + 1;
        for (; bottom < rows.Count && !IsRule(rows[bottom]); bottom++)
            parts.Add(Clear(rows[bottom]).Trim());
        var text = string.Join(' ', parts.Where(part => part.Length > 0));
        var level = text.Length == 0 ? -1 : Voice.LevelChars.IndexOf(text[^1]);
        if (level >= 0)
            text = text[..^1].TrimEnd();
        var dictation = new DictationScreen(text, ShowsMessage(rows, input, bottom, Voice.Listening), level, ShowsMessage(rows, input, bottom, Voice.NoSpeech));
        return dictation == DictationScreen.Empty ? null : dictation;
    }

    /// <summary>
    /// Message de la dictée, aligné à droite : seul sur la ligne au-dessus du trait du haut, ou en fin d'une ligne sous
    /// le trait du bas (<paramref name="bottom"/>), après la barre d'état et au moins deux espaces.
    /// </summary>
    private static bool ShowsMessage(IReadOnlyList<ScreenRow> rows, int input, int bottom, string message) =>
        (input >= 2 && rows[input - 2].Text.Trim() == message)
        || rows.Skip(bottom + 1).Any(row => row.Text.Trim() == message || row.Text.TrimEnd().EndsWith("  " + message, StringComparison.Ordinal));

    /// <summary>Texte en clair d'une ligne, avant son texte atténué (suggestion, aide).</summary>
    private static string Clear(ScreenRow row) => row.DimStart >= 0 ? row.Text[..row.DimStart] : row.Text;

    /// <summary>
    /// Ligne de la saisie : la dernière qui commence par l'invite juste sous un trait ; -1 sans saisie à l'écran. Dans
    /// un menu, le choix numéroté sous le trait ("❯ 4. Chat about this") n'en est pas une.
    /// </summary>
    private static int InputRow(IReadOnlyList<ScreenRow> rows)
    {
        var menuHelp = ShowsMenu(rows);
        for (var index = rows.Count - 1; index > 0; index--)
            if (rows[index].Text.StartsWith(Screen.Pointer, StringComparison.Ordinal) && IsRule(rows[index - 1])
                && !(menuHelp && MenuChoice().IsMatch(rows[index].Text)))
                return index;
        return -1;
    }

    /// <summary>
    /// Menu de Claude Code à l'écran : aide en dernière ligne, ou récapitulatif des réponses ("Review your answers"),
    /// qui n'en a pas, avec un choix pointé.
    /// </summary>
    private static bool ShowsMenu(IReadOnlyList<ScreenRow> rows) =>
        EndsWithMenuHelp(rows) || (rows.Any(row => row.Text.Trim() == Screen.ReviewTitle) && rows.Any(row => MenuChoice().IsMatch(row.Text)));

    /// <summary>La dernière ligne non vide est l'aide d'un menu ("... esc to cancel"), et non celle d'un tour en cours.</summary>
    internal static bool EndsWithMenuHelp(IReadOnlyList<ScreenRow> rows) =>
        rows.LastOrDefault(row => row.Text.Trim().Length > 0).Text is { } help
        && help.Contains(Screen.MenuHelp, StringComparison.OrdinalIgnoreCase)
        && !help.Contains(Screen.WorkingHelp, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("^" + Screen.Pointer + @"\s*\d+\.\s")]
    private static partial Regex MenuChoice();

    internal static bool IsRule(ScreenRow row) => row.Text.TrimStart() is { Length: > 0 } text && text[0] is Screen.Rule or Screen.MenuRule;

    /// <summary>
    /// Texte atténué d'une saisie vide (rien de tapé avant), sur une ou plusieurs lignes jusqu'au trait du bas,
    /// hors textes d'aide de Claude Code.
    /// </summary>
    private static string? ReadSuggestion(IReadOnlyList<ScreenRow> rows, int input)
    {
        if (input < 0 || rows[input] is not { DimStart: > 0 } first || first.Text[..first.DimStart].Trim() != Screen.Pointer)
            return null;
        var parts = new List<string> { first.Text[first.DimStart..].Trim() };
        for (var index = input + 1; index < rows.Count && !IsRule(rows[index]); index++)
        {
            if (rows[index].DimStart < 0 && rows[index].Text.Trim().Length > 0)
                return null;
            parts.Add(rows[index].Text.Trim());
        }
        var text = string.Join(' ', parts.Where(part => part.Length > 0));
        return text.Length == 0 || text.EndsWith(Ellipsis, StringComparison.Ordinal)
            || Screen.HintStarts.Any(start => text.StartsWith(start, StringComparison.Ordinal)) ? null : text;
    }
}
