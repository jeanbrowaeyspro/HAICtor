using System.Globalization;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;

namespace HAICtor.Core.Stats;

/// <summary>Période des barres de la fenêtre Statistiques : 30 jours, 12 semaines ou 12 mois.</summary>
public enum StatsPeriod
{
    Day,
    Week,
    Month,
}

/// <summary>
/// Famille de modèles, une couleur fixe chacune (la couleur suit le modèle, jamais son rang) : Opus, Sonnet, Haiku,
/// Fable, Mythos, les modèles de Mistral Vibe, puis tous les autres ensemble.
/// </summary>
public static class ModelFamily
{
    public static readonly IReadOnlyList<string> All =
        ["Opus", "Sonnet", "Haiku", "Fable", "Mythos", "Mistral Large", "Mistral Medium", "GLM", "DeepSeek", ""];

    /// <summary>Indice de la famille du modèle dans <see cref="All"/>, le dernier pour un modèle inconnu.</summary>
    public static int Of(string model)
    {
        var name = ModelPricing.Find(model)?.FamilyName;
        var index = name is null ? -1 : All.ToList().IndexOf(name);
        return index < 0 ? All.Count - 1 : index;
    }

    public static string Name(int family) => All[family].Length == 0 ? Localizer.Instance["Other models"] : All[family];
}

/// <summary>Barre d'une période : tokens équivalents par famille de modèles (indices de <see cref="ModelFamily.All"/>).</summary>
public sealed record StatsBar(string Label, DateTime Start, IReadOnlyList<double> Families, double Cost)
{
    public double Total => Families.Sum();
}

/// <summary>Ligne de l'arborescence groupe / projet / environnement, avec son niveau d'indentation.</summary>
public sealed record StatsTreeRow(int Level, string Name, long Tokens, double Weighted, double Cost);

/// <summary>Ligne modèle et effort : tokens, réponses, sortie moyenne par réponse.</summary>
public sealed record StatsEffortRow(string Model, string Effort, long Tokens, long Responses, double OutputPerResponse);

/// <summary>Session du classement : identifiant HAICtor quand HAICtor la connaît (double-clic pour l'ouvrir).</summary>
public sealed record StatsSessionRow(string SessionId, Guid? HaictorId, string Name, string Place, long Tokens, double Weighted, double Cost);

/// <summary>
/// Rattachement des sessions de Claude Code à l'arborescence de HAICtor, figé sur le fil de l'interface avant le calcul
/// en tâche de fond : session connue de HAICtor, sinon projet dont le dossier est le dossier de travail, sinon "Autres
/// dossiers", par dossier.
/// </summary>
public sealed class StatsPlaces
{
    private readonly Dictionary<string, (Guid Id, string Name, IReadOnlyList<string> Path)> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<string>> _folders = new(StringComparer.OrdinalIgnoreCase);

    public StatsPlaces(Workspace workspace, IEnumerable<Session> sessions)
    {
        var paths = new Dictionary<Guid, List<string>>();
        Walk(workspace.Groups, workspace.Projects, []);
        foreach (var group in workspace.AllGroups())
            paths[group.FreeSessions.Id] = [.. PathOfGroup(group), group.Name];
        foreach (var session in sessions)
        {
            if (workspace.FindEnvironment(session.EnvironmentId, out var project) is not { } environment || project is null
                || !paths.TryGetValue(project.Id, out var path))
                continue;
            _sessions[session.ClaudeSessionId.ToString()] = (session.Id, session.Name,
                project.Environments.Count > 1 ? [.. path, environment.Name] : path);
        }
        foreach (var project in workspace.AllProjects().Where(project => project.Folder.Length > 0))
            _folders.TryAdd(Normalize(project.Folder), paths[project.Id]);

        void Walk(IEnumerable<Group> groups, IEnumerable<Project> projects, List<string> parents)
        {
            foreach (var project in projects)
                paths[project.Id] = [.. parents, project.Name];
            foreach (var group in groups)
                Walk(group.Groups, group.Projects, [.. parents, group.Name]);
        }

        List<string> PathOfGroup(Group target)
        {
            List<string>? found = null;
            Find(workspace.Groups, []);
            return found ?? [];

            void Find(IEnumerable<Group> groups, List<string> parents)
            {
                foreach (var group in groups)
                {
                    if (group == target)
                        found = parents;
                    else
                        Find(group.Groups, [.. parents, group.Name]);
                }
            }
        }
    }

