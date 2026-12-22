using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Model;
using HAICtor.Core.Notifications;

namespace HAICtor.Tests;

/// <summary>Écrans relevés sur Claude Code 2.1 (terminal de 120 colonnes), réduits aux lignes utiles.</summary>
public class TerminalScreenTests
{
    private static readonly string Rule = new('─', 120);
    private static readonly DateTimeOffset Start = new(2026, 11, 16, 11, 0, 0, TimeSpan.Zero);

    /// <summary>Ligne dont le texte est atténué à partir de <paramref name="dim"/> (atténué : texte gris de Claude Code).</summary>
    private static ScreenRow Row(string text, int dim = -1) => new(text, dim);

    /// <summary>Bas de l'écran de Claude Code autour de sa saisie : trait, saisie, trait, barre d'état.</summary>
    private static TerminalScreen Screen(params ScreenRow[] input) =>
        TerminalScreen.Read([Row("❯ Crée notes.txt"), Row(""), Row("✻ Crunched for 5s · done 11:05"), Row(Rule), .. input, Row(Rule),
            Row("  Haiku 5.5 | ctx 6% | 5h 49%"), Row("  ⏵⏵ auto mode on (shift+tab to cycle)")]);

    [Fact]
    public void Dim_text_of_the_empty_input_is_the_suggestion()
    {
        Assert.Equal("Lance les tests", Screen(Row("❯ Lance les tests", 2)).Suggestion);
        // Suggestion longue, sur deux lignes de la saisie.
        Assert.Equal("Ajoute un test puis lance la suite", Screen(Row("❯ Ajoute un test puis", 2), Row("  lance la suite", 2)).Suggestion);
    }

    [Fact]
    public void Other_input_contents_are_not_suggestions()
    {
        // Saisie vide, texte tapé, complétion d'une commande en cours de frappe.
        Assert.Null(Screen(Row("❯")).Suggestion);
        Assert.Null(Screen(Row("❯ Lance les tests")).Suggestion);
        Assert.Null(Screen(Row("❯ /model", 5)).Suggestion);
        // Textes d'aide de Claude Code dans sa saisie vide.
        Assert.Null(Screen(Row("❯ Try \"refactor <filepath>\"", 2)).Suggestion);
        Assert.Null(Screen(Row("❯ Press up to edit queued messages", 2)).Suggestion);
        Assert.Null(Screen(Row("❯ Taking your message back…", 2)).Suggestion);
        // Pas de saisie à l'écran (question en cours) : un message passé, même atténué, n'est pas une saisie.
        Assert.Null(TerminalScreen.Read([Row("❯ Ancien message", 2), Row(""), Row("❯ 1. Red"), Row("Enter to select · Esc to cancel")]).Suggestion);
    }

    [Fact]
    public void Menus_replace_the_input_and_end_with_their_help_line()
    {
        // Confiance du dossier au lancement, avant tout hook.
        var trust = TerminalScreen.Read([Row(Rule), Row(" Accessing workspace:"), Row(""), Row(" ❯ No, exit"), Row("   Yes, I trust this folder"),
            Row(""), Row(" Enter to confirm · Esc to cancel"), Row("")]);
        Assert.Equal(new TerminalScreen(Menu: true), trust with { Choices = null });
        // Question (AskUserQuestion) : un ancien message reste au-dessus, sans trait juste avant.
        Assert.True(TerminalScreen.Read([Row("❯ Demande-moi rouge ou bleu."), Row(Rule), Row(" ☐ Color"), Row("❯ 1. Red"), Row("  2. Blue"),
            Row(Rule), Row("  4. Chat about this"), Row(""), Row("Enter to select · ↑/↓ to navigate · Esc to cancel")]).Menu);
        // Pointeur sur "Chat about this", juste sous le trait : toujours le menu, pas la saisie.
        var chat = TerminalScreen.Read([Row(" ☐ Color"), Row("  1. [ ] Red"), Row("  3. [ ] Type something."), Row(Rule),
            Row("❯ 4. Chat about this"), Row("  Submit"), Row(""), Row("Enter to select · ↑/↓ to navigate · Esc to cancel")]);
        Assert.Equal((false, true), (chat.InputBox, chat.Menu));
        Assert.True(TerminalScreen.Read([Row("   ❯ 5.  Haiku 5.5 ✔"), Row(""),
            Row("   Enter to set as default · s to use this session only · Esc to cancel")]).Menu);

        // Saisie visible (tour en cours ou fini) : pas de menu, même avec une aide semblable plus haut.
        var input = Screen(Row("❯"));
        Assert.Equal(new TerminalScreen(InputBox: true), input);
        Assert.False(TerminalScreen.Read([Row("Enter to confirm · Esc to cancel"), Row(Rule), Row("❯"), Row(Rule)]).Menu);
        Assert.False(TerminalScreen.Blank.Menu);
    }

