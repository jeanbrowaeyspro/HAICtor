using System.Text.RegularExpressions;
using HAICtor.Core.Localization;

namespace HAICtor.Core.Model;

/// <summary>Noms donnés aux sessions par HAICtor : date de création, titre de Claude, suffixe d'une session compactée.</summary>
public static partial class SessionNames
{
    /// <summary>Nom d'une session compactée : le nom de la session d'origine, suivi de "(compactée)" une seule fois.</summary>
    public static string Compacted(string name) =>
        CompactedSuffix().IsMatch(name) ? name : Localizer.Instance.Format("{0} (compacted)", name);

    /// <summary>Nom de la conversation d'avant un compactage, rangée dans les sessions archivées.</summary>
    public static string BeforeCompaction(string name) => Localizer.Instance.Format("{0} (before compaction)", name);

    /// <summary>Titre de Claude donné à une session, avec le suffixe "(compactée)" si elle l'a.</summary>
    public static string WithTitle(string name, string title) => CompactedSuffix().IsMatch(name) ? Compacted(title) : title;

    /// <summary>Nom donné par HAICtor à la création de la session ("Session du ...", compactée ou non), en français ou en anglais.</summary>
    public static bool IsAutomatic(string name) => AutomaticName().IsMatch(name);

    [GeneratedRegex(@" \((?:compacted|compactée)\)$")]
    private static partial Regex CompactedSuffix();

    [GeneratedRegex(@"^Session (?:du )?\d{1,4}[/.-]\d{1,2}[/.-]\d{1,4} \d{1,2}:\d{2}(?: ?[AP]M)?(?: \((?:compacted|compactée)\))?$", RegexOptions.IgnoreCase)]
    private static partial Regex AutomaticName();
}
