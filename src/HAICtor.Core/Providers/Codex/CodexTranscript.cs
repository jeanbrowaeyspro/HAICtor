using System.Text;
using System.Text.Json;
using HAICtor.Core.Json;
using HAICtor.Core.Relay;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Providers.Codex;

/// <summary>
/// Fil d'une session Codex : les notifications de codex app-server, ou l'historique redonné à la reprise, deviennent des
/// éléments du fil. Une réponse est complétée au fur et à mesure (<see cref="LiveReply"/>).
/// </summary>
public sealed class CodexTranscript(TimeProvider? clock = null) : AgentTranscript(clock)
{
    private readonly Dictionary<string, IReadOnlyList<CodexTool>> _tools = [];
    private readonly Dictionary<string, string> _sent = [];
    private readonly Dictionary<string, string> _turns = [];
    private readonly StringBuilder _reply = new();
    private readonly StringBuilder _speech = new();
    private DateTimeOffset _replyTime;
    private DateTimeOffset _speechTime;
    private string? _replyItem;
    private IReadOnlyList<TranscriptTask> _tasks = [];

    /// <summary>Réponse écrite, sinon parole de l'agent en conversation vocale.</summary>
    public override TranscriptEntry? LiveReply =>
        _reply.Length > 0 ? new TranscriptEntry(TranscriptEntryKind.Text, _replyTime, null, _reply.ToString())
        : _speech.Length > 0 ? new TranscriptEntry(TranscriptEntryKind.Text, _speechTime, null, _speech.ToString())
        : null;

    public override IReadOnlyList<TranscriptTask> Tasks => _tasks;

    /// <summary>Message envoyé par HAICtor : affiché tout de suite, son écho par Codex est écarté.</summary>
    /// <param name="id">Identifiant donné à Codex avec le message.</param>
    /// <param name="message">Message tel qu'il a été tapé, pièces jointes comprises.</param>
    /// <param name="sent">Texte transmis à Codex.</param>
    public void AddSent(string id, string message, string sent)
    {
        _sent[id] = sent;
        AddPrompt(message, id);
    }

    /// <summary>Message que Codex a refusé : aucun écho n'est attendu.</summary>
    public void ForgetSent(string id) => _sent.Remove(id);

    /// <summary>Tour d'un message de l'utilisateur (<see cref="TranscriptEntry.MessageId"/>), null s'il n'est pas connu.</summary>
    public string? TurnOf(string messageId) => _turns.GetValueOrDefault(messageId);

    /// <summary>Question de l'agent posée sur une carte.</summary>
    public void AddQuestion(RelayPermission request)
    {
        Flush();
        Add(new TranscriptEntry(TranscriptEntryKind.ToolUse, Clock.GetUtcNow(), request.Tool, request.InputJson ?? "")
        {
            ToolUseId = request.Id,
            Input = request.InputJson,
        });
    }

    /// <summary>Réponse donnée à une question (<see cref="AddQuestion"/>).</summary>
    public void AddAnswer(TranscriptEntry result) => Add(result);

    /// <summary>Outils d'un élément en cours, pour la carte d'une demande d'autorisation.</summary>
    public IReadOnlyList<CodexTool> ToolsOf(string itemId) => _tools.GetValueOrDefault(itemId) ?? [];

    public void SetName(string? name) => SetTitle(name);

    public void SetSkills(IReadOnlyList<AgentCommand> commands) => SetCommands(commands);

    public override void Reset()
    {
        base.Reset();
        _tools.Clear();
        _sent.Clear();
        _turns.Clear();
        _tasks = [];
        DropReply();
        _speech.Clear();
    }

    public override void Flush()
    {
        if (_reply.Length > 0)
            Add(new TranscriptEntry(TranscriptEntryKind.Text, _replyTime, null, _reply.ToString()));
        DropReply();
    }

    /// <summary>Historique d'un fil repris (Thread.turns).</summary>
    public void Replay(JsonElement thread)
    {
        SetTitle(JsonText.Text(thread, "name"));
        foreach (var turn in CodexItems.Elements(thread, "turns"))
        {
            var time = Seconds(turn, "startedAt") ?? Clock.GetUtcNow();
            foreach (var item in CodexItems.Elements(turn, "items"))
            {
                if (JsonText.Text(item, "type") == "userMessage")
                    AddUserMessage(item, time, JsonText.Text(turn, "id"));
                else
                    Complete(item, time);
            }
            EndTurn(turn, Seconds(turn, "completedAt") ?? time);
        }
        _tools.Clear();
    }

