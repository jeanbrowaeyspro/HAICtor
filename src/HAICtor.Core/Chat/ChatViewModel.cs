using System.Collections.ObjectModel;
using System.Windows.Input;
using HAICtor.Core.Activity;
using HAICtor.Core.Chat.Input;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Model;
using HAICtor.Core.Providers;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>
/// Chat d'une session : fil tiré du fichier .jsonl (<see cref="Apply(IReadOnlyList{TranscriptEntry}, bool)"/>), cartes des demandes d'autorisation tirées
/// du relais (<see cref="ApplyRelay"/>), saisie envoyée au Claude Code du terminal caché. Le terminal reste
/// affichable à tout moment (<see cref="IsTerminalShown"/>) ; tant qu'il l'est, les demandes y sont posées.
/// </summary>
public sealed partial class ChatViewModel : ObservableObject, IDisposable
{
    /// <summary>Touche Échap : interrompt Claude Code.</summary>
    public const string Escape = "\u001b";

    /// <summary>Commandes qui, sans argument, ouvrent un choix ou un écran interactif de Claude Code, à lire en carte ou dans le terminal.</summary>
    private static readonly HashSet<string> InteractiveCommands = new(BuiltInCommands.InteractiveNames, StringComparer.OrdinalIgnoreCase);

    /// <summary>États d'une bulle provisoire (<see cref="ChatPromptItem.Status"/>).</summary>
    public const string SendingStatus = "Sending...";
    public const string QueuedStatus = "Queued";
    public const string WaitingStatus = "Waiting for the agent to start";
    public const string NotSentStatus = "Not sent";
    public const string ReturnedStatus = "Back in the agent's input";

    /// <summary>Boutons d'une bulle provisoire (<see cref="ChatPromptItem.Action"/>).</summary>
    public const string SendNowAction = "Send now";
    public const string SendAgainAction = "Send again";

    /// <summary>
    /// Délai dans lequel Claude Code écrit un message envoyé dans le .jsonl, en message ou en file d'attente ; passé ce
    /// délai, la bulle provisoire propose de le renvoyer, ou de l'envoyer tout de suite s'il est en file.
    /// </summary>
    public static readonly TimeSpan ReceiptDelay = TimeSpan.FromSeconds(15);

    private readonly ISessionConsole _console;
    private readonly IPermissionResponder _responder;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, ChatToolItem> _tools = [];

    /// <summary>Bulles provisoires, toujours en fin de fil, dans l'ordre d'envoi.</summary>
    private readonly ChatSendQueue _queue;
    private string _draft = "";
    private string? _suggestion;
    private bool _isTerminalShown;
    private bool _isRunning;
    private bool _terminalQuestion;
    private bool _isEnded;
    private bool _acceptsInput = true;
    private string? _pendingPrompt;
    private Func<string, bool>? _relaunch;

    /// <summary>Commande "/" de la saisie en cours de développement (<see cref="ExpandCommandAsync"/>).</summary>
    private bool _expanding;
    private SessionActivity? _activity;
    /// <summary>Dernière étape ajoutée au fil : celle de la ligne d'activité tant que son appel n'a pas de résultat.</summary>
    private ChatStepItem? _lastStep;
    /// <summary>Demande en cours déjà répondue dans HAICtor : les hooks la donnent en attente jusqu'à la fin de l'outil.</summary>
    private bool _pendingAnswered;

    /// <summary>
    /// Demandes du relais déjà répondues ou rendues au terminal : leur fichier peut encore être lu un instant, le
    /// temps que le relais reparte, sans qu'elles reviennent en carte.
    /// </summary>
    private readonly HashSet<string> _handledRequests = [];

    /// <summary>
    /// Réponses données dans HAICtor aux demandes d'autorisation (<see cref="PermissionDecisionLog"/>), montrées en bulle
    /// après leur appel d'outil ; <see cref="_shownDecisions"/> : celles déjà dans le fil.
    /// </summary>
    private readonly PermissionDecisionLog? _decisionLog;
    private readonly List<PermissionDecision> _decisions;
    private readonly HashSet<string> _shownDecisions = [];
    private readonly HashSet<ChatToolItem> _decidedTools = [];

