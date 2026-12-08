using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;

namespace HAICtor.Tests;

/// <summary>Reprise des dossiers d'avant le renommage en HAICtor, sur des dossiers temporaires.</summary>
public sealed class LegacyDataMigrationTests
{
    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void Moves_folders_renames_logs_and_reattaches_group_history()
    {
        using var temp = new TempDirectory();
        var legacyData = Path.Combine(temp.Path, "Roaming", "HAIC");
        var legacyLocal = Path.Combine(temp.Path, "Local", "HAIC");
        var paths = new AppPaths(Path.Combine(temp.Path, "Roaming", "HAICtor"), Path.Combine(temp.Path, "Local", "HAICtor"));
        var projects = Path.Combine(temp.Path, "claude", "projects");
        var group = Guid.NewGuid().ToString();
        Write(Path.Combine(legacyData, "settings.json"), "{}");
        Write(Path.Combine(legacyLocal, "logs", "haic-20261201.log"), "journal");
        Write(Path.Combine(legacyLocal, "Echanges", "Sessions", "haic.vivant"), "");
        Write(Path.Combine(legacyLocal, "Groupes", group, "CLAUDE.md"), "groupe");
        var legacyHistory = Path.Combine(projects, TranscriptLocator.EncodeFolder(Path.Combine(legacyLocal, "Groupes", group)));
        Write(Path.Combine(legacyHistory, "session.jsonl"), "{}");
        Write(Path.Combine(projects, "C--autre-projet", "session.jsonl"), "{}");

        Assert.True(LegacyDataMigration.Run(legacyData, legacyLocal, paths, [projects]));

        Assert.False(Directory.Exists(legacyData));
        Assert.False(Directory.Exists(legacyLocal));
        Assert.True(File.Exists(paths.SettingsFile));
        Assert.Equal("journal", File.ReadAllText(Path.Combine(paths.LogsDirectory, "haictor-20261201.log")));
        Assert.False(File.Exists(Path.Combine(paths.SessionRequestsDirectory, "haic.vivant")));
        var groupFolder = paths.GroupSessionsDirectory(Guid.Parse(group));
        Assert.Equal("groupe", File.ReadAllText(Path.Combine(groupFolder, "CLAUDE.md")));
        Assert.False(Directory.Exists(legacyHistory));
        Assert.True(File.Exists(Path.Combine(projects, TranscriptLocator.EncodeFolder(groupFolder), "session.jsonl")));
        Assert.True(Directory.Exists(Path.Combine(projects, "C--autre-projet")));

        Assert.False(LegacyDataMigration.Run(legacyData, legacyLocal, paths, [projects]));
    }

    [Fact]
    public void Locked_file_stays_for_next_start_and_new_files_win()
    {
        using var temp = new TempDirectory();
        var legacyData = Path.Combine(temp.Path, "Roaming", "HAIC");
        var legacyLocal = Path.Combine(temp.Path, "Local", "HAIC");
        var paths = new AppPaths(Path.Combine(temp.Path, "Roaming", "HAICtor"), Path.Combine(temp.Path, "Local", "HAICtor"));
        Write(Path.Combine(legacyData, "settings.json"), "ancien");
        Write(paths.SettingsFile, "nouveau");
        Write(Path.Combine(legacyLocal, "stats.db"), "base");
        Write(Path.Combine(legacyLocal, "attachments", "image.png"), "image");

        using (new FileStream(Path.Combine(legacyLocal, "stats.db"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.True(LegacyDataMigration.Run(legacyData, legacyLocal, paths, []));

        Assert.Equal("nouveau", File.ReadAllText(paths.SettingsFile));
        Assert.False(Directory.Exists(legacyData));
        Assert.True(File.Exists(Path.Combine(paths.PastedImagesDirectory, "image.png")));
        Assert.True(File.Exists(Path.Combine(legacyLocal, "stats.db")));

        Assert.True(LegacyDataMigration.Run(legacyData, legacyLocal, paths, []));
        Assert.Equal("base", File.ReadAllText(paths.StatsDatabaseFile));
        Assert.False(Directory.Exists(legacyLocal));
    }
}
