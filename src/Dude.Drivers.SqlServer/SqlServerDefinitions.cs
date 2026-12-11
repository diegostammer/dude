using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Dude.Sdk.Metadata;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// Object DDL: the server's own text (OBJECT_DEFINITION) for modules (views, procedures, functions, triggers), and
/// statements built from the catalog for everything else (tables with their constraints, indexes and options, sequences,
/// synonyms, types, schemas, principals, partitioning).
/// </summary>
public sealed partial class SqlServerSession
{
    public async Task<string?> GetDefinitionAsync(DbObject target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        switch (target.Kind)
        {
            case ObjectKind.View or ObjectKind.Procedure or ObjectKind.Function or ObjectKind.Aggregate or ObjectKind.Trigger:
                return Statement(await ScalarAsync("SELECT OBJECT_DEFINITION(OBJECT_ID(@p0))", cancellationToken, QualifiedName(target)).ConfigureAwait(false));
            case ObjectKind.EventTrigger:
                return Statement(await ScalarAsync(
                    target.Subtype == "server"
                        ? "SELECT m.definition FROM sys.server_sql_modules m JOIN sys.server_triggers t ON t.object_id = m.object_id WHERE t.name = @p0"
                        : "SELECT OBJECT_DEFINITION(object_id) FROM sys.triggers WHERE parent_class = 0 AND name = @p0",
                    cancellationToken, target.Name).ConfigureAwait(false));
            case ObjectKind.Table:
                var table = target.ChildrenOf(ObjectKind.Column).Any() ? target : await InspectObjectAsync(target, cancellationToken).ConfigureAwait(false);
                if (table is null)
                {
                    return null;
                }

                return TableDdl(table, target.Ancestor(ObjectKind.Schema)?.Name, await BucketsAsync(table, cancellationToken).ConfigureAwait(false));
            case ObjectKind.Type:
                return await TypeDdlAsync(target, cancellationToken).ConfigureAwait(false);
            case ObjectKind.Database:
                return $"CREATE DATABASE {D.Quote(target.Name)}{(target.Properties.GetValueOrDefault("collation") is { Length: > 0 } collation ? " COLLATE " + collation : string.Empty)};\n";
            case ObjectKind.Role:
                return await PrincipalDdlAsync(target, cancellationToken).ConfigureAwait(false);
            case ObjectKind.Index:
                return Statement(target.Source);
            case ObjectKind.PrimaryKey or ObjectKind.UniqueKey or ObjectKind.ForeignKey or ObjectKind.CheckConstraint:
                return ConstraintDdl(target);
            default:
                return ObjectDdl(target);
        }
    }

    /// <summary>The bucket count of each hash index of a memory-optimized table (none for other tables).</summary>
    internal async Task<IReadOnlyDictionary<string, long?>> BucketsAsync(DbObject table, CancellationToken cancellationToken) =>
        table.Properties.ContainsKey("memory_optimized")
            ? (await LockedAsync(() => QueryAsync("SELECT name, bucket_count FROM sys.hash_indexes WHERE object_id = OBJECT_ID(@p0)", cancellationToken, true, QualifiedName(table))).ConfigureAwait(false))
                .ToDictionary(r => Str(r[0])!, r => Long(r[1]), StringComparer.Ordinal)
            : new Dictionary<string, long?>();

