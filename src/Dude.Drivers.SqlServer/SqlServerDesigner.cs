using System.Text;
using System.Text.RegularExpressions;
using Dude.Sdk.Design;
using Dude.Sdk.Metadata;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// SQL Server's object designer: databases (collation, rename), schemas (owner; a new name moves the objects), views
/// (schema binding, check option), procedures, functions and triggers (EXECUTE AS), indexes (clustered or not, unique,
/// columnstore, included columns, filter, online), sequences and synonyms. Views, routines and triggers are changed as
/// their CREATE OR ALTER text. Actions rebuild, reorganize and update statistics of tables and indexes, enable and
/// disable triggers and indexes, and drop. Statements are separated by GO where SQL Server wants a batch of their own.
/// </summary>
public sealed partial class SqlServerDesigner : IObjectDesigner
{
    public const string Database = "database";
    public const string Schema = "schema";
    public const string Table = "table";
    public const string View = "view";
    public const string Procedure = "procedure";
    public const string Function = "function";
    public const string Trigger = "trigger";
    public const string Index = "index";
    public const string Sequence = "sequence";
    public const string Synonym = "synonym";

    public static SqlServerDesigner Instance { get; } = new();

    private static SqlServerDialect D => SqlServerDialect.Instance;

    private static readonly string[] ExecuteAs = ["CALLER", "OWNER", "SELF"];

    private static readonly string[] IndexKinds = ["NONCLUSTERED", "CLUSTERED", "UNIQUE NONCLUSTERED", "UNIQUE CLUSTERED", "NONCLUSTERED COLUMNSTORE", "CLUSTERED COLUMNSTORE"];

    public IReadOnlyList<string> CreatableIn(DbObject? context) => context?.Kind switch
    {
        null or ObjectKind.Database => [Database, Schema],
        ObjectKind.Schema => [Table, View, Procedure, Function, Sequence, Synonym],
        ObjectKind.Table => [Trigger, Index],
        _ => [],
    };

    private static DesignField Name(string value = "") => new("name", DesignFieldType.Text, value) { Required = true };

    private static DesignField Choice(string id, string value, params string[] choices) =>
        new(id, DesignFieldType.Choice, value) { Choices = choices.Contains(value, StringComparer.Ordinal) ? choices : [value, .. choices] };

    private static DesignField Text(string id, string value = "") => new(id, DesignFieldType.Text, value);

    /// <summary>A check box, off at first.</summary>
    private static DesignField Check(string id) => new(id, DesignFieldType.Check, "false");

    private static DesignField Multiline(string id, string value) => new(id, DesignFieldType.Multiline, value) { Required = true };

    /// <summary>The new-object form of each kind.</summary>
    private static readonly Dictionary<string, Func<DbObject?, IReadOnlyList<DesignField>>> NewForms = new(StringComparer.Ordinal)
    {
        [Database] = _ => [Name(), Text("collation")],
        [Schema] = _ => [Name(), Text("owner")],
        [Table] = _ => [Name()], // the app opens tables in its table designer
        [View] = _ => [Name(), Check("schemaBinding"), Check("checkOption"), Multiline("query", "SELECT 1 AS id")],
        [Procedure] = _ => [Name(), Text("arguments"), Choice("security", "CALLER", ExecuteAs), Multiline("body", "BEGIN\n    SET NOCOUNT ON;\nEND")],
        [Function] = _ =>
        [
            Name(), Text("arguments"), new DesignField("returns", DesignFieldType.Text, "int") { Required = true }, Choice("security", "CALLER", ExecuteAs),
            Multiline("body", "BEGIN\n    RETURN 1;\nEND"),
        ],
        [Trigger] = _ =>
        [
            Name(), Choice("timing", "AFTER", "AFTER", "INSTEAD OF"), Choice("event", "INSERT", "INSERT", "UPDATE", "DELETE", "INSERT, UPDATE", "INSERT, UPDATE, DELETE"),
            Multiline("body", "BEGIN\n    SET NOCOUNT ON;\nEND"),
        ],
        [Index] = context => IndexFields(string.Empty, "NONCLUSTERED", context?.Children.FirstOrDefault(c => c.Kind == ObjectKind.Column)?.Name is { } column ? D.QuoteIfNeeded(column) : string.Empty,
            string.Empty, string.Empty),
        [Sequence] = _ => [Name(), Text("start", "1"), Text("increment", "1"), Text("minValue"), Text("maxValue"), Text("cache"), Check("cycle")],
        [Synonym] = _ => [Name(), new DesignField("synonymFor", DesignFieldType.Text) { Required = true }],
    };

