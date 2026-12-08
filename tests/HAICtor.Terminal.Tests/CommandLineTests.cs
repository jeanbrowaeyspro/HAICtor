using HAICtor.Terminal.Claude;
using HAICtor.Terminal.Processes;
using Shared = HAICtor.Core.Sync.CommandLine;

namespace HAICtor.Terminal.Tests;

public sealed class CommandLineTests
{
    [Theory]
    [InlineData("simple", "simple")]
    [InlineData("", "\"\"")]
    [InlineData("avec espace", "\"avec espace\"")]
    [InlineData("dit \"oui\"", "\"dit \\\"oui\\\"\"")]
    [InlineData(@"C:\dossier avec espace\", "\"C:\\dossier avec espace\\\\\"")]
    public void Quote_follows_windows_rules(string argument, string expected)
        => Assert.Equal(expected, Shared.Quote(argument));

    [Theory]
    [InlineData("simple", "simple")]
    [InlineData("", "\"\"")]
    [InlineData("a&b", "\"a&b\"")]
    [InlineData("dit \"oui\" | non", "\"dit \"\"oui\"\" | non\"")]
    [InlineData("100%PATH%", "\"100%%cd:~,%PATH%%cd:~,%\"")]
    [InlineData(@"C:\dossier (x86)\", @"""C:\dossier (x86)\\""")]
    public void Script_arguments_are_protected_from_the_command_interpreter(string argument, string expected)
        => Assert.Equal(expected, Shared.QuoteForScript(argument));

    [Fact]
    public void Script_arguments_refuse_line_breaks()
        => Assert.Throws<ArgumentException>(() => Shared.QuoteForScript("ligne 1\nligne 2"));

    [Fact]
    public void Scripts_found_in_path_run_through_the_command_interpreter()
    {
        var directory = Directory.CreateTempSubdirectory("haictor_terminal_").FullName;
        try
        {
            var script = Path.Combine(directory, "outil.cmd");
            File.WriteAllText(script, "@echo off");
            var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["PATH"] = directory,
                ["PATHEXT"] = ".EXE;.CMD",
                ["ComSpec"] = @"C:\Windows\system32\cmd.exe",
            };

            var line = CommandLine.Build(new TerminalLaunchSpec("outil", ["--resume", "a b"]), environment);

            Assert.Equal($"C:\\Windows\\system32\\cmd.exe /d /s /c \"\"{script}\" --resume \"a b\"\"", line);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void New_session_uses_remote_control_and_session_id()
    {
        var id = Guid.NewGuid();
        var builder = new ClaudeCommandBuilder
        {
            WorkingDirectory = @"D:\projet",
            RemoteControlName = "Projet",
            Environment = new Dictionary<string, string?> { ["MA_VARIABLE"] = "1" },
        };

        var spec = builder.NewSession(id);

        Assert.Equal("claude", spec.FileName);
        Assert.Equal(["--session-id", id.ToString(), "--remote-control", "Projet"], spec.Arguments);
        Assert.Equal(@"D:\projet", spec.WorkingDirectory);
        Assert.Equal("1", spec.Environment!["MA_VARIABLE"]);
    }

    [Fact]
    public void Terminal_is_declared_unicode_capable()
    {
        var spec = new ClaudeCommandBuilder { WorkingDirectory = @"D:\projet", RemoteControl = false }.NewSession();

        Assert.Equal("xterm-256color", spec.Environment!["TERM"]);
    }

    [Fact]
    public void Resume_without_remote_control()
    {
        var spec = new ClaudeCommandBuilder { WorkingDirectory = @"D:\projet", RemoteControl = false }.Resume("abc-123");

        Assert.Equal(["--resume", "abc-123"], spec.Arguments);
    }

    [Fact]
    public void Settings_are_passed_as_one_argument()
    {
        const string settings = @"C:\Users\un utilisateur\AppData\Local\HAICtor\claude-settings.json";
        var builder = new ClaudeCommandBuilder { WorkingDirectory = @"D:\projet", RemoteControl = false, Settings = settings };

        Assert.Equal(["--settings", settings], builder.NewSession().Arguments);
        Assert.Equal(["--resume", "abc-123", "--settings", settings], builder.Resume("abc-123").Arguments);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void No_settings_without_a_value(string? settings)
    {
        var spec = new ClaudeCommandBuilder { WorkingDirectory = @"D:\projet", RemoteControl = false, Settings = settings }.NewSession();

        Assert.Empty(spec.Arguments);
    }

    [Fact]
    public void Permission_mode_model_and_effort_are_passed_when_chosen()
    {
        var builder = new ClaudeCommandBuilder
        {
            WorkingDirectory = @"D:\projet",
            RemoteControl = false,
            PermissionMode = "acceptEdits",
            Model = "opus[1m]",
            Effort = "high",
        };

        var spec = builder.Resume("abc-123");

        Assert.Equal(["--resume", "abc-123", "--permission-mode", "acceptEdits", "--model", "opus[1m]", "--effort", "high"], spec.Arguments);
    }

    [Fact]
    public void Empty_choices_leave_claude_code_defaults()
    {
        var spec = new ClaudeCommandBuilder { WorkingDirectory = @"D:\projet", RemoteControl = false, Model = "", Effort = " " }.NewSession();

        Assert.Empty(spec.Arguments);
    }
}
