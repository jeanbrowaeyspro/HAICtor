namespace HAICtor.Core.Preview;

/// <summary>Façon d'afficher un fichier dans l'onglet "Fichiers".</summary>
public enum PreviewKind
{
    /// <summary>Fichier binaire sans aperçu : il s'ouvre dans son logiciel.</summary>
    None,
    Markdown,
    Csv,
    Image,
    /// <summary>PDF, affiché par le navigateur intégré.</summary>
    Pdf,
    /// <summary>Page HTML ou dessin SVG, affichés par le navigateur intégré.</summary>
    Html,
    Text,
}

/// <summary>Sorte d'aperçu d'un fichier d'après son extension.</summary>
public static class PreviewKinds
{
    private static readonly Dictionary<string, PreviewKind> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".md"] = PreviewKind.Markdown,
        [".markdown"] = PreviewKind.Markdown,
        [".csv"] = PreviewKind.Csv,
        [".tsv"] = PreviewKind.Csv,
        [".png"] = PreviewKind.Image,
        [".jpg"] = PreviewKind.Image,
        [".jpeg"] = PreviewKind.Image,
        [".gif"] = PreviewKind.Image,
        [".bmp"] = PreviewKind.Image,
        [".ico"] = PreviewKind.Image,
        [".tif"] = PreviewKind.Image,
        [".tiff"] = PreviewKind.Image,
        [".webp"] = PreviewKind.Image,
        [".pdf"] = PreviewKind.Pdf,
        [".html"] = PreviewKind.Html,
        [".htm"] = PreviewKind.Html,
        [".svg"] = PreviewKind.Html,
    };

    /// <summary>Extensions des fichiers binaires courants, jamais lus comme du texte.</summary>
    private static readonly HashSet<string> Binary = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".pdb", ".zip", ".7z", ".rar", ".gz", ".docx", ".xlsx", ".xlsm", ".pptx", ".doc", ".xls",
        ".msi", ".wav", ".mp3", ".mp4", ".avi", ".mov", ".db", ".sqlite", ".bin", ".dwg", ".project",
    };

    /// <summary>Aperçu d'après l'extension ; une extension inconnue est lue comme du texte si son contenu en est.</summary>
    public static PreviewKind Of(string path)
    {
        var extension = Path.GetExtension(path);
        if (Extensions.TryGetValue(extension, out var kind))
            return kind;
        return Binary.Contains(extension) ? PreviewKind.None : PreviewKind.Text;
    }

    /// <summary>Le fichier a un aperçu propre (Markdown, CSV, image, PDF, HTML) plutôt qu'un simple texte.</summary>
    public static bool IsRich(string path) => Extensions.ContainsKey(Path.GetExtension(path));
}
