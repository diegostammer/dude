using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Metadata;
using Dude.Tools.Export;

namespace Dude.App.ViewModels;

/// <summary>How generated DDL is laid out in files.</summary>
public enum DdlLayout
{
    /// <summary>Everything in one file.</summary>
    OneFile,

    /// <summary>One file per object ("schema.name.sql").</summary>
    FilePerObject,

    /// <summary>One file per object, numbered in dependency order ("001_schema.name.sql").</summary>
    Numbered,

    /// <summary>Folders by schema and object kind ("schema/Table/name.sql").</summary>
    Folders,
}

/// <summary>What the DDL generator adds to or leaves out of each object's DDL.</summary>
public sealed record DdlOptions(bool Drop, bool Comments, bool Owners, bool Dependents, bool IfNotExists);

/// <summary>One object's DDL as generated.</summary>
public sealed record GeneratedDdl(DbObject Model, string Sql)
{
    public string Schema => Model.Ancestor(ObjectKind.Schema)?.Name ?? string.Empty;

    public string FileName => (Schema.Length == 0 ? string.Empty : Schema + ".") + Model.Name + ".sql";
}

/// <summary>Turns objects' DDL into a script: options applied, dependency order, file layouts.</summary>
public static partial class DdlScript
{
    /// <summary>The order objects are created in: schemas and types first, tables before views, routines last.</summary>
    private static readonly ObjectKind[] KindOrder =
    [
        ObjectKind.Schema, ObjectKind.Extension, ObjectKind.Type, ObjectKind.Domain, ObjectKind.Sequence, ObjectKind.Table, ObjectKind.ForeignTable,
        ObjectKind.View, ObjectKind.MaterializedView, ObjectKind.Function, ObjectKind.Procedure, ObjectKind.Aggregate,
    ];

    private static int Rank(DbObject model) => Array.IndexOf(KindOrder, model.Kind) is var i and >= 0 ? i : KindOrder.Length;

    [GeneratedRegex(@"^(COMMENT ON )", RegexOptions.Multiline)]
    private static partial Regex CommentLine();

    [GeneratedRegex(@"^(ALTER .* OWNER TO |GRANT |REVOKE )", RegexOptions.Multiline)]
    private static partial Regex OwnerLine();

    [GeneratedRegex(@"^(CREATE (UNIQUE )?INDEX |CREATE (CONSTRAINT )?TRIGGER )", RegexOptions.Multiline)]
    private static partial Regex DependentLine();

    [GeneratedRegex(@"^CREATE (TABLE|SCHEMA|SEQUENCE|MATERIALIZED VIEW|UNIQUE INDEX|INDEX|FOREIGN TABLE) (?!IF NOT EXISTS )", RegexOptions.Multiline)]
    private static partial Regex Creatable();

    /// <summary>Removes the statements (one per line, as PostgreSQL writes them) that start like <paramref name="start"/>.</summary>
    private static string Without(string sql, Regex start) =>
        string.Join('\n', sql.Split('\n').Where(line => !start.IsMatch(line)));

    [GeneratedRegex(@" DEFINER=(`[^`]*`|'[^']*'|\S+)@(`[^`]*`|'[^']*'|\S+)")]
    private static partial Regex Definer();

    [GeneratedRegex(@"^CREATE (DEFINER=\S+ )?TRIGGER ", RegexOptions.Multiline)]
    private static partial Regex MySqlTrigger();

    [GeneratedRegex(@"^CREATE (TABLE|DATABASE|SEQUENCE) (?!IF NOT EXISTS )", RegexOptions.Multiline)]
    private static partial Regex MySqlCreatable();

    /// <summary>Kinds the MySQL DDL generator drops before creating them.</summary>
    private static readonly HashSet<ObjectKind> MySqlDroppable =
        [ObjectKind.Table, ObjectKind.View, ObjectKind.Sequence, ObjectKind.Schema, ObjectKind.Function, ObjectKind.Procedure, ObjectKind.Job];

