using System.Text.Json;
using Microsoft.Data.Sqlite;
using Skyfall.Core.Agent;

namespace Skyfall.Core.Data;

public sealed record StepRecord(int Index, string Line, string Description, StepState State, string? Message,
    int See, int Think, int Check, int WaitForYou, int Act);

public sealed record TaskRecord(
    Guid Id,
    string Request,
    AgentMode Mode,
    string Provider,
    TaskOutcome Outcome,
    string Summary,
    string? Answer,
    DateTimeOffset Started,
    TimeSpan Duration,
    IReadOnlyList<StepRecord> Steps)
{
    public static TaskRecord From(TaskRequest req, string provider, TaskResult result, DateTimeOffset started) => new(
        req.Id, req.Text, req.Mode, provider, result.Outcome, result.Summary, result.Answer, started, result.Duration,
        result.Steps.Select(s => new StepRecord(s.Index, s.Line, s.Description, s.State, s.Message,
            s.Timing?.See ?? 0, s.Timing?.Think ?? 0, s.Timing?.Check ?? 0, s.Timing?.WaitForYou ?? 0, s.Timing?.Act ?? 0)).ToList());
}

/// <summary>Finished tasks in a local SQLite database, searchable by request, summary and step text.</summary>
public sealed class HistoryStore : IDisposable
{
    public const int Keep = 500;
    private readonly SqliteConnection _db;
    private readonly object _lock = new();

    public HistoryStore(string? path = null)
    {
        var file = path ?? SkyfallPaths.Database;
        if (file != ":memory:") Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        _db.Open();
        Exec("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS tasks (
                id TEXT PRIMARY KEY, request TEXT NOT NULL, mode TEXT NOT NULL, provider TEXT NOT NULL,
                outcome TEXT NOT NULL, summary TEXT NOT NULL, answer TEXT, started TEXT NOT NULL,
                duration_ms INTEGER NOT NULL, steps TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS tasks_started ON tasks(started);
            CREATE VIRTUAL TABLE IF NOT EXISTS tasks_fts USING fts5(id UNINDEXED, request, summary, steps, tokenize='unicode61');
            """);
    }

    public void Save(TaskRecord t)
    {
        var steps = JsonSerializer.Serialize(t.Steps);
        var stepText = string.Join(" ", t.Steps.Select(s => s.Description + " " + s.Message));
        lock (_lock)
        {
            using var tx = _db.BeginTransaction();
            Exec("""
                INSERT OR REPLACE INTO tasks (id, request, mode, provider, outcome, summary, answer, started, duration_ms, steps)
                VALUES ($id, $request, $mode, $provider, $outcome, $summary, $answer, $started, $duration, $steps)
                """, tx,
                ("$id", t.Id.ToString()), ("$request", t.Request), ("$mode", t.Mode.ToString()), ("$provider", t.Provider),
                ("$outcome", t.Outcome.ToString()), ("$summary", t.Summary), ("$answer", (object?)t.Answer ?? DBNull.Value),
                ("$started", t.Started.ToString("O")), ("$duration", (long)t.Duration.TotalMilliseconds), ("$steps", steps));
            Exec("DELETE FROM tasks_fts WHERE id = $id", tx, ("$id", t.Id.ToString()));
            Exec("INSERT INTO tasks_fts (id, request, summary, steps) VALUES ($id, $r, $s, $st)", tx,
                ("$id", t.Id.ToString()), ("$r", t.Request), ("$s", t.Summary + " " + t.Answer), ("$st", stepText));
            Exec("""
                DELETE FROM tasks_fts WHERE id IN (SELECT id FROM tasks ORDER BY started DESC LIMIT -1 OFFSET $keep);
                DELETE FROM tasks WHERE id IN (SELECT id FROM tasks ORDER BY started DESC LIMIT -1 OFFSET $keep);
                """, tx, ("$keep", Keep));
            tx.Commit();
        }
    }

    public IReadOnlyList<TaskRecord> Recent(int limit = 50) =>
        Query("SELECT * FROM tasks ORDER BY started DESC LIMIT $limit", ("$limit", limit));

    /// <summary>Full-text search over requests, summaries and steps.</summary>
    public IReadOnlyList<TaskRecord> Search(string text, int limit = 100)
    {
        var terms = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(w => "\"" + w.Replace("\"", "\"\"") + "\"*");
        var match = string.Join(" ", terms);
        if (match.Length == 0) return Recent(limit);
        return Query("""
            SELECT t.* FROM tasks_fts f JOIN tasks t ON t.id = f.id
            WHERE tasks_fts MATCH $q ORDER BY t.started DESC LIMIT $limit
            """, ("$q", match), ("$limit", limit));
    }

    public TaskRecord? Get(Guid id) => Query("SELECT * FROM tasks WHERE id = $id", ("$id", id.ToString())).FirstOrDefault();

    public void Delete(Guid id)
    {
        lock (_lock)
        {
            Exec("DELETE FROM tasks WHERE id = $id", null, ("$id", id.ToString()));
            Exec("DELETE FROM tasks_fts WHERE id = $id", null, ("$id", id.ToString()));
        }
    }

    public void Clear()
    {
        lock (_lock) Exec("DELETE FROM tasks; DELETE FROM tasks_fts;");
    }

    public void ExportJson(string path)
    {
        var all = Query("SELECT * FROM tasks ORDER BY started DESC");
        File.WriteAllText(path, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
    }

    private List<TaskRecord> Query(string sql, params (string, object)[] args)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v);
            using var r = cmd.ExecuteReader();
            var list = new List<TaskRecord>();
            while (r.Read())
            {
                list.Add(new TaskRecord(
                    Guid.Parse(r.GetString(r.GetOrdinal("id"))),
                    r.GetString(r.GetOrdinal("request")),
                    Enum.Parse<AgentMode>(r.GetString(r.GetOrdinal("mode"))),
                    r.GetString(r.GetOrdinal("provider")),
                    Enum.Parse<TaskOutcome>(r.GetString(r.GetOrdinal("outcome"))),
                    r.GetString(r.GetOrdinal("summary")),
                    r.IsDBNull(r.GetOrdinal("answer")) ? null : r.GetString(r.GetOrdinal("answer")),
                    DateTimeOffset.Parse(r.GetString(r.GetOrdinal("started")), System.Globalization.CultureInfo.InvariantCulture),
                    TimeSpan.FromMilliseconds(r.GetInt64(r.GetOrdinal("duration_ms"))),
                    JsonSerializer.Deserialize<List<StepRecord>>(r.GetString(r.GetOrdinal("steps"))) ?? []));
            }
            return list;
        }
    }

    private void Exec(string sql, SqliteTransaction? tx = null, params (string, object)[] args)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v);
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => _db.Dispose();
}
