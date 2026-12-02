using System.Text;
using HAICtor.Core.Relay;
using HAICtor.Core.Storage;

namespace HAICtor.Tests;

public sealed class RelayCleanerTests
{
    private static readonly DateTime Old = DateTime.UtcNow.AddDays(-1);

    /// <summary>Dossier de session avec ses fichiers, daté de la veille (session arrêtée).</summary>
    private static string Folder(string root, Guid id, string events = "{}\n", DateTime? written = null)
    {
        var folder = Path.Combine(root, RelayFiles.Key(id));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, RelayFiles.EventsFileName), events);
        File.WriteAllText(Path.Combine(folder, RelayFiles.StatusFileName), "{}");
        foreach (var file in Directory.EnumerateFiles(folder))
            File.SetLastWriteTimeUtc(file, written ?? Old);
        return folder;
    }

    [Fact]
    public void CleanUp_DeletesOrphansButNeverRunningRecentOrForeignFolders()
    {
        using var temp = new TempDirectory();
        Guid known = Guid.NewGuid(), orphan = Guid.NewGuid(), running = Guid.NewGuid(), recent = Guid.NewGuid();
        var knownFolder = Folder(temp.Path, known);
        var orphanFolder = Folder(temp.Path, orphan);
        var runningFolder = Folder(temp.Path, running);
        var recentFolder = Folder(temp.Path, recent, written: DateTime.UtcNow);
        var foreign = Directory.CreateDirectory(Path.Combine(temp.Path, "autre")).FullName;

        var result = RelayCleaner.CleanUp(temp.Path, [known], id => id == running);

        Assert.Equal(new RelayCleanup(1, 0), result);
        Assert.False(Directory.Exists(orphanFolder));
        Assert.True(Directory.Exists(knownFolder));
        Assert.True(Directory.Exists(runningFolder));
        Assert.True(Directory.Exists(recentFolder));
        Assert.True(Directory.Exists(foreign));
    }

    [Fact]
    public void CleanUp_TrimsLargeEventsKeepingWholeLastLines()
    {
        using var temp = new TempDirectory();
        var id = Guid.NewGuid();
        var lines = Enumerable.Range(0, 100).Select(i => $"{{\"n\":{i:D3}}}").ToList();
        var folder = Folder(temp.Path, id, string.Join("\n", lines) + "\n");
        var events = Path.Combine(folder, RelayFiles.EventsFileName);
        var lineBytes = Encoding.UTF8.GetByteCount(lines[0]) + 1;

        var result = RelayCleaner.CleanUp(temp.Path, [id], _ => false, maxEventsBytes: 50 * lineBytes, keptEventsBytes: 10 * lineBytes + 3);

        Assert.Equal(new RelayCleanup(0, 1), result);
        Assert.Equal(lines[90..], File.ReadAllLines(events));
        Assert.Equal(new RelayCleanup(0, 0), RelayCleaner.CleanUp(temp.Path, [id], _ => false, maxEventsBytes: 50 * lineBytes));
    }

    [Fact]
    public void LockedFiles_AreLeftForNextTimeWithoutException()
    {
        using var temp = new TempDirectory();
        Guid orphan = Guid.NewGuid(), known = Guid.NewGuid();
        var orphanFolder = Folder(temp.Path, orphan);
        var knownFolder = Folder(temp.Path, known, new string('x', 100) + "\n" + new string('y', 100) + "\n");
        var knownEvents = Path.Combine(knownFolder, RelayFiles.EventsFileName);

        using (new FileStream(Path.Combine(orphanFolder, RelayFiles.StatusFileName), FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(knownEvents, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            Assert.Equal(new RelayCleanup(0, 0), RelayCleaner.CleanUp(temp.Path, [known], _ => false, maxEventsBytes: 10, keptEventsBytes: 10));
            Assert.False(RelayCleaner.DeleteSessionFolder(temp.Path, orphan));
        }

        Assert.Equal(202, new FileInfo(knownEvents).Length);
        Assert.True(RelayCleaner.DeleteSessionFolder(temp.Path, orphan));
        Assert.Equal(new RelayCleanup(0, 1), RelayCleaner.CleanUp(temp.Path, [known], _ => false, maxEventsBytes: 10, keptEventsBytes: 101));
        Assert.Equal(new string('y', 100) + "\n", File.ReadAllText(knownEvents));
    }

    [Fact]
    public void Store_DeletingASessionDeletesItsRelayFolder()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var store = new WorkspaceStore(paths);
        var project = store.AddProject(null, "Machine", @"C:\Travail\Machine");
        var environment = project.Environments.Single();
        var deleted = store.AddSession(project, environment, "Supprimée");
        var kept = store.AddSession(project, environment, "Gardée");
        var deletedFolder = Folder(paths.RelayDirectory, deleted.Id);
        var keptFolder = Folder(paths.RelayDirectory, kept.Id);

        store.Delete(deleted);

        Assert.False(Directory.Exists(deletedFolder));
        Assert.True(Directory.Exists(keptFolder));
    }

    [Fact]
    public void CleanUp_MissingRootDoesNothing()
    {
        using var temp = new TempDirectory();

        Assert.Equal(new RelayCleanup(0, 0), RelayCleaner.CleanUp(Path.Combine(temp.Path, "absent"), [], _ => false));
    }
}
