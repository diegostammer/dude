using System.Globalization;
using Dude.Sdk.Metadata;
using Microsoft.Data.SqlClient;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// Introspection from the catalog views (sys.*), with the columns each version has chosen by what the session's probe
/// found: databases on the server, and the current database's schemas, objects and database-level objects.
/// </summary>
public sealed partial class SqlServerSession : ISchemaInspector
{
    /// <summary>Schemas the server creates in every database: sys, INFORMATION_SCHEMA, guest and the fixed roles' own.</summary>
    internal static bool IsSystemSchema(int id, string name) => id is 2 or 3 or 4 || id >= 16384 || name is "sys" or "INFORMATION_SCHEMA" or "guest";

    private static SqlServerDialect D => SqlServerDialect.Instance;

    private bool Has(string feature) => Server.Supports(feature);

    public Task<IReadOnlyList<DbObject>> ListDatabasesAsync(CancellationToken cancellationToken = default) => LockedAsync<IReadOnlyList<DbObject>>(async () =>
    {
        var containment = Has("contained-databases") ? "d.containment_desc" : "NULL";
        var rows = await QueryAsync(
            "SELECT d.database_id, d.name, SUSER_SNAME(d.owner_sid), d.state_desc, d.compatibility_level, d.collation_name, d.recovery_model_desc, " +
            $"d.is_read_only, d.create_date, {containment}, d.user_access_desc FROM sys.databases d ORDER BY d.name", cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(DatabaseNode)];
    });

    /// <summary>A database from a sys.databases row; master, tempdb, model and msdb (ids 1-4) are the system ones.</summary>
    internal static DbObject DatabaseNode(object?[] r)
    {
        var id = Int(r[0])!.Value;
        var db = new DbObject(ObjectKind.Database, Str(r[1])!) { Id = Text(r[0]), Owner = Str(r[2]), IsSystem = id <= 4, Level = IntrospectionLevel.NamesOnly };
        SetIf(db, "state", r[3]);
        SetIf(db, "compatibility_level", r[4]);
        SetIf(db, "collation", r[5]);
        SetIf(db, "recovery_model", r[6]);
        SetIf(db, "read_only", r[7]);
        SetIf(db, "created", r[8]);
        SetIf(db, "containment", r[9]);
        SetIf(db, "user_access", r[10]);
        return db;
    }

    public Task<DbObject> InspectAsync(InspectionScope scope, CancellationToken cancellationToken = default) => LockedAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(scope);
        var database = new DbObject(ObjectKind.Database, CurrentDatabase ?? Settings.Database ?? "master") { Level = scope.Level, RefreshedAt = DateTimeOffset.UtcNow };
        database.Properties["collation"] = Server.Settings.GetValueOrDefault("collation") ?? string.Empty;
        var schemas = await LoadSchemasAsync(database, scope, cancellationToken).ConfigureAwait(false);
        await LoadSchemaContentsAsync(schemas, scope.Level, null, cancellationToken).ConfigureAwait(false);
        await LoadDatabaseObjectsAsync(database, scope.Level, cancellationToken).ConfigureAwait(false);
        return database;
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

    private async Task<Dictionary<string, DbObject>> LoadSchemasAsync(DbObject database, InspectionScope scope, CancellationToken cancellationToken)
    {
        var schemas = new Dictionary<string, DbObject>(StringComparer.Ordinal);
        foreach (var r in await QueryAsync(
            "SELECT s.schema_id, s.name, p.name FROM sys.schemas s LEFT JOIN sys.database_principals p ON p.principal_id = s.principal_id ORDER BY s.name",
            cancellationToken).ConfigureAwait(false))
        {
            var name = Str(r[1])!;
            var isSystem = IsSystemSchema(Int(r[0])!.Value, name);
            if ((isSystem && !scope.IncludeSystem) || (scope.Schemas.Count > 0 && !scope.Schemas.Contains(name)))
            {
                continue;
            }

            schemas[name] = database.Add(new DbObject(ObjectKind.Schema, name)
            {
                Id = Text(r[0]),
                Owner = Str(r[2]),
                IsSystem = isSystem,
                Level = scope.Level,
                RefreshedAt = DateTimeOffset.UtcNow,
            });
        }

        return schemas;
    }

    /// <summary>The sys.objects types of each kind of object a schema holds.</summary>
    internal static ObjectKind? KindOf(string type) => Kinds.TryGetValue(type.Trim(), out var kind) ? kind : null;

    private static readonly Dictionary<string, ObjectKind> Kinds = new()
    {
        ["U"] = ObjectKind.Table,
        ["ET"] = ObjectKind.Table,
        ["V"] = ObjectKind.View,
        ["P"] = ObjectKind.Procedure,
        ["PC"] = ObjectKind.Procedure,
        ["X"] = ObjectKind.Procedure,
        ["RF"] = ObjectKind.Procedure,
        ["FN"] = ObjectKind.Function,
        ["IF"] = ObjectKind.Function,
        ["TF"] = ObjectKind.Function,
        ["FS"] = ObjectKind.Function,
        ["FT"] = ObjectKind.Function,
        ["AF"] = ObjectKind.Aggregate,
        ["SN"] = ObjectKind.Synonym,
        ["SO"] = ObjectKind.Sequence,
    };