    /// <summary>DDL the node itself describes: schemas, sequences, synonyms, partition functions and schemes, filegroups, full-text catalogs, certificates and keys.</summary>
    internal static string? ObjectDdl(DbObject target)
    {
        var p = target.Properties;
        switch (target.Kind)
        {
            case ObjectKind.Schema:
                return $"CREATE SCHEMA {D.Quote(target.Name)}{(target.Owner is { } owner ? " AUTHORIZATION " + D.Quote(owner) : string.Empty)};\n";
            case ObjectKind.Sequence:
                var cache = p.GetValueOrDefault("cache") switch
                {
                    "none" => " NO CACHE",
                    "default" or null => string.Empty,
                    var size => " CACHE " + size,
                };
                return $"CREATE SEQUENCE {QualifiedName(target)} AS {p.GetValueOrDefault("data_type")} START WITH {p.GetValueOrDefault("start")} " +
                    $"INCREMENT BY {p.GetValueOrDefault("increment")} MINVALUE {p.GetValueOrDefault("minimum")} MAXVALUE {p.GetValueOrDefault("maximum")}" +
                    $"{(p.GetValueOrDefault("cycle") == "true" ? " CYCLE" : " NO CYCLE")}{cache};\n";
            case ObjectKind.Synonym:
                return $"CREATE SYNONYM {QualifiedName(target)} FOR {p.GetValueOrDefault("target")};\n";
            case ObjectKind.Other when target.Subtype == "partition-function":
                var type = p.GetValueOrDefault("data_type")!;
                var values = (p.GetValueOrDefault("boundaries") ?? string.Empty).Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(v => BoundaryLiteral(type, v));
                return $"CREATE PARTITION FUNCTION {D.Quote(target.Name)} ({type}) AS RANGE {p.GetValueOrDefault("range")} FOR VALUES ({string.Join(", ", values)});\n";
            case ObjectKind.Other when target.Subtype == "partition-scheme":
                var filegroups = (p.GetValueOrDefault("filegroups") ?? "PRIMARY").Split(", ").Select(D.Quote);
                return $"CREATE PARTITION SCHEME {D.Quote(target.Name)} AS PARTITION {D.Quote(p.GetValueOrDefault("function")!)} TO ({string.Join(", ", filegroups)});\n";
            case ObjectKind.Other when target.Subtype == "fulltext-catalog":
                return $"CREATE FULLTEXT CATALOG {D.Quote(target.Name)}{(p.ContainsKey("accent_sensitive") ? " WITH ACCENT_SENSITIVITY = ON" : string.Empty)}" +
                    $"{(p.ContainsKey("default") ? " AS DEFAULT" : string.Empty)};\n";

            // Keys and certificates come back as new ones with the same names and options (their secrets never leave the server).
            case ObjectKind.Other when target.Subtype == "certificate":
                var expiry = p.GetValueOrDefault("expiry") is { } date ? $", EXPIRY_DATE = '{date[..10]}'" : string.Empty;
                return $"CREATE CERTIFICATE {D.Quote(target.Name)} WITH SUBJECT = {D.StringLiteral(p.GetValueOrDefault("subject") ?? target.Name)}{expiry};\n";
            case ObjectKind.Other when target.Subtype == "symmetric-key":
                return $"CREATE SYMMETRIC KEY {D.Quote(target.Name)} WITH ALGORITHM = {p.GetValueOrDefault("algorithm")} " +
                    $"ENCRYPTION BY {p.GetValueOrDefault("encrypted_by") ?? "PASSWORD = N'<password>'"};\n";
            case ObjectKind.Other when target.Subtype == "asymmetric-key":
                return $"CREATE ASYMMETRIC KEY {D.Quote(target.Name)} WITH ALGORITHM = {p.GetValueOrDefault("algorithm")};\n";
            case ObjectKind.Tablespace:
                var contains = target.Subtype switch
                {
                    "filestream data filegroup" => " CONTAINS FILESTREAM",
                    "memory optimized data filegroup" => " CONTAINS MEMORY_OPTIMIZED_DATA",
                    _ => string.Empty,
                };
                // Every database has its PRIMARY filegroup.
                return target.Name == "PRIMARY" ? null : $"ALTER DATABASE CURRENT ADD FILEGROUP {D.Quote(target.Name)}{contains};\n";
            default:
                return null;
        }
    }

    /// <summary>The types whose partition boundaries are written as bare numbers.</summary>
    private static readonly HashSet<string> NumericTypes = ["int", "bigint", "smallint", "tinyint", "decimal", "numeric", "float", "real", "money", "smallmoney", "bit"];

    /// <summary>A partition boundary as a literal of the function's type: numbers as they are, everything else quoted.</summary>
    internal static string BoundaryLiteral(string type, string value) => NumericTypes.Contains(type) ? value : D.StringLiteral(value);

    /// <summary>ALTER TABLE … ADD CONSTRAINT for a key, foreign key or check of a loaded table.</summary>
    internal static string? ConstraintDdl(DbObject constraint) => constraint.Parent is null || constraint.Source is null
        ? null
        : $"ALTER TABLE {QualifiedName(constraint.Parent)} ADD CONSTRAINT {D.QuoteIfNeeded(constraint.Name)} {constraint.Source};\n";

    /// <summary>Hidden columns SQL Server adds to graph node and edge tables itself (named after the table's internal id).</summary>
    [GeneratedRegex(@"^(\$?(node_id|edge_id|from_id|to_id)_|graph_id_|from_obj_id_|to_obj_id_)[0-9A-F]{32}$")]
    private static partial Regex GraphColumn();

