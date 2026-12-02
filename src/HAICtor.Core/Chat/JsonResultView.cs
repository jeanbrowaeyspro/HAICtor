using System.Text.Json;
using HAICtor.Core.Json;

namespace HAICtor.Core.Chat;

/// <summary>Nœud de l'arbre d'un résultat JSON : nom (propriété ou rang), valeur d'une feuille ou taille d'un conteneur.</summary>
public sealed record JsonTreeNode(string Name, string Value, IReadOnlyList<JsonTreeNode> Children);

/// <summary>
/// Résultat JSON d'un outil MCP : tableau pour une liste d'objets (à la racine, ou seule propriété de la racine),
/// arbre sinon.
/// </summary>
public sealed class JsonResultView
{
    /// <summary>Lignes au-delà desquelles le tableau est coupé.</summary>
    public const int MaxRows = 1000;

    /// <summary>Longueur d'une cellule qui contient un objet ou une liste, écrit en JSON.</summary>
    private const int MaxCellLength = 200;

    private JsonResultView(IReadOnlyList<string> columns, IReadOnlyList<string[]> rows, IReadOnlyList<JsonTreeNode> tree)
    {
        Columns = columns;
        Rows = rows;
        Tree = tree;
    }

    /// <summary>Colonnes du tableau ; vide pour un arbre.</summary>
    public IReadOnlyList<string> Columns { get; }

    public IReadOnlyList<string[]> Rows { get; }

    public IReadOnlyList<JsonTreeNode> Tree { get; }

    public bool IsTable => Columns.Count > 0;

    /// <summary>Vue du texte s'il se lit comme un objet ou une liste JSON ; null sinon.</summary>
    public static JsonResultView? TryCreate(string text)
    {
        using var document = JsonText.TryParse(text);
        if (document?.RootElement is not { ValueKind: JsonValueKind.Object or JsonValueKind.Array } root)
            return null;
        var list = root.ValueKind == JsonValueKind.Array ? root
            : root.EnumerateObject().ToList() is [{ Value.ValueKind: JsonValueKind.Array } only] ? only.Value
            : default;
        if (list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0
            && list.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Object))
        {
            var columns = list.EnumerateArray().SelectMany(item => item.EnumerateObject().Select(property => property.Name))
                .Distinct().ToList();
            var rows = list.EnumerateArray().Take(MaxRows)
                .Select(item => columns.Select(column => item.TryGetProperty(column, out var value) ? Cell(value) : "").ToArray())
                .ToList();
            return new JsonResultView(columns, rows, []);
        }
        return new JsonResultView([], [], Children(root));
    }

    private static IReadOnlyList<JsonTreeNode> Children(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().Select(property => Node(property.Name, property.Value)).ToList(),
        JsonValueKind.Array => element.EnumerateArray().Select((item, index) => Node($"[{index}]", item)).ToList(),
        _ => [],
    };

    private static JsonTreeNode Node(string name, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => new JsonTreeNode(name, $"{{{value.EnumerateObject().Count()}}}", Children(value)),
        JsonValueKind.Array => new JsonTreeNode(name, $"[{value.GetArrayLength()}]", Children(value)),
        _ => new JsonTreeNode(name, Scalar(value), []),
    };

    private static string Scalar(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText();

    private static string Cell(JsonElement value) =>
        value.ValueKind is JsonValueKind.Object or JsonValueKind.Array
            ? value.GetRawText() is var raw && raw.Length > MaxCellLength ? raw[..MaxCellLength] + "…" : raw
            : Scalar(value);
}
