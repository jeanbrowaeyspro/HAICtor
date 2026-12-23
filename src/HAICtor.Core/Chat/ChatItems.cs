using System.Text.Json;
using System.Windows.Input;
using HAICtor.Core.Activity;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Json;
using HAICtor.Core.Relay;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>Élément du fil du chat, tiré d'une ligne du fichier .jsonl de la session.</summary>
public abstract class ChatItem(DateTimeOffset time) : ObservableObject
{
    public DateTimeOffset Time { get; } = time;

    /// <summary>Nombre d'appels d'outil lus avant l'élément : un retour en arrière retire ceux qui le suivent.</summary>
    internal int CommandsBefore { get; set; }
}

/// <summary>
/// Message de l'utilisateur (bulle) : texte et pièces jointes, tirées des mentions @"chemin" de la fin. Bulle
/// provisoire (<see cref="Status"/>) entre l'envoi et la lecture du message dans le fichier .jsonl.
/// </summary>
public sealed class ChatPromptItem : ChatItem
{
    private string? _status;
    private string? _action;
    private bool _canRemove;

    /// <param name="status">Clé anglaise de l'état d'envoi d'une bulle provisoire ; null pour un message lu dans le .jsonl.</param>
    /// <param name="act">Action du bouton de la bulle provisoire (<see cref="Action"/>).</param>
    /// <param name="remove">Retrait de la bulle provisoire (<see cref="CanRemove"/>).</param>
    public ChatPromptItem(DateTimeOffset time, string message, string? status = null, Action<ChatPromptItem>? act = null, Action<ChatPromptItem>? remove = null)
        : base(time)
    {
        Message = message;
        var (text, paths) = ChatMessage.Parse(message);
        Text = text;
        _folded = Fold(text);
        Attachments = paths.Select(path => new ChatAttachment(path)).ToList();
        _status = status;
        if (act is not null)
            ActionCommand = new RelayCommand(() => act(this));
        if (remove is not null)
            RemoveCommand = new RelayCommand(() => remove(this));
    }

    /// <summary>Libellé (clé anglaise) du bouton de la bulle provisoire ; null : pas de bouton.</summary>
    public string? Action
    {
        get => _action;
        internal set => SetField(ref _action, value);
    }

    public ICommand? ActionCommand { get; }

    /// <summary>Bulle provisoire d'un message que Claude Code n'a pas : sa croix la retire du fil.</summary>
    public bool CanRemove
    {
        get => _canRemove;
        internal set => SetField(ref _canRemove, value);
    }

    public ICommand? RemoveCommand { get; }

    /// <summary>Message tel qu'envoyé à Claude Code, mentions des pièces jointes comprises.</summary>
    public string Message { get; }

    /// <summary>Message lu dans le .jsonl de la session : on peut y revenir (/rewind) ou le modifier.</summary>
    public bool CanRewind => EditCommand is not null;

    /// <summary>Le message a des actions sous sa bulle.</summary>
    public bool HasActions => DuplicateCommand is not null;

    /// <summary>Remet le message dans la saisie et revient avant lui, pour l'envoyer modifié.</summary>
    public ICommand? EditCommand { get; private set; }

    /// <summary>Revient avant ce message : conversation, code, ou les deux.</summary>
    public ICommand? RewindConversationCommand { get; private set; }

    public ICommand? RewindCodeCommand { get; private set; }

    public ICommand? RewindBothCommand { get; private set; }

    /// <summary>Nouvelle session qui reprend la conversation jusqu'à la réponse à ce message.</summary>
    public ICommand? DuplicateCommand { get; private set; }

    /// <summary>Ligne du message dans le .jsonl (uuid), null pour une bulle provisoire ou d'une conversation d'avant.</summary>
    internal string? Uuid { get; private set; }

    /// <summary>
    /// Commandes du menu de la bulle, vers le retour en arrière du chat (<paramref name="edit"/> : le message revient à
    /// modifier) et la duplication de la session à ce message.
    /// </summary>
    internal void EnableRewind(string uuid, Action<ChatPromptItem, RewindMode, bool> rewind, Action<ChatPromptItem> duplicate)
    {
        Uuid = uuid;
        EditCommand = new RelayCommand(() => rewind(this, RewindMode.Conversation, true));
        RewindConversationCommand = new RelayCommand(() => rewind(this, RewindMode.Conversation, false));
        RewindCodeCommand = new RelayCommand(() => rewind(this, RewindMode.Code, false));
        RewindBothCommand = new RelayCommand(() => rewind(this, RewindMode.Both, false));
        DuplicateCommand = new RelayCommand(() => duplicate(this));
    }

