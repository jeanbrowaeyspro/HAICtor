using HAICtor.Core.Markdown;

namespace HAICtor.Tests;

public sealed class ShellCodeTests
{
    [Theory]
    [InlineData("", "git status")]
    [InlineData("bash", "ls")]
    [InlineData("PowerShell", "Get-ChildItem")]
    [InlineData("cmd", "dir")]
    [InlineData("text", "! gh auth status")]
    public void IsRunnable_ShellBlocks(string language, string code) => Assert.True(ShellCode.IsRunnable(language, code));

    [Theory]
    [InlineData("csharp", "var a = 1;")]
    [InlineData("json", "{}")]
    [InlineData("", "  ")]
    public void IsRunnable_OtherBlocks(string language, string code) => Assert.False(ShellCode.IsRunnable(language, code));

    [Fact]
    public void Command_RemovesBangPrefix() =>
        Assert.Equal("gh secret set A -R b/c\ngit status", ShellCode.Command("! gh secret set A -R b/c\n!git status\n"));

    [Fact]
    public void Command_KeepsPlainCommand() =>
        Assert.Equal("Write-Host \"a!\"", ShellCode.Command("Write-Host \"a!\""));
}
