using System.Text.Json;

namespace HAICtor.Core.Providers.Codex;

/// <summary>Jauge du forfait ChatGPT : pourcentage consommé et heure de remise à zéro.</summary>
public sealed record CodexGauge(double UsedPercent, DateTimeOffset? ResetsAt);

/// <summary>
/// Forfait ChatGPT : jauges de 5 h et de la semaine, plafond de dépense s'il y en a un. Toujours le pourcentage consommé,
/// comme pour Claude et Mistral.
/// </summary>
public sealed record CodexPlanUsage(CodexGauge? FiveHours, CodexGauge? Week, CodexGauge? Spending)
{
    /// <summary>Durée à partir de laquelle une fenêtre est celle de la semaine, en minutes.</summary>
    private const long LongWindow = 24 * 60;

    /// <summary>Jauges relues, complétées par celles de <paramref name="previous"/> quand Codex n'envoie que ce qui a changé.</summary>
    public CodexPlanUsage Over(CodexPlanUsage? previous) =>
        new(FiveHours ?? previous?.FiveHours, Week ?? previous?.Week, Spending ?? previous?.Spending);

    /// <summary>Réponse de account/rateLimits/read ou notification account/rateLimits/updated ; null si rien n'est lisible.</summary>
    public static CodexPlanUsage? Read(JsonElement answer)
    {
        if (answer.ValueKind != JsonValueKind.Object || !answer.TryGetProperty("rateLimits", out var limits) || limits.ValueKind != JsonValueKind.Object)
            return null;
        CodexGauge? fiveHours = null, week = null;
        foreach (var name in new[] { "primary", "secondary" })
        {
            if (!limits.TryGetProperty(name, out var window) || Number(window, "usedPercent") is not { } used)
                continue;
            var gauge = new CodexGauge(used, ResetOf(window));
            // La fenêtre est reconnue à sa durée : un forfait peut n'avoir que celle de la semaine.
            if (Number(window, "windowDurationMins") is { } minutes ? minutes >= LongWindow : name == "secondary")
                week = gauge;
            else
                fiveHours = gauge;
        }
        // Le plafond est donné en restant, contrairement aux deux fenêtres.
        var spending = limits.TryGetProperty("individualLimit", out var limit) && Number(limit, "remainingPercent") is { } remaining
            ? new CodexGauge(100 - remaining, ResetOf(limit))
            : null;
        return fiveHours is null && week is null && spending is null ? null : new CodexPlanUsage(fiveHours, week, spending);
    }

    private static DateTimeOffset? ResetOf(JsonElement element) =>
        Number(element, "resetsAt") is { } seconds ? DateTimeOffset.FromUnixTimeSeconds((long)seconds) : null;

    private static double? Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;
}
