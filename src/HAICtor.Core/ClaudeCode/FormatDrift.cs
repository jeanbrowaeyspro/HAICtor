using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using HAICtor.Core.Diagnostics;

namespace HAICtor.Core.ClaudeCode;

/// <summary>Écart de format signalé : la famille de fonctions touchée et ce qui n'a pas été reconnu.</summary>
public sealed record DriftEntry(FunctionFamily Family, string Text);

/// <summary>
/// Écarts entre ce que Claude Code écrit (écran, sortie de commande, fichier .jsonl, barre d'état, hook, service
/// d'utilisation) et ce que HAICtor sait lire, signe probable d'une nouvelle version de Claude Code. Chaque lecteur garde
/// son repli (terminal, valeur précédente) et signale l'écart ici : il est écrit une seule fois dans le journal par
/// type d'écart, quel que soit le nombre de lignes ou d'écrans concernés. L'alerte de changement de Claude Code
/// (<see cref="ClaudeCodeWatch"/>) s'abonne à <see cref="Reported"/>.
/// </summary>
/// <param name="warn">Écriture d'un avertissement : message, fichier et membre appelants.</param>
public sealed class FormatDrift(Action<string, string, string> warn)
{
    /// <summary>Types d'écarts retenus au plus : au-delà, plus rien n'est écrit (le journal en dit déjà assez).</summary>
    private const int MaxKinds = 100;

    private readonly ConcurrentDictionary<string, DriftEntry> _reported = new(StringComparer.Ordinal);

    /// <summary>Écarts écrits dans le journal de l'application.</summary>
    public static FormatDrift Shared { get; } = new((message, file, member) => Log.Warning(message, null, file, member));

    /// <summary>Un écart jamais signalé jusque-là vient de l'être (appelé depuis le fil qui l'a constaté).</summary>
    public event EventHandler<DriftEntry>? Reported;

    /// <summary>Écarts signalés depuis le démarrage.</summary>
    public IReadOnlyList<DriftEntry> Entries => [.. _reported.Values];

    /// <summary>
    /// Signale un écart de la famille <paramref name="family"/> : <paramref name="what"/> dit ce qui n'a pas été
    /// reconnu, <paramref name="detail"/> le texte ou les noms de champs en cause, jamais un contenu privé (message,
    /// chemin, jeton). Vrai s'il vient d'être écrit, faux s'il l'avait déjà été.
    /// </summary>
    public bool Report(FunctionFamily family, string what, string? detail = null, [CallerFilePath] string file = "", [CallerMemberName] string member = "")
    {
        var kind = detail is null ? what : $"{what} ({detail})";
        var entry = new DriftEntry(family, kind);
        if (_reported.Count >= MaxKinds || !_reported.TryAdd(kind, entry))
            return false;
        warn($"Claude Code : {kind}, format non reconnu par HAICtor (validé pour Claude Code {ClaudeCodeFormat.ValidatedVersion}).", file, member);
        Reported?.Invoke(this, entry);
        return true;
    }
}
