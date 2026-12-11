using System.Globalization;
using Dude.Sdk.Metadata;
using Npgsql;

namespace Dude.Drivers.PostgreSql;

/// <summary>Introspection from the system catalogs, with queries chosen by server version.</summary>
public sealed partial class PostgresSession : ISchemaInspector
{
    private static readonly string[] SystemSchemas = ["pg_catalog", "information_schema"];

    private bool V(int major, int minor = 0) => Server.AtLeast(major, minor);

    public Task<IReadOnlyList<DbObject>> ListDatabasesAsync(CancellationToken cancellationToken = default) => LockedAsync<IReadOnlyList<DbObject>>(async () =>
    {
        var result = new List<DbObject>();
        foreach (var r in await QueryAsync(
            "SELECT d.oid, d.datname, pg_get_userbyid(d.datdba), d.datistemplate, pg_encoding_to_char(d.encoding), d.datcollate, " +
            "shobj_description(d.oid, 'pg_database'), d.datallowconn FROM pg_database d ORDER BY d.datname", cancellationToken).ConfigureAwait(false))
        {
            var db = new DbObject(ObjectKind.Database, (string)r[1]!) { Id = Text(r[0]), Owner = r[2] as string, IsSystem = (bool)r[3]!, Comment = r[6] as string };
            db.Properties["encoding"] = (string)r[4]!;
            db.Properties["collation"] = (string)r[5]!;
            db.Properties["allow_connections"] = Text(r[7]);
            result.Add(db);
        }

        return result;
    });

