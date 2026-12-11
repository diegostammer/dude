using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>The statements that can be generated for an object.</summary>
public enum GeneratedStatement
{
    Ddl,
    Select,
    Insert,
    Update,
    Delete,
    Call,

    /// <summary>The rows matching a key, then the rows of every table that refers to them (and to those, in turn).</summary>
    SelectWithReferences,

    /// <summary>Deletes the rows matching a key after the rows that refer to them, deepest first.</summary>
    DeleteWithReferences,

    /// <summary>The module's DDL as ALTER (SQL Server's views, routines and triggers).</summary>
    Alter,

    /// <summary>DROP of the object (SQL Server).</summary>
    Drop,

    /// <summary>DROP, then the object's DDL in a batch of its own (SQL Server).</summary>
    DropAndCreate,
}

/// <summary>Writes SELECT, INSERT, UPDATE, DELETE and CALL statements for an object, with :name placeholders for the values.</summary>
public static class SqlGenerator
{
    private static readonly HashSet<ObjectKind> Writable = [ObjectKind.Table, ObjectKind.ForeignTable];

    private static readonly HashSet<ObjectKind> Readable = [ObjectKind.Table, ObjectKind.ForeignTable, ObjectKind.View, ObjectKind.MaterializedView];

    /// <summary>
    /// What can be generated for an object: always its DDL, then what fits its kind; on SQL Server also ALTER for
    /// modules, DROP and DROP and CREATE.
    /// </summary>
    public static IReadOnlyList<GeneratedStatement> KindsFor(DbObject model, SqlDialect? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        List<GeneratedStatement> kinds = [GeneratedStatement.Ddl];
        if (Readable.Contains(model.Kind))
        {
            kinds.Add(GeneratedStatement.Select);
        }

        if (Writable.Contains(model.Kind))
        {
            kinds.AddRange([GeneratedStatement.Insert, GeneratedStatement.Update, GeneratedStatement.Delete, GeneratedStatement.SelectWithReferences, GeneratedStatement.DeleteWithReferences]);
        }

        if (model.Kind is ObjectKind.Function or ObjectKind.Procedure)
        {
            kinds.Add(GeneratedStatement.Call);
        }

        if (ObjectSql.IsSqlServer(dialect))
        {
            if (model.Kind is ObjectKind.View or ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Trigger)
            {
                kinds.Add(GeneratedStatement.Alter);
            }

            if (ObjectSql.CanDrop(model, dialect))
            {
                kinds.AddRange([GeneratedStatement.Drop, GeneratedStatement.DropAndCreate]);
            }
        }

        return kinds;
    }

    private static List<string> Columns(DbObject model) =>
        [.. model.ChildrenOf(ObjectKind.Column).Where(c => !c.Properties.ContainsKey(VirtualObjects.Marker)).Select(c => c.Name)];

    /// <summary>The columns an INSERT or UPDATE sets: on SQL Server, not identity, computed or rowversion columns (the server fills them).</summary>
    private static List<string> SettableColumns(DbObject model, SqlDialect dialect) => ObjectSql.IsSqlServer(dialect)
        ? [.. model.ChildrenOf(ObjectKind.Column).Where(c => !c.Properties.ContainsKey(VirtualObjects.Marker)
            && c.Column is not ({ IsIdentity: true } or { IsGenerated: true } or { DataType: "timestamp" or "rowversion" })).Select(c => c.Name)]
        : Columns(model);

    /// <summary>The module's DDL with its first CREATE turned into ALTER (comments before it kept).</summary>
    public static string AlterOf(string ddl)
    {
        ArgumentNullException.ThrowIfNull(ddl);
        var match = System.Text.RegularExpressions.Regex.Match(ddl, @"\bCREATE(\s+OR\s+ALTER)?\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? ddl[..match.Index] + "ALTER" + ddl[(match.Index + match.Length)..] : ddl;
    }

    /// <summary>The key columns rows are found by: the primary key's, or every column when there is none.</summary>
    private static IReadOnlyList<string> KeyColumns(DbObject model) =>
        model.ChildrenOf(ObjectKind.PrimaryKey).FirstOrDefault()?.Key?.Columns is { Count: > 0 } key ? key : Columns(model);

    private static string Placeholder(string column) => ":" + new string([.. column.Where(c => char.IsLetterOrDigit(c) || c == '_').DefaultIfEmpty('v')]);

    /// <summary>The name in a routine's argument ("IN amount int", "b text"): the first word after the parameter mode.</summary>
    private static string ArgumentName(string argument)
    {
        var words = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 1 && words[0].ToUpperInvariant() is "IN" or "OUT" or "INOUT" or "VARIADIC" ? words[1] : words[0];
    }

    /// <summary>A routine's argument list split at the commas outside parentheses (numeric(9, 2) stays one type).</summary>
    internal static List<string> SplitArguments(string arguments)
    {
        var result = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i <= arguments.Length; i++)
        {
            if (i == arguments.Length || (arguments[i] == ',' && depth == 0))
            {
                var argument = arguments[start..i].Trim();
                if (argument.Length > 0)
                {
                    result.Add(argument);
                }

                start = i + 1;
            }
            else if (arguments[i] == '(')
            {
                depth++;
            }
            else if (arguments[i] == ')')
            {
                depth--;
            }
        }

        return result;
    }

