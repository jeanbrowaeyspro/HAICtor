using System.Text.Json;

namespace HAICtor.Core.Stats;

/// <summary>Tarifs lus en ligne, par identifiant de modèle, et moment de leur lecture.</summary>
public sealed record ModelPriceList(DateTimeOffset ReadAt, Dictionary<string, ModelPrice> Prices);

/// <summary>
/// Lecture des tarifs de l'API dans la liste publique de LiteLLM (GitHub, sans clé, tenue par sa communauté) : modèles de
/// Claude ("claude-opus-5-6") et de Mistral ("mistral/mistral-large-4"), en dollars par token.
/// </summary>
public sealed class ModelPriceClient(HttpClient http)
{
    public const string Url = "https://raw.githubusercontent.com/BerriAI/litellm/main/model_prices_and_context_window.json";

    private const string ClaudePrefix = "claude-";
    private const string MistralPrefix = "mistral/";

    /// <summary>Tarifs du jour, null en cas d'échec (hors ligne, réponse illisible, aucun modèle reconnu).</summary>
    public async Task<Dictionary<string, ModelPrice>?> GetAsync(CancellationToken cancellation = default)
    {
        try
        {
            return Parse(await http.GetByteArrayAsync(Url, cancellation).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is HttpRequestException
            || (exception is TaskCanceledException && !cancellation.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>Tarifs lus dans la liste, null si elle est illisible ou sans modèle reconnu. Un modèle sans prix est ignoré.</summary>
    public static Dictionary<string, ModelPrice>? Parse(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            var prices = new Dictionary<string, ModelPrice>(StringComparer.OrdinalIgnoreCase);
            foreach (var model in document.RootElement.EnumerateObject())
            {
                if (ModelId(model.Name) is { } id && Price(id, model.Value) is { } price)
                    prices[id] = price;
            }
            return prices.Count == 0 ? null : prices;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Identifiant du modèle dans les sessions, null pour un autre fournisseur.</summary>
    private static string? ModelId(string key) =>
        key.StartsWith(ClaudePrefix, StringComparison.Ordinal) ? key
        : key.StartsWith(MistralPrefix, StringComparison.Ordinal) ? key[MistralPrefix.Length..]
        : null;

    private static ModelPrice? Price(string id, JsonElement model)
    {
        if (model.ValueKind != JsonValueKind.Object
            || PerMillion(model, "input_cost_per_token") is not { } input
            || PerMillion(model, "output_cost_per_token") is not { } output)
            return null;
        // Lecture du cache non annoncée : facturée comme l'entrée.
        return new ModelPrice(ModelPricing.DisplayName(id), input, output, PerMillion(model, "cache_read_input_token_cost") ?? input);
    }

    /// <summary>Prix en dollars par million de tokens, null s'il est absent ou nul (modèle sans prix publié).</summary>
    private static double? PerMillion(JsonElement model, string name) =>
        model.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var price) && price > 0
            ? Math.Round(price * 1_000_000, 6)
            : null;
}
