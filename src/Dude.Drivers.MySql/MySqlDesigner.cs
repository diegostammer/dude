using System.Text;
using Dude.Sdk.Design;
using Dude.Sdk.Metadata;

namespace Dude.Drivers.MySql;

/// <summary>
/// MySQL's and MariaDB's object designer: databases (character set, collation, rename), views, procedures, functions,
/// triggers, scheduled events, indexes (prefix and descending parts, storage, block size, parser), tablespaces,
/// sequences, accounts and changes to several tables at once; table maintenance and drop actions. Tables have their own
/// designer (the model's table editor).
/// </summary>
public sealed class MySqlDesigner : IObjectDesigner
{
    public const string Database = "database";
    public const string Table = "table";
    public const string View = "view";
    public const string Procedure = "procedure";
    public const string Function = "function";
    public const string Trigger = "trigger";
    public const string Event = "event";
    public const string Index = "index";
    public const string Tablespace = "tablespace";
    public const string Sequence = "sequence";
    public const string User = "user";
    public const string BulkTables = "bulk-tables";

    public static MySqlDesigner Instance { get; } = new();

    private static MySqlDialect D => MySqlDialect.Instance;

    private static readonly string[] Units = ["SECOND", "MINUTE", "HOUR", "DAY", "WEEK", "MONTH", "QUARTER", "YEAR"];

    private static readonly string[] DataAccess = ["CONTAINS SQL", "NO SQL", "READS SQL DATA", "MODIFIES SQL DATA"];

    public IReadOnlyList<string> CreatableIn(DbObject? context) => context?.Kind switch
    {
        null or ObjectKind.Database => [Database, Tablespace, User],
        ObjectKind.Schema => [Table, View, Procedure, Function, Event, Sequence, BulkTables],
        ObjectKind.Table => [Trigger, Index],
        _ => [],
    };

    private static DesignField Name(string value = "") => new("name", DesignFieldType.Text, value) { Required = true };

    private static DesignField Choice(string id, string value, params string[] choices) =>
        new(id, DesignFieldType.Choice, value) { Choices = choices.Contains(value, StringComparer.Ordinal) ? choices : [value, .. choices] };

    private static DesignField Text(string id, string value = "") => new(id, DesignFieldType.Text, value);

    private static DesignField Check(string id, bool value) => new(id, DesignFieldType.Check, value ? "true" : "false");

    private static DesignField Multiline(string id, string value) => new(id, DesignFieldType.Multiline, value) { Required = true };

    /// <summary>The new-object form of each kind.</summary>
    private static readonly Dictionary<string, Func<DbObject?, IReadOnlyList<DesignField>>> NewForms = new(StringComparer.Ordinal)
    {
        [Database] = _ => DatabaseFields(string.Empty, "utf8mb4", string.Empty),
        [View] = _ => ViewFields(string.Empty, "UNDEFINED", "DEFINER", "NONE", "SELECT 1 AS id"),
        [Procedure] = _ => RoutineFields(false, string.Empty, string.Empty, string.Empty, false, "CONTAINS SQL", "DEFINER", string.Empty, "BEGIN\n    SELECT 1;\nEND"),
        [Function] = _ => RoutineFields(true, string.Empty, string.Empty, "INT", true, "NO SQL", "DEFINER", string.Empty, "BEGIN\n    RETURN 1;\nEND"),
        [Trigger] = _ => TriggerFields(string.Empty, "BEFORE", "INSERT", "NONE", string.Empty, "BEGIN\n    SET NEW.id = NEW.id;\nEND"),
        [Event] = _ => EventFields(string.Empty, "EVERY", "CURRENT_TIMESTAMP + INTERVAL 1 HOUR", "1", "DAY", string.Empty, string.Empty, "NOT PRESERVE", "ENABLE", string.Empty, "BEGIN\n    DO 1;\nEND"),
        [Index] = context => IndexFields(string.Empty, "INDEX", context?.Children.FirstOrDefault(c => c.Kind == ObjectKind.Column)?.Name ?? string.Empty, "DEFAULT", string.Empty, string.Empty, string.Empty, true),
        [Tablespace] = _ => [Name(), Text("datafile"), Text("fileBlockSize"), Choice("engine", "InnoDB", "InnoDB", "NDB"), Text("comment")],
        [Sequence] = _ => [Name(), Text("start", "1"), Text("increment", "1"), Text("minValue", "1"), Text("maxValue", "9223372036854775806"), Text("cache", "1000"), Check("cycle", false)],
        [User] = _ => [Name(), Text("host", "%"), Text("password"), Check("locked", false), Check("expired", false)],
        [BulkTables] = context =>
        [
            Multiline("tables", string.Join('\n', context?.Children.Where(c => c.Kind == ObjectKind.Table).Select(c => c.Name) ?? [])),
            Choice("change", "engine", "engine", "collation", "database"),
            new DesignField("value", DesignFieldType.Text, "InnoDB") { Required = true },
        ],
        [Table] = _ => [Name()],
    };

