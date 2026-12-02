using System.Text;
using System.Text.Json;
using HAICtor.Core.Chat;
using HAICtor.Core.Storage;
using static HAICtor.Core.Json.JsonText;
using static HAICtor.Core.Transcripts.TranscriptJson;

namespace HAICtor.Core.Transcripts;

/// <summary>
/// Titre d'une session lu dans son fichier .jsonl, celui que l'application Claude affiche : dernier titre donné par
/// l'utilisateur (ligne custom-title, écrite par /rename ou par l'application), sinon dernier titre trouvé par Claude
/// (ligne ai-title), sinon début du premier message. Claude Code répète ces lignes : la dernière l'emporte.
/// </summary>
public sealed class TranscriptTitle
{
    /// <summary>Longueur au plus du début du premier message pris comme titre.</summary>
    public const int PromptLength = 60;

    /// <summary>Longueur au plus d'un titre transmis à Claude Code (au-delà, il le coupe).</summary>
    public const int MaxLength = 200;

    /// <summary>Fin lue pour les titres : Claude Code les récrit régulièrement en fin de fichier (comme sa liste /resume).</summary>
    private const int TailLength = 256 * 1024;

    private const string TitleMarker = "-title\"";
    private const string UserMarker = "\"user\"";

    private string? _custom;
    private string? _ai;
    private string? _prompt;

    /// <summary>Titre de la session, null si elle n'a encore ni titre ni message.</summary>
    public string? Value => _custom ?? _ai ?? _prompt;

    /// <summary>Repart de zéro (fichier réécrit).</summary>
    public void Reset() => (_custom, _ai, _prompt) = (null, null, null);

    /// <summary>Prend en compte une ligne du fichier, lue dans l'ordre depuis le début.</summary>
    public void Apply(string line)
    {
        ApplyTitle(line);
        ApplyPrompt(line);
    }

    /// <summary>Ligne custom-title ou ai-title ; un titre vide efface le précédent.</summary>
    private void ApplyTitle(string line)
    {
        if (!line.Contains(TitleMarker, StringComparison.Ordinal))
            return;
        using var document = TryParse(line);
        if (document is null)
            return;
        var root = document.RootElement;
        switch (Text(root, "type"))
        {
            case "custom-title":
                _custom = Clean(Text(root, "customTitle"));
                break;
            case "ai-title":
                _ai = Clean(Text(root, "aiTitle"));
                break;
        }
    }

    /// <summary>Premier message de l'utilisateur (sans commande, rappel ni pièce jointe), sur une ligne et coupé proprement.</summary>
    private void ApplyPrompt(string line)
    {
        if (_prompt is not null || !line.Contains(UserMarker, StringComparison.Ordinal))
            return;
        _prompt = TranscriptEntries.Parse(line, mainConversation: true)
            .Where(entry => entry.Kind == TranscriptEntryKind.Prompt)
            .Select(entry => Shorten(Clean(ChatMessage.Parse(entry.Text).Text) ?? ""))
            .FirstOrDefault(text => text.Length > 0);
    }

    private static string? Clean(string? text) => ChatMessage.SingleLine(text ?? "") is { Length: > 0 } single ? single : null;

    /// <summary>Texte coupé à <see cref="PromptLength"/> caractères, sur une fin de mot quand il y en a une assez loin.</summary>
    private static string Shorten(string text)
    {
        if (text.Length <= PromptLength)
            return text;
        var space = text.LastIndexOf(' ', PromptLength);
        return string.Concat(text.AsSpan(0, space > PromptLength / 2 ? space : PromptLength).TrimEnd(), "…");
    }

    /// <summary>
    /// Titre du fichier, null s'il n'en a pas ou s'il est illisible : titres cherchés dans la fin du fichier, premier
    /// message cherché depuis le début sinon.
    /// </summary>
    public static string? Read(string path)
    {
        var title = new TranscriptTitle();
        try
        {
            using var stream = SharedFile.OpenRead(path);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            stream.Position = Math.Max(0, stream.Length - TailLength);
            // Lecture commencée au milieu du fichier : la première ligne est coupée.
            if (stream.Position > 0)
                reader.ReadLine();
            while (reader.ReadLine() is { } line)
                title.ApplyTitle(line);
            if (title.Value is not null)
                return title.Value;
            stream.Position = 0;
            reader.DiscardBufferedData();
            while (title._prompt is null && reader.ReadLine() is { } line)
                title.ApplyPrompt(line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return title.Value;
    }

    /// <summary>Nom accepté par Claude Code : sur une ligne, sans caractère de contrôle, coupé à <see cref="MaxLength"/>.</summary>
    public static string Sanitize(string name)
    {
        var single = new string(ChatMessage.SingleLine(name).Where(c => !char.IsControl(c)).ToArray());
        return single.Length <= MaxLength ? single : single[..MaxLength].TrimEnd();
    }

    /// <summary>Commande de Claude Code qui renomme la session en cours.</summary>
    public static string RenameCommand(string name) => "/rename " + Sanitize(name);

    /// <summary>Ligne custom-title écrite par /rename, au format de Claude Code.</summary>
    public static string Line(Guid sessionId, string name) => JsonSerializer.Serialize(new Dictionary<string, string>
    {
        ["type"] = "custom-title",
        ["customTitle"] = Sanitize(name),
        ["sessionId"] = sessionId.ToString("D"),
    }, JsonFile.CompactOptions);

    /// <summary>
    /// Renomme une session arrêtée comme /rename : ligne custom-title ajoutée à la fin de son fichier .jsonl (après un
    /// saut de ligne si la dernière ligne n'est pas finie). Faux si le fichier n'existe pas ou n'a pas pu être écrit.
    /// </summary>
    public static bool Append(string path, Guid sessionId, string name)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            var newLine = stream.Length > 0 && ReadLastByte(stream) != '\n' ? "\n" : "";
            stream.Seek(0, SeekOrigin.End);
            stream.Write(Encoding.UTF8.GetBytes(newLine + Line(sessionId, name) + "\n"));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static int ReadLastByte(FileStream stream)
    {
        stream.Seek(-1, SeekOrigin.End);
        return stream.ReadByte();
    }
}