    [Fact]
    public void Dictation_reads_the_clear_text_of_the_input()
    {
        static DictationScreen? Dictation(string message, params ScreenRow[] input) =>
            TerminalScreen.Read([Row("✻ Crunched for 5s"), Row(message), Row(Rule), .. input, Row(Rule), Row("  ⏵⏵ auto mode on")]).Dictation;

        // Début de l'écoute : niveau du micro seul, puis premier texte.
        Assert.Equal(new DictationScreen("", Listening: true, Level: 0), Dictation("            listening…", Row("❯ ▁")));
        Assert.Equal(new DictationScreen("Je parle.", Listening: true, Level: 7), Dictation("   listening…", Row("❯ Je parle.█")));
        // Saisie vide, aide atténuée, suggestion : rien à lire.
        Assert.Null(Dictation("", Row("❯")));
        Assert.Null(Dictation("    ctrl+y to paste deleted text", Row("❯ Try \"edit <filepath> to…\"", 2)));
        Assert.Null(Dictation("", Row("❯ Lance les tests", 2), Row("  puis la suite", 0)));
        // Texte tapé, resté dans la saisie.
        Assert.Equal(new DictationScreen("bonjour test"), Dictation("", Row("❯ bonjour test")));
    }

    /// <summary>Claude Code 2.1.355 : message de la dictée à droite de la barre d'état, sous la saisie.</summary>
    [Fact]
    public void Dictation_message_is_also_read_below_the_input()
    {
        static DictationScreen? Dictation(string status, string input) =>
            TerminalScreen.Read([Row("✻ Baked for 18s · done 12:07"), Row(""), Row(Rule), Row(input), Row(Rule), Row(status),
                Row("  ⏵⏵ auto mode on (shift+tab to cycle)                                      /rc")]).Dictation;

        const string Status = "  Opus 5.6 | ctx 41% | 5h 16%";
        Assert.Equal(new DictationScreen("", Listening: true), Dictation(Status + "                         listening…", "❯"));
        Assert.Equal(new DictationScreen("Je parle.", Listening: true, Level: 7), Dictation(Status + "      listening…  ", "❯ Je parle.█"));
        Assert.Equal(new DictationScreen("", Listening: true), Dictation("                    listening…", "❯"));
        Assert.Equal(new DictationScreen("", NoSpeech: true), Dictation(Status + "      No speech detected.", "❯"));
        // Barre d'état seule, ou mot dans son texte : pas d'écoute.
        Assert.Null(Dictation(Status, "❯"));
        Assert.Null(Dictation("  Session listening…", "❯"));
    }

