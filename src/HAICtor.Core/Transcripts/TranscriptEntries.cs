using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HAICtor.Core.Compaction;
using static HAICtor.Core.Json.JsonText;
using static HAICtor.Core.Transcripts.TranscriptJson;

namespace HAICtor.Core.Transcripts;

public enum TranscriptEntryKind
{
    /// <summary>Message de l'utilisateur (ou consigne reçue par un sous-agent).</summary>
    Prompt,

    /// <summary>Texte écrit par Claude.</summary>
    Text,

    /// <summary>Appel d'outil : nom de l'outil et ses paramètres.</summary>
    ToolUse,

    /// <summary>Résultat d'un outil.</summary>
    ToolResult,

    /// <summary>Résultat d'un outil en erreur.</summary>
    ToolError,

    /// <summary>
    /// Ligne écrite par Claude Code et non par l'utilisateur : commande locale (/model...), sa sortie, interruption.
    /// <see cref="TranscriptEntry.Title"/> donne la nature (<see cref="TranscriptEntries"/>).
    /// </summary>
    Notice,

    /// <summary>
    /// Résumé d'une session : celui que /compact écrit (<see cref="TranscriptEntries.CompactedNotice"/>) ou le texte
    /// de reprise qu'HAICtor donne à la session qui suit un compactage (<see cref="TranscriptEntries.ResumedNotice"/>).
    /// </summary>
    Summary,

    /// <summary>
    /// Message de l'utilisateur pris dans la file d'attente de Claude Code, ou qui en sort sans être envoyé ; conversation
    /// d'une session seulement. <see cref="TranscriptEntry.Title"/> donne l'opération (<see cref="TranscriptEntries.EnqueuedOperation"/>...).
    /// </summary>
    Queue,

    /// <summary>Réflexion de Claude avant sa réponse (bloc "thinking" non vide).</summary>
    Thinking,
}

/// <summary>
/// Élément d'un échange lu dans un fichier .jsonl. <see cref="Title"/> est le nom de l'outil pour un appel ou un
/// résultat ; <see cref="ToolUseId"/> relie un résultat à son appel ; <see cref="Summary"/> résume un appel en une ligne.
/// </summary>
public sealed record TranscriptEntry(TranscriptEntryKind Kind, DateTimeOffset Time, string? Title, string Text)
{
    public string? ToolUseId { get; init; }

    public string? Summary { get; init; }

    /// <summary>Paramètres d'un appel d'outil, en JSON brut.</summary>
    public string? Input { get; init; }

    /// <summary>Identifiant de la ligne d'un message de l'utilisateur (uuid), null pour les autres éléments.</summary>
    public string? Uuid { get; init; }

    /// <summary>
    /// Ligne qui précède un message de l'utilisateur dans l'échange (parentUuid ; null au début). Après un retour
    /// en arrière (/rewind), le message suivant reprend le parent du message abandonné.
    /// </summary>
    public string? ParentUuid { get; init; }

    /// <summary>Identifiant d'un message de l'utilisateur chez un agent sans .jsonl, null pour les autres éléments.</summary>
    public string? MessageId { get; init; }

    /// <summary>Réponses données à une question (résultat d'AskUserQuestion), dans l'ordre des questions ; vide sinon.</summary>
    public IReadOnlyList<QuestionAnswer> Answers { get; init; } = [];

    /// <summary>Résultat d'outil complet (non coupé) quand il commence comme un objet ou une liste JSON ; null sinon.</summary>
    public string? Json { get; init; }

    /// <summary>Images d'un résultat d'outil ; vide sinon.</summary>
    public IReadOnlyList<ToolImage> Images { get; init; } = [];
}

/// <summary>Réponse à une question d'AskUserQuestion : titre court de la question (son texte s'il manque) et réponse.</summary>
public sealed record QuestionAnswer(string Header, string Answer);

/// <summary>
/// Découpe une ligne .jsonl de Claude Code en éléments d'échange (messages, textes, appels et résultats d'outils),
/// sans état : la réflexion, les rappels du système (isMeta) et les lignes techniques sont ignorés, les longs textes
/// coupés. Commun à la conversation d'une session et au détail d'un sous-agent.
/// </summary>
public static partial class TranscriptEntries
{
    /// <summary>Longueur affichée au plus pour un élément : les gros résultats d'outils (fichiers lus) sont coupés.</summary>
    public const int MaxTextLength = 20_000;

    /// <summary>Longueur au-delà de laquelle un résultat JSON n'est pas gardé pour sa vue en tableau ou en arbre.</summary>
    public const int MaxJsonLength = 1_000_000;

