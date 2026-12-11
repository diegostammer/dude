using System.Globalization;
using System.Text.RegularExpressions;
using Dude.Sdk;
using Dude.Sdk.Backup;
using Dude.Sdk.Metadata;
using Npgsql;

namespace Dude.Drivers.PostgreSql;

/// <summary>
/// The built-in dump: a plain SQL script written without pg_dump, from the metadata tree and the rows themselves. Rows
/// are read as text and written as INSERTs of literals, which PostgreSQL casts back to each column's type.
/// </summary>
public sealed partial class PostgresSession : ISqlDumper
{
    public async Task DumpAsync(DumpOptions options, TextWriter output, IProgress<double>? progress = null, Action<string>? log = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        var say = log ?? (_ => { });
        var begin = options.Consistency == DumpConsistency.SingleTransaction ? "BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY" : "BEGIN";
        await LockedAsync(() => RunSilentAsync(begin, cancellationToken)).ConfigureAwait(false);
        try
        {
            var schemas = options.Objects.Select(o => o.Schema).Distinct(StringComparer.Ordinal).ToArray();
            var database = await InspectAsync(new InspectionScope { Schemas = schemas, Level = IntrospectionLevel.Full }, cancellationToken).ConfigureAwait(false);
            var plan = DumpPlan.Create(database, options);
            if (options.Consistency == DumpConsistency.LockTables && plan.Tables.Count > 0)
            {
                var names = string.Join(", ", plan.Tables.Select(PostgresDdl.Name));
                say("LOCK TABLE " + names);
                await LockedAsync(() => RunSilentAsync($"LOCK TABLE {names} IN SHARE MODE", cancellationToken)).ConfigureAwait(false);
            }

            await WriteDumpAsync(plan, options, output, progress, say, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await LockedAsync(() => RunSilentAsync("ROLLBACK", CancellationToken.None)).ConfigureAwait(false);
            throw e.Rethrow();
        }

        await LockedAsync(() => RunSilentAsync("ROLLBACK", CancellationToken.None)).ConfigureAwait(false);
    }

    private async Task WriteDumpAsync(DumpPlan plan, DumpOptions options, TextWriter output, IProgress<double>? progress, Action<string> say, CancellationToken cancellationToken)
    {
        var schemaPart = options.Content != DumpContent.DataOnly;
        var dataPart = options.Content != DumpContent.SchemaOnly;
        var steps = (double)(plan.Tables.Count(t => t.Subtype != "partitioned") + 1);
        var done = 0;
        await output.WriteLineAsync($"-- DUDE built-in dump of database {CurrentDatabase}".AsMemory(), cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync($"-- Server: {Server.DisplayName}; written {DateTimeOffset.UtcNow:u}".AsMemory(), cancellationToken).ConfigureAwait(false);
        foreach (var line in (options.Comment ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            await output.WriteLineAsync(("-- " + line).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        await output.WriteLineAsync("""

            SET client_encoding = 'UTF8';
            SET standard_conforming_strings = on;
            SET check_function_bodies = false;
            SET client_min_messages = warning;

            """.AsMemory(), cancellationToken).ConfigureAwait(false);
        if (schemaPart)
        {
            say("schema");
            await output.WriteAsync(plan.SchemaScript(options).AsMemory(), cancellationToken).ConfigureAwait(false);
            foreach (var sequence in plan.Sequences)
            {
                await output.WriteAsync((await GetDefinitionAsync(sequence, cancellationToken).ConfigureAwait(false) ?? string.Empty).AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            foreach (var routine in plan.Routines)
            {
                say($"function {PostgresDdl.Name(routine)}");
                await output.WriteLineAsync((routine.Source!.TrimEnd() + ";\n").AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            foreach (var table in plan.Tables)
            {
                await output.WriteLineAsync(PostgresDdl.TableBody(table, foreignKeys: false, owner: !options.NoOwner).AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        progress?.Report(++done / steps);
        foreach (var table in plan.Tables.Where(t => t.Subtype != "partitioned"))
        {
            if (dataPart)
            {
                say($"table data {PostgresDdl.Name(table)}");
                await WriteRowsAsync(table, output, cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(++done / steps);
        }

        if (dataPart)
        {
            foreach (var sequence in plan.Sequences)
            {
                var name = PostgresDdl.Name(sequence);
                var row = (await LockedAsync(() => QueryAsync($"SELECT last_value, is_called FROM {name}", cancellationToken)).ConfigureAwait(false))[0];
                await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                    $"SELECT pg_catalog.setval({PostgresDialect.Instance.StringLiteral(name)}, {row[0]}, {((bool)row[1]! ? "true" : "false")});").AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        if (schemaPart)
        {
            await output.WriteLineAsync(plan.PostDataScript(options).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        say("done");
    }

    private Task WriteRowsAsync(DbObject table, TextWriter output, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        var dialect = PostgresDialect.Instance;
        var columns = table.ChildrenOf(ObjectKind.Column).Where(c => c.Column?.IsGenerated != true).ToList();
        if (columns.Count == 0)
        {
            return;
        }

        var name = PostgresDdl.Name(table);
        var head = $"INSERT INTO {name} ({dialect.ColumnList(columns.Select(c => c.Name))})"
            + (columns.Any(c => c.Properties.GetValueOrDefault("identity") == "always") ? " OVERRIDING SYSTEM VALUE" : string.Empty) + " VALUES (";
        var select = $"SELECT {string.Join(", ", columns.Select(c => dialect.QuoteIfNeeded(c.Name) + "::text"))} FROM ONLY {name}";
        await using var command = new NpgsqlCommand(select, Connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var values = new string[columns.Count];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = reader.IsDBNull(i) ? "NULL" : dialect.StringLiteral(reader.GetString(i));
            }

            await output.WriteLineAsync((head + string.Join(", ", values) + ");").AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        await output.WriteLineAsync().ConfigureAwait(false);
    });

    /// <summary>What a built-in dump contains, in the order it must be created.</summary>
    internal sealed partial class DumpPlan
    {
        public List<DbObject> Schemas { get; } = [];

        /// <summary>Schemas dumped whole (types, views and routines come along); of the others only the chosen tables.</summary>
        public HashSet<string> WholeSchemaNames { get; } = new(StringComparer.Ordinal);

        public List<DbObject> Types { get; } = [];

        public List<DbObject> Sequences { get; } = [];

        public List<DbObject> Routines { get; } = [];

        /// <summary>Tables, partitioned parents before their partitions.</summary>
        public List<DbObject> Tables { get; } = [];

        public List<DbObject> Views { get; } = [];

        public List<DbObject> Extensions { get; } = [];

        [GeneratedRegex(@"nextval\('([^']+)'")]
        private static partial Regex NextVal();

        public static DumpPlan Create(DbObject database, DumpOptions options)
        {
            var plan = new DumpPlan();
            var selected = options.Objects;
            var schemas = database.ChildrenOf(ObjectKind.Schema).Where(s => !s.IsSystem).ToList();
            var whole = selected.Count == 0 ? schemas : schemas.Where(s => selected.Any(o => o.Schema == s.Name && o.Table is null)).ToList();
            plan.WholeSchemaNames.UnionWith(whole.Select(s => s.Name));
            if (selected.Count == 0)
            {
                plan.Extensions.AddRange(database.ChildrenOf(ObjectKind.Extension).Where(e => e.Name != "plpgsql"));
            }

            foreach (var schema in schemas)
            {
                var isWhole = whole.Contains(schema);
                var tables = schema.ChildrenOf(ObjectKind.Table)
                    .Where(t => isWhole || selected.Any(o => o.Schema == schema.Name && o.Table == t.Name))
                    .Where(t => !options.ExcludeTables.Contains($"{schema.Name}.{t.Name}", StringComparer.Ordinal))
                    .ToList();
                if (!isWhole && tables.Count == 0)
                {
                    continue;
                }

                plan.Schemas.Add(schema);
                plan.Tables.AddRange(tables.Where(t => t.Subtype != "partition"));
                plan.Tables.AddRange(tables.Where(t => t.Subtype == "partition"));
                if (isWhole)
                {
                    plan.Types.AddRange(schema.Children.Where(c => c.Kind is ObjectKind.Type or ObjectKind.Domain));
                    plan.Sequences.AddRange(schema.ChildrenOf(ObjectKind.Sequence));
                    plan.Routines.AddRange(schema.Children.Where(c => c.Kind is ObjectKind.Function or ObjectKind.Procedure && c.Source is not null && !c.Properties.ContainsKey("extension_member")));
                    plan.Views.AddRange(schema.Children.Where(c => c.Kind is ObjectKind.View or ObjectKind.MaterializedView));
                }
                else
                {
                    // Chosen tables bring the sequences their defaults draw from.
                    var used = tables.SelectMany(t => t.ChildrenOf(ObjectKind.Column))
                        .Select(c => c.Column!.Default is { } d ? NextVal().Match(d) : Match.Empty) // the inspector reads every column with its details
                        .Where(m => m.Success)
                        .Select(m => m.Groups[1].Value.Split('.')[^1].Trim('"'))
                        .ToHashSet(StringComparer.Ordinal);
                    plan.Sequences.AddRange(schema.ChildrenOf(ObjectKind.Sequence).Where(s => used.Contains(s.Name)));
                }
            }

            // Views over views: create them in the order the server created them.
            plan.Views.Sort((a, b) => long.Parse(a.Id ?? "0", CultureInfo.InvariantCulture).CompareTo(long.Parse(b.Id ?? "0", CultureInfo.InvariantCulture)));
            return plan;
        }

        /// <summary>DROP (when cleaning), schemas, extensions and types.</summary>
        public string SchemaScript(DumpOptions options)
        {
            var d = PostgresDialect.Instance;
            var exists = options.IfExists ? " IF EXISTS" : string.Empty;
            var sql = new System.Text.StringBuilder();
            if (options.Clean)
            {
                // A whole schema (other than public) goes at once; anything else goes object by object.
                var dropped = Schemas.Where(s => WholeSchemaNames.Contains(s.Name) && s.Name != "public").ToList();
                foreach (var schema in dropped)
                {
                    sql.Append(CultureInfo.InvariantCulture, $"DROP SCHEMA{exists} {d.QuoteIfNeeded(schema.Name)} CASCADE;\n");
                }

                foreach (var other in Views.Concat(Enumerable.Reverse(Tables)).Concat(Sequences).Concat(Types).Where(o => !dropped.Contains(o.Parent!)))
                {
                    var kind = other.Kind switch
                    {
                        ObjectKind.View => "VIEW",
                        ObjectKind.MaterializedView => "MATERIALIZED VIEW",
                        ObjectKind.Sequence => "SEQUENCE",
                        ObjectKind.Domain => "DOMAIN",
                        ObjectKind.Type => "TYPE",
                        _ => "TABLE",
                    };
                    sql.Append(CultureInfo.InvariantCulture, $"DROP {kind}{exists} {PostgresDdl.Name(other)} CASCADE;\n");
                }

                sql.Append('\n');
            }

            foreach (var schema in Schemas)
            {
                sql.Append(schema.Name == "public" || !WholeSchemaNames.Contains(schema.Name)
                    ? $"CREATE SCHEMA IF NOT EXISTS {d.QuoteIfNeeded(schema.Name)};\n"
                    : options.NoOwner ? $"CREATE SCHEMA {d.QuoteIfNeeded(schema.Name)};\n" : PostgresDdl.Schema(schema));
            }

            foreach (var extension in Extensions)
            {
                sql.Append(CultureInfo.InvariantCulture, $"CREATE EXTENSION IF NOT EXISTS {d.QuoteIfNeeded(extension.Name)};\n");
            }

            sql.Append('\n');
            foreach (var type in Types)
            {
                sql.Append(PostgresDdl.Type(type));
            }

            return sql.ToString();
        }

        /// <summary>Views, foreign keys, indexes, triggers, comments and materialized view data, after the rows.</summary>
        public string PostDataScript(DumpOptions options)
        {
            var sql = new System.Text.StringBuilder();
            foreach (var view in Views)
            {
                sql.Append('\n').Append(PostgresDdl.View(view));
                if (!options.NoOwner && view.Owner is { } owner)
                {
                    var kind = view.Kind == ObjectKind.MaterializedView ? "MATERIALIZED VIEW" : "VIEW";
                    sql.Append(CultureInfo.InvariantCulture, $"ALTER {kind} {PostgresDdl.Name(view)} OWNER TO {PostgresDialect.Instance.QuoteIfNeeded(owner)};\n");
                }
            }

            foreach (var table in Tables)
            {
                foreach (var key in table.ChildrenOf(ObjectKind.ForeignKey))
                {
                    sql.Append(CultureInfo.InvariantCulture,
                        $"\nALTER TABLE {PostgresDdl.Name(table)} ADD CONSTRAINT {PostgresDialect.Instance.QuoteIfNeeded(key.Name)} {PostgresDdl.Constraint(key)};\n");
                }

                sql.Append(PostgresDdl.TableExtras(table));
            }

            return sql.ToString();
        }
    }
}
