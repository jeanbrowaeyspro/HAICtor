using System.Text.RegularExpressions;

namespace HAICtor.Core.Prerequisites;

/// <summary>Commandes winget (installation, mise à jour, consultation) et analyse de leur sortie.</summary>
public static partial class WingetCommand
{
    public static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(30);

    public static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(60);

    private const string Silent = "--silent --accept-package-agreements --accept-source-agreements --disable-interactivity";

    /// <summary>Identifiant winget acceptable : lettres, chiffres, points, tirets, soulignés.</summary>
    public static bool IsValidId(string id) => IdPattern().IsMatch(id);

    public static string InstallArguments(string id) => $"install --id {CheckedId(id)} --exact {Silent}";

    public static string UpgradeArguments(string id) => $"upgrade --id {CheckedId(id)} --exact {Silent}";

    public static string ListArguments(string id) => $"list --id {CheckedId(id)} --exact --accept-source-agreements --disable-interactivity";

    public static string ShowArguments(string id) => $"show --id {CheckedId(id)} --exact --accept-source-agreements --disable-interactivity";

    private static string CheckedId(string id) =>
        IsValidId(id) ? id : throw new ArgumentException($"Identifiant winget invalide : {id}", nameof(id));

    /// <summary>winget.exe : dans le PATH, sinon l'alias d'exécution du programme d'installation d'application.</summary>
    public static string? Locate(ExecutableLocator locator) =>
        locator.Find("winget") ?? locator.Find(@"%LOCALAPPDATA%\Microsoft\WindowsApps\winget.exe");

    /// <summary>
    /// Ligne de "winget list --id ... --exact" pour ce paquet : version installée et version disponible
    /// (null si à jour). Null si winget ne connaît pas le paquet comme installé. Les en-têtes sont traduits
    /// par winget : les colonnes sont repérées par position (Nom, Id, Version, [Disponible], Source).
    /// </summary>
    public static (string Installed, string? Available)? ParseList(string output, string id)
    {
        var lines = CleanLines(output);
        var separator = lines.FindIndex(l => l.Length > 3 && l.Trim().All(c => c == '-'));
        if (separator < 1)
            return null;
        var starts = ColumnStarts(lines[separator - 1]);
        if (starts.Count < 4)
            return null;
        foreach (var line in lines.Skip(separator + 1))
        {
            if (!string.Equals(Column(line, starts, 1), id, StringComparison.OrdinalIgnoreCase))
                continue;
            var installed = Column(line, starts, 2);
            var available = starts.Count >= 5 ? Column(line, starts, 3) : "";
            return (installed, available.Length > 0 ? available : null);
        }
        return null;
    }

    /// <summary>Version du paquet dans la sortie de "winget show" (ligne "Version : x.y.z").</summary>
    public static string? ParseShowVersion(string output) =>
        CleanLines(output).Select(l => ShowVersionPattern().Match(l)).FirstOrDefault(m => m.Success)?.Groups[1].Value;

    /// <summary>Lignes sans l'indicateur d'activité : seul le texte après le dernier retour chariot est gardé.</summary>
    private static List<string> CleanLines(string output) =>
        output.Split('\n').Select(l => l.Split('\r').LastOrDefault(s => s.Trim().Length > 0)?.TrimEnd() ?? "").ToList();

    private static List<int> ColumnStarts(string header)
    {
        var starts = new List<int>();
        for (var i = 0; i < header.Length; i++)
        {
            if (header[i] != ' ' && (i == 0 || header[i - 1] == ' '))
                starts.Add(i);
        }
        return starts;
    }

    private static string Column(string line, List<int> starts, int index)
    {
        if (index >= starts.Count || starts[index] >= line.Length)
            return "";
        var end = index + 1 < starts.Count ? Math.Min(starts[index + 1], line.Length) : line.Length;
        return line[starts[index]..end].Trim();
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\-]*$")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^\s*Version\s*:\s*(\S+)")]
    private static partial Regex ShowVersionPattern();
}
