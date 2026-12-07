using System.Text.Json.Nodes;
using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Model;
using HAICtor.Core.Relay;
using HAICtor.Core.Transcripts;
using static HAICtor.Tests.TranscriptLines;

namespace HAICtor.Tests;

/// <summary>
/// Questions de Claude Code (AskUserQuestion, ExitPlanMode) répondues depuis le chat : lecture des paramètres de
/// l'outil, carte tirée de la demande d'autorisation du relais, réponse rendue par le hook.
/// </summary>
public class QuestionTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 16, 9, 0, 0, TimeSpan.FromHours(1));

    private static readonly HookSnapshot Asking = new(SessionState.WaitingForInput, Start, false, Question: true);

    private static readonly HookSnapshot Running = new(SessionState.Running, Start, false);

    private const string TwoQuestions = """{"questions":[{"question":"Quels outils installer ?","header":"Outils","multiSelect":true,"options":[{"label":"Git","description":"Versions"},{"label":"Docker","description":"Conteneurs"},{"label":"Node","description":"Scripts"}]},{"question":"Quelle base de données ?","header":"Base","multiSelect":false,"options":[{"label":"SQLite (Recommended)","description":"Un fichier."},{"label":"PostgreSQL","description":"Serveur."}]}]}""";

    private const string Plan = """{"plan":"# Plan\n\n1. Lire le code"}""";

    private static RelayPermission Request(string id, string tool = QuestionTools.Ask, string input = RelayInputs.Questions) =>
        RelayPermission.FromHookInput(RelayInputs.Permission(tool, false, input), id, Start, 1)!;

    private static (ChatViewModel Chat, RecordingResponder Responder) Create()
    {
        var responder = new RecordingResponder();
        return (new ChatViewModel(new RecordingConsole(), responder, clock: new ChatViewModelTests.TestClock(Start)), responder);
    }

    /// <summary>Réponses rendues à Claude Code ("answers" des paramètres complétés).</summary>
    private static JsonObject Answers(PermissionAnswer answer) => JsonNode.Parse(answer.InputJson!)!["answers"]!.AsObject();

    [Fact]
    public void Reads_the_questions_of_the_tool_and_refuses_what_the_chat_cannot_show()
    {
        var request = QuestionRequest.Read(QuestionTools.Ask, RelayInputs.Questions)!;
        Assert.False(request.IsPlan);
        var question = request.Questions.Single();
        Assert.Equal(("Base", "Quelle base de données ?", false), (question.Header, question.Text, question.MultiSelect));
        Assert.Equal([true, false], question.Options.Select(option => option.Recommended));
        Assert.Equal("Un fichier, rien à installer.", question.Options[0].Description);

        Assert.Equal("# Plan", QuestionRequest.Read(QuestionTools.Plan, """{"plan":"# Plan"}""")!.Plan);
        Assert.Null(QuestionRequest.Read(QuestionTools.Ask, "{"));
        Assert.Null(QuestionRequest.Read(QuestionTools.Ask, null));
        Assert.Null(QuestionRequest.Read(QuestionTools.Ask, """{"questions":[{"question":"Q ?","options":[]}]}"""));
        Assert.Equal("┌─┐\n│A│", QuestionRequest.Read(QuestionTools.Ask,
            """{"questions":[{"question":"Q ?","options":[{"label":"A","preview":"┌─┐\n│A│"}]}]}""")!.Questions[0].Options[0].Preview);
    }

    [Fact]
    public void A_choice_with_a_preview_is_answered_in_the_card_with_its_preview_as_annotation()
    {
        var (chat, responder) = Create();
        chat.ApplyRelay(Asking, [Request("q1", input: """
            {"questions":[{"question":"Textes ?","header":"Boutons","options":[
              {"label":"A","preview":"[Oui] [Non]"},{"label":"B","description":"Sans aperçu"}]}]}
            """)]);
        var question = Assert.IsType<ChatQuestionItem>(chat.Items.Single()).Questions.Single();
        Assert.Equal(["[Oui] [Non]", ""], question.Options.Select(option => option.Preview));

        question.Options[0].PickCommand.Execute(null);
        var input = JsonNode.Parse(responder.Answers.Single().InputJson!)!;
        Assert.Equal("A", (string?)input["answers"]!["Textes ?"]);
        Assert.Equal("[Oui] [Non]", (string?)input["annotations"]!["Textes ?"]!["preview"]);
    }

    [Fact]
    public void Suggestion_underlines_the_option_or_fills_the_free_answer_without_sending()
    {
        var (chat, responder) = Create();
        chat.ApplyRelay(Asking, [Request("q1")]);
        var card = chat.PendingQuestion!;
        var question = card.Questions.Single();

        card.Suggest("postgresql.");
        Assert.Equal([false, true], question.Options.Select(option => option.IsSuggested));
        Assert.Equal("", question.OtherText);

        card.Suggest("sqlite (Recommended)");
        Assert.Equal([true, false], question.Options.Select(option => option.IsSuggested));

        // Choix recommandé pris d'avance : la réponse libre reste vide.
        card.Suggest("Une base en mémoire");
        Assert.Equal("", question.OtherText);

        chat.ApplyRelay(Asking, [Request("q2", input: """{"questions":[{"question":"Nom ?","options":[{"label":"A"},{"label":"B"}]}]}""")]);
        card = chat.PendingQuestion!;
        question = card.Questions.Single();
        card.Suggest("Une base en mémoire");
        Assert.Equal("Une base en mémoire", question.OtherText);
        Assert.True(question.IsOtherTextSuggested);
        Assert.Empty(responder.Answers);

        question.OtherText = "Autre";
        Assert.False(question.IsOtherTextSuggested);
        card.Suggest("Encore une autre");
        Assert.Equal("Autre", question.OtherText);
    }

    [Fact]
    public void One_click_answers_a_single_choice_through_the_relay()
    {
        var (chat, responder) = Create();
        chat.ApplyRelay(Asking, [Request("q1")]);
        var card = Assert.IsType<ChatQuestionItem>(chat.Items.Single());
        Assert.False(chat.TerminalQuestion);
        var question = card.Questions.Single();
        Assert.Equal(("SQLite", true), (question.Options[0].Label, question.Options[0].Recommended));

        question.Options[1].PickCommand.Execute(null);
        var answer = responder.Answers.Single();
        Assert.Equal(PermissionChoice.Allow, answer.Choice);
        Assert.Equal("PostgreSQL", (string?)Answers(answer)["Quelle base de données ?"]);
        // Paramètres d'origine gardés, réponses ajoutées.
        Assert.Contains("SQLite (Recommended)", answer.InputJson);
        // Carte figée en attendant la bulle de réponse.
        Assert.True(Assert.IsType<ChatQuestionItem>(chat.Items.Single()).IsSending);
        Assert.False(chat.TerminalQuestion);

        // Demande encore lue le temps que le relais reparte : pas de nouvelle carte ; puis l'outil se termine.
        chat.ApplyRelay(Asking, [Request("q1")]);
        Assert.Same(card, chat.Items.Single());
        Assert.False(chat.TerminalQuestion);
        chat.ApplyRelay(Running, []);
        Assert.Empty(chat.Items);
        Assert.Single(responder.Calls);
    }

    [Fact]
    public void Several_questions_with_multiple_choice_and_free_text_send_on_validate()
    {
        var (chat, responder) = Create();
        chat.ApplyRelay(Asking, [Request("q1", input: TwoQuestions)]);
        var card = Assert.IsType<ChatQuestionItem>(chat.Items.Single());
        var (tools, database) = (card.Questions[0], card.Questions[1]);

        // Choix recommandé pris d'avance ; la question sans recommandation reste à répondre.
        Assert.True(database.Options[0].IsSelected);
        Assert.False(card.CanValidate);
        tools.Options[0].PickCommand.Execute(null);
        tools.Options[2].PickCommand.Execute(null);
        tools.Options[1].PickCommand.Execute(null);
        tools.Options[1].PickCommand.Execute(null);
        tools.OtherText = " Python ";
        Assert.True(tools.HasOtherText);
        Assert.Empty(responder.Calls);
        Assert.True(card.CanValidate);

        card.ValidateCommand.Execute(null);
        var answers = Answers(responder.Answers.Single());
        Assert.Equal("Git, Node, Python", (string?)answers["Quels outils installer ?"]);
        Assert.Equal("SQLite (Recommended)", (string?)answers["Quelle base de données ?"]);
        Assert.True(Assert.IsType<ChatQuestionItem>(chat.Items.Single()).IsSending);
    }

    [Fact]
    public void Enter_in_a_free_answer_moves_to_the_next_unanswered_question_then_sends()
    {
        var (chat, responder) = Create();
        chat.ApplyRelay(Asking, [Request("q1", input: TwoQuestions)]);
        var card = Assert.IsType<ChatQuestionItem>(chat.Items.Single());
        var (tools, database) = (card.Questions[0], card.Questions[1]);

        // Question sans réponse : rien ne se passe.
        Assert.Null(card.Advance(tools));
        // Question répondue, l'autre aussi (choix recommandé) : la carte part.
        database.OtherText = "MariaDB";
        tools.OtherText = "Git";
        Assert.Null(card.Advance(tools));
        Assert.Equal("Git", (string?)Answers(responder.Answers.Single())["Quels outils installer ?"]);
        Assert.True(card.IsSending);
    }

    [Fact]
    public void Enter_in_a_free_answer_points_to_the_first_unanswered_question_after_it()
    {
        var (chat, responder) = Create();
        chat.ApplyRelay(Asking, [Request("q1", input: TwoQuestions)]);
        var card = Assert.IsType<ChatQuestionItem>(chat.Items.Single());
        var (tools, database) = (card.Questions[0], card.Questions[1]);

        // Dernière question répondue, la première non : retour au début.
        database.OtherText = "MariaDB";
        Assert.Same(tools, card.Advance(database));
        Assert.Empty(responder.Calls);
    }

    [Fact]
    public void A_free_answer_replaces_the_choice_of_a_single_choice()
    {
        var (chat, responder) = Create();
        chat.ApplyRelay(Asking, [Request("q1", input: TwoQuestions)]);
        var database = Assert.IsType<ChatQuestionItem>(chat.Items.Single()).Questions[1];
        database.Options[1].PickCommand.Execute(null);
        database.OtherText = "MariaDB";
        Assert.Equal([false, false], database.Options.Select(option => option.IsSelected));
        Assert.Equal("MariaDB", database.Answer);
        Assert.Empty(responder.Calls);
    }

    [Fact]
    public void A_plan_is_accepted_with_a_permission_mode_or_sent_back_with_feedback()
    {
        var (chat, responder) = Create();
        chat.ApplyRelay(Asking, [Request("p1", QuestionTools.Plan, Plan)]);
        var card = Assert.IsType<ChatQuestionItem>(chat.Items.Single());
        Assert.Equal("# Plan\n\n1. Lire le code", card.Plan);
        var choices = card.Questions.Single();
        Assert.Equal([ChatQuestionItem.AutoAcceptKey, ChatQuestionItem.ManualApproveKey], choices.Options.Select(option => option.Label));

        choices.Options[0].PickCommand.Execute(null);
        Assert.Equal(new PermissionAnswer(PermissionChoice.Allow, Mode: "acceptEdits"), responder.Answers[^1]);

        chat.ApplyRelay(Asking, [Request("p2", QuestionTools.Plan, Plan)]);
        Assert.IsType<ChatQuestionItem>(chat.Items.Single()).Questions[0].Options[1].PickCommand.Execute(null);
        Assert.Equal("default", responder.Answers[^1].Mode);

        chat.ApplyRelay(Asking, [Request("p3", QuestionTools.Plan, Plan)]);
        card = Assert.IsType<ChatQuestionItem>(chat.Items.Single());
        card.Questions[0].OtherText = "Ajouter les tests d'abord";
        card.ValidateCommand.Execute(null);
        var refusal = responder.Answers[^1];
        Assert.Equal((PermissionChoice.Deny, false), (refusal.Choice, refusal.Interrupt));
        Assert.EndsWith("Ajouter les tests d'abord", refusal.Message);
        Assert.True(Assert.IsType<ChatQuestionItem>(chat.Items.Single()).IsSending);
    }

    [Fact]
    public void A_plan_edited_in_the_card_is_sent_in_place_of_the_original()
    {
        var (chat, responder) = Create();
        chat.ApplyRelay(Asking, [Request("p1", QuestionTools.Plan, Plan)]);
        var card = Assert.IsType<ChatQuestionItem>(chat.Items.Single());
        card.EditPlanCommand.Execute(null);
        Assert.True(card.IsEditingPlan);
        Assert.False(card.IsPlanEdited);

        card.PlanText = "# Plan\n\n1. Écrire les tests";
        Assert.True(card.IsPlanEdited);
        card.Questions[0].Options[1].PickCommand.Execute(null);

        var answer = responder.Answers[^1];
        Assert.Equal((PermissionChoice.Allow, "default"), (answer.Choice, answer.Mode));
        Assert.Equal("# Plan\n\n1. Écrire les tests", System.Text.Json.Nodes.JsonNode.Parse(answer.InputJson!)!["plan"]!.GetValue<string>());
    }

    [Fact]
    public void The_answer_read_in_the_jsonl_replaces_the_sent_card_with_a_bubble()
    {
        var (chat, _) = Create();
        chat.ApplyRelay(Asking, [Request("q1", input: TwoQuestions)]);
        var card = Assert.IsType<ChatQuestionItem>(chat.Items.Single());
        card.Questions[0].Options[0].PickCommand.Execute(null);
        card.Questions[0].OtherText = "Python";
        card.Questions[1].OtherText = "MariaDB";
        card.ValidateCommand.Execute(null);

        var questions = JsonNode.Parse(TwoQuestions)!["questions"]!;
        chat.Apply([.. new[]
        {
            Assistant("tool_use", 100, 1, blocks: [ToolUse("a1", QuestionTools.Ask, JsonNode.Parse(TwoQuestions)!)]),
            ToolResult("a1", new
            {
                questions,
                answers = new Dictionary<string, string> { ["Quels outils installer ?"] = "Git, Python", ["Quelle base de données ?"] = "MariaDB" },
            }, seconds: 2),
        }.SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true))], restarted: false);

        var bubble = Assert.IsType<ChatAnswerItem>(chat.Items.Single());
        Assert.Equal([new ChatAnswerLine("Outils", "Git, Python"), new ChatAnswerLine("Base", "MariaDB")], bubble.Lines);
    }

    [Fact]
    public void A_plan_answer_becomes_a_bubble_and_a_cancel_shows_none()
    {
        var accepted = new TranscriptEntry(TranscriptEntryKind.ToolResult, Start, null, "ok");
        Assert.Equal([new ChatAnswerLine("", ChatAnswerItem.PlanAcceptedKey)], ChatAnswerItem.From(accepted, QuestionTools.Plan)!.Lines);

        var feedback = accepted with { Kind = TranscriptEntryKind.ToolError, Text = ChatQuestionItem.KeepPlanningMessage + "Ajouter les tests" };
        Assert.Equal([new ChatAnswerLine(ChatAnswerItem.KeepPlanningKey, "Ajouter les tests")], ChatAnswerItem.From(feedback, QuestionTools.Plan)!.Lines);

        Assert.Null(ChatAnswerItem.From(accepted with { Kind = TranscriptEntryKind.ToolError, Text = "declined" }, QuestionTools.Plan));
        Assert.Null(ChatAnswerItem.From(accepted with { Kind = TranscriptEntryKind.ToolError }, QuestionTools.Ask));
    }

    [Fact]
    public async Task A_message_sent_during_a_question_answers_the_card_instead_of_the_terminal()
    {
        var console = new RecordingConsole();
        var responder = new RecordingResponder();
        var chat = new ChatViewModel(console, responder, clock: new ChatViewModelTests.TestClock(Start));
        chat.Ready();
        chat.ApplyRelay(Asking, [Request("q1")]);
        chat.Draft = "As-tu vérifié avant ?";
        await chat.SendAsync();

        Assert.Empty(console.Sent);
        Assert.Equal("", chat.Draft);
        var reply = responder.Answers.Single();
        Assert.Equal((PermissionChoice.Deny, false), (reply.Choice, reply.Interrupt));
        Assert.EndsWith("As-tu vérifié avant ?", reply.Message);
        Assert.True(Assert.IsType<ChatQuestionItem>(chat.Items.Single()).IsSending);

        var result = new TranscriptEntry(TranscriptEntryKind.ToolError, Start, null, reply.Message!);
        Assert.Equal([new ChatAnswerLine("", "As-tu vérifié avant ?")], ChatAnswerItem.From(result, QuestionTools.Ask)!.Lines);

        // Plan : le message devient la demande de modification.
        chat.ApplyRelay(Running, []);
        chat.ApplyRelay(Asking, [Request("p1", QuestionTools.Plan, Plan)]);
        chat.Draft = "Ajouter les tests";
        await chat.SendAsync();
        Assert.Equal(ChatQuestionItem.KeepPlanningMessage + "Ajouter les tests", responder.Answers[^1].Message);
        Assert.Empty(console.Sent);
    }

    [Fact]
    public void Cancel_refuses_and_stops_the_turn_without_banner()
    {
        var (chat, responder) = Create();
        chat.ApplyRelay(Asking, [Request("q1")]);
        Assert.IsType<ChatQuestionItem>(chat.Items.Single()).CancelCommand.Execute(null);

        Assert.Equal(ChatQuestionItem.Declined, responder.Answers.Single());
        Assert.True(responder.Answers[0].Interrupt);
        Assert.Empty(chat.Items);
        Assert.False(chat.TerminalQuestion);
    }

    [Fact]
    public void The_terminal_gets_the_questions_it_must_ask_itself()
    {
        var (chat, responder) = Create();

        // "Répondre dans le terminal" : demande rendue, terminal affiché ; revenu au chat, bandeau tant que la question est ouverte.
        chat.ApplyRelay(Asking, [Request("q1")]);
        Assert.IsType<ChatQuestionItem>(chat.Items.Single()).TerminalCommand.Execute(null);
        Assert.Equal(("q1", (PermissionChoice?)null), responder.Calls.Single());
        Assert.True(chat.IsTerminalShown);
        chat.IsTerminalShown = false;
        chat.ApplyActivity(new SessionActivity(Asking));
        chat.ApplyRelay(Asking, [Request("q1")]);
        Assert.Empty(chat.Items);
        Assert.True(chat.TerminalQuestion);
        chat.ApplyActivity(new SessionActivity(Running));
        chat.ApplyRelay(Running, []);
        Assert.False(chat.TerminalQuestion);

        // Carte affichée puis terminal ouvert : la demande y part.
        chat.ApplyRelay(Asking, [Request("q2")]);
        Assert.Single(chat.Items);
        chat.IsTerminalShown = true;
        Assert.Empty(chat.Items);
        Assert.Equal(("q2", (PermissionChoice?)null), responder.Calls[^1]);

        // Terminal affiché, ou question que la carte ne sait pas montrer (sans choix) : rendue aussitôt.
        chat.ApplyRelay(Asking, [Request("q3")]);
        Assert.Equal(("q3", (PermissionChoice?)null), responder.Calls[^1]);
        chat.IsTerminalShown = false;
        chat.ApplyRelay(Asking, [Request("q4", input: """{"questions":[{"question":"Q ?","options":[]}]}""")]);
        Assert.Equal(("q4", (PermissionChoice?)null), responder.Calls[^1]);
        Assert.Empty(chat.Items);
    }

    [Fact]
    public void The_card_leaves_when_the_question_is_answered_in_the_terminal()
    {
        var (chat, responder) = Create();
        chat.ApplyRelay(Asking, [Request("q1")]);
        Assert.Single(chat.Items);

        chat.ApplyRelay(Running, []);
        Assert.Empty(chat.Items);
        Assert.Empty(responder.Calls);
    }

    [Fact]
    public void Reads_the_real_review_screen_without_help_line()
    {
        var rule = new string('─', 120);
        var screen = TerminalScreen.Read([.. new[] { rule, "←  ☒ Couleur  ☒ Fruits  ✔ Submit  →", "", ClaudeCodeFormat.Screen.ReviewTitle, "",
            " ● Quelle est votre couleur préférée ?", "   → Red", " ● Quels fruits aimez-vous ?", "   → Apple, Pear", "",
            "Ready to submit your answers?", "", "❯ 1. Submit answers", "  2. Cancel", "", "" }.Select(text => new ScreenRow(text))]);

        Assert.True(screen.Menu);
        Assert.False(screen.InputBox);
        Assert.Equal(["Submit answers", "Cancel"], screen.Choices!.OptionList);
    }

    [Fact]
    public void Reads_the_choices_without_the_preview_frame_drawn_beside_them()
    {
        var rule = new string('─', 120);
        var screen = TerminalScreen.Read([.. new[] { rule, "←  ☐ Boutons MAJ  ☐ Attente  ✔ Submit  →", "",
            "Mise à jour avec des sessions au travail : textes des 3 boutons du popup ?", "",
            "❯ 1. Proposition A                    ┌──────────────────────────┐",
            "     (Recommandé)                     │ Mise à jour disponible   │",
            "  2. Proposition B                    │                          │",
            "                                      │ [Redémarrer] [Annuler]   │",
            "                                      └──────────────────────────┘", "",
            "       Notes: press n to add notes", "", rule, "  Chat about this", "",
            "Enter to select · ↑/↓ to navigate · n to add notes · Tab to switch questions · Esc to cancel" }.Select(text => new ScreenRow(text))]);

        Assert.Equal(["Proposition A", "Proposition B"], screen.Choices!.OptionList);
        Assert.Equal(0, screen.Choices.Focused);
    }
}
