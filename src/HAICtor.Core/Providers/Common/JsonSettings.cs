using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Localization;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Providers.Common;

/// <summary>Modification de quelques clés d'un fichier JSON écrit par un agent, le reste gardé.</summary>
public static class JsonSettings
{
    private static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>
    /// Applique <paramref name="edit"/> et n'écrit que si le contenu change. Un fichier devenu vide est retiré. Lève
    /// <see cref="CommonSourceException"/> si le fichier n'est pas lisible.
    /// </summary>
    public static void Edit(string file, Action<JsonObject> edit)
    {
        var root = Read(file);
        var before = root.DeepClone();
        edit(root);
        if (JsonNode.DeepEquals(before, root))
            return;
        if (root.Count == 0)
        {
            File.Delete(file);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // Remplacement en une fois : l'agent, qui lit ce fichier à tout moment, n'en voit jamais une partie.
        var temporary = file + ".haictor.tmp";
        File.WriteAllText(temporary, root.ToJsonString(JsonFile.Options).ReplaceLineEndings("\n") + "\n", new UTF8Encoding(false));
        File.Move(temporary, file, overwrite: true);
    }

    public static JsonObject Read(string file)
    {
        if (!File.Exists(file) || File.ReadAllText(file) is not { } text || string.IsNullOrWhiteSpace(text))
            return [];
        try
        {
            if (JsonNode.Parse(text, documentOptions: ReadOptions) is JsonObject root)
                return root;
        }
        catch (JsonException)
        {
        }
        throw new CommonSourceException(Localizer.Instance.Format("{0} cannot be read: correct it, then try again.", file));
    }

    /// <summary>Objet d'une clé, créé s'il manque.</summary>
    public static JsonObject Section(JsonObject root, string key)
    {
        if (root[key] is not JsonObject section)
            root[key] = section = [];
        return section;
    }
}
