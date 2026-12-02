using HAICtor.Core.Activity;
using HAICtor.Core.Model;

namespace HAICtor.Core.Sessions;

/// <summary>
/// Rechargement des plugins et des skills d'une session en cours, sans la redémarrer : /reload-plugins puis
/// /reload-skills, envoyés un à un quand Claude Code est au repos (fin de réponse ou inactif, invite qui lit le
/// clavier, aucun menu ni question, aucun travail de fond). Claude Code qui répond "reload held" : /reload-plugins
/// est renvoyé après la réponse suivante, <see cref="MaxHeld"/> fois au plus.
/// </summary>
public sealed class PluginReload
{
    public const string PluginsCommand = "/reload-plugins";
    public const string SkillsCommand = "/reload-skills";

    /// <summary>Réponse de Claude Code qui garde les changements de plugins pour plus tard.</summary>
    public const string HeldMessage = "reload held, run /reload-plugins to apply it";

    /// <summary>Nombre de renvois après un "reload held".</summary>
    public const int MaxHeld = 3;

    /// <summary>Attente entre deux commandes, le temps que Claude Code traite la première.</summary>
    public static readonly TimeSpan CommandGap = TimeSpan.FromSeconds(2);

    /// <summary>Attente après /reload-plugins avant de lire sa réponse à l'écran.</summary>
    public static readonly TimeSpan AnswerDelay = TimeSpan.FromSeconds(3);

    private readonly List<string> _commands = [];
    private DateTimeOffset? _sentAt;
    private bool _afterNextResponse;
    private int _held;

    /// <summary>Commandes encore à envoyer.</summary>
    public IReadOnlyList<string> Commands => _commands;

    /// <summary>Demande un rechargement : les deux commandes, sauf celles déjà en attente.</summary>
    public void Request()
    {
        foreach (var command in new[] { PluginsCommand, SkillsCommand })
            if (!_commands.Contains(command))
                _commands.Add(command);
        _afterNextResponse = false;
        _held = 0;
    }

    /// <summary>Commande à envoyer maintenant, null si rien n'attend ou si Claude Code n'est pas au repos.</summary>
    public string? Next(SessionActivity activity, bool inputReady, DateTimeOffset now)
    {
        if (_commands.Count == 0 || _afterNextResponse || !inputReady || activity.Hooks is null || activity.Starting
            || activity.AsksInTerminal || now - _sentAt < CommandGap)
            return null;
        return activity.StateAt(now) is SessionState.Idle or SessionState.Finished ? _commands[0] : null;
    }

    /// <summary><paramref name="command"/> est parti à <paramref name="now"/>.</summary>
    public void Sent(string command, DateTimeOffset now)
    {
        _commands.Remove(command);
        _sentAt = now;
    }

    /// <summary>
    /// Écran relu après /reload-plugins : s'il garde les changements pour plus tard, la commande repart après la
    /// réponse suivante. Vrai si elle est remise en attente.
    /// </summary>
    public bool CheckAnswer(string screenText)
    {
        if (!screenText.Contains(HeldMessage, StringComparison.Ordinal) || _held >= MaxHeld)
            return false;
        _held++;
        if (!_commands.Contains(PluginsCommand))
            _commands.Insert(0, PluginsCommand);
        _afterNextResponse = true;
        return true;
    }

    /// <summary>Une réponse de Claude est finie (hook Stop) : une commande gardée pour après peut partir.</summary>
    public void OnResponseFinished() => _afterNextResponse = false;
}