    /// <summary>
    /// MySQL's DDL with the options: comments are COMMENT clauses, owners are DEFINER clauses, dependents are the
    /// table's triggers (its indexes are part of CREATE TABLE).
    /// </summary>
    private static string ApplyMySql(DbObject model, string sql, DdlOptions options, SqlDialect dialect)
    {
        sql = options.Comments ? sql : string.Join('\n', sql.Split('\n').Select(line => ObjectSql.WithoutComment(line, "=")));
        sql = options.Owners ? sql : Definer().Replace(sql, string.Empty);
        sql = options.Dependents || MySqlTrigger().Match(sql) is not { Success: true, Index: > 0 } trigger ? sql : sql[..trigger.Index];
        sql = options.IfNotExists ? MySqlCreatable().Replace(sql, m => m.Value + "IF NOT EXISTS ") : sql;
        sql = sql.Trim() + "\n";
        return options.Drop && MySqlDroppable.Contains(model.Kind)
            ? $"DROP {ObjectSql.MySqlKeyword(model.Kind)} IF EXISTS {ObjectSql.Name(model, dialect)};\n" + sql
            : sql;
    }

    /// <summary>Applies the options to an object's DDL: drop first, then the CREATE with or without what follows it.</summary>
    public static string Apply(DbObject model, string ddl, DdlOptions options, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(ddl);
        ArgumentNullException.ThrowIfNull(options);
        if (ObjectSql.IsMySql(dialect))
        {
            return ApplyMySql(model, ddl.Replace("\r\n", "\n", StringComparison.Ordinal), options, dialect);
        }

        var sql = ddl.Replace("\r\n", "\n", StringComparison.Ordinal);
        sql = options.Comments ? sql : Without(sql, CommentLine());
        sql = options.Owners ? sql : Without(sql, OwnerLine());
        sql = options.Dependents ? sql : Without(sql, DependentLine());
        sql = options.IfNotExists ? Creatable().Replace(sql, m => m.Value + "IF NOT EXISTS ") : sql;
        sql = sql.Trim() + "\n";
        return options.Drop && ObjectSql.Keyword(model.Kind) is { } keyword
            ? $"DROP {keyword} IF EXISTS {ObjectSql.Name(model, dialect)}{(model.Kind == ObjectKind.Schema ? " CASCADE" : string.Empty)};\n" + sql
            : sql;
    }

    /// <summary>
    /// Objects in the order they can be created: by kind, and tables after the tables their foreign keys refer to
    /// (a cycle keeps the remaining tables in name order).
    /// </summary>
    public static IReadOnlyList<GeneratedDdl> Ordered(IEnumerable<GeneratedDdl> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var list = items.OrderBy(i => Rank(i.Model)).ThenBy(i => i.Schema, StringComparer.Ordinal).ThenBy(i => i.Model.Name, StringComparer.Ordinal).ToList();
        var tables = list.Where(i => i.Model.Kind == ObjectKind.Table).ToList();
        var placed = new List<GeneratedDdl>();
        var pending = new List<GeneratedDdl>(tables);
        while (pending.Count > 0)
        {
            var ready = pending.FirstOrDefault(t => References(t).All(r => r == (t.Schema, t.Model.Name) || !pending.Any(p => (p.Schema, p.Model.Name) == r))) ?? pending[0];
            placed.Add(ready);
            pending.Remove(ready);
        }

        var start = list.FindIndex(i => i.Model.Kind == ObjectKind.Table);
        if (start >= 0)
        {
            list.RemoveAll(i => i.Model.Kind == ObjectKind.Table);
            list.InsertRange(start, placed);
        }

        return list;
    }

    private static IEnumerable<(string Schema, string Name)> References(GeneratedDdl table) =>
        table.Model.ChildrenOf(ObjectKind.ForeignKey).Select(k => k.Key).OfType<KeyDetails>()
            .Where(k => k.ReferencedTable is not null).Select(k => (k.ReferencedSchema ?? table.Schema, k.ReferencedTable!));

    /// <summary>All the DDL as one script.</summary>
    public static string Script(IEnumerable<GeneratedDdl> items) => string.Join("\n", Ordered(items).Select(i => i.Sql));