    /// <summary>Message d'un agent qui sait dupliquer la session mais pas revenir en arrière.</summary>
    internal void EnableDuplicate(Action duplicate) => DuplicateCommand = new RelayCommand(duplicate);

    /// <summary>Message d'une conversation d'avant un compactage : on ne peut plus y revenir ni le modifier.</summary>
    internal void DisableRewind()
    {
        if (EditCommand is null)
            return;
        EditCommand = RewindConversationCommand = RewindCodeCommand = RewindBothCommand = DuplicateCommand = null;
        Uuid = null;
        OnPropertyChanged(nameof(CanRewind));
        OnPropertyChanged(nameof(HasActions));
        OnPropertyChanged(nameof(DuplicateCommand));
        OnPropertyChanged(nameof(EditCommand));
        OnPropertyChanged(nameof(RewindConversationCommand));
        OnPropertyChanged(nameof(RewindCodeCommand));
        OnPropertyChanged(nameof(RewindBothCommand));
    }

    public string Text { get; }

    public bool HasText => Text.Length > 0;

    /// <summary>Nombre de lignes au-delà duquel la bulle n'affiche que le début du message.</summary>
    public const int FoldedLines = 20;

    /// <summary>Message de plus de <see cref="FoldedLines"/> lignes : la bulle le coupe, "Afficher plus" le déplie.</summary>
    public bool IsLong => _folded is not null;

    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (SetField(ref _expanded, value))
                OnPropertyChanged(nameof(DisplayText));
        }
    }

    /// <summary>Texte de la bulle : le message entier, ou ses premières lignes suivies de [...] tant qu'il est replié.</summary>
    public string DisplayText => _expanded || _folded is null ? Text : _folded;

    /// <summary>Déplie ou replie un message long.</summary>
    public ICommand ToggleExpandCommand => _toggleExpand ??= new RelayCommand(() => IsExpanded = !IsExpanded);

    private readonly string? _folded;
    private bool _expanded;
    private ICommand? _toggleExpand;

    /// <summary>Premières lignes du texte suivies de [...], null s'il n'a pas plus de <see cref="FoldedLines"/> lignes.</summary>
    private static string? Fold(string text)
    {
        var end = -1;
        for (var line = 0; line < FoldedLines; line++)
        {
            end = text.IndexOf('\n', end + 1);
            if (end < 0)
                return null;
        }
        return end == text.Length - 1 ? null : text[..end].TrimEnd('\r') + "\n[...]";
    }

    public IReadOnlyList<ChatAttachment> Attachments { get; }

    /// <summary>État d'envoi (clé anglaise traduite par la vue), null pour un message déjà pris en compte par Claude Code.</summary>
    public string? Status
    {
        get => _status;
        internal set => SetField(ref _status, value);
    }

    public bool IsPending => _status is not null;
}

/// <summary>Texte de l'agent, en Markdown ; complété sur place tant que l'agent l'écrit (<see cref="ChatViewModel.ShowLiveReply"/>).</summary>
public sealed class ChatReplyItem(DateTimeOffset time, string markdown) : ChatItem(time)
{
    private string _markdown = markdown;

    public string Markdown
    {
        get => _markdown;
        internal set => SetField(ref _markdown, value);
    }
}

/// <summary>
/// Fichiers envoyés par Claude (outil SendUserFile) : légende, puis une vignette par image et le nom des autres
/// fichiers, qui s'ouvrent au clic.
/// </summary>
public sealed class ChatFilesItem : ChatItem
{
    public ChatFilesItem(DateTimeOffset time, string? caption, IEnumerable<string> paths)
        : base(time)
    {
        Caption = caption ?? "";
        Files = paths.Select(path => new ChatAttachment(path)).ToList();
    }

    public string Caption { get; }

    public bool HasCaption => Caption.Length > 0;

    public IReadOnlyList<ChatAttachment> Files { get; }

