using System.Windows.Input;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>
/// Fichier joint à un message : en attente dans la saisie (croix pour le retirer) ou affiché dans la bulle
/// envoyée. Il part vers Claude Code en mention @"chemin" (<see cref="ChatMessage"/>).
/// </summary>
public sealed class ChatAttachment
{
    /// <summary>Images que Claude Code donne à Claude en image (outil Read).</summary>
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp",
    };

    /// <param name="remove">Retrait de la saisie ; null pour une pièce jointe déjà envoyée.</param>
    public ChatAttachment(string path, Action<ChatAttachment>? remove = null)
    {
        Path = path;
        if (remove is not null)
            RemoveCommand = new RelayCommand(() => remove(this));
    }

    /// <summary>Chemin complet du fichier.</summary>
    public string Path { get; }

    public string Name => System.IO.Path.GetFileName(Path);

    public bool IsImage => ImageExtensions.Contains(System.IO.Path.GetExtension(Path));

    /// <summary>Vignette affichable : image dont le fichier existe encore.</summary>
    public bool HasPreview => IsImage && File.Exists(Path);

    public ICommand? RemoveCommand { get; }
}

/// <summary>
/// Message envoyé à Claude Code : le texte saisi, puis une ligne @"chemin" par pièce jointe. Claude Code lit chaque
/// fichier mentionné comme son outil Read (image donnée en image, PDF, texte). Le guillemet final et l'espace de fin
/// évitent la conversion d'un chemin d'image collé et la complétion du chemin, qui prendrait la touche Entrée.
/// </summary>
public static class ChatMessage
{
    public static string Compose(string text, IEnumerable<string> paths)
    {
        var mentions = string.Join("\n", paths.Select(path => $"@\"{path}\""));
        if (mentions.Length == 0)
            return EndsWithMention(text) ? text + " " : text;
        return (text.Length == 0 ? mentions : text + "\n" + mentions) + " ";
    }

    /// <summary>Texte et chemins d'un message : les lignes @"chemin" de la fin sont les pièces jointes.</summary>
    public static (string Text, IReadOnlyList<string> Paths) Parse(string message)
    {
        var lines = message.TrimEnd().Split('\n');
        var paths = new List<string>();
        var end = lines.Length;
        while (end > 0 && Mention(lines[end - 1]) is { } path)
        {
            paths.Insert(0, path);
            end--;
        }
        return paths.Count == 0 ? (message, paths) : (string.Join("\n", lines[..end]).TrimEnd(), paths);
    }

    /// <summary>Texte sur une seule ligne : espaces et sauts de ligne, répétés ou non, réduits à une espace.</summary>
    public static string SingleLine(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Texte fini par une mention @"chemin" choisie dans la liste "@" : l'espace de fin lui est due aussi.</summary>
    private static bool EndsWithMention(string text) =>
        text.EndsWith('"') && text.LastIndexOf("@\"", StringComparison.Ordinal) is var start and >= 0 && start + 2 < text.Length - 1
        && text.IndexOf('"', start + 2) == text.Length - 1;

    private static string? Mention(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length > 3 && trimmed.StartsWith("@\"", StringComparison.Ordinal) && trimmed[^1] == '"'
            && trimmed.IndexOf('"', 2) == trimmed.Length - 1
            ? trimmed[2..^1]
            : null;
    }
}
