namespace HAICtor.Core.Chat.Input;

/// <summary>Commande intégrée de Claude Code : nom sans "/", description (clé anglaise), écran interactif sans argument.</summary>
public sealed record BuiltInCommand(string Name, string Description, bool Interactive = false);

/// <summary>Commandes intégrées de Claude Code proposées par le menu "/".</summary>
public static class BuiltInCommands
{
    public static IReadOnlyList<BuiltInCommand> All { get; } =
    [
        new("add-dir", "Add a new working directory", Interactive: true),
        new("agents", "Manage agent configurations", Interactive: true),
        new("allowed-tools", "Manage allow and deny tool permission rules", Interactive: true),
        new("bashes", "List and manage background tasks", Interactive: true),
        new("clear", "Clear conversation history and free up context"),
        new("compact", "Clear conversation history but keep a summary in context"),
        new("config", "Open the settings panel", Interactive: true),
        new("context", "Show current context usage"),
        new("cost", "Show the total cost and duration of the current session"),
        new("doctor", "Diagnose and verify the Claude Code installation and settings", Interactive: true),
        new("effort", "Set the effort level", Interactive: true),
        new("exit", "Exit Claude Code"),
        new("export", "Export the current conversation to a file or the clipboard", Interactive: true),
        new("help", "Show help and available commands", Interactive: true),
        new("hooks", "Manage hook configurations for tool events", Interactive: true),
        new("ide", "Manage IDE integrations and show their status", Interactive: true),
        new("init", "Initialize a new CLAUDE.md file with codebase documentation"),
        new("install-github-app", "Set up Claude GitHub Actions for a repository", Interactive: true),
        new("login", "Sign in with an Anthropic account", Interactive: true),
        new("logout", "Sign out from the Anthropic account", Interactive: true),
        new("mcp", "Manage MCP servers", Interactive: true),
        new("memory", "Edit Claude memory files", Interactive: true),
        new("model", "Set the AI model for Claude Code", Interactive: true),
        new("output-style", "Set the output style", Interactive: true),
        new("permissions", "Manage allow and deny tool permission rules", Interactive: true),
        new("plugin", "Manage Claude Code plugins", Interactive: true),
        new("pr-comments", "Get comments from a GitHub pull request"),
        new("privacy-settings", "View and update privacy settings", Interactive: true),
        new("release-notes", "View release notes"),
        new("resume", "Resume a conversation", Interactive: true),
        new("review", "Review a pull request"),
        new("rewind", "Restore the code and/or conversation to a previous point", Interactive: true),
        new("security-review", "Complete a security review of the pending changes on the current branch"),
        new("settings", "Open the settings panel", Interactive: true),
        new("status", "Show Claude Code status", Interactive: true),
        new("statusline", "Set up the status line of Claude Code"),
        new("tasks", "List and manage background tasks", Interactive: true),
        new("terminal-setup", "Install the Shift+Enter key binding for new lines", Interactive: true),
        new("theme", "Change the theme", Interactive: true),
        new("todos", "List current todo items"),
        new("usage", "Show plan usage limits", Interactive: true),
        new("vim", "Switch between Vim and normal editing modes", Interactive: true),
    ];

    /// <summary>Commandes qui, sans argument, ouvrent un choix ou un écran interactif de Claude Code.</summary>
    public static IEnumerable<string> InteractiveNames => All.Where(command => command.Interactive).Select(command => command.Name);
}
