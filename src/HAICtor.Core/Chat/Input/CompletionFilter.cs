namespace HAICtor.Core.Chat.Input;

/// <summary>
/// Filtrage des propositions au fil de la frappe, sans tenir compte de la casse : d'abord les noms qui commencent par
/// le texte tapé, puis ceux dont le nom court (fichier, commande sans son plugin) commence par lui, puis ceux qui le
/// contiennent. L'ordre de la liste est gardé dans chaque groupe.
/// </summary>
public static class CompletionFilter
{
    /// <summary>Nombre de propositions affichées au plus.</summary>
    public const int MaxItems = 50;

    public static IReadOnlyList<CompletionItem> Filter(IEnumerable<CompletionItem> items, string query, int max = MaxItems) =>
        items.Select(item => (Item: item, Rank: Rank(item, query)))
            .Where(match => match.Rank >= 0)
            .OrderBy(match => match.Rank)
            .Take(max)
            .Select(match => match.Item)
            .ToList();

    /// <summary>Rang de la proposition, -1 si elle ne correspond pas.</summary>
    private static int Rank(CompletionItem item, string query)
    {
        const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
        var name = item.Name.TrimStart('/');
        if (name.StartsWith(query, ignoreCase))
            return 0;
        if (item.ShortName.StartsWith(query, ignoreCase))
            return 1;
        return name.Contains(query, ignoreCase) ? 2 : -1;
    }
}
