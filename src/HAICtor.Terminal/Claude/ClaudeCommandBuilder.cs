using HAICtor.Terminal.Processes;

namespace HAICtor.Terminal.Claude;

/// <summary>
/// Construit la commande qui lance Claude Code en mode interactif dans une pseudo-console.
/// </summary>
public sealed class ClaudeCommandBuilder
{
    /// <summary>Exécutable de Claude Code : nom cherché dans le PATH ou chemin complet.</summary>
    public string Executable { get; init; } = "claude";

    /// <summary>Dossier de travail de la session (dossier du projet).</summary>
    public required string WorkingDirectory { get; init; }

    /// <summary>Lance la session avec Remote Control, pour la suivre depuis l'application mobile.</summary>
    public bool RemoteControl { get; init; } = true;

    /// <summary>Nom affiché de la session Remote Control, ou null pour le nom automatique.</summary>
    public string? RemoteControlName { get; init; }

    /// <summary>Mode de permission au lancement (manual, acceptEdits, plan, auto...), ou null pour celui de Claude Code.</summary>
    public string? PermissionMode { get; init; }

    /// <summary>Modèle au lancement (alias comme opus ou nom complet), ou null pour celui de Claude Code.</summary>
    public string? Model { get; init; }

    /// <summary>Niveau d'effort au lancement (low, medium, high, xhigh, max), ou null pour celui de Claude Code.</summary>
    public string? Effort { get; init; }

    /// <summary>Variables d'environnement de l'environnement d'exécution choisi.</summary>
    public IReadOnlyDictionary<string, string?>? Environment { get; init; }

    /// <summary>
    /// Réglages propres à la session (option --settings : chemin d'un fichier ou texte JSON), ajoutés à ceux de
    /// l'utilisateur sans les modifier, ou null pour aucun.
    /// </summary>
    public string? Settings { get; init; }

    /// <summary>Nouvelle session, avec un identifiant imposé si <paramref name="sessionId"/> est fourni (UUID).</summary>
    public TerminalLaunchSpec NewSession(Guid? sessionId = null)
        => Build(sessionId is { } id ? ["--session-id", id.ToString()] : []);

    /// <summary>Reprise d'une session existante par son identifiant.</summary>
    public TerminalLaunchSpec Resume(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return Build(["--resume", sessionId]);
    }

    private TerminalLaunchSpec Build(List<string> arguments)
    {
        AddOption(arguments, "--permission-mode", PermissionMode);
        AddOption(arguments, "--model", Model);
        AddOption(arguments, "--effort", Effort);
        if (RemoteControl)
        {
            arguments.Add("--remote-control");
            if (!string.IsNullOrWhiteSpace(RemoteControlName))
            {
                arguments.Add(RemoteControlName);
            }
        }
        AddOption(arguments, "--settings", Settings);

        // TERM : sous Windows, Claude Code n'affiche ses symboles Unicode (pointeur "❯", coche "✔") que s'il reconnaît
        // le terminal ; sans cela il prend ">" et "√", que la lecture de l'écran ne reconnaît pas.
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["COLORTERM"] = "truecolor",
            ["TERM"] = "xterm-256color",
        };
        if (Environment is not null)
        {
            foreach (var (name, value) in Environment)
            {
                environment[name] = value;
            }
        }

        return new TerminalLaunchSpec(Executable, arguments, WorkingDirectory, environment);
    }

    /// <summary>Ajoute l'option et sa valeur, seulement si une valeur est donnée.</summary>
    private static void AddOption(List<string> arguments, string option, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            arguments.Add(option);
            arguments.Add(value);
        }
    }
}