    public DesignForm NewForm(string kind, DbObject? context) => NewForms.TryGetValue(kind, out var fields)
        ? new DesignForm(kind, fields(context)) { Context = context }
        : throw new ArgumentException($"MySQL cannot design a {kind}.", nameof(kind));

    public DesignForm? EditForm(DbObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        IReadOnlyList<DesignField>? fields = target.Kind switch
        {
            ObjectKind.Schema => DatabaseFields(target.Name, CharsetOf(target.Properties.GetValueOrDefault("collation")), target.Properties.GetValueOrDefault("collation") ?? string.Empty),
            ObjectKind.View => ViewFields(target.Name, target.Properties.GetValueOrDefault("algorithm") ?? "UNDEFINED", target.Properties.GetValueOrDefault("security") ?? "DEFINER",
                target.Properties.GetValueOrDefault("check_option") ?? "NONE", Reformat(target.Source ?? string.Empty, target.Parent?.Name)),
            ObjectKind.Procedure or ObjectKind.Function when target.Routine is { } routine => RoutineFields(target.Kind == ObjectKind.Function, target.Name, routine.Arguments,
                routine.ReturnType ?? string.Empty, routine.Volatility == "deterministic", target.Properties.GetValueOrDefault("sql_data_access") ?? "CONTAINS SQL",
                target.Properties.GetValueOrDefault("security") ?? "DEFINER", target.Comment ?? string.Empty, target.Source ?? string.Empty),
            ObjectKind.Trigger => TriggerFields(target.Name, target.Properties.GetValueOrDefault("timing") ?? "BEFORE", target.Properties.GetValueOrDefault("event") ?? "INSERT",
                "NONE", string.Empty, TriggerBody(target.Source)),
            ObjectKind.Job when target.Subtype == "event" => EventFieldsOf(target),
            ObjectKind.Table => [Name(target.Name)],
            ObjectKind.Index when target.Index is { IsPrimary: false } index => IndexFields(target.Name,
                index.Method is "fulltext" ? "FULLTEXT" : index.Method is "spatial" ? "SPATIAL" : index.Unique ? "UNIQUE" : "INDEX",
                string.Join(", ", index.Columns), index.Method is "hash" ? "HASH" : "DEFAULT", string.Empty, string.Empty, target.Comment ?? string.Empty,
                target.Properties.GetValueOrDefault("visible") != "false"),
            _ => null,
        };
        var kind = target.Kind switch
        {
            ObjectKind.Schema => Database,
            ObjectKind.View => View,
            ObjectKind.Procedure => Procedure,
            ObjectKind.Function => Function,
            ObjectKind.Trigger => Trigger,
            ObjectKind.Job => Event,
            ObjectKind.Table => Table,
            _ => Index,
        };
        return fields is null ? null : new DesignForm(kind, fields) { Target = target, Context = target.Parent };
    }

    private static string CharsetOf(string? collation) => collation is { Length: > 0 } c && c.IndexOf('_', StringComparison.Ordinal) is var at and > 0 ? c[..at] : string.Empty;

    private static IReadOnlyList<DesignField> DatabaseFields(string name, string charset, string collation) =>
        [Name(name), Text("charset", charset), Text("collation", collation)];

    private static IReadOnlyList<DesignField> ViewFields(string name, string algorithm, string security, string check, string query) =>
    [
        Name(name), Choice("algorithm", algorithm, "UNDEFINED", "MERGE", "TEMPTABLE"), Choice("security", security, "DEFINER", "INVOKER"),
        Choice("checkOption", check, "NONE", "CASCADED", "LOCAL"), Multiline("query", query),
    ];

