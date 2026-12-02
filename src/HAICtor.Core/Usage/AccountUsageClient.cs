using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using HAICtor.Core.Activity;
using HAICtor.Core.ClaudeCode;

namespace HAICtor.Core.Usage;

/// <summary>Limites lues au service d'utilisation du compte : fenêtres de 5 h et de la semaine (null si absentes).</summary>
public sealed record AccountUsage(UsageGauge? FiveHour, UsageGauge? SevenDay);

/// <summary>Issue d'une interrogation du service d'utilisation.</summary>
public enum AccountUsageError { None, Unauthorized, RateLimited, Failed }

/// <summary>Résultat d'une interrogation : limites lues, ou erreur et délai demandé par le service (429).</summary>
public sealed record AccountUsageResult(AccountUsage? Usage, AccountUsageError Error, TimeSpan? RetryAfter = null);

/// <summary>
/// Service d'utilisation du compte, celui que lit l'application Claude : GET /api/oauth/usage avec le jeton de
/// connexion de Claude Code. Réponse : {"five_hour": {"utilization": 2.0, "resets_at": "2026-11-13T19:30:00+00:00"},
/// "seven_day": {...}, ...}, utilization en % (0 à 100), resets_at en ISO 8601 ou null, fenêtre null si inconnue.
/// </summary>
public sealed class AccountUsageClient(HttpClient http)
{
    public static readonly Uri Endpoint = new("https://api.anthropic.com/api/oauth/usage");

    public const string BetaHeader = "oauth-2025-04-20";

    public async Task<AccountUsageResult> GetAsync(string accessToken, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.TryAddWithoutValidation("anthropic-beta", BetaHeader);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("HAICtor", "1"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            using var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new AccountUsageResult(null, AccountUsageError.Unauthorized);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                return new AccountUsageResult(null, AccountUsageError.RateLimited, RetryAfter(response.Headers.RetryAfter));
            if (!response.IsSuccessStatusCode)
                return new AccountUsageResult(null, AccountUsageError.Failed);
            var json = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            return Parse(json) is { } usage
                ? new AccountUsageResult(usage, AccountUsageError.None)
                : new AccountUsageResult(null, AccountUsageError.Failed);
        }
        catch (HttpRequestException)
        {
            return new AccountUsageResult(null, AccountUsageError.Failed);
        }
        catch (TaskCanceledException) when (!cancellation.IsCancellationRequested)
        {
            // Délai de HttpClient dépassé.
            return new AccountUsageResult(null, AccountUsageError.Failed);
        }
    }

    /// <summary>Limites de la réponse, null si elle est illisible ou ne donne aucune des deux fenêtres.</summary>
    public static AccountUsage? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                FormatDrift.Shared.Report(FunctionFamily.Account, "réponse du service d'utilisation sans objet JSON");
                return null;
            }
            if (!root.TryGetProperty("five_hour", out _) && !root.TryGetProperty("seven_day", out _))
                FormatDrift.Shared.Report(FunctionFamily.Account, "réponse du service d'utilisation sans five_hour ni seven_day",
                    string.Join(", ", root.EnumerateObject().Select(property => property.Name)));
            var fiveHour = Window(root, "five_hour");
            var sevenDay = Window(root, "seven_day");
            return fiveHour is null && sevenDay is null ? null : new AccountUsage(fiveHour, sevenDay);
        }
        catch (JsonException)
        {
            FormatDrift.Shared.Report(FunctionFamily.Account, "réponse du service d'utilisation illisible");
            return null;
        }
    }

    private static UsageGauge? Window(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var window)
            || window.ValueKind != JsonValueKind.Object
            || !window.TryGetProperty("utilization", out var utilization)
            || utilization.ValueKind != JsonValueKind.Number)
            return null;
        DateTimeOffset? resetsAt = window.TryGetProperty("resets_at", out var resets)
                                   && resets.ValueKind == JsonValueKind.String
                                   && DateTimeOffset.TryParse(resets.GetString(), CultureInfo.InvariantCulture,
                                       DateTimeStyles.AssumeUniversal, out var at)
            ? at
            : null;
        return new UsageGauge(utilization.GetDouble(), resetsAt);
    }

    private static TimeSpan? RetryAfter(RetryConditionHeaderValue? header) =>
        header?.Delta ?? (header?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
}
