using System.Net;
using System.Net.Http;
using System.Text;
using HAICtor.Core.Updates;

namespace HAICtor.Tests;

/// <summary>Mise à jour : configuration, versions, réponses GitHub factices (aucun appel réseau réel).</summary>
public sealed class UpdateTests
{
    private const string Repository = "auteur/HAICtor";

    private static readonly UpdateConfiguration Enabled = UpdateConfiguration.Create(Repository);

    /// <summary>Dernière Release normale (/releases/latest) : livraison v1.4 avec son installeur.</summary>
    private const string LatestDeliveryJson = """
        {
          "tag_name": "v1.4", "draft": false, "prerelease": false,
          "assets": [
            { "name": "notes.txt", "url": "https://api.github.com/repos/auteur/HAICtor/releases/assets/10", "size": 3 },
            { "name": "HAICtor-Setup-1.4.0.exe", "url": "https://api.github.com/repos/auteur/HAICtor/releases/assets/11", "size": 5 }
          ]
        }
        """;

    /// <summary>Liste réduite à une entrée (releases?per_page=1) : essai 1.4.10 en préversion.</summary>
    private const string LatestTestJson = """
        [
          {
            "tag_name": "v1.4.10", "draft": false, "prerelease": true,
            "assets": [ { "name": "HAICtor-Setup-1.4.10.exe", "url": "https://api.github.com/repos/auteur/HAICtor/releases/assets/20", "size": 5 } ]
          }
        ]
        """;

    [Fact]
    public void Configuration_IsDisabledWhenRepositoryMissingOrInvalid()
    {
        Assert.True(Enabled.IsEnabled);
        Assert.Equal(Repository, Enabled.Repository);

        Assert.False(UpdateConfiguration.Create(null).IsEnabled);
        Assert.False(UpdateConfiguration.Create("sans-barre").IsEnabled);
        // Compilation locale : aucune métadonnée dans l'assembly, recherche désactivée sans erreur.
        Assert.False(UpdateConfiguration.FromAssembly(typeof(HAICtor.Updates.UpdateService).Assembly).IsEnabled);
    }

    [Theory]
    [InlineData("v1.4.0", "1.3.9", true)]
    [InlineData("1.10.0", "1.9.0", true)]
    [InlineData("v1.3.0", "1.3.0-beta1", true)]
    [InlineData("v1.3.0", "1.3.0+abc123", false)]
    [InlineData("v1.3.0", "1.3.0.0", false)]
    [InlineData("v1.2.9", "1.3.0", false)]
    [InlineData("v0.0.10", "0.0.9", true)]
    [InlineData("v0.1", "0.0.10", true)]
    [InlineData("v0.1", "0.1.0", false)]
    public void Version_Comparison(string latest, string current, bool newer) =>
        Assert.Equal(newer, AppVersion.Parse(latest)!.IsNewerThan(AppVersion.Parse(current)!));

    [Theory]
    [InlineData("v0.0.1", true)]
    [InlineData("v0.1", false)]
    [InlineData("1.2.0", false)]
    [InlineData("v1.3.0-beta1", true)]
    public void Version_TestOrDelivery(string tag, bool isTest) =>
        Assert.Equal(isTest, AppVersion.Parse(tag)!.IsTestVersion);