    private static IReadOnlyList<DesignField> RoutineFields(bool function, string name, string arguments, string returns, bool deterministic, string access, string security,
        string comment, string body)
    {
        var fields = new List<DesignField> { Name(name), Text("arguments", arguments) };
        if (function)
        {
            fields.Add(new DesignField("returns", DesignFieldType.Text, returns) { Required = true });
        }

        fields.AddRange([Check("deterministic", deterministic), Choice("dataAccess", access, DataAccess), Choice("security", security, "DEFINER", "INVOKER"), Text("comment", comment),
            Multiline("body", body)]);
        return fields;
    }

    private static IReadOnlyList<DesignField> TriggerFields(string name, string timing, string @event, string order, string other, string body) =>
    [
        Name(name), Choice("timing", timing, "BEFORE", "AFTER"), Choice("event", @event, "INSERT", "UPDATE", "DELETE"),
        Choice("order", order, "NONE", "FOLLOWS", "PRECEDES"), new DesignField("otherTrigger", DesignFieldType.Text, other) { Required = true, VisibleWhen = "order=FOLLOWS|PRECEDES" },
        Multiline("body", body),
    ];

    private static IReadOnlyList<DesignField> EventFields(string name, string schedule, string at, string every, string unit, string starts, string ends, string completion,
        string status, string comment, string body) =>
    [
        Name(name), Choice("schedule", schedule, "AT", "EVERY"),
        new DesignField("at", DesignFieldType.Text, at) { Required = true, VisibleWhen = "schedule=AT" },
        new DesignField("every", DesignFieldType.Text, every) { Required = true, VisibleWhen = "schedule=EVERY" },
        Choice("unit", unit, Units) with { VisibleWhen = "schedule=EVERY" },
        Text("starts", starts) with { VisibleWhen = "schedule=EVERY" }, Text("ends", ends) with { VisibleWhen = "schedule=EVERY" },
        Choice("onCompletion", completion, "NOT PRESERVE", "PRESERVE"), Choice("status", status, "ENABLE", "DISABLE", "DISABLE ON SLAVE"),
        Text("comment", comment), Multiline("body", body),
    ];

    private static IReadOnlyList<DesignField> EventFieldsOf(DbObject target)
    {
        var p = target.Properties;
        var every = (p.GetValueOrDefault("every") ?? "1 DAY").Split(' ', 2);
        var status = p.GetValueOrDefault("status") switch { "DISABLED" => "DISABLE", "SLAVESIDE_DISABLED" => "DISABLE ON SLAVE", _ => "ENABLE" };
        return EventFields(target.Name, p.GetValueOrDefault("type") == "ONE TIME" ? "AT" : "EVERY", Quoted(p.GetValueOrDefault("execute_at")), every[0],
            every.Length > 1 ? every[1] : "DAY", Quoted(p.GetValueOrDefault("starts")), Quoted(p.GetValueOrDefault("ends")),
            p.GetValueOrDefault("on_completion") == "PRESERVE" ? "PRESERVE" : "NOT PRESERVE", status, target.Comment ?? string.Empty, target.Source ?? string.Empty);
    }

    private static string Quoted(string? value) => value is { Length: > 0 } v ? D.StringLiteral(v) : string.Empty;

    private static IReadOnlyList<DesignField> IndexFields(string name, string kind, string columns, string method, string blockSize, string parser, string comment, bool visible) =>
    [
        Name(name), Choice("indexKind", kind, "INDEX", "UNIQUE", "FULLTEXT", "SPATIAL"),
        new DesignField("indexColumns", DesignFieldType.Text, columns) { Required = true },
        Choice("using", method, "DEFAULT", "BTREE", "HASH"), Text("keyBlockSize", blockSize),
        Text("parser", parser) with { VisibleWhen = "indexKind=FULLTEXT" }, Text("comment", comment), Check("visible", visible),
        Choice("algorithm", "DEFAULT", "DEFAULT", "INPLACE", "COPY"), Choice("lock", "DEFAULT", "DEFAULT", "NONE", "SHARED", "EXCLUSIVE"),
    ];

    /// <summary>The statement a trigger runs, from its CREATE TRIGGER text.</summary>
    private static string TriggerBody(string? source)
    {
        var text = source ?? string.Empty;
        var at = text.IndexOf("FOR EACH ROW", StringComparison.OrdinalIgnoreCase);
        return at < 0 ? text : text[(at + "FOR EACH ROW".Length)..].Trim();
    }

