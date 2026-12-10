using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using System.Windows.Input;
using HAICtor.Core.Activity;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Relay;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>Choix d'une question de la carte : libellé sans la marque "(Recommended)", description, choisi ou non.</summary>
public sealed class ChatQuestionOption : ObservableObject
{
    private bool _isSelected;
    private bool _isSuggested;

    public ChatQuestionOption(QuestionOption option, Action<ChatQuestionOption> pick)
    {
        Option = option;
        Label = option.Label.Replace(QuestionRequest.RecommendedMark, "", StringComparison.OrdinalIgnoreCase).Trim();
        PickCommand = new RelayCommand(() => pick(this));
    }

    /// <summary>Choix tel que Claude l'a proposé : son libellé d'origine fait la réponse.</summary>
    public QuestionOption Option { get; }

    public string Label { get; }

    public string Description => Option.Description;

    /// <summary>Aperçu du choix, à chasse fixe ; vide sans aperçu.</summary>
    public string Preview => Option.Preview;

    public bool Recommended => Option.Recommended;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    /// <summary>Choix suggéré par le modèle du résumé : libellé souligné, rien n'est choisi pour autant.</summary>
    public bool IsSuggested
    {
        get => _isSuggested;
        set => SetField(ref _isSuggested, value);
    }

    /// <summary>Clic sur le choix : choisi (choix simple), coché ou décoché (choix multiple).</summary>
    public ICommand PickCommand { get; }
}

/// <summary>
/// Une question de la carte : titre, texte, choix (cases à cocher en choix multiple) et réponse libre ; en choix
/// simple, prendre un choix efface la réponse libre et inversement.
/// </summary>
public sealed class ChatQuestion : ObservableObject
{
    /// <summary>Séparateur des réponses d'un choix multiple, comme dans le terminal de Claude Code.</summary>
    private const string AnswerSeparator = ", ";

    private readonly Action<ChatQuestion, ChatQuestionOption?> _picked;
    private string _otherText = "";

    /// <param name="otherHint">Clé anglaise de l'aide du champ de réponse libre.</param>
    /// <param name="picked">Appelé après chaque choix pris ou laissé.</param>
    public ChatQuestion(QuestionItem item, string otherHint, Action<ChatQuestion, ChatQuestionOption?> picked)
    {
        Item = item;
        OtherHint = otherHint;
        _picked = picked;
        Options = item.Options.Select(option => new ChatQuestionOption(option, Pick)).ToList();
        foreach (var option in Options.Where(option => option.Recommended).Take(MultiSelect ? int.MaxValue : 1))
            option.IsSelected = true;
    }

    public QuestionItem Item { get; }

    public string Header => Item.Header;

    public string Text => Item.Text;

    public bool MultiSelect => Item.MultiSelect;

    public IReadOnlyList<ChatQuestionOption> Options { get; }

    public string OtherHint { get; }

    /// <summary>Réponse libre, à la place des choix (choix simple) ou en plus (choix multiple).</summary>
    public string OtherText
    {
        get => _otherText;
        set
        {
            if (!SetField(ref _otherText, value))
                return;
            IsOtherTextSuggested = false;
            OnPropertyChanged(nameof(HasOtherText));
            if (!MultiSelect && value.Trim().Length > 0)
                Select(null);
            _picked(this, null);
        }
    }

    /// <summary>Réponse libre écrite : champ mis en avant comme un choix pris.</summary>
    public bool HasOtherText => OtherText.Trim().Length > 0;

    /// <summary>Réponse libre pré-remplie par la suggestion et pas encore retouchée : texte sélectionné à l'arrivée dans le champ.</summary>
    public bool IsOtherTextSuggested { get; private set; }

    /// <summary>
    /// Réponse suggérée par le modèle du résumé : le choix de même libellé est souligné, sinon la réponse libre est pré-remplie
    /// (si elle est vide). Rien ne part sans clic ni Entrée.
    /// </summary>
    public void Suggest(string suggestion)
    {
        var wanted = Normalize(suggestion);
        if (Options.FirstOrDefault(option => Normalize(option.Label) == wanted || Normalize(option.Option.Label) == wanted) is { } match)
        {
            foreach (var option in Options)
                option.IsSuggested = option == match;
            return;
        }
        if (IsAnswered || wanted.Length == 0)
            return;
        OtherText = suggestion.Trim();
        IsOtherTextSuggested = true;
    }

    private static string Normalize(string text) => text.Trim().TrimEnd('.').Trim().ToLowerInvariant();

    public bool IsAnswered =>Options.Any(option => option.IsSelected) || HasOtherText;