    /// <summary>
    /// CREATE TABLE from a loaded table: columns (identity, computed, defaults, collation, sparse, GENERATED ALWAYS,
    /// hidden), keys, checks and foreign keys inline, the system-time period, graph, memory-optimized, temporal and
    /// ledger options, the filegroup or partition scheme; then its other indexes and its triggers. Without
    /// <paramref name="withDependents"/> (a dump, which loads the rows first), the foreign keys and triggers are left out.
    /// </summary>
    internal static string TableDdl(DbObject table, string? schema, IReadOnlyDictionary<string, long?> buckets, bool withDependents = true)
    {
        var p = table.Properties;
        var memory = p.ContainsKey("memory_optimized");
        var lines = new List<string>();
        string? periodStart = null;
        string? periodEnd = null;
        foreach (var column in table.ChildrenOf(ObjectKind.Column).Where(c => !GraphColumn().IsMatch(c.Name)))
        {
            var generated = column.Properties.GetValueOrDefault("generated_always");
            periodStart = generated == "AS_ROW_START" ? column.Name : periodStart;
            periodEnd = generated == "AS_ROW_END" ? column.Name : periodEnd;
            lines.Add(ColumnDdl(column));
        }

        var indexes = table.ChildrenOf(ObjectKind.Index).ToList();
        foreach (var key in table.Children.Where(c => c.Kind is ObjectKind.PrimaryKey or ObjectKind.UniqueKey))
        {
            lines.Add($"CONSTRAINT {D.QuoteIfNeeded(key.Name)} {key.Source}{Bucket(buckets, key.Name)}");
        }

        foreach (var check in table.ChildrenOf(ObjectKind.CheckConstraint))
        {
            lines.Add($"CONSTRAINT {D.QuoteIfNeeded(check.Name)} {check.Source}");
        }

        foreach (var foreignKey in table.ChildrenOf(ObjectKind.ForeignKey).Where(_ => withDependents))
        {
            lines.Add($"CONSTRAINT {D.QuoteIfNeeded(foreignKey.Name)} {foreignKey.Source}");
        }

        if (memory)
        {
            // Memory-optimized tables declare their indexes inline.
            foreach (var index in indexes.Where(i => i.Index!.IsPrimary is false && !table.Children.Any(k => k.Kind == ObjectKind.UniqueKey && k.Name == i.Name)))
            {
                var hash = index.Index!.Method!.Contains("hash", StringComparison.Ordinal);
                lines.Add($"INDEX {D.QuoteIfNeeded(index.Name)} {(hash ? "HASH" : "NONCLUSTERED")} ({D.ColumnList(index.Index.Columns)}){Bucket(buckets, index.Name)}");
            }
        }

        if (periodStart is not null && periodEnd is not null)
        {
            lines.Add($"PERIOD FOR SYSTEM_TIME ({D.QuoteIfNeeded(periodStart)}, {D.QuoteIfNeeded(periodEnd)})");
        }

        var ddl = new StringBuilder($"CREATE TABLE {D.Qualify(schema, table.Name)} (\n    ").AppendJoin(",\n    ", lines).Append("\n)");
        ddl.Append(table.Subtype switch
        {
            "graph-node" => " AS NODE",
            "graph-edge" => " AS EDGE",
            _ => string.Empty,
        });
        var options = new List<string>();
        if (memory)
        {
            options.Add("MEMORY_OPTIMIZED = ON");
            options.Add("DURABILITY = " + p.GetValueOrDefault("durability", "SCHEMA_AND_DATA"));
        }

        if (p.GetValueOrDefault("temporal_type") == "SYSTEM_VERSIONED_TEMPORAL_TABLE")
        {
            options.Add(p.GetValueOrDefault("history_table") is { } history
                ? $"SYSTEM_VERSIONING = ON (HISTORY_TABLE = {D.Qualify(history.Split('.', 2))})"
                : "SYSTEM_VERSIONING = ON");
        }

        if (p.GetValueOrDefault("compression") is { } compression)
        {
            options.Add("DATA_COMPRESSION = " + compression);
        }

        switch (p.GetValueOrDefault("ledger_type"))
        {
            case "APPEND_ONLY_LEDGER_TABLE":
                options.Add("LEDGER = ON (APPEND_ONLY = ON)");
                break;
            case "UPDATABLE_LEDGER_TABLE":
                options.Add("LEDGER = ON");
                break;
        }

        // Where the table goes comes before its options (CREATE TABLE … ON … WITH (…)).
        if (p.GetValueOrDefault("partition_scheme") is { } scheme && p.GetValueOrDefault("partition_column") is { } partitionColumn)
        {
            ddl.Append($" ON {D.Quote(scheme)} ({D.QuoteIfNeeded(partitionColumn)})");
        }
        else if (!memory && p.GetValueOrDefault("filegroup") is { } filegroup && filegroup != "PRIMARY")
        {
            ddl.Append($" ON {D.Quote(filegroup)}");
        }

        if (options.Count > 0)
        {
            ddl.Append(" WITH (").AppendJoin(", ", options).Append(')');
        }

        ddl.Append(";\n");
        var name = D.Qualify(schema, table.Name);
        foreach (var constraint in table.Children.Where(c => (c.Kind == ObjectKind.CheckConstraint || (withDependents && c.Kind == ObjectKind.ForeignKey)) && c.Properties.ContainsKey("disabled")))
        {
            ddl.Append(CultureInfo.InvariantCulture, $"ALTER TABLE {name} NOCHECK CONSTRAINT {D.QuoteIfNeeded(constraint.Name)};\n");
        }

        if (!memory)
        {
            // Graph tables index their internal id column themselves.
            foreach (var index in indexes.Where(i => i.Source is not null && !i.Index!.Columns.Any(c => GraphColumn().IsMatch(c))))
            {
                ddl.Append('\n').Append(index.Source).Append(";\n");
            }
        }

        foreach (var trigger in table.ChildrenOf(ObjectKind.Trigger).Where(t => withDependents && t.Source is not null))
        {
            ddl.Append("GO\n").Append(trigger.Source!.Trim()).Append("\nGO\n");
            if (trigger.Properties.ContainsKey("disabled"))
            {
                ddl.Append(CultureInfo.InvariantCulture, $"DISABLE TRIGGER {D.Qualify(schema, trigger.Name)} ON {name};\n");
            }
        }

        return ddl.ToString();
    }

