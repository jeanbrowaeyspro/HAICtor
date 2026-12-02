namespace HAICtor.Core.Sync;

/// <summary>Résultat d'une opération sur le dépôt : réussite, ou message d'erreur.</summary>
public sealed record RepositoryResult(bool Succeeded, string? Error = null)
{
    public static readonly RepositoryResult Ok = new(true);

    public static RepositoryResult Failed(string error) => new(false, error);
}

/// <summary>
/// Clone de travail du dépôt de synchronisation, géré par HAICtor dans son dossier de données. Remplacé par un dépôt
/// factice dans les tests : aucun accès réseau.
/// </summary>
public interface ISyncRepository
{
    /// <summary>Dossier du clone de travail.</summary>
    string Directory { get; }

    /// <summary>Clone le dépôt "propriétaire/nom" s'il ne l'est pas encore, sinon récupère ses dernières modifications.</summary>
    Task<RepositoryResult> UpdateAsync(string repository, CancellationToken cancellation = default);

    /// <summary>Enregistre les modifications du clone et les envoie sur GitHub.</summary>
    Task<RepositoryResult> PublishAsync(string message, CancellationToken cancellation = default);

    /// <summary>Abandonne les modifications et enregistrements du clone non envoyés : il reprend l'état du dépôt.</summary>
    Task DiscardAsync(CancellationToken cancellation = default);
}