    /// <summary>Notification de Codex sur ce fil.</summary>
    public void Apply(string method, JsonElement parameters)
    {
        switch (method)
        {
            case "item/started":
                Start(Item(parameters), Milliseconds(parameters, "startedAtMs"));
                break;
            case "item/agentMessage/delta" or "item/plan/delta":
                Write(JsonText.Text(parameters, "itemId"), JsonText.Text(parameters, "delta"));
                break;
            case "item/completed":
                var item = Item(parameters);
                var time = Milliseconds(parameters, "completedAtMs");
                if (JsonText.Text(item, "type") != "userMessage")
                    Complete(item, time);
                else if (!IsEcho(item, JsonText.Text(parameters, "turnId")) && !CodexItems.IsSpoken(item))
                    AddUserMessage(item, time, JsonText.Text(parameters, "turnId"));
                break;
            case "turn/plan/updated":
                _tasks = [.. CodexItems.Elements(parameters, "plan").Select((step, index) => Task(step, index))];
                break;
            case "turn/completed" when parameters.TryGetProperty("turn", out var turn):
                Flush();
                EndTurn(turn, Clock.GetUtcNow());
                _tools.Clear();
                break;
            case "thread/tokenUsage/updated" when parameters.TryGetProperty("tokenUsage", out var usage):
                ReadUsage(usage);
                break;
            case "thread/name/updated":
                SetTitle(JsonText.Text(parameters, "threadName"));
                break;
            case "thread/realtime/transcript/delta" when JsonText.Text(parameters, "role") == "assistant":
                if (_speech.Length == 0)
                    _speechTime = Clock.GetUtcNow();
                _speech.Append(JsonText.Text(parameters, "delta"));
                OnLiveReplyChanged();
                break;
            case "thread/realtime/transcript/done":
                Spoken(JsonText.Text(parameters, "role"), JsonText.Text(parameters, "text"));
                break;
            case "thread/realtime/closed":
                Spoken("assistant", _speech.ToString());
                break;
        }
    }

    private static JsonElement Item(JsonElement parameters) => parameters.TryGetProperty("item", out var item) ? item : default;

    /// <summary>Phrase de la conversation vocale terminée, de l'utilisateur ou de l'agent.</summary>
    private void Spoken(string? role, string? text)
    {
        var user = role == "user";
        if (!string.IsNullOrWhiteSpace(text))
            Add(new TranscriptEntry(user ? TranscriptEntryKind.Prompt : TranscriptEntryKind.Text,
                user || _speech.Length == 0 ? Clock.GetUtcNow() : _speechTime, null, text.Trim()));
        if (!user)
            _speech.Clear();
    }

    private void Start(JsonElement item, DateTimeOffset time)
    {
        if (JsonText.Text(item, "type") is not ("agentMessage" or "userMessage" or "plan"))
            AddCalls(item, time);
    }

    private void Write(string? itemId, string? delta)
    {
        if (string.IsNullOrEmpty(delta))
            return;
        if (itemId != _replyItem)
            Flush();
        if (_reply.Length == 0)
            _replyTime = Clock.GetUtcNow();
        _replyItem = itemId;
        _reply.Append(delta);
        OnLiveReplyChanged();
    }

    private void Complete(JsonElement item, DateTimeOffset time)
    {
        switch (JsonText.Text(item, "type"))
        {
            case "agentMessage" or "plan":
                if (_replyItem is not null && _replyItem != JsonText.Text(item, "id"))
                    Flush();
                if (JsonText.Text(item, "text") is { } text && !string.IsNullOrWhiteSpace(text))
                    Add(new TranscriptEntry(TranscriptEntryKind.Text, _reply.Length > 0 ? _replyTime : time, null, text));
                DropReply();
                break;
            case "reasoning":
                var thought = string.Join("\n\n", CodexItems.Elements(item, "summary")
                    .Where(part => part.ValueKind == JsonValueKind.String).Select(part => part.GetString()));
                if (!string.IsNullOrWhiteSpace(thought))
                    Add(new TranscriptEntry(TranscriptEntryKind.Thinking, time, null, thought));
                break;
            case "contextCompaction":
                Add(new TranscriptEntry(TranscriptEntryKind.Notice, time, TranscriptEntries.CompactedNotice, ""));
                break;
            default:
                AddCalls(item, time);
                AddResults(item, time);
                break;
        }
    }

