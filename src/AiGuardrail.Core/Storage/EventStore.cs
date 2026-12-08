using System.Text.Json;
using AiGuardrail.Core.Ingest;
using Microsoft.Data.Sqlite;

namespace AiGuardrail.Core.Storage;

public sealed record SessionRow(
    string Client,
    string SessionId,
    string? Location,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    string? StartSource,
    string? EndReason,
    string? Cwd,
    int PromptCount,
    long InputTokens,
    long OutputTokens);

public sealed record EventRow(
    long Id,
    DateTimeOffset Timestamp,
    string Client,
    string? Location,
    EventSource Source,
    EventKind Kind,
    string RawName,
    string? SessionId,
    string? Cwd,
    string? ToolName,
    IReadOnlyList<string> Paths,
    string? Model,
    long? InputTokens,
    long? OutputTokens,
    string? Skill);

public sealed record StoreCounts(long Sessions, long Prompts, long Events, long ModelCalls);

/// <summary>
/// SQLite store in %LOCALAPPDATA%\AiGuardrailData\ai-guardrail.db with the tables session, prompt, event and
/// token_usage. Prompt texts live only in <c>prompt</c>; tool arguments are never stored, only their paths.
/// </summary>
public sealed class EventStore : IDisposable
{
    public const int SchemaVersion = 1;

    private readonly string _connectionString;
    private readonly Lock _writeLock = new();

