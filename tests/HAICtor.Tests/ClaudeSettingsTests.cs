using HAICtor.Core.ClaudeCode;

namespace HAICtor.Tests;

public sealed class ClaudeSettingsTests
{
    [Fact]
    public void Auto_compact_window_comes_from_the_most_specific_file()
    {
        using var temp = new TempDirectory();
        var config = Path.Combine(temp.Path, "config");
        var project = Path.Combine(temp.Path, "project");
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(Path.Combine(project, ".claude"));

        Assert.Null(ClaudeSettings.AutoCompactWindows(config, project).For("claude-opus-5-5"));

        File.WriteAllText(Path.Combine(config, "settings.json"), """{ "autoCompactWindow": 200000, }""");
        Assert.Equal(200_000, ClaudeSettings.AutoCompactWindows(config, project).For(null));
        Assert.Equal(200_000, ClaudeSettings.AutoCompactWindows(config, null).For("claude-opus-5-5"));

        File.WriteAllText(Path.Combine(project, ".claude", "settings.local.json"), """{ "autoCompactWindow": 300000 }""");
        Assert.Equal(300_000, ClaudeSettings.AutoCompactWindows(config, project).For(null));

        File.WriteAllText(Path.Combine(project, ".claude", "settings.local.json"), """{ "autoCompactWindow": "x" }""");
        Assert.Equal(200_000, ClaudeSettings.AutoCompactWindows(config, project).For(null));
    }

    [Fact]
    public void Auto_compact_window_of_the_model_wins_over_the_general_one()
    {
        using var temp = new TempDirectory();
        var config = Path.Combine(temp.Path, "config");
        var project = Path.Combine(temp.Path, "project");
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(Path.Combine(project, ".claude"));
        File.WriteAllText(Path.Combine(config, "settings.json"), """
            { "autoCompactWindow": 500000,
              "modelSettings": { "claude-opus-5-5": { "effortLevel": "medium", "autoCompactWindow": 200000 },
                                 "claude-sonnet-5-5": { "autoCompactWindow": 150000 } } }
            """);
        File.WriteAllText(Path.Combine(project, ".claude", "settings.json"), """
            { "modelSettings": { "claude-sonnet-5-5": { "autoCompactWindow": 250000 } } }
            """);

        var windows = ClaudeSettings.AutoCompactWindows(config, project);
        Assert.Equal(200_000, windows.For("claude-opus-5-5"));
        Assert.Equal(200_000, windows.For("claude-opus-5-5[1m]"));
        Assert.Equal(250_000, windows.For("claude-sonnet-5-5"));
        Assert.Equal(500_000, windows.For("claude-haiku-5-5"));
        Assert.Equal(500_000, windows.For(null));
    }
}
