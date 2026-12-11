using System.Text;
using System.Text.RegularExpressions;
using Dude.Sdk.Design;
using Dude.Sdk.Metadata;

namespace Dude.Drivers.PostgreSql;

/// <summary>
/// PostgreSQL's object designer: databases and schemas (with template, encoding, tablespace, connection permission and
/// limit), materialized views, functions (trigger functions among them), triggers, partitioned tables and their
/// partitions; refresh, detach and drop actions.
/// </summary>
public sealed partial class PostgresDesigner : IObjectDesigner
{
    public const string Database = "database";
    public const string Schema = "schema";
    public const string MaterializedView = "materialized-view";
    public const string Function = "function";
    public const string Trigger = "trigger";
    public const string PartitionedTable = "partitioned-table";
    public const string Partition = "partition";

    public static PostgresDesigner Instance { get; } = new();

    private static PostgresDialect D => PostgresDialect.Instance;

    [GeneratedRegex(@"\bAS\s+\$(\w*)\$\r?\n?(.*?)\r?\n?\$\1\$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex DollarBody();

    [GeneratedRegex(@"^CREATE\s+(?:CONSTRAINT\s+)?TRIGGER\s+\S+\s+(BEFORE|AFTER|INSTEAD OF)\s+(.+?)\s+ON\s+.+?\s+FOR EACH (ROW|STATEMENT)\s+(?:WHEN\s+\((.*)\)\s+)?EXECUTE (?:FUNCTION|PROCEDURE)\s+(.+?)\(.*\)\s*;?\s*$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex TriggerDefinition();

    [GeneratedRegex(@"^FOR VALUES FROM \((.*)\) TO \((.*)\)$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex RangeBound();

    [GeneratedRegex(@"^FOR VALUES IN \((.*)\)$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ListBound();

    [GeneratedRegex(@"^FOR VALUES WITH \(modulus (\d+), remainder (\d+)\)$", RegexOptions.IgnoreCase)]
    private static partial Regex HashBound();

    public IReadOnlyList<string> CreatableIn(DbObject? context) => context?.Kind switch
    {
        null or ObjectKind.Database => [Database, Schema],
        ObjectKind.Schema => [PartitionedTable, MaterializedView, Function],
        ObjectKind.Table when context.Subtype == "partitioned" => [Trigger, Partition],
        ObjectKind.Table or ObjectKind.View => [Trigger],
        _ => [],
    };

    // Fields of a new object, by the kind's id.
    private static readonly Dictionary<string, Func<DbObject?, IReadOnlyList<DesignField>>> NewFields = new(StringComparer.Ordinal)
    {
        [Database] = _ =>
        [
            Name(), new("owner", DesignFieldType.Text), new("template", DesignFieldType.Text, "template1"), new("encoding", DesignFieldType.Text, "UTF8"),
            new("tablespace", DesignFieldType.Text), new("allowConnections", DesignFieldType.Check, "true"), new("connectionLimit", DesignFieldType.Text, "-1"),
            new("isTemplate", DesignFieldType.Check, "false"),
        ],
        [Schema] = _ => [Name(), new("owner", DesignFieldType.Text), new("comment", DesignFieldType.Text)],
        [MaterializedView] = _ =>
        [
            Name(), new("query", DesignFieldType.Multiline, "SELECT 1 AS id") { Required = true }, new("tablespace", DesignFieldType.Text),
            new("withData", DesignFieldType.Check, "true"),
        ],
        [Function] = _ => FunctionFields(string.Empty, string.Empty, "trigger", "plpgsql", "volatile", "BEGIN\n    RETURN NEW;\nEND;"),
        [Trigger] = context => TriggerFields(context, string.Empty, "BEFORE", ["INSERT"], "ROW", string.Empty, null),
        [PartitionedTable] = _ =>
        [
            Name(), new("columns", DesignFieldType.Multiline, "id bigint NOT NULL,\ncreated_at timestamptz NOT NULL") { Required = true },
            new("strategy", DesignFieldType.Choice, "RANGE") { Choices = ["RANGE", "LIST", "HASH"] },
            new("partitionKey", DesignFieldType.Text, "created_at") { Required = true },
        ],
        [Partition] = context => PartitionFields(context, string.Empty, null),
    };

    public DesignForm NewForm(string kind, DbObject? context) => NewFields.TryGetValue(kind, out var fields)
        ? new DesignForm(kind, fields(context)) { Context = context }
        : throw new ArgumentException($"PostgreSQL cannot design a {kind}.", nameof(kind));

    public DesignForm? EditForm(DbObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        switch (target.Kind)
        {
            case ObjectKind.Function when target.Routine is { } routine:
                var body = target.Source is { } source && DollarBody().Match(source) is { Success: true } match ? match.Groups[2].Value : target.Source ?? string.Empty;
                return new DesignForm(Function, FunctionFields(target.Name, routine.Arguments, routine.ReturnType ?? "void", routine.Language ?? "sql", routine.Volatility ?? "volatile", body))
                {
                    Target = target,
                    Context = target.Parent,
                };
            case ObjectKind.Trigger when target.Source is { } definition && TriggerDefinition().Match(definition) is { Success: true } trigger:
                var events = trigger.Groups[2].Value.Split(" OR ", StringSplitOptions.TrimEntries).Select(e => e.Split(' ')[0].ToUpperInvariant()).ToList();
                return new DesignForm(Trigger, TriggerFields(target.Parent, target.Name, trigger.Groups[1].Value.ToUpperInvariant(), events, trigger.Groups[3].Value.ToUpperInvariant(),
                    trigger.Groups[4].Value, trigger.Groups[5].Value.Trim()))
                {
                    Target = target,
                    Context = target.Parent,
                };
            case ObjectKind.Table when target.Subtype == "partition" && target.Properties.TryGetValue("partition_of", out var parent):
                var context = target.Ancestor(ObjectKind.Schema)?.Ancestor(ObjectKind.Database) is { } database
                    ? database.Descendants().FirstOrDefault(d => d.Kind == ObjectKind.Table && $"{d.Ancestor(ObjectKind.Schema)!.Name}.{d.Name}" == parent) // tables are read inside their schema
                    : null;
                return new DesignForm(Partition, PartitionFields(context, target.Name, target.Properties.GetValueOrDefault("partition_bound")))
                {
                    Target = target,
                    Context = context ?? new DbObject(ObjectKind.Table, parent) { Subtype = "partitioned" },
                };
            default:
                return null;
        }
    }

    public string BuildSql(DesignForm form, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(values);
        string V(string id) => values.GetValueOrDefault(id, string.Empty).Trim();
        bool On(string id) => V(id) == "true";
        if (form.Fields.Any(f => f.Required && f.IsVisible(values) && V(f.Id).Length == 0))
        {
            return string.Empty;
        }

        var name = D.QuoteIfNeeded(V("name"));
        var schema = form.Context?.Ancestor(ObjectKind.Schema)?.Name;
        var qualified = D.Qualify(schema, V("name"));
        var sql = new StringBuilder();
        switch (form.Kind)
        {
            case Database:
                sql.Append("CREATE DATABASE ").Append(name);
                Append(sql, V("owner"), " OWNER ", D.QuoteIfNeeded);
                Append(sql, V("template"), " TEMPLATE ", D.QuoteIfNeeded);
                Append(sql, V("encoding"), " ENCODING ", D.StringLiteral);
                Append(sql, V("tablespace"), " TABLESPACE ", D.QuoteIfNeeded);
                sql.Append(On("allowConnections") ? string.Empty : " ALLOW_CONNECTIONS false");
                Append(sql, V("connectionLimit") is "-1" ? string.Empty : V("connectionLimit"), " CONNECTION LIMIT ", s => s);
                sql.Append(On("isTemplate") ? " IS_TEMPLATE true" : string.Empty).Append(';');
                break;
            case Schema:
                sql.Append("CREATE SCHEMA ").Append(name);
                Append(sql, V("owner"), " AUTHORIZATION ", D.QuoteIfNeeded);
                sql.Append(';');
                Append(sql, V("comment"), $"\nCOMMENT ON SCHEMA {name} IS ", s => D.StringLiteral(s) + ";");
                break;
            case MaterializedView:
                sql.Append("CREATE MATERIALIZED VIEW ").Append(qualified);
                Append(sql, V("tablespace"), " TABLESPACE ", D.QuoteIfNeeded);
                sql.Append(" AS\n").Append(V("query").TrimEnd(';')).Append(On("withData") ? "\nWITH DATA;" : "\nWITH NO DATA;");
                break;
            case Function:
                sql.Append("CREATE OR REPLACE FUNCTION ").Append(qualified).Append('(').Append(V("arguments")).Append(")\n")
                    .Append("RETURNS ").Append(V("returns")).Append('\n')
                    .Append("LANGUAGE ").Append(V("language")).Append('\n')
                    .Append(V("volatility").ToUpperInvariant()).Append('\n')
                    .Append("AS $function$\n").Append(values.GetValueOrDefault("body", string.Empty).Trim('\n', '\r')).Append("\n$function$;");
                break;
            case Trigger:
                var table = PostgresDdl.Name(form.Context!);
                if (form.Target is { } old)
                {
                    sql.Append("DROP TRIGGER ").Append(D.QuoteIfNeeded(old.Name)).Append(" ON ").Append(table).Append(";\n");
                }

                var events = new[] { "INSERT", "UPDATE", "DELETE", "TRUNCATE" }.Where(e => On("on" + e[0] + e[1..].ToLowerInvariant())).ToList();
                sql.Append("CREATE TRIGGER ").Append(name).Append(' ').Append(V("timing")).Append(' ')
                    .Append(events.Count == 0 ? "INSERT" : string.Join(" OR ", events)).Append(" ON ").Append(table)
                    .Append(" FOR EACH ").Append(V("level"));
                Append(sql, V("condition"), " WHEN (", s => s + ")");
                sql.Append(" EXECUTE FUNCTION ").Append(V("function")).Append("();");
                break;
            case PartitionedTable:
                sql.Append("CREATE TABLE ").Append(qualified).Append(" (\n    ").Append(V("columns").Replace("\n", "\n    ", StringComparison.Ordinal))
                    .Append("\n) PARTITION BY ").Append(V("strategy")).Append(" (").Append(V("partitionKey")).Append(");");
                break;
            default:
                var parent = PostgresDdl.Name(form.Context!);
                var bound = On("default") ? "DEFAULT" : PartitionStrategy(form.Context) switch
                {
                    "LIST" => $"FOR VALUES IN ({V("values")})",
                    "HASH" => $"FOR VALUES WITH (MODULUS {V("modulus")}, REMAINDER {V("remainder")})",
                    _ => $"FOR VALUES FROM ({V("from")}) TO ({V("to")})",
                };
                if (form.Target is { } partition)
                {
                    var current = PostgresDdl.Name(partition);
                    sql.Append("ALTER TABLE ").Append(parent).Append(" DETACH PARTITION ").Append(current).Append(";\n");
                    if (partition.Name != V("name"))
                    {
                        sql.Append("ALTER TABLE ").Append(current).Append(" RENAME TO ").Append(name).Append(";\n");
                    }

                    sql.Append("ALTER TABLE ").Append(parent).Append(" ATTACH PARTITION ").Append(D.Qualify(partition.Ancestor(ObjectKind.Schema)?.Name, V("name")))
                        .Append(' ').Append(bound).Append(';');
                }
                else
                {
                    sql.Append("CREATE TABLE ").Append(D.Qualify(form.Context!.Ancestor(ObjectKind.Schema)?.Name, V("name"))).Append(" PARTITION OF ").Append(parent)
                        .Append(' ').Append(bound).Append(';');
                }

                break;
        }

        return sql.ToString();
    }

    public IReadOnlyList<DesignAction> Actions(DbObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var actions = new List<DesignAction>();
        var name = target.Kind is ObjectKind.Database or ObjectKind.Schema ? D.QuoteIfNeeded(target.Name) : PostgresDdl.Name(target);
        if (target.Kind == ObjectKind.MaterializedView)
        {
            actions.Add(new("refresh", $"REFRESH MATERIALIZED VIEW {name};"));
            actions.Add(new("refresh-concurrently", $"REFRESH MATERIALIZED VIEW CONCURRENTLY {name};"));
        }

        if (target is { Kind: ObjectKind.Table, Subtype: "partition" } && target.Properties.TryGetValue("partition_of", out var parent))
        {
            var parts = parent.Split('.', 2);
            actions.Add(new("detach", $"ALTER TABLE {D.Qualify(parts[0], parts[^1])} DETACH PARTITION {name};") { Destructive = true });
        }

        var drop = target.Kind switch
        {
            ObjectKind.Database => "DATABASE",
            ObjectKind.Schema => "SCHEMA",
            ObjectKind.Table => "TABLE",
            ObjectKind.View => "VIEW",
            ObjectKind.MaterializedView => "MATERIALIZED VIEW",
            ObjectKind.Sequence => "SEQUENCE",
            ObjectKind.Function => "FUNCTION",
            ObjectKind.Procedure => "PROCEDURE",
            ObjectKind.Trigger => "TRIGGER",
            _ => null,
        };
        if (drop is null)
        {
            return actions;
        }

        var dropped = target.Kind switch
        {
            ObjectKind.Function or ObjectKind.Procedure => $"{name}({target.Routine?.Arguments})",
            ObjectKind.Trigger => $"{D.QuoteIfNeeded(target.Name)} ON {PostgresDdl.Name(target.Parent!)}",
            _ => name,
        };
        actions.Add(new("drop", $"DROP {drop} {dropped};") { Destructive = true });
        if (target.Kind is not (ObjectKind.Database or ObjectKind.Trigger))
        {
            actions.Add(new("drop-cascade", $"DROP {drop} {dropped} CASCADE;") { Destructive = true });
        }

        return actions;
    }

    public IReadOnlyList<DesignAction> Templates(DbObject? context)
    {
        var schema = D.QuoteIfNeeded(context?.Ancestor(ObjectKind.Schema)?.Name ?? "public");
        var table = context?.Kind is ObjectKind.Table or ObjectKind.View ? PostgresDdl.Name(context) : $"{schema}.table_name";
        return
        [
            new("table", $"CREATE TABLE {schema}.table_name (\n    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    name text NOT NULL,\n    created_at timestamptz NOT NULL DEFAULT now()\n);\n"),
            new("view", $"CREATE OR REPLACE VIEW {schema}.view_name AS\nSELECT *\nFROM {table};\n"),
            new("materialized-view", $"CREATE MATERIALIZED VIEW {schema}.materialized_view_name AS\nSELECT *\nFROM {table}\nWITH DATA;\n"),
            new("index", $"CREATE INDEX CONCURRENTLY index_name\n    ON {table} USING btree (column_name);\n"),
            new("primary-key", $"ALTER TABLE {table}\n    ADD CONSTRAINT primary_key_name PRIMARY KEY (column_name);\n"),
            new("foreign-key", $"ALTER TABLE {table}\n    ADD CONSTRAINT foreign_key_name FOREIGN KEY (column_name)\n    REFERENCES {schema}.referenced_table (id);\n"),
            new("unique", $"ALTER TABLE {table}\n    ADD CONSTRAINT unique_name UNIQUE (column_name);\n"),
            new("function", $"CREATE OR REPLACE FUNCTION {schema}.function_name(p_value integer)\nRETURNS integer\nLANGUAGE plpgsql\nSTABLE\nAS $function$\nBEGIN\n    RETURN p_value;\nEND;\n$function$;\n"),
            new("procedure", $"CREATE OR REPLACE PROCEDURE {schema}.procedure_name(p_id bigint)\nLANGUAGE plpgsql\nAS $procedure$\nBEGIN\n    -- statements\nEND;\n$procedure$;\n"),
            new("trigger", $"CREATE OR REPLACE FUNCTION {schema}.trigger_function()\nRETURNS trigger\nLANGUAGE plpgsql\nAS $function$\nBEGIN\n    RETURN NEW;\nEND;\n$function$;\n\nCREATE TRIGGER trigger_name\n    BEFORE INSERT OR UPDATE ON {table}\n    FOR EACH ROW EXECUTE FUNCTION {schema}.trigger_function();\n"),
            new("sequence", $"CREATE SEQUENCE {schema}.sequence_name\n    AS bigint INCREMENT BY 1 START WITH 1 CACHE 1;\n"),
            new("type", $"CREATE TYPE {schema}.type_name AS ENUM ('first', 'second');\n"),
            new("domain", $"CREATE DOMAIN {schema}.domain_name AS integer\n    CHECK (VALUE > 0);\n"),
            new("policy", $"CREATE POLICY policy_name ON {table}\n    FOR SELECT TO PUBLIC\n    USING (true);\n"),
            new("schema", "CREATE SCHEMA schema_name;\n"),
            new("role", "CREATE ROLE role_name WITH LOGIN PASSWORD 'change me';\n"),
            new("extension", "CREATE EXTENSION IF NOT EXISTS extension_name;\n"),
        ];
    }

    /// <summary>RANGE, LIST or HASH from the parent's partition key ("RANGE (created_at)").</summary>
    private static string PartitionStrategy(DbObject? parent) =>
        (parent?.Properties.GetValueOrDefault("partition_key") ?? "RANGE").Split(' ', 2)[0].ToUpperInvariant();

    private static DesignField Name(string value = "") => new("name", DesignFieldType.Text, value) { Required = true };

    private static IReadOnlyList<DesignField> FunctionFields(string name, string arguments, string returns, string language, string volatility, string body) =>
    [
        Name(name), new("arguments", DesignFieldType.Text, arguments), new("returns", DesignFieldType.Text, returns) { Required = true },
        new("language", DesignFieldType.Choice, language) { Choices = Distinct(["plpgsql", "sql", language]) },
        new("volatility", DesignFieldType.Choice, volatility) { Choices = ["volatile", "stable", "immutable"] },
        new("body", DesignFieldType.Multiline, body) { Required = true },
    ];

    private static IReadOnlyList<DesignField> TriggerFields(DbObject? table, string name, string timing, IReadOnlyCollection<string> events, string level, string condition, string? function)
    {
        // Trigger functions the trigger can run: those of the table's database, qualified.
        var functions = table?.Ancestor(ObjectKind.Database)?.Descendants()
            .Where(f => f.Kind == ObjectKind.Function && f.Routine?.ReturnType == "trigger")
            .Select(f => PostgresDdl.Name(f)).ToList() ?? [];
        if (function is not null && !functions.Contains(function))
        {
            functions.Insert(0, function);
        }

        return
        [
            Name(name),
            new("timing", DesignFieldType.Choice, timing) { Choices = ["BEFORE", "AFTER", "INSTEAD OF"] },
            new("onInsert", DesignFieldType.Check, Flag(events.Contains("INSERT"))), new("onUpdate", DesignFieldType.Check, Flag(events.Contains("UPDATE"))),
            new("onDelete", DesignFieldType.Check, Flag(events.Contains("DELETE"))), new("onTruncate", DesignFieldType.Check, Flag(events.Contains("TRUNCATE"))),
            new("level", DesignFieldType.Choice, level) { Choices = ["ROW", "STATEMENT"] },
            new("condition", DesignFieldType.Text, condition),
            functions.Count == 0
                ? new DesignField("function", DesignFieldType.Text) { Required = true }
                : new DesignField("function", DesignFieldType.Choice, function ?? functions[0]) { Choices = functions, Required = true },
        ];
    }

    private static IReadOnlyList<DesignField> PartitionFields(DbObject? parent, string name, string? bound)
    {
        var text = bound ?? string.Empty;
        var isDefault = text.Equals("DEFAULT", StringComparison.OrdinalIgnoreCase);
        var fields = new List<DesignField> { Name(name) };
        switch (PartitionStrategy(parent))
        {
            case "LIST":
                fields.Add(new("default", DesignFieldType.Check, Flag(isDefault)));
                fields.Add(new("values", DesignFieldType.Text, ListBound().Match(text) is { Success: true } list ? list.Groups[1].Value : string.Empty) { Required = true, VisibleWhen = "default=false" });
                break;
            case "HASH":
                var hash = HashBound().Match(text);
                fields.Add(new("modulus", DesignFieldType.Text, hash.Success ? hash.Groups[1].Value : "4") { Required = true });
                fields.Add(new("remainder", DesignFieldType.Text, hash.Success ? hash.Groups[2].Value : "0") { Required = true });
                break;
            default:
                var range = RangeBound().Match(text);
                fields.Add(new("default", DesignFieldType.Check, Flag(isDefault)));
                fields.Add(new("from", DesignFieldType.Text, range.Success ? range.Groups[1].Value : string.Empty) { Required = true, VisibleWhen = "default=false" });
                fields.Add(new("to", DesignFieldType.Text, range.Success ? range.Groups[2].Value : string.Empty) { Required = true, VisibleWhen = "default=false" });
                break;
        }

        return fields;
    }

    private static string Flag(bool value) => value ? "true" : "false";

    private static List<string> Distinct(IEnumerable<string> values) => [.. values.Distinct(StringComparer.Ordinal)];

    private static void Append(StringBuilder sql, string value, string prefix, Func<string, string> format)
    {
        if (value.Length > 0)
        {
            sql.Append(prefix).Append(format(value));
        }
    }
}
