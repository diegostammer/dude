using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>An object offered to the scripting tab: included or not, shown or hidden by the search.</summary>
public sealed partial class MsScriptItem(ObjectNode node, bool included) : ObservableObject
{
    public ObjectNode Node { get; } = node;

    public string Schema => Node.Model.Ancestor(ObjectKind.Schema)?.Name ?? string.Empty;

    public string Name => Node.Model.Name;

    public string Title => $"{Node.Model.Kind} · {Schema}.{Name}";

    [ObservableProperty]
    public partial bool IsIncluded { get; set; } = included;

    [ObservableProperty]
    public partial bool IsShown { get; set; } = true;
}

/// <summary>
/// Generates scripts of a SQL Server database: the whole database or chosen objects (found by search), as CREATE,
/// DROP or DROP and CREATE, with schema and/or data, for a target server version, with or without indexes, triggers,
/// permissions and a USE statement — or SELECT, INSERT, UPDATE and DELETE statements of tables with quoting and
/// qualification options; sent to a console, the clipboard, one file, or one file per object in a chosen encoding.
/// </summary>
public sealed partial class MsScriptsViewModel : AdminDocument
{
    public const string KindName = "mssql-scripts";

    private readonly Func<ObjectNode, Task<string?>> _ddl;
    private readonly Dictionary<ObjectNode, string> _cache = [];
    private int _generation;

