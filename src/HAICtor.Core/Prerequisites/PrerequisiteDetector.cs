namespace HAICtor.Core.Prerequisites;

/// <summary>
/// Résultat de la détection locale : présent (version si elle a pu être lue, programme trouvé), incomplet (programme
/// introuvable, mais d'autres de l'outil sont là) ou absent.
/// </summary>
public sealed record DetectionResult(bool Present, string? Version = null, string? Executable = null, bool Incomplete = false)
{
    public static DetectionResult Absent { get; } = new(false);
}

/// <summary>Moyen de mettre à jour un outil installé.</summary>
public enum UpdateMethod
{
    /// <summary>Aucun moyen connu : l'outil se met à jour par son propre installeur.</summary>
    None,

    /// <summary>winget upgrade : le paquet est connu de winget comme installé.</summary>
    Winget,

    /// <summary>Commande de mise à jour de l'outil (update_command du fichier de configuration).</summary>
    OwnCommand,
}

/// <summary>Dernière version disponible (null si inconnue) et moyen de mise à jour.</summary>
public sealed record LatestVersionResult(string? Latest, bool UpdateAvailable, UpdateMethod Method)
{
    public static LatestVersionResult Unknown { get; } = new(null, false, UpdateMethod.None);
}

/// <summary>
/// Détection d'un prérequis : programme cherché dans le PATH du registre, puis aux emplacements connus,
/// lancé avec ses arguments de version. Un programme qui répond en erreur (ex. l'alias python.exe du
/// Microsoft Store quand Python n'est pas installé) ne compte pas. Dernière version : winget list
/// (paquet géré par winget), sinon l'adresse propre à l'outil, sinon winget show.
/// </summary>
public sealed class PrerequisiteDetector(
    IProcessRunner runner,
    ExecutableLocator locator,
    Func<string, CancellationToken, Task<string?>>? fetchText = null)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    // Deux requêtes winget au plus en même temps : winget supporte mal les accès simultanés à ses sources.
    private readonly SemaphoreSlim _wingetSlots = new(2);
    private readonly Func<string, CancellationToken, Task<string?>> _fetchText = fetchText ?? FetchTextAsync;

    public async Task<DetectionResult> DetectAsync(PrerequisiteDefinition definition, CancellationToken cancellation = default)
    {
        var (program, arguments) = string.IsNullOrWhiteSpace(definition.VersionCommand)
            ? ("", "")
            : ExecutableLocator.SplitCommand(definition.VersionCommand);
        var candidates = new List<string>();
        if (program.Length > 0 && locator.Find(program) is { } inPath)
            candidates.Add(inPath);
        candidates.AddRange(definition.Locations
            .Select(locator.Find)
            .OfType<string>()
            .Where(found => !candidates.Contains(found, StringComparer.OrdinalIgnoreCase)));

        foreach (var file in candidates)
        {
            if (program.Length == 0)
                return new DetectionResult(true, null, file);
            var result = await runner.RunAsync(locator.Request(file, arguments, Timeout), cancellation: cancellation).ConfigureAwait(false);
            if (result.Succeeded)
                return new DetectionResult(true, VersionText.Parse(result.Output), file);
        }
        return candidates.Count == 0 && definition.Traces.Any(trace => locator.Find(trace) is not null)
            ? new DetectionResult(false, Incomplete: true)
            : DetectionResult.Absent;
    }

    /// <summary>
    /// Dernière version disponible et besoin d'une mise à jour, d'après la détection locale. Moyen de mise à
    /// jour : winget si le paquet est connu de winget comme installé, sinon la commande de l'outil si son
    /// programme est trouvé, sinon aucun.
    /// </summary>
    public async Task<LatestVersionResult> CheckLatestAsync(PrerequisiteDefinition definition, DetectionResult local, CancellationToken cancellation = default)
    {
        var (present, installedVersion) = (local.Present, local.Version);
        var winget = WingetCommand.Locate(locator);
        if (present && winget is not null && definition.WingetId.Length > 0)
        {
            var list = await QueryWingetAsync(winget, WingetCommand.ListArguments(definition.WingetId), cancellation).ConfigureAwait(false);
            if (WingetCommand.ParseList(list, definition.WingetId) is { } row)
                return new LatestVersionResult(row.Available ?? row.Installed, row.Available is not null, UpdateMethod.Winget);
        }

        string? latest = null;
        if (!string.IsNullOrWhiteSpace(definition.LatestVersionUrl))
            latest = LatestFrom(await _fetchText(definition.LatestVersionUrl, cancellation).ConfigureAwait(false), definition.LatestVersionJsonPath);
        else if (winget is not null && definition.WingetId.Length > 0)
            latest = WingetCommand.ParseShowVersion(await QueryWingetAsync(winget, WingetCommand.ShowArguments(definition.WingetId), cancellation).ConfigureAwait(false));
        if (latest is null)
            return LatestVersionResult.Unknown;

        var updateAvailable = present && installedVersion is not null && VersionText.Compare(latest, installedVersion) > 0;
        var method = present && locator.ResolveCommand(definition.UpdateCommand, local.Executable) is not null
            ? UpdateMethod.OwnCommand
            : UpdateMethod.None;
        return new LatestVersionResult(latest, updateAvailable, method);
    }

    /// <summary>Version lue dans la réponse : au chemin JSON donné, sinon dans le texte. Null si introuvable.</summary>
    internal static string? LatestFrom(string? response, string? jsonPath)
    {
        if (response is null)
            return null;
        if (string.IsNullOrWhiteSpace(jsonPath))
            return VersionText.Parse(response);
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(response);
            foreach (var name in jsonPath.Split('.'))
                node = node?[name];
            return node?.GetValueKind() == System.Text.Json.JsonValueKind.String ? VersionText.Parse(node.GetValue<string>()) : null;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private async Task<string> QueryWingetAsync(string winget, string arguments, CancellationToken cancellation)
    {
        await _wingetSlots.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var request = locator.Request(winget, arguments, WingetCommand.QueryTimeout);
            return (await runner.RunAsync(request, cancellation: cancellation).ConfigureAwait(false)).Output;
        }
        finally
        {
            _wingetSlots.Release();
        }
    }

    private static async Task<string?> FetchTextAsync(string url, CancellationToken cancellation)
    {
        try
        {
            return await Http.GetStringAsync(url, cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return null;
        }
    }
}
