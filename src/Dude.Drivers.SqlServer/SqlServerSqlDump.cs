using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Dude.Sdk;
using Dude.Sdk.Backup;
using Dude.Sdk.Metadata;
using Microsoft.Data.SqlClient;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// The built-in dump: a T-SQL script in GO batches written from the metadata tree and the rows themselves, for databases
/// without the tools that script them (and for restoring elsewhere). Tables come first without their foreign keys, then
/// their rows as INSERTs of literals (identity values kept with IDENTITY_INSERT, CLR types as their bytes), then the
/// foreign keys, then views, functions and procedures (each after the ones it names), synonyms and triggers.
/// </summary>
public sealed partial class SqlServerSession : ISqlDumper
{
    /// <summary>Rows per INSERT of an extended insert (SQL Server takes at most 1000 rows of VALUES).</summary>
    internal const int RowsPerInsert = 100;

    public async Task DumpAsync(DumpOptions options, TextWriter output, IProgress<double>? progress = null, Action<string>? log = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        var say = log ?? (_ => { });

        // A consistent dump reads in one REPEATABLE READ transaction: rows read stay as they were until the dump ends.
        var consistent = options.Consistency != DumpConsistency.None;
        if (consistent)
        {
            await LockedAsync(() => RunSilentAsync("SET TRANSACTION ISOLATION LEVEL REPEATABLE READ; BEGIN TRANSACTION", cancellationToken)).ConfigureAwait(false);
        }

        async Task EndAsync()
        {
            if (consistent)
            {
                await LockedAsync(() => RunSilentAsync("IF @@TRANCOUNT > 0 ROLLBACK; SET TRANSACTION ISOLATION LEVEL READ COMMITTED", CancellationToken.None)).ConfigureAwait(false);
            }
        }

        try
        {
            var schemas = options.Objects.Select(o => o.Schema).Distinct(StringComparer.Ordinal).ToArray();
            var database = await InspectAsync(new InspectionScope { Schemas = schemas, Level = IntrospectionLevel.Full }, cancellationToken).ConfigureAwait(false);
            await WriteDumpAsync(DumpPlan.Create(database, options), options, output, progress, say, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            try
            {
                await EndAsync().ConfigureAwait(false);
            }
            catch (Exception end) when (end is SqlException or InvalidOperationException)
            {
                // The connection broke (a killed session can still say it is open): the dump's own failure is the one to report.
            }

            throw e.Rethrow();
        }

        await EndAsync().ConfigureAwait(false);
    }

    /// <summary>A table whose every column is the server's to fill (a row version, computed values): each row is inserted with its defaults.</summary>
    private async Task WriteDefaultRowsAsync(string name, TextWriter output, CancellationToken cancellationToken)
    {
        await using var count = new SqlCommand($"SELECT COUNT_BIG(*) FROM {name}", _connection) { CommandTimeout = 0 };
        var total = Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        for (var i = 0L; i < total; i++)
        {
            await output.WriteAsync($"INSERT INTO {name} DEFAULT VALUES;\n".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        await output.WriteAsync("GO\n".AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteDumpAsync(DumpPlan plan, DumpOptions options, TextWriter output, IProgress<double>? progress, Action<string> say, CancellationToken cancellationToken)
    {
        var schemaPart = options.Content != DumpContent.DataOnly;
        var dataPart = options.Content != DumpContent.SchemaOnly;
        var steps = plan.Tables.Count + 1.0;
        var done = 0;
        async Task Write(string text) => await output.WriteAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
        async Task Batch(string sql) => await Write(sql.TrimEnd() + "\nGO\n").ConfigureAwait(false);

        await Write($"-- DUDE built-in dump of database {CurrentDatabase}\n-- Server: {Server.Product} {Server.Version}; written {DateTimeOffset.UtcNow:u}\n").ConfigureAwait(false);
        foreach (var line in (options.Comment ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            await Write("-- " + line + "\n").ConfigureAwait(false);
        }

        await Batch("\nSET NOCOUNT ON;").ConfigureAwait(false);
        if (options.CreateDatabase && CurrentDatabase is { } name)
        {
            await Batch($"CREATE DATABASE {D.Quote(name)};").ConfigureAwait(false);
            await Batch($"USE {D.Quote(name)};").ConfigureAwait(false);
        }

        if (schemaPart)
        {
            if (options.Clean)
            {
                say("clean");
                await Batch(plan.CleanScript()).ConfigureAwait(false);
            }

            foreach (var schema in plan.Schemas)
            {
                await Batch(SchemaDdl(schema, options.NoOwner)).ConfigureAwait(false);
            }

            foreach (var item in plan.Types)
            {
                await Batch((await GetDefinitionAsync(item, cancellationToken).ConfigureAwait(false))!).ConfigureAwait(false);
            }

            foreach (var sequence in plan.Sequences)
            {
                await Batch(ObjectDdl(sequence)!).ConfigureAwait(false);
            }

            foreach (var table in plan.Tables)
            {
                say($"table {QualifiedName(table)}");
                var buckets = await BucketsAsync(table, cancellationToken).ConfigureAwait(false);
                await Batch(TableDdl(table, table.Ancestor(ObjectKind.Schema)!.Name, buckets, withDependents: false)).ConfigureAwait(false); // dumped tables are read in their schema
            }
        }

        progress?.Report(++done / steps);
        foreach (var table in plan.Tables)
        {
            if (dataPart && table.Subtype == "graph-edge")
            {
                say($"table data {QualifiedName(table)} left out: graph edges name node ids that a restore numbers anew");
            }
            else if (dataPart)
            {
                say($"table data {QualifiedName(table)}");
                await WriteRowsAsync(table, options.ExtendedInserts ? RowsPerInsert : 1, output, cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(++done / steps);
        }

        if (schemaPart)
        {
            foreach (var key in plan.Tables.SelectMany(t => t.ChildrenOf(ObjectKind.ForeignKey)))
            {
                await Batch(ForeignKeyDdl(key)).ConfigureAwait(false);
            }

            var modules = new Dictionary<DbObject, string>();
            foreach (var module in plan.Modules)
            {
                modules[module] = module.Source ?? await GetDefinitionAsync(module, cancellationToken).ConfigureAwait(false) ?? string.Empty;
            }

            foreach (var module in DumpPlan.ModuleOrder(plan.Modules, m => modules[m]).Where(m => modules[m].Length > 0))
            {
                say($"{module.Kind.ToString().ToLowerInvariant()} {QualifiedName(module)}");
                await Batch(modules[module]).ConfigureAwait(false);
            }

            foreach (var synonym in plan.Synonyms)
            {
                await Batch(ObjectDdl(synonym)!).ConfigureAwait(false);
            }

            foreach (var trigger in plan.Triggers.Where(t => t.Source is not null))
            {
                say($"trigger {QualifiedName(trigger)}");
                await Batch(trigger.Source!).ConfigureAwait(false);
                if (trigger.Properties.ContainsKey("disabled"))
                {
                    await Batch($"DISABLE TRIGGER {QualifiedName(trigger)} ON {QualifiedName(trigger.Parent!)};").ConfigureAwait(false);
                }
            }
        }

        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        say("done");
    }

    /// <summary>A foreign key added after the rows; a disabled one is added without checking them and stays disabled.</summary>
    internal static string ForeignKeyDdl(DbObject key)
    {
        var table = QualifiedName(key.Parent!);
        return key.Properties.ContainsKey("disabled")
            ? $"ALTER TABLE {table} WITH NOCHECK ADD CONSTRAINT {D.QuoteIfNeeded(key.Name)} {key.Source};\nALTER TABLE {table} NOCHECK CONSTRAINT {D.QuoteIfNeeded(key.Name)};"
            : ConstraintDdl(key)!;
    }

    /// <summary>CREATE SCHEMA unless the schema is there already (a restore into a database that has it), with its owner unless left out.</summary>
    internal static string SchemaDdl(DbObject schema, bool noOwner)
    {
        var create = $"CREATE SCHEMA {D.Quote(schema.Name)}{(!noOwner && schema.Owner is { } owner ? " AUTHORIZATION " + D.Quote(owner) : string.Empty)}";
        return $"IF SCHEMA_ID({D.StringLiteral(schema.Name)}) IS NULL EXEC({D.StringLiteral(create)});";
    }

    /// <summary>
    /// What a column is read as for a dump: CLR types as their bytes (which convert back), exact numbers as text (beyond
    /// .NET's decimal), datetime and smalldatetime as ISO 8601 text (their 1/300 seconds do not survive seven digits).
    /// </summary>
    internal static string DumpExpression(DbObject column)
    {
        var name = D.QuoteIfNeeded(column.Name);
        var type = column.Column!.DataType.ToLowerInvariant();
        bool Is(params string[] types) => types.Any(t => type.StartsWith(t, StringComparison.Ordinal));
        return Is("geography", "geometry", "hierarchyid") ? $"CAST({name} AS varbinary(max))"
            : Is("decimal", "numeric") ? $"CONVERT(varchar(50), {name})"
            : Is("datetime", "smalldatetime") && !Is("datetime2", "datetimeoffset") ? $"CONVERT(varchar(23), {name}, 126)"
            : Is("sql_variant") ? $"CONVERT(nvarchar(4000), {name})"
            : name;
    }

    /// <summary>The columns a dump writes: not computed, row version, period (GENERATED ALWAYS) or graph-internal ones, which the server fills.</summary>
    internal static List<DbObject> DumpColumns(DbObject table) =>
        [.. table.ChildrenOf(ObjectKind.Column).Where(c => c.Column is { IsGenerated: false } details
            && details.DataType.ToLowerInvariant() is not ("timestamp" or "rowversion")
            && !c.Properties.ContainsKey("generated_always")
            && !GraphColumn().IsMatch(c.Name))];

    /// <summary>A value as a T-SQL literal: exact numbers as their digits, bytes as 0x…, the rest as the dialect writes them.</summary>
    internal static string DumpLiteral(object? value, bool exact) => value switch
    {
        string digits when exact => digits,
        _ => D.Literal(value),
    };

    private Task WriteRowsAsync(DbObject table, int rowsPerInsert, TextWriter output, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        var columns = DumpColumns(table);
        var name = QualifiedName(table);
        if (columns.Count == 0)
        {
            await WriteDefaultRowsAsync(name, output, cancellationToken).ConfigureAwait(false);
            return;
        }

        var exact = columns.Select(c => c.Column!.DataType.ToLowerInvariant() is var t && (t.StartsWith("decimal", StringComparison.Ordinal) || t.StartsWith("numeric", StringComparison.Ordinal))).ToArray();
        var identity = columns.Any(c => c.Column!.IsIdentity);
        var insert = $"INSERT INTO {name} ({D.ColumnList(columns.Select(c => c.Name))}) VALUES\n";
        // In a transaction, memory-optimized tables are read under their own snapshot.
        var hint = table.Properties.ContainsKey("memory_optimized") ? " WITH (SNAPSHOT)" : string.Empty;
        await using var command = new SqlCommand($"SELECT {string.Join(", ", columns.Select(DumpExpression))} FROM {name}{hint}", _connection) { CommandTimeout = 0 };
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var text = new StringBuilder();
        var rows = 0;
        async Task Flush()
        {
            if (rows > 0)
            {
                text.Append(";\n");
                await output.WriteAsync(text.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            text.Clear();
            rows = 0;
        }

        if (identity)
        {
            await output.WriteAsync($"SET IDENTITY_INSERT {name} ON;\n".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            text.Append(rows == 0 ? insert + "  (" : ",\n  (");
            for (var i = 0; i < columns.Count; i++)
            {
                text.Append(i == 0 ? string.Empty : ", ").Append(DumpLiteral(reader.IsDBNull(i) ? null : reader.GetValue(i), exact[i]));
            }

            text.Append(')');
            if (++rows == rowsPerInsert)
            {
                await Flush().ConfigureAwait(false);
            }
        }

        await Flush().ConfigureAwait(false);
        if (identity)
        {
            await output.WriteAsync($"SET IDENTITY_INSERT {name} OFF;\n".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        await output.WriteAsync("GO\n".AsMemory(), cancellationToken).ConfigureAwait(false);
    });

    /// <summary>The objects of a dump in the order they are created.</summary>
    internal sealed class DumpPlan
    {
        public List<DbObject> Schemas { get; } = [];

        public List<DbObject> Types { get; } = [];

        public List<DbObject> Sequences { get; } = [];

        public List<DbObject> Tables { get; } = [];

        /// <summary>Views, functions and procedures, put in order when their definitions are known.</summary>
        public List<DbObject> Modules { get; } = [];

        public List<DbObject> Synonyms { get; } = [];

        public List<DbObject> Triggers { get; } = [];

        /// <summary>The schemas chosen (every one that is not the system's when none is); of a schema named with tables only, those tables.</summary>
        public static DumpPlan Create(DbObject database, DumpOptions options)
        {
            var plan = new DumpPlan();
            var selected = options.Objects;
            foreach (var schema in database.ChildrenOf(ObjectKind.Schema).Where(s => !s.IsSystem))
            {
                var whole = selected.Count == 0 || selected.Any(o => o.Schema == schema.Name && o.Table is null);
                // A history table is created by its temporal (or ledger) table and filled by the server.
                var tables = schema.ChildrenOf(ObjectKind.Table)
                    .Where(t => t.Subtype is not ("history" or "ledger-history"))
                    .Where(t => whole || selected.Any(o => o.Schema == schema.Name && o.Table == t.Name))
                    .Where(t => !options.ExcludeTables.Contains($"{schema.Name}.{t.Name}", StringComparer.Ordinal))
                    .ToList();
                plan.Tables.AddRange(tables);
                plan.Triggers.AddRange(tables.SelectMany(t => t.ChildrenOf(ObjectKind.Trigger)).Where(_ => options.Triggers));
                if (schema.Name != "dbo" && (whole || tables.Count > 0))
                {
                    plan.Schemas.Add(schema);
                }

                if (whole)
                {
                    plan.Types.AddRange(schema.ChildrenOf(ObjectKind.Type));
                    plan.Sequences.AddRange(schema.ChildrenOf(ObjectKind.Sequence));
                    // A ledger table makes its ledger view itself.
                    plan.Modules.AddRange(schema.Children.Where(c => (c.Kind == ObjectKind.View && c.Subtype != "ledger-view") || (options.Routines && c.Kind is ObjectKind.Function or ObjectKind.Procedure)));
                    plan.Synonyms.AddRange(schema.ChildrenOf(ObjectKind.Synonym));
                }
            }

            return plan;
        }

        /// <summary>DROP … IF EXISTS of what the dump creates, dependents first (foreign keys before their tables).</summary>
        public string CleanScript()
        {
            var sql = new StringBuilder();
            foreach (var module in Modules.Concat(Synonyms).Reverse())
            {
                sql.Append(CultureInfo.InvariantCulture, $"DROP {ObjectSqlKeyword(module.Kind)} IF EXISTS {QualifiedName(module)};\n");
            }

            foreach (var key in Tables.SelectMany(t => t.ChildrenOf(ObjectKind.ForeignKey)))
            {
                sql.Append(CultureInfo.InvariantCulture, $"IF OBJECT_ID({D.StringLiteral(QualifiedName(key))}, N'F') IS NOT NULL ALTER TABLE {QualifiedName(key.Parent!)} DROP CONSTRAINT {D.QuoteIfNeeded(key.Name)};\n");
            }

            foreach (var item in Tables.Cast<DbObject>().Reverse().Concat(Sequences).Concat(Types))
            {
                sql.Append(CultureInfo.InvariantCulture, $"DROP {ObjectSqlKeyword(item.Kind)} IF EXISTS {QualifiedName(item)};\n");
            }

            return sql.ToString();
        }

        /// <summary>The keyword of DROP for a table, view, function, procedure, sequence, synonym or type: its kind's name.</summary>
        private static string ObjectSqlKeyword(ObjectKind kind) => kind.ToString().ToUpperInvariant();

        /// <summary>Modules after the ones their definitions name (as a whole word); a cycle keeps the name order.</summary>
        internal static IEnumerable<DbObject> ModuleOrder(List<DbObject> modules, Func<DbObject, string> definition)
        {
            bool Names(DbObject reader, DbObject read) =>
                reader != read && Regex.IsMatch(definition(reader), $@"(?<![\w@#$]){Regex.Escape(read.Name)}(?![\w@#$])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var left = modules.OrderBy(m => QualifiedName(m), StringComparer.Ordinal).ToList();
            while (left.Count > 0)
            {
                var next = left.FirstOrDefault(m => !left.Any(o => Names(m, o))) ?? left[0];
                left.Remove(next);
                yield return next;
            }
        }
    }
}