    /// <summary>One generation at a time on the tab's connection; a newer one replaces what an older one made.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MsScriptsViewModel(AppServices services, DataSource source, string database, IEnumerable<ObjectNode> objects, IEnumerable<ObjectNode> chosen, Func<ObjectNode, Task<string?>> ddl)
        : base(services, source, KindName, $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}", Loc.Instance.Format("MsScripts.Title", database))
    {
        ArgumentNullException.ThrowIfNull(objects);
        Database = database;
        _ddl = ddl;
        var picked = chosen.Select(c => c.Model).ToHashSet();
        foreach (var item in objects.Select(o => new MsScriptItem(o, picked.Count == 0 || picked.Contains(o.Model))))
        {
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MsScriptItem.IsIncluded))
                {
                    Regenerate();
                }
            };
            Items.Add(item);
        }
    }

    public override string ObjectKey => Id;

    public string Database { get; }

    public ObservableCollection<MsScriptItem> Items { get; } = [];

    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    /// <summary>CREATE (the objects' scripts) or a statement template for tables and views.</summary>
    public IReadOnlyList<string> Statements { get; } = ["CREATE", "SELECT", "INSERT", "UPDATE", "DELETE"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCreate))]
    public partial string Statement { get; set; } = "CREATE";

    public bool IsCreate => Statement == "CREATE";

    public IReadOnlyList<string> Contents { get; } = ["SCHEMA", "DATA", "SCHEMA AND DATA"];

    [ObservableProperty]
    public partial string Content { get; set; } = "SCHEMA";

    public IReadOnlyList<string> Actions { get; } = ["CREATE", "DROP", "DROP AND CREATE"];

    [ObservableProperty]
    public partial string Action { get; set; } = "CREATE";

    /// <summary>Server versions a script can be written for, newest first, with their major version.</summary>
    public static IReadOnlyList<Choice<int>> Versions { get; } =
    [
        new(17, "SQL Server 2025"), new(16, "SQL Server 2022"), new(15, "SQL Server 2019"), new(14, "SQL Server 2017"),
        new(13, "SQL Server 2016"), new(12, "SQL Server 2014"), new(11, "SQL Server 2012"),
    ];

    [ObservableProperty]
    public partial Choice<int> TargetVersion { get; set; } = Versions[1];

    [ObservableProperty]
    public partial bool UseDatabase { get; set; } = true;

    [ObservableProperty]
    public partial bool Indexes { get; set; } = true;

    [ObservableProperty]
    public partial bool Triggers { get; set; } = true;

    [ObservableProperty]
    public partial bool Permissions { get; set; }

    /// <summary>Brackets around every name, or only where a name needs them.</summary>
    [ObservableProperty]
    public partial bool QuoteAll { get; set; } = true;

    /// <summary>Names with their schema.</summary>
    [ObservableProperty]
    public partial bool Qualify { get; set; } = true;

    public IReadOnlyList<string> Encodings { get; } = ["UTF-8", "UTF-8 BOM", "UTF-16"];

    [ObservableProperty]
    public partial string FileEncoding { get; set; } = "UTF-8";

    [ObservableProperty]
    public partial string Script { get; private set; } = string.Empty;

    /// <summary>The script of each included object, in creation order (what one file per object writes).</summary>
    public IReadOnlyList<(MsScriptItem Item, string Script)> Parts { get; private set; } = [];

    public Action<DataSource, string>? OpenConsole { get; set; }

    public Action<string>? Copy { get; set; }

    public Func<FileRequest, Task<string?>>? PickFile { get; set; }

    public Func<string, Task<string?>>? PickFolder { get; set; }

    /// <summary>How many generations ended; a test waits for it to move.</summary>
    public int Generated { get; private set; }

    partial void OnSearchChanged(string value)
    {
        foreach (var item in Items)
        {
            item.IsShown = value.Trim().Length == 0 || item.Title.Contains(value.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    partial void OnStatementChanged(string value) => Regenerate();

    partial void OnContentChanged(string value) => Regenerate();

    partial void OnActionChanged(string value) => Regenerate();

    partial void OnTargetVersionChanged(Choice<int> value) => Regenerate();

    partial void OnUseDatabaseChanged(bool value) => Regenerate();

    partial void OnIndexesChanged(bool value) => Regenerate();

    partial void OnTriggersChanged(bool value) => Regenerate();

    partial void OnPermissionsChanged(bool value) => Regenerate();

    partial void OnQuoteAllChanged(bool value) => Regenerate();

    partial void OnQualifyChanged(bool value) => Regenerate();

    private void Regenerate() => _ = RefreshAsync();

    /// <summary>Ticks every object the search shows.</summary>
    [RelayCommand]
    public void IncludeShown() => SetShown(true);

    /// <summary>Unticks every object the search shows.</summary>
    [RelayCommand]
    public void ExcludeShown() => SetShown(false);

    private void SetShown(bool value)
    {
        foreach (var item in Items.Where(i => i.IsShown))
        {
            item.IsIncluded = value;
        }
    }

    protected override async Task LoadAsync()
    {
        var generation = ++_generation;
        await _gate.WaitAsync().ConfigureAwait(true);
        try
        {
            await GenerateAsync(generation).ConfigureAwait(true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task GenerateAsync(int generation)
    {
        if (generation != _generation)
        {
            return; // a newer generation is waiting
        }

        var parts = new List<(MsScriptItem Item, string Script)>();
        var included = Items.Where(i => i.IsIncluded).ToList();
        if (IsCreate)
        {
            var created = new List<GeneratedDdl>();
            foreach (var item in included)
            {
                var sql = Content == "DATA" ? string.Empty : await SchemaScriptAsync(item).ConfigureAwait(true);
                if (Content != "SCHEMA" && item.Node.Model.Kind == ObjectKind.Table)
                {
                    sql += await DataScriptAsync(item).ConfigureAwait(true);
                }

                created.Add(new GeneratedDdl(item.Node.Model, sql));
            }

            var ordered = DdlScript.Ordered(created);
            parts.AddRange(ordered.Select(g => (included.First(i => i.Node.Model == g.Model), g.Sql)));
            // The schemas the objects are in, made first when missing (CREATE SCHEMA must be alone in its batch, hence EXEC).
            var schemas = Content == "DATA" ? [] : included.Select(i => i.Schema).Where(n => n is not ("dbo" or "")).Distinct()
                .Select(n => $"IF SCHEMA_ID({S(n)}) IS NULL EXEC (N'CREATE SCHEMA {Q(n).Replace("'", "''", StringComparison.Ordinal)}');").ToList();
            var creates = parts.Select(p => p.Script).ToList();
            if (schemas.Count > 0)
            {
                creates.Insert(0, string.Join("\n", schemas));
            }

            if (Action != "CREATE" && Content != "DATA")
            {
                var drops = ordered.Reverse().Select(g => DropOf(g.Model)).OfType<string>().ToList();
                Script = Join([.. drops, .. Action == "DROP" ? [] : creates]);
            }
            else
            {
                Script = Join(creates);
            }
        }
        else
        {
            foreach (var item in included.Where(i => i.Node.Model.Kind is ObjectKind.Table or ObjectKind.View))
            {
                parts.Add((item, await TemplateAsync(item).ConfigureAwait(true)));
            }

            Script = Join(parts.Select(p => p.Script));
        }

        if (generation == _generation)
        {
            Parts = parts;
            Generated++;
            Status = Loc.Instance.Format("MsScripts.Count", parts.Count);
        }
    }

    private string Join(IEnumerable<string> scripts)
    {
        var body = string.Join("\nGO\n", scripts.Select(s => s.Trim()).Where(s => s.Length > 0));
        return UseDatabase && body.Length > 0 ? $"USE {Q(Database)};\nGO\n{body}\n" : body.Length > 0 ? body + "\n" : string.Empty;
    }

    [GeneratedRegex(@"GO\n\s*CREATE\s+(OR\s+ALTER\s+)?TRIGGER\b.*?\nGO\n(DISABLE TRIGGER [^\n]*\n)?", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex TriggerBatch();

    [GeneratedRegex(@"^CREATE\s+(UNIQUE\s+)?((NON)?CLUSTERED\s+)?((COLUMNSTORE|PRIMARY\s+XML|XML|SPATIAL|JSON|VECTOR)\s+)?INDEX\b[^;]*;\n?", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex IndexStatement();

    private async Task<string> SchemaScriptAsync(MsScriptItem item)
    {
        if (!_cache.TryGetValue(item.Node, out var ddl))
        {
            ddl = (await _ddl(item.Node).ConfigureAwait(true) ?? string.Empty).Trim() + "\n";
            _cache[item.Node] = ddl;
        }

        if (item.Node.Model.Kind == ObjectKind.Table && !ddl.Contains("TRIGGER", StringComparison.OrdinalIgnoreCase))
        {
            // A table loaded for the tree has its triggers' names only: their text comes from the server.
            foreach (var trigger in (await TableAsync($"SELECT OBJECT_DEFINITION(object_id), is_disabled, name FROM sys.triggers WHERE parent_id = OBJECT_ID({S(Name(item, true))}) ORDER BY name").ConfigureAwait(true)).Rows)
            {
                ddl += $"GO\n{trigger[0].Trim()}\nGO\n{(trigger[1] == "True" ? $"DISABLE TRIGGER {Q(item.Schema)}.{Q(trigger[2])} ON {Q(item.Schema)}.{Q(item.Name)};\n" : string.Empty)}";
            }

            _cache[item.Node] = ddl;
        }

        var sql = Triggers ? ddl : TriggerBatch().Replace(ddl, string.Empty);
        sql = Indexes ? sql : IndexStatement().Replace(sql, string.Empty);
        if (TargetVersion.Value < 13)
        {
            sql = sql.Replace("CREATE OR ALTER ", "CREATE ", StringComparison.OrdinalIgnoreCase); // CREATE OR ALTER came with 2016 SP1
        }

        if (Permissions)
        {
            var grants = await TableAsync($"""
                SELECT p.state_desc, p.permission_name, USER_NAME(p.grantee_principal_id) FROM sys.database_permissions p
                WHERE p.class = 1 AND p.major_id = OBJECT_ID({S(Name(item, true))}) AND p.minor_id = 0 ORDER BY 3, 2
                """).ConfigureAwait(true);
            foreach (var g in grants.Rows)
            {
                sql += g[0] switch
                {
                    "GRANT_WITH_GRANT_OPTION" => $"GRANT {g[1]} ON {Name(item, true)} TO {Q(g[2])} WITH GRANT OPTION;\n",
                    var state => $"{state} {g[1]} ON {Name(item, true)} TO {Q(g[2])};\n",
                };
            }
        }

        return sql;
    }

    /// <summary>The DROP of an object for the target version: DROP … IF EXISTS from 2016, a test of its id before.</summary>
    internal string? DropOf(DbObject model)
    {
        if (ObjectSql.Keyword(model.Kind) is not { } keyword || model.Kind is ObjectKind.Schema or ObjectKind.Index or ObjectKind.Column)
        {
            return null;
        }

        var name = Qualified(model.Ancestor(ObjectKind.Schema)?.Name, model.Name);
        if (TargetVersion.Value >= 13)
        {
            return $"DROP {keyword} IF EXISTS {name};";
        }

        var test = model.Kind == ObjectKind.Type ? $"TYPE_ID({S(name)})" : $"OBJECT_ID({S(name)})";
        return $"IF {test} IS NOT NULL DROP {keyword} {name};";
    }

    private static string Qualified(string? schema, string name) => schema is null ? Q(name) : $"{Q(schema)}.{Q(name)}";

    private async Task<TextTable> TableAsync(string sql) => await MySqlQueries.TableAsync(await SessionAsync().ConfigureAwait(true), $"USE {Q(Database)};\n{sql}").ConfigureAwait(true);

    /// <summary>The columns of a table or view: name, type, identity, and whether INSERT and UPDATE can set it, with the key columns.</summary>
    private async Task<(List<(string Name, string Type, bool Identity, bool Settable)> Columns, List<string> Keys)> ColumnsAsync(MsScriptItem item)
    {
        var name = S(Name(item, true));
        var columns = (await TableAsync($"""
            SELECT c.name, TYPE_NAME(c.user_type_id), c.is_identity, CASE WHEN c.is_computed = 1 OR c.is_identity = 1 OR TYPE_NAME(c.system_type_id) = 'timestamp' OR c.generated_always_type <> 0 THEN 0 ELSE 1 END
            FROM sys.columns c WHERE c.object_id = OBJECT_ID({name}) ORDER BY c.column_id
            """).ConfigureAwait(true)).Rows.Select(r => (Name: r[0], Type: r[1], Identity: r[2] == "True", Settable: r[3] == "1")).ToList();
        var keys = (await TableAsync($"""
            SELECT c.name FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE i.object_id = OBJECT_ID({name}) AND i.is_primary_key = 1 ORDER BY ic.key_ordinal
            """).ConfigureAwait(true)).Rows.Select(r => r[0]).ToList();
        return (columns, keys.Count > 0 ? keys : [.. columns.Select(c => c.Name)]);
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Regular();

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "ADD", "ALL", "AND", "AS", "BY", "CASE", "CHECK", "COLUMN", "CREATE", "DATABASE", "DEFAULT", "DELETE", "DROP", "FROM", "FUNCTION", "GROUP", "INDEX", "INSERT", "KEY",
        "ORDER", "PRIMARY", "SELECT", "SET", "TABLE", "TO", "UPDATE", "USER", "VALUES", "VIEW", "WHERE",
    };

    /// <summary>A name with brackets always, or only where it needs them.</summary>
    internal string Quote(string name) => QuoteAll || !Regular().IsMatch(name) || Reserved.Contains(name) ? Q(name) : name;

    private string Name(MsScriptItem item, bool qualify) => qualify || Qualify ? $"{Quote(item.Schema)}.{Quote(item.Name)}" : Quote(item.Name);

    /// <summary>A SELECT, INSERT, UPDATE or DELETE of a table with :name placeholders for the values.</summary>
    private async Task<string> TemplateAsync(MsScriptItem item)
    {
        var (columns, keys) = await ColumnsAsync(item).ConfigureAwait(true);
        var table = Name(item, false);
        var settable = columns.Where(c => c.Settable).ToList();
        var where = string.Join(" AND ", keys.Select(k => $"{Quote(k)} = :{k}"));
        // Without a key every column finds the row; an UPDATE then sets them all (it would otherwise set nothing).
        var changed = settable.Where(c => !keys.Contains(c.Name)).ToList() is { Count: > 0 } rest ? rest : settable;
        return Statement switch
        {
            "SELECT" => $"SELECT {string.Join(", ", columns.Select(c => Quote(c.Name)))}\nFROM {table};",
            "INSERT" => $"INSERT INTO {table} ({string.Join(", ", settable.Select(c => Quote(c.Name)))})\nVALUES ({string.Join(", ", settable.Select(c => ":" + c.Name))});",
            "UPDATE" => $"UPDATE {table}\nSET {string.Join(", ", changed.Select(c => $"{Quote(c.Name)} = :{c.Name}"))}\nWHERE {where};",
            _ => $"DELETE FROM {table}\nWHERE {where};",
        };
    }

    /// <summary>INSERT statements of a table's rows (identity values kept), as the script's data.</summary>
    private async Task<string> DataScriptAsync(MsScriptItem item)
    {
        var (columns, _) = await ColumnsAsync(item).ConfigureAwait(true);
        var written = columns.Where(c => c.Settable || c.Identity).ToList();
        var table = Name(item, true);
        var rows = await QueryAsync($"USE {Q(Database)}; SELECT {string.Join(", ", written.Select(c => Q(c.Name)))} FROM {table};").ConfigureAwait(true);
        if (rows.Count == 0)
        {
            return string.Empty;
        }

        var identity = written.Any(c => c.Identity);
        var data = new StringBuilder();
        if (identity)
        {
            data.Append(CultureInfo.InvariantCulture, $"SET IDENTITY_INSERT {table} ON;\n");
        }

        var list = string.Join(", ", written.Select(c => Quote(c.Name)));
        foreach (var row in rows)
        {
            data.Append(CultureInfo.InvariantCulture, $"INSERT INTO {table} ({list}) VALUES ({string.Join(", ", row.Select(Literal))});\n");
        }

        if (identity)
        {
            data.Append(CultureInfo.InvariantCulture, $"SET IDENTITY_INSERT {table} OFF;\n");
        }

        return data.ToString();
    }

    /// <summary>A value as a T-SQL literal.</summary>
    internal static string Literal(object? value) => value switch
    {
        null or DBNull => "NULL",
        string text => S(text),
        bool flag => flag ? "1" : "0",
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        DateTime time => $"'{time:yyyy-MM-ddTHH:mm:ss.fffffff}'",
        DateTimeOffset time => $"'{time:yyyy-MM-ddTHH:mm:ss.fffffffzzz}'",
        TimeSpan span => $"'{span:c}'",
        Guid guid => $"'{guid}'",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => S(string.Create(CultureInfo.InvariantCulture, $"{value}")),
    };

    private Encoding Encoder => EncodingOf(FileEncoding);

    /// <summary>The encoding a file is written in: UTF-8 with or without its byte order mark, or UTF-16.</summary>
    internal static Encoding EncodingOf(string name) => name switch
    {
        "UTF-8 BOM" => new UTF8Encoding(true),
        "UTF-16" => Encoding.Unicode,
        _ => new UTF8Encoding(false),
    };

    [RelayCommand]
    public void ToConsole() => OpenConsole?.Invoke(Source with { Database = Database }, Script);

    [RelayCommand]
    public void ToClipboard()
    {
        Copy?.Invoke(Script);
        Status = Loc.Instance["Generate.Copied"];
    }

    [RelayCommand]
    public async Task ToFile()
    {
        if (PickFile is not null && await PickFile(new FileRequest(Loc.Instance["Generate.ToFile"], true, $"{Database}.sql")).ConfigureAwait(true) is { } path)
        {
            await File.WriteAllTextAsync(path, Script, Encoder).ConfigureAwait(true);
            Status = Loc.Instance.Format("Generate.Saved", path);
        }
    }

    /// <summary>One file per object ("schema.name.sql"), each with its USE statement when chosen.</summary>
    [RelayCommand]
    public async Task ToFolder()
    {
        if (PickFolder is null || await PickFolder(Loc.Instance["DdlGen.ToFolder"]).ConfigureAwait(true) is not { } folder)
        {
            return;
        }

        foreach (var (item, script) in Parts)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, DdlScript.Safe($"{item.Schema}.{item.Name}.sql")), Join([script]), Encoder).ConfigureAwait(true);
        }

        Status = Loc.Instance.Format("MsScripts.Written", Parts.Count, folder);
    }
}
