using System.Text.Json;
using static HAICtor.Core.Json.JsonText;
using static HAICtor.Core.ClaudeCode.ClaudeCodeFormat;
using System.Text.RegularExpressions;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Sync;

namespace HAICtor.Core.Extensions;

/// <summary>
/// Plugin installé ou proposé par un marketplace : identifiant "nom@marketplace", version et portée (installé
/// seulement), activé, dossier d'installation.
/// </summary>
public sealed record PluginInfo(string Id, string Name, string Marketplace, string Description, bool IsInstalled,
    bool IsEnabled = false, string? Version = null, string? Scope = null, string? InstallPath = null);

/// <summary>État d'un connecteur lu dans "claude mcp list".</summary>
public enum ConnectorState
{
    Connected,
    Failed,
    NeedsAuthentication,
    PendingApproval,
    Unknown,
}

/// <summary>
/// Connecteur (serveur MCP) : nom, adresse ou commande, état. Ceux de claude.ai se gèrent sur claude.ai, les autres
/// dans la configuration de Claude Code.
/// </summary>
public sealed record ConnectorInfo(string Name, string Target, ConnectorState State, string StateText)
{
    public bool IsClaudeAi => Name.StartsWith(Mcp.ClaudeAiPrefix, StringComparison.Ordinal);
}

/// <summary>Claude Code lancé sans fenêtre pour lister et gérer plugins et connecteurs. Remplacé par un faux dans les tests.</summary>
public interface IClaudeExtensions
{
    /// <summary>Claude Code est installé.</summary>
    bool IsAvailable { get; }

    Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellation = default);
}

/// <summary>
/// Claude Code installé, lancé depuis le dossier de l'utilisateur : les connecteurs propres à un projet n'y sont pas
/// vus, seuls ceux de l'utilisateur et de claude.ai, comme dans des paramètres communs à toutes les sessions.
/// </summary>
public sealed partial class ClaudeExtensions(IProcessRunner runner, string? claude, string? pathVariable = null) : IClaudeExtensions
{
    // L'installation d'un plugin peut cloner un dépôt : délai large.
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    public bool IsAvailable => claude is not null;

    public Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellation = default)
    {
        if (claude is null)
            return Task.FromResult(new ProcessResult(null, "Claude Code is not installed."));
        var request = new ProcessRequest(claude, CommandLine.Join(arguments), Timeout, pathVariable, IncludeErrors: false,
            WorkingDirectory: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        return runner.RunAsync(request, null, cancellation);
    }

    /// <summary>Arguments qui listent les plugins installés et disponibles en JSON.</summary>
    public static readonly IReadOnlyList<string> ListPlugins = ["plugin", "list", "--available", "--json"];

    /// <summary>Arguments qui listent les connecteurs avec leur état.</summary>
    public static readonly IReadOnlyList<string> ListConnectors = ["mcp", "list"];

    /// <summary>
    /// Plugins de la sortie de "claude plugin list --available --json" : installés (description lue dans leur
    /// plugin.json) puis disponibles non installés. Vide si la sortie est illisible.
    /// </summary>
    public static IReadOnlyList<PluginInfo> ParsePlugins(string output)
    {
        var plugins = new List<PluginInfo>();
        try
        {
            using var document = JsonDocument.Parse(output);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                FormatDrift.Shared.Report(FunctionFamily.Extensions, "sortie de \"claude plugin list\" sans objet JSON");
                return plugins;
            }
            var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty(Plugins.Installed, out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var item in list.EnumerateArray())
                {
                    if (Text(item, Plugins.Id) is not { Length: > 0 } id)
                        continue;
                    installed.Add(id);
                    var (name, marketplace) = SplitId(id);
                    var path = Text(item, Plugins.InstallPath);
                    plugins.Add(new PluginInfo(id, name, marketplace, ManifestDescription(path), IsInstalled: true,
                        IsEnabled: item.TryGetProperty(Plugins.Enabled, out var enabled) && enabled.ValueKind == JsonValueKind.True,
                        Version: Text(item, Plugins.Version), Scope: Text(item, Plugins.Scope), InstallPath: path));
                }
            if (root.TryGetProperty(Plugins.Available, out list) && list.ValueKind == JsonValueKind.Array)
                foreach (var item in list.EnumerateArray())
                    if (Text(item, Plugins.PluginId) is { Length: > 0 } id && installed.Add(id))
                    {
                        var (name, marketplace) = SplitId(id);
                        plugins.Add(new PluginInfo(id, Text(item, Plugins.Name) ?? name, Text(item, Plugins.MarketplaceName) ?? marketplace,
                            Text(item, Plugins.Description) ?? "", IsInstalled: false));
                    }
        }
        catch (JsonException)
        {
            FormatDrift.Shared.Report(FunctionFamily.Extensions, "sortie de \"claude plugin list\" illisible");
        }
        return plugins;
    }

    /// <summary>Connecteurs des lignes "nom: adresse - état" de "claude mcp list".</summary>
    public static IReadOnlyList<ConnectorInfo> ParseConnectors(string output) =>
        output.Split('\n')
            .Select(line => ConnectorLine().Match(line.TrimEnd('\r')))
            .Where(match => match.Success)
            .Select(match =>
            {
                var state = match.Groups["state"].Value.Trim();
                return new ConnectorInfo(match.Groups["name"].Value.Trim(), match.Groups["target"].Value.Trim(), State(state),
                    state.TrimStart(Mcp.StateGlyphs));
            })
            .ToList();

    private static ConnectorState State(string text)
    {
        var lower = text.ToLowerInvariant();
        if (Mcp.NeedsAuthenticationWords.Any(lower.Contains))
            return ConnectorState.NeedsAuthentication;
        if (lower.Contains(Mcp.PendingWord))
            return ConnectorState.PendingApproval;
        if (lower.Contains(Mcp.FailedWord) || text.IndexOfAny(Mcp.FailedGlyphs) == 0)
            return ConnectorState.Failed;
        if (lower.Contains(Mcp.ConnectedWord))
            return ConnectorState.Connected;
        FormatDrift.Shared.Report(FunctionFamily.Extensions, "état de connecteur inconnu dans \"claude mcp list\"", text);
        return ConnectorState.Unknown;
    }

    private static (string Name, string Marketplace) SplitId(string id)
    {
        var at = id.LastIndexOf('@');
        return at > 0 ? (id[..at], id[(at + 1)..]) : (id, "");
    }


    /// <summary>Description du manifeste .claude-plugin/plugin.json d'un plugin installé, vide si elle manque.</summary>
    private static string ManifestDescription(string? installPath)
    {
        if (installPath is null)
            return "";
        try
        {
            var file = Path.Combine(installPath, Plugins.Manifest);
            if (!File.Exists(file))
                return "";
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            return document.RootElement.ValueKind == JsonValueKind.Object ? Text(document.RootElement, Plugins.Description) ?? "" : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return "";
        }
    }

    [GeneratedRegex(Mcp.ConnectorLinePattern)]
    private static partial Regex ConnectorLine();
}