    public EventStore(string databaseFile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databaseFile))!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databaseFile,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
        }.ToString();
        Migrate();
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        using var pragma = c.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return c;
    }

    private void Migrate()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode = WAL;";
        cmd.ExecuteNonQuery();
        var version = QueryVersion(c);
        if (version > SchemaVersion)
        {
            throw new InvalidOperationException($"Database schema {version} is newer than this version supports ({SchemaVersion}).");
        }

        if (version == SchemaVersion)
        {
            return;
        }

        using var tx = c.BeginTransaction();
        using var create = c.CreateCommand();
        create.Transaction = tx;
        create.CommandText = """
            CREATE TABLE IF NOT EXISTS session (
                id INTEGER PRIMARY KEY,
                client TEXT NOT NULL,
                session_id TEXT NOT NULL,
                location TEXT,
                first_seen INTEGER NOT NULL,
                last_seen INTEGER NOT NULL,
                started_at INTEGER,
                ended_at INTEGER,
                start_source TEXT,
                end_reason TEXT,
                cwd TEXT,
                UNIQUE (client, session_id)
            );
            CREATE TABLE IF NOT EXISTS prompt (
                id INTEGER PRIMARY KEY,
                session_ref INTEGER REFERENCES session(id) ON DELETE CASCADE,
                at INTEGER NOT NULL,
                cwd TEXT,
                text TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_prompt_at ON prompt(at);
            CREATE TABLE IF NOT EXISTS event (
                id INTEGER PRIMARY KEY,
                session_ref INTEGER REFERENCES session(id) ON DELETE SET NULL,
                at INTEGER NOT NULL,
                received_at INTEGER NOT NULL,
                client TEXT NOT NULL,
                location TEXT,
                source TEXT NOT NULL,
                kind TEXT NOT NULL,
                raw_name TEXT NOT NULL,
                session_id TEXT,
                cwd TEXT,
                tool_name TEXT,
                paths TEXT,
                model TEXT,
                skill TEXT,
                reason TEXT,
                error TEXT,
                agent_id TEXT,
                trace_id TEXT,
                span_id TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_event_at ON event(at);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_event_span ON event(trace_id, span_id) WHERE span_id IS NOT NULL;
            CREATE TABLE IF NOT EXISTS token_usage (
                id INTEGER PRIMARY KEY,
                event_ref INTEGER NOT NULL REFERENCES event(id) ON DELETE CASCADE,
                session_ref INTEGER REFERENCES session(id) ON DELETE SET NULL,
                at INTEGER NOT NULL,
                client TEXT NOT NULL,
                session_id TEXT,
                model TEXT,
                skill TEXT,
                input_tokens INTEGER NOT NULL DEFAULT 0,
                output_tokens INTEGER NOT NULL DEFAULT 0,
                cache_read_tokens INTEGER NOT NULL DEFAULT 0,
                cache_write_tokens INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS ix_token_at ON token_usage(at);
            PRAGMA user_version = 1;
            """;
        create.ExecuteNonQuery();
        tx.Commit();
    }

    private static long QueryVersion(SqliteConnection c)
    {
        using var v = c.CreateCommand();
        v.CommandText = "PRAGMA user_version;";
        return (long)v.ExecuteScalar()!;
    }

    /// <summary>Stores the events in one transaction; returns the number of new events (OTel duplicates are skipped).</summary>
    public int Add(IReadOnlyList<IngestEvent> events, DateTimeOffset receivedAt)
    {
        if (events.Count == 0)
        {
            return 0;
        }

        lock (_writeLock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            var added = 0;
            foreach (var e in events)
            {
                if (AddOne(c, tx, e, receivedAt))
                {
                    added++;
                }
            }

            tx.Commit();
            return added;
        }
    }

    private static bool AddOne(SqliteConnection c, SqliteTransaction tx, IngestEvent e, DateTimeOffset receivedAt)
    {
        var at = e.Timestamp.ToUnixTimeMilliseconds();
        long? sessionRef = null;
        if (!string.IsNullOrEmpty(e.SessionId))
        {
            using var up = c.CreateCommand();
            up.Transaction = tx;
            up.CommandText = """
                INSERT INTO session (client, session_id, location, first_seen, last_seen, started_at, ended_at, start_source, end_reason, cwd)
                VALUES ($client, $sid, $loc, $at, $at, $started, $ended, $src, $reason, $cwd)
                ON CONFLICT (client, session_id) DO UPDATE SET
                    location = COALESCE(session.location, excluded.location),
                    first_seen = MIN(session.first_seen, excluded.first_seen),
                    last_seen = MAX(session.last_seen, excluded.last_seen),
                    started_at = COALESCE(excluded.started_at, session.started_at),
                    ended_at = COALESCE(excluded.ended_at, session.ended_at),
                    start_source = COALESCE(excluded.start_source, session.start_source),
                    end_reason = COALESCE(excluded.end_reason, session.end_reason),
                    cwd = COALESCE(session.cwd, excluded.cwd)
                RETURNING id;
                """;
            up.Parameters.AddWithValue("$client", e.Client);
            up.Parameters.AddWithValue("$sid", e.SessionId);
            up.Parameters.AddWithValue("$loc", (object?)e.Location ?? DBNull.Value);
            up.Parameters.AddWithValue("$at", at);
            up.Parameters.AddWithValue("$started", e.Kind == EventKind.SessionStart ? at : DBNull.Value);
            up.Parameters.AddWithValue("$ended", e.Kind == EventKind.SessionEnd ? at : DBNull.Value);
            up.Parameters.AddWithValue("$src", (object?)e.StartSource ?? DBNull.Value);
            up.Parameters.AddWithValue("$reason", e.Kind == EventKind.SessionEnd ? (object?)e.Reason ?? DBNull.Value : DBNull.Value);
            up.Parameters.AddWithValue("$cwd", (object?)e.Cwd ?? DBNull.Value);
            sessionRef = (long)up.ExecuteScalar()!;
        }

        using var ins = c.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = """
            INSERT INTO event (session_ref, at, received_at, client, location, source, kind, raw_name, session_id, cwd, tool_name, paths, model, skill, reason, error, agent_id, trace_id, span_id)
            VALUES ($sref, $at, $recv, $client, $loc, $source, $kind, $raw, $sid, $cwd, $tool, $paths, $model, $skill, $reason, $error, $agent, $trace, $span)
            ON CONFLICT DO NOTHING
            RETURNING id;
            """;
        ins.Parameters.AddWithValue("$sref", (object?)sessionRef ?? DBNull.Value);
        ins.Parameters.AddWithValue("$at", at);
        ins.Parameters.AddWithValue("$recv", receivedAt.ToUnixTimeMilliseconds());
        ins.Parameters.AddWithValue("$client", e.Client);
        ins.Parameters.AddWithValue("$loc", (object?)e.Location ?? DBNull.Value);
        ins.Parameters.AddWithValue("$source", e.Source.ToString());
        ins.Parameters.AddWithValue("$kind", e.Kind.ToString());
        ins.Parameters.AddWithValue("$raw", e.RawName);
        ins.Parameters.AddWithValue("$sid", (object?)e.SessionId ?? DBNull.Value);
        ins.Parameters.AddWithValue("$cwd", (object?)e.Cwd ?? DBNull.Value);
        ins.Parameters.AddWithValue("$tool", (object?)e.ToolName ?? DBNull.Value);
        ins.Parameters.AddWithValue("$paths", e.Paths.Count == 0 ? DBNull.Value : JsonSerializer.Serialize(e.Paths));
        ins.Parameters.AddWithValue("$model", (object?)e.Model ?? DBNull.Value);
        ins.Parameters.AddWithValue("$skill", (object?)e.Skill ?? DBNull.Value);
        ins.Parameters.AddWithValue("$reason", (object?)e.Reason ?? DBNull.Value);
        ins.Parameters.AddWithValue("$error", (object?)Truncate(e.Error, 500) ?? DBNull.Value);
        ins.Parameters.AddWithValue("$agent", (object?)e.AgentId ?? DBNull.Value);
        ins.Parameters.AddWithValue("$trace", (object?)e.TraceId ?? DBNull.Value);
        ins.Parameters.AddWithValue("$span", (object?)e.SpanId ?? DBNull.Value);
        var eventId = ins.ExecuteScalar();
        if (eventId is null)
        {
            return false; // same OTel span delivered twice
        }

        if (!string.IsNullOrEmpty(e.Prompt))
        {
            using var p = c.CreateCommand();
            p.Transaction = tx;
            p.CommandText = "INSERT INTO prompt (session_ref, at, cwd, text) VALUES ($sref, $at, $cwd, $text);";
            p.Parameters.AddWithValue("$sref", (object?)sessionRef ?? DBNull.Value);
            p.Parameters.AddWithValue("$at", at);
            p.Parameters.AddWithValue("$cwd", (object?)e.Cwd ?? DBNull.Value);
            p.Parameters.AddWithValue("$text", e.Prompt);
            p.ExecuteNonQuery();
        }

        if (e.Kind == EventKind.ModelCall && (e.InputTokens is not null || e.OutputTokens is not null))
        {
            using var t = c.CreateCommand();
            t.Transaction = tx;
            t.CommandText = """
                INSERT INTO token_usage (event_ref, session_ref, at, client, session_id, model, skill, input_tokens, output_tokens, cache_read_tokens, cache_write_tokens)
                VALUES ($eref, $sref, $at, $client, $sid, $model, $skill, $in, $out, $cr, $cw);
                """;
            t.Parameters.AddWithValue("$eref", (long)eventId);
            t.Parameters.AddWithValue("$sref", (object?)sessionRef ?? DBNull.Value);
            t.Parameters.AddWithValue("$at", at);
            t.Parameters.AddWithValue("$client", e.Client);
            t.Parameters.AddWithValue("$sid", (object?)e.SessionId ?? DBNull.Value);
            t.Parameters.AddWithValue("$model", (object?)e.Model ?? DBNull.Value);
            t.Parameters.AddWithValue("$skill", (object?)e.Skill ?? DBNull.Value);
            t.Parameters.AddWithValue("$in", e.InputTokens ?? 0);
            t.Parameters.AddWithValue("$out", e.OutputTokens ?? 0);
            t.Parameters.AddWithValue("$cr", e.CacheReadTokens ?? 0);
            t.Parameters.AddWithValue("$cw", e.CacheWriteTokens ?? 0);
            t.ExecuteNonQuery();
        }

        return true;
    }

    private static string? Truncate(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    /// <summary>Deletes prompts, events, token rows and sessions older than <paramref name="cutoff"/>.</summary>
    public int PurgeOlderThan(DateTimeOffset cutoff)
    {
        var ms = cutoff.ToUnixTimeMilliseconds();
        lock (_writeLock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.Parameters.AddWithValue("$cut", ms);
            cmd.CommandText = """
                DELETE FROM prompt WHERE at < $cut;
                DELETE FROM token_usage WHERE at < $cut;
                DELETE FROM event WHERE at < $cut;
                DELETE FROM session WHERE last_seen < $cut;
                """;
            var n = cmd.ExecuteNonQuery();
            tx.Commit();
            return n;
        }
    }

    public StoreCounts Counts()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT (SELECT COUNT(*) FROM session), (SELECT COUNT(*) FROM prompt), (SELECT COUNT(*) FROM event),
                   (SELECT COUNT(*) FROM token_usage);
            """;
        using var r = cmd.ExecuteReader();
        r.Read();
        return new StoreCounts(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3));
    }

    /// <summary>Most recently active sessions first.</summary>
    public IReadOnlyList<SessionRow> ListSessions(int limit = 100)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT s.client, s.session_id, s.location, s.first_seen, s.last_seen, s.started_at, s.ended_at,
                   s.start_source, s.end_reason, s.cwd,
                   (SELECT COUNT(*) FROM prompt p WHERE p.session_ref = s.id),
                   (SELECT COALESCE(SUM(input_tokens), 0) FROM token_usage t WHERE t.session_ref = s.id),
                   (SELECT COALESCE(SUM(output_tokens), 0) FROM token_usage t WHERE t.session_ref = s.id)
            FROM session s ORDER BY s.last_seen DESC, s.id DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));
        using var r = cmd.ExecuteReader();
        var rows = new List<SessionRow>();
        while (r.Read())
        {
            rows.Add(new SessionRow(r.GetString(0), r.GetString(1), NullStr(r, 2), Ms(r.GetInt64(3)), Ms(r.GetInt64(4)),
                NullMs(r, 5), NullMs(r, 6), NullStr(r, 7), NullStr(r, 8), NullStr(r, 9), r.GetInt32(10), r.GetInt64(11), r.GetInt64(12)));
        }

        return rows;
    }

    /// <summary>Newest events first; <paramref name="afterId"/> returns only events stored after that id.</summary>
    public IReadOnlyList<EventRow> RecentEvents(int limit = 100, long afterId = 0)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT e.id, e.at, e.client, e.location, e.source, e.kind, e.raw_name, e.session_id, e.cwd, e.tool_name, e.paths,
                   e.model, t.input_tokens, t.output_tokens, e.skill
            FROM event e LEFT JOIN token_usage t ON t.event_ref = e.id
            WHERE e.id > $after ORDER BY e.id DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$after", afterId);
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));
        using var r = cmd.ExecuteReader();
        var rows = new List<EventRow>();
        while (r.Read())
        {
            rows.Add(new EventRow(r.GetInt64(0), Ms(r.GetInt64(1)), r.GetString(2), NullStr(r, 3),
                Enum.Parse<EventSource>(r.GetString(4)), Enum.TryParse<EventKind>(r.GetString(5), out var k) ? k : EventKind.Other,
                r.GetString(6), NullStr(r, 7), NullStr(r, 8), NullStr(r, 9),
                r.IsDBNull(10) ? [] : JsonSerializer.Deserialize<List<string>>(r.GetString(10)) ?? [],
                NullStr(r, 11), r.IsDBNull(12) ? null : r.GetInt64(12), r.IsDBNull(13) ? null : r.GetInt64(13), NullStr(r, 14)));
        }

        return rows;
    }

    /// <summary>Prompt texts of a session, oldest first (for the sessions view and the retention test).</summary>
    public IReadOnlyList<(DateTimeOffset At, string Text)> Prompts(string client, string sessionId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT p.at, p.text FROM prompt p JOIN session s ON s.id = p.session_ref
            WHERE s.client = $client AND s.session_id = $sid ORDER BY p.at, p.id;
            """;
        cmd.Parameters.AddWithValue("$client", client);
        cmd.Parameters.AddWithValue("$sid", sessionId);
        using var r = cmd.ExecuteReader();
        var rows = new List<(DateTimeOffset, string)>();
        while (r.Read())
        {
            rows.Add((Ms(r.GetInt64(0)), r.GetString(1)));
        }

        return rows;
    }

    private static DateTimeOffset Ms(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms);

    private static DateTimeOffset? NullMs(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : Ms(r.GetInt64(i));

    private static string? NullStr(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
    }
}
