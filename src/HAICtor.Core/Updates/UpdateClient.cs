using System.Net.Http.Headers;
using System.Text.Json;

namespace HAICtor.Core.Updates;

/// <summary>Version publiée et son installeur. <paramref name="IsTestVersion"/> : version d'essai (X.Y.n ou préversion).</summary>
public sealed record ReleaseInfo(AppVersion Version, string AssetName, Uri AssetApiUrl, long AssetSize, bool IsTestVersion = false);

/// <summary>
/// Accès aux GitHub Releases du dépôt de HAICtor (dépôt public, sans authentification) : versions publiées,
/// choix de la plus récente (versions d'essai seulement si l'utilisateur les accepte) et téléchargement
/// de son installeur.
/// </summary>
public sealed class UpdateClient
{
    /// <summary>
    /// Nombre de Releases lues, des plus récentes aux plus anciennes : la dernière publiée est la plus haute ; les
    /// suivantes couvrent un brouillon en tête de liste.
    /// </summary>
    private const int ReleasesRead = 3;

    private static readonly Uri ApiBase = new("https://api.github.com/");

    private readonly HttpClient _http;
    private readonly UpdateConfiguration _configuration;

    /// <param name="http">Client HTTP de l'application, ou client sur un gestionnaire factice dans les tests.</param>
    public UpdateClient(HttpClient http, UpdateConfiguration configuration)
    {
        _http = http;
        _configuration = configuration;
    }

    public bool IsEnabled => _configuration.IsEnabled;

    /// <summary>
    /// Versions publiées qui portent un installeur (brouillons exclus), dans l'ordre de GitHub ; vide si la
    /// recherche est désactivée ou si rien n'est publié.
    /// </summary>
    public async Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
            return [];
        using var request = CreateRequest(new Uri(ApiBase, $"repos/{_configuration.Repository}/releases?per_page={ReleasesRead}"),
            "application/vnd.github+json");
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return [];
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return [];
        return document.RootElement.EnumerateArray().Select(ParseRelease).OfType<ReleaseInfo>().ToList();
    }

    /// <summary>
    /// Version publiée la plus récente et plus récente que <paramref name="current"/>, sinon null. Les versions
    /// d'essai ne sont retenues que si <paramref name="includeTestVersions"/> est vrai.
    /// </summary>
    public async Task<ReleaseInfo?> FindNewerReleaseAsync(AppVersion current, bool includeTestVersions,
        CancellationToken cancellationToken = default)
    {
        var releases = await GetReleasesAsync(cancellationToken).ConfigureAwait(false);
        return SelectNewer(releases, current, includeTestVersions);
    }

    /// <summary>Choix de la version à proposer parmi celles publiées (voir <see cref="FindNewerReleaseAsync"/>).</summary>
    public static ReleaseInfo? SelectNewer(IEnumerable<ReleaseInfo> releases, AppVersion current, bool includeTestVersions) =>
        releases.Where(r => (includeTestVersions || !r.IsTestVersion) && r.Version.IsNewerThan(current))
            .MaxBy(r => r.Version);

    /// <summary>
    /// Télécharge l'installeur dans un dossier (le dossier temporaire en pratique) et renvoie son chemin.
    /// Le fichier n'apparaît sous son nom final qu'une fois complet.
    /// </summary>
    public async Task<string> DownloadAsync(ReleaseInfo release, string folder, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
            throw new InvalidOperationException("Recherche de mise à jour désactivée.");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, release.AssetName);
        var partial = target + ".part";
        using (var request = CreateRequest(release.AssetApiUrl, "application/octet-stream"))
        using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? release.AssetSize;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var file = File.Create(partial))
            {
                var buffer = new byte[81920];
                long written = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    written += read;
                    if (total > 0)
                        progress?.Report((double)written / total);
                }
                if (release.AssetSize > 0 && written != release.AssetSize)
                    throw new IOException($"Téléchargement incomplet : {written} octets reçus sur {release.AssetSize}.");
            }
        }
        File.Move(partial, target, overwrite: true);
        return target;
    }

    /// <summary>
    /// Lecture d'une Release : version tirée de l'étiquette, actif HAICtor-Setup-x.y.z.exe (celui de la version de
    /// préférence, sinon le premier HAICtor-Setup-*.exe), version d'essai si l'étiquette est X.Y.n ou si la Release est
    /// marquée préversion. Null si brouillon ou inexploitable.
    /// </summary>
    internal static ReleaseInfo? ParseRelease(JsonElement release)
    {
        if (release.ValueKind != JsonValueKind.Object
            || (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
            || !release.TryGetProperty("tag_name", out var tag)
            || AppVersion.Parse(tag.GetString()) is not { } version
            || !release.TryGetProperty("assets", out var assets)
            || assets.ValueKind != JsonValueKind.Array)
            return null;

        var isTestVersion = version.IsTestVersion
            || (release.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True);
        var expectedName = $"HAICtor-Setup-{version}.exe";
        ReleaseInfo? fallback = null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
            var url = asset.TryGetProperty("url", out var u) ? u.GetString() : null;
            if (name is null || url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
                || !name.StartsWith("HAICtor-Setup-", StringComparison.OrdinalIgnoreCase)
                || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                continue;
            var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var value) ? value : 0;
            var info = new ReleaseInfo(version, name, uri, size, isTestVersion);
            if (string.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase))
                return info;
            fallback ??= info;
        }
        return fallback;
    }

    private HttpRequestMessage CreateRequest(Uri uri, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("HAICtor", "1"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return request;
    }
}