    public DesignForm NewForm(string kind, DbObject? context) => NewForms.TryGetValue(kind, out var fields)
        ? new DesignForm(kind, fields(context)) { Context = context }
        : throw new ArgumentException($"SQL Server cannot design a {kind}.", nameof(kind));

    private static IReadOnlyList<DesignField> IndexFields(string name, string kind, string columns, string include, string condition) =>
    [
        Name(name), Choice("indexKind", kind, IndexKinds),
        new DesignField("indexColumns", DesignFieldType.Text, columns) { Required = true, VisibleWhen = "indexKind=" + string.Join('|', IndexKinds[..^1]) },
        Text("include", include) with { VisibleWhen = "indexKind=NONCLUSTERED|UNIQUE NONCLUSTERED" },
        Text("condition", condition) with { VisibleWhen = "indexKind=NONCLUSTERED|UNIQUE NONCLUSTERED|NONCLUSTERED COLUMNSTORE" },
        Check("online"),
    ];

    /// <summary>The parts of the CREATE INDEX text the inspector writes: kind, key columns, included columns and filter.</summary>
    [GeneratedRegex(@"^CREATE (?<kind>.+?) INDEX .+? ON .+?(?: \((?<columns>.*?)\))?(?: INCLUDE \((?<include>.*?)\))?(?: WHERE (?<where>.*))?$", RegexOptions.Singleline)]
    private static partial Regex IndexText();

