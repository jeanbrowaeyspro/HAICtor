using System.Text;

namespace HAICtor.Core.Sync;

/// <summary>
/// Construction d'une ligne de commande Windows : chaque argument est protégé selon les règles de CommandLineToArgvW.
/// Un script .cmd ou .bat (Claude Code installé par npm) passe par l'interpréteur de commandes : ses arguments sont
/// aussi protégés contre l'interprétation de cmd.
/// </summary>
public static class CommandLine
{
    private static readonly string[] ScriptExtensions = [".cmd", ".bat"];

    /// <summary>Caractères que cmd interprète hors guillemets, ou qui séparent les arguments d'un script.</summary>
    private static readonly char[] ShellSpecials = [' ', '\t', '"', '&', '|', '<', '>', '^', '(', ')', '%', '!', ',', ';', '='];

    /// <summary>Interpréteur de commandes de HAICtor (ComSpec).</summary>
    public static string Shell => Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";

    public static string Join(IEnumerable<string> arguments) => string.Join(' ', arguments.Select(Quote));

    /// <summary>Vrai pour un script .cmd ou .bat, qui ne se lance que par l'interpréteur de commandes.</summary>
    public static bool IsScript(string file) =>
        ScriptExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Arguments de l'interpréteur de commandes qui lancent le script avec une ligne d'arguments déjà construite :
    /// /s retire le premier et le dernier guillemet, le reste est exécuté tel quel.
    /// </summary>
    public static string ScriptArguments(string script, string arguments) => $"/d /s /c \"\"{script}\" {arguments}\"";

    /// <summary>Arguments de l'interpréteur de commandes qui lancent le script avec ces arguments, chacun protégé.</summary>
    public static string ScriptArguments(string script, IEnumerable<string> arguments) =>
        ScriptArguments(script, string.Join(' ', arguments.Select(QuoteForScript)));

    /// <summary>
    /// Argument d'un script : entre guillemets dès qu'il contient un caractère que cmd interprète, guillemet intérieur
    /// doublé (cmd ne bascule pas hors des guillemets, le programme lancé lit un guillemet), % remplacé par
    /// %%cd:~,% (cmd ne développe pas la variable et rend un %). Un saut de ligne terminerait la commande : refusé,
    /// un texte sur plusieurs lignes passe par l'entrée standard.
    /// </summary>
    public static string QuoteForScript(string argument)
    {
        if (argument.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException("Un argument passé à un script ne peut pas contenir de saut de ligne.", nameof(argument));
        if (argument.Length > 0 && argument.IndexOfAny(ShellSpecials) < 0)
            return argument;
        var builder = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            builder.Append('\\', c == '"' ? backslashes * 2 : backslashes);
            builder.Append(c switch
            {
                '"' => "\"\"",
                '%' => "%%cd:~,%",
                _ => c.ToString(),
            });
            backslashes = 0;
        }
        return builder.Append('\\', backslashes * 2).Append('"').ToString();
    }

    /// <summary>Arguments d'une ligne saisie : séparés par des espaces, un texte entre guillemets reste d'un seul tenant.</summary>
    public static IReadOnlyList<string> Split(string line)
    {
        var arguments = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        var started = false;
        foreach (var c in line)
        {
            if (c == '"')
            {
                quoted = !quoted;
                started = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (started)
                    arguments.Add(current.ToString());
                current.Clear();
                started = false;
            }
            else
            {
                current.Append(c);
                started = true;
            }
        }
        if (started)
            arguments.Add(current.ToString());
        return arguments;
    }

    public static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0)
            return argument;
        var builder = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            // Les barres obliques inverses qui précèdent un guillemet sont doublées, le guillemet est protégé.
            builder.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
            backslashes = 0;
        }
        return builder.Append('\\', backslashes * 2).Append('"').ToString();
    }
}
