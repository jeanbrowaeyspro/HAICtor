using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Model;

namespace HAICtor.Tests;

/// <summary>Menus du terminal repris dans une carte générique : lecture de l'écran, choix au clavier, carte du chat.</summary>
public class TerminalMenuTests
{
    private static readonly string Rule = new('─', 120);
    private static readonly DateTimeOffset Start = new(2026, 11, 16, 18, 0, 0, TimeSpan.Zero);
    private static readonly HookSnapshot Idle = new(SessionState.WaitingForInput, null, false);

    /// <summary>Confiance du dossier au lancement, pointeur sur <paramref name="focused"/> (0 : "No, exit").</summary>
    private static TerminalScreen Trust(int focused = 0) => TerminalScreen.Read([
        new("Ancienne sortie"), new(Rule), new(" Accessing workspace:"), new(""), new(@" C:\Users\jeanb\Documents\+LOGICIELS\UtilitiesUpdater"),
        new(""), new(" Quick safety check: Is this a project you created or one you trust?"), new(""), new(" Security guide"), new(""),
        new(focused == 0 ? " ❯ No, exit" : "   No, exit"), new(focused == 1 ? " ❯ Yes, I trust this folder" : "   Yes, I trust this folder"),
        new(""), new(" Enter to confirm · Esc to cancel"), new("")]);

    [Fact]
    public void Unnumbered_menus_are_read_with_their_text()
    {
        var menu = Trust().Choices!;

        Assert.Equal(["No, exit", "Yes, I trust this folder"], menu.OptionList);
        Assert.Equal(0, menu.Focused);
        Assert.StartsWith("Accessing workspace:\n", menu.Text);
        Assert.EndsWith("Security guide", menu.Text);
        Assert.Equal(1, Trust(1).Choices!.Focused);
        Assert.True(Trust(1).Choices!.SameAs(menu));
    }

    [Fact]
    public void Numbered_menus_skip_descriptions_and_lines_outside_the_choices()
    {
        var model = TerminalScreen.Read([new(Rule), new("   Select model"), new(""), new("     1. Default"), new("        Opus 5.5"),
            new("   ❯ 2. Haiku 5.5 ✔"), new("     3. Sonnet 5.5"), new(""), new("   Enter to set as default · Esc to cancel")]).Choices!;

        Assert.Equal(["Default", "Haiku 5.5 ✔", "Sonnet 5.5"], model.OptionList);
        Assert.Equal((1, "Select model"), (model.Focused, model.Text));
        // Choix multiple (cases à cocher) : pas de carte générique.
        Assert.Null(TerminalScreen.Read([new(" ☐ Color"), new("❯ 1. [ ] Red"), new("  2. [ ] Blue"), new(""),
            new("Enter to select · Esc to cancel")]).Choices);
        // Un seul choix : rien à proposer.
        Assert.Null(TerminalScreen.Read([new("❯ 1. Seul"), new(""), new("Enter to select · Esc to cancel")]).Choices);
    }

    [Fact]
    public void A_menu_screen_without_pointer_keeps_its_help_line()
    {
        var panel = TerminalScreen.Read([new(Rule), new("  Status"), new("  Version: 2.1.327"), new(""), new("  Esc to close  "), new("")]);

        Assert.True(panel.Menu);
        Assert.Null(panel.Choices);
        Assert.Equal("Esc to close", panel.PointerlessMenuHelp);
        Assert.Null(Trust().PointerlessMenuHelp);
    }

    [Fact]
    public void A_choice_set_apart_by_a_blank_line_is_kept()
    {
        var setup = TerminalScreen.Read([new(Rule), new("  Teach auto mode about your environment?"), new(""),
            new("  ❯ How you use Claude here     ‹ Mixed ›"), new("    Also scan shell history     on"),
            new("    Also scan your other repos  off"), new(""), new("    Continue"), new(""),
            new("  ←/→ to change · Enter to continue · Esc to cancel")]).Choices!;

        Assert.Equal(4, setup.OptionList.Count);
        Assert.Equal("Continue", setup.OptionList[^1]);
        Assert.Equal((0, "Teach auto mode about your environment?"), (setup.Focused, setup.Text));
    }

