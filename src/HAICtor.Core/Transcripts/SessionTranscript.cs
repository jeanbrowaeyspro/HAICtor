using System.Text.Json;
using System.Text.RegularExpressions;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Model;
using static HAICtor.Core.Json.JsonText;
using static HAICtor.Core.Transcripts.TranscriptJson;

namespace HAICtor.Core.Transcripts;

/// <summary>
/// Session reconstituée ligne à ligne à partir de son fichier .jsonl : état, modèle, contexte consommé,
/// sous-agents, tâches et titre. Les lignes des sous-agents (isSidechain) et les messages synthétiques sont ignorés.
/// </summary>
public sealed partial class SessionTranscript
{
    public const long DefaultContextWindow = 200_000;
    public const long LongContextWindow = 1_000_000;

    private const string SyntheticModel = "<synthetic>";
    private const string LongContextModelSuffix = "[1m]";
    private const string LongContextBeta = "context-1m";

    /// <summary>Écart signalé pour une ligne de .jsonl qui n'est pas un objet JSON (partagé avec le relevé de consommation).</summary>
    internal const string UnreadableLine = "ligne de .jsonl illisible";

    /// <summary>Seules les lignes qui contiennent l'un de ces textes peuvent changer l'état (tri rapide avant lecture JSON).</summary>
    private static readonly string[] UsefulMarkers = ["\"assistant\"", "\"user\"", "\"queue-operation\"", TurnDuration, LongContextBeta];

    /// <summary>
    /// Ligne système écrite par Claude Code à chaque fin de tour de la session principale, y compris après un arrêt
    /// par un hook (pause de HAICtor), qui ne laisse aucune réponse finale de l'assistant.
    /// </summary>
    private const string TurnDuration = "turn_duration";

    /// <summary>Fins de tour de l'assistant : la main revient à l'utilisateur.</summary>
    private static readonly HashSet<string> TurnEndReasons = ["end_turn", "stop_sequence", "refusal"];

    private static readonly HashSet<string> AgentTools = ["Agent", "Task"];

    /// <summary>Lignes de l'utilisateur qui ne lancent pas de tour (commandes locales) ou qui l'interrompent.</summary>
    /// <summary>
    /// Messages de Claude Code lui-même (fin d'une tâche de fond, compte rendu d'un sous-agent) : ils ne lancent pas
    /// un tour à eux seuls, Claude peut ne jamais les traiter (limite d'utilisation atteinte). Le tour démarre avec
    /// sa réponse.
    /// </summary>
    private static readonly string[] NotificationPrefixes = ["<task-notification>", "<agent-message"];

    private const string InterruptedPrefix = "[Request interrupted by user";

    private static readonly string[] LocalCommandPrefixes =
        ["<command-name>", "<local-command-stdout>", "<local-command-stderr>", "<local-command-caveat>"];

    private readonly Dictionary<string, string> _pendingTools = [];
    private readonly Dictionary<string, (string Subject, string? ActiveForm)> _pendingTaskCreates = [];
    private readonly List<SubagentInfo> _subagents = [];
    private readonly List<TranscriptTask> _tasks = [];
    private readonly TranscriptTitle _title = new();

    /// <summary>Commandes lancées en arrière-plan (Bash run_in_background) pas encore finies : identifiant et heure de lancement.</summary>
    private readonly Dictionary<string, DateTimeOffset> _backgroundCommands = [];

    /// <summary>Jetons de sortie de chaque réponse du tour en cours, par identifiant de message (ses blocs répètent l'usage).</summary>
    private readonly Dictionary<string, long> _turnOutputTokens = [];
    private SessionState _state = SessionState.Idle;
    private string? _model;
    private long? _contextTokens;
    private bool _longContext;
    private string? _permissionMode;
    private DateTimeOffset? _permissionModeAt;
    private DateTimeOffset? _stateAt;
    private bool _loginRequired;

    /// <summary>Repart de zéro (fichier réécrit).</summary>
    public void Reset()
    {
        _pendingTools.Clear();
        _pendingTaskCreates.Clear();
        _subagents.Clear();
        _tasks.Clear();
        _title.Reset();
        _backgroundCommands.Clear();
        _turnOutputTokens.Clear();
        _state = SessionState.Idle;
        _model = null;
        _contextTokens = null;
        _longContext = false;
        _permissionMode = null;
        _permissionModeAt = null;
        _stateAt = null;
        _loginRequired = false;
    }

