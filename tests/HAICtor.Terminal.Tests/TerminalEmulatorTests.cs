using HAICtor.Terminal.Emulation;

namespace HAICtor.Terminal.Tests;

public class TerminalEmulatorTests
{
    private static string Row(TerminalEmulator emulator, int row)
        => emulator.GetText(new TerminalPosition(emulator.ScrollbackCount + row, 0), new TerminalPosition(emulator.ScrollbackCount + row, emulator.Columns - 1));

    [Fact]
    public void PrintWrapsAndJoinsWrappedLines()
    {
        var emulator = new TerminalEmulator(5, 3);
        emulator.Feed("abcdefg\r\nxy");

        Assert.Equal("abcde", Row(emulator, 0));
        Assert.Equal("fg", Row(emulator, 1));
        Assert.Equal("xy", Row(emulator, 2));
        Assert.Equal("abcdefg" + Environment.NewLine + "xy", emulator.GetText(new TerminalPosition(0, 0), new TerminalPosition(2, 4)));
        Assert.Equal((2, 2), (emulator.CursorColumn, emulator.CursorRow));
    }

    [Fact]
    public void CursorPositionAndErase()
    {
        var emulator = new TerminalEmulator(10, 3);
        emulator.Feed("0123456789\e[2;3Hab\e[1;5H\e[K\e[3;1Hzzz\e[1K");

        Assert.Equal("0123", Row(emulator, 0));
        Assert.Equal("  ab", Row(emulator, 1));
        Assert.Equal(string.Empty, Row(emulator, 2));
    }

    [Fact]
    public void GraphicRenditionSupportsIndexedAndRgbColors()
    {
        var emulator = new TerminalEmulator(10, 2);
        emulator.Feed("\e[1;31mA\e[38;5;200;48;2;1;2;3mB\e[38:2::10:20:30mC\e[0;4mD");
        var line = emulator.GetLine(0);

        Assert.Equal(TerminalColor.FromIndex(1), line[0].Foreground);
        Assert.True((line[0].Flags & CellFlags.Bold) != 0);
        Assert.Equal(TerminalColor.FromIndex(200), line[1].Foreground);
        Assert.Equal(TerminalColor.FromRgb(1, 2, 3), line[1].Background);
        Assert.Equal(TerminalColor.FromRgb(10, 20, 30), line[2].Foreground);
        Assert.Equal(TerminalColor.Default, line[3].Foreground);
        Assert.Equal(CellFlags.Underline, line[3].Flags);
    }

    [Fact]
    public void LinesScrolledOffGoToScrollbackButNotFromRegion()
    {
        var emulator = new TerminalEmulator(5, 3, scrollbackLines: 2);
        emulator.Feed("1\r\n2\r\n3\r\n4\r\n5\r\n6");

        Assert.Equal(2, emulator.ScrollbackCount);
        Assert.Equal(1, emulator.DroppedLineCount);
        Assert.Equal("2", Row(emulator, -2));
        Assert.Equal("4", Row(emulator, 0));

        emulator.Feed("\e[2;3r\e[3;1H\nX");
        Assert.Equal(2, emulator.ScrollbackCount);
        Assert.Equal("4", Row(emulator, 0));
        Assert.Equal("6", Row(emulator, 1));
        Assert.Equal("X", Row(emulator, 2));
    }

    [Fact]
    public void AlternateScreenKeepsMainScreen()
    {
        var emulator = new TerminalEmulator(10, 3);
        emulator.Feed("main\e[?1049h\e[2;2Halt");

        Assert.True(emulator.IsAlternateScreen);
        Assert.Equal(" alt", Row(emulator, 1));

        emulator.Feed("\e[?1049l");
        Assert.False(emulator.IsAlternateScreen);
        Assert.Equal("main", Row(emulator, 0));
        Assert.Equal((4, 0), (emulator.CursorColumn, emulator.CursorRow));
    }

    [Fact]
    public void ReportsStatusTitleAndModes()
    {
        var emulator = new TerminalEmulator(10, 3);
        var responses = new List<string>();
        // Réponses levées hors du verrou : l'abonné peut écrire dans le tuyau sans bloquer le rendu.
        emulator.Response += text => responses.Add(Monitor.IsEntered(emulator.SyncRoot) ? "sous verrou" : text);
        emulator.Feed("ab\e[6n\e[c\e]0;Titre\a\e[?2004h\e[?1h\e[?25l");

        Assert.Equal(["\e[1;3R", "\e[?1;2c"], responses);
        Assert.Equal("Titre", emulator.Title);
        Assert.True(emulator.BracketedPaste);
        Assert.True(emulator.ApplicationCursorKeys);
        Assert.False(emulator.CursorVisible);
    }

    [Fact]
    public void WideCharactersTakeTwoColumns()
    {
        var emulator = new TerminalEmulator(4, 2);
        emulator.Feed("a漢b😀");

        Assert.Equal("a漢b", Row(emulator, 0));
        Assert.Equal("😀", Row(emulator, 1));
        Assert.True((emulator.GetLine(0)[2].Flags & CellFlags.WideContinuation) != 0);
    }

    [Fact]
    public void ResizeKeepsCursorLineVisible()
    {
        var emulator = new TerminalEmulator(10, 4);
        emulator.Feed("1\r\n2\r\n3\r\n4");
        emulator.Resize(5, 2);

        Assert.Equal(2, emulator.ScrollbackCount);
        Assert.Equal("3", Row(emulator, 0));
        Assert.Equal("4", Row(emulator, 1));
        Assert.Equal(1, emulator.CursorRow);
    }

    [Fact]
    public void ResizeOnAlternateScreenKeepsCursorOnItsLine()
    {
        var emulator = new TerminalEmulator(10, 4);
        emulator.Feed("\e[?1049h1\r\n2\r\n3\r\n4");
        emulator.Resize(5, 2);

        Assert.Equal("3", Row(emulator, 0));
        Assert.Equal("4", Row(emulator, 1));
        Assert.Equal((1, 1), (emulator.CursorColumn, emulator.CursorRow));
    }

    [Fact]
    public void ResetReturnsToMainScreenAndForgetsModesAndSavedCursor()
    {
        var emulator = new TerminalEmulator(10, 3);
        var pasteChanges = 0;
        emulator.BracketedPasteChanged += () => pasteChanges++;
        emulator.Feed("\e[?2004h\e[3;5H\e7\e[?1049h");

        emulator.Feed("\ec\e[2;2H\e8");

        Assert.False(emulator.IsAlternateScreen);
        Assert.False(emulator.BracketedPaste);
        Assert.Equal(2, pasteChanges);
        Assert.Equal((0, 0), (emulator.CursorColumn, emulator.CursorRow));
    }
}