    /// <summary>Appels d'outils d'un élément, une seule fois : au début, ou à la fin s'il n'a pas été annoncé.</summary>
    private void AddCalls(JsonElement item, DateTimeOffset time)
    {
        if (JsonText.Text(item, "id") is not { } id || _tools.ContainsKey(id) || CodexItems.Tools(item) is not { Count: > 0 } tools)
            return;
        Flush();
        _tools[id] = tools;
        for (var index = 0; index < tools.Count; index++)
        {
            var tool = tools[index];
            Add(new TranscriptEntry(TranscriptEntryKind.ToolUse, time, tool.Name, tool.InputJson)
            {
                ToolUseId = CallId(id, index),
                Input = tool.InputJson,
                Summary = tool.Summary,
            });
        }
    }

    private void AddResults(JsonElement item, DateTimeOffset time)
    {
        if (JsonText.Text(item, "id") is not { } id || !_tools.TryGetValue(id, out var tools))
            return;
        var kind = CodexItems.Failed(item) ? TranscriptEntryKind.ToolError : TranscriptEntryKind.ToolResult;
        var output = TranscriptEntries.Shorten(CodexItems.Output(item));
        for (var index = 0; index < tools.Count; index++)
            Add(new TranscriptEntry(kind, time, tools[index].Name, output) { ToolUseId = CallId(id, index) });
    }

    private static string CallId(string id, int index) => index == 0 ? id : $"{id}#{index}";

    private void AddUserMessage(JsonElement item, DateTimeOffset time, string? turnId)
    {
        var (text, images) = CodexItems.UserMessage(item);
        if (text.Length == 0 && images.Count == 0)
            return;
        // Identifiant donné par HAICtor à l'envoi, sinon celui de Codex : le même dans la copie du fil et à la reprise.
        var id = JsonText.Text(item, "clientId") ?? JsonText.Text(item, "id");
        NoteTurn(id, turnId);
        AddUserText(time, text, images, id);
    }

    private void NoteTurn(string? messageId, string? turnId)
    {
        if (messageId is not null && turnId is not null)
            _turns[messageId] = turnId;
    }

    /// <summary>Message envoyé par HAICtor et déjà affiché, reconnu à son identifiant, sinon à son texte.</summary>
    private bool IsEcho(JsonElement item, string? turnId)
    {
        if (JsonText.Text(item, "clientId") is { } id && _sent.Remove(id))
        {
            NoteTurn(id, turnId);
            return true;
        }
        var text = string.Join("\n", CodexItems.Elements(item, "content").Select(part => JsonText.Text(part, "text")).OfType<string>());
        if (_sent.FirstOrDefault(sent => sent.Value == text).Key is not { } known)
            return false;
        _sent.Remove(known);
        NoteTurn(known, turnId);
        return true;
    }

    /// <summary>Tour arrêté par l'utilisateur ou en échec : dit dans le fil.</summary>
    private void EndTurn(JsonElement turn, DateTimeOffset time)
    {
        switch (JsonText.Text(turn, "status"))
        {
            case "interrupted":
                Add(new TranscriptEntry(TranscriptEntryKind.Notice, time, TranscriptEntries.InterruptedNotice, ""));
                break;
            case "failed":
                var message = turn.TryGetProperty("error", out var error) ? JsonText.Text(error, "message") : null;
                Add(new TranscriptEntry(TranscriptEntryKind.Notice, time, "Codex", message ?? ""));
                break;
        }
    }

    private void ReadUsage(JsonElement usage)
    {
        var total = Detail(usage, "total");
        var last = Detail(usage, "last");
        SetUsage(new AgentUsage(Number(last, "totalTokens"), Number(usage, "modelContextWindow"), Number(total, "totalTokens"),
            Number(total, "outputTokens")), outputBefore: Number(total, "outputTokens") - Number(last, "outputTokens"));
    }

    private void DropReply()
    {
        _reply.Clear();
        _replyItem = null;
    }

    private static TranscriptTask Task(JsonElement step, int index) => new(index.ToString(), JsonText.Text(step, "step") ?? "", null,
        JsonText.Text(step, "status") switch
        {
            "completed" => TranscriptTaskStatus.Completed,
            "inProgress" => TranscriptTaskStatus.InProgress,
            _ => TranscriptTaskStatus.Pending,
        });

    private static JsonElement Detail(JsonElement usage, string name) => usage.TryGetProperty(name, out var detail) ? detail : default;

    private static long Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt64()
            : 0;

    private DateTimeOffset Milliseconds(JsonElement element, string name) =>
        Number(element, name) is var value and > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(value) : Clock.GetUtcNow();

    private static DateTimeOffset? Seconds(JsonElement element, string name) =>
        Number(element, name) is var value and > 0 ? DateTimeOffset.FromUnixTimeSeconds(value) : null;
}