    /// <summary>Natures d'une ligne <see cref="TranscriptEntryKind.Notice"/>.</summary>
    public const string CommandNotice = "command";
    public const string OutputNotice = "output";
    public const string InterruptedNotice = "interrupted";
    public const string CompactedNotice = "compacted";
    public const string ResumedNotice = "resumed";
    public const string ReloadedNotice = "reloaded";

    /// <summary>Commandes de rechargement envoyées par HAICtor (<see cref="Sessions.PluginReload"/>), jamais affichées.</summary>
    private static readonly string[] ReloadCommands = [Sessions.PluginReload.PluginsCommand, Sessions.PluginReload.SkillsCommand];

    /// <summary>Début de la sortie de /reload-plugins ("Reloaded: 13 plugins...") et de /reload-skills ("Reloaded skills: ...").</summary>
    private const string ReloadedPrefix = "Reloaded";

    /// <summary>Opérations d'une ligne <see cref="TranscriptEntryKind.Queue"/> : message mis en file, remis dans la saisie de Claude Code, abandonné.</summary>
    public const string EnqueuedOperation = "enqueue";
    public const string ReturnedOperation = "return";
    public const string ClearedOperation = "clear";

    internal const string InterruptedPrefix = "[Request interrupted by user";

    /// <summary>Fin d'un texte coupé par <see cref="Shorten"/>.</summary>
    public const string ShortenedSuffix = "\n[...]";

    /// <summary>Balises &lt;pasted_content id="..."&gt; dont Claude Code encadre un long texte collé.</summary>
    [GeneratedRegex("""<pasted_content id="[^"]*">\r?\n?|\r?\n?</pasted_content id="[^"]*">""")]
    private static partial Regex PastedContentTag();

    /// <summary>Messages glissés par Claude Code (avertissement des commandes locales, fin d'une tâche de fond), jamais affichés.</summary>
    private static readonly string[] HiddenPrefixes = ["<local-command-caveat>", "<task-notification>", "<system-reminder>"];

    /// <summary>Éléments de la conversation principale d'un fichier .jsonl entier ; aucun s'il n'existe pas.</summary>
    public static IReadOnlyList<TranscriptEntry> ReadFile(string path) =>
        [.. new TranscriptTailReader(path).ReadNewLines().SelectMany(line => Parse(line, mainConversation: true))];

