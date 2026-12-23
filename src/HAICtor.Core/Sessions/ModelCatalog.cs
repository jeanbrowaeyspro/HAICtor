using HAICtor.Core.Model;
using HAICtor.Core.Providers.Acp;
using HAICtor.Core.Providers.Codex;
using HAICtor.Core.Stats;

namespace HAICtor.Core.Sessions;

/// <summary>
/// Liste unique des modèles de la barre de session : ceux de Claude Code, puis ceux de Mistral Vibe et de Codex (lus au
/// démarrage de HAICtor ; ceux de Mistral mis à jour à l'ouverture d'une session). Le fournisseur d'une session se déduit de son modèle.
/// </summary>
public static class ModelCatalog
{
    /// <summary>Groupe des modèles Claude dans la liste.</summary>
    public const string ClaudeGroup = "Claude";

    /// <summary>Groupe des modèles Mistral dans la liste.</summary>
    public const string MistralGroup = "Mistral";

    /// <summary>Groupe des modèles de Codex dans la liste.</summary>
    public const string CodexGroup = "ChatGPT";

    /// <summary>Niveaux de réflexion du plus faible au plus fort, pour choisir le plus proche chez un autre fournisseur.</summary>
    private static readonly string[] EffortScale = ["off", "low", "medium", "high", "xhigh", "max", "ultra", "persistent"];

    /// <summary>Familles dont l'alias est connu de Claude Code, toujours proposées, dans l'ordre de la liste.</summary>
    private static readonly string[] KnownFamilies = ["fable", "opus", "sonnet", "haiku"];

    private static IReadOnlyList<AcpChoice> _mistral = [];

    private static IReadOnlyList<CodexModel> _codex = [];

    private static IReadOnlyList<string> _claudeUsed = [];

    private static IReadOnlyList<string> _claudeListed = [];

    /// <summary>Familles de Claude et identifiant complet de chacune ("claude-opus-5-6" pour "opus"), dans l'ordre de la liste.</summary>
    private static IReadOnlyList<KeyValuePair<string, string>> _claude = ClaudeFamilies();

    private static string _default = "";

    /// <summary>Liste des modèles Mistral ou Codex, famille ou version d'un modèle Claude, ou modèle par défaut changé (fil quelconque).</summary>
    public static event EventHandler? Changed;

    /// <summary>Tous les modèles : Claude, Mistral puis Codex, chaque modèle avec son groupe.</summary>
    public static IReadOnlyList<SessionChoice<string>> Models =>
    [
        .. SessionCommands.Models.Select(choice => choice with { Group = ClaudeGroup }),
        .. _mistral.Select(model => new SessionChoice<string>(model.Value, model.Name, MistralGroup)),
        .. _codex.Select(model => new SessionChoice<string>(model.Id, model.Name, CodexGroup)),
    ];

    /// <summary>
    /// Liste de la barre d'une session : modèle des nouvelles sessions marqué. "Modèle par
    /// défaut" (choix laissé à Claude Code) n'y est que s'il est celui de la session ou des nouvelles sessions.
    /// Chez Codex, seule la dernière version de chaque famille y est proposée, avec celle de la session et le défaut.
    /// Claude Code absent du poste : ses modèles n'y sont pas, sauf celui de la session.
    /// </summary>
    public static IReadOnlyList<SessionChoice<string>> ChoicesFor(string current)
    {
        var hasClaude = AgentAvailability.IsInstalled(SessionProvider.Claude);
        return
        [
            .. Models.Where(choice => choice.Value.Length > 0 || current.Length == 0 || _default.Length == 0)
                .Where(choice => hasClaude || choice.Group != ClaudeGroup || choice.Value == current)
                .Where(choice => choice.Group != CodexGroup || choice.Value == current || choice.Value == _default || IsLatestCodex(choice.Value))
                .Select(choice => choice with { IsDefault = choice.Value.Length > 0 && choice.Value == _default }),
        ];
    }

    /// <summary>
    /// Liste d'un réglage des nouvelles sessions : "Modèle par défaut", puis les modèles de tous les agents. Un modèle
    /// choisi dont l'agent n'a pas encore donné sa liste reste proposé sous son identifiant, pour ne pas perdre le choix.
    /// </summary>
    public static IReadOnlyList<SessionChoice<string>> SettingChoices(string current)
    {
        var choices = Models.Where(choice => choice.Value.Length == 0)
            .Concat(ChoicesFor(current).Where(choice => choice.Value.Length > 0)).ToList();
        if (choices.All(choice => choice.Value != current))
            choices.Add(new SessionChoice<string>(current, current));
        return choices;
    }

