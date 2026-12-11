using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Dude.Sdk;
using Dude.Sdk.Backup;
using Dude.Sdk.Metadata;
using MySqlConnector;

namespace Dude.Drivers.MySql;

/// <summary>
/// The built-in dump: a plain SQL script written without mysqldump, from the server's own DDL (SHOW CREATE …) and the
/// rows themselves. Routines, triggers and events sit between DELIMITER lines, so the mysql client and DUDE both run it.
/// </summary>
public sealed partial class MySqlSession : ISqlDumper
{
    /// <summary>Rows per INSERT statement.</summary>
    internal const int RowsPerInsert = 100;

    private static readonly string[] BinaryTypes =
    [
        "binary", "varbinary", "tinyblob", "blob", "mediumblob", "longblob", "geometry", "point", "linestring", "polygon",
        "multipoint", "multilinestring", "multipolygon", "geometrycollection", "geomcollection",
    ];

    [GeneratedRegex(@"\s?DEFINER\s*=\s*(`[^`]*`|'[^']*'|[^\s@]+)@(`[^`]*`|'[^']*'|\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex Definer();

    public async Task DumpAsync(DumpOptions options, TextWriter output, IProgress<double>? progress = null, Action<string>? log = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        var say = log ?? (_ => { });
        var selected = options.Objects.Select(o => o.Schema).Distinct(StringComparer.Ordinal).ToArray();
        var catalog = await InspectAsync(new InspectionScope { Schemas = selected, Level = IntrospectionLevel.Full }, cancellationToken).ConfigureAwait(false);
        var plan = DumpPlan.Create(catalog, options);

        // The DDL first: SHOW CREATE of an object that LOCK TABLES left out would fail once the tables are locked.
        var ddl = new Dictionary<DbObject, string>();
        foreach (var item in plan.Databases.SelectMany(d => d.Objects))
        {
            ddl[item] = await ObjectDdlAsync(item, options, cancellationToken).ConfigureAwait(false);
        }

        foreach (var database in plan.Databases)
        {
            var ordered = DumpPlan.ViewOrder(database.Views, v => ddl[v]).ToList();
            database.Views.Clear();
            database.Views.AddRange(ordered);
        }

        await LockedAsync(() => RunSilentAsync("SET time_zone = '+00:00'", cancellationToken)).ConfigureAwait(false);
        var tables = plan.Databases.SelectMany(d => d.Tables.Concat(d.Sequences)).ToList();
        string? end = null;
        if (options.Consistency == DumpConsistency.SingleTransaction)
        {
            await LockedAsync(() => RunSilentAsync("SET TRANSACTION ISOLATION LEVEL REPEATABLE READ", cancellationToken)).ConfigureAwait(false);
            await LockedAsync(() => RunSilentAsync("START TRANSACTION WITH CONSISTENT SNAPSHOT", cancellationToken)).ConfigureAwait(false);
            end = "ROLLBACK";
        }
        else if (options.Consistency == DumpConsistency.LockTables && tables.Count > 0)
        {
            var names = string.Join(", ", tables.Select(t => QualifiedName(t) + " READ"));
            say("LOCK TABLES " + names);
            await LockedAsync(() => RunSilentAsync("LOCK TABLES " + names, cancellationToken)).ConfigureAwait(false);
            end = "UNLOCK TABLES";
        }

        async Task EndAsync()
        {
            if (end is not null)
            {
                await LockedAsync(() => RunSilentAsync(end, CancellationToken.None)).ConfigureAwait(false);
            }
        }

        try
        {
            await WriteDumpAsync(plan, ddl, options, output, progress, say, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await EndAsync().ConfigureAwait(false);
            throw e.Rethrow();
        }

        await EndAsync().ConfigureAwait(false);
    }

    /// <summary>The CREATE statement of a dumped object as the server writes it (a table without its triggers), owners left out when asked.</summary>
    private async Task<string> ObjectDdlAsync(DbObject item, DumpOptions options, CancellationToken cancellationToken)
    {
        var name = QualifiedName(item);
        var sql = item.Kind switch
        {
            ObjectKind.Table => await ShowCreateAsync($"SHOW CREATE TABLE {name}", 1, cancellationToken).ConfigureAwait(false),
            ObjectKind.View => await ShowCreateAsync($"SHOW CREATE VIEW {name}", 1, cancellationToken).ConfigureAwait(false),
            ObjectKind.Sequence => await ShowCreateAsync($"SHOW CREATE SEQUENCE {name}", 1, cancellationToken).ConfigureAwait(false),
            ObjectKind.Function => await ShowCreateAsync($"SHOW CREATE FUNCTION {name}", 2, cancellationToken).ConfigureAwait(false),
            ObjectKind.Procedure => await ShowCreateAsync($"SHOW CREATE PROCEDURE {name}", 2, cancellationToken).ConfigureAwait(false),
            ObjectKind.Trigger => await ShowCreateAsync($"SHOW CREATE TRIGGER {name}", 2, cancellationToken).ConfigureAwait(false),
            _ => await ShowCreateAsync($"SHOW CREATE EVENT {name}", 3, cancellationToken).ConfigureAwait(false),
        };
        sql = DdlOrSource(sql, item).TrimEnd().TrimEnd(';');
        if (item.Kind == ObjectKind.View)
        {
            // MySQL names the view's own database (a dumped view is always read inside one) in its definition: left
            // out, the view restores into any database.
            var database = item.Ancestor(ObjectKind.Schema)!.Name;
            sql = sql.Replace($"`{database.Replace("`", "``", StringComparison.Ordinal)}`.", string.Empty, StringComparison.Ordinal);
        }

        return options.NoOwner ? Definer().Replace(sql, string.Empty) : sql;
    }

    /// <summary>What SHOW CREATE gave, else the source the catalog read (both are NULL without the privilege to see them).</summary>
    internal static string DdlOrSource(string? shown, DbObject item) => shown ?? item.Source ?? string.Empty;

    private async Task WriteDumpAsync(DumpPlan plan, Dictionary<DbObject, string> ddl, DumpOptions options, TextWriter output, IProgress<double>? progress, Action<string> say, CancellationToken cancellationToken)
    {
        var schemaPart = options.Content != DumpContent.DataOnly;
        var dataPart = options.Content != DumpContent.SchemaOnly;
        var steps = (double)(plan.Databases.Sum(d => d.Tables.Count) + 1);
        var done = 0;
        async Task Line(string text) => await output.WriteLineAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);

        await Line($"-- DUDE built-in dump of {string.Join(", ", plan.Databases.Select(d => d.Name))}");
        await Line($"-- Server: {Server.DisplayName}; written {DateTimeOffset.UtcNow:u}");
        foreach (var line in (options.Comment ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            await Line("-- " + line);
        }

        await Line("""

            SET NAMES utf8mb4;
            SET @DUDE_OLD_TIME_ZONE = @@TIME_ZONE, TIME_ZONE = '+00:00';
            SET @DUDE_OLD_SQL_MODE = @@SQL_MODE, SQL_MODE = 'NO_AUTO_VALUE_ON_ZERO';
            SET @DUDE_OLD_FOREIGN_KEY_CHECKS = @@FOREIGN_KEY_CHECKS, FOREIGN_KEY_CHECKS = 0;
            SET @DUDE_OLD_UNIQUE_CHECKS = @@UNIQUE_CHECKS, UNIQUE_CHECKS = 0;
            """);
        progress?.Report(++done / steps);
        foreach (var database in plan.Databases)
        {
            var quoted = D.QuoteIfNeeded(database.Name);
            await Line(string.Empty);
            await Line($"-- Database {database.Name}");
            if (options.CreateDatabase && schemaPart)
            {
                if (options.Clean)
                {
                    await Line($"DROP DATABASE IF EXISTS {quoted};");
                }

                var create = await ShowCreateAsync($"SHOW CREATE DATABASE {quoted}", 1, cancellationToken).ConfigureAwait(false) ?? $"CREATE DATABASE {quoted}";
                await Line(create.Replace("CREATE DATABASE ", "CREATE DATABASE IF NOT EXISTS ", StringComparison.Ordinal) + ";");
            }

            if (options.CreateDatabase || plan.Databases.Count > 1)
            {
                await Line($"USE {quoted};");
            }

            if (schemaPart)
            {
                await WriteObjectsAsync(output, ddl, options, database.Tables.Concat(database.Sequences), cancellationToken).ConfigureAwait(false);
            }

            foreach (var table in database.Tables)
            {
                if (dataPart)
                {
                    say($"table data {QualifiedName(table)}");
                    await WriteRowsAsync(table, options, output, cancellationToken).ConfigureAwait(false);
                }

                progress?.Report(++done / steps);
            }

            if (dataPart)
            {
                foreach (var sequence in database.Sequences)
                {
                    var next = await LockedAsync(() => QueryAsync($"SELECT next_not_cached_value FROM {QualifiedName(sequence)}", cancellationToken)).ConfigureAwait(false);
                    await Line(string.Create(CultureInfo.InvariantCulture, $"SELECT SETVAL({D.QuoteIfNeeded(sequence.Name)}, {next[0][0]}, 0);"));
                }
            }

            if (schemaPart)
            {
                await WriteObjectsAsync(output, ddl, options, database.Views, cancellationToken).ConfigureAwait(false);
                await WriteObjectsAsync(output, ddl, options, database.Routines.Concat(database.Triggers).Concat(database.Events), cancellationToken).ConfigureAwait(false);
            }
        }

        await Line("""

            SET FOREIGN_KEY_CHECKS = @DUDE_OLD_FOREIGN_KEY_CHECKS;
            SET UNIQUE_CHECKS = @DUDE_OLD_UNIQUE_CHECKS;
            SET SQL_MODE = @DUDE_OLD_SQL_MODE;
            SET TIME_ZONE = @DUDE_OLD_TIME_ZONE;
            """);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        say("done");
    }

    /// <summary>Writes CREATE statements (DROP … IF EXISTS first with Clean); bodies with semicolons go between DELIMITER lines.</summary>
    private static async Task WriteObjectsAsync(TextWriter output, Dictionary<DbObject, string> ddl, DumpOptions options, IEnumerable<DbObject> items, CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            var text = new StringBuilder("\n");
            var keyword = MySqlDumpKeyword(item.Kind);
            if (options.Clean)
            {
                text.Append(CultureInfo.InvariantCulture, $"DROP {keyword} IF EXISTS {NameIn(options, item.Name)};\n");
            }

            var body = ddl[item];
            text.Append(item.Kind is ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Trigger or ObjectKind.Job
                ? $"DELIMITER ;;\n{body};;\nDELIMITER ;\n"
                : body + ";\n");
            await output.WriteAsync(text.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }

    internal static string MySqlDumpKeyword(ObjectKind kind) => kind switch
    {
        ObjectKind.Table => "TABLE",
        ObjectKind.View => "VIEW",
        ObjectKind.Sequence => "SEQUENCE",
        ObjectKind.Function => "FUNCTION",
        ObjectKind.Procedure => "PROCEDURE",
        ObjectKind.Trigger => "TRIGGER",
        _ => "EVENT",
    };

    /// <summary>A name as the dump writes it: always quoted, or only when it needs to be.</summary>
    internal static string NameIn(DumpOptions options, string name) => options.Quoting == DumpQuoting.All ? D.Quote(name) : D.QuoteIfNeeded(name);

    /// <summary>The statement that writes rows: INSERT, REPLACE or INSERT IGNORE.</summary>
    internal static string InsertVerb(DumpInsertMode mode) => mode switch
    {
        DumpInsertMode.Replace => "REPLACE",
        DumpInsertMode.Ignore => "INSERT IGNORE",
        _ => "INSERT",
    };

    /// <summary>
    /// The rows of a table as multi-row INSERTs (or REPLACE, INSERT IGNORE), between LOCK TABLES and UNLOCK TABLES when
    /// asked: binary values in hex, BIT as numbers, the rest as text MySQL converts back.
    /// </summary>
    private Task WriteRowsAsync(DbObject table, DumpOptions options, TextWriter output, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        var columns = table.ChildrenOf(ObjectKind.Column).Where(c => c.Column?.IsGenerated != true).ToList();
        if (columns.Count == 0)
        {
            return;
        }

        var kinds = columns.Select(c => ValueKindOf(c.Column?.DataType)).ToArray();
        var select = string.Join(", ", columns.Select((c, i) => kinds[i] switch
        {
            DumpValue.Hex => $"HEX({D.QuoteIfNeeded(c.Name)})",
            DumpValue.Number => $"CAST({D.QuoteIfNeeded(c.Name)} AS UNSIGNED)",
            _ => $"CAST({D.QuoteIfNeeded(c.Name)} AS CHAR)",
        }));
        var name = NameIn(options, table.Name);
        var head = $"{InsertVerb(options.InsertMode)} INTO {name} ({string.Join(", ", columns.Select(c => NameIn(options, c.Name)))}) VALUES\n";
        await using var command = new MySqlCommand($"SELECT {select} FROM {QualifiedName(table)}", _connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<string>(RowsPerInsert);
        async Task Flush()
        {
            if (rows.Count > 0)
            {
                await output.WriteLineAsync((head + string.Join(",\n", rows) + ";").AsMemory(), cancellationToken).ConfigureAwait(false);
                rows.Clear();
            }
        }

        if (options.AddLocks)
        {
            await output.WriteLineAsync($"LOCK TABLES {name} WRITE;".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var values = new string[columns.Count];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = reader.IsDBNull(i) ? "NULL" : DumpLiteral(kinds[i], Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)!);
            }

            rows.Add("(" + string.Join(", ", values) + ")");
            if (rows.Count == RowsPerInsert)
            {
                await Flush().ConfigureAwait(false);
            }
        }

        await Flush().ConfigureAwait(false);
        if (options.AddLocks)
        {
            await output.WriteLineAsync("UNLOCK TABLES;".AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    });

    internal enum DumpValue
    {
        Text,
        Hex,

        /// <summary>BIT, read as an unsigned number.</summary>
        Number,

        /// <summary>Numbers, written as the server writes them, without quotes.</summary>
        Plain,
    }

    private static readonly string[] NumberTypes = ["tinyint", "smallint", "mediumint", "int", "integer", "bigint", "decimal", "numeric", "float", "double", "real", "year"];

    /// <summary>How a column's values are read and written back, by its type (e.g. "varbinary(8)", "bit(1)").</summary>
    internal static DumpValue ValueKindOf(string? type)
    {
        var name = (type ?? string.Empty).Split('(', ' ')[0].ToLowerInvariant();
        return name == "bit" ? DumpValue.Number : BinaryTypes.Contains(name) ? DumpValue.Hex : NumberTypes.Contains(name) ? DumpValue.Plain : DumpValue.Text;
    }

    internal static string DumpLiteral(DumpValue kind, string value) => kind switch
    {
        DumpValue.Hex => $"X'{value}'",
        DumpValue.Number or DumpValue.Plain => value,
        _ => D.StringLiteral(value),
    };

    /// <summary>What a built-in dump of MySQL databases contains.</summary>
    internal sealed class DumpPlan
    {
        public List<DatabasePlan> Databases { get; } = [];

        /// <summary>The databases chosen (every database that is not the server's own when none is); of a database named with tables only, those tables.</summary>
        public static DumpPlan Create(DbObject catalog, DumpOptions options)
        {
            var plan = new DumpPlan();
            var selected = options.Objects;
            foreach (var schema in catalog.ChildrenOf(ObjectKind.Schema).Where(s => !s.IsSystem))
            {
                var whole = selected.Count == 0 || selected.Any(o => o.Schema == schema.Name && o.Table is null);
                var tables = schema.ChildrenOf(ObjectKind.Table)
                    .Where(t => whole || selected.Any(o => o.Schema == schema.Name && o.Table == t.Name))
                    .Where(t => !options.ExcludeTables.Contains($"{schema.Name}.{t.Name}", StringComparer.Ordinal))
                    .ToList();
                if (!whole && tables.Count == 0)
                {
                    continue;
                }

                var database = new DatabasePlan(schema.Name);
                database.Tables.AddRange(tables);
                database.Triggers.AddRange(tables.SelectMany(t => t.ChildrenOf(ObjectKind.Trigger)));
                if (whole)
                {
                    database.Sequences.AddRange(schema.ChildrenOf(ObjectKind.Sequence));
                    database.Views.AddRange(schema.ChildrenOf(ObjectKind.View));
                    database.Routines.AddRange(schema.Children.Where(c => c.Kind is ObjectKind.Function or ObjectKind.Procedure));
                    database.Events.AddRange(schema.ChildrenOf(ObjectKind.Job));
                }

                plan.Databases.Add(database);
            }

            return plan;
        }

        /// <summary>Views after the views they read (a view's definition naming another view in backquotes); a cycle keeps the name order.</summary>
        internal static IEnumerable<DbObject> ViewOrder(List<DbObject> views, Func<DbObject, string> definition)
        {
            var written = new List<DbObject>();
            var left = views.OrderBy(v => v.Name, StringComparer.Ordinal).ToList();
            while (left.Count > 0)
            {
                var next = left.FirstOrDefault(v => !left.Any(o => o != v && definition(v).Contains($"`{o.Name}`", StringComparison.Ordinal))) ?? left[0];
                written.Add(next);
                left.Remove(next);
            }

            return written;
        }
    }

    /// <summary>The objects of one database in a dump, in the order they are created.</summary>
    internal sealed record DatabasePlan(string Name)
    {
        public List<DbObject> Tables { get; } = [];

        public List<DbObject> Sequences { get; } = [];

        public List<DbObject> Views { get; } = [];

        public List<DbObject> Routines { get; } = [];

        public List<DbObject> Triggers { get; } = [];

        public List<DbObject> Events { get; } = [];

        public IEnumerable<DbObject> Objects => Tables.Concat(Sequences).Concat(Views).Concat(Routines).Concat(Triggers).Concat(Events);
    }
}
