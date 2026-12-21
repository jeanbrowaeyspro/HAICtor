using HAICtor.Core.Diagnostics;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Chat.Input;

/// <summary>Touche de la saisie du chat traitée par <see cref="ChatInput.HandleKey"/>.</summary>
public enum InputKey
{
    Up,
    Down,
    Enter,
    Tab,

    /// <summary>Maj+Tab : mode de permission suivant.</summary>
    ShiftTab,
    Escape,

    /// <summary>Maj+Échap : pause (Claude s'arrête dès qu'il peut), ou son annulation.</summary>
    ShiftEscape,

    /// <summary>Ctrl+R : recherche dans les messages déjà envoyés.</summary>
    Search,
}

/// <summary>Touche prise par la saisie, et position du curseur à donner à la zone de texte.</summary>
public readonly record struct InputKeyResult(bool Handled, int? Caret = null)
{
    public static InputKeyResult Ignored => default;

    public static InputKeyResult Done(int? caret = null) => new(true, caret);
}

/// <summary>
/// Aides de la saisie du chat, comme dans Claude Code : liste des commandes et skills après "/" en début de saisie,
/// des fichiers du projet après "@", messages précédents repris par les flèches ou cherchés par Ctrl+R, Maj+Tab pour
/// le mode de permission suivant et Échap pour interrompre un tour.
/// </summary>
public sealed class ChatInput
{
    private readonly ChatViewModel _chat;
    private readonly SlashCommandCatalog _commands;
    private readonly ProjectFileIndex _files;
    private string? _project;
    private string _configDirectory = TranscriptLocator.ConfigDirectory();
    private CompletionTrigger? _trigger;

    /// <summary>Liste fermée par Échap : elle ne revient pas tant que la saisie reste dans le même mot.</summary>
    private (TriggerKind Kind, int Start)? _dismissed;

    private bool _searching;
    private int _version;

    /// <summary>Texte mis dans la saisie par l'historique : tant qu'il n'est pas modifié, les flèches parcourent l'historique.</summary>
    private string? _recalled;

    public ChatInput(ChatViewModel chat, SlashCommandCatalog? commands = null, ProjectFileIndex? files = null)
    {
        _chat = chat;
        _commands = commands ?? SlashCommandCatalog.Shared;
        _files = files ?? ProjectFileIndex.Shared;
        History = new PromptHistory(() => chat.Items.OfType<ChatPromptItem>()
            .Select(prompt => ChatMessage.Compose(prompt.Text, prompt.Attachments.Select(attachment => attachment.Path))));
    }

    public CompletionList Completion { get; } = new();

    public PromptHistory History { get; }

    /// <summary>Choix de la session qui tourne (mode de permission) ; null pour une session arrêtée.</summary>
    public SessionControls? Controls { get; set; }

    /// <summary>Dossier de travail de la session, null tant qu'il n'est pas connu.</summary>
    public string? ProjectDirectory => _project;

    /// <summary>Dossier de config de Claude Code de la session.</summary>
    public string ConfigDirectory => _configDirectory;

    /// <summary>
    /// Commandes et skills annoncés par l'agent de la session (Mistral Vibe), proposés à la place de ceux de Claude Code ;
    /// null pour une session Claude.
    /// </summary>
    public IReadOnlyList<CompletionItem>? AgentCommands { get; set; }

    /// <summary>Dossier de travail de la session et dossier de config de Claude Code, d'où viennent les listes.</summary>
    public void SetProject(string workingDirectory, string configDirectory)
    {
        _project = workingDirectory;
        _configDirectory = configDirectory;
    }

    /// <summary>La saisie ou le curseur a changé : la liste suit le mot sous le curseur.</summary>
    public async Task UpdateAsync(string text, int caret)
    {
        if (text != _recalled)
        {
            _recalled = null;
            History.Reset();
        }
        var trigger = _searching ? new CompletionTrigger(TriggerKind.History, 0, text.Length, text)
            : _recalled is null ? CompletionTrigger.Find(text, caret)
            : null;
        var version = ++_version;
        if (trigger is not { } found)
        {
            _dismissed = null;
            Close();
            return;
        }
        if (_dismissed == (found.Kind, found.Start))
            return;
        var items = await ItemsAsync(found.Kind);
        if (version != _version)
            return;
        _trigger = found;
        Completion.Show(CompletionFilter.Filter(items, found.Query));
    }