    /// <summary>Prend en compte une ligne du fichier ; une ligne illisible ou sans intérêt est ignorée.</summary>
    public void Apply(string line)
    {
        _title.Apply(line);
        if (!UsefulMarkers.Any(marker => line.Contains(marker, StringComparison.Ordinal)))
            return;
        using var document = TryParse(line);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
        {
            FormatDrift.Shared.Report(FunctionFamily.History, UnreadableLine);
            return;
        }
        var root = document.RootElement;
        if (Bool(root, "isSidechain"))
            return;
        var type = Text(root, "type");
        if (type is null)
            FormatDrift.Shared.Report(FunctionFamily.History, "ligne de .jsonl sans type");
        switch (type)
        {
            case "assistant":
                ApplyAssistant(root);
                break;
            case "user":
                ApplyUser(root);
                break;
            case "queue-operation":
                ApplyQueueOperation(root);
                break;
            // Tour déjà rendu à l'utilisateur (réponse finie, interruption) : son état reste.
            case "system" when Text(root, "subtype") == TurnDuration && _state is SessionState.Running or SessionState.WaitingForInput:
                _pendingTools.Clear();
                SetState(SessionState.Finished, Timestamp(root));
                break;
            default:
                // Requête envoyée avec l'option de contexte d'un million de jetons.
                if (type?.StartsWith("api-request", StringComparison.Ordinal) == true && line.Contains(LongContextBeta, StringComparison.Ordinal))
                    _longContext = true;
                break;
        }
    }

    public TranscriptSnapshot Snapshot()
    {
        var window = _longContext || _contextTokens > DefaultContextWindow ? LongContextWindow : DefaultContextWindow;
        return new TranscriptSnapshot(_state, _model, _contextTokens, window, [.. _subagents], [.. _tasks])
        {
            PermissionMode = _permissionMode,
            PermissionModeAt = _permissionModeAt,
            StateAt = _stateAt,
            LoginRequired = _loginRequired,
            Title = _title.Value,
            BackgroundCommandsStartedAt = [.. _backgroundCommands.Values],
            TurnOutputTokens = _turnOutputTokens.Values.Sum(),
        };
    }

    private void ApplyAssistant(JsonElement root)
    {
        if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
        {
            FormatDrift.Shared.Report(FunctionFamily.History, "ligne assistant de .jsonl sans message");
            return;
        }
        var model = Text(message, "model");
        if (IsLoginError(root, message))
        {
            // Connexion expirée ou absente : Claude Code a répondu par un message d'erreur à la place de Claude.
            _loginRequired = true;
            SetState(SessionState.Finished, Timestamp(root));
            return;
        }
        if (model == SyntheticModel)
            return;
        _loginRequired = false;
        _model = model ?? _model;
        if (IsLongContextModel(model) || IsLongContextModel(Text(root, "requestedModel")))
            _longContext = true;
        if (message.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            _contextTokens = Number(usage, "input_tokens") + Number(usage, "cache_creation_input_tokens") + Number(usage, "cache_read_input_tokens");
            if (Text(message, "id") is { } messageId)
                _turnOutputTokens[messageId] = Number(usage, "output_tokens");
        }

        var timestamp = Timestamp(root);
        foreach (var block in Blocks(message))
        {
            if (Text(block, "type") == "tool_use" && Text(block, "id") is { } id && Text(block, "name") is { } name)
            {
                _pendingTools[id] = name;
                OnToolUse(id, name, block.TryGetProperty("input", out var input) ? input : default, timestamp);
            }
        }

        var turnEnded = Text(message, "stop_reason") is { } reason && TurnEndReasons.Contains(reason) && _pendingTools.Count == 0;
        SetState(turnEnded ? SessionState.Finished : WorkingState, timestamp);
    }

    /// <summary>Tour en cours : en attente tant qu'une question posée à l'utilisateur n'a pas de réponse.</summary>
    private SessionState WorkingState =>
        _pendingTools.Values.Any(QuestionTools.Contains) ? SessionState.WaitingForInput : SessionState.Running;

    private void ApplyUser(JsonElement root)
    {
        // Rappel du système (isMeta, ex. nom de session après /rename) : pas un message de l'utilisateur, pas de nouveau tour.
        if (Bool(root, "isMeta"))
            return;
        // Mode de permission en vigueur quand l'utilisateur a écrit (changé aussi par Maj+Tab dans le terminal).
        if (Text(root, "permissionMode") is { } permissionMode)
        {
            _permissionMode = permissionMode;
            _permissionModeAt = Timestamp(root);
        }
        if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object
            || !message.TryGetProperty("content", out var content))
            return;
        var timestamp = Timestamp(root);
        if (content.ValueKind == JsonValueKind.String)
        {
            OnPrompt(content.GetString() ?? "", timestamp);
            return;
        }

