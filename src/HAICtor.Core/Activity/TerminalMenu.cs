using System.Text.RegularExpressions;
using static HAICtor.Core.ClaudeCode.ClaudeCodeFormat;

namespace HAICtor.Core.Activity;

/// <summary>
/// Menu de Claude Code à l'écran, quel qu'il soit (confiance du dossier, /model, autorisation posée dans le terminal,
/// question...) : son texte et ses choix, numérotés ou non, autour de la ligne du pointeur "❯". Choix à cocher sans
/// numéro suivis d'un bouton de validation (serveurs MCP du dossier...) : cases lues avec le bouton. Choix à cocher
/// numérotés (question de Claude, qui a sa carte) : pas de menu. Comparé par valeur : deux écrans égaux n'en font qu'un.
/// </summary>
/// <param name="Text">Lignes non vides au-dessus des choix, depuis le dernier trait, une par ligne.</param>
/// <param name="Options">Libellés des choix, sans pointeur, numéro ni case, un par ligne.</param>
/// <param name="Focused">Rang du choix sous le pointeur, à partir de 0 ; nombre de choix : bouton de validation.</param>
/// <param name="Checks">Choix à cocher : "1" coché, "0" non, un caractère par choix ; vide sinon.</param>
/// <param name="Submit">Libellé du bouton de validation des choix à cocher ; vide sinon.</param>
public sealed partial record TerminalMenu(string Text, string Options, int Focused, string Checks = "", string Submit = "")
{
    /// <summary>Lignes de texte gardées au plus, celles du bas.</summary>
    public const int MaxTextLines = 12;

    /// <summary>Libellés des choix, dans l'ordre.</summary>
    public IReadOnlyList<string> OptionList => Options.Split('\n');

    /// <summary>Choix à cocher validés par un bouton.</summary>
    public bool IsMultiSelect => Submit.Length > 0;

    /// <summary>Cases cochées ou non, dans l'ordre des choix ; vide hors choix à cocher.</summary>
    public IReadOnlyList<bool> CheckList => Checks.Select(check => check == '1').ToList();

    /// <summary>Même menu, pointeur ou cases ailleurs ou non.</summary>
    public bool SameAs(TerminalMenu other) => Text == other.Text && Options == other.Options && Submit == other.Submit;

    /// <summary>
    /// Menu des lignes visibles d'un écran qui finit par une aide "... Esc to cancel" (ou sans aide, comme le
    /// récapitulatif des réponses) : le pointeur est la dernière ligne
    /// qui commence par "❯" ; les choix, les lignes voisines au même retrait que le texte du pointeur, numérotées comme
    /// lui ou non (lignes plus en retrait : descriptions, sautées, lignes vides sous le pointeur aussi). Null sans pointeur, avec moins de deux choix ou des cases à cocher
    /// numérotées. Cases sans numéro : bouton de validation en dernière ligne sous elles, pointeur sur lui ou sur une case.
    /// </summary>
    public static TerminalMenu? Read(IReadOnlyList<ScreenRow> rows)
    {
        var pointer = PointerRow(rows, out var help);
        if (pointer < 0)
            return null;
        var line = rows[pointer].Text;
        var after = line.IndexOf(Screen.Pointer, StringComparison.Ordinal) + Screen.Pointer.Length;
        var column = after + (line.Length - after - line[after..].TrimStart().Length);
        var numbered = QuestionMenu.Numbered(line[column..]) is not null;
        bool IsOption(int index) => index != pointer && Indent(rows[index].Text) == column
            && (QuestionMenu.Numbered(rows[index].Text.Trim()) is not null) == numbered;
        bool IsDescription(int index) => Indent(rows[index].Text) > column && !IsRule(rows[index]);
        var first = pointer;
        for (var index = pointer - 1; index >= 0 && (IsOption(index) || IsDescription(index)); index--)
            if (IsOption(index))
                first = index;
        var last = pointer;
        // Lignes vides sautées sous le pointeur : choix final mis à part, comme "Continue" sous des réglages.
        for (var index = pointer + 1; index < help && (IsOption(index) || IsDescription(index) || Indent(rows[index].Text) < 0); index++)
            if (IsOption(index))
                last = index;
        var options = Enumerable.Range(first, last - first + 1).Where(index => index == pointer || IsOption(index))
            .Select(index => BeforePreview(index == pointer ? line[column..] : rows[index].Text.Trim())).ToList();
        if (options.Count < 2)
            return numbered ? null : SubmitFocused(rows, pointer, options[0].Trim());
        var focused = Enumerable.Range(first, pointer - first).Count(IsOption);
        if (numbered)
        {
            var parsed = options.Select(text => QuestionMenu.Numbered(text)!.Value).ToList();
            if (parsed.Any(row => row.Checked is not null))
                return null;
            return Create(rows, first, parsed.Select(row => row.Text), focused);
        }
        var boxes = options.Select(option => QuestionMenu.Checkbox(option.Trim())).ToList();
        if (boxes.All(box => box is null))
            return Create(rows, first, options, focused);
        var submit = LastIndex(help, index => rows[index].Text.Trim().Length > 0);
        if (boxes.Any(box => box is null) || submit <= last)
            return null;
        return Create(rows, first, boxes.Select(box => box!.Value.Text), focused, boxes.Select(box => box!.Value.Checked),
            rows[submit].Text.Trim());
    }