    [Fact]
    public void Turn_in_progress_is_only_an_input_box_and_a_question_is_a_menu()
    {
        // Ligne d'activité et réponse en cours ne sont plus lues : le .jsonl et les hooks les donnent.
        var working = TerminalScreen.Read([Row("❯ Lance les tests"), Row(""), Row("⏺ Je lance la suite…"), Row(""), Row("✻ Cogitating… (12s · ↓ 1.2k tokens)"),
            Row(Rule), Row("❯"), Row(Rule), Row("  Haiku 5.5 | ctx 6% | 5h 49%")]);
        Assert.Equal(new TerminalScreen(InputBox: true), working);

        // Question : le choix remplace la saisie ; la session attend, Claude ne travaille pas.
        var question = TerminalScreen.Read([Row("✻ Cogitating… (3s)"), Row(Rule), Row(" ☐ Color"), Row("❯ 1. Red"), Row("  2. Blue"),
            Row(""), Row("Enter to select · ↑/↓ to navigate · Esc to cancel")]);
        Assert.Equal(new TerminalScreen(Menu: true), question with { Choices = null });
        var asking = new SessionActivity(new HookSnapshot(SessionState.WaitingForInput, Start, false, Question: true))
            .WithScreen(new TerminalScreen(InputBox: true), Start);
        Assert.False(asking.IsWorkingAt(Start));
    }

    [Fact]
    public void Menu_waits_for_the_user_even_while_starting()
    {
        var starting = new SessionActivity { Starting = true };
        Assert.Equal(SessionState.Running, starting.State);

        var menu = starting.WithScreen(new TerminalScreen(Menu: true), Start);
        Assert.Equal(SessionState.WaitingForInput, menu.State);
        Assert.Equal(WaitReason.Question, menu.WaitReason);
        Assert.True(menu.AsksInTerminal);
    }

    [Fact]
    public void Question_closed_without_hook_ends_when_the_input_comes_back()
    {
        // Question posée pendant un tour, saisie visible avant : la question reste ouverte.
        var asking = new SessionActivity(new HookSnapshot(SessionState.WaitingForInput, Start.AddSeconds(2), false, Question: true))
            .WithScreen(new TerminalScreen(InputBox: true), Start)
            .WithScreen(new TerminalScreen(InputBox: true), Start.AddSeconds(3));
        Assert.Equal(Start, asking.InputBoxSince);
        Assert.Equal(SessionState.WaitingForInput, asking.StateAt(Start.AddSeconds(3)));
        Assert.Equal(WaitReason.Question, asking.WaitReason);

        // Choix à l'écran, puis Échap : la saisie revient, aucun hook ne suit.
        var shown = asking.WithScreen(new TerminalScreen(Menu: true), Start.AddSeconds(4));
        Assert.Null(shown.InputBoxSince);
        var closed = shown.WithScreen(new TerminalScreen(InputBox: true), Start.AddSeconds(9));
        Assert.False(closed.AsksInTerminal);
        Assert.Equal(SessionState.Finished, closed.StateAt(Start.AddSeconds(10)));
        Assert.Equal(WaitReason.Finished, closed.WaitReason);
    }

    [Fact]
    public void Suggestion_holds_only_after_the_turn_until_a_message_is_sent()
    {
        var screen = new TerminalScreen("Lance les tests");
        var finished = new SessionActivity(new HookSnapshot(SessionState.Finished, Start, false)) { Screen = screen };

        Assert.Equal("Lance les tests", finished.Suggestion);
        Assert.Null((finished with { Hooks = new HookSnapshot(SessionState.Running, Start, false) }).Suggestion);
        Assert.Null((finished with { PromptSentAt = Start.AddSeconds(1) }).Suggestion);
    }

    [Fact]
    public void Tab_takes_the_suggestion_into_the_empty_input()
    {
        var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
        chat.ApplyActivity(new SessionActivity(new HookSnapshot(SessionState.Finished, Start, false)) { Screen = new TerminalScreen("Lance les tests") });
        Assert.True(chat.HasSuggestion);

        chat.Draft = "Autre";
        Assert.False(chat.AcceptSuggestion());
        chat.Draft = "";
        Assert.True(chat.AcceptSuggestion());
        Assert.Equal("Lance les tests", chat.Draft);

        // Message parti : la suggestion ne revient pas dans la saisie vidée.
        chat.SendCommand.Execute(null);
        Assert.Equal("", chat.Draft);
        Assert.False(chat.HasSuggestion);
        Assert.False(chat.AcceptSuggestion());
    }
}