    /// <summary>The files a layout writes: relative path and content.</summary>
    public static IReadOnlyList<(string Path, string Content)> Files(IEnumerable<GeneratedDdl> items, DdlLayout layout, string oneFileName)
    {
        var ordered = Ordered(items);
        return layout switch
        {
            DdlLayout.FilePerObject => [.. ordered.Select(i => (i.FileName, i.Sql))],
            DdlLayout.Numbered => [.. ordered.Select((i, n) => ((n + 1).ToString("000", CultureInfo.InvariantCulture) + "_" + i.FileName, i.Sql))],
            DdlLayout.Folders => [.. ordered.Select(i => (System.IO.Path.Combine(i.Schema.Length == 0 ? "_" : i.Schema, i.Model.Kind.ToString(), i.Model.Name + ".sql"), i.Sql))],
            _ => [(oneFileName, Script(ordered))],
        };
    }

    /// <summary>A file name with no characters a file system refuses.</summary>
    internal static string Safe(string name) => string.Concat(name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}

/// <summary>An object offered to the generator, checked when it is included.</summary>
public sealed partial class DdlItem(ObjectNode node) : ObservableObject
{
    public ObjectNode Node { get; } = node;

    public string Title => $"{Node.Model.Kind}  {string.Join('.', Node.Model.Path.Skip(1))}";

    [ObservableProperty]
    public partial bool IsIncluded { get; set; } = true;
}

/// <summary>
/// The DDL generator: the DDL of several objects (or all objects of a schema) with options, in dependency order, sent
/// to a console, the clipboard, a file, or written to a folder in a file layout — optionally with each table's data
/// in an export format (the schema export).
/// </summary>
public sealed partial class DdlGeneratorViewModel : DudeDocument
{
    public const string KindName = "ddlgen";

    private readonly AppServices _services;
    private readonly Func<ObjectNode, Task<string?>> _ddl;
    private readonly Dictionary<ObjectNode, string> _cache = [];

    public DdlGeneratorViewModel(AppServices services, DataSource source, string title, IReadOnlyList<ObjectNode> objects, Func<ObjectNode, Task<string?>> ddl, bool withData = false)
        : base(KindName, $"{KindName}:{Guid.NewGuid():N}", title, "DdlGen.Title")
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(objects);
        _services = services;
        _ddl = ddl;
        Source = source;
        IncludeData = withData;
        foreach (var item in objects.Select(o => new DdlItem(o)))
        {
            item.PropertyChanged += (_, _) => _ = GenerateAsync();
            Items.Add(item);
        }

        _ = GenerateAsync();
    }

    /// <summary>Each generator is a tab of its own (one per selection it was opened for).</summary>
    public override string ObjectKey => Id!;

    public DataSource Source { get; }

    public ObservableCollection<DdlItem> Items { get; } = [];

    public static IReadOnlyList<DdlLayout> Layouts { get; } = Enum.GetValues<DdlLayout>();

    public static IReadOnlyList<ExportFormat> DataFormats { get; } = Enum.GetValues<ExportFormat>();

    [ObservableProperty]
    public partial bool Drop { get; set; }

    [ObservableProperty]
    public partial bool Comments { get; set; } = true;

    [ObservableProperty]
    public partial bool Owners { get; set; } = true;

    [ObservableProperty]
    public partial bool Dependents { get; set; } = true;

    [ObservableProperty]
    public partial bool IfNotExists { get; set; }

    [ObservableProperty]
    public partial DdlLayout Layout { get; set; }

    /// <summary>Write the DDL when writing to a folder (the schema export can leave it out and write data only).</summary>
    [ObservableProperty]
    public partial bool IncludeDdl { get; set; } = true;

    /// <summary>Write each table's rows when writing to a folder.</summary>
    [ObservableProperty]
    public partial bool IncludeData { get; set; }

    [ObservableProperty]
    public partial ExportFormat DataFormat { get; set; } = ExportFormat.SqlInsert;