    public Task<DbObject> InspectAsync(InspectionScope scope, CancellationToken cancellationToken = default) => LockedAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(scope);
        var database = new DbObject(ObjectKind.Database, CurrentDatabase!) { Level = scope.Level, RefreshedAt = DateTimeOffset.UtcNow };
        var schemas = await LoadSchemasAsync(database, scope, cancellationToken).ConfigureAwait(false);
        await LoadSchemaContentsAsync(schemas, scope.Level, null, cancellationToken).ConfigureAwait(false);
        await LoadDatabaseObjectsAsync(database, cancellationToken).ConfigureAwait(false);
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
        var holder = new Dictionary<string, DbObject> { [schemaName] = schema };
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
            "SELECT n.oid, n.nspname, pg_get_userbyid(n.nspowner), obj_description(n.oid, 'pg_namespace') FROM pg_namespace n ORDER BY n.nspname",
            cancellationToken).ConfigureAwait(false))
        {
            var name = (string)r[1]!;
            var isSystem = SystemSchemas.Contains(name) || name.StartsWith("pg_toast", StringComparison.Ordinal) || name.StartsWith("pg_temp_", StringComparison.Ordinal);
            if ((isSystem && !scope.IncludeSystem) || (scope.Schemas.Count > 0 && !scope.Schemas.Contains(name)))
            {
                continue;
            }

            schemas[name] = database.Add(new DbObject(ObjectKind.Schema, name)
            {
                Id = Text(r[0]),
                Owner = r[2] as string,
                Comment = r[3] as string,
                IsSystem = isSystem,
                Level = scope.Level,
                RefreshedAt = DateTimeOffset.UtcNow,
            });
        }

        return schemas;
    }

    /// <summary>Loads relations, columns, keys, indexes, triggers, routines and types of <paramref name="schemas"/>; <paramref name="only"/> narrows to one object.</summary>
    private async Task LoadSchemaContentsAsync(Dictionary<string, DbObject> schemas, IntrospectionLevel level, DbObject? only, CancellationToken cancellationToken)
    {
        if (schemas.Count == 0)
        {
            return;
        }

        var names = schemas.Keys.ToArray();
        var onlyName = only?.Name;
        var relations = new Dictionary<uint, DbObject>();
        var columnNames = new Dictionary<uint, Dictionary<short, string>>();
        var relationKinds = V(10) ? "'r','p','v','m','f','S'" : V(9, 3) ? "'r','v','m','f','S'" : "'r','v','f','S'";
        var wantRelations = only is null || only.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.ForeignTable or ObjectKind.Sequence;
        if (wantRelations)
        {
            var partition = V(10)
                ? "c.relispartition, pg_get_expr(c.relpartbound, c.oid), (SELECT pn.nspname || '.' || pc.relname FROM pg_inherits i JOIN pg_class pc ON pc.oid = i.inhparent JOIN pg_namespace pn ON pn.oid = pc.relnamespace WHERE i.inhrelid = c.oid LIMIT 1), CASE WHEN c.relkind = 'p' THEN pg_get_partkeydef(c.oid) END"
                : "false, NULL::text, NULL::text, NULL::text";
            var sql =
                $"SELECT c.oid, n.nspname, c.relname, c.relkind::text, pg_get_userbyid(c.relowner), obj_description(c.oid, 'pg_class'), " +
                $"c.reltuples::bigint, c.relpages::bigint * current_setting('block_size')::bigint, c.relpersistence::text, {partition}, " +
                $"array_to_string(c.reloptions, ', '), t.spcname " +
                $"FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace LEFT JOIN pg_tablespace t ON t.oid = c.reltablespace " +
                $"WHERE c.relkind IN ({relationKinds}) AND n.nspname = ANY($1) AND ($2::text IS NULL OR c.relname = $2) ORDER BY n.nspname, c.relname";
            foreach (var r in await QueryAsync(sql, cancellationToken, names, onlyName).ConfigureAwait(false))
            {
                var kind = (string)r[3]! switch
                {
                    "v" => ObjectKind.View,
                    "m" => ObjectKind.MaterializedView,
                    "f" => ObjectKind.ForeignTable,
                    "S" => ObjectKind.Sequence,
                    _ => ObjectKind.Table,
                };
                var persistence = (string)r[8]!;
                var subtype = (string)r[3]! == "p" ? "partitioned" : (bool)r[9]! ? "partition" : persistence == "u" ? "unlogged" : persistence == "t" ? "temporary" : null;
                var estimate = (long)r[6]!;
                var node = new DbObject(kind, (string)r[2]!)
                {
                    Id = Text(r[0]),
                    Owner = r[4] as string,
                    Comment = r[5] as string,
                    Subtype = subtype,
                    RowEstimate = estimate >= 0 ? estimate : null,
                    SizeBytes = (long)r[7]!,
                    Level = level,
                    RefreshedAt = DateTimeOffset.UtcNow,
                };
                SetIf(node, "partition_bound", r[10]);
                SetIf(node, "partition_of", r[11]);
                SetIf(node, "partition_key", r[12]);
                SetIf(node, "options", r[13]); // reloptions is NULL when a relation has none, never an empty array
                SetIf(node, "tablespace", r[14]);
                schemas[(string)r[1]!].Add(node);
                relations[(uint)r[0]!] = node;
            }

            if (level != IntrospectionLevel.NamesOnly && relations.Count > 0)
            {
                await LoadColumnsAsync(relations, columnNames, cancellationToken).ConfigureAwait(false);
                await LoadConstraintsAsync(relations, cancellationToken).ConfigureAwait(false);
                await LoadIndexesAsync(relations, cancellationToken).ConfigureAwait(false);
                await LoadTriggersAsync(relations, cancellationToken).ConfigureAwait(false);
                if (level == IntrospectionLevel.Full)
                {
                    await LoadViewSourcesAsync(relations, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        if (only is null || only.Kind is ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Aggregate)
        {
            await LoadRoutinesAsync(schemas, level, onlyName, cancellationToken).ConfigureAwait(false);
        }

        if (only is null || only.Kind is ObjectKind.Type or ObjectKind.Domain)
        {
            await LoadTypesAsync(schemas, onlyName, cancellationToken).ConfigureAwait(false);
        }

        if (only is null && level != IntrospectionLevel.NamesOnly)
        {
            await LoadPoliciesAndRulesAsync(relations, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task LoadColumnsAsync(Dictionary<uint, DbObject> relations, Dictionary<uint, Dictionary<short, string>> columnNames, CancellationToken cancellationToken)
    {
        var identity = V(10) ? "a.attidentity::text" : "''";
        var generated = V(12) ? "a.attgenerated::text" : "''";
        var sql =
            $"SELECT a.attrelid, a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull, a.attnum, pg_get_expr(d.adbin, d.adrelid), " +
            $"{identity}, {generated}, col_description(a.attrelid, a.attnum), CASE WHEN a.attcollation <> t.typcollation THEN co.collname END " +
            $"FROM pg_attribute a JOIN pg_type t ON t.oid = a.atttypid LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum " +
            $"LEFT JOIN pg_collation co ON co.oid = a.attcollation " +
            $"WHERE a.attrelid = ANY($1) AND a.attnum > 0 AND NOT a.attisdropped ORDER BY a.attrelid, a.attnum";
        foreach (var r in await QueryAsync(sql, cancellationToken, relations.Keys.ToArray()).ConfigureAwait(false))
        {
            var relation = relations[(uint)r[0]!];
            var expression = r[5] as string;
            var isGenerated = (string)r[7]! is "s" or "v";
            var position = (short)r[4]!;
            relation.Add(new DbObject(ObjectKind.Column, (string)r[1]!)
            {
                Comment = r[8] as string,
                Column = new ColumnDetails((string)r[2]!, !(bool)r[3]!, position)
                {
                    Default = isGenerated ? null : expression,
                    GeneratedExpression = isGenerated ? expression : null,
                    IsIdentity = (string)r[6]! is "a" or "d",
                    Collation = r[9] as string,
                },
            });
            if (!columnNames.TryGetValue((uint)r[0]!, out var byNumber))
            {
                columnNames[(uint)r[0]!] = byNumber = [];
            }

            byNumber[position] = (string)r[1]!;
            if ((string)r[7]! == "v")
            {
                relation.Children[^1].Properties["generated"] = "virtual";
            }

            var identityKind = (string)r[6]!;
            if (identityKind.Length > 0)
            {
                relation.Children[^1].Properties["identity"] = identityKind == "a" ? "always" : "by default";
            }
        }
    }

    private async Task LoadConstraintsAsync(Dictionary<uint, DbObject> relations, CancellationToken cancellationToken)
    {
        // generate_subscripts keeps key order and works back to 8.4 (WITH ORDINALITY needs 9.4).
        const string sql =
            "SELECT c.conrelid, c.conname, c.contype::text, pg_get_constraintdef(c.oid, true), " +
            "(SELECT array_agg(a.attname ORDER BY k.i) FROM generate_subscripts(c.conkey, 1) k(i) JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = c.conkey[k.i]), " +
            "rn.nspname, rc.relname, " +
            "(SELECT array_agg(a.attname ORDER BY k.i) FROM generate_subscripts(c.confkey, 1) k(i) JOIN pg_attribute a ON a.attrelid = c.confrelid AND a.attnum = c.confkey[k.i]), " +
            "c.confdeltype::text, c.confupdtype::text, c.condeferrable, obj_description(c.oid, 'pg_constraint') " +
            "FROM pg_constraint c LEFT JOIN pg_class rc ON rc.oid = c.confrelid LEFT JOIN pg_namespace rn ON rn.oid = rc.relnamespace " +
            "WHERE c.conrelid = ANY($1) AND c.contype IN ('p', 'u', 'f', 'c', 'x') ORDER BY c.conrelid, c.contype, c.conname";
        foreach (var r in await QueryAsync(sql, cancellationToken, relations.Keys.ToArray()).ConfigureAwait(false))
        {
            var columns = r[4] as string[] ?? [];
            var definition = (string)r[3]!;
            var kind = (string)r[2]! switch
            {
                "p" => ObjectKind.PrimaryKey,
                "u" => ObjectKind.UniqueKey,
                "f" => ObjectKind.ForeignKey,
                "c" => ObjectKind.CheckConstraint,
                _ => ObjectKind.ExclusionConstraint,
            };
            var key = new KeyDetails(columns)
            {
                ReferencedSchema = r[5] as string,
                ReferencedTable = r[6] as string,
                ReferencedColumns = r[7] as string[] ?? [],
                OnDelete = kind == ObjectKind.ForeignKey ? ReferentialAction((string)r[8]!) : null,
                OnUpdate = kind == ObjectKind.ForeignKey ? ReferentialAction((string)r[9]!) : null,
                Deferrable = (bool)r[10]!,
                Expression = kind is ObjectKind.CheckConstraint or ObjectKind.ExclusionConstraint ? definition : null,
            };
            var node = relations[(uint)r[0]!].Add(new DbObject(kind, (string)r[1]!) { Key = key, Comment = r[11] as string });
            node.Source = definition;
        }
    }

    private async Task LoadIndexesAsync(Dictionary<uint, DbObject> relations, CancellationToken cancellationToken)
    {
        var keyCount = V(11) ? "i.indnkeyatts" : "i.indnatts";
        var sql =
            $"SELECT i.indrelid, ic.relname, i.indisunique, i.indisprimary, am.amname, pg_get_expr(i.indpred, i.indrelid), pg_get_indexdef(i.indexrelid), " +
            // pg_get_indexdef(oid, column) omits ordering: indoption bit 0 is DESC, bit 1 NULLS FIRST (defaults: ASC NULLS LAST, DESC NULLS FIRST).
            $"ARRAY(SELECT pg_get_indexdef(i.indexrelid, k, true) || CASE i.indoption[k - 1] & 3 WHEN 1 THEN ' DESC NULLS LAST' WHEN 3 THEN ' DESC' WHEN 2 THEN ' NULLS FIRST' ELSE '' END " +
            $"FROM generate_series(1, {keyCount}) k ORDER BY k), obj_description(i.indexrelid, 'pg_class') " +
            $"FROM pg_index i JOIN pg_class ic ON ic.oid = i.indexrelid JOIN pg_am am ON am.oid = ic.relam " +
            $"WHERE i.indrelid = ANY($1) ORDER BY i.indrelid, ic.relname";
        foreach (var r in await QueryAsync(sql, cancellationToken, relations.Keys.ToArray()).ConfigureAwait(false))
        {
            var node = relations[(uint)r[0]!].Add(new DbObject(ObjectKind.Index, (string)r[1]!)
            {
                Comment = r[8] as string,
                Index = new IndexDetails((string[])r[7]!, (bool)r[2]!) { IsPrimary = (bool)r[3]!, Method = (string)r[4]!, Predicate = r[5] as string },
            });
            node.Source = (string)r[6]!;
        }
    }

    private async Task LoadTriggersAsync(Dictionary<uint, DbObject> relations, CancellationToken cancellationToken)
    {
        const string sql =
            "SELECT t.tgrelid, t.tgname, pg_get_triggerdef(t.oid, true), t.tgenabled::text, obj_description(t.oid, 'pg_trigger') " +
            "FROM pg_trigger t WHERE t.tgrelid = ANY($1) AND NOT t.tgisinternal ORDER BY t.tgrelid, t.tgname";
        foreach (var r in await QueryAsync(sql, cancellationToken, relations.Keys.ToArray()).ConfigureAwait(false))
        {
            var node = relations[(uint)r[0]!].Add(new DbObject(ObjectKind.Trigger, (string)r[1]!) { Comment = r[4] as string });
            node.Source = (string)r[2]!;
            node.Properties["enabled"] = (string)r[3]! == "D" ? "false" : "true";
        }
    }

    private async Task LoadViewSourcesAsync(Dictionary<uint, DbObject> relations, CancellationToken cancellationToken)
    {
        var views = relations.Where(r => r.Value.Kind is ObjectKind.View or ObjectKind.MaterializedView).Select(r => r.Key).ToArray();
        if (views.Length == 0)
        {
            return;
        }

        foreach (var r in await QueryAsync("SELECT c.oid, pg_get_viewdef(c.oid, true) FROM pg_class c WHERE c.oid = ANY($1)", cancellationToken, views).ConfigureAwait(false))
        {
            relations[(uint)r[0]!].Source = r[1] as string;
        }
    }

    /// <summary>A routine's kind and source columns: prokind arrived in 11; before it, aggregates and window functions had flags of their own.</summary>
    internal static (string Kind, string Source) RoutineColumns(Dude.Sdk.Servers.ServerProfile server, IntrospectionLevel level)
    {
        var v11 = server.AtLeast(11);
        var kind = v11 ? "p.prokind::text" : "CASE WHEN p.proisagg THEN 'a' WHEN p.proiswindow THEN 'w' ELSE 'f' END";
        var source = level != IntrospectionLevel.Full ? "NULL::text"
            : v11 ? "CASE WHEN p.prokind IN ('f', 'p') THEN pg_get_functiondef(p.oid) END" : "CASE WHEN NOT p.proisagg THEN pg_get_functiondef(p.oid) END";
        return (kind, source);
    }

    private async Task LoadRoutinesAsync(Dictionary<string, DbObject> schemas, IntrospectionLevel level, string? onlyName, CancellationToken cancellationToken)
    {
        var (kind, source) = RoutineColumns(Server, level);
        var sql =
            $"SELECT p.oid, n.nspname, p.proname, pg_get_function_identity_arguments(p.oid), pg_get_function_result(p.oid), l.lanname, " +
            $"p.provolatile::text, p.proretset, {kind}, pg_get_userbyid(p.proowner), obj_description(p.oid, 'pg_proc'), {source}, " +
            $"EXISTS (SELECT 1 FROM pg_depend d WHERE d.classid = 'pg_proc'::regclass AND d.objid = p.oid AND d.deptype = 'e'), pg_get_function_arguments(p.oid) " +
            $"FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace JOIN pg_language l ON l.oid = p.prolang " +
            $"WHERE n.nspname = ANY($1) AND ($2::text IS NULL OR p.proname = $2) ORDER BY n.nspname, p.proname, 4";
        foreach (var r in await QueryAsync(sql, cancellationToken, schemas.Keys.ToArray(), onlyName).ConfigureAwait(false))
        {
            var routineKind = (string)r[8]! switch
            {
                "p" => ObjectKind.Procedure,
                "a" => ObjectKind.Aggregate,
                _ => ObjectKind.Function,
            };
            var node = schemas[(string)r[1]!].Add(new DbObject(routineKind, (string)r[2]!)
            {
                Id = Text(r[0]),
                Owner = r[9] as string,
                Comment = r[10] as string,
                Level = level,
                Subtype = (string)r[8]! == "w" ? "window" : null,
                Routine = new RoutineDetails((string)r[3]!, r[4] as string)
                {
                    Language = (string)r[5]!,
                    Volatility = (string)r[6]! switch { "i" => "immutable", "s" => "stable", _ => "volatile" },
                    ReturnsSet = (bool)r[7]!,
                },
            });
            node.Source = r[11] as string;
            node.Properties["arguments"] = (string)r[13]!;
            if ((bool)r[12]!)
            {
                node.Properties["extension_member"] = "true";
            }
        }
    }

    private async Task LoadTypesAsync(Dictionary<string, DbObject> schemas, string? onlyName, CancellationToken cancellationToken)
    {
        const string sql =
            "SELECT t.oid, n.nspname, t.typname, t.typtype::text, format_type(t.typbasetype, t.typtypmod), t.typnotnull, " +
            "ARRAY(SELECT e.enumlabel::text FROM pg_enum e WHERE e.enumtypid = t.oid ORDER BY e.enumsortorder), pg_get_userbyid(t.typowner), " +
            "obj_description(t.oid, 'pg_type'), " +
            "ARRAY(SELECT pg_get_constraintdef(c.oid, true) FROM pg_constraint c WHERE c.contypid = t.oid AND c.contype = 'c' ORDER BY c.conname) " +
            "FROM pg_type t JOIN pg_namespace n ON n.oid = t.typnamespace LEFT JOIN pg_class c ON c.oid = t.typrelid " +
            "WHERE n.nspname = ANY($1) AND ($2::text IS NULL OR t.typname = $2) AND t.typtype IN ('e', 'd', 'r', 'c', 'b') " +
            "AND (t.typtype <> 'c' OR c.relkind = 'c') AND NOT (t.typtype = 'b' AND t.typcategory = 'A') ORDER BY n.nspname, t.typname";
        foreach (var r in await QueryAsync(sql, cancellationToken, schemas.Keys.ToArray(), onlyName).ConfigureAwait(false))
        {
            var typtype = (string)r[3]!;
            var node = schemas[(string)r[1]!].Add(new DbObject(typtype == "d" ? ObjectKind.Domain : ObjectKind.Type, (string)r[2]!)
            {
                Id = Text(r[0]),
                Owner = r[7] as string,
                Comment = r[8] as string,
                Subtype = typtype switch { "e" => "enum", "r" => "range", "c" => "composite", "b" => "base", _ => null },
            });
            if (typtype == "e")
            {
                node.Properties["labels"] = string.Join(", ", (string[])r[6]!);
            }

            if (typtype == "d")
            {
                node.Properties["base_type"] = (string)r[4]!;
                node.Properties["not_null"] = Text(r[5]);
                node.Properties["checks"] = string.Join(" ", (string[])r[9]!);
            }
        }
    }

    internal async Task LoadPoliciesAndRulesAsync(Dictionary<uint, DbObject> relations, CancellationToken cancellationToken)
    {
        if (relations.Count == 0)
        {
            return;
        }

        var ids = relations.Keys.ToArray();
        foreach (var r in await QueryAsync(
            "SELECT r.ev_class, r.rulename, pg_get_ruledef(r.oid, true) FROM pg_rewrite r WHERE r.ev_class = ANY($1) AND r.rulename <> '_RETURN' ORDER BY 1, 2",
            cancellationToken, ids).ConfigureAwait(false))
        {
            relations[(uint)r[0]!].Add(new DbObject(ObjectKind.Rule, (string)r[1]!)).Source = r[2] as string;
        }

        if (!V(9, 5))
        {
            return;
        }

        foreach (var r in await QueryAsync(
            "SELECT p.polrelid, p.polname, p.polcmd::text, pg_get_expr(p.polqual, p.polrelid), pg_get_expr(p.polwithcheck, p.polrelid) FROM pg_policy p WHERE p.polrelid = ANY($1) ORDER BY 1, 2",
            cancellationToken, ids).ConfigureAwait(false))
        {
            var node = relations[(uint)r[0]!].Add(new DbObject(ObjectKind.Policy, (string)r[1]!));
            node.Properties["command"] = (string)r[2]! switch { "r" => "SELECT", "a" => "INSERT", "w" => "UPDATE", "d" => "DELETE", _ => "ALL" };
            SetIf(node, "using", r[3]);
            SetIf(node, "with_check", r[4]);
        }
    }

    /// <summary>Server- and database-level objects: extensions, roles, tablespaces, languages, foreign data, publications, event triggers.</summary>
    /// <summary>Where a tablespace lives: pg_tablespace_location since 9.2, the spclocation column before.</summary>
    internal static string TablespaceLocation(Dude.Sdk.Servers.ServerProfile server) => server.AtLeast(9, 2) ? "pg_tablespace_location(t.oid)" : "t.spclocation";

    private async Task LoadDatabaseObjectsAsync(DbObject database, CancellationToken cancellationToken)
    {
        foreach (var r in await QueryAsync("SELECT e.extname, e.extversion, n.nspname, obj_description(e.oid, 'pg_extension') FROM pg_extension e JOIN pg_namespace n ON n.oid = e.extnamespace ORDER BY 1", cancellationToken).ConfigureAwait(false))
        {
            var node = database.Add(new DbObject(ObjectKind.Extension, (string)r[0]!) { Comment = r[3] as string });
            node.Properties["version"] = (string)r[1]!;
            node.Properties["schema"] = (string)r[2]!;
        }

        foreach (var r in await QueryAsync(
            "SELECT r.rolname, r.rolsuper, r.rolcanlogin, r.rolcreatedb, r.rolcreaterole, r.rolreplication, r.rolconnlimit, r.rolvaliduntil::text, " +
            "ARRAY(SELECT b.rolname::text FROM pg_auth_members m JOIN pg_roles b ON b.oid = m.roleid WHERE m.member = r.oid ORDER BY 1), shobj_description(r.oid, 'pg_authid') " +
            "FROM pg_roles r ORDER BY 1", cancellationToken).ConfigureAwait(false))
        {
            var name = (string)r[0]!;
            var role = database.Add(new DbObject(ObjectKind.Role, name) { IsSystem = name.StartsWith("pg_", StringComparison.Ordinal), Comment = r[9] as string, Subtype = (bool)r[2]! ? "user" : "group" });
            role.Properties["superuser"] = Text(r[1]);
            role.Properties["login"] = Text(r[2]);
            role.Properties["create_db"] = Text(r[3]);
            role.Properties["create_role"] = Text(r[4]);
            role.Properties["replication"] = Text(r[5]);
            role.Properties["connection_limit"] = Text(r[6]);
            SetIf(role, "valid_until", r[7]);
            role.Properties["member_of"] = string.Join(", ", (string[])r[8]!);
        }

        var location = TablespaceLocation(Server);
        foreach (var r in await QueryAsync($"SELECT t.spcname, pg_get_userbyid(t.spcowner), {location}, shobj_description(t.oid, 'pg_tablespace') FROM pg_tablespace t ORDER BY 1", cancellationToken).ConfigureAwait(false))
        {
            var name = (string)r[0]!;
            var node = database.Add(new DbObject(ObjectKind.Tablespace, name) { Owner = r[1] as string, IsSystem = name.StartsWith("pg_", StringComparison.Ordinal), Comment = r[3] as string });
            SetIf(node, "location", ((string)r[2]!).Length > 0 ? r[2] : null); // the built-in tablespaces have no location of their own
        }

        foreach (var r in await QueryAsync("SELECT l.lanname, l.lanpltrusted, l.lanispl FROM pg_language l ORDER BY 1", cancellationToken).ConfigureAwait(false))
        {
            database.Add(new DbObject(ObjectKind.Language, (string)r[0]!) { IsSystem = !(bool)r[2]! }).Properties["trusted"] = Text(r[1]);
        }

        foreach (var r in await QueryAsync("SELECT w.fdwname, pg_get_userbyid(w.fdwowner) FROM pg_foreign_data_wrapper w ORDER BY 1", cancellationToken).ConfigureAwait(false))
        {
            database.Add(new DbObject(ObjectKind.ForeignDataWrapper, (string)r[0]!) { Owner = r[1] as string });
        }

        foreach (var r in await QueryAsync(
            "SELECT s.srvname, w.fdwname, array_to_string(s.srvoptions, ', '), pg_get_userbyid(s.srvowner) FROM pg_foreign_server s JOIN pg_foreign_data_wrapper w ON w.oid = s.srvfdw ORDER BY 1",
            cancellationToken).ConfigureAwait(false))
        {
            var server = database.Add(new DbObject(ObjectKind.ForeignServer, (string)r[0]!) { Owner = r[3] as string });
            server.Properties["wrapper"] = (string)r[1]!;
            SetIf(server, "options", r[2]);
            foreach (var m in await QueryAsync("SELECT usename FROM pg_user_mappings WHERE srvname = $1 ORDER BY 1", cancellationToken, (string)r[0]!).ConfigureAwait(false))
            {
                server.Add(new DbObject(ObjectKind.UserMapping, (string)m[0]!));
            }
        }

        if (V(9, 3))
        {
            foreach (var r in await QueryAsync("SELECT e.evtname, e.evtevent, e.evtfoid::regproc::text, e.evtenabled::text FROM pg_event_trigger e ORDER BY 1", cancellationToken).ConfigureAwait(false))
            {
                var node = database.Add(new DbObject(ObjectKind.EventTrigger, (string)r[0]!));
                node.Properties["event"] = (string)r[1]!;
                node.Properties["function"] = (string)r[2]!;
                node.Properties["enabled"] = (string)r[3]! == "D" ? "false" : "true";
            }
        }

        if (V(10))
        {
            foreach (var r in await QueryAsync("SELECT p.pubname, p.puballtables, pg_get_userbyid(p.pubowner) FROM pg_publication p ORDER BY 1", cancellationToken).ConfigureAwait(false))
            {
                database.Add(new DbObject(ObjectKind.Publication, (string)r[0]!) { Owner = r[2] as string }).Properties["all_tables"] = Text(r[1]);
            }

            foreach (var r in await QueryAsync("SELECT s.subname, s.subenabled FROM pg_stat_subscription ss JOIN pg_subscription s ON s.oid = ss.subid ORDER BY 1", cancellationToken, tolerate: true).ConfigureAwait(false))
            {
                database.Add(new DbObject(ObjectKind.Subscription, (string)r[0]!)).Properties["enabled"] = Text(r[1]);
            }
        }
    }

    internal static string? ReferentialAction(string code) => code switch
    {
        "c" => "CASCADE",
        "n" => "SET NULL",
        "d" => "SET DEFAULT",
        "r" => "RESTRICT",
        _ => null, // "a": NO ACTION, the default
    };

    private static void SetIf(DbObject node, string key, object? value)
    {
        if (value is string { Length: > 0 } text)
        {
            node.Properties[key] = text;
        }
    }

    internal static string Text(object? value) => value switch
    {
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value?.ToString() ?? string.Empty,
    };

    /// <summary>Runs a catalog query with positional parameters and returns all rows. With <paramref name="tolerate"/>, a permission error gives no rows.</summary>
    internal async Task<List<object?[]>> QueryAsync(string sql, CancellationToken cancellationToken, params object?[] parameters) =>
        await QueryAsync(sql, cancellationToken, false, parameters).ConfigureAwait(false);

    internal async Task<List<object?[]>> QueryAsync(string sql, CancellationToken cancellationToken, bool tolerate, params object?[] parameters)
    {
        var rows = new List<object?[]>();
        await using var command = new NpgsqlCommand(sql, _connection);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(parameter switch
            {
                null => new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text },
                uint[] oids => new NpgsqlParameter { Value = oids, DataTypeName = "oid[]" },
                uint oid => new NpgsqlParameter { Value = oid, DataTypeName = "oid" },
                _ => new NpgsqlParameter { Value = parameter },
            });
        }

        try
        {
            await ReadRowsAsync(command, rows, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException e) when (tolerate && e.SqlState == "42501")
        {
            // insufficient privilege: show nothing rather than fail the whole introspection
        }

        return rows;
    }

    private static async Task ReadRowsAsync(NpgsqlCommand command, List<object?[]> rows, CancellationToken cancellationToken)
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
}
