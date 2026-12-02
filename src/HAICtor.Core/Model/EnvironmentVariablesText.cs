namespace HAICtor.Core.Model;

/// <summary>
/// Saisie des variables d'environnement sous forme de texte, une ligne NOM=valeur par variable.
/// Lignes vides et lignes commençant par # ignorées.
/// </summary>
public static class EnvironmentVariablesText
{
    public static string Format(IReadOnlyDictionary<string, string> variables) =>
        string.Join(Environment.NewLine, variables.Select(v => $"{v.Key}={v.Value}"));

    /// <summary>Analyse le texte. En cas d'erreur, renvoie null et le numéro (base 1) de la première ligne fautive.</summary>
    public static Dictionary<string, string>? Parse(string text, out int errorLine)
    {
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
                continue;
            var separator = line.IndexOf('=');
            var name = separator > 0 ? line[..separator].Trim() : "";
            if (name.Length == 0 || name.Any(char.IsWhiteSpace))
            {
                errorLine = i + 1;
                return null;
            }
            variables[name] = line[(separator + 1)..];
        }
        errorLine = 0;
        return variables;
    }
}
