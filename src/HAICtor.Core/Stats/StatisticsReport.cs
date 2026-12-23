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

/// <summary>Modèle utilisé sur la période : nom affiché, couleur stable (attribuée en base) et jetons consommés.</summary>
public sealed record StatsModel(string Name, int Color, long Tokens);

/// <summary>Barre d'une période : jetons par modèle, dans le même ordre que <see cref="StatisticsReport.Models"/>.</summary>
public sealed record StatsBar(string Label, DateTime Start, IReadOnlyList<double> Values)
{
    public double Total => Values.Sum();
}

/// <summary>Ligne de l'arborescence groupe / projet / environnement, avec son niveau d'indentation.</summary>
public sealed record StatsTreeRow(int Level, string Name, long Tokens);

/// <summary>Ligne modèle et effort : tokens, réponses, sortie moyenne par réponse.</summary>
public sealed record StatsEffortRow(string Model, string Effort, long Tokens, long Responses, double OutputPerResponse);

/// <summary>Session du classement : identifiant HAICtor quand HAICtor la connaît (double-clic pour l'ouvrir).</summary>
public sealed record StatsSessionRow(string SessionId, Guid? HaictorId, string Name, string Place, long Tokens);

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
            foreach (var id in session.CodexThreads().Prepend(session.ClaudeSessionId.ToString()))
                _sessions[id] = (session.Id, session.Name, project.Environments.Count > 1 ? [.. path, environment.Name] : path);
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
    IReadOnlyList<StatsModel> Models,
    IReadOnlyList<StatsTreeRow> Tree,
    IReadOnlyList<StatsEffortRow> Efforts,
    IReadOnlyList<StatsSessionRow> Sessions,
    IReadOnlyList<GaugeReading> FiveHour,
    IReadOnlyList<GaugeReading> Week,
    IReadOnlyList<GaugeReading> CodexFiveHour,
    IReadOnlyList<GaugeReading> CodexWeek,
    long Tokens,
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

        // Jetons par barre et par modèle : le nom affiché fusionne les variantes d'un même modèle, aucun modèle n'est
        // écarté, tarif connu ou non. Les modèles sont rangés du plus consommé au moins consommé.
        var byBucket = new Dictionary<int, Dictionary<string, long>>();
        var totals = new Dictionary<string, long>();
        foreach (var row in database.Totals(UsageGrouping.Day, from))
        {
            if (!DateTime.TryParseExact(row.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                continue;
            var index = buckets.IndexOf(BucketOf(period, day));
            if (index < 0)
                continue;
            var name = ModelPricing.DisplayName(row.Model);
            totals[name] = totals.GetValueOrDefault(name) + row.Tokens.Total;
            if (!byBucket.TryGetValue(index, out var bucket))
                byBucket[index] = bucket = new Dictionary<string, long>();
            bucket[name] = bucket.GetValueOrDefault(name) + row.Tokens.Total;
        }
        var ranked = totals.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var colors = database.ModelColors([.. ranked.Select(pair => pair.Key)]);
        var models = ranked.Select(pair => new StatsModel(pair.Key, colors[pair.Key], pair.Value)).ToList();
        var bars = buckets.Select((start, i) =>
        {
            var bucket = byBucket.GetValueOrDefault(i);
            return new StatsBar(Label(period, start), start, models.Select(model =>
                (double)(bucket is null ? 0 : bucket.GetValueOrDefault(model.Name))).ToList());
        }).ToList();

        var bySession = database.Totals(UsageGrouping.Session, from);
        var known = database.Sessions(bySession.Select(row => row.Key));
        var sessions = bySession.GroupBy(row => row.Key).Select(group =>
        {
            var row = known.GetValueOrDefault(group.Key);
            var path = places.PathOf(group.Key, row?.WorkingDirectory);
            var haictor = places.HaictorSession(group.Key);
            return (Path: path, Row: new StatsSessionRow(group.Key, haictor?.Id, haictor?.Name ?? row?.Title ?? ShortId(group.Key),
                string.Join(" / ", path), group.Sum(r => r.Tokens.Total)));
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
        return new StatisticsReport(bars, models, BuildTree(sessions), efforts,
            sessions.Select(s => s.Row).OrderByDescending(row => row.Tokens).Take(HeaviestCount).ToList(), fiveHour, week,
            database.Gauges(GaugeKind.FiveHour, fiveHourFrom, now, SessionProvider.Codex),
            database.Gauges(GaugeKind.SevenDay, weekFrom, now, SessionProvider.Codex),
            sessions.Sum(s => s.Row.Tokens), now, weekFrom,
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
            foreach (var child in node.Children.Values.OrderByDescending(child => child.Tokens))
            {
                rows.Add(new StatsTreeRow(level, child.Name, child.Tokens));
                Flatten(child, level + 1);
            }
        }
    }

    private sealed class Node(string name)
    {
        public string Name { get; } = name;
        public Dictionary<string, Node> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
        public long Tokens { get; private set; }

        public Node Child(string childName) =>
            Children.TryGetValue(childName, out var child) ? child : Children[childName] = new Node(childName);

        public void Add(StatsSessionRow row) => Tokens += row.Tokens;
    }
}