    /// <summary>Choix pris, dans l'ordre de la question.</summary>
    public IEnumerable<ChatQuestionOption> Selected => Options.Where(option => option.IsSelected);

    /// <summary>Réponse rendue à Claude : libellés d'origine des choix pris, puis réponse libre, séparés comme dans le terminal.</summary>
    public string Answer =>
        string.Join(AnswerSeparator, Selected.Select(option => option.Option.Label).Append(OtherText.Trim()).Where(text => text.Length > 0));

    private void Pick(ChatQuestionOption option)
    {
        if (MultiSelect)
            option.IsSelected = !option.IsSelected;
        else
        {
            Select(option);
            _otherText = "";
            OnPropertyChanged(nameof(OtherText));
            OnPropertyChanged(nameof(HasOtherText));
        }
        _picked(this, option);
    }

    private void Select(ChatQuestionOption? chosen)
    {
        foreach (var option in Options)
            option.IsSelected = option == chosen;
    }
}

/// <summary>
/// Carte d'une question de Claude Code dans le fil, tirée de sa demande d'autorisation au relais
/// (<see cref="RelayPermission"/>) : AskUserQuestion (une question ou plus) ou ExitPlanMode (plan à valider, avec les
/// choix du terminal). La réponse (<see cref="Answer"/>) part par <see cref="ValidateCommand"/>, ou dès le clic sur un
/// choix quand il n'y a qu'une question à choix simple, ou par Entrée dans une réponse libre (<see cref="Advance"/>).
/// </summary>
public sealed class ChatQuestionItem : ChatItem
{
    /// <summary>Aide du champ de réponse libre d'une question.</summary>
    public const string OtherHintKey = "Type something";

    /// <summary>Aide du champ de réponse libre d'un plan ("No, keep planning" du terminal).</summary>
    public const string PlanHintKey = "Tell the agent what to change";

    /// <summary>Plan accepté, modifications acceptées d'office (mode acceptEdits).</summary>
    public const string AutoAcceptKey = "Yes, and auto-accept edits";

    /// <summary>Plan accepté, chaque modification à autoriser (mode default).</summary>
    public const string ManualApproveKey = "Yes, and manually approve edits";

    /// <summary>Modes de permission pris par le plan accepté, dans l'ordre de ses choix.</summary>
    private static readonly string[] PlanModes = ["acceptEdits", "default"];

    /// <summary>Question des choix d'un plan, comme dans le terminal.</summary>
    public const string PlanQuestionKey = "Would you like to proceed?";

    internal const string KeepPlanningMessage =
        "The user doesn't want to proceed with this plan yet. Keep planning and take this feedback into account:\n";

    internal const string ReplyMessage =
        "The user did not answer these questions and sent this message instead. Take it into account:\n";

    /// <summary>Annuler : refus qui arrête le tour, comme Échap dans le terminal.</summary>
    public static readonly PermissionAnswer Declined =
        new(PermissionChoice.Deny, Message: "The user declined to answer in HAICtor.", Interrupt: true);

    private readonly Action<ChatQuestionItem> _send;
    private bool _isSending;
    private bool _isEditingPlan;
    private string? _planText;

    /// <param name="send">Envoi de la réponse (<see cref="Answer"/>).</param>
    /// <param name="cancel">Annulation de la question.</param>
    /// <param name="terminal">Réponse laissée au terminal.</param>
    public ChatQuestionItem(DateTimeOffset time, RelayPermission request, QuestionRequest question, Action<ChatQuestionItem> send,
        Action<ChatQuestionItem> cancel, Action<ChatQuestionItem> terminal) : base(time)
    {
        Request = request;
        Plan = question.Plan;
        _planText = question.Plan;
        _send = send;
        EditPlanCommand = new RelayCommand(() => IsEditingPlan = !IsEditingPlan);
        if (IsPlan)
            Questions.Add(new ChatQuestion(PlanQuestion(), PlanHintKey, OnPicked));
        foreach (var item in question.Questions)
            Questions.Add(new ChatQuestion(item, OtherHintKey, OnPicked));
        ValidateCommand = new RelayCommand(() =>
        {
            if (CanValidate)
                Send();
        });
        CancelCommand = new RelayCommand(() => cancel(this));
        TerminalCommand = new RelayCommand(() => terminal(this));
    }

    /// <summary>Demande du relais à laquelle la carte répond.</summary>
    public RelayPermission Request { get; }

    /// <summary>Plan à valider, en Markdown ; null pour des questions à choix.</summary>
    public string? Plan { get; }

    public bool IsPlan => Plan is not null;

