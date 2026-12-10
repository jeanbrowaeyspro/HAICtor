using HAICtor.Core.Activity;
using Xunit;

namespace HAICtor.Tests;

public class StartupScreenTests
{
    private static readonly TerminalScreen Unknown = new();
    private static readonly TerminalScreen Input = new(InputBox: true);

    [Fact]
    public void Unknown_screen_with_text_becomes_a_question_until_the_input_returns()
    {
        var startup = new StartupScreen();
        Assert.False(startup.Apply(Unknown).Setup);
        Assert.True(startup.Expire(Unknown, hasText: true));
        Assert.True(startup.Apply(Unknown).Setup);
        // Réponse donnée dans le terminal : la saisie revient, le filet ne joue plus.
        Assert.False(startup.Apply(Input).Setup);
        Assert.False(startup.Apply(Unknown).Setup);
        Assert.False(startup.Expire(Unknown, hasText: true));
    }

    [Fact]
    public void Readable_blank_or_already_seen_screens_are_left_alone()
    {
        Assert.False(new StartupScreen().Expire(Unknown, hasText: false));
        Assert.False(new StartupScreen().Expire(Input, hasText: true));
        Assert.False(new StartupScreen().Expire(new TerminalScreen(Menu: true), hasText: true));
        Assert.False(new StartupScreen().Expire(new TerminalScreen { Setup = true }, hasText: true));
        var seen = new StartupScreen();
        seen.Apply(Input);
        Assert.False(seen.Expire(Unknown, hasText: true));
    }
}