    /// <summary>Élément du fil pour un appel de SendUserFile (paramètres JSON bruts) ; null pour un autre outil ou sans fichier.</summary>
    public static ChatFilesItem? Of(DateTimeOffset time, string tool, string? input)
    {
        if (tool != "SendUserFile" || input is null)
            return null;
        try
        {
            using var document = JsonDocument.Parse(input);
            var root = document.RootElement;
            if (!root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
                return null;
            var paths = files.EnumerateArray()
                .Where(file => file.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(file.GetString()))
                .Select(file => file.GetString()!)
                .ToList();
            var caption = root.TryGetProperty("caption", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
            return paths.Count == 0 ? null : new ChatFilesItem(time, caption, paths);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Appel d'outil replié sur son nom et son résumé ; le détail (paramètres, résultat) se déplie au clic.</summary>
public sealed class ChatToolItem : ChatItem
{
    private string? _result;
    private bool _isError;
    private bool _isExpanded;
    private bool _isRawShown;
    private string? _json;
    private JsonResultView? _resultView;
    private IReadOnlyList<ToolImage> _images = [];

    public ChatToolItem(DateTimeOffset time, string tool, string summary, string parameters, string? toolUseId)
        : base(time)
    {
        Tool = tool;
        Summary = summary;
        Parameters = parameters;
        ToolUseId = toolUseId;
        ToggleCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
        ToggleRawCommand = new RelayCommand(() => IsRawShown = !IsRawShown);
    }

    public string Tool { get; }

    public string Summary { get; }

    public string Parameters { get; }

    public string? ToolUseId { get; }

    /// <summary>Résultat de l'outil, null tant qu'il n'est pas arrivé.</summary>
    public string? Result
    {
        get => _result;
        private set
        {
            if (SetField(ref _result, value))
                OnPropertyChanged(nameof(HasResult));
        }
    }

    public bool HasResult => _result is not null;

    public bool IsError
    {
        get => _isError;
        private set => SetField(ref _isError, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    public ICommand ToggleCommand { get; }

    /// <summary>Outil d'un serveur MCP ("mcp__serveur__outil").</summary>
    public static bool IsMcp(string tool) => tool.StartsWith("mcp__", StringComparison.Ordinal);

    /// <summary>Résultat JSON d'un outil MCP en tableau ou en arbre, lu au premier affichage ; null pour du texte.</summary>
    public JsonResultView? ResultView => _resultView ??= _json is null ? null : JsonResultView.TryCreate(_json);

    public bool HasResultView => ResultView is not null;

    /// <summary>Texte brut affiché à la place du tableau ou de l'arbre.</summary>
    public bool IsRawShown
    {
        get => _isRawShown;
        private set => SetField(ref _isRawShown, value);
    }

    public ICommand ToggleRawCommand { get; }

    /// <summary>Images du résultat (captures d'un outil MCP, image lue).</summary>
    public IReadOnlyList<ToolImage> Images
    {
        get => _images;
        private set => SetField(ref _images, value);
    }

    /// <param name="json">Résultat complet s'il se lit comme du JSON, gardé pour les seuls outils MCP.</param>
    public void SetResult(string text, bool isError, string? json = null, IReadOnlyList<ToolImage>? images = null)
    {
        IsError = isError;
        _json = IsMcp(Tool) ? json : null;
        _resultView = null;
        Images = images ?? [];
        Result = text;
        OnPropertyChanged(nameof(ResultView));
        OnPropertyChanged(nameof(HasResultView));
    }
}

/// <summary>
/// Ligne de Claude Code (commande locale, sa sortie, interruption, compactage) : <see cref="Label"/> est la clé
/// anglaise du libellé, traduite par la vue.
/// </summary>
public sealed class ChatNoticeItem(DateTimeOffset time, string label, string detail) : ChatItem(time)
{
    public string Label { get; } = label;

    public string Detail { get; } = detail;

    public bool HasDetail => Detail.Length > 0;

    /// <summary>Libellé de la ligne qui remplace les commandes de rechargement et leurs sorties.</summary>
    public const string ReloadedLabel = "Plugins and skills reloaded";

    /// <summary>Libellé de chaque nature de ligne (<see cref="TranscriptEntries"/>).</summary>
    public static string LabelOf(string? notice) => notice switch
    {
        TranscriptEntries.CommandNotice => "Command",
        TranscriptEntries.OutputNotice => "Command output",
        TranscriptEntries.InterruptedNotice => "Interrupted by the user",
        TranscriptEntries.CompactedNotice or TranscriptEntries.ResumedNotice => "Conversation compacted",
        TranscriptEntries.ReloadedNotice => ReloadedLabel,
        null or "" => "Claude Code",
        _ => notice,
    };
}

/// <summary>
/// Résumé d'une session (compactage, reprise après compactage) : replié par défaut sur le début du texte, sur deux
/// lignes au plus terminées par "...", déplié ou replié d'un clic.
/// </summary>
public sealed class ChatSummaryItem(DateTimeOffset time, string label, string text) : ChatFoldItem(time, text)
{
    /// <summary>Clé anglaise du libellé, traduite par la vue.</summary>
    public string Label { get; } = label;

    /// <summary>Début du texte sur une seule ligne logique (sauts de ligne et espaces répétés réduits), coupé par la vue.</summary>
    public string Preview => ChatMessage.SingleLine(Text[..Math.Min(Text.Length, PreviewLength)]);

    /// <summary>Caractères pris pour l'aperçu, largement plus que deux lignes.</summary>
    private const int PreviewLength = 600;
}

/// <summary>
/// Ligne en tête du fil quand une conversation d'avant un compactage n'est pas encore affichée : son clic l'ajoute
/// au-dessus (<see cref="ChatViewModel.ShowEarlierAsync"/>).
/// </summary>
public sealed class ChatEarlierItem(ICommand showCommand) : ChatItem(default)
{
    private bool _isLoading;

    public ICommand ShowCommand { get; } = showCommand;

    /// <summary>Conversation en cours de lecture : le clic est sans effet.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        internal set => SetField(ref _isLoading, value);
    }
}

/// <summary>
/// Carte d'une demande d'autorisation qui attend la réponse d'HAICtor : autoriser, autoriser toujours (si Claude Code
/// propose des règles), refuser, ou répondre dans le terminal.
/// </summary>
public sealed class ChatPermissionItem : ObservableObject
{
    private readonly IPermissionResponder _responder;
    private readonly Action<ChatPermissionItem> _answered;
    private bool _closed;

    /// <param name="answered">Appelé après la réponse : la carte quitte le chat.</param>
    /// <param name="answerInTerminal">Appelé après le renvoi vers le terminal, pour l'afficher.</param>
    /// <param name="editRules">Éditeur des permissions (règle proposée, réponse qui en découle), null sans éditeur.</param>
    public ChatPermissionItem(RelayPermission request, IPermissionResponder responder, Action<ChatPermissionItem> answered, Action answerInTerminal,
        Func<string?, PermissionChoice?>? editRules = null)
    {
        Request = request;
        _responder = responder;
        _answered = answered;
        Summary = ToolSummary.Of(request.InputJson);
        Parameters = ParametersOf(request.InputJson);
        AllowCommand = new RelayCommand(() => Answer(PermissionChoice.Allow));
        AllowAlwaysCommand = new RelayCommand(() => Answer(PermissionChoice.AllowAlways));
        AllowSessionCommand = new RelayCommand(() => Answer(PermissionChoice.AllowSession));
        DenyCommand = new RelayCommand(() => Answer(PermissionChoice.Deny));
        TerminalCommand = new RelayCommand(() =>
        {
            Release();
            answerInTerminal();
        });
        CanEditRules = editRules is not null;
        EditRulesCommand = new RelayCommand(() =>
        {
            if (editRules?.Invoke(SuggestedRule) is { } choice && !_closed)
                Answer(choice);
        });
    }

    public RelayPermission Request { get; }

    public string Tool => Request.Tool;

    /// <summary>Commande, fichier ou adresse concernés.</summary>
    public string Summary { get; }

    /// <summary>Tous les paramètres, un par ligne.</summary>
    public string Parameters { get; }

    public bool CanAllowAlways => Request.CanAllowAlways;

    public ICommand AllowCommand { get; }

    public ICommand AllowAlwaysCommand { get; }

    /// <summary>Mêmes règles que "Toujours autoriser", oubliées à la fin de la session.</summary>
    public ICommand AllowSessionCommand { get; }

    public ICommand DenyCommand { get; }

    public ICommand TerminalCommand { get; }

    /// <summary>La session a un terminal où poser la question (faux pour un agent piloté sans terminal).</summary>
    public bool CanAnswerInTerminal { get; init; } = true;

    /// <summary>Règle proposée par Claude Code pour ne plus demander, null s'il n'en propose pas.</summary>
    public string? SuggestedRule => PermissionsEditor.SuggestedRule(Request.SuggestionsJson);

    public bool CanEditRules { get; }

    /// <summary>
    /// Ouvre l'éditeur des permissions avec la règle proposée. Règle enregistrée en autorisée ou refusée : la demande
    /// reçoit la réponse correspondante.
    /// </summary>
    public ICommand EditRulesCommand { get; }

    /// <summary>Réponse donnée dans HAICtor ; null tant qu'il n'y en a pas, ou demande rendue au terminal.</summary>
    public PermissionChoice? Choice { get; private set; }

    public void Answer(PermissionChoice choice)
    {
        _closed = true;
        Choice = choice;
        _responder.Answer(Request, choice);
        _answered(this);
    }

    /// <summary>Pas de réponse dans HAICtor : Claude Code pose sa question dans le terminal.</summary>
    public void Release()
    {
        _closed = true;
        _responder.Release(Request);
        _answered(this);
    }

    private static string ParametersOf(string? inputJson)
    {
        if (string.IsNullOrWhiteSpace(inputJson))
            return "";
        using var document = JsonText.TryParse(inputJson);
        return document is null ? "" : TranscriptEntries.Shorten(TranscriptEntries.Parameters(document.RootElement));
    }
}