    [ObservableProperty]
    public partial string Sql { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Status { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsWriting { get; private set; }

    public bool IsIdle => !IsWriting;

    public Action<DataSource, string>? OpenConsole { get; set; }

    public Func<DataSource, string, bool>? InsertIntoConsole { get; set; }

    public Action<string>? Copy { get; set; }

    public Func<FileRequest, Task<string?>>? PickFile { get; set; }

    public Func<string, Task<string?>>? PickFolder { get; set; }

    private DdlOptions Options => new(Drop, Comments, Owners, Dependents, IfNotExists);

    partial void OnDropChanged(bool value) => _ = GenerateAsync();

    partial void OnCommentsChanged(bool value) => _ = GenerateAsync();

    partial void OnOwnersChanged(bool value) => _ = GenerateAsync();

    partial void OnDependentsChanged(bool value) => _ = GenerateAsync();

    partial void OnIfNotExistsChanged(bool value) => _ = GenerateAsync();

    private SqlDialect Dialect => _services.Drivers.Get(Source.DriverId).Dialect;

    /// <summary>The included objects' DDL with the options applied (each read from the server once).</summary>
    internal async Task<IReadOnlyList<GeneratedDdl>> DdlAsync()
    {
        var result = new List<GeneratedDdl>();
        foreach (var item in Items.Where(i => i.IsIncluded).ToList())
        {
            if (!_cache.TryGetValue(item.Node, out var ddl))
            {
                ddl = await _ddl(item.Node).ConfigureAwait(true) ?? string.Empty;
                _cache[item.Node] = ddl;
            }

            result.Add(new GeneratedDdl(item.Node.Model, DdlScript.Apply(item.Node.Model, ddl, Options, Dialect)));
        }

        return result;
    }

    /// <summary>Builds the script shown (and sent) from the included objects.</summary>
    [RelayCommand]
    public async Task GenerateAsync() => Sql = DdlScript.Script(await DdlAsync().ConfigureAwait(true));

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
        if (PickFile is not null && await PickFile(new FileRequest(Loc.Instance["Generate.ToFile"], true, DdlScript.Safe(string.Concat(Title)) + ".sql")).ConfigureAwait(true) is { } path)
        {
            await File.WriteAllTextAsync(path, Sql).ConfigureAwait(true);
            Status = Loc.Instance.Format("Generate.Saved", path);
        }
    }

    /// <summary>Writes the DDL in the chosen layout, and each included table's rows in the chosen format, into a folder.</summary>
    [RelayCommand]
    public async Task ToFolder()
    {
        if (PickFolder is null || await PickFolder(Loc.Instance["DdlGen.ToFolder"]).ConfigureAwait(true) is not { } folder)
        {
            return;
        }

        IsWriting = true;
        try
        {
            var written = 0;
            if (IncludeDdl)
            {
                foreach (var (path, content) in DdlScript.Files(await DdlAsync().ConfigureAwait(true), Layout, DdlScript.Safe(string.Concat(Title)) + ".sql"))
                {
                    var full = Path.Combine(folder, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    await File.WriteAllTextAsync(full, content).ConfigureAwait(true);
                    written++;
                }
            }

            if (IncludeData)
            {
                written += await WriteDataAsync(Path.Combine(folder, "data")).ConfigureAwait(true);
            }

            Status = Loc.Instance.Format("DdlGen.Written", written, folder);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = e.Message;
        }
        finally
        {
            IsWriting = false;
        }
    }

    /// <summary>Every included table's rows, one file each, through the export engine.</summary>
    private async Task<int> WriteDataAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        var dialect = Dialect;
        var count = 0;
        foreach (var node in Items.Where(i => i.IsIncluded && i.Node.Model.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.MaterializedView).Select(i => i.Node))
        {
            var columns = node.Model.ChildrenOf(ObjectKind.Column).Where(c => !c.Properties.ContainsKey(VirtualObjects.Marker)).OrderBy(c => c.Column?.Position)
                .Select((c, i) => new Sdk.Sessions.ColumnInfo { Ordinal = i, Name = c.Name, TypeName = c.Column?.DataType ?? string.Empty }).ToList();
            var name = ObjectSql.Name(node.Model, dialect);
            var select = $"SELECT {dialect.ColumnList(columns.Select(c => c.Name))} FROM {name}";
            var options = new ExportOptions { Format = DataFormat, TableName = name, Header = true };
            var path = Path.Combine(folder, DdlScript.Safe(string.Join('.', node.Model.Path.Skip(1))) + ExportSettings.Extension(DataFormat));
            await using var file = File.Create(path);
            await RowExporter.WriteAsync(file, columns, TableRows.ReadAsync(_services, node.EffectiveSource, select, null, CancellationToken.None), options, dialect).ConfigureAwait(true);
            count++;
        }

        return count;
    }
}
