using System.Diagnostics;
using System.Globalization;
using System.Text;
using Dude.Sdk;
using Dude.Sdk.Dialects;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;

namespace Dude.Tools.Import;

/// <summary>A column type guessed from file data, independent of the engine.</summary>
public enum InferredType
{
    Boolean,
    Integer,
    BigInt,
    Decimal,
    Date,
    Timestamp,
    Uuid,
    Json,
    Text,
}

/// <summary>Guesses column types from values, for "create table from file".</summary>
public static class TypeInference
{
    private static readonly string[] DateFormats = ["yyyy-MM-dd", "yyyy/MM/dd", "dd/MM/yyyy", "MM/dd/yyyy", "dd.MM.yyyy"];

    /// <summary>The narrowest type that every non-null value fits; Text when values disagree or all are null.</summary>
    public static InferredType Infer(IEnumerable<object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        InferredType? result = null;
        foreach (var value in values.Where(v => v is not null))
        {
            var type = Of(value!);
            result = result is null ? type : Widen(result.Value, type);
            if (result == InferredType.Text)
            {
                break;
            }
        }

        return result ?? InferredType.Text;
    }

    /// <summary>Column types for every column of <paramref name="data"/>, looking at up to <paramref name="sample"/> rows.</summary>
    public static IReadOnlyList<InferredType> Infer(TabularData data, int sample = 1000)
    {
        ArgumentNullException.ThrowIfNull(data);
        return [.. Enumerable.Range(0, data.Columns.Count).Select(i => Infer(data.Rows.Take(sample).Select(r => r[i])))];
    }

    internal static InferredType Of(object value) => value switch
    {
        bool => InferredType.Boolean,
        int or short or byte => InferredType.Integer,
        long => InferredType.BigInt,
        decimal or double or float => InferredType.Decimal,
        DateTime dt => dt.TimeOfDay == TimeSpan.Zero ? InferredType.Date : InferredType.Timestamp,
        string s => OfText(s.Trim()),
        _ => InferredType.Text,
    };

    private static InferredType OfText(string s)
    {
        if (s.Length == 0)
        {
            return InferredType.Text;
        }

        if (s.Equals("true", StringComparison.OrdinalIgnoreCase) || s.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return InferredType.Boolean;
        }

        // Leading zeros mark codes (postal codes, IDs), not numbers; other text starting with "0" (a UUID) goes on.
        var digits = s.TrimStart('-', '+');
        if (digits.Length > 1 && digits[0] == '0' && digits.All(char.IsAsciiDigit))
        {
            return InferredType.Text;
        }

        if (long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole))
        {
            return whole is >= int.MinValue and <= int.MaxValue ? InferredType.Integer : InferredType.BigInt;
        }

