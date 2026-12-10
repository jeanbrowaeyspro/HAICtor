namespace HAICtor.Core.Requests;

/// <summary>
/// Traduction du dossier d'une demande de session, vu par un autre poste (machine virtuelle), en chemin de ce poste.
/// La correspondance est déduite de la demande : le champ <c>exchange</c> donne le dossier des demandes tel que le
/// demandeur le voit, que HAICtor compare au vrai chemin de ce même dossier.
/// </summary>
public static class PathTranslation
{
    /// <summary>
    /// Chemin de ce poste : <paramref name="folder"/> tel quel s'il existe, sinon, si <paramref name="requesterExchange"/>
    /// est connu, la racine du demandeur remplacée par la racine locale, ces racines étant ce qui reste des deux chemins
    /// du dossier des demandes une fois retirée leur plus longue fin commune (par segments, casse ignorée, \ et /
    /// équivalents). Sinon tel quel.
    /// </summary>
    public static string Apply(string folder, string? requesterExchange, string localExchange, Func<string, bool> exists)
    {
        if (exists(folder) || string.IsNullOrWhiteSpace(requesterExchange))
            return folder;
        var requester = Split(requesterExchange);
        var local = Split(localExchange);
        var common = 0;
        while (common < requester.Count && common < local.Count
               && string.Equals(requester[^(common + 1)], local[^(common + 1)], StringComparison.OrdinalIgnoreCase))
            common++;
        var requesterRoot = requester.Take(requester.Count - common).ToList();
        var localRoot = local.Take(local.Count - common).ToList();
        var segments = Split(folder);
        if (requesterRoot.Count == 0 || segments.Count < requesterRoot.Count
            || !requesterRoot.Zip(segments).All(p => string.Equals(p.First, p.Second, StringComparison.OrdinalIgnoreCase)))
            return folder;
        var rest = segments.Skip(requesterRoot.Count);
        return Join(localRoot.Concat(rest));
    }

    /// <summary>Segments non vides d'un chemin, séparateurs \ et / confondus (le début <c>\\</c> d'un UNC est conservé dans le premier).</summary>
    private static List<string> Split(string path)
    {
        var text = path.Trim();
        var unc = text.StartsWith(@"\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal);
        var list = text.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).ToList();
        if (unc && list.Count > 0)
            list[0] = @"\\" + list[0];
        return list;
    }

    private static string Join(IEnumerable<string> segments)
    {
        var parts = segments.ToList();
        var result = string.Join('\\', parts);
        // Une racine seule de lecteur (C:) reste terminée par un séparateur.
        return parts.Count == 1 && parts[0].EndsWith(':') ? result + '\\' : result;
    }
}