    /// <summary>The first CREATE of a module's text, which CREATE OR ALTER replaces.</summary>
    [GeneratedRegex(@"\bCREATE(?=\s+(?:PROC|PROCEDURE|FUNCTION|TRIGGER|VIEW)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex CreateWord();

    /// <summary>The form of each kind of module, changed as its text.</summary>
    private static readonly Dictionary<ObjectKind, string> ModuleForms = new()
    {
        [ObjectKind.View] = View,
        [ObjectKind.Procedure] = Procedure,
        [ObjectKind.Function] = Function,
        [ObjectKind.Trigger] = Trigger,
    };

    public DesignForm? EditForm(DbObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Kind == ObjectKind.Database)
        {
            return new DesignForm(Database, [Name(target.Name), Text("collation", target.Properties.GetValueOrDefault("collation") ?? string.Empty)]) { Target = target, Context = target.Parent };
        }

        if (target.Kind == ObjectKind.Schema)
        {
            return new DesignForm(Schema, [Name(target.Name), Text("owner", target.Owner ?? string.Empty)]) { Target = target, Context = target.Parent };
        }

        if (target.Kind == ObjectKind.Table)
        {
            return new DesignForm(Table, [Name(target.Name)]) { Target = target, Context = target.Parent };
        }

        if (ModuleForms.TryGetValue(target.Kind, out var module))
        {
            return target.Source is { Length: > 0 } source
                ? new DesignForm(module, [Multiline("definition", CreateWord().Replace(source.Trim(), "CREATE OR ALTER", 1))]) { Target = target, Context = target.Parent }
                : null;
        }

        return target.Kind == ObjectKind.Index && target.Source is { } text && target.Parent is not null && IndexText().Match(text) is { Success: true } index
            ? new DesignForm(Index, IndexFields(target.Name, index.Groups["kind"].Value, index.Groups["columns"].Value, index.Groups["include"].Value, index.Groups["where"].Value))
            {
                Target = target,
                Context = target.Parent,
            }
            : null;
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

        if (form.Fields.Any(f => f.Id == "definition"))
        {
            return V("definition");
        }

        var schema = form.Context?.Kind == ObjectKind.Schema ? form.Context.Name : form.Context?.Ancestor(ObjectKind.Schema)?.Name;
        string Qualified(string name) => D.Qualify(schema, name);
        var name = V("name");
        var sql = new StringBuilder();
        switch (form.Kind)
        {
            case Database:
                DatabaseSql(sql, form.Target, name, V("collation"));
                break;
            case Schema:
                SchemaSql(sql, form.Target, name, V("owner"));
                break;
            case Table when form.Target is { } existing:
                sql.Append(existing.Name == name ? string.Empty : $"EXEC sp_rename N'{Qualified(existing.Name).Replace("'", "''", StringComparison.Ordinal)}', N'{name.Replace("'", "''", StringComparison.Ordinal)}';");
                break;
            case Table:
                sql.Append("CREATE TABLE ").Append(Qualified(name)).Append(" (id int NOT NULL PRIMARY KEY);");
                break;
            case View:
                sql.Append("CREATE VIEW ").Append(Qualified(name)).Append(On("schemaBinding") ? " WITH SCHEMABINDING" : string.Empty).Append(" AS\n")
                    .Append(V("query").TrimEnd(';')).Append(On("checkOption") ? "\nWITH CHECK OPTION" : string.Empty).Append(';');
                break;
            case Procedure:
                sql.Append("CREATE PROCEDURE ").Append(Qualified(name)).Append(V("arguments").Length > 0 ? " " + V("arguments") : string.Empty)
                    .Append(ExecuteAsClause(V("security"))).Append("\nAS\n").Append(V("body"));
                break;
            case Function:
                sql.Append("CREATE FUNCTION ").Append(Qualified(name)).Append(" (").Append(V("arguments")).Append(")\nRETURNS ").Append(V("returns"))
                    .Append(ExecuteAsClause(V("security"))).Append("\nAS\n").Append(V("body"));
                break;
            case Trigger:
                sql.Append("CREATE TRIGGER ").Append(Qualified(name)).Append(" ON ").Append(Qualified(form.Context!.Name)).Append('\n').Append(V("timing")).Append(' ').Append(V("event"))
                    .Append("\nAS\n").Append(V("body"));
                break;
            case Index:
                IndexSql(sql, form, name, Qualified(form.Context!.Name), V, On("online"));
                break;
            case Sequence:
                sql.Append("CREATE SEQUENCE ").Append(Qualified(name));
                AppendIf(sql, V("start"), " START WITH ");
                AppendIf(sql, V("increment"), " INCREMENT BY ");
                AppendIf(sql, V("minValue"), " MINVALUE ");
                AppendIf(sql, V("maxValue"), " MAXVALUE ");
                AppendIf(sql, V("cache"), " CACHE ");
                sql.Append(On("cycle") ? " CYCLE;" : " NO CYCLE;");
                break;
            default:
                sql.Append("CREATE SYNONYM ").Append(Qualified(name)).Append(" FOR ").Append(V("synonymFor")).Append(';');
                break;
        }

        return sql.ToString();
    }

    private static string ExecuteAsClause(string security) => security is "CALLER" or "" ? string.Empty : "\nWITH EXECUTE AS " + security;

    private static void AppendIf(StringBuilder sql, string value, string prefix)
    {
        if (value.Length > 0)
        {
            sql.Append(prefix).Append(value);
        }
    }

    private static void DatabaseSql(StringBuilder sql, DbObject? target, string name, string collation)
    {
        if (target is null)
        {
            sql.Append("CREATE DATABASE ").Append(D.Quote(name));
            AppendIf(sql, collation, " COLLATE ");
            sql.Append(';');
            return;
        }

        var current = D.Quote(target.Name);
        if (collation.Length > 0 && collation != target.Properties.GetValueOrDefault("collation"))
        {
            sql.Append("ALTER DATABASE ").Append(current).Append(" COLLATE ").Append(collation).Append(";\n");
        }

        if (target.Name != name)
        {
            sql.Append("ALTER DATABASE ").Append(current).Append(" MODIFY NAME = ").Append(D.Quote(name)).Append(";\n");
        }
    }

    /// <summary>A new schema; or a schema's new owner, and (SQL Server cannot rename a schema) a new schema its objects move to.</summary>
    private static void SchemaSql(StringBuilder sql, DbObject? target, string name, string owner)
    {
        var authorization = owner.Length > 0 ? " AUTHORIZATION " + D.Quote(owner) : string.Empty;
        if (target is null || target.Name != name)
        {
            sql.Append("CREATE SCHEMA ").Append(D.Quote(name)).Append(authorization).Append(";\n");
        }

        if (target is null)
        {
            return;
        }

        if (target.Name == name)
        {
            sql.Append(owner.Length > 0 && owner != target.Owner ? $"ALTER AUTHORIZATION ON SCHEMA::{D.Quote(name)} TO {D.Quote(owner)};\n" : string.Empty);
            return;
        }

        sql.Append("GO\n");
        foreach (var item in target.Children.Where(c => c.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.Procedure or ObjectKind.Function or ObjectKind.Sequence or ObjectKind.Synonym))
        {
            sql.Append("ALTER SCHEMA ").Append(D.Quote(name)).Append(" TRANSFER ").Append(D.Qualify(target.Name, item.Name)).Append(";\n");
        }

        sql.Append("DROP SCHEMA ").Append(D.Quote(target.Name)).Append(";\n");
    }

    private static void IndexSql(StringBuilder sql, DesignForm form, string name, string table, Func<string, string> v, bool online)
    {
        if (form.Target is { } old)
        {
            sql.Append("DROP INDEX ").Append(D.QuoteIfNeeded(old.Name)).Append(" ON ").Append(table).Append(";\n");
        }

        var kind = v("indexKind");
        sql.Append("CREATE ").Append(kind).Append(" INDEX ").Append(D.QuoteIfNeeded(name)).Append(" ON ").Append(table);
        if (kind != "CLUSTERED COLUMNSTORE")
        {
            sql.Append(" (").Append(v("indexColumns")).Append(')');
        }

        var visible = form.Fields.Where(f => f.IsVisible(new Dictionary<string, string> { ["indexKind"] = kind })).Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        AppendIf(sql, visible.Contains("include") && v("include").Length > 0 ? $"({v("include")})" : string.Empty, " INCLUDE ");
        AppendIf(sql, visible.Contains("condition") ? v("condition") : string.Empty, " WHERE ");
        sql.Append(online ? " WITH (ONLINE = ON);" : ";");
    }

    public IReadOnlyList<DesignAction> Actions(DbObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var name = target.Kind is ObjectKind.Database or ObjectKind.Schema ? D.Quote(target.Name) : SqlServerSession.QualifiedName(target);
        var actions = new List<DesignAction>();
        switch (target.Kind)
        {
            case ObjectKind.Table:
                actions.Add(new("rebuild", $"ALTER INDEX ALL ON {name} REBUILD;"));
                actions.Add(new("reorganize", $"ALTER INDEX ALL ON {name} REORGANIZE;"));
                actions.Add(new("updateStatistics", $"UPDATE STATISTICS {name};"));
                actions.Add(new("check", $"DBCC CHECKTABLE ({D.StringLiteral(name)});"));
                actions.Add(new("truncate", $"TRUNCATE TABLE {name};") { Destructive = true });
                break;
            case ObjectKind.Index when target.Parent is { } table && target.Index is { IsPrimary: false }:
                var on = $"{D.QuoteIfNeeded(target.Name)} ON {SqlServerSession.QualifiedName(table)}";
                actions.Add(new("rebuild", $"ALTER INDEX {on} REBUILD;"));
                actions.Add(new("reorganize", $"ALTER INDEX {on} REORGANIZE;"));
                actions.Add(target.Properties.ContainsKey("disabled") ? new("enable", $"ALTER INDEX {on} REBUILD;") : new("disable", $"ALTER INDEX {on} DISABLE;"));
                actions.Add(new("drop", $"DROP INDEX {on};") { Destructive = true });
                break;
            case ObjectKind.Trigger when target.Parent is { } table:
                var trigger = $"TRIGGER {name} ON {SqlServerSession.QualifiedName(table)}";
                actions.Add(target.Properties.ContainsKey("disabled") ? new("enable", $"ENABLE {trigger};") : new("disable", $"DISABLE {trigger};"));
                break;
            case ObjectKind.Database:
                actions.Add(new("check", $"DBCC CHECKDB ({D.StringLiteral(target.Name)});"));
                break;
        }

        if (DropWords.TryGetValue(target.Kind, out var word))
        {
            actions.Add(new("drop", $"DROP {word} {name};") { Destructive = true });
        }

        return actions;
    }

    private static readonly Dictionary<ObjectKind, string> DropWords = new()
    {
        [ObjectKind.Database] = "DATABASE",
        [ObjectKind.Schema] = "SCHEMA",
        [ObjectKind.Table] = "TABLE",
        [ObjectKind.View] = "VIEW",
        [ObjectKind.Procedure] = "PROCEDURE",
        [ObjectKind.Function] = "FUNCTION",
        [ObjectKind.Trigger] = "TRIGGER",
        [ObjectKind.Sequence] = "SEQUENCE",
        [ObjectKind.Synonym] = "SYNONYM",
        [ObjectKind.Type] = "TYPE",
    };

    public IReadOnlyList<DesignAction> Templates(DbObject? context)
    {
        var schema = D.QuoteIfNeeded(context?.Kind == ObjectKind.Schema ? context.Name : context?.Ancestor(ObjectKind.Schema)?.Name ?? "dbo");
        var table = context?.Kind is ObjectKind.Table or ObjectKind.View ? $"{schema}.{D.QuoteIfNeeded(context.Name)}" : $"{schema}.table_name";
        return
        [
            new("table", $"CREATE TABLE {schema}.table_name (\n    id int IDENTITY(1, 1) NOT NULL PRIMARY KEY,\n    name nvarchar(100) NOT NULL,\n    created_at datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME()\n);\n"),
            new("view", $"CREATE OR ALTER VIEW {schema}.view_name AS\nSELECT *\nFROM {table};\nGO\n"),
            new("index", $"CREATE NONCLUSTERED INDEX index_name ON {table} (column_name) INCLUDE (other_column);\n"),
            new("procedure", $"CREATE OR ALTER PROCEDURE {schema}.procedure_name @id int\nAS\nBEGIN\n    SET NOCOUNT ON;\n    SELECT @id AS id;\nEND;\nGO\n"),
            new("function", $"CREATE OR ALTER FUNCTION {schema}.function_name (@value int)\nRETURNS int\nAS\nBEGIN\n    RETURN @value * 2;\nEND;\nGO\n"),
            new("trigger", $"CREATE OR ALTER TRIGGER {schema}.trigger_name ON {table}\nAFTER INSERT, UPDATE\nAS\nBEGIN\n    SET NOCOUNT ON;\nEND;\nGO\n"),
            new("sequence", $"CREATE SEQUENCE {schema}.sequence_name AS bigint START WITH 1 INCREMENT BY 1;\n"),
            new("type", $"CREATE TYPE {schema}.type_name AS TABLE (id int NOT NULL PRIMARY KEY);\n"),
            new("schema", "CREATE SCHEMA schema_name AUTHORIZATION dbo;\n"),
            new("database", "CREATE DATABASE database_name COLLATE Latin1_General_100_CI_AS_SC_UTF8;\n"),
            new("user", "CREATE LOGIN login_name WITH PASSWORD = N'change me';\nCREATE USER user_name FOR LOGIN login_name;\n"),
        ];
    }
}
