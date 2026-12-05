using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Dude.Core.History;

/// <summary>How a statement ended.</summary>
public enum RunStatus
{
    Succeeded,
    Failed,
    Cancelled,

    /// <summary>Refused by safe mode or by the user at a confirmation.</summary>
    Blocked,
}

/// <summary>One executed statement, as the query history and the SQL log keep it.</summary>
public sealed record HistoryEntry
{
    public long Id { get; init; }

    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;

    public Guid? DataSourceId { get; init; }

    public string? DataSourceName { get; init; }

    public string? Database { get; init; }

    public string? Schema { get; init; }

    public required string Sql { get; init; }

    public TimeSpan Duration { get; init; }

    /// <summary>Rows returned or affected.</summary>
    public long Rows { get; init; }

    public RunStatus Status { get; init; }

    public string? Error { get; init; }

    /// <summary>Where it ran from: a console, a file, a run configuration, the command line.</summary>
    public string? Origin { get; init; }
}

/// <summary>What to look for in the history.</summary>
public sealed record HistoryQuery
{
    public string? Text { get; init; }

    public Guid? DataSourceId { get; init; }

    public string? Database { get; init; }

    public string? Schema { get; init; }

    public DateTimeOffset? From { get; init; }

    public DateTimeOffset? To { get; init; }

    public RunStatus? Status { get; init; }

    public int Limit { get; init; } = 500;

    /// <summary>Only entries of this origin (e.g. one console's).</summary>
    public string? Origin { get; init; }
}

