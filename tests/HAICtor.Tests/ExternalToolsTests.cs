using HAICtor.Core.Prerequisites;

namespace HAICtor.Tests;

public class ExternalToolsTests
{
    private static readonly string LocalBin = Environment.ExpandEnvironmentVariables(@"%USERPROFILE%\.local\bin");

    private static ExternalTools Tools(string path, Func<string, bool> exists, List<string> added) =>
        new(new FakeProcessRunner(_ => (0, "")), new ExecutableLocator(() => path, exists), added.Add);

    [Fact]
    public void ClaudeInPath_PathUnchanged()
    {
        var added = new List<string>();
        var tools = Tools(@"C:\bin", file => file == @"C:\bin\claude.exe", added);

        Assert.Equal(@"C:\bin\claude.exe", tools.Claude);
        Assert.Empty(added);
    }

    [Fact]
    public void ClaudeOutsidePath_DirectoryAddedToPath()
    {
        var added = new List<string>();
        var expected = Path.Combine(LocalBin, "claude.exe");
        var tools = Tools(@"C:\bin", file => file == expected, added);

        Assert.Equal(expected, tools.Claude);
        Assert.Equal([LocalBin], added);
    }

    [Fact]
    public void ClaudeMissing_PathUnchanged()
    {
        var added = new List<string>();
        var tools = Tools(@"C:\bin", _ => false, added);

        Assert.Null(tools.Claude);
        Assert.Empty(added);
    }

    [Fact]
    public void AddToProcessPath_AddsOnce()
    {
        var original = Environment.GetEnvironmentVariable("PATH");
        var directory = Path.Combine(Path.GetTempPath(), "haictor-path-" + Guid.NewGuid().ToString("N"));
        try
        {
            ExternalTools.AddToProcessPath(directory);
            ExternalTools.AddToProcessPath(directory + @"\");

            var entries = Environment.GetEnvironmentVariable("PATH")!.Split(';');
            Assert.Single(entries, entry => entry.TrimEnd('\\').Equals(directory, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(directory, entries[^1]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", original);
        }
    }
}