    /// <summary>Éléments de la ligne ; aucun si elle est illisible ou sans intérêt.</summary>
    /// <param name="mainConversation">Vrai pour la conversation d'une session : les lignes des sous-agents (isSidechain) sont ignorées.</param>
    public static IReadOnlyList<TranscriptEntry> Parse(string line, bool mainConversation = false)
    {
        var entries = new List<TranscriptEntry>();
        using var document = TryParse(line);
        if (document is null)
            return entries;
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Bool(root, "isMeta") || (mainConversation && Bool(root, "isSidechain")))
            return entries;
        var time = Timestamp(root);
        if (QueuedPrompt(root) is { } queued)
        {
            AddPrompt(queued, time, entries);
            return entries;
        }
        if (mainConversation && QueueOperation(root) is { } operation && Text(root, "content") is { Length: > 0 } content)
        {
            entries.Add(new TranscriptEntry(TranscriptEntryKind.Queue, time, operation, content));
            return entries;
        }
        // Sortie d'une commande locale (/reload-plugins...) écrite par Claude Code en ligne système, sans message.
        if (Text(root, "type") == "system" && Text(root, "subtype") == "local_command")
        {
            AddPrompt(Text(root, "content"), time, entries);
            return entries;
        }
        if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
            return entries;
        switch (Text(root, "type"))
        {
            case "user" when Bool(root, "isCompactSummary"):
                entries.Add(new TranscriptEntry(TranscriptEntryKind.Summary, time, CompactedNotice, Shorten(SummaryText(message))));
                break;
            case "user":
                ParseUser(message, root.TryGetProperty("toolUseResult", out var result) ? result : default, time, entries);
                Link(entries, Text(root, "uuid"), Text(root, "parentUuid"));
                break;
            case "assistant" when Text(message, "model") != "<synthetic>" || Bool(root, "isApiErrorMessage"):
                ParseAssistant(message, time, entries);
                break;
        }
        return entries;
    }

    /// <summary>
    /// Message tapé pendant que Claude travaillait et absorbé par la réponse en cours : Claude Code ne l'écrit pas comme
    /// un message de l'utilisateur, mais comme une pièce jointe "queued_command" ; null pour toute autre ligne.
    /// </summary>
    private static string? QueuedPrompt(JsonElement root) =>
        Text(root, "type") == "attachment"
        && root.TryGetProperty("attachment", out var attachment) && attachment.ValueKind == JsonValueKind.Object
        && Text(attachment, "type") == "queued_command"
        && attachment.TryGetProperty("origin", out var origin) && origin.ValueKind == JsonValueKind.Object
        && Text(origin, "kind") == "human"
            ? Text(attachment, "prompt")
            : null;

    /// <summary>
    /// Opération utile au chat d'une ligne "queue-operation" ; null pour les autres. Échap, ou flèche haut, remet les
    /// messages en file dans la saisie de Claude Code (popAll, popOne) ; l'arrêt des agents de fond les abandonne
    /// (remove "cleared_on_cancel"). Un message absorbé par la réponse en cours a sa propre ligne (<see cref="QueuedPrompt"/>).
    /// </summary>
    private static string? QueueOperation(JsonElement root) =>
        Text(root, "type") != "queue-operation" ? null : Text(root, "operation") switch
        {
            "enqueue" => EnqueuedOperation,
            "popAll" or "popOne" => ReturnedOperation,
            "remove" when Text(root, "reason") == "cleared_on_cancel" => ClearedOperation,
            _ => null,
        };

    /// <param name="result">Résultat détaillé de l'outil (toolUseResult) d'une ligne de résultat, sinon default.</param>
    private static void ParseUser(JsonElement message, JsonElement result, DateTimeOffset time, List<TranscriptEntry> entries)
    {
        if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
        {
            AddPrompt(content.GetString(), time, entries);
            return;
        }
        foreach (var block in Blocks(message))
        {
            switch (Text(block, "type"))
            {
                case "text":
                    AddPrompt(Text(block, "text"), time, entries);
                    break;
                case "tool_result":
                    var kind = Bool(block, "is_error") ? TranscriptEntryKind.ToolError : TranscriptEntryKind.ToolResult;
                    var text = ResultText(block);
                    var images = ToolImage.Of(block);
                    var entry = new TranscriptEntry(kind, time, null, Shorten(text))
                    {
                        ToolUseId = Text(block, "tool_use_id"),
                        Answers = Answers(result),
                        Json = text.Length <= MaxJsonLength && text.AsSpan().TrimStart() is [ '{' or '[', ..] ? text : null,
                        Images = images,
                    };
                    // Résultat fait seulement d'images (capture d'un outil MCP) : gardé malgré son texte vide.
                    if (images.Count > 0)
                        entries.Add(entry);
                    else
                        Add(entries, entry);
                    break;
            }
        }
    }

    /// <summary>
    /// Réponses d'un résultat d'AskUserQuestion ({"questions": [{"question", "header"...}], "answers": {question: réponse}}),
    /// dans l'ordre des questions, avec leur titre court ; aucune pour un autre résultat.
    /// </summary>
    private static IReadOnlyList<QuestionAnswer> Answers(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("answers", out var answers) || answers.ValueKind != JsonValueKind.Object)
            return [];
        var headers = new Dictionary<string, string>();
        if (result.TryGetProperty("questions", out var questions) && questions.ValueKind == JsonValueKind.Array)
            foreach (var question in questions.EnumerateArray())
                if (Text(question, "question") is { } text && Text(question, "header") is { Length: > 0 } header)
                    headers.TryAdd(text, header);
        return answers.EnumerateObject()
            .Where(answer => answer.Value.ValueKind == JsonValueKind.String)
            .Select(answer => new QuestionAnswer(headers.GetValueOrDefault(answer.Name, answer.Name), answer.Value.GetString() ?? ""))
            .ToList();
    }

    /// <summary>Message de l'utilisateur, ou ligne de Claude Code déguisée en message (commande locale, sortie, interruption).</summary>
    private static void AddPrompt(string? text, DateTimeOffset time, List<TranscriptEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        if (text.StartsWith(InterruptedPrefix, StringComparison.Ordinal))
            entries.Add(new TranscriptEntry(TranscriptEntryKind.Notice, time, InterruptedNotice, ""));
        else if (Tag(text, "command-name") is { } command)
        {
            if (!ReloadCommands.Contains(command))
                entries.Add(new TranscriptEntry(TranscriptEntryKind.Notice, time, CommandNotice, $"{command} {Tag(text, "command-args")}".Trim()));
        }
        else if (Tag(text, "local-command-stdout") is { } reloaded && reloaded.StartsWith(ReloadedPrefix, StringComparison.Ordinal))
            entries.Add(new TranscriptEntry(TranscriptEntryKind.Notice, time, ReloadedNotice, ""));
        else if ((Tag(text, "local-command-stdout") ?? Tag(text, "local-command-stderr") ?? Tag(text, "bash-stdout")) is { } output)
            Add(entries, new TranscriptEntry(TranscriptEntryKind.Notice, time, OutputNotice, Shorten(output.Trim())));
        else if (Tag(text, "bash-input") is { } bash)
            entries.Add(new TranscriptEntry(TranscriptEntryKind.Notice, time, CommandNotice, "! " + bash));
        else if (Unpasted(text) is var unpasted && ResumeEntries(time, unpasted) is { } resumed)
            entries.AddRange(resumed);
        else if (!HiddenPrefixes.Any(prefix => text.StartsWith(prefix, StringComparison.Ordinal)))
            entries.Add(new TranscriptEntry(TranscriptEntryKind.Prompt, time, null, Shorten(unpasted.Trim('\r', '\n'))));
    }

    /// <summary>Messages de l'utilisateur de la ligne : son identifiant et celui de la ligne qui la précède.</summary>
    private static void Link(List<TranscriptEntry> entries, string? uuid, string? parentUuid)
    {
        if (uuid is null)
            return;
        for (var index = 0; index < entries.Count; index++)
        {
            if (entries[index].Kind == TranscriptEntryKind.Prompt)
                entries[index] = entries[index] with { Uuid = uuid, ParentUuid = parentUuid };
        }
    }

    private static void ParseAssistant(JsonElement message, DateTimeOffset time, List<TranscriptEntry> entries)
    {
        foreach (var block in Blocks(message))
        {
            switch (Text(block, "type"))
            {
                case "text" when Text(block, "text") is { } text && !string.IsNullOrWhiteSpace(text):
                    entries.Add(new TranscriptEntry(TranscriptEntryKind.Text, time, null, Shorten(text)));
                    break;
                case "thinking" when Text(block, "thinking") is { } thinking && !string.IsNullOrWhiteSpace(thinking):
                    entries.Add(new TranscriptEntry(TranscriptEntryKind.Thinking, time, null, Shorten(thinking.Trim())));
                    break;
                case "tool_use" when Text(block, "name") is { } name:
                    var input = block.TryGetProperty("input", out var value) ? value : default;
                    entries.Add(new TranscriptEntry(TranscriptEntryKind.ToolUse, time, name, Shorten(Parameters(input)))
                    {
                        ToolUseId = Text(block, "id"),
                        Summary = ToolSummary.Of(input),
                        Input = input.ValueKind == JsonValueKind.Object ? input.GetRawText() : null,
                    });
                    break;
            }
        }
    }

    private static void Add(List<TranscriptEntry> entries, TranscriptEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.Text))
            entries.Add(entry);
    }

    /// <summary>
    /// Texte de reprise d'un compactage ou d'un changement d'agent : le résumé, puis le message de l'utilisateur qui l'a
    /// envoyé ; null pour un autre message.
    /// </summary>
    public static IReadOnlyList<TranscriptEntry>? ResumeEntries(DateTimeOffset time, string text)
    {
        if (!BackgroundCompaction.IsResumePrompt(text.TrimStart()))
            return null;
        var (context, message) = BackgroundCompaction.SplitResumePrompt(text.Trim());
        var summary = new TranscriptEntry(TranscriptEntryKind.Summary, time, ResumedNotice, Shorten(context));
        return string.IsNullOrWhiteSpace(message)
            ? [summary]
            : [summary, new TranscriptEntry(TranscriptEntryKind.Prompt, time, null, Shorten(message.Trim('\r', '\n')))];
    }

    /// <summary>Texte sans les balises &lt;pasted_content&gt; des parties collées.</summary>
    public static string Unpasted(string text) => PastedContentTag().Replace(text, "");

    /// <summary>Texte d'un résumé de /compact : chaîne, ou blocs de texte mis bout à bout.</summary>
    private static string SummaryText(JsonElement message) =>
        message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
            ? content.GetString() ?? ""
            : string.Join("\n\n", Blocks(message).Where(block => Text(block, "type") == "text").Select(block => Text(block, "text")));

    /// <summary>Contenu de la première balise &lt;name&gt;...&lt;/name&gt; du texte, ou null.</summary>
    private static string? Tag(string text, string name)
    {
        var open = $"<{name}>";
        var start = text.IndexOf(open, StringComparison.Ordinal);
        if (start < 0)
            return null;
        start += open.Length;
        var end = text.IndexOf($"</{name}>", start, StringComparison.Ordinal);
        return end < 0 ? null : text[start..end];
    }

    /// <summary>Paramètres d'un outil, un par ligne : "nom : valeur", texte brut pour une chaîne, JSON sinon.</summary>
    public static string Parameters(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
            return "";
        var text = new StringBuilder();
        foreach (var property in input.EnumerateObject())
        {
            if (text.Length > 0)
                text.Append('\n');
            var value = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.GetRawText();
            text.Append(property.Name).Append(": ").Append(value);
        }
        return text.ToString();
    }

    public static string Shorten(string text) =>
        text.Length <= MaxTextLength ? text : string.Concat(text.AsSpan(0, MaxTextLength), ShortenedSuffix);
}