    private static string Bucket(IReadOnlyDictionary<string, long?> buckets, string index) =>
        buckets.GetValueOrDefault(index) is { } count ? string.Create(CultureInfo.InvariantCulture, $" WITH (BUCKET_COUNT = {count})") : string.Empty;

    /// <summary>One column of CREATE TABLE.</summary>
    internal static string ColumnDdl(DbObject column)
    {
        var c = column.Column!;
        var p = column.Properties;
        var name = D.QuoteIfNeeded(column.Name);
        if (c.GeneratedExpression is { } expression)
        {
            return $"{name} AS {expression}{(p.ContainsKey("persisted") ? " PERSISTED" : string.Empty)}";
        }

        var text = new StringBuilder(name).Append(' ').Append(c.DataType);
        if (c.Collation is { } collation)
        {
            text.Append(" COLLATE ").Append(collation);
        }

        if (p.ContainsKey("sparse"))
        {
            text.Append(" SPARSE");
        }

        if (p.GetValueOrDefault("masking_function") is { } mask)
        {
            text.Append(" MASKED WITH (FUNCTION = ").Append(D.StringLiteral(mask).TrimStart('N')).Append(')');
        }

        if (p.ContainsKey("filestream"))
        {
            text.Append(" FILESTREAM");
        }

        if (c.IsIdentity)
        {
            text.Append(CultureInfo.InvariantCulture, $" IDENTITY({p.GetValueOrDefault("identity_seed", "1")}, {p.GetValueOrDefault("identity_increment", "1")})");
        }

        if (p.ContainsKey("rowguidcol"))
        {
            text.Append(" ROWGUIDCOL");
        }

        if (p.GetValueOrDefault("generated_always") is { } generated)
        {
            // AS_ROW_START, AS_TRANSACTION_ID_END, AS_SEQUENCE_NUMBER_START: the last word is START or END.
            var last = generated.LastIndexOf('_');
            text.Append(" GENERATED ALWAYS AS ").Append(generated[3..last]).Append(' ').Append(generated[(last + 1)..]);
        }

        if (p.ContainsKey("hidden"))
        {
            text.Append(" HIDDEN");
        }

        text.Append(c.Nullable ? " NULL" : " NOT NULL");
        if (c.Default is { } value)
        {
            text.Append(p.GetValueOrDefault("default_name") is { } constraint && !constraint.StartsWith("DF__", StringComparison.Ordinal)
                ? $" CONSTRAINT {D.QuoteIfNeeded(constraint)} DEFAULT {value}"
                : " DEFAULT " + value);
        }

        return text.ToString();
    }