    [Fact]
    public async Task LatestRelease_OnlyOneRequestAccordingToIncludeTestVersions_AndNoAuthorization()
    {
        var handler = new FakeHandler(request => request.RequestUri!.AbsoluteUri.EndsWith("/releases/latest")
            ? Json(LatestDeliveryJson)
            : Json(LatestTestJson));
        var client = new UpdateClient(new HttpClient(handler), Enabled);

        var delivery = await client.FindNewerReleaseAsync(AppVersion.Parse("1.3.0")!, includeTestVersions: false);
        var test = await client.FindNewerReleaseAsync(AppVersion.Parse("1.4.0")!, includeTestVersions: true);

        Assert.NotNull(delivery);
        Assert.Equal("1.4.0", delivery.Version.ToString());
        Assert.False(delivery.IsTestVersion);
        Assert.Equal("HAICtor-Setup-1.4.0.exe", delivery.AssetName);
        Assert.EndsWith("/releases/assets/11", delivery.AssetApiUrl.AbsoluteUri);
        Assert.NotNull(test);
        Assert.Equal("1.4.10", test.Version.ToString());
        Assert.True(test.IsTestVersion);
        // Déjà à jour : rien à proposer.
        Assert.Null(await client.FindNewerReleaseAsync(AppVersion.Parse("1.4.0")!, includeTestVersions: false));
        Assert.Null(await client.FindNewerReleaseAsync(AppVersion.Parse("1.4.10")!, includeTestVersions: true));
        // Une seule requête par recherche, l'adresse dépend de la case, aucune autorisation.
        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal("https://api.github.com/repos/auteur/HAICtor/releases/latest", handler.Requests[0].Uri);
        Assert.Equal("https://api.github.com/repos/auteur/HAICtor/releases?per_page=1", handler.Requests[1].Uri);
        Assert.All(handler.Requests, request => Assert.Null(request.Authorization));
    }

    [Fact]
    public async Task Disabled_MakesNoRequest_AndNotFoundOrEmptyListMeansNoRelease()
    {
        var current = AppVersion.Parse("1.0.0")!;
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.Null(await new UpdateClient(new HttpClient(handler), UpdateConfiguration.Disabled).FindNewerReleaseAsync(current, false));
        Assert.Empty(handler.Requests);
        Assert.Null(await new UpdateClient(new HttpClient(handler), Enabled).FindNewerReleaseAsync(current, false));

        var empty = new FakeHandler(_ => Json("[]"));
        Assert.Null(await new UpdateClient(new HttpClient(empty), Enabled).FindNewerReleaseAsync(current, includeTestVersions: true));
    }

    [Fact]
    public async Task Download_WritesInstaller_WithOctetStream()
    {
        using var temp = new TempDirectory();
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4, 5]) });
        var client = new UpdateClient(new HttpClient(handler), Enabled);
        var release = new ReleaseInfo(AppVersion.Parse("1.4.0")!, "HAICtor-Setup-1.4.0.exe",
            new Uri("https://api.github.com/repos/auteur/HAICtor/releases/assets/11"), 5);

        var path = await client.DownloadAsync(release, temp.Path);

        Assert.Equal(Path.Combine(temp.Path, "HAICtor-Setup-1.4.0.exe"), path);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, File.ReadAllBytes(path));
        Assert.Equal("application/octet-stream", handler.Requests[0].Accept);
        Assert.Null(handler.Requests[0].Authorization);

        var truncated = release with { AssetSize = 9 };
        await Assert.ThrowsAsync<IOException>(() => client.DownloadAsync(truncated, Path.Combine(temp.Path, "b")));
        Assert.False(File.Exists(Path.Combine(temp.Path, "b", "HAICtor-Setup-1.4.0.exe")));
    }

    [Fact]
    public void RestartRequestRoundTripsThroughCommandLine()
    {
        var request = new UpdateRestartRequest(@"C:\Temp\HAICtor-Setup-1.4.10.exe", "1.4.10", 1234, @"C:\Programmes\HAICtor\HAICtor.exe");

        Assert.Equal(request, UpdateRestartRequest.TryParse(request.ToArguments()));
        Assert.Null(UpdateRestartRequest.TryParse([]));
        Assert.Null(UpdateRestartRequest.TryParse(["--dossier", @"C:\Projet"]));
        Assert.Null(UpdateRestartRequest.TryParse([UpdateRestartRequest.Switch, "a", "1.0.1", "pas un nombre", "b"]));
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed record SentRequest(string Uri, string? Authorization, string Accept);

    /// <summary>Gestionnaire HTTP factice : enregistre les requêtes et renvoie une réponse préparée.</summary>
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<SentRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new SentRequest(request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(),
                string.Join(",", request.Headers.Accept)));
            return Task.FromResult(respond(request));
        }
    }
}