    [Fact]
    public void A_click_moves_the_pointer_then_confirms()
    {
        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder(), clock: new ChatViewModelTests.TestClock(Start));
        chat.ApplyActivity(new SessionActivity(Idle) { Screen = Trust() });

        var card = Assert.IsType<ChatMenuItem>(chat.MenuCard);
        Assert.False(chat.TerminalQuestion);
        Assert.True(card.Options[0].IsFocused);

        card.Options[1].Command.Execute(null);
        Assert.Equal([(TerminalKeys.Down, false)], console.Sent);
        Assert.False(card.IsIdle);

        chat.ApplyActivity(new SessionActivity(Idle) { Screen = Trust(1) });
        Assert.Same(card, chat.MenuCard);
        Assert.True(card.Options[1].IsFocused);
        Assert.Equal((TerminalKeys.Down, false), console.Sent[0]);
        Assert.Equal(("", true), console.Sent[^1]);

        chat.ApplyActivity(new SessionActivity(Idle) { Screen = TerminalScreen.Blank });
        Assert.Null(chat.MenuCard);
    }

    [Fact]
    public void A_typed_free_answer_takes_the_highlight_from_the_pointer()
    {
        var card = new ChatMenuItem(new TerminalMenu("", "OK\nReprendre\nType something.", 0), (_, _) => { }, _ => { }, () => { }, () => { });
        Assert.Equal([true, false, false], card.Options.Select(option => option.IsFocused));

        card.Options[2].Text = "attention";
        Assert.Equal([false, false, true], card.Options.Select(option => option.IsFocused));

        card.Focus(1);
        Assert.Equal([false, false, true], card.Options.Select(option => option.IsFocused));

        card.Options[2].Text = " ";
        Assert.Equal([false, true, false], card.Options.Select(option => option.IsFocused));
    }

    /// <summary>Question de Claude Code lue à l'écran, pointeur sur <paramref name="focused"/>, choix 3 à saisie libre.</summary>
    private static TerminalScreen Question(int focused, string third = "Type something.") => TerminalScreen.Read([
        new(Rule), new(" Que faire ?"), new(""), new((focused == 0 ? "❯" : " ") + " 1. Comme Projet A"), new((focused == 1 ? "❯" : " ") + " 2. Garder"),
        new((focused == 2 ? "❯" : " ") + " 3. " + third), new(""), new("Enter to select · ↑/↓ to navigate · Esc to cancel")]);

    [Fact]
    public void The_free_answer_choice_is_typed_then_confirmed()
    {
        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder(), clock: new ChatViewModelTests.TestClock(Start));
        chat.ApplyActivity(new SessionActivity(Idle) { Screen = Question(0) });
        var card = chat.MenuCard!;
        var free = card.Options[2];
        Assert.True(free.IsTextEntry);
        Assert.False(card.Options[0].IsTextEntry);

        // Vide : rien ne part, la carte reste ouverte.
        free.Command.Execute(null);
        Assert.Empty(console.Sent);
        Assert.True(card.IsIdle);

        free.Text = "Tout comme Projet A";
        free.Command.Execute(null);
        Assert.Equal([(TerminalKeys.Down, false)], console.Sent);
        chat.ApplyActivity(new SessionActivity(Idle) { Screen = Question(1) });
        chat.ApplyActivity(new SessionActivity(Idle) { Screen = Question(2) });
        Assert.Equal(("Tout comme Projet A", false), console.Sent[^1]);
        chat.ApplyActivity(new SessionActivity(Idle) { Screen = Question(2, "Tout comme Projet A") });
        Assert.Equal(("", true), console.Sent[^1]);
        Assert.False(chat.IsTerminalShown);
    }

    [Fact]
    public void Unreadable_menus_keep_the_banner()
    {
        var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder(), clock: new ChatViewModelTests.TestClock(Start));

        chat.ApplyActivity(new SessionActivity(Idle) { Screen = new TerminalScreen(Menu: true) });

        Assert.Null(chat.MenuCard);
        Assert.True(chat.TerminalQuestion);
    }

    [Fact]
    public void Another_menu_before_confirming_leaves_it_to_the_terminal()
    {
        var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder(), clock: new ChatViewModelTests.TestClock(Start));
        chat.ApplyActivity(new SessionActivity(Idle) { Screen = Trust() });
        chat.MenuCard!.Options[1].Command.Execute(null);

        var other = TerminalScreen.Read([new("❯ 1. Oui"), new("  2. Non"), new(""), new("Enter to select · Esc to cancel")]);
        chat.ApplyActivity(new SessionActivity(Idle) { Screen = other });

        Assert.True(chat.IsTerminalShown);
    }

    /// <summary>
    /// Serveurs MCP du dossier à autoriser : cases sans numéro, bouton "Enable selected" sous elles ; pointeur sur
    /// <paramref name="focused"/> (2 : le bouton), cases cochées selon <paramref name="checks"/>.
    /// </summary>
    private static TerminalScreen Servers(int focused, bool alpha = true, bool beta = true)
    {
        static string Box(bool check) => check ? "[✔]" : "[ ]";
        return TerminalScreen.Read([new(Rule), new(" 2 new MCP servers found in this project"), new(" Select any you wish to enable."), new(""),
            new((focused == 0 ? " ❯ " : "   ") + Box(alpha) + " alpha"), new((focused == 1 ? " ❯ " : "   ") + Box(beta) + " beta"),
            new((focused == 2 ? " ❯" : "  ") + "    Enable selected"), new(""), new(" Space to select · Esc to reject all")]);
    }

    [Fact]
    public void Checkboxes_with_a_submit_button_are_read()
    {
        var menu = Servers(0, beta: false).Choices!;

        Assert.Equal(["alpha", "beta"], menu.OptionList);
        Assert.Equal([true, false], menu.CheckList);
        Assert.Equal(("Enable selected", 0), (menu.Submit, menu.Focused));
        Assert.Equal("2 new MCP servers found in this project\nSelect any you wish to enable.", menu.Text);
        var onSubmit = Servers(2).Choices!;
        Assert.Equal(2, onSubmit.Focused);
        Assert.Equal([true, true], onSubmit.CheckList);
        Assert.True(onSubmit.SameAs(menu));
    }

    [Fact]
    public void Checkboxes_are_set_in_the_card_then_given_to_the_terminal()
    {
        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder(), clock: new ChatViewModelTests.TestClock(Start));
        chat.ApplyActivity(new SessionActivity(Idle) { Screen = Servers(0) });
        var card = Assert.IsType<ChatMenuItem>(chat.MenuCard);
        Assert.True(card.IsMultiSelect);

        // Le clic coche ou décoche dans la carte, rien ne part.
        card.Options[1].Command.Execute(null);
        Assert.Equal([true, false], card.Options.Select(option => option.IsChecked));
        Assert.Empty(console.Sent);

        card.ValidateCommand.Execute(null);
        Assert.Equal([(TerminalKeys.Down, false)], console.Sent);
        chat.ApplyActivity(new SessionActivity(Idle) { Screen = Servers(1) });
        Assert.Equal((" ", false), console.Sent[^1]);
        chat.ApplyActivity(new SessionActivity(Idle) { Screen = Servers(1, beta: false) });
        Assert.Equal((TerminalKeys.Down, false), console.Sent[^1]);
        chat.ApplyActivity(new SessionActivity(Idle) { Screen = Servers(2, beta: false) });
        Assert.Same(card, chat.MenuCard);
        Assert.Equal(("", true), console.Sent[^1]);
        Assert.Equal(4, console.Sent.Count);
        Assert.False(chat.IsTerminalShown);
    }
}
