using HAICtor.Core.Diagnostics;

namespace HAICtor.Core.Accounts;

/// <summary>
/// Dictée permise ou non par le compte de Claude Code (<see cref="ClaudeStatus.AllowsDictation"/>), lue une fois par
/// dossier de config (variable CLAUDE_CONFIG_DIR de la session) et gardée ; relue au besoin suivant si elle n'a pas
/// pu l'être.
/// </summary>
/// <param name="createAuth">Connexion de Claude Code avec les variables d'environnement de la session.</param>
public sealed class DictationAccounts(Func<IReadOnlyDictionary<string, string>, IClaudeAuth> createAuth)
{
    private const string ConfigDirVariable = "CLAUDE_CONFIG_DIR";

    private readonly Dictionary<string, Task<bool?>> _checks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Vrai si la dictée est permise, faux si le compte ne la permet pas, null si ce n'est pas connu.</summary>
    public async Task<bool?> AllowsDictationAsync(IReadOnlyDictionary<string, string> variables)
    {
        var key = variables.TryGetValue(ConfigDirVariable, out var folder) ? folder : "";
        if (!_checks.TryGetValue(key, out var check))
            _checks[key] = check = ReadAsync(variables);
        var allows = await check;
        if (allows is null)
            _checks.Remove(key);
        return allows;
    }

    private async Task<bool?> ReadAsync(IReadOnlyDictionary<string, string> variables)
    {
        try
        {
            var auth = createAuth(variables);
            return auth.IsAvailable ? (await auth.GetStatusAsync().ConfigureAwait(false))?.AllowsDictation : null;
        }
        catch (Exception exception) when (exception is ClaudeAuthException or IOException or InvalidOperationException
                                                       or System.ComponentModel.Win32Exception)
        {
            Log.Warning("Mode de connexion de Claude Code illisible pour la dictée", exception);
            return null;
        }
    }
}
