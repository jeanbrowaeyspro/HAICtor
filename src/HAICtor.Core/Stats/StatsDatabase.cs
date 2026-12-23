using HAICtor.Core.Model;
using Microsoft.Data.Sqlite;

namespace HAICtor.Core.Stats;

/// <summary>Position lue d'un fichier .jsonl, effort en cours à cette position, taille et date du fichier à la lecture.</summary>
public sealed record FileState(long Offset, string? Effort, long Length, DateTime WriteTimeUtc);

/// <summary>Session connue : dossier de travail, dossier de config de Claude Code, titre.</summary>
public sealed record SessionRow(string SessionId, string? WorkingDirectory, string? ConfigDirectory, string? Title);

/// <summary>Relevé d'une jauge : heure, % consommé, heure de remise à zéro.</summary>
public sealed record GaugeReading(DateTimeOffset At, double Percent, DateTimeOffset? ResetsAt);

/// <summary>Dépense d'une réponse : heure et coût en dollars au tarif de l'API.</summary>
public readonly record struct Spending(DateTimeOffset At, double Cost);

/// <summary>Session trouvée par la recherche dans les conversations : extrait et heure du message trouvé le plus récent.</summary>
public sealed record TextHit(string SessionId, string Excerpt, DateTimeOffset At);

/// <summary>Fenêtre d'une jauge.</summary>
public enum GaugeKind
{
    FiveHour,
    SevenDay,
}

/// <summary>Regroupement des totaux.</summary>
public enum UsageGrouping
{
    None,

    /// <summary>Jour local (AAAA-MM-JJ).</summary>
    Day,
    Session,
    WorkingDirectory,
    Effort,

    /// <summary>Sous-agent ("" pour la session elle-même).</summary>
    Agent,
}

/// <summary>Total d'un regroupement pour un modèle : tokens et nombre de réponses.</summary>
public sealed record UsageRow(string Key, string Model, bool Fast, TokenCounts Tokens, long Responses)
{
    public double? Cost => ModelPricing.Cost(Model, Tokens, Fast);
}

/// <summary>
/// Base SQLite des statistiques (%LOCALAPPDATA%\HAICtor\stats.db) : une ligne par réponse, sessions, sous-agents,
/// positions lues des fichiers .jsonl, relevés des jauges. Une connexion par opération (réservoir de Microsoft.Data.Sqlite,
/// journal WAL) : l'indexation en tâche de fond et les lectures de l'interface ne se bloquent pas.
/// </summary>
public sealed class StatsDatabase
{
    /// <summary>Relevés gardés en détail ; au-delà, un par heure.</summary>
    public static readonly TimeSpan DetailedGauges = TimeSpan.FromDays(30);

    /// <summary>Couleurs de séries du thème (ThemeManager) : au-delà, les couleurs se répètent.</summary>
    public const int ModelColorCount = 10;

    private static readonly object ColorLock = new();

    private readonly string _connectionString;