        if (decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out _))
        {
            return InferredType.Decimal;
        }

        if (DateTime.TryParseExact(s, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return InferredType.Date;
        }

        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) && s.Contains(':', StringComparison.Ordinal))
        {
            return InferredType.Timestamp;
        }

        if (Guid.TryParse(s, out _))
        {
            return InferredType.Uuid;
        }

        return (s[0] == '{' && s[^1] == '}') || (s[0] == '[' && s[^1] == ']') ? InferredType.Json : InferredType.Text;
    }

    private static InferredType Widen(InferredType a, InferredType b)
    {
        if (a == b)
        {
            return a;
        }

        static int Rank(InferredType t) => t switch
        {
            InferredType.Integer => 0,
            InferredType.BigInt => 1,
            InferredType.Decimal => 2,
            _ => -1,
        };

        if (Rank(a) >= 0 && Rank(b) >= 0)
        {
            return Rank(a) > Rank(b) ? a : b;
        }

        var dates = new[] { a, b };
        return dates.Contains(InferredType.Date) && dates.Contains(InferredType.Timestamp) ? InferredType.Timestamp : InferredType.Text;
    }

    /// <summary>PostgreSQL type names (also understood by most engines that follow standard SQL).</summary>
    public static string PostgresName(InferredType type) => type switch
    {
        InferredType.Boolean => "boolean",
        InferredType.Integer => "integer",
        InferredType.BigInt => "bigint",
        InferredType.Decimal => "numeric",
        InferredType.Date => "date",
        InferredType.Timestamp => "timestamp",
        InferredType.Uuid => "uuid",
        InferredType.Json => "jsonb",
        _ => "text",
    };

    /// <summary>
    /// The type for a column of inferred values in the target's SQL: PostgreSQL's names, or on MySQL its own (exact
    /// decimals with room for fractions, DATETIME, CHAR(36) for UUIDs, JSON).
    /// </summary>
    public static string TypeName(InferredType type, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        return dialect.Name == TSqlDialect.DialectName ? SqlServerName(type) : dialect.Name != "MySQL" ? PostgresName(type) : type switch
        {
            InferredType.Decimal => "decimal(38,10)",
            InferredType.Timestamp => "datetime(6)",
            InferredType.Uuid => "char(36)",
            InferredType.Json => "json",
            _ => PostgresName(type),
        };
    }

    /// <summary>SQL Server's names: bit, datetime2, uniqueidentifier, Unicode text for text and JSON.</summary>
    private static string SqlServerName(InferredType type) => type switch
    {
        InferredType.Boolean => "bit",
        InferredType.Integer => "int",
        InferredType.BigInt => "bigint",
        InferredType.Decimal => "decimal(38,10)",
        InferredType.Date => "date",
        InferredType.Timestamp => "datetime2",
        InferredType.Uuid => "uniqueidentifier",
        _ => "nvarchar(max)",
    };

    /// <summary>CREATE TABLE for imported data.</summary>
    public static string CreateTable(TableRef table, IReadOnlyList<string> columns, IReadOnlyList<string> typeNames, SqlDialect dialect,
        IReadOnlyList<bool>? notNull = null, IReadOnlyList<string>? primaryKey = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(typeNames);
        ArgumentNullException.ThrowIfNull(dialect);
        var lines = columns.Select((c, i) => $"    {dialect.QuoteIfNeeded(c)} {typeNames[i]}" + (notNull is not null && i < notNull.Count && notNull[i] ? " NOT NULL" : string.Empty)).ToList();
        if (primaryKey is { Count: > 0 })
        {
            lines.Add($"    PRIMARY KEY ({string.Join(", ", primaryKey.Select(dialect.QuoteIfNeeded))})");
        }

        return $"CREATE TABLE {table.ToSql(dialect)} (\n{string.Join(",\n", lines)}\n)";
    }

    /// <summary>Whether each column has a NULL (or empty) value in the first <paramref name="sample"/> rows.</summary>
    public static IReadOnlyList<bool> HasNulls(TabularData data, int sample = 1000)
    {
        ArgumentNullException.ThrowIfNull(data);
        var rows = data.Rows.Take(sample).ToList();
        return [.. data.Columns.Select((_, i) => rows.Count == 0 || rows.Any(r => i >= r.Length || r[i] is null || r[i] is string { Length: 0 }))];
    }
}

/// <summary>What to do with rows that already exist.</summary>
public enum ImportMode
{
    /// <summary>Insert every row; a duplicate key is an error.</summary>
    Append,

    /// <summary>Empty the table first, then insert.</summary>
    TruncateFirst,

    /// <summary>Insert, or update the existing row with the same key.</summary>
    Upsert,

    /// <summary>Insert, skipping rows whose key already exists.</summary>
    SkipDuplicates,
}

/// <summary>A source column feeding a target column.</summary>
public sealed record ColumnMapping(string Source, string Target);

/// <summary>Everything an import needs.</summary>
public sealed record ImportPlan
{
    public required TableRef Target { get; init; }

    public required IReadOnlyList<ColumnMapping> Columns { get; init; }

    public ImportMode Mode { get; init; } = ImportMode.Append;

    /// <summary>Key columns (targets) for Upsert and SkipDuplicates.</summary>
    public IReadOnlyList<string> KeyColumns { get; init; } = [];

    public int BatchSize { get; init; } = 500;

    /// <summary>Stop at the first failing row; otherwise failing rows are recorded and skipped.</summary>
    public bool StopOnError { get; init; } = true;