    /// <summary>Plan tel qu'il sera accepté : celui de Claude, ou sa version modifiée dans la carte.</summary>
    public string? PlanText
    {
        get => _planText;
        set
        {
            if (SetField(ref _planText, value))
                OnPropertyChanged(nameof(IsPlanEdited));
        }
    }

    /// <summary>Plan modifié dans la carte : c'est cette version que Claude reçoit à l'acceptation.</summary>
    public bool IsPlanEdited => IsPlan && PlanText != Plan;

    /// <summary>Plan ouvert en texte Markdown modifiable plutôt qu'affiché.</summary>
    public bool IsEditingPlan
    {
        get => _isEditingPlan;
        set => SetField(ref _isEditingPlan, value);
    }

    /// <summary>Bascule entre l'affichage du plan et sa modification.</summary>
    public ICommand EditPlanCommand { get; }

    /// <summary>Questions de la carte ; pour un plan, une seule, ses choix.</summary>
    public ObservableCollection<ChatQuestion> Questions { get; } = [];

    /// <summary>Une seule question à choix simple : le clic sur un choix l'envoie.</summary>
    private bool SendsOnPick => Questions is [{ MultiSelect: false }];

    /// <summary>Toutes les questions ont leur réponse, rien n'est en cours d'envoi.</summary>
    public bool CanValidate => !IsSending && Questions.Count > 0 && Questions.All(question => question.IsAnswered);

    /// <summary>Réponse partie : la carte ne se modifie plus et reste affichée jusqu'à la bulle de réponse.</summary>
    public bool IsSending
    {
        get => _isSending;
        set
        {
            if (SetField(ref _isSending, value))
                OnPropertyChanged(nameof(CanValidate));
        }
    }

    /// <summary>
    /// Réponse rendue à Claude Code. Questions : outil autorisé, ses paramètres complétés des réponses ("answers" :
    /// texte de la question → réponse). Plan : autorisé avec le mode de permission du choix pris, ou refusé avec la
    /// réponse libre pour que Claude continue le plan. Choix pris avec aperçu : aperçu rendu dans "annotations", comme
    /// le fait le terminal.
    /// </summary>
    public PermissionAnswer Answer
    {
        get
        {
            if (IsPlan)
            {
                var plan = Questions[0];
                return plan.Selected.FirstOrDefault() is { } chosen
                    ? new PermissionAnswer(PermissionChoice.Allow, EditedPlanInput(), PlanModes[plan.Options.ToList().IndexOf(chosen)])
                    : new PermissionAnswer(PermissionChoice.Deny, Message: KeepPlanningMessage + plan.OtherText.Trim());
            }
            var input = Input();
            var answers = new JsonObject();
            var annotations = new JsonObject();
            foreach (var question in Questions)
            {
                answers[question.Text] = question.Answer;
                if (question.Selected.FirstOrDefault(option => option.Preview.Length > 0) is { } previewed)
                    annotations[question.Text] = new JsonObject { ["preview"] = previewed.Preview };
            }
            input["answers"] = answers;
            if (annotations.Count > 0)
                input["annotations"] = annotations;
            return new PermissionAnswer(PermissionChoice.Allow, input.ToJsonString());
        }
    }

    /// <summary>
    /// Message tapé dans la saisie du chat pendant la question : refus qui rend le message à Claude sans arrêter son
    /// tour, comme demande de modification pour un plan.
    /// </summary>
    public PermissionAnswer Reply(string message) =>
        new(PermissionChoice.Deny, Message: (IsPlan ? KeepPlanningMessage : ReplyMessage) + message);

    public ICommand ValidateCommand { get; }

    /// <summary>
    /// Entrée dans la réponse libre de <paramref name="question"/> : carte envoyée quand toutes les questions ont leur
    /// réponse, sinon prochaine question sans réponse (après celle-ci, puis depuis le début), où passer. Null quand la
    /// carte part ou que <paramref name="question"/> n'a pas encore de réponse.
    /// </summary>
    public ChatQuestion? Advance(ChatQuestion question)
    {
        if (IsSending || !question.IsAnswered)
            return null;
        if (CanValidate)
        {
            Send();
            return null;
        }
        var at = Questions.IndexOf(question);
        return Questions.Skip(at + 1).Concat(Questions.Take(at)).FirstOrDefault(other => !other.IsAnswered);
    }

    public ICommand CancelCommand { get; }

    public ICommand TerminalCommand { get; }

    /// <summary>
    /// Réponse suggérée par le modèle du résumé, portée sur la première question sans réponse (sinon la première, un choix
    /// recommandé pouvant être pris d'avance) ; rien pour un plan.
    /// </summary>
    public void Suggest(string suggestion)
    {
        if (!IsPlan && !IsSending)
            (Questions.FirstOrDefault(question => !question.IsAnswered) ?? Questions.FirstOrDefault())?.Suggest(suggestion);
    }

