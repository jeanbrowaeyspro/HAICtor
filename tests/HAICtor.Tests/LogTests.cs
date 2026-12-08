using System.Text.RegularExpressions;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Storage;

namespace HAICtor.Tests;

public sealed class LogTests
{
    /// <summary>Texte du journal du jour écrit pendant <paramref name="action"/>, dans un dossier temporaire.</summary>
    private static string Capture(TempDirectory temp, Action action)
    {
        var log = new Log(temp.Path);
        Log.Current = log;
        try
        {
            action();
        }
        finally
        {
            Log.Current = null;
            log.Dispose();
        }
        return File.ReadAllText(Path.Combine(temp.Path, $"haictor-{DateTime.Now:yyyyMMdd}.log"));
    }

    [Fact]
    public void Log_WritesTimestampedLinesAndPhasesAndPurgesOldFiles()
    {
        using var temp = new TempDirectory();
        var old = Path.Combine(temp.Path, "haictor-20000101.log");
        File.WriteAllText(old, "");
        File.SetLastWriteTime(old, DateTime.Now.AddDays(-Log.DefaultRetentionDays - 1));

        var text = Capture(temp, () =>
        {
            using (Log.Time("Phase"))
                Log.Error("Échec", new InvalidOperationException("détail"));
        });

        Assert.Matches(new Regex(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} INFO    \[\d+\] LogTests\.Log_WritesTimestampedLinesAndPhasesAndPurgesOldFiles : Phase : début", RegexOptions.Multiline), text);
        Assert.Contains("ERROR   ", text);
        Assert.Contains("System.InvalidOperationException: détail", text);
        Assert.Matches(@"Phase : fin \(\d+ ms\)", text);
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void PolledFileMonitor_ReadFailure_IsLoggedNotThrown()
    {
        using var temp = new TempDirectory();
        using var monitor = new FailingMonitor();

        var text = Capture(temp, monitor.Refresh);

        Assert.Contains("Lecture en échec (FailingMonitor)", text);
    }

    [Fact]
    public void Forget_FailureIsLoggedAtOnce_CancellationIsNot()
    {
        using var temp = new TempDirectory();

        var text = Capture(temp, () =>
        {
            Task.FromException(new InvalidOperationException("échec de fond")).Forget();
            Task.FromCanceled(new CancellationToken(canceled: true)).Forget();
        });

        Assert.Contains("LogTests.Forget_FailureIsLoggedAtOnce_CancellationIsNot : Tâche de fond en échec", text);
        Assert.Contains("System.InvalidOperationException: échec de fond", text);
        Assert.DoesNotContain("TaskCanceledException", text);
    }

    private sealed class FailingMonitor() : PolledFileMonitor(Timeout.InfiniteTimeSpan)
    {
        protected override (string Folder, string Filter)? Target() => null;

        protected override void Read() => throw new InvalidDataException("illisible");
    }
}
