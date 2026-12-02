using System.Globalization;
using HAICtor.Core.Json;
using System.Text.Json;

namespace HAICtor.Core.Relay;

/// <summary>Une fenêtre de limite d'usage de l'abonnement (5 h ou semaine) : pourcentage consommé et heure de remise à zéro.</summary>
public sealed record UsageWindow(double UsedPercent, DateTimeOffset ResetsAt);

/// <summary>
/// Données utiles de l'entrée JSON de la barre d'état de Claude Code (modèle, contexte, limites d'usage).
/// Fichier partagé par HAICtor.Relay (ligne affichée) et HAICtor (jauges, contexte).
/// </summary>
public sealed record StatusLineData(string? Model, double? ContextPercent, UsageWindow? FiveHour, UsageWindow? SevenDay)
{
    /// <summary>Jetons du contexte à la dernière réponse (current_usage : entrée, cache créé et cache lu).</summary>
    public long? ContextTokens { get; init; }

    /// <summary>Taille de la fenêtre de contexte du modèle (context_window_size), sur laquelle Claude Code compte <see cref="ContextPercent"/>.</summary>
    public long? ContextWindowSize { get; init; }

    /// <summary>Identifiant du modèle (model.id), qui désigne ses réglages propres (modelSettings).</summary>
    public string? ModelId { get; init; }

    private const string Separator = " | ";

    /// <summary>Données lues dans l'entrée JSON, ou null si elle est illisible.</summary>
    public static StatusLineData? Parse(string json)
    {
        using var document = JsonText.TryParse(json);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
            return null;
        var root = document.RootElement;
        var model = Child(root, "model");
        var limits = Child(root, "rate_limits");
        var context = Child(root, "context_window");
        return new StatusLineData(
            Text(model, "display_name") ?? Text(model, "id"),
            Number(context, "used_percentage"),
            Window(Child(limits, "five_hour")),
            Window(Child(limits, "seven_day")))
        {
            ModelId = Text(model, "id"),
            ContextTokens = Tokens(Child(context, "current_usage")),
            ContextWindowSize = Number(context, "context_window_size") is { } size and > 0 ? (long)size : null,
        };
    }

    /// <summary>Somme des jetons d'entrée, de cache créé et de cache lu ; null sans aucun des trois.</summary>
    private static long? Tokens(JsonElement? usage)
    {
        var parts = new[] { "input_tokens", "cache_creation_input_tokens", "cache_read_input_tokens" }
            .Select(name => Number(usage, name)).Where(value => value is not null).ToList();
        return parts.Count == 0 ? null : (long)parts.Sum(value => value!.Value);
    }

    /// <summary>Ligne courte affichée par Claude Code sous la saisie : modèle, contexte et limite de 5 h connus.</summary>
    public string Text()
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(Model))
            parts.Add(Model);
        if (ContextPercent is { } context)
            parts.Add("ctx " + Percent(context));
        if (FiveHour is { } fiveHour)
            parts.Add("5h " + Percent(fiveHour.UsedPercent));
        return string.Join(Separator, parts);
    }

    private static string Percent(double value) => Math.Round(value).ToString(CultureInfo.InvariantCulture) + "%";

    private static UsageWindow? Window(JsonElement? element)
    {
        var used = Number(element, "used_percentage");
        var resets = Number(element, "resets_at");
        return used is null || resets is null ? null : new UsageWindow(used.Value, DateTimeOffset.FromUnixTimeSeconds((long)resets.Value));
    }

    private static JsonElement? Child(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } parent && parent.TryGetProperty(name, out var value) ? value : null;

    private static string? Text(JsonElement? element, string name) =>
        element is { } parent ? JsonText.Text(parent, name) : null;

    private static double? Number(JsonElement? element, string name) =>
        Child(element, name) is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : null;
}
