namespace HAICtor.Terminal.Processes;

/// <summary>
/// Commande à lancer dans une pseudo-console.
/// </summary>
/// <param name="FileName">Exécutable : chemin complet ou nom cherché dans le PATH (extensions de PATHEXT comprises).</param>
/// <param name="Arguments">Arguments, un par élément, échappés automatiquement.</param>
/// <param name="WorkingDirectory">Dossier de travail, ou null pour celui de l'application.</param>
/// <param name="Environment">Variables ajoutées ou remplacées (valeur null : variable retirée).</param>
public sealed record TerminalLaunchSpec(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string?>? Environment = null)
{
    /// <summary>Variables d'environnement du processus lancé : celles de l'application, complétées par <see cref="Environment"/>.</summary>
    public SortedDictionary<string, string> BuildEnvironment()
    {
        var result = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
        {
            result[(string)entry.Key] = (string?)entry.Value ?? string.Empty;
        }

        if (Environment is not null)
        {
            foreach (var (name, value) in Environment)
            {
                if (value is null)
                {
                    result.Remove(name);
                }
                else
                {
                    result[name] = value;
                }
            }
        }

        return result;
    }
}