    public StatsDatabase(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 30 }.ToString();
        using var connection = Open();
        var hadTexts = Exists(connection, "messages");
        Execute(connection, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS responses(
                message_id TEXT PRIMARY KEY, session_id TEXT NOT NULL, agent_id TEXT, at INTEGER NOT NULL,
                model TEXT NOT NULL, effort TEXT, input INTEGER NOT NULL, cache_read INTEGER NOT NULL,
                cache_write_5m INTEGER NOT NULL, cache_write_1h INTEGER NOT NULL, output INTEGER NOT NULL,
                thinking INTEGER NOT NULL, fast INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS responses_at ON responses(at);
            CREATE INDEX IF NOT EXISTS responses_session ON responses(session_id);
            CREATE TABLE IF NOT EXISTS sessions(
                session_id TEXT PRIMARY KEY, working_directory TEXT, config_directory TEXT, title TEXT);
            CREATE TABLE IF NOT EXISTS agents(agent_id TEXT PRIMARY KEY, session_id TEXT, agent_type TEXT);
            CREATE TABLE IF NOT EXISTS files(
                path TEXT PRIMARY KEY, offset INTEGER NOT NULL, effort TEXT, length INTEGER NOT NULL, write_time INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS gauges(
                kind INTEGER NOT NULL, at INTEGER NOT NULL, percent REAL NOT NULL, resets_at INTEGER,
                PRIMARY KEY(kind, at));
            CREATE TABLE IF NOT EXISTS model_colors(
                name TEXT PRIMARY KEY, color INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS messages(
                id INTEGER PRIMARY KEY, path TEXT NOT NULL, offset INTEGER NOT NULL, part INTEGER NOT NULL,
                session_id TEXT NOT NULL, at INTEGER NOT NULL, from_user INTEGER NOT NULL, text TEXT NOT NULL,
                UNIQUE(path, offset, part));
            CREATE INDEX IF NOT EXISTS messages_session ON messages(session_id);
            CREATE VIRTUAL TABLE IF NOT EXISTS messages_fts USING fts5(
                text, content='messages', content_rowid='id', tokenize='unicode61 remove_diacritics 2');
            CREATE TRIGGER IF NOT EXISTS messages_added AFTER INSERT ON messages BEGIN
                INSERT INTO messages_fts(rowid, text) VALUES(new.id, new.text);
            END;
            CREATE TRIGGER IF NOT EXISTS messages_removed AFTER DELETE ON messages BEGIN
                INSERT INTO messages_fts(messages_fts, rowid, text) VALUES('delete', old.id, old.text);
            END;
            """);
        // Base d'une version sans recherche : tous les fichiers sont relus pour indexer leurs textes (les réponses déjà
        // connues ne changent pas, une même réponse relue garde ses compteurs).
        if (!hadTexts)
            Execute(connection, "DELETE FROM files");
    }

    private static bool Exists(SqliteConnection connection, string table)
    {
        using var command = Command(connection, "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name", ("$name", table));
        return command.ExecuteScalar() is not null;
    }

    public FileState? GetFile(string path)
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT offset, effort, length, write_time FROM files WHERE path = $path", ("$path", path));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new FileState(reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt64(2),
                new DateTime(reader.GetInt64(3), DateTimeKind.Utc))
            : null;
    }

    /// <summary>
    /// Enregistre, en une transaction, les réponses lues dans un fichier, sa session, son sous-agent, les textes de sa
    /// conversation et sa nouvelle position. Réponse déjà connue (session reprise, fichier relu) : plus grands compteurs
    /// gardés, session d'origine gardée. Texte déjà connu (même ligne du même fichier) : gardé tel quel.
    /// </summary>
    /// <param name="restarted">Fichier relu depuis le début (il a raccourci) : ses textes enregistrés sont remplacés.</param>
    public void Save(string path, FileState state, IReadOnlyList<UsageRecord> records, SessionRow? session = null,
        (string AgentId, string SessionId, string? AgentType)? agent = null, IReadOnlyList<ConversationText>? texts = null,
        bool restarted = false)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        if (restarted)
            Execute(connection, "DELETE FROM messages WHERE path = $path", ("$path", path));
        if (texts is not null && session is not null)
            SaveTexts(connection, path, session.SessionId, texts);
        foreach (var record in records)
        {
            var t = record.Tokens;
            Execute(connection, """
                INSERT INTO responses VALUES($id, $session, $agent, $at, $model, $effort, $input, $read, $w5, $w1, $output, $thinking, $fast)
                ON CONFLICT(message_id) DO UPDATE SET
                    effort = COALESCE(effort, excluded.effort), input = max(input, excluded.input),
                    cache_read = max(cache_read, excluded.cache_read), cache_write_5m = max(cache_write_5m, excluded.cache_write_5m),
                    cache_write_1h = max(cache_write_1h, excluded.cache_write_1h), output = max(output, excluded.output),
                    thinking = max(thinking, excluded.thinking), fast = max(fast, excluded.fast)
                """,
                ("$id", record.MessageId), ("$session", record.SessionId), ("$agent", record.AgentId),
                ("$at", record.At.ToUnixTimeMilliseconds()), ("$model", record.Model), ("$effort", record.Effort),
                ("$input", t.Input), ("$read", t.CacheRead), ("$w5", t.CacheWrite5m), ("$w1", t.CacheWrite1h),
                ("$output", t.Output), ("$thinking", t.Thinking), ("$fast", record.Fast ? 1 : 0));
        }
        if (session is not null)
            Execute(connection, """
                INSERT INTO sessions VALUES($id, $cwd, $config, $title)
                ON CONFLICT(session_id) DO UPDATE SET
                    working_directory = COALESCE(excluded.working_directory, working_directory),
                    config_directory = COALESCE(excluded.config_directory, config_directory),
                    title = COALESCE(excluded.title, title)
                """,
                ("$id", session.SessionId), ("$cwd", session.WorkingDirectory), ("$config", session.ConfigDirectory), ("$title", session.Title));
        if (agent is { } a)
            Execute(connection, "INSERT OR REPLACE INTO agents VALUES($id, $session, $type)",
                ("$id", a.AgentId), ("$session", a.SessionId), ("$type", a.AgentType));
        Execute(connection, "INSERT OR REPLACE INTO files VALUES($path, $offset, $effort, $length, $time)",
            ("$path", path), ("$offset", state.Offset), ("$effort", state.Effort), ("$length", state.Length), ("$time", state.WriteTimeUtc.Ticks));
        transaction.Commit();
    }

    private static void SaveTexts(SqliteConnection connection, string path, string sessionId, IReadOnlyList<ConversationText> texts)
    {
        var part = 0;
        long? lineOffset = null;
        foreach (var text in texts)
        {
            part = text.Offset == lineOffset ? part + 1 : 0;
            lineOffset = text.Offset;
            Execute(connection, """
                INSERT OR IGNORE INTO messages(path, offset, part, session_id, at, from_user, text)
                VALUES($path, $offset, $part, $session, $at, $user, $text)
                """,
                ("$path", path), ("$offset", text.Offset), ("$part", part), ("$session", sessionId),
                ("$at", text.At.ToUnixTimeMilliseconds()), ("$user", text.FromUser ? 1 : 0), ("$text", text.Text));
        }
    }

    /// <summary>
    /// Sessions dont la conversation contient tous les mots cherchés (début de mot, sans tenir compte de la casse ni des
    /// accents) : une par session, avec l'extrait du message trouvé le plus récent, de la plus récente à la plus ancienne.
    /// </summary>
    public IReadOnlyList<TextHit> SearchTexts(string search, int limit = 500)
    {
        if (FullTextQuery(search) is not { } query)
            return [];
        using var connection = Open();
        // Messages trouvés du plus récent au plus ancien, le premier de chaque session donne son extrait.
        using var command = Command(connection, """
            SELECT m.session_id, snippet(messages_fts, 0, '', '', '...', 12), m.at
            FROM messages_fts JOIN messages m ON m.id = messages_fts.rowid
            WHERE messages_fts MATCH $query
            ORDER BY m.at DESC
            LIMIT $rows
            """, ("$query", query), ("$rows", limit * 20));
        using var reader = command.ExecuteReader();
        var hits = new Dictionary<string, TextHit>();
        while (reader.Read() && hits.Count < limit)
            hits.TryAdd(reader.GetString(0),
                new TextHit(reader.GetString(0), Flatten(reader.GetString(1)), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2))));
        return [.. hits.Values];
    }

    /// <summary>Requête FTS5 : chaque mot du texte, entre guillemets et en début de mot ; null s'il n'y a aucun mot.</summary>
    public static string? FullTextQuery(string search)
    {
        var words = new List<string>();
        var word = new System.Text.StringBuilder();
        foreach (var c in search + " ")
        {
            if (char.IsLetterOrDigit(c))
            {
                word.Append(c);
                continue;
            }
            if (word.Length > 0)
                words.Add($"\"{word}\"*");
            word.Clear();
        }
        return words.Count > 0 ? string.Join(' ', words) : null;
    }

    /// <summary>Extrait sur une ligne : retours à la ligne et espaces répétés ramenés à une espace.</summary>
    private static string Flatten(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Totaux regroupés selon <paramref name="grouping"/>, un par modèle (le tarif dépend du modèle), sur
    /// [<paramref name="from"/>, <paramref name="to"/>[ et pour une session si elle est donnée.
    /// </summary>
    public IReadOnlyList<UsageRow> Totals(UsageGrouping grouping, DateTimeOffset? from = null, DateTimeOffset? to = null, string? sessionId = null)
    {
        var key = grouping switch
        {
            UsageGrouping.Day => "date(r.at / 1000, 'unixepoch', 'localtime')",
            UsageGrouping.Session => "r.session_id",
            UsageGrouping.WorkingDirectory => "COALESCE(s.working_directory, '')",
            UsageGrouping.Effort => "COALESCE(r.effort, '')",
            UsageGrouping.Agent => "COALESCE(r.agent_id, '')",
            _ => "''",
        };
        // Seuls les filtres fournis entrent dans le WHERE : un test "$x IS NULL OR ..." empêche SQLite d'employer l'index de la
        // session. Le "+" devant r.at écarte l'index des dates : sur une période large, il est bien plus lent qu'un parcours.
        var filters = new List<string>();
        var parameters = new List<(string, object?)>();
        if (from is { } start)
        {
            filters.Add("+r.at >= $from");
            parameters.Add(("$from", start.ToUnixTimeMilliseconds()));
        }
        if (to is { } end)
        {
            filters.Add("+r.at < $to");
            parameters.Add(("$to", end.ToUnixTimeMilliseconds()));
        }
        if (sessionId is not null)
        {
            filters.Add("r.session_id = $session");
            parameters.Add(("$session", sessionId));
        }
        using var connection = Open();
        using var command = Command(connection, $"""
            SELECT {key} AS k, r.model, r.fast, SUM(r.input), SUM(r.cache_read), SUM(r.cache_write_5m), SUM(r.cache_write_1h),
                SUM(r.output), SUM(r.thinking), COUNT(*)
            FROM responses r LEFT JOIN sessions s ON s.session_id = r.session_id
            {(filters.Count == 0 ? "" : "WHERE " + string.Join(" AND ", filters))}
            GROUP BY k, r.model, r.fast
            """, [.. parameters]);
        using var reader = command.ExecuteReader();
        var rows = new List<UsageRow>();
        while (reader.Read())
            rows.Add(ReadRow(reader, reader.GetString(0)));
        return rows;
    }

    /// <summary>Colonnes 1 à 9 d'une requête de totaux : modèle, rapide, les six compteurs, nombre de réponses.</summary>
    private static UsageRow ReadRow(SqliteDataReader reader, string key) =>
        new(key, reader.GetString(1), reader.GetInt64(2) != 0,
            new TokenCounts(reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7), reader.GetInt64(8)),
            reader.GetInt64(9));

    /// <summary>
    /// Coût en dollars des réponses de chaque période [début, fin[, dans l'ordre (modèles inconnus exclus) : une seule
    /// requête pour toutes les périodes au lieu d'une par période.
    /// </summary>
    public IReadOnlyList<double> Costs(IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> periods)
    {
        var costs = new double[periods.Count];
        using var connection = Open();
        for (var offset = 0; offset < periods.Count; offset += 300)
        {
            var chunk = periods.Skip(offset).Take(300).ToList();
            using var command = Command(connection, $"""
                WITH p(i, f, t) AS (VALUES {string.Join(", ", chunk.Select((_, i) => $"({i}, $f{i}, $t{i})"))})
                SELECT p.i, r.model, r.fast, SUM(r.input), SUM(r.cache_read), SUM(r.cache_write_5m), SUM(r.cache_write_1h),
                    SUM(r.output), SUM(r.thinking), COUNT(*)
                FROM p JOIN responses r ON r.at >= p.f AND r.at < p.t
                GROUP BY p.i, r.model, r.fast
                """,
                [.. chunk.SelectMany((period, i) => new (string, object?)[]
                    { ($"$f{i}", period.From.ToUnixTimeMilliseconds()), ($"$t{i}", period.To.ToUnixTimeMilliseconds()) })]);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                costs[offset + (int)reader.GetInt64(0)] += ReadRow(reader, "").Cost ?? 0;
        }
        return costs;
    }

    /// <summary>Coût en dollars de chaque réponse sur [<paramref name="from"/>, <paramref name="to"/>[, dans l'ordre (modèles inconnus exclus).</summary>
    public IReadOnlyList<Spending> Spending(DateTimeOffset from, DateTimeOffset to)
    {
        using var connection = Open();
        using var command = Command(connection, """
            SELECT at, model, fast, input, cache_read, cache_write_5m, cache_write_1h, output, thinking, 1
            FROM responses WHERE at >= $from AND at < $to ORDER BY at
            """, ("$from", from.ToUnixTimeMilliseconds()), ("$to", to.ToUnixTimeMilliseconds()));
        using var reader = command.ExecuteReader();
        var spending = new List<Spending>();
        while (reader.Read())
            if (ReadRow(reader, "").Cost is { } cost)
                spending.Add(new Spending(DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)).ToLocalTime(), cost));
        return spending;
    }

    /// <summary>Coût en dollars des réponses sur [<paramref name="from"/>, <paramref name="to"/>[ (modèles inconnus exclus).</summary>
    public double Cost(DateTimeOffset from, DateTimeOffset to, string? sessionId = null) =>
        Totals(UsageGrouping.None, from, to, sessionId).Sum(row => row.Cost ?? 0);

    /// <summary>Somme des réponses dont l'identifiant commence par <paramref name="prefix"/> (relevés d'une session Mistral).</summary>
    public TokenCounts TokensWithPrefix(string prefix)
    {
        using var connection = Open();
        // Bornes sur la clé primaire plutôt que LIKE : l'index sert. Le caractère suivant le dernier du préfixe ferme l'intervalle.
        using var command = Command(connection, """
            SELECT COALESCE(SUM(input), 0), COALESCE(SUM(cache_read), 0), COALESCE(SUM(cache_write_5m), 0), COALESCE(SUM(cache_write_1h), 0),
                COALESCE(SUM(output), 0), COALESCE(SUM(thinking), 0)
            FROM responses WHERE message_id >= $from AND message_id < $to
            """, ("$from", prefix), ("$to", prefix[..^1] + (char)(prefix[^1] + 1)));
        using var reader = command.ExecuteReader();
        reader.Read();
        return new TokenCounts(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5));
    }

    /// <summary>
    /// Couleurs des modèles d'un graphique des statistiques, rangés du plus important au moins important : chacun garde
    /// sa couleur mémorisée tant qu'aucun modèle placé avant lui dans ce graphique ne l'a. Sinon (modèle nouveau, ou
    /// couleur déjà prise ici), la plus petite libre dans le graphique, de préférence une qu'aucun modèle n'a encore,
    /// puis mémorisée. Deux modèles d'un même graphique n'ont la même couleur que s'il en compte plus que la palette.
    /// </summary>
    public IReadOnlyDictionary<string, int> ModelColors(IReadOnlyList<string> names)
    {
        lock (ColorLock)
        {
            using var connection = Open();
            var stored = new Dictionary<string, int>();
            using (var command = Command(connection, "SELECT name, color FROM model_colors"))
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                    stored[reader.GetString(0)] = reader.GetInt32(1);
            var colors = new Dictionary<string, int>();
            foreach (var name in names.Distinct())
            {
                if (stored.TryGetValue(name, out var kept) && !colors.ContainsValue(kept))
                {
                    colors[name] = kept;
                    continue;
                }
                var free = Enumerable.Range(0, ModelColorCount).Where(color => !colors.ContainsValue(color)).ToList();
                var chosen = free.Count == 0 ? colors.Count % ModelColorCount : free.FirstOrDefault(color => !stored.ContainsValue(color), free[0]);
                colors[name] = stored[name] = chosen;
                Execute(connection, "INSERT OR REPLACE INTO model_colors VALUES($name, $color)", ("$name", name), ("$color", chosen));
            }
            return colors;
        }
    }

    /// <summary>Identifiants des modèles qui ont répondu au moins une fois.</summary>
    public IReadOnlyList<string> UsedModels()
    {
        var models = new List<string>();
        using var connection = Open();
        using var command = Command(connection, "SELECT DISTINCT model FROM responses");
        using var reader = command.ExecuteReader();
        while (reader.Read())
            models.Add(reader.GetString(0));
        return models;
    }

    /// <summary>Sessions connues parmi <paramref name="sessionIds"/>.</summary>
    public IReadOnlyDictionary<string, SessionRow> Sessions(IEnumerable<string> sessionIds)
    {
        var result = new Dictionary<string, SessionRow>();
        using var connection = Open();
        foreach (var chunk in sessionIds.Distinct().Chunk(500))
        {
            using var command = Command(connection,
                $"SELECT session_id, working_directory, config_directory, title FROM sessions WHERE session_id IN ({string.Join(", ", chunk.Select((_, i) => "$p" + i))})",
                [.. chunk.Select((id, i) => ("$p" + i, (object?)id))]);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetString(0);
                result[id] = new SessionRow(id, NullableText(reader, 1), NullableText(reader, 2), NullableText(reader, 3));
            }
        }
        return result;
    }

    /// <summary>Type de chaque sous-agent de la session.</summary>
    public IReadOnlyDictionary<string, string?> AgentTypes(string sessionId)
    {
        var result = new Dictionary<string, string?>();
        using var connection = Open();
        using var command = Command(connection, "SELECT agent_id, agent_type FROM agents WHERE session_id = $id", ("$id", sessionId));
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result[reader.GetString(0)] = NullableText(reader, 1);
        return result;
    }

    // Clés persistées dans gauges.kind : 0 et 1 désignent aussi les anciens relevés Claude.
    private static int GaugeKey(GaugeKind kind, SessionProvider provider) => (provider, kind) switch
    {
        (SessionProvider.Claude, GaugeKind.FiveHour) => 0,
        (SessionProvider.Claude, GaugeKind.SevenDay) => 1,
        (SessionProvider.Codex, GaugeKind.FiveHour) => 2,
        (SessionProvider.Codex, GaugeKind.SevenDay) => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(provider)),
    };

    /// <summary>Garde un relevé par fournisseur, fenêtre et instant de lecture.</summary>
    public void AddGauge(GaugeKind kind, GaugeReading reading, SessionProvider provider = SessionProvider.Claude)
    {
        using var connection = Open();
        Execute(connection, "INSERT OR REPLACE INTO gauges VALUES($kind, $at, $percent, $reset)",
            ("$kind", GaugeKey(kind, provider)), ("$at", reading.At.ToUnixTimeMilliseconds()), ("$percent", reading.Percent),
            ("$reset", reading.ResetsAt?.ToUnixTimeMilliseconds()));
    }

    /// <summary>Relevés d'une jauge sur [<paramref name="from"/>, <paramref name="to"/>], dans l'ordre.</summary>
    public IReadOnlyList<GaugeReading> Gauges(GaugeKind kind, DateTimeOffset from, DateTimeOffset to,
        SessionProvider provider = SessionProvider.Claude)
    {
        using var connection = Open();
        using var command = Command(connection,
            "SELECT at, percent, resets_at FROM gauges WHERE kind = $kind AND at BETWEEN $from AND $to ORDER BY at",
            ("$kind", GaugeKey(kind, provider)), ("$from", from.ToUnixTimeMilliseconds()), ("$to", to.ToUnixTimeMilliseconds()));
        using var reader = command.ExecuteReader();
        var readings = new List<GaugeReading>();
        while (reader.Read())
            readings.Add(new GaugeReading(DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)).ToLocalTime(), reader.GetDouble(1),
                reader.IsDBNull(2) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)).ToLocalTime()));
        return readings;
    }

    /// <summary>Relevés de plus de <see cref="DetailedGauges"/> ramenés au dernier de chaque heure.</summary>
    public void CompactGauges(DateTimeOffset now)
    {
        using var connection = Open();
        Execute(connection, """
            DELETE FROM gauges WHERE at < $limit AND at NOT IN (
                SELECT MAX(at) FROM gauges g WHERE g.kind = gauges.kind AND g.at < $limit GROUP BY g.at / 3600000)
            """, ("$limit", (now - DetailedGauges).ToUnixTimeMilliseconds()));
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static void Execute(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, sql, parameters);
        command.ExecuteNonQuery();
    }

    private static string? NullableText(SqliteDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
}
