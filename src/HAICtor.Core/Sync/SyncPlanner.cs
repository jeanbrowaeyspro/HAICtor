namespace HAICtor.Core.Sync;

public enum SyncActionKind
{
    /// <summary>Fichier local nouveau ou modifié : copié dans le dépôt.</summary>
    Push,

    /// <summary>Fichier du dépôt nouveau ou modifié : copié en local (après sauvegarde de la version locale).</summary>
    Pull,

    /// <summary>Fichier supprimé en local : supprimé du dépôt.</summary>
    DeleteRemote,

    /// <summary>Fichier supprimé du dépôt : supprimé en local (après sauvegarde).</summary>
    DeleteLocal,

    /// <summary>Modifié des deux côtés : rien n'est écrasé, le conflit est signalé.</summary>
    Conflict,
}

public sealed record SyncAction(string Key, SyncActionKind Kind);

/// <summary>
/// Plan de synchronisation à trois points : la version locale, celle du dépôt et la base (empreintes lors de la
/// dernière synchronisation). Sans base (premier poste ou nouveau poste), rien n'est supprimé et, en cas de
/// différence, la version du dépôt l'emporte : la version locale est sauvegardée avant d'être remplacée.
/// </summary>
public static class SyncPlanner
{
    /// <param name="local">Empreinte de chaque fichier local, par clé.</param>
    /// <param name="remote">Empreinte de chaque fichier du dépôt, par clé.</param>
    /// <param name="baseline">Empreintes lors de la dernière synchronisation, null au premier passage.</param>
    /// <param name="skipped">Clés à ne pas toucher (fichier local exclu car il contient un secret, ou illisible).</param>
    public static List<SyncAction> Plan(IReadOnlyDictionary<string, string> local, IReadOnlyDictionary<string, string> remote,
        IReadOnlyDictionary<string, string>? baseline, IReadOnlySet<string> skipped)
    {
        var keys = new SortedSet<string>(local.Keys.Concat(remote.Keys), StringComparer.OrdinalIgnoreCase);
        var actions = new List<SyncAction>();
        foreach (var key in keys.Where(k => !skipped.Contains(k)))
        {
            var l = local.GetValueOrDefault(key);
            var r = remote.GetValueOrDefault(key);
            if (l == r)
                continue;
            var kind = baseline is null
                ? r is null ? SyncActionKind.Push : SyncActionKind.Pull
                : Merge(l, r, baseline.GetValueOrDefault(key));
            actions.Add(new SyncAction(key, kind));
        }
        return actions;
    }

    private static SyncActionKind Merge(string? local, string? remote, string? baseline)
    {
        var localChanged = local != baseline;
        var remoteChanged = remote != baseline;
        if (localChanged && !remoteChanged)
            return local is null ? SyncActionKind.DeleteRemote : SyncActionKind.Push;
        if (remoteChanged && !localChanged)
            return remote is null ? SyncActionKind.DeleteLocal : SyncActionKind.Pull;
        return SyncActionKind.Conflict;
    }
}