    /// <summary>Loads the objects of <paramref name="schemas"/>; <paramref name="only"/> narrows to one object.</summary>
    private async Task LoadSchemaContentsAsync(Dictionary<string, DbObject> schemas, IntrospectionLevel level, DbObject? only, CancellationToken cancellationToken)
    {
        if (schemas.Count == 0)
        {
            return;
        }

        var names = schemas.Keys.ToArray();
        var (filter, parameters) = Filter("s.name", names, "o.name", only?.Name);
        var objects = new Dictionary<int, DbObject>();
        var tableColumns = TableColumns();
        var ledgerView = Has("ledger") ? "CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.tables lt WHERE lt.ledger_view_id = o.object_id) THEN 1 ELSE 0 END AS bit)" : "NULL";
        var routineParameters = level == IntrospectionLevel.NamesOnly ? null : await LoadParametersAsync(filter, parameters, cancellationToken).ConfigureAwait(false);
        foreach (var r in await QueryAsync(
            $"SELECT o.object_id, s.name, o.name, o.type, o.is_ms_shipped, o.create_date, o.modify_date, {tableColumns}, " +
            $"CAST(ep.value AS nvarchar(4000)), OBJECTPROPERTYEX(o.object_id, 'IsDeterministic'), {ledgerView}, " +
            "(SELECT TOP (1) p.data_compression_desc FROM sys.partitions p WHERE p.object_id = o.object_id AND p.index_id <= 1 ORDER BY p.partition_number) FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id LEFT JOIN sys.tables t ON t.object_id = o.object_id " +
            "LEFT JOIN sys.extended_properties ep ON ep.class = 1 AND ep.major_id = o.object_id AND ep.minor_id = 0 AND ep.name = 'MS_Description' " +
            $"WHERE o.type IN ('U', 'V', 'P', 'PC', 'X', 'RF', 'FN', 'IF', 'TF', 'FS', 'FT', 'AF', 'SN', 'SO') AND {filter} ORDER BY s.name, o.name",
            cancellationToken, parameters).ConfigureAwait(false))
        {
            var node = ObjectNode(r, level, routineParameters is null ? null : routineParameters.GetValueOrDefault(Int(r[0])!.Value) ?? []);
            if (only is not null && node.Kind != only.Kind)
            {
                continue;
            }

            schemas[Str(r[1])!].Add(node);
            objects[Int(r[0])!.Value] = node;
        }

        if (only is null || only.Kind == ObjectKind.Type)
        {
            await LoadTypesAsync(schemas, only?.Name, cancellationToken).ConfigureAwait(false);
        }

        if (level == IntrospectionLevel.NamesOnly || objects.Count == 0)
        {
            return;
        }

        var relations = objects.Where(o => o.Value.Kind is ObjectKind.Table or ObjectKind.View).ToDictionary(o => o.Key, o => o.Value);
        if (relations.Count > 0)
        {
            await LoadSizesAsync(relations, filter, parameters, cancellationToken).ConfigureAwait(false);
            await LoadColumnsAsync(relations, filter, parameters, cancellationToken).ConfigureAwait(false);
            await LoadIndexesAsync(relations, filter, parameters, cancellationToken).ConfigureAwait(false);
            await LoadForeignKeysAsync(relations, filter, parameters, cancellationToken).ConfigureAwait(false);
            await LoadChecksAsync(relations, filter, parameters, cancellationToken).ConfigureAwait(false);
            await LoadTriggersAsync(relations, filter, parameters, level, cancellationToken).ConfigureAwait(false);
        }

        await LoadModulesAsync(objects, filter, parameters, level, cancellationToken).ConfigureAwait(false);
        await LoadSynonymsAsync(objects, filter, parameters, cancellationToken).ConfigureAwait(false);
        if (Has("sequences"))
        {
            await LoadSequencesAsync(objects, filter, parameters, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The sys.tables columns this version has, in a fixed order (NULL where it has none).</summary>
    private string TableColumns() => string.Join(", ",
        Has("temporal-tables") ? "t.temporal_type_desc, OBJECT_SCHEMA_NAME(t.history_table_id) + '.' + OBJECT_NAME(t.history_table_id)" : "NULL, NULL",
        Has("memory-optimized") ? "t.is_memory_optimized, t.durability_desc" : "NULL, NULL",
        Has("graph-tables") ? "t.is_node, t.is_edge" : "NULL, NULL",
        Has("ledger") ? "t.ledger_type_desc" : "NULL",
        Has("external-tables") ? "t.is_external" : "NULL",
        "t.lock_escalation_desc",
        "(SELECT TOP (1) ds.type FROM sys.indexes i JOIN sys.data_spaces ds ON ds.data_space_id = i.data_space_id WHERE i.object_id = o.object_id AND i.index_id <= 1)",
        "(SELECT TOP (1) ds.name FROM sys.indexes i JOIN sys.data_spaces ds ON ds.data_space_id = i.data_space_id WHERE i.object_id = o.object_id AND i.index_id <= 1)");

    /// <summary>
    /// An object of a schema from the sys.objects row (id, schema, name, type, shipped, created, modified, the table facts
    /// of <see cref="TableColumns"/>, description, determinism, ledger view); routines get their parameters' rows when they were loaded.
    /// </summary>
    internal static DbObject ObjectNode(object?[] r, IntrospectionLevel level, IReadOnlyList<object?[]>? parameterRows)
    {
        var type = Str(r[3])!.Trim();
        var kind = KindOf(type)!.Value;
        var temporal = Str(r[7]);
        var subtype = kind switch
        {
            ObjectKind.Table when Flag(r[11]) => "graph-node",
            ObjectKind.Table when Flag(r[12]) => "graph-edge",
            ObjectKind.Table when temporal == "SYSTEM_VERSIONED_TEMPORAL_TABLE" => "temporal",
            ObjectKind.Table when temporal == "HISTORY_TABLE" => "history",
            ObjectKind.Table when Str(r[13]) is "UPDATABLE_LEDGER_TABLE" or "APPEND_ONLY_LEDGER_TABLE" => "ledger",
            ObjectKind.Table when Str(r[13]) == "HISTORY_TABLE" => "ledger-history",
            ObjectKind.Table when Flag(r[9]) => "memory-optimized",
            ObjectKind.Table when Flag(r[14]) || type == "ET" => "external",
            ObjectKind.Table when Str(r[16]) == "PS" => "partitioned",
            ObjectKind.Procedure when type is "PC" => "clr",
            ObjectKind.Procedure when type is "X" => "extended",
            ObjectKind.Procedure when type is "RF" => "replication-filter",
            ObjectKind.Function => type switch
            {
                "IF" => "inline-table",
                "TF" => "table",
                "FS" or "FT" => "clr",
                _ => "scalar",
            },
            ObjectKind.Aggregate => "clr",
            ObjectKind.View when Flag(r[20]) => "ledger-view",
            _ => null,
        };
        var node = new DbObject(kind, Str(r[2])!)
        {
            Id = Text(r[0]),
            Subtype = subtype,
            IsSystem = Flag(r[4]),
            Comment = Str(r[18]),
            Level = level,
            RefreshedAt = DateTimeOffset.UtcNow,
            Routine = kind is ObjectKind.Procedure or ObjectKind.Function or ObjectKind.Aggregate && parameterRows is not null
                ? Routine(kind, subtype, Int(r[19]), parameterRows)
                : null,
        };
        node.Properties["type"] = type;
        SetIf(node, "created", r[5]);
        SetIf(node, "modified", r[6]);
        if (kind == ObjectKind.Table)
        {
            SetIf(node, "temporal_type", temporal is null or "NON_TEMPORAL_TABLE" ? null : temporal);
            SetIf(node, "history_table", r[8]);
            SetIf(node, "memory_optimized", Flag(r[9]) ? "true" : null);
            SetIf(node, "durability", Flag(r[9]) ? r[10] : null);
            SetIf(node, "ledger_type", Str(r[13]) is "NON_LEDGER_TABLE" ? null : r[13]);
            SetIf(node, "lock_escalation", r[15]);
            SetIf(node, Str(r[16]) == "PS" ? "partition_scheme" : "filegroup", r[17]);
            SetIf(node, "compression", Str(r[21]) is null or "NONE" or "COLUMNSTORE" or "COLUMNSTORE_ARCHIVE" ? null : r[21]);
        }

        return node;
    }

    private async Task LoadSizesAsync(Dictionary<int, DbObject> relations, string filter, object?[] parameters, CancellationToken cancellationToken)
    {
        // Rows of the heap or clustered index, and pages of every allocation (in-row, LOB, row-overflow).
        Sizes(relations, await QueryAsync(
            "SELECT p.object_id, SUM(CASE WHEN p.index_id <= 1 THEN p.rows ELSE 0 END), " +
            "(SELECT SUM(a.total_pages) FROM sys.allocation_units a JOIN sys.partitions ap ON ap.partition_id = a.container_id WHERE ap.object_id = p.object_id) * 8192, " +
            "COUNT(DISTINCT p.partition_number) FROM sys.partitions p JOIN sys.objects o ON o.object_id = p.object_id JOIN sys.schemas s ON s.schema_id = o.schema_id " +
            $"WHERE {filter} GROUP BY p.object_id", cancellationToken, true, parameters).ConfigureAwait(false));
    }

    /// <summary>Puts the sizes on the tables; an indexed view's rows and a table created since the objects were read are left out.</summary>
    internal static void Sizes(Dictionary<int, DbObject> relations, IEnumerable<object?[]> rows)
    {
        foreach (var r in rows)
        {
            if (relations.TryGetValue(Int(r[0])!.Value, out var relation) && relation.Kind == ObjectKind.Table)
            {
                relation.Properties["rows"] = Text(r[1])!;
                SetIf(relation, "size_bytes", r[2]);
                relation.Properties["partitions"] = Text(r[3])!;
            }
        }
    }

    private async Task LoadColumnsAsync(Dictionary<int, DbObject> relations, string filter, object?[] parameters, CancellationToken cancellationToken)
    {
        var extras = string.Join(", ",
            Has("hidden-columns") ? "c.is_hidden" : "NULL",
            Has("generated-always") ? "c.generated_always_type_desc" : "NULL",
            Has("hidden-columns") ? "c.encryption_type_desc" : "NULL",
            Has("hidden-columns") ? "c.is_masked" : "NULL");
        var mask = Has("hidden-columns")
            ? "(SELECT CAST(mc.masking_function AS nvarchar(4000)) FROM sys.masked_columns mc WHERE mc.object_id = c.object_id AND mc.column_id = c.column_id)"
            : "NULL";
        foreach (var r in await QueryAsync(
            "SELECT c.object_id, c.name, c.column_id, TYPE_NAME(c.user_type_id), SCHEMA_NAME(ty.schema_id), ty.is_user_defined, c.max_length, c.precision, c.scale, " +
            "c.is_nullable, c.collation_name, dc.definition, c.is_identity, CAST(ic.seed_value AS nvarchar(40)), CAST(ic.increment_value AS nvarchar(40)), cc.definition, " +
            $"cc.is_persisted, c.is_sparse, c.is_column_set, c.is_rowguidcol, c.is_filestream, {extras}, CAST(ep.value AS nvarchar(4000)), dc.name, {mask} " +
            "FROM sys.columns c JOIN sys.objects o ON o.object_id = c.object_id JOIN sys.schemas s ON s.schema_id = o.schema_id " +
            "JOIN sys.types ty ON ty.user_type_id = c.user_type_id LEFT JOIN sys.default_constraints dc ON dc.object_id = c.default_object_id " +
            "LEFT JOIN sys.identity_columns ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id " +
            "LEFT JOIN sys.computed_columns cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id " +
            "LEFT JOIN sys.extended_properties ep ON ep.class = 1 AND ep.major_id = c.object_id AND ep.minor_id = c.column_id AND ep.name = 'MS_Description' " +
            $"WHERE o.type IN ('U', 'V', 'ET') AND {filter} ORDER BY c.object_id, c.column_id", cancellationToken, parameters).ConfigureAwait(false))
        {
            if (relations.TryGetValue(Int(r[0])!.Value, out var relation))
            {
                var database = Server.Settings.GetValueOrDefault("collation");
                relation.Add(ColumnNode(r, database));
            }
        }
    }

    /// <summary>
    /// A column from its sys.columns row with type, default, identity, computed definition and the T-SQL column options
    /// (sparse, ROWGUIDCOL, FILESTREAM, hidden, GENERATED ALWAYS, Always Encrypted, masked).
    /// </summary>
    internal static DbObject ColumnNode(object?[] r, string? databaseCollation)
    {
        var computed = Str(r[15]);
        var collation = Str(r[10]);
        var node = new DbObject(ObjectKind.Column, Str(r[1])!)
        {
            Comment = Str(r[25]),
            Column = new ColumnDetails(TypeText(Str(r[3])!, Str(r[4]), Flag(r[5]), Int(r[6])!.Value, Int(r[7])!.Value, Int(r[8])!.Value), Flag(r[9]), Int(r[2])!.Value)
            {
                Default = Str(r[11]),
                IsIdentity = Flag(r[12]),
                GeneratedExpression = computed,
                Collation = collation is not null && collation != databaseCollation ? collation : null,
            },
        };
        if (Flag(r[12]))
        {
            node.Properties["identity_seed"] = Text(r[13])!;
            node.Properties["identity_increment"] = Text(r[14])!;
        }

        SetIf(node, "persisted", computed is not null && Flag(r[16]) ? "true" : null);
        SetIf(node, "sparse", Flag(r[17]) ? "true" : null);
        SetIf(node, "column_set", Flag(r[18]) ? "true" : null);
        SetIf(node, "rowguidcol", Flag(r[19]) ? "true" : null);
        SetIf(node, "filestream", Flag(r[20]) ? "true" : null);
        SetIf(node, "hidden", Flag(r[21]) ? "true" : null);
        SetIf(node, "generated_always", Str(r[22]) is null or "NOT_APPLICABLE" ? null : r[22]);
        SetIf(node, "encryption", r[23]);
        SetIf(node, "masked", Flag(r[24]) ? "true" : null);
        SetIf(node, "default_name", r[26]);
        SetIf(node, "masking_function", r[27]);
        return node;
    }

    /// <summary>
    /// The type as T-SQL writes it: lengths in characters (n-types store two bytes each) or MAX, precision and scale of
    /// exact and fractional-second types, the dimensions of a vector, and user types with their schema.
    /// </summary>
    internal static string TypeText(string type, string? schema, bool userDefined, int maxLength, int precision, int scale)
    {
        if (userDefined)
        {
            return D.Qualify(schema, type);
        }

        return type switch
        {
            "varchar" or "char" or "varbinary" or "binary" => $"{type}({(maxLength == -1 ? "max" : maxLength.ToString(CultureInfo.InvariantCulture))})",
            "nvarchar" or "nchar" => $"{type}({(maxLength == -1 ? "max" : (maxLength / 2).ToString(CultureInfo.InvariantCulture))})",
            "decimal" or "numeric" => string.Create(CultureInfo.InvariantCulture, $"{type}({precision}, {scale})"),
            "datetime2" or "time" or "datetimeoffset" => string.Create(CultureInfo.InvariantCulture, $"{type}({scale})"),
            "float" => precision == 53 ? "float" : string.Create(CultureInfo.InvariantCulture, $"float({precision})"),
            "vector" => string.Create(CultureInfo.InvariantCulture, $"vector({(maxLength - 8) / 4})"),
            _ => type,
        };
    }

    private async Task LoadIndexesAsync(Dictionary<int, DbObject> relations, string filter, object?[] parameters, CancellationToken cancellationToken)
    {
        var filterColumn = Has("filtered-indexes") ? "i.filter_definition" : "NULL";
        var rows = await QueryAsync(
            "SELECT i.object_id, i.index_id, i.name, i.type_desc, i.is_unique, i.is_primary_key, i.is_unique_constraint, i.is_disabled, i.fill_factor, " +
            $"{filterColumn}, ic.key_ordinal, ic.is_included_column, ic.is_descending_key, COL_NAME(ic.object_id, ic.column_id), ds.name, ic.partition_ordinal, " +
            "i.ignore_dup_key FROM sys.indexes i JOIN sys.objects o ON o.object_id = i.object_id JOIN sys.schemas s ON s.schema_id = o.schema_id " +
            "LEFT JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id LEFT JOIN sys.data_spaces ds ON ds.data_space_id = i.data_space_id " +
            $"WHERE i.type > 0 AND i.is_hypothetical = 0 AND {filter} ORDER BY i.object_id, i.index_id, ic.key_ordinal, ic.index_column_id",
            cancellationToken, parameters).ConfigureAwait(false);
        foreach (var group in rows.GroupBy(r => (Object: Int(r[0])!.Value, Index: Int(r[1])!.Value)))
        {
            if (relations.TryGetValue(group.Key.Object, out var relation))
            {
                var rowsOfIndex = group.ToList();
                relation.Add(IndexNode(relation, rowsOfIndex));
                if (Flag(rowsOfIndex[0][5]) || Flag(rowsOfIndex[0][6]))
                {
                    relation.Add(KeyNode(rowsOfIndex));
                }

                if (rowsOfIndex.FirstOrDefault(r => Int(r[15]) is > 0) is { } partitioned)
                {
                    relation.Properties["partition_column"] = Str(partitioned[13])!;
                }
            }
        }
    }

    /// <summary>An index (rows: one per index column, ordered) with its kind, key and included columns, filter and CREATE INDEX.</summary>
    internal static DbObject IndexNode(DbObject table, IReadOnlyList<object?[]> rows)
    {
        var first = rows[0];
        var method = Str(first[3])!.ToLowerInvariant().Replace('_', ' ');
        var keys = rows.Where(r => Str(r[13]) is not null && !Flag(r[11]) && Int(r[10]) is > 0)
            .Select(r => D.QuoteIfNeeded(Str(r[13])!) + (Flag(r[12]) ? " DESC" : string.Empty)).ToList();
        var included = rows.Where(r => Str(r[13]) is not null && Flag(r[11])).Select(r => D.QuoteIfNeeded(Str(r[13])!)).ToList();

        // A columnstore index lists its columns as included ones (key ordinal 0).
        var columnstore = method.Contains("columnstore", StringComparison.Ordinal);
        if (columnstore)
        {
            keys = [.. included];
            included = [];
        }

        var node = new DbObject(ObjectKind.Index, Str(first[2])!)
        {
            Id = Text(first[1]),
            Index = new IndexDetails([.. keys.Select(k => k.EndsWith(" DESC", StringComparison.Ordinal) ? k[..^5] : k).Select(D.Unquote)], Flag(first[4]))
            {
                Method = method,
                Predicate = Str(first[9]),
                IsPrimary = Flag(first[5]),
            },
        };
        SetIf(node, "include", included.Count == 0 ? null : string.Join(", ", included));
        SetIf(node, "disabled", Flag(first[7]) ? "true" : null);
        SetIf(node, "fill_factor", Int(first[8]) is > 0 ? first[8] : null);
        SetIf(node, "data_space", first[14]);
        SetIf(node, "ignore_dup_key", Flag(first[16]) ? "true" : null);
        if (!Flag(first[5]) && !Flag(first[6]))
        {
            var kind = method switch
            {
                "clustered" or "nonclustered" => (Flag(first[4]) ? "UNIQUE " : string.Empty) + method.ToUpperInvariant(),
                _ => method.ToUpperInvariant(),
            };
            var columns = keys.Count == 0 || method == "clustered columnstore" ? string.Empty : $" ({string.Join(", ", keys)})";
            var include = included.Count == 0 ? string.Empty : $" INCLUDE ({string.Join(", ", included)})";
            var where = Str(first[9]) is { } predicate ? " WHERE " + predicate : string.Empty;
            node.Source = method.Contains("hash", StringComparison.Ordinal) || method is "xml" or "spatial"
                ? null
                : $"CREATE {kind} INDEX {D.QuoteIfNeeded(node.Name)} ON {QualifiedName(table)}{columns}{include}{where}";
        }

        return node;
    }

    /// <summary>The primary key or unique constraint an index enforces.</summary>
    internal static DbObject KeyNode(IReadOnlyList<object?[]> rows)
    {
        var first = rows[0];
        var primary = Flag(first[5]);
        var columns = rows.Where(r => Str(r[13]) is not null && !Flag(r[11])).Select(r => Str(r[13])!).ToList();
        // Memory-optimized tables key on hash indexes: NONCLUSTERED HASH.
        var clustered = Str(first[3]) is "CLUSTERED" or "NONCLUSTERED HASH" ? Str(first[3])! : "NONCLUSTERED";
        var node = new DbObject(primary ? ObjectKind.PrimaryKey : ObjectKind.UniqueKey, Str(first[2])!) { Key = new KeyDetails(columns) };
        node.Properties["clustered"] = clustered == "CLUSTERED" ? "true" : "false";
        node.Source = $"{(primary ? "PRIMARY KEY" : "UNIQUE")} {clustered} ({string.Join(", ", rows.Where(r => Str(r[13]) is not null && !Flag(r[11])).Select(r => D.QuoteIfNeeded(Str(r[13])!) + (Flag(r[12]) ? " DESC" : string.Empty)))})";
        return node;
    }

    private async Task LoadForeignKeysAsync(Dictionary<int, DbObject> relations, string filter, object?[] parameters, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync(
            "SELECT fk.parent_object_id, fk.name, COL_NAME(fkc.parent_object_id, fkc.parent_column_id), OBJECT_SCHEMA_NAME(fk.referenced_object_id), " +
            "OBJECT_NAME(fk.referenced_object_id), COL_NAME(fkc.referenced_object_id, fkc.referenced_column_id), fk.delete_referential_action_desc, " +
            "fk.update_referential_action_desc, fk.is_disabled, fk.is_not_trusted, fk.is_not_for_replication FROM sys.foreign_keys fk " +
            "JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id JOIN sys.objects o ON o.object_id = fk.parent_object_id " +
            $"JOIN sys.schemas s ON s.schema_id = o.schema_id WHERE {filter} ORDER BY fk.parent_object_id, fk.name, fkc.constraint_column_id",
            cancellationToken, parameters).ConfigureAwait(false);
        foreach (var group in rows.GroupBy(r => (Object: Int(r[0])!.Value, Name: Str(r[1])!)))
        {
            if (relations.TryGetValue(group.Key.Object, out var relation))
            {
                relation.Add(ForeignKeyNode([.. group]));
            }
        }
    }

    /// <summary>A foreign key (rows: one per column pair) with its actions, NOCHECK and NOT FOR REPLICATION.</summary>
    internal static DbObject ForeignKeyNode(IReadOnlyList<object?[]> rows)
    {
        var first = rows[0];
        var node = new DbObject(ObjectKind.ForeignKey, Str(first[1])!)
        {
            Key = new KeyDetails([.. rows.Select(r => Str(r[2])!)])
            {
                ReferencedSchema = Str(first[3]),
                ReferencedTable = Str(first[4]),
                ReferencedColumns = [.. rows.Select(r => Str(r[5])!)],
                OnDelete = Action(Str(first[6])),
                OnUpdate = Action(Str(first[7])),
            },
        };
        SetIf(node, "disabled", Flag(first[8]) ? "true" : null);
        SetIf(node, "not_trusted", Flag(first[9]) ? "true" : null);
        SetIf(node, "not_for_replication", Flag(first[10]) ? "true" : null);
        var key = node.Key;
        node.Source = $"FOREIGN KEY ({D.ColumnList(key.Columns)}) REFERENCES {D.Qualify(key.ReferencedSchema, key.ReferencedTable)} ({D.ColumnList(key.ReferencedColumns)})" +
            (key.OnDelete is { } delete ? " ON DELETE " + delete : string.Empty) + (key.OnUpdate is { } update ? " ON UPDATE " + update : string.Empty) +
            (Flag(first[10]) ? " NOT FOR REPLICATION" : string.Empty);
        return node;
    }

    /// <summary>A referential action as T-SQL writes it; NO_ACTION (the default) is null.</summary>
    internal static string? Action(string? action) => action is null or "NO_ACTION" ? null : action.Replace('_', ' ');

    private async Task LoadChecksAsync(Dictionary<int, DbObject> relations, string filter, object?[] parameters, CancellationToken cancellationToken)
    {
        foreach (var r in await QueryAsync(
            "SELECT cc.parent_object_id, cc.name, cc.definition, cc.is_disabled, COL_NAME(cc.parent_object_id, cc.parent_column_id), cc.is_not_trusted " +
            "FROM sys.check_constraints cc JOIN sys.objects o ON o.object_id = cc.parent_object_id JOIN sys.schemas s ON s.schema_id = o.schema_id " +
            $"WHERE {filter} ORDER BY cc.parent_object_id, cc.name", cancellationToken, parameters).ConfigureAwait(false))
        {
            if (relations.TryGetValue(Int(r[0])!.Value, out var relation))
            {
                var node = relation.Add(new DbObject(ObjectKind.CheckConstraint, Str(r[1])!) { Key = new KeyDetails([]) { Expression = Str(r[2]) }, Source = "CHECK " + Str(r[2]) });
                SetIf(node, "disabled", Flag(r[3]) ? "true" : null);
                SetIf(node, "column", r[4]);
                SetIf(node, "not_trusted", Flag(r[5]) ? "true" : null);
            }
        }
    }

    private async Task LoadTriggersAsync(Dictionary<int, DbObject> relations, string filter, object?[] parameters, IntrospectionLevel level, CancellationToken cancellationToken)
    {
        var source = level == IntrospectionLevel.Full ? "OBJECT_DEFINITION(tr.object_id)" : "NULL";
        var rows = await QueryAsync(
            $"SELECT tr.parent_id, tr.object_id, tr.name, tr.is_disabled, tr.is_instead_of_trigger, te.type_desc, {source}, tr.is_ms_shipped FROM sys.triggers tr " +
            "LEFT JOIN sys.trigger_events te ON te.object_id = tr.object_id JOIN sys.objects o ON o.object_id = tr.parent_id JOIN sys.schemas s ON s.schema_id = o.schema_id " +
            $"WHERE tr.parent_class = 1 AND {filter} ORDER BY tr.parent_id, tr.name, te.type", cancellationToken, parameters).ConfigureAwait(false);
        foreach (var group in rows.GroupBy(r => (Parent: Int(r[0])!.Value, Id: Int(r[1])!.Value)))
        {
            if (relations.TryGetValue(group.Key.Parent, out var relation))
            {
                relation.Add(TriggerNode([.. group]));
            }
        }
    }

    /// <summary>A DML trigger (rows: one per event) with its timing, events, state and source.</summary>
    internal static DbObject TriggerNode(IReadOnlyList<object?[]> rows)
    {
        var first = rows[0];
        var node = new DbObject(ObjectKind.Trigger, Str(first[2])!) { Id = Text(first[1]), Source = Str(first[6]), IsSystem = Flag(first[7]) };
        node.Properties["timing"] = Flag(first[4]) ? "INSTEAD OF" : "AFTER";
        node.Properties["event"] = string.Join(", ", rows.Select(r => Str(r[5])).OfType<string>());
        SetIf(node, "disabled", Flag(first[3]) ? "true" : null);
        return node;
    }

    private async Task LoadModulesAsync(Dictionary<int, DbObject> objects, string filter, object?[] parameters, IntrospectionLevel level, CancellationToken cancellationToken)
    {
        var definition = level == IntrospectionLevel.Full ? "m.definition" : "NULL";
        foreach (var r in await QueryAsync(
            $"SELECT m.object_id, {definition}, m.is_schema_bound, m.uses_ansi_nulls, m.uses_quoted_identifier, " +
            "USER_NAME(m.execute_as_principal_id), m.null_on_null_input FROM sys.sql_modules m JOIN sys.objects o ON o.object_id = m.object_id " +
            $"JOIN sys.schemas s ON s.schema_id = o.schema_id WHERE o.type IN ('V', 'P', 'FN', 'IF', 'TF', 'RF') AND {filter}",
            cancellationToken, parameters).ConfigureAwait(false))
        {
            if (objects.TryGetValue(Int(r[0])!.Value, out var node))
            {
                node.Source = Str(r[1]);
                SetIf(node, "schema_bound", Flag(r[2]) ? "true" : null);
                SetIf(node, "ansi_nulls", Flag(r[3]) ? null : "false");
                SetIf(node, "quoted_identifier", Flag(r[4]) ? null : "false");
                SetIf(node, "execute_as", r[5]);
                SetIf(node, "returns_null_on_null_input", Flag(r[6]) ? "true" : null);
            }
        }

        // The SQL modules of views carry WITH CHECK OPTION and indexed views their index.
        foreach (var r in await QueryAsync(
            "SELECT v.object_id, v.with_check_option FROM sys.views v JOIN sys.objects o ON o.object_id = v.object_id JOIN sys.schemas s ON s.schema_id = o.schema_id " +
            $"WHERE v.with_check_option = 1 AND {filter}", cancellationToken, parameters).ConfigureAwait(false))
        {
            if (objects.TryGetValue(Int(r[0])!.Value, out var view))
            {
                view.Properties["check_option"] = "true";
            }
        }
    }

    /// <summary>The parameters of the schemas' routines, by object id, in order.</summary>
    private async Task<Dictionary<int, List<object?[]>>> LoadParametersAsync(string filter, object?[] parameters, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync(
            "SELECT p.object_id, p.parameter_id, p.name, TYPE_NAME(p.user_type_id), SCHEMA_NAME(ty.schema_id), ty.is_user_defined, p.max_length, p.precision, p.scale, " +
            "p.is_output, p.has_default_value, p.is_readonly FROM sys.parameters p JOIN sys.objects o ON o.object_id = p.object_id JOIN sys.schemas s ON s.schema_id = o.schema_id " +
            "JOIN sys.types ty ON ty.user_type_id = p.user_type_id " +
            $"WHERE o.type IN ('P', 'PC', 'X', 'RF', 'FN', 'IF', 'TF', 'FS', 'FT', 'AF') AND {filter} ORDER BY p.object_id, p.parameter_id",
            cancellationToken, parameters).ConfigureAwait(false);
        return rows.GroupBy(r => Int(r[0])!.Value).ToDictionary(g => g.Key, g => g.ToList());
    }

    /// <summary>
    /// The arguments ("@a int, @b nvarchar(10) = default OUTPUT") and return type of a routine from its sys.parameters rows;
    /// parameter 0 is a scalar function's result, and table functions return TABLE.
    /// </summary>
    internal static RoutineDetails Routine(ObjectKind kind, string? subtype, int? deterministic, IReadOnlyList<object?[]> rows)
    {
        string Type(object?[] r) => TypeText(Str(r[3])!, Str(r[4]), Flag(r[5]), Int(r[6])!.Value, Int(r[7])!.Value, Int(r[8])!.Value);
        var arguments = string.Join(", ", rows.Where(r => Int(r[1]) > 0).Select(r =>
            $"{Str(r[2])} {Type(r)}{(Flag(r[10]) ? " = default" : string.Empty)}{(Flag(r[9]) ? " OUTPUT" : string.Empty)}{(Flag(r[11]) ? " READONLY" : string.Empty)}"));
        var result = rows.FirstOrDefault(r => Int(r[1]) == 0);
        var table = subtype is "inline-table" or "table";
        var returns = kind == ObjectKind.Procedure ? null : table ? "TABLE" : result is null ? null : Type(result);
        return new RoutineDetails(arguments, returns)
        {
            Language = subtype == "clr" ? "CLR" : "SQL",
            Volatility = kind == ObjectKind.Function && deterministic is { } flag ? (flag == 1 ? "deterministic" : "nondeterministic") : null,
            ReturnsSet = table,
        };
    }

    private async Task LoadSynonymsAsync(Dictionary<int, DbObject> objects, string filter, object?[] parameters, CancellationToken cancellationToken)
    {
        foreach (var r in await QueryAsync(
            "SELECT sn.object_id, sn.base_object_name FROM sys.synonyms sn JOIN sys.schemas s ON s.schema_id = sn.schema_id JOIN sys.objects o ON o.object_id = sn.object_id " +
            $"WHERE {filter}", cancellationToken, parameters).ConfigureAwait(false))
        {
            if (objects.TryGetValue(Int(r[0])!.Value, out var synonym))
            {
                synonym.Properties["target"] = Str(r[1])!;
            }
        }
    }

    private async Task LoadSequencesAsync(Dictionary<int, DbObject> objects, string filter, object?[] parameters, CancellationToken cancellationToken)
    {
        foreach (var r in await QueryAsync(
            "SELECT sq.object_id, TYPE_NAME(sq.user_type_id), CAST(sq.start_value AS nvarchar(40)), CAST(sq.increment AS nvarchar(40)), CAST(sq.minimum_value AS nvarchar(40)), " +
            "CAST(sq.maximum_value AS nvarchar(40)), sq.is_cycling, sq.is_cached, sq.cache_size, CAST(sq.current_value AS nvarchar(40)) FROM sys.sequences sq " +
            $"JOIN sys.schemas s ON s.schema_id = sq.schema_id JOIN sys.objects o ON o.object_id = sq.object_id WHERE {filter}", cancellationToken, parameters).ConfigureAwait(false))
        {
            if (objects.TryGetValue(Int(r[0])!.Value, out var sequence))
            {
                sequence.Properties["data_type"] = Str(r[1])!;
                sequence.Properties["start"] = Str(r[2])!;
                sequence.Properties["increment"] = Str(r[3])!;
                sequence.Properties["minimum"] = Str(r[4])!;
                sequence.Properties["maximum"] = Str(r[5])!;
                sequence.Properties["cycle"] = Flag(r[6]) ? "true" : "false";
                sequence.Properties["cache"] = Flag(r[7]) ? Text(r[8]) ?? "default" : "none";
                SetIf(sequence, "current", r[9]);
            }
        }
    }

    /// <summary>User-defined types of the schemas: alias types (on a system type), table types and CLR types.</summary>
    private async Task LoadTypesAsync(Dictionary<string, DbObject> schemas, string? onlyName, CancellationToken cancellationToken)
    {
        var (filter, parameters) = Filter("s.name", schemas.Keys.ToArray(), "t.name", onlyName);
        foreach (var r in await QueryAsync(
            "SELECT t.user_type_id, s.name, t.name, t.is_table_type, t.is_assembly_type, TYPE_NAME(t.system_type_id), t.max_length, t.precision, t.scale, t.is_nullable " +
            $"FROM sys.types t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE t.is_user_defined = 1 AND {filter} ORDER BY s.name, t.name",
            cancellationToken, parameters).ConfigureAwait(false))
        {
            schemas[Str(r[1])!].Add(TypeNode(r));
        }
    }

    /// <summary>A user-defined type from its sys.types row.</summary>
    internal static DbObject TypeNode(object?[] r)
    {
        var subtype = Flag(r[3]) ? "table" : Flag(r[4]) ? "clr" : "alias";
        var node = new DbObject(ObjectKind.Type, Str(r[2])!) { Id = Text(r[0]), Subtype = subtype };
        if (subtype == "alias")
        {
            node.Properties["base_type"] = TypeText(Str(r[5])!, null, false, Int(r[6])!.Value, Int(r[7])!.Value, Int(r[8])!.Value);
            node.Properties["nullable"] = Flag(r[9]) ? "true" : "false";
        }

        return node;
    }

    /// <summary>Database-level objects: principals, DDL triggers, assemblies, partition functions and schemes, filegroups.</summary>
    private async Task LoadDatabaseObjectsAsync(DbObject database, IntrospectionLevel level, CancellationToken cancellationToken)
    {
        foreach (var r in await QueryAsync(
            "SELECT p.principal_id, p.name, p.type, p.type_desc, p.default_schema_name, p.is_fixed_role, p.create_date, SUSER_SNAME(p.sid), p.authentication_type_desc " +
            "FROM sys.database_principals p WHERE p.type IN ('S', 'U', 'G', 'E', 'X', 'R', 'A', 'C', 'K') ORDER BY p.name", cancellationToken, true).ConfigureAwait(false))
        {
            database.Add(PrincipalNode(r));
        }

        var source = level == IntrospectionLevel.Full ? "OBJECT_DEFINITION(tr.object_id)" : "NULL";
        var triggers = await QueryAsync(
            $"SELECT tr.object_id, tr.name, tr.is_disabled, te.type_desc, {source} FROM sys.triggers tr LEFT JOIN sys.trigger_events te ON te.object_id = tr.object_id " +
            "WHERE tr.parent_class = 0 ORDER BY tr.name", cancellationToken, true).ConfigureAwait(false);
        foreach (var group in triggers.GroupBy(r => Int(r[0])!.Value))
        {
            database.Add(DdlTriggerNode([.. group], "database"));
        }

        if (Has("server-triggers"))
        {
            var serverSource = level == IntrospectionLevel.Full ? "OBJECT_DEFINITION(tr.object_id)" : "NULL";
            var serverTriggers = await QueryAsync(
                $"SELECT tr.object_id, tr.name, tr.is_disabled, te.type_desc, {serverSource} FROM sys.server_triggers tr " +
                "LEFT JOIN sys.server_trigger_events te ON te.object_id = tr.object_id WHERE tr.is_ms_shipped = 0 ORDER BY tr.name", cancellationToken, true).ConfigureAwait(false);
            foreach (var group in serverTriggers.GroupBy(r => Int(r[0])!.Value))
            {
                database.Add(DdlTriggerNode([.. group], "server"));
            }
        }

        // The linked servers (sys.servers lists the local server too, without is_linked).
        foreach (var r in await QueryAsync(
            "SELECT s.server_id, s.name, s.product, s.provider, s.data_source, s.catalog FROM sys.servers s WHERE s.is_linked = 1 ORDER BY s.name", cancellationToken, true).ConfigureAwait(false))
        {
            var linked = database.Add(new DbObject(ObjectKind.Other, Str(r[1])!) { Id = Text(r[0]), Subtype = "linked-server" });
            SetIf(linked, "product", r[2]);
            SetIf(linked, "provider", r[3]);
            SetIf(linked, "data_source", r[4]);
            SetIf(linked, "catalog", r[5]);
        }

        if (Has("assemblies"))
        {
            foreach (var r in await QueryAsync(
                "SELECT a.assembly_id, a.name, a.clr_name, a.permission_set_desc, a.is_user_defined FROM sys.assemblies a ORDER BY a.name", cancellationToken, true).ConfigureAwait(false))
            {
                var assembly = database.Add(new DbObject(ObjectKind.Other, Str(r[1])!) { Id = Text(r[0]), Subtype = "assembly", IsSystem = !Flag(r[4]) });
                SetIf(assembly, "clr_name", r[2]);
                SetIf(assembly, "permission_set", r[3]);
            }
        }

        if (Has("partitions"))
        {
            foreach (var r in await QueryAsync(
                "SELECT pf.function_id, pf.name, TYPE_NAME(pp.user_type_id), pf.boundary_value_on_right, pf.fanout, " +
                "(SELECT STUFF((SELECT ', ' + CONVERT(nvarchar(4000), rv.value, 121) FROM sys.partition_range_values rv WHERE rv.function_id = pf.function_id " +
                "ORDER BY rv.boundary_id FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, '')) FROM sys.partition_functions pf " +
                "JOIN sys.partition_parameters pp ON pp.function_id = pf.function_id ORDER BY pf.name", cancellationToken, true).ConfigureAwait(false))
            {
                var function = database.Add(new DbObject(ObjectKind.Other, Str(r[1])!) { Id = Text(r[0]), Subtype = "partition-function" });
                function.Properties["data_type"] = Str(r[2])!;
                function.Properties["range"] = Flag(r[3]) ? "RIGHT" : "LEFT";
                function.Properties["partitions"] = Text(r[4])!;
                SetIf(function, "boundaries", r[5]);
            }

            foreach (var r in await QueryAsync(
                "SELECT ps.data_space_id, ps.name, pf.name, (SELECT STUFF((SELECT ', ' + ds.name FROM sys.destination_data_spaces dds " +
                "JOIN sys.data_spaces ds ON ds.data_space_id = dds.data_space_id WHERE dds.partition_scheme_id = ps.data_space_id ORDER BY dds.destination_id " +
                "FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, '')) FROM sys.partition_schemes ps JOIN sys.partition_functions pf ON pf.function_id = ps.function_id " +
                "ORDER BY ps.name", cancellationToken, true).ConfigureAwait(false))
            {
                var scheme = database.Add(new DbObject(ObjectKind.Other, Str(r[1])!) { Id = Text(r[0]), Subtype = "partition-scheme" });
                scheme.Properties["function"] = Str(r[2])!;
                SetIf(scheme, "filegroups", r[3]);
            }
        }

        foreach (var r in await QueryAsync(
            "SELECT fg.data_space_id, fg.name, fg.type_desc, fg.is_default, fg.is_read_only FROM sys.filegroups fg ORDER BY fg.name", cancellationToken, true).ConfigureAwait(false))
        {
            var filegroup = database.Add(new DbObject(ObjectKind.Tablespace, Str(r[1])!) { Id = Text(r[0]), Subtype = Str(r[2])!.ToLowerInvariant().Replace('_', ' ') });
            SetIf(filegroup, "default", Flag(r[3]) ? "true" : null);
            SetIf(filegroup, "read_only", Flag(r[4]) ? "true" : null);
        }

        // Full-text catalogs, certificates and keys: storage and security objects of the database (tolerated where a variant lacks the views).
        foreach (var r in await QueryAsync(
            "SELECT c.fulltext_catalog_id, c.name, c.is_default, c.is_accent_sensitivity_on FROM sys.fulltext_catalogs c ORDER BY c.name", cancellationToken, true).ConfigureAwait(false))
        {
            var catalog = database.Add(new DbObject(ObjectKind.Other, Str(r[1])!) { Id = Text(r[0]), Subtype = "fulltext-catalog" });
            SetIf(catalog, "default", Flag(r[2]) ? "true" : null);
            SetIf(catalog, "accent_sensitive", Flag(r[3]) ? "true" : null);
        }

        // A symmetric key's protector, when it is a certificate or an asymmetric key (passwords cannot be read back).
        const string Protector = "(SELECT TOP (1) COALESCE('CERTIFICATE ' + QUOTENAME(c2.name), 'ASYMMETRIC KEY ' + QUOTENAME(a2.name)) FROM sys.key_encryptions e " +
            "LEFT JOIN sys.certificates c2 ON c2.thumbprint = e.thumbprint LEFT JOIN sys.asymmetric_keys a2 ON a2.thumbprint = e.thumbprint " +
            "WHERE e.key_id = k.symmetric_key_id AND (c2.name IS NOT NULL OR a2.name IS NOT NULL))";
        foreach (var r in await QueryAsync(
            "SELECT 'certificate', c.certificate_id, c.name, c.subject, CONVERT(varchar(30), c.expiry_date, 126), c.pvt_key_encryption_type_desc, NULL FROM sys.certificates c " +
            $"UNION ALL SELECT 'symmetric-key', k.symmetric_key_id, k.name, NULL, NULL, k.algorithm_desc, {Protector} FROM sys.symmetric_keys k " +
            "UNION ALL SELECT 'asymmetric-key', k.asymmetric_key_id, k.name, NULL, NULL, k.algorithm_desc, NULL FROM sys.asymmetric_keys k ORDER BY 1, 3", cancellationToken, true).ConfigureAwait(false))
        {
            var key = database.Add(new DbObject(ObjectKind.Other, Str(r[2])!) { Id = Text(r[1]), Subtype = Str(r[0]), IsSystem = Str(r[2])!.StartsWith("##", StringComparison.Ordinal) });
            SetIf(key, "subject", r[3]);
            SetIf(key, "expiry", r[4]);
            SetIf(key, Str(r[0]) == "certificate" ? "private_key" : "algorithm", r[5]);
            SetIf(key, "encrypted_by", r[6]);
        }
    }

    /// <summary>sys.database_principals types other than SQL users ("S"), by subtype.</summary>
    private static readonly Dictionary<string, string> PrincipalSubtypes = new()
    {
        ["R"] = "role",
        ["A"] = "application-role",
        ["G"] = "windows-group",
        ["U"] = "windows-user",
        ["E"] = "external-user",
        ["X"] = "external-group",
        ["C"] = "certificate-user",
        ["K"] = "key-user",
    };

    /// <summary>A database principal: a user (SQL, Windows, Entra ID, certificate- or key-mapped, contained) or a role.</summary>
    internal static DbObject PrincipalNode(object?[] r)
    {
        var type = Str(r[2])!.Trim();
        var subtype = PrincipalSubtypes.GetValueOrDefault(type, "user");
        var id = Int(r[0])!.Value;
        var node = new DbObject(ObjectKind.Role, Str(r[1])!)
        {
            Id = Text(r[0]),
            Subtype = subtype,

            // dbo, guest, INFORMATION_SCHEMA, sys, public and the fixed database roles come with every database.
            IsSystem = id < 5 || Flag(r[5]),
        };
        SetIf(node, "default_schema", r[4]);
        SetIf(node, "created", r[6]);
        SetIf(node, "login", r[7]);
        SetIf(node, "authentication", Str(r[8]) is "NONE" ? null : r[8]);
        return node;
    }

    /// <summary>A DDL trigger of the database or the server (rows: one per event type).</summary>
    internal static DbObject DdlTriggerNode(IReadOnlyList<object?[]> rows, string scope)
    {
        var first = rows[0];
        var node = new DbObject(ObjectKind.EventTrigger, Str(first[1])!) { Id = Text(first[0]), Subtype = scope, Source = Str(first[4]) };
        node.Properties["event"] = string.Join(", ", rows.Select(r => Str(r[3])).OfType<string>());
        SetIf(node, "disabled", Flag(first[2]) ? "true" : null);
        return node;
    }

    /// <summary>"schema IN (@p0, @p1) [AND name = @pn]" and its parameters.</summary>
    internal static (string Sql, object?[] Parameters) Filter(string schemaColumn, IReadOnlyList<string> schemas, string nameColumn, string? onlyName)
    {
        var sql = $"{schemaColumn} IN ({string.Join(", ", schemas.Select((_, i) => "@p" + i.ToString(CultureInfo.InvariantCulture)))})";
        return onlyName is null
            ? (sql, [.. schemas])
            : (sql + $" AND {nameColumn} = @p{schemas.Count.ToString(CultureInfo.InvariantCulture)}", [.. schemas, onlyName]);
    }

    /// <summary>[schema].[name] of an object inside a schema.</summary>
    internal static string QualifiedName(DbObject node) => D.Qualify(node.Ancestor(ObjectKind.Schema)?.Name, node.Name);

    private static void SetIf(DbObject node, string key, object? value)
    {
        if (Text(value) is { Length: > 0 } text)
        {
            node.Properties[key] = text;
        }
    }

    internal static string? Str(object? value) => value as string ?? Text(value);

    internal static string? Text(object? value) => value switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        _ => value.ToString(),
    };

    internal static int? Int(object? value) => value is null ? null : Convert.ToInt32(value, CultureInfo.InvariantCulture);

    /// <summary>A bit (or 0/1 number) as a flag; null is false.</summary>
    internal static bool Flag(object? value) => value switch
    {
        null => false,
        bool b => b,
        _ => Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0,
    };

    /// <summary>Runs a catalog query with parameters @p0, @p1, … and returns all rows.</summary>
    internal Task<List<object?[]>> QueryAsync(string sql, CancellationToken cancellationToken, params object?[] parameters) =>
        QueryAsync(sql, cancellationToken, false, parameters);

    /// <summary>Runs a catalog query; with <paramref name="tolerate"/>, a missing permission (or object) gives no rows instead of failing.</summary>
    internal async Task<List<object?[]>> QueryAsync(string sql, CancellationToken cancellationToken, bool tolerate, params object?[] parameters)
    {
        var rows = new List<object?[]>();
        await using var command = new SqlCommand(sql, _connection) { CommandTimeout = 0 };
        for (var i = 0; i < parameters.Length; i++)
        {
            command.Parameters.AddWithValue("@p" + i.ToString(CultureInfo.InvariantCulture), parameters[i] ?? DBNull.Value);
        }

        try
        {
            await ReadRowsAsync(command, rows, cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException e) when (tolerate && IsMissingPermission(e.Number))
        {
        }

        return rows;
    }

    private static async Task ReadRowsAsync(SqlCommand command, List<object?[]> rows, CancellationToken cancellationToken)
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

    /// <summary>
    /// Permission denied (229, 230, 297, 300, 15151, 15247), a database the login cannot open (916, 4060), or an object or
    /// column this server does not have (208, 207, 2812).
    /// </summary>
    internal static bool IsMissingPermission(int number) => ToleratedErrors.Contains(number);

    private static readonly HashSet<int> ToleratedErrors = [229, 230, 297, 300, 15151, 15247, 916, 4060, 208, 207, 2812];
}
