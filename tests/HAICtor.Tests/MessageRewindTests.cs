using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Model;
using HAICtor.Core.Transcripts;
using static HAICtor.Tests.TranscriptLines;

namespace HAICtor.Tests;

/// <summary>
/// Retour en arrière : fil qui suit un /rewind lu dans le .jsonl, écrans simulés du menu de Claude Code 2.1 (liste
/// des messages, confirmation) pilotés au clavier, Échap Échap.
/// </summary>
public class MessageRewindTests
{
    private static readonly HookSnapshot Idle = new(SessionState.WaitingForInput, null, false);

    private static IReadOnlyList<TranscriptEntry> Entries(params string[] lines) =>
        lines.SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true)).ToList();

    /// <summary>Trois échanges : premier, deuxième (avec un appel d'outil), troisième message.</summary>
    private static string[] Conversation() =>
    [
        Prompt("Premier message", 1, uuid: "u1"),
        Assistant("end_turn", 100, 2, blocks: [TextBlock("Réponse 1")]),
        Prompt("Deuxième message", 3, uuid: "u2", parentUuid: "a1"),
        Assistant("tool_use", 100, 4, blocks: [ToolUse("t1", "Bash", new { command = "ls" })]),
        Prompt("Troisième message", 5, uuid: "u3", parentUuid: "a2"),
    ];

    private static (ChatViewModel Chat, RecordingConsole Console, ChatViewModelTests.TestClock Clock) Create()
    {
        var console = new RecordingConsole();
        var clock = new ChatViewModelTests.TestClock(Start.AddMinutes(1));
        var chat = new ChatViewModel(console, new RecordingResponder(), clock: clock);
        chat.ApplyRelay(Idle, []);
        chat.Apply(Entries(Conversation()), restarted: true);
        return (chat, console, clock);
    }

    private static List<string> Prompts(ChatViewModel chat) => chat.Items.OfType<ChatPromptItem>().Select(item => item.Text).ToList();

    private static ChatPromptItem Bubble(ChatViewModel chat, string text) => chat.Items.OfType<ChatPromptItem>().Single(item => item.Text == text);

    private static void Show(ChatViewModel chat, TerminalScreen screen) => chat.ApplyActivity(new SessionActivity(Idle) { Screen = screen });

    /// <summary>Liste de /rewind : messages, puis "(current)" ; <paramref name="focused"/> : rang de la ligne choisie.</summary>
    private static TerminalScreen List(int focused, params string[] messages)
    {
        List<ScreenRow> rows = [new("Rewind"), new("Restore the code and/or conversation to the point before…"), new("")];
        string[] entries = [.. messages, "(current)"];
        for (var index = 0; index < entries.Length; index++)
        {
            rows.Add(new((index == focused ? "❯ " : "  ") + entries[index]));
            rows.Add(new("  No code changes", 2));
        }
        rows.Add(new("Enter to continue · Esc to cancel"));
        return TerminalScreen.Read(rows);
    }

    /// <summary>Confirmation du message choisi, avec ou sans changement du code depuis.</summary>
    private static TerminalScreen Confirmation(string message, int focused, bool codeChanged = true)
    {
        string[] options = codeChanged
            ? [ClaudeCodeFormat.Rewind.BothOption, ClaudeCodeFormat.Rewind.ConversationOption, ClaudeCodeFormat.Rewind.CodeOption, "Summarize from here", "Never mind"]
            : [ClaudeCodeFormat.Rewind.ConversationOption, "Summarize from here", "Never mind"];
        List<ScreenRow> rows =
        [
            new("Rewind"),
            new("Confirm you want to restore to the point before you sent this message:"),
            new("│ " + message),
            new("│ (2m ago)"),
            new(codeChanged ? "The code will be restored +3 -1 in notes.txt." : "The code has not changed (nothing will be restored)."),
            .. options.Select((option, index) => new ScreenRow($"{(index == focused ? "❯" : " ")} {index + 1}. {option}")),
            new("Enter to continue · Esc to cancel"),
        ];
        return TerminalScreen.Read(rows);
    }

    private static readonly TerminalScreen InputBox = TerminalScreen.Read([new(new string('─', 80)), new("❯ Deuxième message"), new(new string('─', 80))]);

    [Fact]
    public void Message_after_the_same_line_as_an_earlier_one_replaces_it_and_what_followed()
    {
        var (chat, _, _) = Create();
        Assert.Single(chat.Commands);

        // Retour avant le deuxième message, fait dans le terminal : le message suivant reprend la ligne a1.
        chat.Apply(Entries(Prompt("Autre deuxième", 6, uuid: "u4", parentUuid: "a1")), restarted: false);

        Assert.Equal(["Premier message", "Autre deuxième"], Prompts(chat));
        Assert.Equal("Réponse 1", Assert.IsType<ChatReplyItem>(chat.Items[1]).Markdown);
        Assert.Empty(chat.Commands);

        // Même résultat à la relecture complète du fichier ; les messages sans identifiant ne sont pas touchés.
        chat.Apply(Entries([.. Conversation(), Prompt("Autre deuxième", 6, uuid: "u4", parentUuid: "a1"), Prompt("Sans identifiant", 7)]),
            restarted: true);
        Assert.Equal(["Premier message", "Autre deuxième", "Sans identifiant"], Prompts(chat));
        Assert.True(Bubble(chat, "Autre deuxième").CanRewind);
        Assert.False(Bubble(chat, "Sans identifiant").CanRewind);
    }

    [Fact]
    public void Duplicating_at_a_message_copies_the_transcript_up_to_the_next_message()
    {
        var (chat, _, _) = Create();
        List<string?> cuts = [];
        chat.Duplicate = cuts.Add;
        Bubble(chat, "Premier message").DuplicateCommand!.Execute(null);
        Bubble(chat, "Troisième message").DuplicateCommand!.Execute(null);
        Assert.Equal(["u2", null], cuts);

        using var temp = new TempDirectory();
        var (source, copy) = (Guid.NewGuid(), Guid.NewGuid());
        var path = Path.Combine(temp.Path, TranscriptLocator.FileName(source));
        File.WriteAllText(path, string.Join("\n", [$$"""{"type":"custom-title","sessionId":"{{source}}"}""", .. Conversation()]) + "\n");

        var copyPath = TranscriptCopy.Duplicate(path, source, copy, "u2");

        Assert.Equal(Path.Combine(temp.Path, TranscriptLocator.FileName(copy)), copyPath);
        var lines = File.ReadAllLines(copyPath);
        Assert.Equal(3, lines.Length);
        Assert.Contains(copy.ToString("D"), lines[0]);
        Assert.Equal(6, File.ReadAllLines(TranscriptCopy.Duplicate(path, source, copy, null)).Length);
    }

    [Fact]
    public void Rewind_screens_are_read()
    {
        var list = List(1, "Premier message", "Deuxième message").Rewind!;
        Assert.Equal((false, false, "Deuxième message"), (list.Confirm, list.Empty, list.Focused));

        var confirmation = Confirmation("Deuxième message", 1).Rewind!;
        Assert.True(confirmation.Confirm);
        Assert.Equal(ClaudeCodeFormat.Rewind.ConversationOption, confirmation.Focused);
        Assert.Equal(1, confirmation.FocusedOption);
        Assert.Equal(5, confirmation.OptionList.Count);

        Assert.True(TerminalScreen.Read([new("Rewind"), new("Nothing to rewind to yet.")]).Rewind!.Empty);
        // Saisie à l'écran, autre menu : pas de retour en arrière.
        Assert.Null(InputBox.Rewind);
        Assert.Null(TerminalScreen.Read([new("Select model"), new("❯ 1. Opus"), new("Enter to confirm · Esc to exit")]).Rewind);
    }

    [Fact]
    public void Going_back_drives_the_menu_key_by_key_and_follows_in_the_thread()
    {
        var (chat, console, _) = Create();

        Bubble(chat, "Deuxième message").RewindBothCommand!.Execute(null);
        Assert.Equal(ChatViewModel.RewindingNotice, chat.RewindNotice);
        Assert.Equal(("/rewind", true), console.Sent.Single());

        // Liste : la flèche haut remonte depuis "(current)", une touche par écran, jusqu'au message visé.
        string[] messages = ["Premier message", "Deuxième message", "Troisième message"];
        Show(chat, List(3, messages));
        Show(chat, List(3, messages));
        Show(chat, List(2, messages));
        Show(chat, List(1, messages));
        // Confirmation : de "conversation" (choix par défaut sans le code) jusqu'à "code et conversation".
        Show(chat, Confirmation("Deuxième message", 1));
        Show(chat, Confirmation("Deuxième message", 0));
        Assert.False(chat.TerminalQuestion);
        Show(chat, InputBox);

        Assert.Equal(["/rewind", MessageRewind.Up, MessageRewind.Up, "", MessageRewind.Up, "", MessageRewind.ClearInput],
            console.Sent.Select(sent => sent.Text));
        Assert.Equal(["Premier message"], Prompts(chat));
        Assert.Empty(chat.Commands);
        Assert.Equal("Deuxième message", chat.Draft);
        Assert.Null(chat.RewindNotice);
        Assert.False(chat.IsTerminalShown);
    }

    [Fact]
    public void Edited_message_leaves_once_the_conversation_is_back()
    {
        var (chat, console, _) = Create();

        Bubble(chat, "Troisième message").EditCommand!.Execute(null);
        Assert.Equal("Troisième message", chat.Draft);
        chat.Draft = "Troisième message corrigé";
        chat.SendCommand.Execute(null);
        Assert.Single(console.Sent);

        string[] messages = ["Premier message", "Deuxième message", "Troisième message"];
        Show(chat, List(3, messages));
        Show(chat, List(2, messages));
        // Sans suivi des fichiers, Entrée sur la liste restaure aussitôt la conversation.
        Show(chat, InputBox);

        Assert.Equal(["/rewind", MessageRewind.Up, "", MessageRewind.ClearInput, "Troisième message corrigé"], console.Sent.Select(sent => sent.Text));
        Assert.Equal(["Premier message", "Deuxième message", "Troisième message corrigé"], Prompts(chat));
        Assert.True(chat.Items.OfType<ChatPromptItem>().Last().IsPending);
    }

    [Fact]
    public void Code_only_rewind_keeps_the_thread_and_unexpected_screens_show_the_terminal()
    {
        var (chat, console, clock) = Create();
        string[] messages = ["Premier message", "Deuxième message", "Troisième message"];

        Bubble(chat, "Troisième message").RewindCodeCommand!.Execute(null);
        Show(chat, List(2, messages));
        Show(chat, Confirmation("Troisième message", 0));
        Show(chat, Confirmation("Troisième message", 1));
        Show(chat, Confirmation("Troisième message", 2));
        Show(chat, InputBox);
        Assert.Equal(["/rewind", "", MessageRewind.Down, MessageRewind.Down, ""], console.Sent.Select(sent => sent.Text));
        Assert.Equal(3, Prompts(chat).Count);
        Assert.Equal("", chat.Draft);

        // Code inchangé : l'option "code" manque, le menu reste au terminal.
        Bubble(chat, "Troisième message").RewindCodeCommand!.Execute(null);
        Show(chat, List(2, messages));
        Show(chat, Confirmation("Troisième message", 0, codeChanged: false));
        Assert.True(chat.IsTerminalShown);
        Assert.Null(chat.RewindNotice);

        // Écran qui ne vient pas : le terminal s'affiche au bout du délai.
        chat.IsTerminalShown = false;
        Bubble(chat, "Premier message").RewindConversationCommand!.Execute(null);
        clock.Advance(MessageRewind.StepTimeout);
        Assert.True(chat.IsTerminalShown);
        Assert.Equal(3, Prompts(chat).Count);
    }

    [Fact]
    public void Double_escape_in_the_empty_input_opens_the_rewind_in_the_terminal()
    {
        var (chat, console, clock) = Create();

        Assert.False(chat.PressEscape());
        clock.Advance(ChatViewModel.DoubleEscapeDelay + TimeSpan.FromMilliseconds(1));
        Assert.False(chat.PressEscape());
        Assert.True(chat.PressEscape());
        Assert.Equal(("/rewind", true), console.Sent.Single());
        // Liste des messages qui ne se lit pas en carte : terminal affiché après le délai.
        chat.ApplyActivity(new SessionActivity { Screen = new TerminalScreen() });
        clock.Advance(ChatViewModel.InteractiveScreenDelay);
        Assert.True(chat.IsTerminalShown);

        chat.Draft = "texte";
        Assert.False(chat.PressEscape());
        Assert.False(chat.PressEscape());
        Assert.Single(console.Sent);
    }
}
