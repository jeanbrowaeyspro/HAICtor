namespace HAICtor.Core.Storage;

/// <summary>Téléchargement d'un fichier, avec progression. Le fichier n'apparaît sous son nom final qu'une fois complet.</summary>
public static class HttpDownload
{
    /// <param name="request">Requête, libérée à la fin.</param>
    /// <param name="target">Chemin du fichier ; son dossier est créé au besoin.</param>
    /// <param name="expectedSize">Taille attendue, contrôlée à la fin ; 0 si inconnue.</param>
    /// <param name="progress">Avancement de 0 à 1, si la taille est connue.</param>
    public static async Task SaveAsync(HttpClient http, HttpRequestMessage request, string target, long expectedSize = 0,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
        var partial = target + ".part";
        using (request)
        using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? expectedSize;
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
                if (expectedSize > 0 && written != expectedSize)
                    throw new IOException($"Téléchargement incomplet : {written} octets reçus sur {expectedSize}.");
            }
        }
        File.Move(partial, target, overwrite: true);
    }
}
