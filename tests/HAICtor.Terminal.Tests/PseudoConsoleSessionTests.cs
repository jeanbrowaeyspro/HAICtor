using System.Diagnostics;
using System.Text;
using HAICtor.Terminal.Processes;

namespace HAICtor.Terminal.Tests;

public sealed class PseudoConsoleSessionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static (string Output, int ExitCode) RunToEnd(TerminalLaunchSpec spec, string? input = null)
    {
        var output = new StringBuilder();
        var exited = new TaskCompletionSource<int>();
        using var session = new PseudoConsoleSession(spec);
        session.OutputReceived += text =>
        {
            lock (output)
            {
                output.Append(text);
            }
        };
        session.Exited += (_, code) => exited.TrySetResult(code);
        session.Start(200, 30);
        if (input is not null)
        {
            session.Write(input);
        }

        Assert.True(exited.Task.Wait(Timeout), "La session ne s'est pas terminée.");
        lock (output)
        {
            return (output.ToString(), exited.Task.Result);
        }
    }

    [Fact]
    public void Output_and_exit_code_are_reported()
    {
        var (output, exitCode) = RunToEnd(new TerminalLaunchSpec("cmd.exe", ["/c", "echo HAICTOR_OK& exit 3"]));

        Assert.Contains("HAICTOR_OK", output);
        Assert.Equal(3, exitCode);
    }

    [Fact]
    public void Working_directory_and_environment_are_applied()
    {
        var directory = Directory.CreateTempSubdirectory("haictor_terminal_").FullName;
        try
        {
            var spec = new TerminalLaunchSpec(
                "cmd",
                ["/c", "echo %HAICTOR_TEST_VAR%& cd"],
                directory,
                new Dictionary<string, string?> { ["HAICTOR_TEST_VAR"] = "valeur42" });

            var (output, _) = RunToEnd(spec);

            Assert.Contains("valeur42", output);
            Assert.Contains(Path.GetFileName(directory), output);
        }
        finally
        {
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void Missing_working_directory_is_named_in_the_error()
    {
        var missing = Path.Combine(Path.GetTempPath(), "haictor_absent_" + Guid.NewGuid().ToString("N"));
        using var session = new PseudoConsoleSession(new TerminalLaunchSpec("cmd.exe", ["/c", "exit"], missing));

        var error = Assert.Throws<DirectoryNotFoundException>(() => session.Start(80, 25));

        Assert.Contains(missing, error.Message);
        Assert.False(session.IsRunning);
    }

    [Fact]
    public void Launch_error_gives_the_windows_cause()
    {
        using var session = new PseudoConsoleSession(new TerminalLaunchSpec(@"C:\haictor_absent\absent.exe", []));

        var error = Assert.Throws<System.ComponentModel.Win32Exception>(() => session.Start(80, 25));

        Assert.Contains(new System.ComponentModel.Win32Exception(error.NativeErrorCode).Message, error.Message);
    }

    [Fact]
    public void Input_is_received_by_the_process()
    {
        var (output, _) = RunToEnd(new TerminalLaunchSpec("cmd.exe", ["/v:on", "/c", "set /p V=& echo [!V!]"]), "abc\r");

        Assert.Contains("[abc]", output);
    }

    [Fact]
    public void Closing_the_session_kills_child_processes()
    {
        var exited = new ManualResetEventSlim();
        var session = new PseudoConsoleSession(new TerminalLaunchSpec("cmd.exe", ["/c", "ping -n 30 127.0.0.1"]));
        session.Exited += (_, _) => exited.Set();
        session.Start(80, 25);

        var deadline = DateTime.UtcNow + Timeout;
        IReadOnlyList<int> ids;
        while ((ids = session.Job.GetProcessIds()).Count < 2 && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(50);
        }

        var memory = session.GetMemoryUsage();
        var child = Process.GetProcessById(ids.Single(id => id != session.ProcessId));

        session.Dispose();

        Assert.True(memory.ProcessCount >= 2);
        Assert.True(memory.PrivateBytes > 0);
        Assert.True(child.WaitForExit(5000), "Le processus enfant tourne encore.");
        Assert.True(exited.Wait(Timeout));
        Assert.False(session.IsRunning);
    }

    [Fact]
    public void Trimming_memory_empties_the_working_set_of_every_process()
    {
        using var session = new PseudoConsoleSession(new TerminalLaunchSpec("cmd.exe", ["/c", "ping -n 30 127.0.0.1"]));
        session.Start(80, 25);

        var deadline = DateTime.UtcNow + Timeout;
        while (session.Job.GetProcessIds().Count < 2 && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(50);
        }

        var before = session.GetMemoryUsage();
        var trimmed = session.TrimMemory();
        var after = session.GetMemoryUsage();

        Assert.Equal(before.ProcessCount, trimmed);
        Assert.True(after.WorkingSetBytes < before.WorkingSetBytes);
    }

    [Fact]
    public void Closing_the_job_kills_its_processes()
    {
        var job = new JobObject();
        using var process = Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        job.AddProcess(process);
        Assert.Contains(process.Id, job.GetProcessIds());

        job.Dispose();

        Assert.True(process.WaitForExit(5000), "Le processus tourne encore après la fermeture du job.");
    }
}