    /// <summary>Chemin dans l'arborescence : groupes, projet, environnement s'il y en a plusieurs.</summary>
    public IReadOnlyList<string> PathOf(string sessionId, string? workingDirectory)
    {
        if (_sessions.TryGetValue(sessionId, out var known))
            return known.Path;
        if (workingDirectory is { Length: > 0 } folder)
            return _folders.TryGetValue(Normalize(folder), out var path) ? path : [Localizer.Instance["Other folders"], folder];
        return [Localizer.Instance["Other folders"], Localizer.Instance["Unknown folder"]];
    }

    public (Guid Id, string Name)? HaictorSession(string sessionId) =>
        _sessions.TryGetValue(sessionId, out var known) ? (known.Id, known.Name) : null;

    private static string Normalize(string folder)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return folder;
        }
    }
}

/// <summary>Contenu de la fenêtre Statistiques pour une période, lu dans la base.</summary>
public sealed record StatisticsReport(
    IReadOnlyList<StatsBar> Bars,
    IReadOnlyList<int> Families,
    IReadOnlyList<StatsTreeRow> Tree,
    IReadOnlyList<StatsEffortRow> Efforts,
    IReadOnlyList<StatsSessionRow> Sessions,
    IReadOnlyList<GaugeReading> FiveHour,
    IReadOnlyList<GaugeReading> Week,
    long Tokens,
    double Weighted,
    double Cost,
    DateTimeOffset Now,
    DateTimeOffset WeekFrom,
    IReadOnlyList<IReadOnlyList<GaugeReading>> FiveHourEstimate,
    IReadOnlyList<IReadOnlyList<GaugeReading>> WeekEstimate)
{
    /// <summary>Sessions du classement.</summary>
    public const int HeaviestCount = 25;

    /// <summary>Durée lue pour la courbe 5 h, la plus longue proposée.</summary>
    public static readonly TimeSpan FiveHourSpan = TimeSpan.FromDays(7);

    /// <summary>Durée minimale de la courbe semaine : 4 semaines glissantes au moins.</summary>
    public static readonly TimeSpan MinimumWeekSpan = TimeSpan.FromDays(28);

    /// <summary>Début de la courbe semaine : celui de la première barre de la période, 4 semaines avant au plus tard.</summary>
    public static DateTimeOffset WeekStart(StatsPeriod period, DateTimeOffset now)
    {
        var first = FirstBucket(period, now.LocalDateTime);
        DateTimeOffset start = new(first, TimeZoneInfo.Local.GetUtcOffset(first));
        return start < now - MinimumWeekSpan ? start : now - MinimumWeekSpan;
    }

    /// <summary>Début de la première barre de la période.</summary>
    public static DateTime FirstBucket(StatsPeriod period, DateTime today) => period switch
    {
        StatsPeriod.Week => BucketOf(StatsPeriod.Week, today).AddDays(-7 * 11),
        StatsPeriod.Month => BucketOf(StatsPeriod.Month, today).AddMonths(-11),
        _ => today.Date.AddDays(-29),
    };

    /// <summary>Début de la barre qui contient le jour : le jour, le lundi de la semaine ou le 1er du mois.</summary>
    public static DateTime BucketOf(StatsPeriod period, DateTime day) => period switch
    {
        StatsPeriod.Week => day.Date.AddDays(-(((int)day.DayOfWeek + 6) % 7)),
        StatsPeriod.Month => new DateTime(day.Year, day.Month, 1),
        _ => day.Date,
    };

    public static StatisticsReport Read(StatsDatabase database, StatsPlaces places, StatsPeriod period, DateTimeOffset now)
    {
        var first = FirstBucket(period, now.LocalDateTime);
        DateTimeOffset from = new(first, TimeZoneInfo.Local.GetUtcOffset(first));

        var buckets = new List<DateTime>();
        for (var start = first; start <= now.LocalDateTime.Date; start = Next(period, start))
            buckets.Add(start);
        var families = new double[buckets.Count, ModelFamily.All.Count];
        var costs = new double[buckets.Count];
        foreach (var row in database.Totals(UsageGrouping.Day, from))
        {
            if (!DateTime.TryParseExact(row.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                continue;
            var index = buckets.IndexOf(BucketOf(period, day));
            if (index < 0)
                continue;
            families[index, ModelFamily.Of(row.Model)] += row.Weighted;
            costs[index] += row.Cost ?? 0;
        }
        var bars = buckets.Select((start, i) => new StatsBar(Label(period, start), start,
            Enumerable.Range(0, ModelFamily.All.Count).Select(f => families[i, f]).ToList(), costs[i])).ToList();
        var used = Enumerable.Range(0, ModelFamily.All.Count).Where(f => bars.Any(bar => bar.Families[f] > 0)).ToList();

        var bySession = database.Totals(UsageGrouping.Session, from);
        var known = database.Sessions(bySession.Select(row => row.Key));
        var sessions = bySession.GroupBy(row => row.Key).Select(group =>
        {
            var row = known.GetValueOrDefault(group.Key);
            var path = places.PathOf(group.Key, row?.WorkingDirectory);
            var haictor = places.HaictorSession(group.Key);
            return (Path: path, Row: new StatsSessionRow(group.Key, haictor?.Id, haictor?.Name ?? row?.Title ?? ShortId(group.Key),
                string.Join(" / ", path), group.Sum(r => r.Tokens.Total), group.Sum(r => r.Weighted), group.Sum(r => r.Cost ?? 0)));
        }).ToList();

        var efforts = database.Totals(UsageGrouping.Effort, from)
            .GroupBy(row => (Model: ModelPricing.DisplayName(row.Model), Effort: row.Key))
            .Select(group =>
            {
                var responses = group.Sum(row => row.Responses);
                return new StatsEffortRow(group.Key.Model, group.Key.Effort, group.Sum(row => row.Tokens.Total), responses,
                    responses == 0 ? 0 : (double)group.Sum(row => row.Tokens.Output) / responses);
            })
            .OrderByDescending(row => row.Tokens)
            .ToList();

        var weekFrom = WeekStart(period, now);
        var fiveHourFrom = now - FiveHourSpan;
        var fiveHour = database.Gauges(GaugeKind.FiveHour, fiveHourFrom, now);
        var week = database.Gauges(GaugeKind.SevenDay, weekFrom, now);
        return new StatisticsReport(bars, used, BuildTree(sessions), efforts,
            sessions.Select(s => s.Row).OrderByDescending(row => row.Weighted).Take(HeaviestCount).ToList(), fiveHour, week,
            sessions.Sum(s => s.Row.Tokens), sessions.Sum(s => s.Row.Weighted), sessions.Sum(s => s.Row.Cost), now, weekFrom,
            GaugeEstimate.Read(database, GaugeKind.FiveHour, fiveHour, fiveHourFrom, now),
            GaugeEstimate.Read(database, GaugeKind.SevenDay, week, weekFrom, now));
    }

    private static DateTime Next(StatsPeriod period, DateTime start) => period switch
    {
        StatsPeriod.Week => start.AddDays(7),
        StatsPeriod.Month => start.AddMonths(1),
        _ => start.AddDays(1),
    };

    private static string Label(StatsPeriod period, DateTime start) => period == StatsPeriod.Month
        ? start.ToString("MMM yy", CultureInfo.CurrentCulture)
        : start.ToString("dd/MM", CultureInfo.InvariantCulture);

    private static string ShortId(string sessionId) => sessionId.Length > 8 ? sessionId[..8] : sessionId;

    /// <summary>Arborescence à plat, chaque niveau trié du plus lourd au plus léger.</summary>
    private static List<StatsTreeRow> BuildTree(IEnumerable<(IReadOnlyList<string> Path, StatsSessionRow Row)> sessions)
    {
        var root = new Node("");
        foreach (var (path, row) in sessions)
        {
            var node = root;
            foreach (var name in path)
            {
                node = node.Child(name);
                node.Add(row);
            }
        }
        var rows = new List<StatsTreeRow>();
        Flatten(root, 0);
        return rows;

        void Flatten(Node node, int level)
        {
            foreach (var child in node.Children.Values.OrderByDescending(child => child.Weighted))
            {
                rows.Add(new StatsTreeRow(level, child.Name, child.Tokens, child.Weighted, child.Cost));
                Flatten(child, level + 1);
            }
        }
    }

    private sealed class Node(string name)
    {
        public string Name { get; } = name;
        public Dictionary<string, Node> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
        public long Tokens { get; private set; }
        public double Weighted { get; private set; }
        public double Cost { get; private set; }

        public Node Child(string childName) =>
            Children.TryGetValue(childName, out var child) ? child : Children[childName] = new Node(childName);

        public void Add(StatsSessionRow row)
        {
            Tokens += row.Tokens;
            Weighted += row.Weighted;
            Cost += row.Cost;
        }
    }
}