    /// <summary>A routine's argument: its placeholder; on SQL Server a procedure's names its parameter (@n = :n).</summary>
    private static string Argument(string name, DbObject routine, SqlDialect dialect) =>
        routine.Kind == ObjectKind.Procedure && ObjectSql.IsSqlServer(dialect) && name.StartsWith('@') ? $"{name} = {Placeholder(name)}" : Placeholder(name);

    /// <summary>How deep references are followed (a table referring to a table referring to …).</summary>
    public const int ReferenceDepth = 8;

    /// <summary>
    /// The table with its condition, then each table whose foreign key refers to it with a condition that picks the
    /// referring rows ("fk IN (SELECT key FROM parent WHERE …)"), depth first; a table already on the path (a cycle or a
    /// self-reference) is not followed again.
    /// </summary>
    private static List<(DbObject Table, string Condition)> References(DbObject table, string condition, SqlDialect dialect)
    {
        var root = table;
        while (root.Parent is { } parent)
        {
            root = parent;
        }

        var keys = root.Descendants().Where(o => o.Kind == ObjectKind.ForeignKey && o.Key?.ReferencedTable is not null).ToList(); // below the root, every object has its parent
        string Tuple(IReadOnlyList<string> columns) => columns.Count == 1 ? dialect.QuoteIfNeeded(columns[0]) : $"({string.Join(", ", columns.Select(dialect.QuoteIfNeeded))})";
        var result = new List<(DbObject, string)>();
        void Follow(DbObject parent, string where, List<DbObject> path)
        {
            result.Add((parent, where));
            if (path.Count > ReferenceDepth)
            {
                return;
            }

            foreach (var key in keys.Where(k => k.Key!.ReferencedTable == parent.Name && (k.Key.ReferencedSchema ?? k.SchemaName) == parent.SchemaName && !path.Contains(k.Parent!)))
            {
                var child = key.Parent!;
                Follow(child, $"{Tuple(key.Key!.Columns)} IN (SELECT {string.Join(", ", key.Key.ReferencedColumns.Select(dialect.QuoteIfNeeded))} FROM {ObjectSql.Name(parent, dialect)} WHERE {where})", [.. path, child]);
            }
        }

        Follow(table, condition, [table]);
        return result;
    }

    /// <summary>The statement of a kind (other than DDL, which the server writes).</summary>
    public static string Statement(GeneratedStatement kind, DbObject model, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(dialect);
        var name = ObjectSql.Name(model, dialect);
        var columns = kind is GeneratedStatement.Insert or GeneratedStatement.Update ? SettableColumns(model, dialect) : Columns(model);
        string Quoted(string c) => dialect.QuoteIfNeeded(c);
        string Where() => string.Join(" AND ", KeyColumns(model).Select(c => $"{Quoted(c)} = {Placeholder(c)}"));
        return kind switch
        {
            GeneratedStatement.Select => $"SELECT {(columns.Count == 0 ? "*" : string.Join(", ", columns.Select(Quoted)))}\nFROM {name};",
            GeneratedStatement.Insert => $"INSERT INTO {name} ({string.Join(", ", columns.Select(Quoted))})\nVALUES ({string.Join(", ", columns.Select(Placeholder))});",
            GeneratedStatement.Update => $"UPDATE {name}\nSET {string.Join(", ", columns.Except(KeyColumns(model)).DefaultIfEmpty(columns.FirstOrDefault() ?? "x").Select(c => $"{Quoted(c)} = {Placeholder(c)}"))}\nWHERE {Where()};",
            GeneratedStatement.Delete => $"DELETE FROM {name}\nWHERE {Where()};",
            GeneratedStatement.SelectWithReferences => string.Join("\n", References(model, Where(), dialect).Select(r => $"SELECT *\nFROM {ObjectSql.Name(r.Table, dialect)}\nWHERE {r.Condition};")),
            GeneratedStatement.DeleteWithReferences => string.Join("\n", Enumerable.Reverse(References(model, Where(), dialect)).Select(r => $"DELETE FROM {ObjectSql.Name(r.Table, dialect)}\nWHERE {r.Condition};")),
            GeneratedStatement.Drop => ObjectSql.Drop(model, dialect),
            GeneratedStatement.Call => ObjectSql.Call(model, string.Join(", ", SplitArguments(model.Routine?.Arguments ?? string.Empty)
                .Select(a => Argument(ArgumentName(a), model, dialect))), dialect),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "The DDL comes from the server."),
        };
    }
}