    /// <summary>Words that start a two-word clause (LEFT JOIN, GROUP BY, UNION ALL): the second word stays on their line.</summary>
    private static readonly HashSet<string> JoinWords = new(["left", "right", "inner", "cross", "group", "order", "union"], StringComparer.OrdinalIgnoreCase);

    private static readonly string[] Breaks =
    [
        "from", "where", "group by", "having", "order by", "limit", "union all", "union", "left join", "right join", "inner join", "cross join",
        "straight_join", "join", "window",
    ];

    /// <summary>
    /// A view's query as the server keeps it (one line, every name quoted and qualified) made readable: names of the
    /// view's own database unqualified, quotes only where needed, keywords in capitals and a line per clause.
    /// </summary>
    public static string Reformat(string definition, string? schema)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var tokens = MySqlModelSql.Tokenize(definition);
        var sql = new StringBuilder();
        MySqlModelSql.Token previous = default;
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (schema is not null && t.Kind == 'q' && t.Text == schema && i + 2 < tokens.Count && tokens[i + 1].Text == "." && tokens[i + 1].Kind == 'p' && tokens[i + 2].IsName)
            {
                i++; // the view's own database
                continue;
            }

            string word = t.Kind switch
            {
                'q' => D.QuoteIfNeeded(t.Text),
                's' => D.StringLiteral(t.Text),
                'w' when D.Keywords.Contains(t.Text) || D.Functions.Contains(t.Text) => t.Text.ToUpperInvariant(),
                _ => t.Text,
            };
            var lower = string.Join(' ', tokens.Skip(i).Take(2).Select(x => x.Text.ToLowerInvariant()));
            var clause = t.Kind == 'w' && i > 0 && Breaks.Any(b => lower == b || lower.StartsWith(b + " ", StringComparison.Ordinal) || t.Text.Equals(b, StringComparison.OrdinalIgnoreCase));
            if (clause && !(previous.Kind == 'w' && JoinWords.Contains(previous.Text)))
            {
                sql.Append('\n');
            }
            else if (sql.Length > 0 && !(t.Kind == 'p' && t.Text is "," or ")" or ".") && !(previous.Kind == 'p' && previous.Text is "(" or ".")
                && !(t.Kind == 'p' && t.Text == "(" && previous.Kind == 'w' && D.Functions.Contains(previous.Text)))
            {
                sql.Append(' ');
            }