    /// <summary>Touche de la saisie : traitée ici, ou laissée à la zone de texte (Entrée envoie alors le message).</summary>
    public InputKeyResult HandleKey(InputKey key, string text, int caret)
    {
        var open = Completion.IsOpen;
        switch (key)
        {
            case InputKey.Up when open:
                Completion.Move(-1);
                return InputKeyResult.Done();
            case InputKey.Down when open:
                Completion.Move(1);
                return InputKeyResult.Done();
            case InputKey.Enter or InputKey.Tab when open && Completion.Selected is { } item:
                return InputKeyResult.Done(Accept(item, text));
            case InputKey.Escape when open || _searching:
                _dismissed = _trigger is { } trigger ? (trigger.Kind, trigger.Start) : null;
                _searching = false;
                Close();
                return InputKeyResult.Done();
            case InputKey.Escape when _chat.IsRunning:
                _chat.InterruptCommand.Execute(null);
                return InputKeyResult.Done();
            case InputKey.ShiftEscape when _chat.IsRunning:
                _chat.PauseCommand.Execute(null);
                return InputKeyResult.Done();
            case InputKey.Up when !text[..Math.Min(caret, text.Length)].Contains('\n'):
                return History.Previous(ChatMessage.Compose(_chat.Draft, _chat.Attachments.Select(a => a.Path))) is { } previous
                    ? InputKeyResult.Done(Recall(previous, atEnd: false))
                    : InputKeyResult.Ignored;
            case InputKey.Down when History.IsBrowsing && !text[Math.Min(caret, text.Length)..].Contains('\n'):
                return History.Next() is { } next ? InputKeyResult.Done(Recall(next, atEnd: true)) : InputKeyResult.Ignored;
            case InputKey.ShiftTab when Controls is { IsStopped: false } controls:
                controls.CyclePermissionMode();
                return InputKeyResult.Done();
            case InputKey.Search when _searching && open:
                Completion.Move(1);
                return InputKeyResult.Done();
            case InputKey.Search:
                _searching = true;
                _dismissed = null;
                UpdateAsync(text, caret).Forget();
                return InputKeyResult.Done();
            default:
                return InputKeyResult.Ignored;
        }
    }

    /// <summary>Proposition choisie (Entrée, Tab ou clic) : position du curseur dans la saisie modifiée.</summary>
    public int Accept(CompletionItem item, string text)
    {
        var trigger = _trigger ?? new CompletionTrigger(TriggerKind.History, 0, text.Length, text);
        Close();
        if (trigger.Kind == TriggerKind.History)
        {
            _searching = false;
            return Recall(item.Value, atEnd: true);
        }
        var replacement = trigger.Kind == TriggerKind.Command ? item.Name + " " : $"@\"{item.Value}\" ";
        var (draft, caret) = trigger.Replace(text, replacement);
        _chat.Draft = draft;
        return caret;
    }

    private Task<IReadOnlyList<CompletionItem>> ItemsAsync(TriggerKind kind) => kind switch
    {
        TriggerKind.Command when AgentCommands is { } agent => Task.FromResult(agent),
        TriggerKind.Command => _commands.GetAsync(_configDirectory, _project),
        TriggerKind.Mention when _project is not null => _files.GetAsync(_project),
        TriggerKind.History => Task.FromResult<IReadOnlyList<CompletionItem>>(History.Distinct()
            .Select(message => new CompletionItem(ChatMessage.SingleLine(message), "", CompletionKind.History, message))
            .ToList()),
        _ => Task.FromResult<IReadOnlyList<CompletionItem>>([]),
    };

    /// <summary>Message de l'historique mis dans la saisie, curseur au début ou à la fin.</summary>
    private int Recall(string message, bool atEnd)
    {
        // Gardé avant SetDraft : la zone de texte rappelle UpdateAsync dès que le brouillon change.
        _recalled = ChatMessage.Parse(message).Text;
        _chat.SetDraft(message);
        return atEnd ? _chat.Draft.Length : 0;
    }

    private void Close()
    {
        _trigger = null;
        Completion.Close();
    }
}
