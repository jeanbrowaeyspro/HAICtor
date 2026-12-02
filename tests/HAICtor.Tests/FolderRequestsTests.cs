using HAICtor.Core.Requests;

namespace HAICtor.Tests;

public sealed class FolderRequestsTests
{
    [Theory]
    [InlineData(new[] { "--dossier", @"C:\Affaires\X" }, @"C:\Affaires\X")]
    [InlineData(new[] { "--DOSSIER", @"C:\Affaires\X" }, @"C:\Affaires\X")]
    [InlineData(new[] { "--dossier", "C:\"" }, @"C:\")]
    [InlineData(new[] { "--dossier" }, null)]
    [InlineData(new string[0], null)]
    public void FolderIn_ReadsTheOption(string[] args, string? expected) =>
        Assert.Equal(expected, FolderRequests.FolderIn(args));

    [Fact]
    public void Take_GivesPostedFoldersInOrderOnce()
    {
        using var temp = new TempDirectory();
        var requests = new FolderRequests(Path.Combine(temp.Path, "Dossiers"));
        Assert.Empty(requests.Take());
        requests.Post(@"C:\A");
        requests.Post(@"C:\B");
        Assert.Equal([@"C:\A", @"C:\B"], requests.Take());
        Assert.Empty(requests.Take());
    }

    [Fact]
    public void Take_DropsOldRequests()
    {
        using var temp = new TempDirectory();
        var requests = new FolderRequests(temp.Path);
        requests.Post(@"C:\A");
        var file = Directory.GetFiles(temp.Path).Single();
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow - FolderRequests.MaximumAge - TimeSpan.FromMinutes(1));
        Assert.Empty(requests.Take());
        Assert.Empty(Directory.GetFiles(temp.Path));
    }
}