/// <summary>One statement kind offered in the generator (a procedure's call is EXECUTE on SQL Server).</summary>
public sealed record StatementChoice(GeneratedStatement Kind, bool SqlServer = false)
{
    public string Title => Loc.Instance[Kind == GeneratedStatement.Call && SqlServer ? "Generate.Execute" : "Generate." + Kind];

    public override string ToString() => Title;
}

/// <summary>
/// "Generate SQL": a statement for an object (DDL, SELECT, INSERT, UPDATE, DELETE, CALL) shown, then sent to a new
/// console, into the current console of the data source at its caret, to the clipboard or to a file.
/// </summary>
public sealed partial class GenerateSqlViewModel : DudeDocument
{
    public const string KindName = "generate";

    private readonly DbObject _model;
    private readonly SqlDialect _dialect;
    private readonly Func<Task<string?>> _ddl;

    public GenerateSqlViewModel(DataSource source, DbObject model, SqlDialect dialect, Func<Task<string?>> ddl)
        : base(KindName, $"{KindName}:{Guid.NewGuid():N}", Loc.Instance.Format("Generate.Title", model?.Name), "Generate.Title")
    {
        ArgumentNullException.ThrowIfNull(model);
        Source = source;
        _model = model;
        _dialect = dialect;
        _ddl = ddl;
        Kinds = [.. SqlGenerator.KindsFor(model, dialect).Select(k => new StatementChoice(k, ObjectSql.IsSqlServer(dialect)))];
        SelectedKind = Kinds.Count > 1 ? Kinds[1] : Kinds[0];
    }

    /// <summary>Each generator is a tab of its own (one per object it was opened for).</summary>
    public override string ObjectKey => Id!;

    public DataSource Source { get; }

    public IReadOnlyList<StatementChoice> Kinds { get; }

    [ObservableProperty]
    public partial StatementChoice SelectedKind { get; set; }

    [ObservableProperty]
    public partial string Sql { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Status { get; set; }

    /// <summary>Opens a new console of the data source with the text.</summary>
    public Action<DataSource, string>? OpenConsole { get; set; }

    /// <summary>Inserts the text at the caret of the data source's current console; false when it has none open.</summary>
    public Func<DataSource, string, bool>? InsertIntoConsole { get; set; }

    public Action<string>? Copy { get; set; }

    /// <summary>Asks for the file to write.</summary>
    public Func<FileRequest, Task<string?>>? PickFile { get; set; }

    partial void OnSelectedKindChanged(StatementChoice value) => _ = GenerateAsync(value.Kind);

    private async Task GenerateAsync(GeneratedStatement kind)
    {
        // Not a switch: the compiler's search through the three kinds leaves a branch for values past the last kind.
        Sql = kind == GeneratedStatement.Ddl
            ? await _ddl().ConfigureAwait(true) ?? string.Empty
            : kind == GeneratedStatement.Alter
            ? SqlGenerator.AlterOf(await _ddl().ConfigureAwait(true) ?? string.Empty)
            : kind == GeneratedStatement.DropAndCreate ? $"{SqlGenerator.Statement(GeneratedStatement.Drop, _model, _dialect)}\nGO\n{await _ddl().ConfigureAwait(true)}"
            : SqlGenerator.Statement(kind, _model, _dialect);
    }

    [RelayCommand]
    public void ToNewConsole() => OpenConsole?.Invoke(Source, Sql);

    [RelayCommand]
    public void ToCurrentConsole() =>
        Status = InsertIntoConsole?.Invoke(Source, Sql) == true ? Loc.Instance["Generate.Inserted"] : Loc.Instance["Generate.NoConsole"];

    [RelayCommand]
    public void ToClipboard()
    {
        Copy?.Invoke(Sql);
        Status = Loc.Instance["Generate.Copied"];
    }

    [RelayCommand]
    public async Task ToFile()
    {
        if (PickFile is not null && await PickFile(new FileRequest(Loc.Instance["Generate.ToFile"], true, _model.Name + ".sql")).ConfigureAwait(true) is { } path)
        {
            await File.WriteAllTextAsync(path, Sql + Environment.NewLine).ConfigureAwait(true);
            Status = Loc.Instance.Format("Generate.Saved", path);
        }
    }
}
