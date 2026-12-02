using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Input;
using HAICtor.Core.Json;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>
/// Étape d'un tour de Claude dans le fil : un appel d'outil réduit à ce qu'il fait ("Lecture ChatItems.cs",
/// "Commande Lister le projet"), sans paramètres ni résultat (détail dans l'onglet Commandes). Son état (en cours,
/// fini, en échec) est celui de l'appel.
/// </summary>
/// <param name="Label">Clé anglaise de la nature de l'étape, traduite par la vue.</param>
/// <param name="Text">Objet de l'étape : nom de fichier, description de la commande, motif cherché...</param>
public sealed class ChatStepItem(ChatToolItem call, string label, string text) : ChatItem(call.Time)
{
    public ChatToolItem Call { get; } = call;

    public string Label { get; } = label;

    public string Text { get; } = text;

    /// <summary>Résumé complet de l'appel (chemin entier, commande), en bulle d'aide.</summary>
    public string Detail => Call.Summary;

    /// <summary>Outils montrés ailleurs dans le fil (questions, fichiers envoyés, liste des tâches) : pas d'étape.</summary>
    private static readonly HashSet<string> Hidden =
        ["SendUserFile", "TodoWrite", "TaskCreate", "TaskUpdate", "TaskList", "TaskGet"];

    private static readonly Dictionary<string, string> Labels = new()
    {
        ["Read"] = "Reading",
        ["Edit"] = "Editing",
        ["MultiEdit"] = "Editing",
        ["NotebookEdit"] = "Editing",
        ["Write"] = "Writing",
        ["Bash"] = "Running command",
        ["PowerShell"] = "Running command",
        ["Grep"] = "Searching",
        ["Glob"] = "Finding files",
        ["WebFetch"] = "Fetching page",
        ["WebSearch"] = "Searching the web",
        ["Agent"] = "Subagent",
        ["Task"] = "Subagent",
        ["Skill"] = "Using skill",
    };

    private static readonly HashSet<string> FileTools = ["Read", "Edit", "MultiEdit", "NotebookEdit", "Write"];

    private static readonly HashSet<string> ShellTools = ["Bash", "PowerShell"];

    /// <summary>Étape d'un appel d'outil (paramètres JSON bruts) ; null pour un outil montré ailleurs dans le fil.</summary>
    public static ChatStepItem? Of(ChatToolItem call, string? input)
    {
        if (Hidden.Contains(call.Tool) || QuestionTools.Contains(call.Tool))
            return null;
        using var document = string.IsNullOrWhiteSpace(input) ? null : JsonText.TryParse(input);
        var root = document?.RootElement ?? default;
        var label = Labels.GetValueOrDefault(call.Tool) ?? McpLabel(call.Tool) ?? call.Tool;
        return new ChatStepItem(call, label, Subject(call, root) ?? call.Summary);
    }

    /// <summary>Outil d'un serveur MCP ("mcp__serveur__outil") : "serveur - outil".</summary>
    private static string? McpLabel(string tool) =>
        ChatToolItem.IsMcp(tool) && tool[5..].Split("__", 2) is [var server, var name]
            ? $"{server} - {name}"
            : null;

    /// <summary>Nom du fichier pour un outil de fichier, description d'une commande ; null pour le résumé habituel.</summary>
    private static string? Subject(ChatToolItem call, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
            return null;
        if (FileTools.Contains(call.Tool))
            return (JsonText.Text(input, "file_path") ?? JsonText.Text(input, "notebook_path")) is { Length: > 0 } path
                ? Path.GetFileName(path.TrimEnd('/', '\\'))
                : null;
        if (ShellTools.Contains(call.Tool) || call.Tool is "Agent" or "Task")
            return JsonText.Text(input, "description") is { Length: > 0 } description ? description.Trim() : null;
        return null;
    }
}

/// <summary>
/// Étapes d'un tour de Claude entre deux de ses textes : appels d'outil et réflexion, dans l'ordre. Dépliées tant que
/// le tour est en cours et que ce sont les dernières, repliées ensuite, sauf si l'utilisateur les a dépliées
/// lui-même.
/// </summary>
public sealed class ChatStepsItem : ChatItem
{
    private bool _isExpanded;
    private bool _toggled;

    public ChatStepsItem(DateTimeOffset time, bool expanded)
        : base(time)
    {
        _isExpanded = expanded;
        ToggleCommand = new RelayCommand(() =>
        {
            _toggled = true;
            IsExpanded = !IsExpanded;
        });
        Entries.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(StepCount));
            OnPropertyChanged(nameof(Header));
        };
    }

    /// <summary>Étapes (<see cref="ChatStepItem"/>) et réflexions (<see cref="ChatThinkingItem"/>), dans l'ordre.</summary>
    public ObservableCollection<ChatItem> Entries { get; } = [];

    public int StepCount => Entries.Count(entry => entry is ChatStepItem);

    /// <summary>Titre replié : "1 étape", "3 étapes".</summary>
    public string Header => Localizer.Instance.Format(StepCount == 1 ? "{0} step" : "{0} steps", StepCount);

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    public ICommand ToggleCommand { get; }

    /// <summary>Repli automatique (suite du tour, fin du tour) : sans effet si l'utilisateur a déplié ou replié lui-même.</summary>
    public void Fold()
    {
        if (!_toggled)
            IsExpanded = false;
    }
}