            sql.Append(word);
            previous = t;
        }

        return sql.ToString();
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

        var schema = form.Context?.Kind == ObjectKind.Schema ? form.Context.Name : form.Context?.Ancestor(ObjectKind.Schema)?.Name;
        string Qualified(string name) => schema is null ? D.Quote(name) : $"{D.Quote(schema)}.{D.Quote(name)}";
        var name = V("name");
        var sql = new StringBuilder();
        switch (form.Kind)
        {
            case Database:
                DatabaseSql(sql, form.Target, name, V("charset"), V("collation"));
                break;
            case View:
                if (form.Target is { } oldView && oldView.Name != name)
                {
                    sql.Append("RENAME TABLE ").Append(Qualified(oldView.Name)).Append(" TO ").Append(Qualified(name)).Append(";\n");
                }

                sql.Append("CREATE OR REPLACE ALGORITHM = ").Append(V("algorithm")).Append(" SQL SECURITY ").Append(V("security")).Append(" VIEW ").Append(Qualified(name))
                    .Append(" AS\n").Append(V("query").TrimEnd(';'));
                if (V("checkOption") is not "NONE")
                {
                    sql.Append("\nWITH ").Append(V("checkOption")).Append(" CHECK OPTION");
                }

                sql.Append(';');
                break;
            case Procedure or Function:
                var word = form.Kind == Function ? "FUNCTION" : "PROCEDURE";
                if (form.Target is { } oldRoutine)
                {
                    sql.Append("DROP ").Append(word).Append(" IF EXISTS ").Append(Qualified(oldRoutine.Name)).Append(";\n");
                }

                sql.Append("CREATE ").Append(word).Append(' ').Append(Qualified(name)).Append('(').Append(V("arguments")).Append(")\n");
                if (form.Kind == Function)
                {
                    sql.Append("RETURNS ").Append(V("returns")).Append('\n');
                }

                sql.Append(On("deterministic") ? "DETERMINISTIC\n" : "NOT DETERMINISTIC\n").Append(V("dataAccess")).Append("\nSQL SECURITY ").Append(V("security")).Append('\n');
                if (V("comment").Length > 0)
                {
                    sql.Append("COMMENT ").Append(D.StringLiteral(V("comment"))).Append('\n');
                }

                sql.Append(values.GetValueOrDefault("body", string.Empty).Trim().TrimEnd(';')).Append(';');
                break;
            case Trigger:
                var table = form.Context!;
                if (form.Target is { } oldTrigger)
                {
                    sql.Append("DROP TRIGGER IF EXISTS ").Append(Qualified(oldTrigger.Name)).Append(";\n");
                }

                sql.Append("CREATE TRIGGER ").Append(Qualified(name)).Append(' ').Append(V("timing")).Append(' ').Append(V("event")).Append(" ON ")
                    .Append(Qualified(table.Name)).Append(" FOR EACH ROW");
                if (V("order") is not "NONE")
                {
                    sql.Append(' ').Append(V("order")).Append(' ').Append(D.Quote(V("otherTrigger")));
                }

                sql.Append('\n').Append(values.GetValueOrDefault("body", string.Empty).Trim().TrimEnd(';')).Append(';');
                break;
            case Event:
                EventSql(sql, form.Target, Qualified(form.Target?.Name ?? name), Qualified(name), V);
                break;
            case Index:
                if (form.Target is { } oldIndex)
                {
                    sql.Append("DROP INDEX ").Append(D.Quote(oldIndex.Name)).Append(" ON ").Append(Qualified(form.Context!.Name)).Append(";\n");
                }

                sql.Append("CREATE ").Append(V("indexKind") is "INDEX" ? string.Empty : V("indexKind") + " ").Append("INDEX ").Append(D.Quote(name)).Append(" ON ")
                    .Append(Qualified(form.Context!.Name)).Append(" (").Append(V("indexColumns")).Append(')');
                AppendIf(sql, V("using") is "DEFAULT" ? string.Empty : V("using"), " USING ");
                AppendIf(sql, V("keyBlockSize"), " KEY_BLOCK_SIZE = ");
                AppendIf(sql, V("indexKind") == "FULLTEXT" ? V("parser") : string.Empty, " WITH PARSER ");
                AppendIf(sql, V("comment").Length > 0 ? D.StringLiteral(V("comment")) : string.Empty, " COMMENT ");
                sql.Append(On("visible") ? string.Empty : " INVISIBLE");
                AppendIf(sql, V("algorithm") is "DEFAULT" ? string.Empty : V("algorithm"), " ALGORITHM = ");
                AppendIf(sql, V("lock") is "DEFAULT" ? string.Empty : V("lock"), " LOCK = ");
                sql.Append(';');
                break;
            case Tablespace:
                sql.Append("CREATE TABLESPACE ").Append(D.Quote(name));
                AppendIf(sql, V("datafile").Length > 0 ? D.StringLiteral(V("datafile")) : string.Empty, " ADD DATAFILE ");
                AppendIf(sql, V("fileBlockSize"), " FILE_BLOCK_SIZE = ");
                sql.Append(" ENGINE = ").Append(V("engine"));
                AppendIf(sql, V("comment").Length > 0 ? D.StringLiteral(V("comment")) : string.Empty, " COMMENT = ");
                sql.Append(';');
                break;
            case Sequence:
                sql.Append("CREATE SEQUENCE ").Append(Qualified(name));
                AppendIf(sql, V("start"), " START WITH ");
                AppendIf(sql, V("increment"), " INCREMENT BY ");
                AppendIf(sql, V("minValue"), " MINVALUE ");
                AppendIf(sql, V("maxValue"), " MAXVALUE ");
                AppendIf(sql, V("cache"), " CACHE ");
                sql.Append(On("cycle") ? " CYCLE;" : " NOCYCLE;");
                break;
            case Table when form.Target is { } existing:
                sql.Append(existing.Name == name ? string.Empty : $"RENAME TABLE {Qualified(existing.Name)} TO {Qualified(name)};");
                break;
            case Table:
                sql.Append("CREATE TABLE ").Append(Qualified(name)).Append(" (\n    `id` INT NOT NULL AUTO_INCREMENT,\n    PRIMARY KEY (`id`)\n);");
                break;
            case User:
                sql.Append("CREATE USER ").Append(D.StringLiteral(name)).Append('@').Append(D.StringLiteral(V("host").Length == 0 ? "%" : V("host")));
                AppendIf(sql, V("password").Length > 0 ? D.StringLiteral(V("password")) : string.Empty, " IDENTIFIED BY ");
                sql.Append(On("expired") ? " PASSWORD EXPIRE" : string.Empty).Append(On("locked") ? " ACCOUNT LOCK" : string.Empty).Append(';');
                break;
            default:
                BulkSql(sql, schema!, V("tables"), V("change"), V("value"));
                break;
        }

        return sql.ToString();
    }

    private static void AppendIf(StringBuilder sql, string value, string prefix)
    {
        if (value.Length > 0)
        {
            sql.Append(prefix).Append(value);
        }
    }

    private static void DatabaseSql(StringBuilder sql, DbObject? target, string name, string charset, string collation)
    {
        void Options()
        {
            AppendIf(sql, charset, " CHARACTER SET ");
            AppendIf(sql, collation, " COLLATE ");
        }

        if (target is null || target.Name != name)
        {
            sql.Append("CREATE DATABASE ").Append(D.Quote(name));
            Options();
            sql.Append(';');
            if (target is not null)
            {
                // MySQL cannot rename a database: its tables move to the new one; the rest stays behind.
                var tables = target.Children.Where(c => c.Kind == ObjectKind.Table).ToList();
                if (tables.Count > 0)
                {
                    sql.Append("\nRENAME TABLE ").Append(string.Join(",\n    ", tables.Select(t => $"{D.Quote(target.Name)}.{D.Quote(t.Name)} TO {D.Quote(name)}.{D.Quote(t.Name)}"))).Append(';');
                }

                sql.Append(target.Children.Any(c => c.Kind is not (ObjectKind.Table or ObjectKind.Column))
                    ? $"\n-- Views, routines, events and triggers stay in {D.Quote(target.Name)}: recreate them in {D.Quote(name)} before dropping it."
                    : $"\nDROP DATABASE {D.Quote(target.Name)};");
            }

            return;
        }

        sql.Append("ALTER DATABASE ").Append(D.Quote(name));
        Options();
        sql.Append(';');
    }

    private static void EventSql(StringBuilder sql, DbObject? target, string current, string renamed, Func<string, string> v)
    {
        sql.Append(target is null ? "CREATE EVENT " : "ALTER EVENT ").Append(current).Append("\nON SCHEDULE ");
        if (v("schedule") == "AT")
        {
            sql.Append("AT ").Append(v("at"));
        }
        else
        {
            sql.Append("EVERY ").Append(v("every")).Append(' ').Append(v("unit"));
            AppendIf(sql, v("starts"), " STARTS ");
            AppendIf(sql, v("ends"), " ENDS ");
        }

        sql.Append("\nON COMPLETION ").Append(v("onCompletion"));
        if (target is not null && renamed != current)
        {
            sql.Append("\nRENAME TO ").Append(renamed);
        }

        sql.Append('\n').Append(v("status"));
        AppendIf(sql, v("comment").Length > 0 ? D.StringLiteral(v("comment")) : string.Empty, "\nCOMMENT ");
        sql.Append("\nDO ").Append(v("body").TrimEnd(';')).Append(';');
    }

    private static void BulkSql(StringBuilder sql, string schema, string tables, string change, string value)
    {
        var names = tables.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string Qualified(string name) => $"{D.Quote(schema)}.{D.Quote(name)}";
        switch (change)
        {
            case "database":
                sql.Append("RENAME TABLE ").Append(string.Join(",\n    ", names.Select(n => $"{Qualified(n)} TO {D.Quote(value)}.{D.Quote(n)}"))).Append(';');
                break;
            case "collation":
                sql.AppendJoin('\n', names.Select(n => $"ALTER TABLE {Qualified(n)} CONVERT TO CHARACTER SET {CharsetOf(value)} COLLATE {value};"));
                break;
            default:
                sql.AppendJoin('\n', names.Select(n => $"ALTER TABLE {Qualified(n)} ENGINE = {value};"));
                break;
        }
    }

    public IReadOnlyList<DesignAction> Actions(DbObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var schema = target.Kind == ObjectKind.Schema ? null : target.Ancestor(ObjectKind.Schema)?.Name;
        var name = schema is null ? D.Quote(target.Name) : $"{D.Quote(schema)}.{D.Quote(target.Name)}";
        var actions = new List<DesignAction>();
        if (target.Kind == ObjectKind.Table)
        {
            actions.Add(new("analyze", $"ANALYZE TABLE {name};"));
            actions.Add(new("optimize", $"OPTIMIZE TABLE {name};"));
            actions.Add(new("check", $"CHECK TABLE {name};"));
            actions.Add(new("checksum", $"CHECKSUM TABLE {name};"));
            actions.Add(new("repair", $"REPAIR TABLE {name};"));
            actions.Add(new("truncate", $"TRUNCATE TABLE {name};") { Destructive = true });
        }

        if (target is { Kind: ObjectKind.Job, Subtype: "event" })
        {
            actions.Add(new("enable", $"ALTER EVENT {name} ENABLE;"));
            actions.Add(new("disable", $"ALTER EVENT {name} DISABLE;"));
        }

        var drop = target.Kind switch
        {
            ObjectKind.Schema => $"DROP DATABASE {name};",
            ObjectKind.Table => $"DROP TABLE {name};",
            ObjectKind.View => $"DROP VIEW {name};",
            ObjectKind.Procedure => $"DROP PROCEDURE {name};",
            ObjectKind.Function => $"DROP FUNCTION {name};",
            ObjectKind.Trigger => $"DROP TRIGGER {name};",
            ObjectKind.Job => $"DROP EVENT {name};",
            ObjectKind.Sequence => $"DROP SEQUENCE {name};",
            ObjectKind.Index when target.Parent is { } table => $"DROP INDEX {D.Quote(target.Name)} ON {D.Quote(schema ?? string.Empty)}.{D.Quote(table.Name)};",
            _ => null,
        };
        if (drop is not null)
        {
            actions.Add(new("drop", drop) { Destructive = true });
        }

        return actions;
    }

    public IReadOnlyList<DesignAction> Templates(DbObject? context)
    {
        var schema = D.QuoteIfNeeded(context?.Kind == ObjectKind.Schema ? context.Name : context?.Ancestor(ObjectKind.Schema)?.Name ?? "database_name");
        var table = context?.Kind is ObjectKind.Table or ObjectKind.View ? $"{schema}.{D.QuoteIfNeeded(context.Name)}" : $"{schema}.table_name";
        return
        [
            new("table", $"CREATE TABLE {schema}.table_name (\n    id INT UNSIGNED NOT NULL AUTO_INCREMENT PRIMARY KEY,\n    name VARCHAR(100) NOT NULL,\n    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP\n) ENGINE = InnoDB;\n"),
            new("view", $"CREATE OR REPLACE VIEW {schema}.view_name AS\nSELECT *\nFROM {table};\n"),
            new("index", $"CREATE INDEX index_name ON {table} (column_name);\n"),
            new("foreign-key", $"ALTER TABLE {table}\n    ADD CONSTRAINT foreign_key_name FOREIGN KEY (column_name)\n    REFERENCES {schema}.referenced_table (id);\n"),
            new("procedure", $"CREATE PROCEDURE {schema}.procedure_name(IN p_id INT)\nBEGIN\n    SELECT p_id;\nEND;\n"),
            new("function", $"CREATE FUNCTION {schema}.function_name(p_value INT)\nRETURNS INT\nDETERMINISTIC\nRETURN p_value;\n"),
            new("trigger", $"CREATE TRIGGER trigger_name\n    BEFORE INSERT ON {table}\n    FOR EACH ROW\nSET NEW.column_name = NEW.column_name;\n"),
            new("event", $"CREATE EVENT {schema}.event_name\n    ON SCHEDULE EVERY 1 DAY\n    DO DELETE FROM {table} WHERE created_at < NOW() - INTERVAL 30 DAY;\n"),
            new("database", "CREATE DATABASE database_name CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;\n"),
            new("user", "CREATE USER 'user_name'@'%' IDENTIFIED BY 'change me';\n"),
        ];
    }
}
