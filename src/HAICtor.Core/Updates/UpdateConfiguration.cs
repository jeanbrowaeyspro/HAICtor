using System.Reflection;

namespace HAICtor.Core.Updates;

/// <summary>
/// Dépôt GitHub public des versions, injecté dans l'exe à la construction de publication (build\Construire.ps1,
/// AssemblyMetadata "HaictorUpdateRepository"). Absent (compilation locale) : la recherche de mise à jour est
/// désactivée, sans erreur.
/// </summary>
public sealed class UpdateConfiguration
{
    public const string RepositoryMetadataKey = "HaictorUpdateRepository";

    public static readonly UpdateConfiguration Disabled = new(null);

    private UpdateConfiguration(string? repository) => Repository = repository;

    /// <summary>Dépôt "propriétaire/nom".</summary>
    public string? Repository { get; }

    public bool IsEnabled => Repository is not null;

    /// <summary>Configuration lue dans les métadonnées d'un assembly (celui de l'exe en pratique).</summary>
    public static UpdateConfiguration FromAssembly(Assembly assembly) =>
        Create(assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == RepositoryMetadataKey)?.Value);

    /// <summary>Configuration à partir du dépôt ; désactivée s'il manque ou n'a pas la forme "propriétaire/nom".</summary>
    public static UpdateConfiguration Create(string? repository)
    {
        var repo = repository?.Trim();
        if (string.IsNullOrEmpty(repo) || repo.Count(c => c == '/') != 1 || repo.StartsWith('/') || repo.EndsWith('/'))
            return Disabled;
        return new UpdateConfiguration(repo);
    }

    public override string ToString() => IsEnabled ? $"Mises à jour : {Repository}" : "Mises à jour désactivées";
}