    /// <summary>
    /// Ligne du pointeur d'un menu, la dernière qui commence par lui au-dessus de l'aide ; -1 sans pointeur.
    /// <paramref name="help"/> : ligne de l'aide, nombre de lignes sans aide en bas (récapitulatif des réponses), les
    /// choix allant alors jusqu'à la fin de l'écran.
    /// </summary>
    internal static int PointerRow(IReadOnlyList<ScreenRow> rows, out int help)
    {
        help = TerminalScreen.EndsWithMenuHelp(rows) ? LastIndex(rows.Count, index => rows[index].Text.Trim().Length > 0) : rows.Count;
        return LastIndex(help, index => rows[index].Text.TrimStart().StartsWith(Screen.Pointer, StringComparison.Ordinal));
    }

    /// <summary>
    /// Pointeur sur le bouton de validation, <paramref name="label"/>, sous des cases sans numéro au même retrait :
    /// menu de ces cases, pointeur au rang du bouton ; null sinon.
    /// </summary>
    private static TerminalMenu? SubmitFocused(IReadOnlyList<ScreenRow> rows, int pointer, string label)
    {
        if (QuestionMenu.Checkbox(label) is not null)
            return null;
        var last = LastIndex(pointer, index => rows[index].Text.Trim().Length > 0);
        bool IsBox(int index) => QuestionMenu.Checkbox(rows[index].Text.Trim()) is not null && Indent(rows[index].Text) == Indent(rows[last].Text);
        if (last < 0 || !IsBox(last))
            return null;
        var first = last;
        while (first > 0 && IsBox(first - 1))
            first--;
        var boxes = Enumerable.Range(first, last - first + 1).Select(index => QuestionMenu.Checkbox(rows[index].Text.Trim())!.Value).ToList();
        return Create(rows, first, boxes.Select(box => box.Text), boxes.Count, boxes.Select(box => box.Checked), label);
    }

    /// <summary>Menu des choix commençant à la ligne <paramref name="first"/>, avec le texte au-dessus d'eux.</summary>
    private static TerminalMenu Create(IReadOnlyList<ScreenRow> rows, int first, IEnumerable<string> options, int focused,
        IEnumerable<bool>? checks = null, string submit = "")
    {
        var top = LastIndex(first, index => IsRule(rows[index])) + 1;
        var text = Enumerable.Range(top, first - top).Select(index => rows[index].Text.Trim()).Where(text => text.Length > 0).TakeLast(MaxTextLines);
        return new TerminalMenu(string.Join('\n', text), string.Join('\n', options.Select(option => option.Trim())), focused,
            string.Concat((checks ?? []).Select(check => check ? '1' : '0')), submit);
    }

    /// <summary>
    /// Libellé d'un choix sans le cadre d'aperçu que Claude Code dessine à droite des choix, sur les mêmes lignes
    /// (bord du cadre après au moins deux espaces).
    /// </summary>
    private static string BeforePreview(string text) => PreviewFrame().Match(text) is { Success: true } frame ? text[..frame.Index] : text;

    [GeneratedRegex(@"\s{2,}[┌│└╭╰├]")]
    private static partial Regex PreviewFrame();

    private static int LastIndex(int before, Func<int, bool> match)
    {
        for (var index = before - 1; index >= 0; index--)
            if (match(index))
                return index;
        return -1;
    }

    private static int Indent(string text) => text.Trim().Length == 0 ? -1 : text.Length - text.TrimStart().Length;

    private static bool IsRule(ScreenRow row) => row.Text.TrimStart().StartsWith(Screen.Rule);
}