    /// <summary>Run the whole import in one transaction (all or nothing when stopping on errors).</summary>
    public bool SingleTransaction { get; init; } = true;

    /// <summary>CREATE TABLE run first (from <see cref="TypeInference.CreateTable"/>), when the table does not exist yet.</summary>
    public string? CreateTableSql { get; init; }

    /// <summary>Statements before and after loading, e.g. disabling triggers or indexes for speed.</summary>
    public IReadOnlyList<string> Before { get; init; } = [];

    public IReadOnlyList<string> After { get; init; } = [];

    /// <summary>Placeholder for the n-th bind parameter (1-based); null takes the dialect's ($1 on PostgreSQL, ? on MySQL).</summary>
    public Func<int, string>? Placeholder { get; init; }

    /// <summary>Engines whose triggers can be switched off for a load (MySQL's cannot).</summary>
    public static bool CanDisableTriggers(SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        return dialect.Name != "MySQL";
    }

    /// <summary>A plan that disables the table's triggers during a PostgreSQL or SQL Server load and enables them afterwards.</summary>
    public ImportPlan WithoutTriggers(SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        var table = Target.ToSql(dialect);
        return dialect.Name == TSqlDialect.DialectName
            ? this with { Before = [.. Before, $"DISABLE TRIGGER ALL ON {table}"], After = [$"ENABLE TRIGGER ALL ON {table}", .. After] }
            : this with { Before = [.. Before, $"ALTER TABLE {table} DISABLE TRIGGER USER"], After = [$"ALTER TABLE {table} ENABLE TRIGGER USER", .. After] };
    }
}

/// <summary>One row that could not be imported.</summary>
public sealed record ImportError(long Row, string Message);

public sealed record ImportResult(long Imported, long Failed, IReadOnlyList<ImportError> Errors, TimeSpan Elapsed, bool Completed);

/// <summary>Loads tabular data into a table in batches, with modes, error handling and progress.</summary>
public static class ImportRunner
{
    public static async Task<ImportResult> RunAsync(IDbSession session, SqlDialect dialect, TabularData data, ImportPlan plan, IProgress<long>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Mode is ImportMode.Upsert or ImportMode.SkipDuplicates && plan.KeyColumns.Count == 0)
        {
            throw new ArgumentException($"{plan.Mode} needs key columns.", nameof(plan));
        }

        var sources = plan.Columns.Select(m => data.Columns.ToList().FindIndex(c => string.Equals(c, m.Source, StringComparison.OrdinalIgnoreCase))).ToArray();
        var missing = plan.Columns.Where((_, i) => sources[i] < 0).Select(m => m.Source).ToList();
        if (missing.Count > 0)
        {
            throw new ArgumentException($"The file has no column {string.Join(", ", missing)}.", nameof(plan));
        }

        // An untyped NULL goes to SQL Server as nvarchar, which it does not convert to binary: a column of bytes sends a binary NULL.
        var binary = sources.Select(s => dialect.Name == TSqlDialect.DialectName && data.Rows.Any(row => row[s] is byte[])).ToArray();
        var clock = Stopwatch.StartNew();
        var errors = new List<ImportError>();
        long imported = 0;
        var completed = true;
        var table = plan.Target.ToSql(dialect);
        var sqlServer = dialect.Name == TSqlDialect.DialectName;
        if (plan.SingleTransaction)
        {
            await RunAsync(session, sqlServer ? "BEGIN TRANSACTION" : "BEGIN", [], cancellationToken).ConfigureAwait(false);
        }

        // SQL Server takes at most 2100 parameters and 1000 rows of VALUES in a request.
        var batchSize = Math.Max(1, plan.BatchSize);
        batchSize = sqlServer ? Math.Clamp(Math.Min(batchSize, 2000 / Math.Max(1, plan.Columns.Count)), 1, 1000) : batchSize;