    /// <summary>Modèle des nouvelles sessions (réglage général), vide : celui de Claude Code.</summary>
    public static void SetDefault(string model)
    {
        if (_default == model)
            return;
        _default = model;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Modèles de Claude, une entrée par famille, avec sa version : "Opus 5.6" pour "opus".</summary>
    public static IEnumerable<SessionChoice<string>> ClaudeModels =>
        _claude.Select(family => new SessionChoice<string>(family.Key, ClaudeName(family.Key)));

    /// <summary>Nom d'une famille de Claude avec sa version : "Opus 5.6" pour "opus".</summary>
    public static string ClaudeName(string family) => ModelPricing.DisplayName(ClaudeId(family) ?? family);

    /// <summary>
    /// Modèle à transmettre à Claude Code : l'alias d'une famille connue, l'identifiant complet d'une famille trouvée dans
    /// sa liste (la version installée peut ne pas en avoir l'alias).
    /// </summary>
    public static string ClaudeArgument(string model) => KnownFamilies.Contains(model) ? model : ClaudeId(model) ?? model;

    private static string? ClaudeId(string family) => _claude.FirstOrDefault(claude => claude.Key == family).Value;

    /// <summary>
    /// Modèles qui ont répondu sur ce poste : la version la plus haute de chaque famille est celle que Claude Code donne à
    /// l'alias. Famille jamais utilisée : version la plus haute dont le tarif est connu.
    /// </summary>
    public static void SetClaudeUsed(IReadOnlyList<string> models)
    {
        _claudeUsed = models;
        RefreshClaude();
    }

    /// <summary>Modèles que Claude Code connaît (<see cref="ClaudeCode.ClaudeModelList"/>) : leurs familles s'ajoutent à la liste.</summary>
    public static void SetClaudeListed(IReadOnlyList<string> models)
    {
        _claudeListed = models;
        RefreshClaude();
    }

    private static void RefreshClaude()
    {
        var families = ClaudeFamilies();
        if (families.SequenceEqual(_claude))
            return;
        _claude = families;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static KeyValuePair<string, string>[] ClaudeFamilies() =>
    [
        .. KnownFamilies.Select(family => KeyValuePair.Create(family, ModelPricing.LatestClaude(family, _claudeUsed) ?? family)),
        .. _claudeListed.Select(ModelPricing.ClaudeFamily).OfType<string>().Distinct().Except(KnownFamilies)
            .Select(family => KeyValuePair.Create(family, ModelPricing.LatestClaude(family, _claudeUsed.Concat(_claudeListed)) ?? family)),
    ];

    /// <summary>Les modèles de Vibe sont connus.</summary>
    public static bool HasMistral => _mistral.Count > 0;

    /// <summary>Modèles fournis par Vibe ; une liste identique ne change rien.</summary>
    public static void SetMistral(IReadOnlyList<AcpChoice> models)
    {
        var previous = _mistral;
        if (previous.Count == models.Count && previous.Zip(models).All(pair => pair.First.Value == pair.Second.Value
                && pair.First.Name == pair.Second.Name
                && (pair.First.ThinkingLevels ?? []).SequenceEqual(pair.Second.ThinkingLevels ?? [])))
            return;
        _mistral = models.ToArray();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Modèles fournis par Codex ; une liste identique ne change rien.</summary>
    public static void SetCodex(IReadOnlyList<CodexModel> models)
    {
        var previous = _codex;
        if (previous.Count == models.Count && previous.Zip(models).All(pair => pair.First.Id == pair.Second.Id
                && pair.First.Name == pair.Second.Name && pair.First.Efforts.SequenceEqual(pair.Second.Efforts)))
            return;
        _codex = models.ToArray();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Fournisseur d'un modèle : Mistral pour un modèle de Vibe, Codex pour un modèle de Codex, Claude pour les autres (alias de Claude Code, modèle
    /// par défaut, modèle inconnu).
    /// </summary>
    public static SessionProvider ProviderOf(string? model) =>
        string.IsNullOrEmpty(model) ? SessionProvider.Claude
        : _mistral.Any(choice => choice.Value == model) ? SessionProvider.Mistral
        : _codex.Any(choice => choice.Id == model) ? SessionProvider.Codex
        : SessionProvider.Claude;

    /// <summary>Plus petit modèle Mistral du catalogue, pour les résumés et les suggestions : un modèle "flash", "small" ou "mini", sinon le premier.</summary>
    public static string? SmallestMistral() =>
        (_mistral.FirstOrDefault(model => IsSmall(model.Value)) ?? _mistral.FirstOrDefault())?.Value;

    /// <summary>Plus petit modèle de Codex, pour les résumés et la dictée : le plus récent "luna" ou "mini", sinon le dernier de la liste.</summary>
    public static string? SmallestCodex() => (_codex.FirstOrDefault(model => IsSmall(model.Id)) ?? _codex.LastOrDefault())?.Id;

    /// <summary>Niveaux de réflexion proposés pour un modèle : ceux de Claude Code, ou ceux que Vibe ou Codex annonce pour lui.</summary>
    public static IReadOnlyList<SessionChoice<string>> EffortsFor(string? model)
    {
        if (string.IsNullOrEmpty(model))
            return SessionCommands.Efforts;
        // Une seule lecture de chaque liste : elles peuvent être remplacées depuis un autre fil.
        var levels = _mistral.FirstOrDefault(choice => choice.Value == model) is { } mistral ? mistral.ThinkingLevels ?? []
            : _codex.FirstOrDefault(choice => choice.Id == model)?.Efforts;
        if (levels is null)
            return SessionCommands.Efforts;
        return levels.Select(level => new SessionChoice<string>(level, EffortLabel(level))).ToArray();
    }

    /// <summary>Libellé d'un niveau de Vibe ou de Codex : celui du même niveau de Claude Code, sinon le niveau avec une majuscule.</summary>
    private static string EffortLabel(string level) => level.Length == 0 ? level
        : SessionCommands.Efforts.FirstOrDefault(choice => choice.Value == level)?.Label ?? char.ToUpperInvariant(level[0]) + level[1..];

    /// <summary>
    /// Effort accepté par le modèle : le même s'il le propose, sinon le niveau proposé le plus proche (à égalité, le
    /// plus faible). Vide (défaut de l'agent) pour un effort vide ou inconnu, ou un modèle sans niveaux.
    /// </summary>
    public static string NearestEffort(string effort, string? model)
    {
        var offered = EffortsFor(model).Select(choice => choice.Value).ToList();
        if (offered.Contains(effort))
            return effort;
        var wanted = Array.IndexOf(EffortScale, effort);
        if (wanted < 0 || offered.Count == 0)
            return "";
        return offered.Where(level => Array.IndexOf(EffortScale, level) >= 0)
            .OrderBy(level => Math.Abs(Array.IndexOf(EffortScale, level) - wanted))
            .ThenBy(level => Array.IndexOf(EffortScale, level))
            .DefaultIfEmpty(offered[0])
            .First();
    }

    private static bool IsSmall(string model) =>
        model.Contains("flash", StringComparison.OrdinalIgnoreCase) || model.Contains("small", StringComparison.OrdinalIgnoreCase)
        || model.Contains("mini", StringComparison.OrdinalIgnoreCase) || model.Contains("luna", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Dernière version de sa famille parmi les modèles Codex connus, seule proposée par la barre ; true pour un
    /// identifiant sans numéro de version. Famille : l'identifiant sans son numéro ("gpt-astra" pour "gpt-6.3-astra").
    /// </summary>
    private static bool IsLatestCodex(string id)
    {
        var version = CodexVersion(id);
        if (version.Length == 0)
            return true;
        var family = CodexFamily(id);
        return _codex.Where(model => CodexFamily(model.Id) == family)
            .All(model => CompareVersions(CodexVersion(model.Id), version) <= 0);
    }

    /// <summary>Famille d'un modèle Codex : son identifiant sans le numéro de version.</summary>
    private static string CodexFamily(string id)
    {
        var parts = id.Split('-');
        var index = Array.FindIndex(parts, IsVersion);
        return index < 0 ? id : string.Join('-', parts.Where((_, i) => i != index));
    }

    /// <summary>Numéro de version d'un modèle Codex, composante par composante ("6.3" donne [6, 3]) ; vide sans numéro.</summary>
    private static int[] CodexVersion(string id) =>
        id.Split('-').FirstOrDefault(IsVersion) is { } part
            ? part.Split('.').Select(text => int.TryParse(text, out var number) ? number : 0).ToArray()
            : [];

    private static bool IsVersion(string part) => part.Any(char.IsDigit) && part.All(car => char.IsDigit(car) || car == '.');

    private static int CompareVersions(int[] left, int[] right)
    {
        for (var index = 0; index < Math.Max(left.Length, right.Length); index++)
        {
            var comparison = (index < left.Length ? left[index] : 0).CompareTo(index < right.Length ? right[index] : 0);
            if (comparison != 0)
                return comparison;
        }
        return 0;
    }
}