    /// <summary>Choix d'un plan, ceux du terminal ; la réponse libre tient lieu de "No, keep planning".</summary>
    private static QuestionItem PlanQuestion() =>
        new("", Localizer.Instance[PlanQuestionKey], [.. new[] { AutoAcceptKey, ManualApproveKey }.Select(key => new QuestionOption(Localizer.Instance[key], "", false))], false);

    /// <summary>Paramètres de l'outil reçus du relais, à compléter ; vides s'ils sont illisibles.</summary>
    private JsonObject Input() => Parse(Request.InputJson) ?? [];

    /// <summary>Paramètres d'ExitPlanMode avec le plan modifié dans la carte ; null si le plan n'a pas changé.</summary>
    private string? EditedPlanInput()
    {
        if (!IsPlanEdited)
            return null;
        var input = Input();
        input["plan"] = PlanText;
        return input.ToJsonString();
    }

    private static JsonObject? Parse(string? json)
    {
        try
        {
            return json is null ? null : JsonNode.Parse(json) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>Réponse libre d'une question modifiée.</summary>
    public event EventHandler? OtherTextChanged;

    private void OnPicked(ChatQuestion question, ChatQuestionOption? option)
    {
        if (option is null)
            OtherTextChanged?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(CanValidate));
        if (option is not null && SendsOnPick && !IsSending)
            Send();
    }

    private void Send()
    {
        IsSending = true;
        _send(this);
    }
}

/// <summary>Ligne de la bulle de réponse : titre de la question (vide pour un plan) et réponse.</summary>
public sealed record ChatAnswerLine(string Header, string Answer)
{
    public bool HasHeader => Header.Length > 0;
}

/// <summary>
/// Réponse de l'utilisateur à une question ou à un plan, lue dans le résultat de l'outil (.jsonl) : bulle à droite,
/// comme un message, qu'elle ait été donnée dans HAICtor ou dans le terminal.
/// </summary>
public sealed class ChatAnswerItem(DateTimeOffset time, IReadOnlyList<ChatAnswerLine> lines) : ChatItem(time)
{
    /// <summary>Plan accepté.</summary>
    public const string PlanAcceptedKey = "Plan accepted";

    /// <summary>Plan refusé avec la demande de modification de l'utilisateur.</summary>
    public const string KeepPlanningKey = "Keep planning";

    public IReadOnlyList<ChatAnswerLine> Lines { get; } = lines;

    /// <summary>
    /// Bulle du résultat de <paramref name="tool"/> : réponses d'AskUserQuestion, plan accepté (résultat sans erreur)
    /// ou plan à continuer (refus avec la demande de l'utilisateur), message tapé à la place des réponses ; null sans
    /// réponse à montrer (annulation).
    /// </summary>
    public static ChatAnswerItem? From(TranscriptEntry result, string tool)
    {
        var text = Localizer.Instance;
        var error = result.Kind == TranscriptEntryKind.ToolError;
        IReadOnlyList<ChatAnswerLine> lines = tool switch
        {
            QuestionTools.Ask when !error => [.. result.Answers.Select(answer => new ChatAnswerLine(answer.Header, answer.Answer))],
            QuestionTools.Ask when After(result.Text, ChatQuestionItem.ReplyMessage) is { } reply => [new ChatAnswerLine("", reply)],
            QuestionTools.Plan when !error => [new ChatAnswerLine("", text[PlanAcceptedKey])],
            QuestionTools.Plan when After(result.Text, ChatQuestionItem.KeepPlanningMessage) is { } feedback =>
                [new ChatAnswerLine(text[KeepPlanningKey], feedback)],
            _ => [],
        };
        return lines.Count == 0 ? null : new ChatAnswerItem(result.Time, lines);
    }

    /// <summary>Bulle d'une réponse donnée dans HAICtor à une demande d'autorisation : la réponse, puis l'outil et son résumé.</summary>
    public static ChatAnswerItem From(PermissionDecision decision) =>
        new(decision.At, [new ChatAnswerLine(Localizer.Instance[decision.Label], $"{decision.Tool} {decision.Summary}".TrimEnd())]);

    /// <summary>Texte de l'utilisateur qui suit <paramref name="prefix"/> dans un refus ; null sans texte.</summary>
    private static string? After(string text, string prefix) =>
        text.IndexOf(prefix, StringComparison.Ordinal) is var at and >= 0 && text[(at + prefix.Length)..].Trim() is { Length: > 0 } message
            ? message
            : null;
}