    /// <summary>CREATE TYPE: an alias of a system type, a table type with its columns, or a CLR type from its assembly.</summary>
    private async Task<string?> TypeDdlAsync(DbObject type, CancellationToken cancellationToken)
    {
        var name = QualifiedName(type);
        switch (type.Subtype)
        {
            case "alias":
                return $"CREATE TYPE {name} FROM {type.Properties.GetValueOrDefault("base_type")}{(type.Properties.GetValueOrDefault("nullable") == "false" ? " NOT NULL" : " NULL")};\n";
            case "table":
                var columns = await LockedAsync(() => QueryAsync(
                    "SELECT c.object_id, c.name, c.column_id, TYPE_NAME(c.user_type_id), SCHEMA_NAME(ty.schema_id), ty.is_user_defined, c.max_length, c.precision, c.scale, " +
                    "c.is_nullable, c.collation_name, dc.definition, c.is_identity, CAST(ic.seed_value AS nvarchar(40)), CAST(ic.increment_value AS nvarchar(40)), cc.definition, " +
                    "cc.is_persisted, c.is_sparse, c.is_column_set, c.is_rowguidcol, c.is_filestream, NULL, NULL, NULL, NULL, NULL, NULL, NULL FROM sys.table_types tt " +
                    "JOIN sys.columns c ON c.object_id = tt.type_table_object_id JOIN sys.types ty ON ty.user_type_id = c.user_type_id " +
                    "LEFT JOIN sys.default_constraints dc ON dc.object_id = c.default_object_id LEFT JOIN sys.identity_columns ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id " +
                    "LEFT JOIN sys.computed_columns cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id " +
                    "WHERE tt.user_type_id = TYPE_ID(@p0) ORDER BY c.column_id", cancellationToken, false, name)).ConfigureAwait(false);
                var database = Server.Settings.GetValueOrDefault("collation");
                return $"CREATE TYPE {name} AS TABLE (\n    {string.Join(",\n    ", columns.Select(r => ColumnDdl(ColumnNode(r, database))))}\n);\n";
            default:
                var clr = await LockedAsync(() => QueryAsync(
                    "SELECT a.name, t.assembly_class FROM sys.assembly_types t JOIN sys.assemblies a ON a.assembly_id = t.assembly_id WHERE t.user_type_id = TYPE_ID(@p0)",
                    cancellationToken, false, name)).ConfigureAwait(false);
                return clr.Count == 0 ? null : $"CREATE TYPE {name} EXTERNAL NAME {D.Quote(Str(clr[0][0])!)}.{D.Quote(Str(clr[0][1])!)};\n";
        }
    }

    /// <summary>CREATE USER (for its login, or without one) or CREATE ROLE with its members.</summary>
    private async Task<string?> PrincipalDdlAsync(DbObject principal, CancellationToken cancellationToken)
    {
        var name = D.Quote(principal.Name);
        if (principal.Subtype is "role")
        {
            var members = await LockedAsync(() => QueryAsync(
                "SELECT m.name FROM sys.database_role_members rm JOIN sys.database_principals r ON r.principal_id = rm.role_principal_id " +
                "JOIN sys.database_principals m ON m.principal_id = rm.member_principal_id WHERE r.name = @p0 ORDER BY m.name", cancellationToken, false, principal.Name)).ConfigureAwait(false);
            var ddl = new StringBuilder($"CREATE ROLE {name};\n");
            foreach (var member in members)
            {
                ddl.Append(CultureInfo.InvariantCulture, $"ALTER ROLE {name} ADD MEMBER {D.Quote(Str(member[0])!)};\n");
            }

            return ddl.ToString();
        }

        return UserDdl(principal);
    }

    /// <summary>CREATE USER of a database principal: from its login, from Entra ID (external), or without a login.</summary>
    internal static string? UserDdl(DbObject principal)
    {
        var name = D.Quote(principal.Name);
        var schema = principal.Properties.GetValueOrDefault("default_schema") is { } s ? " WITH DEFAULT_SCHEMA = " + D.Quote(s) : string.Empty;
        return principal.Subtype switch
        {
            "application-role" => $"CREATE APPLICATION ROLE {name} WITH PASSWORD = N'<password>'{schema.Replace(" WITH ", ", ", StringComparison.Ordinal)};\n",
            "external-user" or "external-group" => $"CREATE USER {name} FROM EXTERNAL PROVIDER{schema};\n",
            _ when principal.Properties.GetValueOrDefault("login") is { } login => $"CREATE USER {name} FOR LOGIN {D.Quote(login)}{schema};\n",
            _ => $"CREATE USER {name} WITHOUT LOGIN{schema};\n",
        };
    }

    /// <summary>One value of a catalog query run under the session's lock.</summary>
    private Task<string?> ScalarAsync(string sql, CancellationToken cancellationToken, params object?[] parameters) => LockedAsync(async () =>
    {
        var rows = await QueryAsync(sql, cancellationToken, true, parameters).ConfigureAwait(false);
        return rows.Count == 0 ? null : Str(rows[0][0]);
    });

    private static string? Statement(string? sql) => sql is null ? null : sql.Trim() + "\n";

    internal static long? Long(object? value) => value is null ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
}
