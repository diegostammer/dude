using System.Globalization;
using System.Text;
using Dude.Sdk.Metadata;
using MySqlConnector;

namespace Dude.Drivers.MySql;

/// <summary>
/// Introspection from information_schema, with columns chosen by what the server's catalog has (probed when the session
/// opened). MySQL databases are the schemas of the single catalog node.
/// </summary>
public sealed partial class MySqlSession : ISchemaInspector
{
    internal static readonly string[] SystemSchemas = ["information_schema", "mysql", "performance_schema", "sys"];

    private static MySqlDialect D => MySqlDialect.Instance;

    private bool Has(string feature) => Server.Supports(feature);

    /// <summary>The single catalog: MySQL databases are its schemas (see <see cref="Sdk.Drivers.DriverInfo.SchemasAreDatabases"/>).</summary>
    public Task<IReadOnlyList<DbObject>> ListDatabasesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DbObject> result = [CatalogNode(IntrospectionLevel.NamesOnly)];
        return Task.FromResult(result);
    }

    private DbObject CatalogNode(IntrospectionLevel level)
    {
        var catalog = new DbObject(ObjectKind.Database, Catalog) { Comment = Server.DisplayName, Level = level, RefreshedAt = DateTimeOffset.UtcNow };
        catalog.Properties["character_set"] = Server.Settings.GetValueOrDefault("character_set_server") ?? string.Empty;
        catalog.Properties["collation"] = Server.Settings.GetValueOrDefault("collation_server") ?? string.Empty;
        return catalog;
    }

    public Task<DbObject> InspectAsync(InspectionScope scope, CancellationToken cancellationToken = default) => LockedAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(scope);
        var catalog = CatalogNode(scope.Level);
        var schemas = await LoadSchemasAsync(catalog, scope, cancellationToken).ConfigureAwait(false);
        await LoadSchemaContentsAsync(schemas, scope.Level, null, cancellationToken).ConfigureAwait(false);
        await LoadAccountsAsync(catalog, cancellationToken).ConfigureAwait(false);
        return catalog;
    });

    public Task<DbObject?> InspectObjectAsync(DbObject target, CancellationToken cancellationToken = default) => LockedAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(target);
        var schemaName = target.Ancestor(ObjectKind.Schema)?.Name;
        if (schemaName is null || target.Kind is ObjectKind.Schema or ObjectKind.Database)
        {
            return (DbObject?)null;
        }

        var schema = new DbObject(ObjectKind.Schema, schemaName);
        var holder = new Dictionary<string, DbObject>(StringComparer.Ordinal) { [schemaName] = schema };
        await LoadSchemaContentsAsync(holder, IntrospectionLevel.Full, target, cancellationToken).ConfigureAwait(false);
        var found = schema.Children.FirstOrDefault(c => c.Kind == target.Kind && c.Name == target.Name);
        if (found is not null)
        {
            schema.Remove(found);
            found.RefreshedAt = DateTimeOffset.UtcNow;
        }

        return found;
    });

    private async Task<Dictionary<string, DbObject>> LoadSchemasAsync(DbObject catalog, InspectionScope scope, CancellationToken cancellationToken)
    {
        var schemas = new Dictionary<string, DbObject>(StringComparer.Ordinal);
        foreach (var r in await QueryAsync(
            "SELECT SCHEMA_NAME, DEFAULT_CHARACTER_SET_NAME, DEFAULT_COLLATION_NAME FROM information_schema.SCHEMATA ORDER BY SCHEMA_NAME",
            cancellationToken).ConfigureAwait(false))
        {
            var name = Str(r[0])!;
            // A schema whose name starts with a dot is kept hidden by tools (DUDE's shared snippets, for one).
            var isSystem = SystemSchemas.Contains(name, StringComparer.OrdinalIgnoreCase) || name.StartsWith('.');
            if ((isSystem && !scope.IncludeSystem) || (scope.Schemas.Count > 0 && !scope.Schemas.Contains(name)))
            {
                continue;
            }

            var schema = catalog.Add(new DbObject(ObjectKind.Schema, name) { IsSystem = isSystem, Level = scope.Level, RefreshedAt = DateTimeOffset.UtcNow });
            SetIf(schema, "character_set", r[1]);
            SetIf(schema, "collation", r[2]);
            schemas[name] = schema;
        }

        return schemas;
    }

    /// <summary>Loads tables, views, sequences, routines and events of <paramref name="schemas"/>; <paramref name="only"/> narrows to one object.</summary>
    private async Task LoadSchemaContentsAsync(Dictionary<string, DbObject> schemas, IntrospectionLevel level, DbObject? only, CancellationToken cancellationToken)
    {
        if (schemas.Count == 0)
        {
            return;
        }

        var names = schemas.Keys.ToArray();
        var onlyName = only?.Name;
        var relations = new Dictionary<(string Schema, string Name), DbObject>();
        if (only is null || only.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.Sequence)
        {
            var (filter, parameters) = Filter("TABLE_SCHEMA", names, "TABLE_NAME", onlyName);
            foreach (var r in await QueryAsync(
                "SELECT TABLE_SCHEMA, TABLE_NAME, TABLE_TYPE, ENGINE, ROW_FORMAT, TABLE_ROWS, DATA_LENGTH, INDEX_LENGTH, AUTO_INCREMENT, TABLE_COLLATION, " +
                $"CREATE_OPTIONS, TABLE_COMMENT FROM information_schema.TABLES WHERE {filter} ORDER BY TABLE_SCHEMA, TABLE_NAME",
                cancellationToken, parameters).ConfigureAwait(false))
            {
                var node = RelationNode(r, level);
                schemas[Str(r[0])!].Add(node);
                relations[(Str(r[0])!, node.Name)] = node;
            }

            if (level != IntrospectionLevel.NamesOnly && relations.Count > 0)
            {
                await LoadColumnsAsync(relations, names, onlyName, cancellationToken).ConfigureAwait(false);
                await LoadConstraintsAsync(relations, names, onlyName, cancellationToken).ConfigureAwait(false);
                await LoadIndexesAsync(relations, names, onlyName, cancellationToken).ConfigureAwait(false);
                await LoadTriggersAsync(relations, names, onlyName, level, cancellationToken).ConfigureAwait(false);
                await LoadPartitionsAsync(relations, names, onlyName, cancellationToken).ConfigureAwait(false);
                await LoadViewsAsync(relations, names, onlyName, level, cancellationToken).ConfigureAwait(false);
            }
        }

        if (only is null || only.Kind is ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Package)
        {
            await LoadRoutinesAsync(schemas, level, onlyName, cancellationToken).ConfigureAwait(false);
        }

        if ((only is null || only.Kind == ObjectKind.Job) && Has("events"))
        {
            await LoadEventsAsync(schemas, level, onlyName, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A table, view or sequence from an information_schema.TABLES row.</summary>
    internal static DbObject RelationNode(object?[] r, IntrospectionLevel level)
    {
        var type = Str(r[2]) ?? string.Empty;
        var kind = type switch
        {
            "VIEW" or "SYSTEM VIEW" => ObjectKind.View,
            "SEQUENCE" => ObjectKind.Sequence,
            _ => ObjectKind.Table,
        };
        var options = Str(r[10]) ?? string.Empty;
        var subtype = type switch
        {
            "SYSTEM VERSIONED" => "system-versioned",
            "TEMPORARY" or "LOCAL TEMPORARY" => "temporary",
            _ when options.Contains("partitioned", StringComparison.OrdinalIgnoreCase) => "partitioned",
            _ => null,
        };
        var data = Long(r[6]);
        var index = Long(r[7]);
        var node = new DbObject(kind, Str(r[1])!)
        {
            Subtype = subtype,
            IsSystem = type == "SYSTEM VIEW",
            RowEstimate = kind == ObjectKind.Table ? Long(r[5]) : null,
            SizeBytes = data is null && index is null ? null : (data ?? 0) + (index ?? 0),
            Comment = kind == ObjectKind.View || Str(r[11]) is not { Length: > 0 } comment ? null : comment,
            Level = level,
            RefreshedAt = DateTimeOffset.UtcNow,
        };
        SetIf(node, "engine", r[3]);
        SetIf(node, "row_format", r[4]);
        SetIf(node, "auto_increment", r[8]);
        SetIf(node, "collation", r[9]);
        SetIf(node, "create_options", options);
        return node;
    }

    private async Task LoadColumnsAsync(Dictionary<(string Schema, string Name), DbObject> relations, string[] schemas, string? onlyName, CancellationToken cancellationToken)
    {
        var generated = Has("generated-columns") ? "GENERATION_EXPRESSION" : "NULL";
        var srid = Has("spatial-srid") ? "SRS_ID" : "NULL";
        var (filter, parameters) = Filter("TABLE_SCHEMA", schemas, "TABLE_NAME", onlyName);
        var quotedDefaults = QuotedDefaults;
        foreach (var r in await QueryAsync(
            "SELECT TABLE_SCHEMA, TABLE_NAME, COLUMN_NAME, ORDINAL_POSITION, COLUMN_DEFAULT, IS_NULLABLE, DATA_TYPE, COLUMN_TYPE, CHARACTER_SET_NAME, " +
            $"COLLATION_NAME, EXTRA, COLUMN_COMMENT, {generated}, {srid} FROM information_schema.COLUMNS WHERE {filter} ORDER BY TABLE_SCHEMA, TABLE_NAME, ORDINAL_POSITION",
            cancellationToken, parameters).ConfigureAwait(false))
        {
            if (relations.TryGetValue((Str(r[0])!, Str(r[1])!), out var relation))
            {
                relation.Add(ColumnNode(r, quotedDefaults, relation.Properties.GetValueOrDefault("collation")));
            }
        }
    }

    /// <summary>MariaDB 10.2.7 and later write COLUMN_DEFAULT as SQL (quoted strings, NULL); MySQL writes the bare value.</summary>
    private bool QuotedDefaults => Server.Product == "MariaDB" && Server.Version >= new Version(10, 2, 7);

    /// <summary>A column from an information_schema.COLUMNS row: type, nullability, default, generation, auto-increment and MySQL's extras.</summary>
    internal static DbObject ColumnNode(object?[] r, bool quotedDefaults, string? tableCollation)
    {
        var dataType = (Str(r[6]) ?? string.Empty).ToLowerInvariant();
        var columnType = Str(r[7]) ?? dataType;
        var rawExtra = Str(r[10]) ?? string.Empty;
        var extra = rawExtra.ToLowerInvariant();
        var expression = Str(r[12]) is { Length: > 0 } e ? e : null;
        // "VIRTUAL GENERATED" / "STORED GENERATED" (MariaDB 10.1 and before: "VIRTUAL" / "PERSISTENT"); not "DEFAULT_GENERATED".
        var generated = extra.Contains("virtual generated", StringComparison.Ordinal) || extra.Contains("stored generated", StringComparison.Ordinal)
            || extra is "virtual" or "persistent";
        var collation = Str(r[9]);
        var node = new DbObject(ObjectKind.Column, Str(r[2])!)
        {
            Comment = Str(r[11]) is { Length: > 0 } comment ? comment : null,
            Column = new ColumnDetails(columnType, Str(r[5]) == "YES", (int)Long(r[3])!.Value)
            {
                Default = generated ? null : Default(Str(r[4]), dataType, extra, quotedDefaults),
                GeneratedExpression = generated ? expression ?? string.Empty : null,
                IsIdentity = extra.Contains("auto_increment", StringComparison.Ordinal),
                Collation = collation is not null && collation != tableCollation ? collation : null,
            },
        };
        if (generated)
        {
            node.Properties["generated"] = extra.Contains("virtual", StringComparison.Ordinal) ? "virtual" : "stored";
        }

        if (extra.Contains("invisible", StringComparison.Ordinal))
        {
            node.Properties["invisible"] = "true";
        }

        var onUpdate = extra.IndexOf("on update ", StringComparison.Ordinal);
        if (onUpdate >= 0)
        {
            node.Properties["on_update"] = rawExtra[(onUpdate + "on update ".Length)..].Trim();
        }

        var lower = columnType.ToLowerInvariant();
        if (lower.Contains("unsigned", StringComparison.Ordinal))
        {
            node.Properties["unsigned"] = "true";
        }

        if (lower.Contains("zerofill", StringComparison.Ordinal))
        {
            node.Properties["zerofill"] = "true";
        }

        if (dataType is "enum" or "set")
        {
            var open = columnType.IndexOf('(', StringComparison.Ordinal);
            node.Properties["values"] = columnType[(open + 1)..columnType.LastIndexOf(')')];
        }

        SetIf(node, "character_set", r[8]);
        SetIf(node, "srid", r[13]);
        return node;
    }

    private static readonly HashSet<string> NumericTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "tinyint", "smallint", "mediumint", "int", "integer", "bigint", "decimal", "numeric", "float", "double", "real", "bit", "year", "bool", "boolean",
    };

    /// <summary>A column default as SQL: MariaDB's is SQL already; MySQL's bare value is quoted unless it is a number or an expression.</summary>
    internal static string? Default(string? value, string dataType, string extra, bool quoted)
    {
        if (value is null)
        {
            return null;
        }

        if (quoted)
        {
            return value == "NULL" ? null : value;
        }

        var isTimestamp = value.StartsWith("CURRENT_TIMESTAMP", StringComparison.OrdinalIgnoreCase) || value.StartsWith("now(", StringComparison.OrdinalIgnoreCase);
        if (extra.Contains("default_generated", StringComparison.Ordinal))
        {
            return isTimestamp || value.StartsWith('(') ? value : "(" + value + ")";
        }

        return isTimestamp && dataType is "timestamp" or "datetime" || NumericTypes.Contains(dataType) || value.StartsWith("b'", StringComparison.Ordinal)
            ? value
            : D.StringLiteral(value);
    }

    private async Task LoadConstraintsAsync(Dictionary<(string Schema, string Name), DbObject> relations, string[] schemas, string? onlyName, CancellationToken cancellationToken)
    {
        var (filter, parameters) = Filter("tc.TABLE_SCHEMA", schemas, "tc.TABLE_NAME", onlyName);
        var rows = await QueryAsync(
            "SELECT tc.TABLE_SCHEMA, tc.TABLE_NAME, tc.CONSTRAINT_NAME, tc.CONSTRAINT_TYPE, k.COLUMN_NAME, k.REFERENCED_TABLE_SCHEMA, k.REFERENCED_TABLE_NAME, " +
            "k.REFERENCED_COLUMN_NAME, rc.UPDATE_RULE, rc.DELETE_RULE FROM information_schema.TABLE_CONSTRAINTS tc " +
            "JOIN information_schema.KEY_COLUMN_USAGE k ON k.CONSTRAINT_SCHEMA = tc.CONSTRAINT_SCHEMA AND k.CONSTRAINT_NAME = tc.CONSTRAINT_NAME AND k.TABLE_SCHEMA = tc.TABLE_SCHEMA AND k.TABLE_NAME = tc.TABLE_NAME " +
            "LEFT JOIN information_schema.REFERENTIAL_CONSTRAINTS rc ON rc.CONSTRAINT_SCHEMA = tc.CONSTRAINT_SCHEMA AND rc.CONSTRAINT_NAME = tc.CONSTRAINT_NAME AND rc.TABLE_NAME = tc.TABLE_NAME " +
            $"WHERE {filter} AND tc.CONSTRAINT_TYPE IN ('PRIMARY KEY', 'UNIQUE', 'FOREIGN KEY') " +
            "ORDER BY tc.TABLE_SCHEMA, tc.TABLE_NAME, tc.CONSTRAINT_TYPE, tc.CONSTRAINT_NAME, k.ORDINAL_POSITION",
            cancellationToken, parameters).ConfigureAwait(false);
        foreach (var group in rows.GroupBy(r => (Schema: Str(r[0])!, Table: Str(r[1])!, Name: Str(r[2])!, Type: Str(r[3])!)))
        {
            if (relations.TryGetValue((group.Key.Schema, group.Key.Table), out var relation))
            {
                relation.Add(KeyNode(group.Key.Name, group.Key.Type, [.. group]));
            }
        }

        if (!Has("check-constraints"))
        {
            return;
        }

        // MariaDB's CHECK_CONSTRAINTS names the table (and, from 10.5.10, tells column-level checks apart); MySQL's joins
        // TABLE_CONSTRAINTS for it.
        var enforced = Has("constraint-enforcement") ? "tc.ENFORCED" : "'YES'";
        var (checkFilter, checkParameters) = Has("check-constraint-tables")
            ? Filter("CONSTRAINT_SCHEMA", schemas, "TABLE_NAME", onlyName)
            : Filter("tc.TABLE_SCHEMA", schemas, "tc.TABLE_NAME", onlyName);
        var sql = Has("check-constraint-tables")
            ? $"SELECT CONSTRAINT_SCHEMA, TABLE_NAME, CONSTRAINT_NAME, CHECK_CLAUSE, 'YES', {(Has("check-constraint-levels") ? "LEVEL" : "'Table'")} FROM information_schema.CHECK_CONSTRAINTS WHERE {checkFilter} ORDER BY 1, 2, 3"
            : $"SELECT tc.TABLE_SCHEMA, tc.TABLE_NAME, tc.CONSTRAINT_NAME, cc.CHECK_CLAUSE, {enforced}, 'Table' FROM information_schema.TABLE_CONSTRAINTS tc " +
              "JOIN information_schema.CHECK_CONSTRAINTS cc ON cc.CONSTRAINT_SCHEMA = tc.CONSTRAINT_SCHEMA AND cc.CONSTRAINT_NAME = tc.CONSTRAINT_NAME " +
              $"WHERE {checkFilter} AND tc.CONSTRAINT_TYPE = 'CHECK' ORDER BY 1, 2, 3";
        foreach (var r in await QueryAsync(sql, cancellationToken, checkParameters).ConfigureAwait(false))
        {
            if (relations.TryGetValue((Str(r[0])!, Str(r[1])!), out var relation))
            {
                relation.Add(CheckNode(r));
            }
        }
    }

    /// <summary>A primary, unique or foreign key from its KEY_COLUMN_USAGE rows (in column order).</summary>
    internal static DbObject KeyNode(string name, string type, IReadOnlyList<object?[]> rows)
    {
        var kind = type switch
        {
            "PRIMARY KEY" => ObjectKind.PrimaryKey,
            "UNIQUE" => ObjectKind.UniqueKey,
            _ => ObjectKind.ForeignKey,
        };
        var first = rows[0];
        var columns = rows.Select(r => Str(r[4])!).ToList();
        var key = new KeyDetails(columns)
        {
            ReferencedSchema = kind == ObjectKind.ForeignKey ? Str(first[5]) : null,
            ReferencedTable = kind == ObjectKind.ForeignKey ? Str(first[6]) : null,
            ReferencedColumns = kind == ObjectKind.ForeignKey ? [.. rows.Select(r => Str(r[7])!)] : [],
            OnUpdate = kind == ObjectKind.ForeignKey ? Rule(Str(first[8])) : null,
            OnDelete = kind == ObjectKind.ForeignKey ? Rule(Str(first[9])) : null,
        };
        var node = new DbObject(kind, name) { Key = key };
        var list = D.ColumnList(columns);
        node.Source = kind switch
        {
            ObjectKind.PrimaryKey => $"PRIMARY KEY ({list})",
            ObjectKind.UniqueKey => $"UNIQUE ({list})",
            _ => $"FOREIGN KEY ({list}) REFERENCES {D.Qualify(key.ReferencedSchema, key.ReferencedTable)} ({D.ColumnList(key.ReferencedColumns)})"
                + (key.OnDelete is null ? string.Empty : " ON DELETE " + key.OnDelete)
                + (key.OnUpdate is null ? string.Empty : " ON UPDATE " + key.OnUpdate),
        };
        return node;
    }

    /// <summary>A check constraint: schema, table, name, clause, enforced ("YES"/"NO"), level ("Table" or MariaDB's "Column").</summary>
    internal static DbObject CheckNode(object?[] r)
    {
        var clause = Str(r[3])!;
        var expression = clause.StartsWith('(') && clause.EndsWith(')') ? clause : "(" + clause + ")";
        var node = new DbObject(ObjectKind.CheckConstraint, Str(r[2])!) { Key = new KeyDetails([]) { Expression = expression } };
        node.Source = "CHECK " + expression + (Str(r[4]) == "NO" ? " NOT ENFORCED" : string.Empty);
        node.Properties["enforced"] = Str(r[4]) == "NO" ? "false" : "true";
        if (Str(r[5]) == "Column")
        {
            node.Properties["level"] = "column";
        }

        return node;
    }

    /// <summary>A referential action as SQL; the default (NO ACTION, which MySQL treats as RESTRICT and MariaDB reports as such) is null.</summary>
    internal static string? Rule(string? rule) => rule is null or "NO ACTION" or "RESTRICT" ? null : rule;

    private async Task LoadIndexesAsync(Dictionary<(string Schema, string Name), DbObject> relations, string[] schemas, string? onlyName, CancellationToken cancellationToken)
    {
        var comment = Has("index-comments") ? "INDEX_COMMENT" : "''";
        var visible = Has("visible-indexes") ? "IS_VISIBLE" : Has("ignored-indexes") ? "CASE IGNORED WHEN 'YES' THEN 'NO' ELSE 'YES' END" : "'YES'";
        var expression = Has("functional-indexes") ? "EXPRESSION" : "NULL";
        var (filter, parameters) = Filter("TABLE_SCHEMA", schemas, "TABLE_NAME", onlyName);
        var rows = await QueryAsync(
            "SELECT TABLE_SCHEMA, TABLE_NAME, INDEX_NAME, NON_UNIQUE, SEQ_IN_INDEX, COLUMN_NAME, SUB_PART, INDEX_TYPE, COLLATION, " +
            $"{comment}, {visible}, {expression} FROM information_schema.STATISTICS WHERE {filter} ORDER BY TABLE_SCHEMA, TABLE_NAME, INDEX_NAME, SEQ_IN_INDEX",
            cancellationToken, parameters).ConfigureAwait(false);
        foreach (var group in rows.GroupBy(r => (Schema: Str(r[0])!, Table: Str(r[1])!, Name: Str(r[2])!)))
        {
            if (relations.TryGetValue((group.Key.Schema, group.Key.Table), out var relation))
            {
                relation.Add(IndexNode(relation, [.. group]));
            }
        }
    }

    /// <summary>An index from its STATISTICS rows: key parts with prefix lengths, order and expressions, kind, visibility and comment.</summary>
    internal static DbObject IndexNode(DbObject table, IReadOnlyList<object?[]> rows)
    {
        var first = rows[0];
        var name = Str(first[2])!;
        var method = (Str(first[7]) ?? "BTREE").ToUpperInvariant();
        var parts = rows.Select(r =>
        {
            var part = Str(r[5]) is { } column
                ? D.QuoteIfNeeded(column) + (Long(r[6]) is { } prefix && method != "SPATIAL" ? string.Create(CultureInfo.InvariantCulture, $"({prefix})") : string.Empty)
                : Str(r[11]) is { } expression && expression.StartsWith('(') ? expression : "(" + Str(r[11]) + ")";
            return Str(r[8]) == "D" ? part + " DESC" : part;
        }).ToList();
        var unique = Long(first[3]) == 0;
        var primary = name == "PRIMARY";
        var node = new DbObject(ObjectKind.Index, name)
        {
            Comment = Str(first[9]) is { Length: > 0 } comment ? comment : null,
            Index = new IndexDetails(parts, unique) { IsPrimary = primary, Method = method.ToLowerInvariant() },
        };
        if (Str(first[10]) == "NO")
        {
            node.Properties["visible"] = "false";
        }

        var kind = method switch
        {
            "FULLTEXT" => "FULLTEXT ",
            "SPATIAL" => "SPATIAL ",
            _ => unique ? "UNIQUE " : string.Empty,
        };
        var source = new StringBuilder(primary
            ? $"ALTER TABLE {QualifiedName(table)} ADD PRIMARY KEY ({string.Join(", ", parts)})"
            : $"CREATE {kind}INDEX {D.QuoteIfNeeded(name)} ON {QualifiedName(table)} ({string.Join(", ", parts)})");
        if (method is "HASH")
        {
            source.Append(" USING HASH");
        }

        if (node.Comment is { } text)
        {
            source.Append(" COMMENT ").Append(D.StringLiteral(text));
        }

        if (Str(first[10]) == "NO")
        {
            source.Append(" INVISIBLE");
        }

        node.Source = source.ToString();
        return node;
    }

    private async Task LoadTriggersAsync(Dictionary<(string Schema, string Name), DbObject> relations, string[] schemas, string? onlyName, IntrospectionLevel level, CancellationToken cancellationToken)
    {
        var order = Has("trigger-order") ? "ACTION_ORDER" : "0";
        var (filter, parameters) = Filter("EVENT_OBJECT_SCHEMA", schemas, "EVENT_OBJECT_TABLE", onlyName);
        foreach (var r in await QueryAsync(
            $"SELECT EVENT_OBJECT_SCHEMA, EVENT_OBJECT_TABLE, TRIGGER_NAME, ACTION_TIMING, EVENT_MANIPULATION, ACTION_STATEMENT, DEFINER, {order} " +
            $"FROM information_schema.TRIGGERS WHERE {filter} ORDER BY 1, 2, 4, 5, 8, 3",
            cancellationToken, parameters).ConfigureAwait(false))
        {
            if (relations.TryGetValue((Str(r[0])!, Str(r[1])!), out var relation))
            {
                relation.Add(TriggerNode(relation, r, level));
            }
        }
    }

    /// <summary>A trigger with its CREATE TRIGGER text (at full level), timing, event, definer and order.</summary>
    internal static DbObject TriggerNode(DbObject table, object?[] r, IntrospectionLevel level)
    {
        var node = new DbObject(ObjectKind.Trigger, Str(r[2])!) { Owner = Str(r[6]) };
        node.Properties["timing"] = Str(r[3])!;
        node.Properties["event"] = Str(r[4])!;
        node.Properties["enabled"] = "true";
        SetIf(node, "order", r[7] is long or int or ulong or uint && Long(r[7]) > 0 ? Long(r[7]) : null);
        if (level == IntrospectionLevel.Full)
        {
            node.Source = $"CREATE TRIGGER {D.QuoteIfNeeded(node.Name)} {Str(r[3])} {Str(r[4])} ON {QualifiedName(table)} FOR EACH ROW {Str(r[5])}";
        }

        return node;
    }

    private async Task LoadPartitionsAsync(Dictionary<(string Schema, string Name), DbObject> relations, string[] schemas, string? onlyName, CancellationToken cancellationToken)
    {
        if (!Has("partitions") || !relations.Values.Any(r => r.Subtype == "partitioned"))
        {
            return;
        }

        var (filter, parameters) = Filter("TABLE_SCHEMA", schemas, "TABLE_NAME", onlyName);
        var rows = await QueryAsync(
            "SELECT TABLE_SCHEMA, TABLE_NAME, PARTITION_NAME, SUBPARTITION_NAME, PARTITION_METHOD, SUBPARTITION_METHOD, PARTITION_EXPRESSION, " +
            "SUBPARTITION_EXPRESSION, PARTITION_DESCRIPTION, TABLE_ROWS, PARTITION_COMMENT FROM information_schema.PARTITIONS " +
            $"WHERE {filter} AND PARTITION_NAME IS NOT NULL ORDER BY TABLE_SCHEMA, TABLE_NAME, PARTITION_ORDINAL_POSITION, SUBPARTITION_ORDINAL_POSITION",
            cancellationToken, parameters).ConfigureAwait(false);
        foreach (var group in rows.GroupBy(r => (Schema: Str(r[0])!, Table: Str(r[1])!)))
        {
            if (relations.TryGetValue(group.Key, out var relation))
            {
                AddPartitions(relation, [.. group]);
            }
        }
    }

    /// <summary>Partitioning of a table (method, expression, sub-partitioning) and one child node per partition.</summary>
    internal static void AddPartitions(DbObject table, IReadOnlyList<object?[]> rows)
    {
        var first = rows[0];
        table.Properties["partition_method"] = Str(first[4])!;
        SetIf(table, "partition_expression", first[6]);
        SetIf(table, "subpartition_method", first[5]);
        SetIf(table, "subpartition_expression", first[7]);
        foreach (var partition in rows.GroupBy(r => Str(r[2])!))
        {
            var p = partition.First();
            var node = table.Add(new DbObject(ObjectKind.Other, partition.Key)
            {
                Subtype = "partition",
                RowEstimate = partition.Sum(r => Long(r[9]) ?? 0),
                Comment = Str(p[10]) is { Length: > 0 } comment ? comment : null,
            });
            SetIf(node, "values", p[8]);
            var subpartitions = partition.Select(r => Str(r[3])).OfType<string>().ToList();
            if (subpartitions.Count > 0)
            {
                node.Properties["subpartitions"] = string.Join(", ", subpartitions);
            }
        }

        table.Properties["partitions"] = string.Join(", ", rows.Select(r => Str(r[2])!).Distinct(StringComparer.Ordinal));
    }

    private async Task LoadViewsAsync(Dictionary<(string Schema, string Name), DbObject> relations, string[] schemas, string? onlyName, IntrospectionLevel level, CancellationToken cancellationToken)
    {
        if (level != IntrospectionLevel.Full || !relations.Values.Any(r => r.Kind == ObjectKind.View))
        {
            return;
        }

        var (filter, parameters) = Filter("TABLE_SCHEMA", schemas, "TABLE_NAME", onlyName);
        foreach (var r in await QueryAsync(
            $"SELECT TABLE_SCHEMA, TABLE_NAME, VIEW_DEFINITION, CHECK_OPTION, IS_UPDATABLE, DEFINER, SECURITY_TYPE FROM information_schema.VIEWS WHERE {filter}",
            cancellationToken, parameters).ConfigureAwait(false))
        {
            if (relations.TryGetValue((Str(r[0])!, Str(r[1])!), out var view))
            {
                // Without the SHOW VIEW privilege the definition is empty. VIEW_DEFINITION and IS_UPDATABLE (YES or NO) are NOT NULL.
                var definition = Str(r[2])!;
                view.Source = definition.Length > 0 ? definition : null;
                SetIf(view, "check_option", Str(r[3]) is "NONE" ? null : r[3]);
                view.Properties["updatable"] = Str(r[4]) == "YES" ? "true" : "false";
                SetIf(view, "definer", r[5]);
                SetIf(view, "security", r[6]);
            }
        }
    }

    private async Task LoadRoutinesAsync(Dictionary<string, DbObject> schemas, IntrospectionLevel level, string? onlyName, CancellationToken cancellationToken)
    {
        var body = level == IntrospectionLevel.Full ? "ROUTINE_DEFINITION" : "NULL";
        var (filter, parameters) = Filter("ROUTINE_SCHEMA", schemas.Keys.ToArray(), "ROUTINE_NAME", onlyName);
        var routines = await QueryAsync(
            $"SELECT ROUTINE_SCHEMA, ROUTINE_NAME, ROUTINE_TYPE, DTD_IDENTIFIER, {body}, IS_DETERMINISTIC, SQL_DATA_ACCESS, SECURITY_TYPE, DEFINER, ROUTINE_COMMENT " +
            $"FROM information_schema.ROUTINES WHERE {filter} ORDER BY 1, 2, 3",
            cancellationToken, parameters).ConfigureAwait(false);
        var arguments = new Dictionary<(string Schema, string Type, string Name), List<object?[]>>();
        if (routines.Count > 0 && Has("routine-parameters"))
        {
            var (parameterFilter, parameterValues) = Filter("SPECIFIC_SCHEMA", schemas.Keys.ToArray(), "SPECIFIC_NAME", onlyName);
            foreach (var r in await QueryAsync(
                "SELECT SPECIFIC_SCHEMA, ROUTINE_TYPE, SPECIFIC_NAME, ORDINAL_POSITION, PARAMETER_MODE, PARAMETER_NAME, DTD_IDENTIFIER " +
                $"FROM information_schema.PARAMETERS WHERE {parameterFilter} AND ORDINAL_POSITION > 0 ORDER BY 1, 2, 3, 4",
                cancellationToken, parameterValues).ConfigureAwait(false))
            {
                var key = (Str(r[0])!, Str(r[1])!, Str(r[2])!);
                if (!arguments.TryGetValue(key, out var list))
                {
                    arguments[key] = list = [];
                }

                list.Add(r);
            }
        }

        foreach (var r in routines)
        {
            schemas[Str(r[0])!].Add(RoutineNode(r, level, arguments.GetValueOrDefault((Str(r[0])!, Str(r[2])!, Str(r[1])!)) ?? []));
        }
    }

    /// <summary>A function, procedure or (MariaDB) package from an information_schema.ROUTINES row and its PARAMETERS rows.</summary>
    internal static DbObject RoutineNode(object?[] r, IntrospectionLevel level, IReadOnlyList<object?[]> parameters)
    {
        var type = Str(r[2])!;
        var kind = type switch
        {
            "PROCEDURE" => ObjectKind.Procedure,
            "FUNCTION" => ObjectKind.Function,
            _ => ObjectKind.Package,
        };

        // "IN a int, OUT b text" for procedures, "a int" for functions.
        var arguments = string.Join(", ", parameters.Select(p =>
            (kind == ObjectKind.Procedure && Str(p[4]) is { } mode ? mode + " " : string.Empty) + (Str(p[5]) is { } name ? D.QuoteIfNeeded(name) + " " : string.Empty) + Str(p[6])));
        var node = new DbObject(kind, Str(r[1])!)
        {
            Owner = Str(r[8]),
            Comment = Str(r[9]) is { Length: > 0 } comment ? comment : null,
            Subtype = type == "PACKAGE BODY" ? "body" : null,
            Level = level,
            Routine = new RoutineDetails(arguments, kind == ObjectKind.Function ? Str(r[3]) : null)
            {
                Language = "SQL",
                Volatility = Str(r[5]) == "YES" ? "deterministic" : "not deterministic",
            },
        };
        node.Source = Str(r[4]);
        node.Properties["arguments"] = arguments;
        SetIf(node, "sql_data_access", r[6]);
        SetIf(node, "security", r[7]);
        return node;
    }

    private async Task LoadEventsAsync(Dictionary<string, DbObject> schemas, IntrospectionLevel level, string? onlyName, CancellationToken cancellationToken)
    {
        var body = level == IntrospectionLevel.Full ? "EVENT_DEFINITION" : "NULL";
        var (filter, parameters) = Filter("EVENT_SCHEMA", schemas.Keys.ToArray(), "EVENT_NAME", onlyName);
        foreach (var r in await QueryAsync(
            $"SELECT EVENT_SCHEMA, EVENT_NAME, DEFINER, {body}, EVENT_TYPE, EXECUTE_AT, INTERVAL_VALUE, INTERVAL_FIELD, STARTS, ENDS, STATUS, ON_COMPLETION, EVENT_COMMENT " +
            $"FROM information_schema.EVENTS WHERE {filter} ORDER BY 1, 2",
            cancellationToken, true, parameters).ConfigureAwait(false))
        {
            schemas[Str(r[0])!].Add(EventNode(r, level));
        }
    }

    /// <summary>A scheduled event (a <see cref="ObjectKind.Job"/>) with its schedule, status and body.</summary>
    internal static DbObject EventNode(object?[] r, IntrospectionLevel level)
    {
        var node = new DbObject(ObjectKind.Job, Str(r[1])!)
        {
            Subtype = "event",
            Owner = Str(r[2]),
            Comment = Str(r[12]) is { Length: > 0 } comment ? comment : null,
            Level = level,
        };
        node.Source = Str(r[3]);
        node.Properties["type"] = Str(r[4])!;
        SetIf(node, "execute_at", Text(r[5]));
        SetIf(node, "every", r[6] is null ? null : $"{Str(r[6])} {Str(r[7])}");
        SetIf(node, "starts", Text(r[8]));
        SetIf(node, "ends", Text(r[9]));
        node.Properties["status"] = Str(r[10])!;
        node.Properties["on_completion"] = Str(r[11])!;
        return node;
    }

    /// <summary>Accounts and roles from mysql.user (read by column name: its layout changes between versions); nothing without the privilege.</summary>
    private async Task LoadAccountsAsync(DbObject catalog, CancellationToken cancellationToken)
    {
        var accounts = await QueryNamedAsync("SELECT * FROM mysql.user ORDER BY User, Host", cancellationToken).ConfigureAwait(false);
        var memberships = new List<object?[]>();
        if (accounts.Count > 0 && Has("roles"))
        {
            memberships = Server.Product == "MariaDB"
                ? await QueryAsync("SELECT User, Host, Role FROM mysql.roles_mapping ORDER BY 1, 2, 3", cancellationToken, true).ConfigureAwait(false)
                : await QueryAsync("SELECT TO_USER, TO_HOST, CONCAT(FROM_USER, '@', FROM_HOST) FROM mysql.role_edges ORDER BY 1, 2, 3", cancellationToken, true).ConfigureAwait(false);
        }

        foreach (var account in accounts)
        {
            catalog.Add(AccountNode(account, memberships));
        }
    }

    private static readonly string[] SystemAccounts = ["mysql.sys", "mysql.session", "mysql.infoschema", "mariadb.sys"];

    /// <summary>
    /// A user or role from a mysql.user row. MariaDB marks roles (is_role); MySQL 8 creates them locked, expired and without
    /// a password. The node's name is "user@host".
    /// </summary>
    internal static DbObject AccountNode(IReadOnlyDictionary<string, object?> row, IReadOnlyList<object?[]> memberships)
    {
        string? Col(string name) => row.TryGetValue(name, out var value) ? Str(value) : null;
        var user = Col("User") ?? string.Empty;
        var host = Col("Host") ?? string.Empty;
        var role = Col("is_role") == "Y"
            || (Col("account_locked") == "Y" && Col("password_expired") == "Y" && Col("authentication_string") is "" && Col("Host") is not null);
        var node = new DbObject(ObjectKind.Role, $"{user}@{host}")
        {
            Subtype = role ? "role" : "user",
            IsSystem = SystemAccounts.Contains(user, StringComparer.Ordinal),
        };
        node.Properties["user"] = user;
        node.Properties["host"] = host;
        node.Properties["superuser"] = Col("Super_priv") == "Y" ? "true" : "false";
        node.Properties["login"] = role ? "false" : "true";
        SetIf(node, "plugin", Col("plugin"));
        SetIf(node, "locked", Col("account_locked") is { } locked ? (locked == "Y" ? "true" : "false") : null);
        SetIf(node, "password_expired", Col("password_expired") is { } expired ? (expired == "Y" ? "true" : "false") : null);
        SetIf(node, "connection_limit", Col("max_user_connections") is { } limit and not "0" ? limit : null);
        node.Properties["member_of"] = string.Join(", ", memberships.Where(m => Str(m[0]) == user && Str(m[1]) == host).Select(m => Str(m[2])));
        return node;
    }

    /// <summary>"schema IN (?, ?) [AND name = ?]" and its parameters.</summary>
    internal static (string Sql, object?[] Parameters) Filter(string schemaColumn, IReadOnlyList<string> schemas, string nameColumn, string? onlyName)
    {
        var sql = $"{schemaColumn} IN ({string.Join(", ", schemas.Select(_ => "?"))})";
        return onlyName is null ? (sql, [.. schemas]) : (sql + $" AND {nameColumn} = ?", [.. schemas, onlyName]);
    }

    /// <summary>`schema`.`name` of an object inside a schema.</summary>
    internal static string QualifiedName(DbObject node) => D.Qualify(node.Ancestor(ObjectKind.Schema)?.Name, node.Name);

    private static void SetIf(DbObject node, string key, object? value)
    {
        if (Text(value) is { Length: > 0 } text)
        {
            node.Properties[key] = text;
        }
    }

    /// <summary>A catalog value as text: strings as they are, bytes as UTF-8 (old servers return some columns as binary).</summary>
    internal static string? Str(object? value) => value switch
    {
        null => null,
        string s => s,
        byte[] bytes => Encoding.UTF8.GetString(bytes),
        _ => Text(value),
    };

    internal static string? Text(object? value) => value switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        MySqlDateTime date => MySqlValues.DateText(date, time: true),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        byte[] bytes => Encoding.UTF8.GetString(bytes),
        _ => value.ToString(),
    };

    internal static long? Long(object? value) => value switch
    {
        null => null,
        string s => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null,
        _ => Convert.ToInt64(value, CultureInfo.InvariantCulture),
    };

    /// <summary>Runs a catalog query with positional parameters and returns all rows.</summary>
    internal Task<List<object?[]>> QueryAsync(string sql, CancellationToken cancellationToken, params object?[] parameters) =>
        QueryAsync(sql, cancellationToken, false, parameters);

    /// <summary>Runs a catalog query; with <paramref name="tolerate"/>, a missing privilege (or table) gives no rows instead of failing the introspection.</summary>
    internal async Task<List<object?[]>> QueryAsync(string sql, CancellationToken cancellationToken, bool tolerate, params object?[] parameters)
    {
        var rows = new List<object?[]>();
        await using var command = new MySqlCommand(sql, _connection);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(new MySqlParameter { Value = parameter ?? DBNull.Value });
        }

        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var row = new object?[reader.FieldCount];
                for (var i = 0; i < row.Length; i++)
                {
                    row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }

                rows.Add(row);
            }
        }
        catch (MySqlException e) when (tolerate && IsMissingPrivilege(e.Number))
        {
        }

        return rows;
    }

    /// <summary>Rows as dictionaries by column name, for tables whose columns differ between versions; nothing without the privilege.</summary>
    internal async Task<List<Dictionary<string, object?>>> QueryNamedAsync(string sql, CancellationToken cancellationToken)
    {
        var rows = new List<Dictionary<string, object?>>();
        await using var command = new MySqlCommand(sql, _connection);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }

                rows.Add(row);
            }
        }
        catch (MySqlException e) when (IsMissingPrivilege(e.Number))
        {
        }

        return rows;
    }

    /// <summary>
    /// Access denied to a table, database or command (1142, 1044, 1227, 1143), or the object is not there: a table (1146), a
    /// routine (1305), a trigger (1360), an event (1539), a database (1049), an account or its grants (1141, 1396), or a view
    /// whose tables are gone (1356).
    /// </summary>
    internal static bool IsMissingPrivilege(int number) => number is 1142 or 1044 or 1227 or 1143 or 1146 or 1305 or 1360 or 1539 or 1049 or 1141 or 1396 or 1356;
}
