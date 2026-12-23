using System.Text.Json;
using static HAICtor.Core.Json.JsonText;

namespace HAICtor.Core.Model;

/// <summary>
/// Choix proposé par une question : libellé, description dessous, mis en avant s'il est recommandé, aperçu (texte à
/// chasse fixe : maquette, extrait de code...) vide sans aperçu.
/// </summary>
public sealed record QuestionOption(string Label, string Description, bool Recommended, string Preview = "");

/// <summary>Une question d'AskUserQuestion : titre court (onglet du terminal), texte, choix, choix multiple ou non.</summary>
public sealed record QuestionItem(string Header, string Text, IReadOnlyList<QuestionOption> Options, bool MultiSelect);

/// <summary>
/// Question complète lue dans les paramètres de l'outil : une ou plusieurs questions à choix (AskUserQuestion), ou
/// plan à valider (ExitPlanMode).
/// </summary>
public sealed class QuestionRequest
{
    /// <summary>Marque d'un choix recommandé, à la fin de son libellé.</summary>
    public const string RecommendedMark = "(Recommended)";

    /// <summary>Propriété d'une question sans choix, à laquelle on répond par un texte libre.</summary>
    public const string FreeText = "freeText";

    private QuestionRequest(IReadOnlyList<QuestionItem> questions, string? plan)
    {
        Questions = questions;
        Plan = plan;
    }

    /// <summary>Questions à choix, dans l'ordre ; vide pour un plan.</summary>
    public IReadOnlyList<QuestionItem> Questions { get; }

    /// <summary>Plan à valider, en Markdown ; null pour des questions à choix.</summary>
    public string? Plan { get; }

    public bool IsPlan => Plan is not null;

    /// <summary>
    /// Question lue dans l'appel, ou null si HAICtor ne sait pas y répondre : paramètres illisibles, question sans choix.
    /// </summary>
    public static QuestionRequest? Read(string tool, string? input)
    {
        using var document = TryParse(input ?? "");
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
            return null;
        var root = document.RootElement;
        return tool switch
        {
            QuestionTools.Plan => new QuestionRequest([], Text(root, "plan") ?? ""),
            QuestionTools.Ask => ReadQuestions(root),
            _ => null,
        };
    }

    private static QuestionRequest? ReadQuestions(JsonElement root)
    {
        if (!root.TryGetProperty("questions", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
            return null;
        var questions = new List<QuestionItem>();
        foreach (var element in list.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object || Text(element, "question") is not { Length: > 0 } text
                || !element.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Array)
                return null;
            var choices = new List<QuestionOption>();
            foreach (var option in options.EnumerateArray())
            {
                if (option.ValueKind != JsonValueKind.Object || Text(option, "label") is not { Length: > 0 } label)
                    return null;
                choices.Add(new QuestionOption(label, Text(option, "description") ?? "",
                    label.Contains(RecommendedMark, StringComparison.OrdinalIgnoreCase), Text(option, "preview") ?? ""));
            }
            // Sans choix : seulement si l'agent attend une réponse libre.
            if (choices.Count == 0 && !(element.TryGetProperty(FreeText, out var free) && free.ValueKind == JsonValueKind.True))
                return null;
            var multiSelect = element.TryGetProperty("multiSelect", out var multi) && multi.ValueKind == JsonValueKind.True;
            questions.Add(new QuestionItem(Text(element, "header") ?? $"Q{questions.Count + 1}", text, choices, multiSelect));
        }
        return new QuestionRequest(questions, null);
    }
}