/// <summary>
/// The query history (every statement run, searchable by text, connection, schema and time) and the audit log
/// (an append-only record where each entry's hash covers the previous one, so edits and deletions are detectable).
/// Both live in one SQLite file.
/// </summary>
public sealed class QueryHistory : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly object _lock = new();
    private bool _disposed;

    public QueryHistory(string file)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        _db.Open();
        Execute("""
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS history (
                id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, datasource_id TEXT, datasource TEXT, database TEXT, schema TEXT,
                sql TEXT NOT NULL, duration_ms REAL NOT NULL, rows INTEGER NOT NULL, status INTEGER NOT NULL, error TEXT, origin TEXT);
            CREATE INDEX IF NOT EXISTS history_at ON history(at);
            CREATE TABLE IF NOT EXISTS audit (
                id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, actor TEXT NOT NULL, action TEXT NOT NULL, target TEXT, details TEXT,
                previous_hash TEXT NOT NULL, hash TEXT NOT NULL);
            """);
    }

    /// <summary>Raised after an entry is added (for the live SQL log).</summary>
    public event EventHandler<HistoryEntry>? Added;

    /// <summary>Statements longer than this many characters are not kept (0 keeps all); read at each <see cref="Add"/>.</summary>
    public Func<int> MaxStatementLength { get; set; } = () => 0;

    /// <summary>Entries kept; past it the oldest are deleted (0 keeps all); read at each <see cref="Add"/>.</summary>
    public Func<int> MaxEntries { get; set; } = () => 0;

    /// <summary>Keeps <paramref name="entry"/>; one longer than <see cref="MaxStatementLength"/> is returned unsaved (Id 0).</summary>
    public HistoryEntry Add(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (MaxStatementLength() is > 0 and var max && entry.Sql.Length > max)
        {
            return entry;
        }

        HistoryEntry saved;
        lock (_lock)
        {
            using var command = _db.CreateCommand();
            command.CommandText = """
                INSERT INTO history (at, datasource_id, datasource, database, schema, sql, duration_ms, rows, status, error, origin)
                VALUES ($at, $sid, $source, $db, $schema, $sql, $ms, $rows, $status, $error, $origin);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("$at", Stamp(entry.At));
            command.Parameters.AddWithValue("$sid", (object?)entry.DataSourceId?.ToString("N") ?? DBNull.Value);
            command.Parameters.AddWithValue("$source", (object?)entry.DataSourceName ?? DBNull.Value);
            command.Parameters.AddWithValue("$db", (object?)entry.Database ?? DBNull.Value);
            command.Parameters.AddWithValue("$schema", (object?)entry.Schema ?? DBNull.Value);
            command.Parameters.AddWithValue("$sql", entry.Sql);
            command.Parameters.AddWithValue("$ms", entry.Duration.TotalMilliseconds);
            command.Parameters.AddWithValue("$rows", entry.Rows);
            command.Parameters.AddWithValue("$status", (int)entry.Status);
            command.Parameters.AddWithValue("$error", (object?)entry.Error ?? DBNull.Value);
            command.Parameters.AddWithValue("$origin", (object?)entry.Origin ?? DBNull.Value);
            saved = entry with { Id = (long)command.ExecuteScalar()! };
            if (MaxEntries() is > 0 and var keep)
            {
                using var trim = _db.CreateCommand();
                trim.CommandText = "DELETE FROM history WHERE id NOT IN (SELECT id FROM history ORDER BY id DESC LIMIT $keep)";
                trim.Parameters.AddWithValue("$keep", keep);
                trim.ExecuteNonQuery();
            }
        }

        Added?.Invoke(this, saved);
        return saved;
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<HistoryEntry> Search(HistoryQuery? query = null)
    {
        if (_disposed)
        {
            return []; // a late refresh of a closed window
        }

        query ??= new HistoryQuery();
        var where = new List<string>();
        using var command = _db.CreateCommand();
        void Filter(string clause, string name, object value)
        {
            where.Add(clause);
            command.Parameters.AddWithValue(name, value);
        }

        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            Filter("instr(lower(sql), lower($text)) > 0", "$text", query.Text);
        }

        if (query.Origin is { } origin)
        {
            Filter("origin = $origin", "$origin", origin);
        }

        if (query.DataSourceId is { } id)
        {
            Filter("datasource_id = $sid", "$sid", id.ToString("N"));
        }

        if (query.Database is { } database)
        {
            Filter("database = $db", "$db", database);
        }

        if (query.Schema is { } schema)
        {
            Filter("schema = $schema", "$schema", schema);
        }

        if (query.From is { } from)
        {
            Filter("at >= $from", "$from", Stamp(from));
        }

        if (query.To is { } to)
        {
            Filter("at <= $to", "$to", Stamp(to));
        }

        if (query.Status is { } status)
        {
            Filter("status = $status", "$status", (int)status);
        }

        command.CommandText = "SELECT id, at, datasource_id, datasource, database, schema, sql, duration_ms, rows, status, error, origin FROM history"
            + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : string.Empty)
            + " ORDER BY id DESC LIMIT $limit";
        command.Parameters.AddWithValue("$limit", query.Limit);
        lock (_lock)
        {
            using var reader = command.ExecuteReader();
            var result = new List<HistoryEntry>();
            while (reader.Read())
            {
                result.Add(new HistoryEntry
                {
                    Id = reader.GetInt64(0),
                    At = DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                    DataSourceId = reader.IsDBNull(2) ? null : Guid.Parse(reader.GetString(2)),
                    DataSourceName = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Database = reader.IsDBNull(4) ? null : reader.GetString(4),
                    Schema = reader.IsDBNull(5) ? null : reader.GetString(5),
                    Sql = reader.GetString(6),
                    Duration = TimeSpan.FromMilliseconds(reader.GetDouble(7)),
                    Rows = reader.GetInt64(8),
                    Status = (RunStatus)reader.GetInt32(9),
                    Error = reader.IsDBNull(10) ? null : reader.GetString(10),
                    Origin = reader.IsDBNull(11) ? null : reader.GetString(11),
                });
            }

            return result;
        }
    }

    /// <summary>Deletes one history entry.</summary>
    public bool Delete(long id)
    {
        lock (_lock)
        {
            using var command = _db.CreateCommand();
            command.CommandText = "DELETE FROM history WHERE id = $id";
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Deletes history entries (all, or older than <paramref name="before"/>). The audit log is never cleared.</summary>
    public int Clear(DateTimeOffset? before = null)
    {
        lock (_lock)
        {
            using var command = _db.CreateCommand();
            command.CommandText = before is null ? "DELETE FROM history" : "DELETE FROM history WHERE at < $before";
            if (before is { } limit)
            {
                command.Parameters.AddWithValue("$before", Stamp(limit));
            }

            return command.ExecuteNonQuery();
        }
    }

    /// <summary>Appends an audit record; its hash chains it to the previous record.</summary>
    public AuditEntry Audit(string actor, string action, string? target = null, string? details = null, DateTimeOffset? at = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(actor);
        ArgumentException.ThrowIfNullOrEmpty(action);
        lock (_lock)
        {
            string previous;
            using (var last = _db.CreateCommand())
            {
                last.CommandText = "SELECT hash FROM audit ORDER BY id DESC LIMIT 1";
                previous = last.ExecuteScalar() as string ?? new string('0', 64);
            }

            var entry = new AuditEntry(0, at ?? DateTimeOffset.UtcNow, actor, action, target, details, previous, string.Empty);
            entry = entry with { Hash = AuditEntry.ComputeHash(entry) };
            using var insert = _db.CreateCommand();
            insert.CommandText = """
                INSERT INTO audit (at, actor, action, target, details, previous_hash, hash) VALUES ($at, $actor, $action, $target, $details, $previous, $hash);
                SELECT last_insert_rowid();
                """;
            insert.Parameters.AddWithValue("$at", Stamp(entry.At));
            insert.Parameters.AddWithValue("$actor", actor);
            insert.Parameters.AddWithValue("$action", action);
            insert.Parameters.AddWithValue("$target", (object?)target ?? DBNull.Value);
            insert.Parameters.AddWithValue("$details", (object?)details ?? DBNull.Value);
            insert.Parameters.AddWithValue("$previous", previous);
            insert.Parameters.AddWithValue("$hash", entry.Hash);
            return entry with { Id = (long)insert.ExecuteScalar()! };
        }
    }

    public IReadOnlyList<AuditEntry> AuditLog()
    {
        lock (_lock)
        {
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT id, at, actor, action, target, details, previous_hash, hash FROM audit ORDER BY id";
            using var reader = command.ExecuteReader();
            var result = new List<AuditEntry>();
            while (reader.Read())
            {
                result.Add(new AuditEntry(reader.GetInt64(0), DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture), reader.GetString(2), reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetString(6), reader.GetString(7)));
            }

            return result;
        }
    }

    /// <summary>Checks the audit chain; returns the id of the first entry that was changed, removed after, or inserted, or null when intact.</summary>
    public long? VerifyAuditLog()
    {
        var previous = new string('0', 64);
        foreach (var entry in AuditLog())
        {
            if (entry.PreviousHash != previous || entry.Hash != AuditEntry.ComputeHash(entry))
            {
                return entry.Id;
            }

            previous = entry.Hash;
        }

        return null;
    }

    /// <summary>Runs raw SQL on the history database (tests use it to simulate tampering).</summary>
    internal void Execute(string sql)
    {
        lock (_lock)
        {
            using var command = _db.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }

    private static string Stamp(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);

    public void Dispose()
    {
        _disposed = true;
        _db.Dispose();
    }
}

/// <summary>One audit record. <see cref="Hash"/> covers every field and the previous record's hash.</summary>
public sealed record AuditEntry(long Id, DateTimeOffset At, string Actor, string Action, string? Target, string? Details, string PreviousHash, string Hash)
{
    public static string ComputeHash(AuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var text = string.Join('\u001F', entry.PreviousHash, entry.At.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), entry.Actor, entry.Action, entry.Target, entry.Details);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