        try
        {
            foreach (var sql in Setup(plan, table))
            {
                await Required(session, sql, cancellationToken).ConfigureAwait(false);
            }

            for (var start = 0; start < data.Rows.Count; start += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batch = data.Rows.Skip(start).Take(batchSize).ToList();
                var error = await InsertAsync(session, dialect, table, plan, sources, binary, batch, cancellationToken).ConfigureAwait(false);
                if (error is null)
                {
                    imported += batch.Count;
                }
                else if (plan.StopOnError)
                {
                    // Find the row that failed, so the message points at it.
                    var row = start;
                    foreach (var single in batch)
                    {
                        if (await InsertAsync(session, dialect, table, plan, sources, binary, [single], cancellationToken).ConfigureAwait(false) is { } rowError)
                        {
                            errors.Add(new ImportError(row + 1, rowError));
                            break;
                        }

                        row++;
                    }

                    completed = false;
                    break;
                }
                else
                {
                    for (var k = 0; k < batch.Count; k++)
                    {
                        if (await InsertAsync(session, dialect, table, plan, sources, binary, [batch[k]], cancellationToken).ConfigureAwait(false) is { } rowError)
                        {
                            errors.Add(new ImportError(start + k + 1, rowError));
                        }
                        else
                        {
                            imported++;
                        }
                    }
                }

                progress?.Report(imported);
            }

            foreach (var sql in plan.After)
            {
                await Required(session, sql, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            if (plan.SingleTransaction)
            {
                await RunAsync(session, "ROLLBACK", [], CancellationToken.None).ConfigureAwait(false);
            }

            throw e.Rethrow();
        }

        if (plan.SingleTransaction)
        {
            await RunAsync(session, completed ? "COMMIT" : "ROLLBACK", [], CancellationToken.None).ConfigureAwait(false);
        }

        return new ImportResult(completed || !plan.SingleTransaction ? imported : 0, errors.Count, errors, clock.Elapsed, completed);
    }

    private static IEnumerable<string> Setup(ImportPlan plan, string table)
    {
        if (plan.CreateTableSql is not null)
        {
            yield return plan.CreateTableSql;
        }

        if (plan.Mode == ImportMode.TruncateFirst)
        {
            yield return $"DELETE FROM {table}";
        }

        foreach (var sql in plan.Before)
        {
            yield return sql;
        }
    }

    private static async Task<string?> InsertAsync(IDbSession session, SqlDialect dialect, string table, ImportPlan plan, int[] sources, bool[] binary, List<object?[]> rows, CancellationToken cancellationToken)
    {
        var parameters = new List<QueryParameter>();

        var sql = new StringBuilder($"INSERT INTO {table} ({dialect.ColumnList(plan.Columns.Select(c => c.Target))}) VALUES ");
        for (var r = 0; r < rows.Count; r++)
        {
            sql.Append(r == 0 ? "(" : ", (");
            for (var c = 0; c < sources.Length; c++)
            {
                var value = Portable(rows[r][sources[c]], dialect) ?? (binary[c] ? System.Data.SqlTypes.SqlBinary.Null : (object?)null);

                // Text from files is sent untyped, so the server converts it to the column type as it would a literal.
                parameters.Add(new QueryParameter(null, value, value is string ? "unknown" : null));
                sql.Append(c == 0 ? string.Empty : ", ").Append(plan.Placeholder is { } placeholder ? placeholder(parameters.Count) : dialect.ParameterPlaceholder(parameters.Count));
            }

            sql.Append(')');
        }

        if (plan.Mode is ImportMode.Upsert or ImportMode.SkipDuplicates && dialect.Name == TSqlDialect.DialectName)
        {
            return await RunAsync(session, Merge(dialect, table, plan, sql.ToString()), parameters, cancellationToken).ConfigureAwait(false);
        }

        if (plan.Mode is ImportMode.Upsert or ImportMode.SkipDuplicates && dialect.Name == "MySQL")
        {
            // MySQL finds the existing row by any unique key; a duplicate to skip "updates" a key column to itself.
            var updates = plan.Columns.Select(c => c.Target).Where(t => !plan.KeyColumns.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
            sql.Append(" ON DUPLICATE KEY UPDATE ").Append(plan.Mode == ImportMode.SkipDuplicates || updates.Count == 0
                ? $"{dialect.QuoteIfNeeded(plan.KeyColumns[0])} = {dialect.QuoteIfNeeded(plan.KeyColumns[0])}"
                : string.Join(", ", updates.Select(t => $"{dialect.QuoteIfNeeded(t)} = VALUES({dialect.QuoteIfNeeded(t)})")));
        }
        else if (plan.Mode is ImportMode.Upsert or ImportMode.SkipDuplicates)
        {
            sql.Append($" ON CONFLICT ({dialect.ColumnList(plan.KeyColumns)}) ");
            var updates = plan.Columns.Select(c => c.Target).Where(t => !plan.KeyColumns.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
            sql.Append(plan.Mode == ImportMode.SkipDuplicates || updates.Count == 0
                ? "DO NOTHING"
                : "DO UPDATE SET " + string.Join(", ", updates.Select(t => $"{dialect.QuoteIfNeeded(t)} = EXCLUDED.{dialect.QuoteIfNeeded(t)}")));
        }

        return await RunAsync(session, sql.ToString(), parameters, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// SQL Server's upsert: MERGE the rows (the VALUES of <paramref name="insert"/>) on the key columns, updating or
    /// skipping the rows that exist, with HOLDLOCK so that no other session inserts the same key in between.
    /// </summary>
    internal static string Merge(SqlDialect dialect, string table, ImportPlan plan, string insert)
    {
        var columns = plan.Columns.Select(c => dialect.QuoteIfNeeded(c.Target)).ToList();
        var values = insert[(insert.IndexOf(") VALUES ", StringComparison.Ordinal) + ") VALUES ".Length)..];
        var on = string.Join(" AND ", plan.KeyColumns.Select(k => $"t.{dialect.QuoteIfNeeded(k)} = s.{dialect.QuoteIfNeeded(k)}"));
        var updates = plan.Columns.Select(c => c.Target).Where(t => !plan.KeyColumns.Contains(t, StringComparer.OrdinalIgnoreCase)).Select(dialect.QuoteIfNeeded).ToList();
        var matched = plan.Mode == ImportMode.Upsert && updates.Count > 0
            ? $" WHEN MATCHED THEN UPDATE SET {string.Join(", ", updates.Select(u => $"t.{u} = s.{u}"))}"
            : string.Empty;
        return $"MERGE INTO {table} WITH (HOLDLOCK) AS t USING (VALUES {values}) AS s ({string.Join(", ", columns)}) ON {on}{matched} " +
            $"WHEN NOT MATCHED THEN INSERT ({string.Join(", ", columns)}) VALUES ({string.Join(", ", columns.Select(c => "s." + c))});";
    }

    /// <summary>
    /// A value any driver binds: MySQL's unsigned and byte integers as signed types that hold them, and (into MySQL,
    /// and SQL Server, which have no arrays) PostgreSQL arrays as JSON; times with an offset in UTC except into SQL Server,
    /// which keeps the offset (PostgreSQL takes only UTC ones).
    /// </summary>
    internal static object? Portable(object? value, SqlDialect dialect) => value switch
    {
        sbyte or byte or ushort => Convert.ToInt32(value, CultureInfo.InvariantCulture),
        uint number => (long)number,
        ulong number => (decimal)number,
        Array array when array is not byte[] && dialect.Name is "MySQL" or TSqlDialect.DialectName => System.Text.Json.JsonSerializer.Serialize(array),
        DateTimeOffset moment when dialect.Name != TSqlDialect.DialectName => moment.ToUniversalTime(),
        _ => value,
    };

    private static async Task Required(IDbSession session, string sql, CancellationToken cancellationToken)
    {
        if (await RunAsync(session, sql, [], cancellationToken).ConfigureAwait(false) is { } error)
        {
            throw new InvalidOperationException($"{sql}: {error}");
        }
    }

    /// <summary>Runs one statement; returns the error text, or null on success.</summary>
    private static async Task<string?> RunAsync(IDbSession session, string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken)
    {
        string? error = null;
        await foreach (var e in session.ExecuteAsync(sql, new ExecutionOptions { Parameters = parameters }, cancellationToken).ConfigureAwait(false))
        {
            if (e is RequestCompleted { Error: { } failure })
            {
                error = failure.Text;
            }
        }

        return error;
    }
}
