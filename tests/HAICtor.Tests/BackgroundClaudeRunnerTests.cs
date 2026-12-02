using System.Diagnostics;
using HAICtor.Core.Compaction;
using HAICtor.Sessions;
using HAICtor.Terminal.Processes;

namespace HAICtor.Tests;

/// <summary>Lancement invisible placé dans un Job Object, essayé avec un ping inoffensif : le vrai Claude Code n'est jamais lancé.</summary>
public sealed class BackgroundClaudeRunnerTests
{
    private static readonly BackgroundClaudeRequest Ping = new(
        ["/d", "/c", Path.Combine(Environment.SystemDirectory, "PING.EXE"), "-n", "30", "127.0.0.1"],
        Environment.SystemDirectory,
        new Dictionary<string, string>(),
        TimeSpan.FromMinutes(1));

    private JobObject? _job;

    private BackgroundClaudeRunner CreateRunner() =>
        new(() => Path.Combine(Environment.SystemDirectory, "cmd.exe"), () => _job = new JobObject());

    /// <summary>Attend que l'interpréteur et le ping soient tous deux dans le job, et les ouvre.</summary>
    private List<Process> WaitForProcesses()
    {
        var watch = Stopwatch.StartNew();
        while (_job is null || _job.GetProcessIds().Count < 2)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "Les processus ne sont pas apparus dans le job.");
            Thread.Sleep(20);
        }
        return _job.GetProcessIds().Select(Process.GetProcessById).ToList();
    }

    private static void AssertAllExited(List<Process> processes)
    {
        foreach (var process in processes)
        {
            using (process)
                Assert.True(process.WaitForExit(5000), $"Le processus {process.Id} tourne encore.");
        }
    }

    [Fact]
    public async Task Runs_without_window_in_the_session_folder_with_its_variables()
    {
        using var temp = new TempDirectory();
        var request = new BackgroundClaudeRequest(["/c", "cd & echo %HAICTOR_ESSAI%"], temp.Path,
            new Dictionary<string, string> { ["HAICTOR_ESSAI"] = "variable de session" }, TimeSpan.FromSeconds(30));

        var result = await CreateRunner().RunAsync(request, CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([temp.Path, "variable de session"], result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));

        var missing = await new BackgroundClaudeRunner(() => null).RunAsync(request, CancellationToken.None);
        Assert.Equal("Claude Code was not found.", missing.Error);
    }

    [Fact]
    public async Task Script_receives_its_arguments_intact_and_the_request_on_standard_input()
    {
        using var temp = new TempDirectory();
        var script = Path.Combine(temp.Path, "claude essai.cmd");
        File.WriteAllText(script, "@echo off\r\necho([%*]\r\nfindstr \"^\"\r\n");
        var request = new BackgroundClaudeRequest(["-p", "a&b|c", "100%PATH%", "dit \"oui\"", ""], temp.Path,
            new Dictionary<string, string>(), TimeSpan.FromSeconds(30), "Ligne \"1\" & 50%\n\nLigne 2 | fin");

        var result = await new BackgroundClaudeRunner(() => script).RunAsync(request, CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["[-p \"a&b|c\" \"100%PATH%\" \"dit \"\"oui\"\"\" \"\"]", "Ligne \"1\" & 50%", "", "Ligne 2 | fin"],
            result.Output.Split('\n').Select(l => l.TrimEnd('\r')).SkipLast(1));
    }

    [Fact]
    public async Task Closing_the_job_kills_the_whole_process_tree()
    {
        var run = CreateRunner().RunAsync(Ping, CancellationToken.None);
        var processes = WaitForProcesses();

        _job!.Dispose();

        AssertAllExited(processes);
        await run.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Cancelling_kills_the_whole_process_tree()
    {
        using var cancellation = new CancellationTokenSource();
        var run = CreateRunner().RunAsync(Ping, cancellation.Token);
        var processes = WaitForProcesses();

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(10)));
        AssertAllExited(processes);
    }
}