        var hasToolResult = false;
        string? prompt = null;
        foreach (var block in Blocks(message))
        {
            switch (Text(block, "type"))
            {
                case "tool_result":
                    hasToolResult = true;
                    OnToolResult(block, root.TryGetProperty("toolUseResult", out var result) ? result : default, timestamp);
                    break;
                case "text":
                    prompt ??= Text(block, "text");
                    break;
            }
        }
        if (hasToolResult)
            SetState(WorkingState, timestamp);
        else if (prompt is not null)
            OnPrompt(prompt, timestamp);
    }

    /// <summary>
    /// Message de l'utilisateur : nouveau tour, sauf interruption ou commande locale (rien de nouveau à voir). Une
    /// commande locale après une réponse finie (rechargement des plugins, /model envoyés par HAICtor) laisse la réponse
    /// finie et son heure : elle reste à lire.
    /// </summary>
    private void OnPrompt(string text, DateTimeOffset timestamp)
    {
        if (IsNotification(text))
            return;
        var localCommand = LocalCommandPrefixes.Any(prefix => text.StartsWith(prefix, StringComparison.Ordinal));
        if (localCommand && _state == SessionState.Finished)
            return;
        _pendingTools.Clear();
        var idle = localCommand || text.StartsWith(InterruptedPrefix, StringComparison.Ordinal);
        if (!idle)
            _turnOutputTokens.Clear();
        SetState(idle ? SessionState.Idle : SessionState.Running, timestamp);
    }

    private static bool IsNotification(string text) =>
        NotificationPrefixes.Any(prefix => text.StartsWith(prefix, StringComparison.Ordinal));

    private void SetState(SessionState state, DateTimeOffset at)
    {
        _state = state;
        _stateAt = at;
    }

    /// <summary>
    /// Message mis en file (envoyé pendant que l'agent travaille), ou fin d'un sous-agent ou d'une commande lancés en
    /// arrière-plan. Cette fin ne relance pas toujours un tour (commande arrêtée) : l'état n'en dépend pas, le tour
    /// qu'elle déclenche s'écrit ensuite comme un message.
    /// </summary>
    private void ApplyQueueOperation(JsonElement root)
    {
        if (Text(root, "operation") != "enqueue")
            return;
        var content = Text(root, "content");
        if (content is null || NotificationTaskId().Match(content) is not { Success: true } id)
        {
            if (content is null || !IsNotification(content))
                SetState(SessionState.Running, Timestamp(root));
            return;
        }
        var status = NotificationStatus().Match(content);
        EndBackgroundTask(id.Groups[1].Value, !status.Success || status.Groups[1].Value == "completed", Timestamp(root));
    }

    /// <summary>Fin d'une commande ou d'un sous-agent lancés en arrière-plan : notification, ou arrêt par TaskStop.</summary>
    private void EndBackgroundTask(string taskId, bool completed, DateTimeOffset? at)
    {
        _backgroundCommands.Remove(taskId);
        var index = _subagents.FindIndex(s => s.AgentId == taskId);
        if (index < 0)
            return;
        _subagents[index] = _subagents[index] with
        {
            EndedAt = at,
            State = completed ? SubagentState.Completed : SubagentState.Failed,
        };
    }

    private void OnToolUse(string id, string name, JsonElement input, DateTimeOffset timestamp)
    {
        if (input.ValueKind != JsonValueKind.Object)
            return;
        switch (name)
        {
            case var agent when AgentTools.Contains(agent):
                if (Text(input, "description") is { } description)
                    _subagents.Add(new SubagentInfo(id, null, description, timestamp, null, SubagentState.Running));
                break;
            case "TodoWrite":
                if (input.TryGetProperty("todos", out var todos) && todos.ValueKind == JsonValueKind.Array)
                {
                    _tasks.Clear();
                    foreach (var todo in todos.EnumerateArray())
                    {
                        if (Text(todo, "content") is { } subject)
                            _tasks.Add(new TranscriptTask((_tasks.Count + 1).ToString(), subject, Text(todo, "activeForm"), Status(Text(todo, "status"))));
                    }
                }
                break;
            case "TaskCreate":
                if (Text(input, "subject") is { } created)
                    _pendingTaskCreates[id] = (created, Text(input, "activeForm"));
                break;
            case "TaskUpdate":
                UpdateTask(input);
                break;
        }
    }

    private void UpdateTask(JsonElement input)
    {
        var index = _tasks.FindIndex(t => t.Id == Text(input, "taskId"));
        if (index < 0)
            return;
        var status = Text(input, "status");
        if (status == "deleted")
        {
            _tasks.RemoveAt(index);
            return;
        }
        var task = _tasks[index];
        _tasks[index] = task with
        {
            Subject = Text(input, "subject") ?? task.Subject,
            ActiveForm = Text(input, "activeForm") ?? task.ActiveForm,
            Status = status is null ? task.Status : Status(status),
        };
    }

    private void OnToolResult(JsonElement block, JsonElement result, DateTimeOffset timestamp)
    {
        if (Text(block, "tool_use_id") is not { } id || !_pendingTools.Remove(id, out var name))
            return;
        var failed = Bool(block, "is_error");
        if (result.ValueKind == JsonValueKind.Object && Text(result, "backgroundTaskId") is { } backgroundId && !failed)
        {
            // Commande lancée en arrière-plan : sa fin arrivera par une notification.
            _backgroundCommands[backgroundId] = timestamp;
        }
        else if (AgentTools.Contains(name))
        {
            var index = _subagents.FindIndex(s => s.ToolUseId == id);
            if (index < 0)
                return;
            var subagent = _subagents[index] with { AgentId = result.ValueKind == JsonValueKind.Object ? Text(result, "agentId") : null };
            // Lancé en arrière-plan : sa fin arrivera par une notification.
            var launchedInBackground = result.ValueKind == JsonValueKind.Object && Text(result, "status") == "async_launched";
            _subagents[index] = launchedInBackground && !failed
                ? subagent
                : subagent with { EndedAt = timestamp, State = failed ? SubagentState.Failed : SubagentState.Completed };
        }
        else if (name == "SendMessage" && !failed && result.ValueKind == JsonValueKind.Object
                 && Text(result, "resumedAgentId") is { } resumed
                 && _subagents.FindIndex(s => s.AgentId == resumed) is var resumedIndex and >= 0)
        {
            // Sous-agent repris par un message : de nouveau en cours, sa fin arrivera par une notification.
            _subagents[resumedIndex] = _subagents[resumedIndex] with { EndedAt = null, State = SubagentState.Running };
        }
        else if (name == "TaskStop" && !failed && result.ValueKind == JsonValueKind.Object && Text(result, "task_id") is { } stoppedId)
        {
            // Tâche de fond arrêtée : Claude Code n'en écrit aucune notification de fin.
            EndBackgroundTask(stoppedId, completed: false, timestamp);
        }
        else if (name == "TaskCreate" && _pendingTaskCreates.Remove(id, out var created) && !failed
                 && CreatedTaskId().Match(ResultText(block)) is { Success: true } match)
        {
            _tasks.Add(new TranscriptTask(match.Groups[1].Value, created.Subject, created.ActiveForm, TranscriptTaskStatus.Pending));
        }
    }

    /// <summary>Erreur d'authentification écrite par Claude Code ("Login expired · Please run /login"...).</summary>
    private static bool IsLoginError(JsonElement root, JsonElement message) =>
        Text(root, "error") == "authentication_failed"
        || (Bool(root, "isApiErrorMessage") && Blocks(message).Any(block =>
            Text(block, "text")?.Contains("/login", StringComparison.Ordinal) == true));

    private static bool IsLongContextModel(string? model) =>
        model?.Contains(LongContextModelSuffix, StringComparison.OrdinalIgnoreCase) == true;

    private static TranscriptTaskStatus Status(string? status) => status switch
    {
        "in_progress" => TranscriptTaskStatus.InProgress,
        "completed" => TranscriptTaskStatus.Completed,
        _ => TranscriptTaskStatus.Pending,
    };

    [GeneratedRegex("<task-id>([^<]+)</task-id>")]
    private static partial Regex NotificationTaskId();

    [GeneratedRegex("<status>([^<]+)</status>")]
    private static partial Regex NotificationStatus();

    [GeneratedRegex(@"Task #(\S+) created successfully")]
    private static partial Regex CreatedTaskId();
}