    /// <summary>Écart admis entre l'appel d'outil écrit dans le .jsonl et la demande d'autorisation qui le suit.</summary>
    private static readonly TimeSpan DecisionBefore = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DecisionAfter = TimeSpan.FromMinutes(2);

    /// <param name="pastedImages">Dossier des images collées dans la saisie ; null : une image collée n'est pas jointe.</param>
    /// <param name="clock">Horloge de l'heure d'envoi des bulles provisoires ; null : horloge du système.</param>
    /// <param name="decisions">Journal des réponses aux demandes d'autorisation ; null : elles ne sont pas montrées.</param>
    /// <param name="transcriber">Agent sans terminal, qui écoute et transcrit lui-même la dictée ; null pour Claude Code.</param>
    /// <param name="agentName">Nom de cet agent.</param>
    /// <param name="conversation">Conversation vocale avec cet agent, null s'il n'en a pas.</param>
    public ChatViewModel(ISessionConsole console, IPermissionResponder responder, PastedImageFolder? pastedImages = null, TimeProvider? clock = null,
        PermissionDecisionLog? decisions = null, IVoiceTranscriber? transcriber = null, string agentName = "",
        IVoiceConversation? conversation = null)
    {
        HasTerminal = transcriber is null;
        _console = console;
        _responder = responder;
        _decisionLog = decisions;
        _decisions = decisions?.Read().ToList() ?? [];
        _clock = clock ?? TimeProvider.System;
        _queue = new ChatSendQueue(Items, console, _clock, () => IsRunning);
        Work = new ChatWorkLine(() => _activity, () => _lastStep is { Call.HasResult: false } step ? step : null, _clock,
            HasTerminal ? null : () => IsRunning && Permissions.Count == 0 && _question is null, () => AgentThread);
        PastedImages = pastedImages;
        SendCommand = new RelayCommand(() => SendAsync().Forget());
        InterruptCommand = new RelayCommand(() => _console.SendTextAsync(Escape, submit: false).Forget());
        StopCommand = new RelayCommand(() => StopRequested?.Invoke(this, EventArgs.Empty));
        ShowTerminalCommand = new RelayCommand(() => IsTerminalShown = true);
        ToggleViewCommand = new RelayCommand(() => IsTerminalShown = !IsTerminalShown);
        Input = new ChatInput(this);
        Dictation = transcriber is null
            ? new ClaudeDictation(console, _clock, () => Draft, text => Draft = text)
            : new AgentDictation(agentName, transcriber, _clock, () => Draft, text => Draft = text);
        if (conversation is null)
            return;
        Conversation = new ChatConversation(conversation, agentName);
        // Un seul usage du micro à la fois : la dictée et la conversation s'excluent.
        Conversation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChatConversation.IsActive))
                RefreshDictation();
        };
        Dictation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChatDictation.IsActive))
                RefreshDictation();
        };
    }

    /// <summary>Dictée de l'agent reprise dans la saisie.</summary>
    public ChatDictation Dictation { get; }

    /// <summary>Conversation vocale avec l'agent, null s'il n'en a pas.</summary>
    public ChatConversation? Conversation { get; }

    /// <summary>
    /// Dictée possible : agent lancé et prêt (pour Claude Code, sa saisie à l'écran), ni retour en arrière ni question. Possible
    /// aussi pendant un tour de Claude.
    /// </summary>
    private void RefreshDictation()
    {
        Dictation.Refresh(CanSend && Conversation is not { IsActive: true } && (!HasTerminal || _activity?.Screen is { InputBox: true }));
        Conversation?.Refresh(CanSend && !Dictation.IsActive);
    }

    /// <summary>Aides de la saisie : menu "/", mention "@", historique des messages, raccourcis.</summary>
    public ChatInput Input { get; }

    /// <summary>Fil de la conversation, sans les appels d'outil (onglet Commandes).</summary>
    public ObservableCollection<ChatItem> Items { get; } = [];

    /// <summary>Appels d'outil de la session, dans l'ordre, pour l'onglet Commandes.</summary>
    public ObservableCollection<ChatToolItem> Commands { get; } = [];

    /// <summary>Liste des tâches de Claude, sous le fil.</summary>
    public ChatTaskList TaskList { get; } = new();

    /// <summary>Demandes d'autorisation en attente, au-dessus de la saisie.</summary>
    public ObservableCollection<ChatPermissionItem> Permissions { get; } = [];

    /// <summary>Texte en cours de saisie ; une modification (frappe, collage, dictée) date la saisie (<see cref="IsTyping"/>).</summary>
    public string Draft
    {
        get => _draft;
        set
        {
            if (SetField(ref _draft, value ?? ""))
                OnTyped(ref _draftTypedAt);
        }
    }

    /// <summary>
    /// Suggestion de réponse de l'agent, lue dans son activité ou calculée par HAICtor, écrite en atténué dans la
    /// saisie tant qu'elle est vide ; Tab ou la flèche droite la prend (<see cref="AcceptSuggestion"/>).
    /// </summary>
    public string? Suggestion
    {
        get => _suggestion;
        private set
        {
            if (SetField(ref _suggestion, value))
                OnPropertyChanged(nameof(HasSuggestion));
        }
    }

    public bool HasSuggestion => Suggestion is not null;

    /// <summary>Suggestion calculée pour une session qui ne passe pas par <see cref="ApplyActivity"/>.</summary>
    public void SetSuggestion(string? suggestion) => Suggestion = suggestion;

    /// <summary>Saisie vide : la suggestion devient le texte saisi, à compléter ou à envoyer. Faux s'il n'y a rien à prendre.</summary>
    public bool AcceptSuggestion()
    {
        if (Draft.Length > 0 || Suggestion is not { } suggestion)
            return false;
        Draft = suggestion;
        return true;
    }

    /// <summary>Activité de la session relue : suggestion de réponse, question à donner dans le terminal.</summary>
    public void ApplyActivity(SessionActivity activity)
    {
        _activity = activity;
        Suggestion = activity.Suggestion;
        if (activity.Transcript is { } transcript)
            TaskList.Update(transcript.Tasks);
        if (activity.Screen is { } screen)
        {
            _rewind?.OnScreen(screen);
            _menuChoice?.OnScreen(screen);
            OnInteractiveScreen(screen);
            Dictation.OnScreen(screen);
        }
        UpdateTerminalQuestion();
        Work.Update();
        RefreshDictation();
        RestoreAnswerAfterTurn(activity);
    }

    /// <summary>L'agent de la session tourne dans un terminal (Claude Code) ; faux pour un agent piloté sans terminal.</summary>
    public bool HasTerminal { get; }

    /// <summary>Ligne d'activité sous le fil, avec le bouton d'interruption.</summary>
    public ChatWorkLine Work { get; }

    /// <summary>Fichiers joints au message en cours de saisie, au-dessus de la saisie.</summary>
    public ObservableCollection<ChatAttachment> Attachments { get; } = [];

    public PastedImageFolder? PastedImages { get; }

    /// <summary>
    /// Éditeur des permissions de Claude Code ouvert depuis une demande d'autorisation, avec la règle proposée : rend
    /// la réponse à donner d'après les règles enregistrées, null sinon. Null tant que la session ne le fournit pas.
    /// </summary>
    public Func<string?, PermissionChoice?>? EditRules { get; set; }

    /// <summary>Joint des fichiers au message en cours ; un fichier déjà joint ne l'est pas deux fois.</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths.Where(path => Attachments.All(attachment => !string.Equals(attachment.Path, path, StringComparison.OrdinalIgnoreCase))))
            Attachments.Add(new ChatAttachment(path, attachment => Attachments.Remove(attachment)));
    }

    /// <summary>
    /// Message non envoyé remis dans la saisie : son texte, et ses mentions @"chemin" en pièces jointes ; sa bulle
    /// provisoire quitte le fil. <paramref name="typed"/> : texte tapé, remis à la place du message quand celui-ci est
    /// le prompt développé d'une commande "/".
    /// </summary>
    public void RestoreDraft(string message, string? typed = null)
    {
        _queue.Remove(message);
        SetDraft(typed ?? message);
    }

    /// <summary>Saisie en cours, pièces jointes comprises, telle que <see cref="SetDraft"/> la remet ; null si elle est vide.</summary>
    public string? DraftMessage =>
        Draft.Length == 0 && Attachments.Count == 0 ? null : ChatMessage.Compose(Draft, Attachments.Select(attachment => attachment.Path));

    /// <summary>Saisie remplacée par un message : son texte, et ses mentions @"chemin" de fin en pièces jointes.</summary>
    public void SetDraft(string message)
    {
        var (text, paths) = ChatMessage.Parse(message);
        ReplaceDraftText(text);
        Attachments.Clear();
        AddFiles(paths);
    }

    /// <summary>Saisie partie : la suggestion répondait au tour fini, elle ne revient pas dans la saisie vidée.</summary>
    private void ClearDraft()
    {
        Draft = "";
        Suggestion = null;
        Attachments.Clear();
    }

    /// <summary>Le terminal brut remplace le chat ; les demandes d'autorisation et la question en attente y sont renvoyées.</summary>
    public bool IsTerminalShown
    {
        get => _isTerminalShown;
        set
        {
            if (!SetField(ref _isTerminalShown, value))
                return;
            if (value)
            {
                StopInteractiveWatch();
                foreach (var card in Permissions.ToList())
                    card.Release();
                ReleaseQuestion();
            }
            UpdateTerminalQuestion();
        }
    }

    /// <summary>Claude Code travaille (hooks) : le bouton d'interruption sert.</summary>
    public bool IsRunning
    {
        get => _isRunning;
        private set => SetField(ref _isRunning, value);
    }

    /// <summary>Claude Code pose une question qui ne se répond que dans le terminal (choix, plan, autorisation non relayée).</summary>
    public bool TerminalQuestion
    {
        get => _terminalQuestion;
        private set => SetField(ref _terminalQuestion, value);
    }

    /// <summary>Claude Code ne tourne pas : le fil reste lisible, la saisie relance la session (<see cref="End"/>).</summary>
    public bool IsEnded
    {
        get => _isEnded;
        private set => SetField(ref _isEnded, value);
    }

    /// <summary>Claude Code démarre avec un message en attente : il lui sera envoyé dès qu'il acceptera la saisie.</summary>
    public bool IsStarting => _pendingPrompt is not null;

    /// <summary>Un message peut partir tout de suite : ni retour en arrière ni question, Claude Code lancé et prêt à lire la saisie.</summary>
    private bool CanSend => _rewind is null && _question is null && !IsEnded && _acceptsInput;

    /// <summary>
    /// Claude Code démarre : la saisie attend <see cref="Ready"/>, comme <paramref name="prompt"/> (message de
    /// relance, résumé d'un compactage). Un texte tapé dans son terminal avant qu'il ne lise le clavier serait perdu.
    /// </summary>
    public void Starting(string? prompt)
    {
        _acceptsInput = false;
        RefreshDictation();
        if (prompt is not null)
            SetPendingPrompt(prompt);
    }

    /// <summary>Claude Code accepte la saisie : le message en attente lui est envoyé.</summary>
    public void Ready()
    {
        _acceptsInput = true;
        RefreshDictation();
        if (_pendingPrompt is not { } prompt)
            return;
        ClearPendingPrompt();
        // Bascule prête (changement d'agent) : le message en attente part au nouvel agent.
        if (Switch?.Invoke(prompt) == true)
            return;
        SubmitAsync(prompt, _queue.Find(prompt)).Forget();
    }

    /// <summary>
    /// Messages envoyés que Claude Code n'a pas encore écrits (en file, ou en attente du démarrage) : à renvoyer après
    /// un arrêt voulu par HAICtor, comme le déplacement de la session.
    /// </summary>
    public string? UnsentMessages
    {
        get
        {
            var messages = _queue.Messages.ToList();
            if (_pendingPrompt is { } prompt && !messages.Contains(prompt))
                messages.Add(prompt);
            return messages.Count == 0 ? null : string.Join("\n\n", messages);
        }
    }

    /// <summary>Message qui attend <see cref="Ready"/>, avec sa bulle provisoire.</summary>
    private void SetPendingPrompt(string prompt)
    {
        _pendingPrompt = prompt;
        _queue.Add(prompt, WaitingStatus);
        OnPropertyChanged(nameof(IsStarting));
    }

    private void ClearPendingPrompt()
    {
        _pendingPrompt = null;
        OnPropertyChanged(nameof(IsStarting));
    }

    /// <summary>
    /// Claude Code ne tourne pas (ou plus) : demandes en attente retirées, et la saisie envoyée passe par
    /// <paramref name="relaunch"/>, qui lance la session et rend vrai si le message est pris en charge.
    /// </summary>
    public void End(Func<string, bool> relaunch)
    {
        _relaunch = relaunch;
        _activity = null;
        Dictation.Cancel();
        StopInteractiveWatch();
        _pendingAnswered = false;
        CancelRewind();
        EndQuestion();
        RestoreAnswerInDraft();
        Suggestion = null;
        // Arrêt avant que le message en attente ne parte : il revient dans la saisie.
        if (_pendingPrompt is { } unsent)
        {
            RestoreDraft(unsent);
            ClearPendingPrompt();
        }
        // Messages envoyés que Claude Code n'a pas écrits : ils ne le seront plus.
        _queue.Clear();
        Permissions.Clear();
        IsRunning = false;
        FoldLastSteps();
        CancelPause();
        IsEnded = true;
        UpdateTerminalQuestion();
        Work.Update();
        RefreshDictation();
    }

    /// <summary>Session arrêtée relancée seule, sans message ni saisie touchée (mot clé). Faux si elle tourne ou n'a pas pu démarrer.</summary>
    public bool Relaunch() => IsEnded && _relaunch?.Invoke("") == true;

    public ICommand SendCommand { get; }

    /// <summary>Échap envoyé à l'agent (touche Échap de la saisie) : le tour est abandonné, la session reste lancée.</summary>
    public ICommand InterruptCommand { get; }

    /// <summary>Bouton Arrêter : la session est arrêtée comme par le menu de l'arborescence (<see cref="StopRequested"/>).</summary>
    public ICommand StopCommand { get; }

    /// <summary>L'utilisateur demande l'arrêt de la session (processus de l'agent tués, la saisie la relance).</summary>
    public event EventHandler? StopRequested;

    public ICommand ShowTerminalCommand { get; }

    public ICommand ToggleViewCommand { get; }

    /// <summary>
    /// Envoie la saisie à Claude Code (Entrée). Session arrêtée : la saisie la relance. Pendant le démarrage, le
    /// premier message attend <see cref="Ready"/>, la suite reste dans la saisie. Les pièces jointes partent avec le
    /// texte (<see cref="ChatMessage.Compose"/>) : un message peut n'être fait que d'elles. Le message s'affiche
    /// aussitôt en bulle provisoire, remplacée par celle du .jsonl quand Claude Code l'y écrit.
    /// </summary>
    public async Task SendAsync()
    {
        if (Dictation.IsActive)
            return;
        var text = ChatMessage.Compose(Draft.Trim().Length == 0 ? "" : Draft.TrimEnd(), Attachments.Select(attachment => attachment.Path));
        if (text.Length == 0 || AskTypedSideQuestion(text) || _expanding)
            return;
        var typed = text;
        // Autre agent que Claude Code : une commande "/" connue part comme son prompt, il ne l'interprète pas. Entrée pendant la
        // lecture des commandes : ignorée, le message partirait deux fois.
        _expanding = true;
        try
        {
            text = await ExpandCommandAsync(text);
        }
        finally
        {
            _expanding = false;
        }
        if (_rewind is not null)
        {
            _sendAfterRewind = true;
            return;
        }
        if (_question is { IsSending: false } question)
        {
            ClearDraft();
            ReplyToQuestion(question, text);
            return;
        }
        if (IsEnded)
        {
            if (_relaunch is null)
                return;
            // Vidée avant la relance : elle bascule l'affichage, qui garderait sinon ce message parti comme
            // brouillon de la session arrêtée et le remettrait dans la saisie au retour de la session.
            ClearDraft();
            if (!_relaunch.Invoke(text))
                RestoreDraft(text, typed);
            return;
        }
        if (!_acceptsInput)
        {
            if (_pendingPrompt is null)
            {
                ClearDraft();
                SetPendingPrompt(text);
            }
            return;
        }
        // Saisie vidée avant la bascule, que la nouvelle session ne doit pas reprendre.
        ClearDraft();
        if (Switch?.Invoke(text) == true)
            return;
        CancelPause();
        await SendNowAsync(text);
    }

    /// <summary>
    /// Message prêt à partir dans la session lancée, pris à la place par une bascule (compactage en arrière-plan,
    /// <see cref="Compaction.BackgroundCompaction.TrySwitch"/>) qui rend vrai.
    /// </summary>
    public Func<string, bool>? Switch { get; set; }

    /// <summary>Message envoyé tout de suite, avec sa bulle provisoire.</summary>
    private Task SendNowAsync(string text) => SubmitAsync(text, _queue.Add(text, _queue.SendStatus));

    /// <summary>Nombre d'éléments lus dans le .jsonl, placés avant la carte de question et les bulles provisoires.</summary>
    private int ReadCount => Items.Count - _queue.Count - (_question is null ? 0 : 1);

    /// <summary>Dernier élément lu dans le .jsonl, null pour un fil vide.</summary>
    private ChatItem? LastRead => ReadCount > 0 ? Items[ReadCount - 1] : null;

    /// <summary>Ajoute au fil un élément lu dans le .jsonl, avant les bulles provisoires ; les étapes d'avant se replient.</summary>
    private void AddItem(ChatItem item)
    {
        (LastRead as ChatStepsItem)?.Fold();
        item.CommandsBefore = Commands.Count;
        Items.Insert(ReadCount, item);
    }

    /// <summary>
    /// Étape ajoutée aux dernières étapes du fil, sinon à de nouvelles étapes qui reprennent la réflexion juste avant
    /// (dépliées si l'agent travaille). À appeler avant d'ajouter l'appel à <see cref="Commands"/>.
    /// </summary>
    private void AddStep(ChatStepItem step)
    {
        _lastStep = step;
        if (LastRead is ChatStepsItem steps)
        {
            steps.Entries.Add(step);
            return;
        }
        var group = new ChatStepsItem(step.Time, IsRunning);
        if (LastRead is ChatThinkingItem thinking)
        {
            Items.Remove(thinking);
            group.Entries.Add(thinking);
        }
        group.Entries.Add(step);
        AddItem(group);
    }

    /// <summary>Tour fini : les étapes du dernier tour se replient.</summary>
    private void FoldLastSteps()
    {
        for (var index = ReadCount - 1; index >= 0 && Items[index] is not ChatPromptItem; index--)
            (Items[index] as ChatStepsItem)?.Fold();
    }

    /// <summary>
    /// Message tapé dans Claude Code puis validé (<see cref="ChatSendQueue.SubmitAsync"/>) ; une commande interactive
    /// affiche ensuite le terminal si son écran ne se lit pas en carte (<see cref="WatchInteractiveScreen"/>).
    /// </summary>
    private async Task SubmitAsync(string text, ChatSendQueue.PendingPrompt? pending)
    {
        await _queue.SubmitAsync(text, pending);
        if (IsInteractiveCommand(text) && !IsTerminalShown)
            WatchInteractiveScreen();
    }

    /// <summary>Commande seule, sans argument, qui ouvre un écran interactif de Claude Code.</summary>
    public static bool IsInteractiveCommand(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length > 1 && trimmed[0] == '/' && !trimmed.Any(char.IsWhiteSpace) && InteractiveCommands.Contains(trimmed[1..]);
    }

    /// <summary>
    /// Éléments lus dans le fichier .jsonl ; <paramref name="restarted"/> : fichier relu depuis le début (les
    /// conversations d'avant les compactages restent en tête du fil).
    /// </summary>
    public void Apply(IReadOnlyList<TranscriptEntry> entries, bool restarted)
    {
        if (restarted)
        {
            while (Items.Count > _earlierCount)
                Items.RemoveAt(Items.Count - 1);
            Commands.Clear();
            _tools.Clear();
            _lastStep = null;
            _liveReply = null;
            _branches.Clear();
            _shownDecisions.Clear();
            _decidedTools.Clear();
            if (_question is not null)
                Items.Add(_question);
            _queue.AppendItems();
        }
        foreach (var entry in entries)
            Apply(entry);
        Work.Update();
    }

    private void Apply(TranscriptEntry entry)
    {
        switch (entry.Kind)
        {
            case TranscriptEntryKind.Prompt:
                _queue.Confirm(entry);
                AddPrompt(entry);
                break;
            case TranscriptEntryKind.Queue:
                _queue.ApplyQueue(entry);
                break;
            case TranscriptEntryKind.Text:
                CompleteReply(entry);
                break;
            case TranscriptEntryKind.ToolUse:
                var tool = new ChatToolItem(entry.Time, entry.Title ?? "", entry.Summary ?? "", entry.Text, entry.ToolUseId);
                if (tool.ToolUseId is { } id)
                    _tools[id] = tool;
                if (ChatStepItem.Of(tool, entry.Input) is { } step)
                    AddStep(step);
                Commands.Add(tool);
                if (ChatFilesItem.Of(entry.Time, tool.Tool, entry.Input) is { } files)
                    AddItem(files);
                if (_decisions.FirstOrDefault(decision => !_shownDecisions.Contains(decision.RequestId) && Concerns(decision, tool)) is { } decided)
                    ShowDecision(decided, tool);
                break;
            case TranscriptEntryKind.ToolResult:
            case TranscriptEntryKind.ToolError:
                if (entry.ToolUseId is { } resultId && _tools.Remove(resultId, out var call))
                {
                    call.SetResult(entry.Text, entry.Kind == TranscriptEntryKind.ToolError, entry.Json, entry.Images);
                    if (QuestionTools.Contains(call.Tool))
                        OnQuestionResult(entry, call.Tool);
                }
                break;
            case TranscriptEntryKind.Notice when entry.Title == TranscriptEntries.ReloadedNotice
                                                 && ReadCount > 0 && Items[ReadCount - 1] is ChatNoticeItem { Label: ChatNoticeItem.ReloadedLabel }:
                break;
            case TranscriptEntryKind.Notice:
                AddItem(new ChatNoticeItem(entry.Time, ChatNoticeItem.LabelOf(entry.Title), entry.Text));
                break;
            case TranscriptEntryKind.Summary:
                AddItem(new ChatSummaryItem(entry.Time, ChatNoticeItem.LabelOf(entry.Title), entry.Text));
                break;
            case TranscriptEntryKind.Thinking when LastRead is ChatStepsItem steps:
                steps.Entries.Add(new ChatThinkingItem(entry.Time, entry.Text));
                break;
            case TranscriptEntryKind.Thinking:
                AddItem(new ChatThinkingItem(entry.Time, entry.Text));
                break;
        }
    }

    /// <summary>
    /// État des hooks et demandes en attente du relais : une carte par demande d'autorisation, une carte de question
    /// pour une question ou un plan, sauf terminal affiché (la demande y est renvoyée aussitôt) ; les cartes des
    /// demandes disparues (réponse dans le terminal, hook annulé) sont retirées.
    /// </summary>
    public void ApplyRelay(HookSnapshot hooks, IReadOnlyList<RelayPermission> permissions)
    {
        if (!hooks.PermissionPending)
            _pendingAnswered = false;
        if (!hooks.Question)
        {
            _questionAnswered = false;
            RemoveSentQuestion();
        }
        var wasRunning = IsRunning;
        IsRunning = hooks.State == SessionState.Running;
        if (!IsRunning)
            EndPauseRequest();
        if (wasRunning && !IsRunning)
            FoldLastSteps();
        if (!IsRunning && RewindNotice == RewindBusyNotice)
            RewindNotice = null;
        var ids = permissions.Select(request => request.Id).ToHashSet();
        _handledRequests.IntersectWith(ids);
        foreach (var gone in Permissions.Where(card => !ids.Contains(card.Request.Id)).ToList())
            Permissions.Remove(gone);
        if (_question is { IsSending: false } && !ids.Contains(_question.Request.Id))
            RemoveQuestion();
        foreach (var request in permissions.Where(request => !_handledRequests.Contains(request.Id) && _question?.Request.Id != request.Id
                     && Permissions.All(card => card.Request.Id != request.Id)))
        {
            if (QuestionTools.Contains(request.Tool))
                ShowQuestion(request);
            else if (IsTerminalShown)
                ReleaseRequest(request);
            else
                Permissions.Add(new ChatPermissionItem(request, _responder, OnAnswered, () => IsTerminalShown = true, EditRules)
                {
                    CanAnswerInTerminal = HasTerminal,
                });
        }
        UpdateTerminalQuestion();
        Work.Update();
    }

    /// <summary>Demande rendue au terminal : Claude Code y pose sa question.</summary>
    private void ReleaseRequest(RelayPermission request)
    {
        _handledRequests.Add(request.Id);
        _responder.Release(request);
    }

    private void OnAnswered(ChatPermissionItem card)
    {
        _handledRequests.Add(card.Request.Id);
        Permissions.Remove(card);
        _pendingAnswered = true;
        if (card.Choice is { } choice)
            Record(card, choice);
        UpdateTerminalQuestion();
    }

    /// <summary>
    /// Réponse gardée dans le journal, et montrée aussitôt si son appel d'outil est déjà lu (sinon à son arrivée).
    /// Rien pour un sous-agent, dont les appels ne sont pas dans le fil.
    /// </summary>
    private void Record(ChatPermissionItem card, PermissionChoice choice)
    {
        if (card.Request.Agent is not null)
            return;
        var decision = new PermissionDecision(card.Request.Id, card.Request.At, _clock.GetUtcNow(), card.Tool, card.Summary, card.Parameters, choice);
        _decisions.Add(decision);
        _decisionLog?.Append(decision);
        if (Commands.LastOrDefault(tool => Concerns(decision, tool)) is { } call)
            ShowDecision(decision, call);
    }

    /// <summary>Appel d'outil sans réponse montrée, de même outil et mêmes paramètres, écrit juste avant la demande.</summary>
    private bool Concerns(PermissionDecision decision, ChatToolItem tool) =>
        !_decidedTools.Contains(tool) && decision.Tool == tool.Tool && decision.Parameters == tool.Parameters
        && decision.RequestAt >= tool.Time - DecisionBefore && decision.RequestAt <= tool.Time + DecisionAfter;

    private void ShowDecision(PermissionDecision decision, ChatToolItem tool)
    {
        _shownDecisions.Add(decision.RequestId);
        _decidedTools.Add(tool);
        AddItem(ChatAnswerItem.From(decision));
    }

    /// <summary>
    /// Bandeau vers le terminal, sans carte dans le chat (autorisation, question) : question ou menu du terminal, ou
    /// autorisation non relayée et pas déjà répondue dans HAICtor. Un menu à l'écran le montre même après une réponse à
    /// une autorisation dans HAICtor (autre demande posée dans le terminal pendant que les hooks attendent encore la fin
    /// du premier outil).
    /// </summary>
    private void UpdateTerminalQuestion()
    {
        var asks = !IsTerminalShown && _rewind is null && !QuestionInChat && _activity is { } activity && Permissions.Count == 0
            && (activity.AsksInTerminal || (activity.Hooks?.PermissionPending == true && !_pendingAnswered));
        UpdateTerminalMenu(asks ? _activity?.Screen?.Choices : null);
        TerminalQuestion = asks && MenuCard is null;
    }

    /// <summary>Minuteries arrêtées : délais des bulles provisoires, ligne d'activité.</summary>
    public void Dispose()
    {
        _queue.Dispose();
        StopInteractiveWatch();
        Work.Dispose();
        Dictation.Dispose();
    }
}
