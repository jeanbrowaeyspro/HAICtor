using System.Net.Http.Headers;
using System.Text.Json;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Updates;

/// <summary>Version publiée et son installeur. <paramref name="IsTestVersion"/> : version d'essai (X.Y.n ou préversion).</summary>
public sealed record ReleaseInfo(AppVersion Version, string AssetName, Uri AssetApiUrl, long AssetSize, bool IsTestVersion = false);

/// <summary>
/// Accès à la dernière version publiée du dépôt de HAICtor (dépôt public, sans authentification) : une seule
/// Release lue par recherche, préversions comprises ou non selon l'utilisateur, et téléchargement de son
/// installeur.
/// </summary>
public sealed class UpdateClient
{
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
    /// Dernière version publiée plus récente que <paramref name="current"/>, sinon null. Une seule Release est
    /// lue, sans cache : la plus récente, préversions comprises si <paramref name="includeTestVersions"/>, sinon
    /// la dernière version normale. Comparaison indice par indice avec la version qui tourne.
    /// </summary>
    public async Task<ReleaseInfo?> FindNewerReleaseAsync(AppVersion current, bool includeTestVersions,
        CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
            return null;
        // Sans les versions d'essai, /releases/latest donne la dernière Release normale. Avec elles, la liste
        // limitée à une entrée : /releases/latest seul ignorerait les préversions.
        var chemin = includeTestVersions ? "releases?per_page=1" : "releases/latest";
        using var request = CreateRequest(new Uri(ApiBase, $"repos/{_configuration.Repository}/{chemin}"),
            "application/vnd.github+json");
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var element = document.RootElement;
        if (element.ValueKind == JsonValueKind.Array)
            element = element.EnumerateArray().FirstOrDefault();
        var release = ParseRelease(element);
        return release is not null && (includeTestVersions || !release.IsTestVersion) && release.Version.IsNewerThan(current)
            ? release
            : null;
    }

    /// <summary>
    /// Télécharge l'installeur dans un dossier (le dossier temporaire en pratique) et renvoie son chemin.
    /// Le fichier n'apparaît sous son nom final qu'une fois complet.
    /// </summary>
    public async Task<string> DownloadAsync(ReleaseInfo release, string folder, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
            throw new InvalidOperationException("Recherche de mise à jour désactivée.");
        var target = Path.Combine(folder, release.AssetName);
        await HttpDownload.SaveAsync(_http, CreateRequest(release.AssetApiUrl, "application/octet-stream"), target, release.AssetSize,
            progress, cancellationToken).ConfigureAwait(false);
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
