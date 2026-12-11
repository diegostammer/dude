using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Search;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>How a search compares the text with names or values.</summary>
public enum MatchMode
{
    Contains,
    Exact,
    StartsWith,
    EndsWith,

    /// <summary>A SQL LIKE pattern (% and _), or for object names the same as a regular expression's wildcards.</summary>
    Pattern,

    /// <summary>Characters in order, not necessarily together ("ordit" finds "order_items").</summary>
    Fuzzy,

    Regex,
}

/// <summary>An object found by the object search.</summary>
public sealed record FoundObject(DataSourceNode Source, string? Database, DbObject Model, int Score)
{
    public string Name => Model.Name;

    public string Kind => Model.Kind.ToString();

    /// <summary>Where it is: database, schema and parents.</summary>
    public string Location => string.Join('.', Model.Path.SkipLast(1));

    public string DataSource => Source.Label;

    public string Comment => Model.Comment ?? string.Empty;
}

/// <summary>
/// Finds tables, columns, routines, keys and every other object by name (and comment) across the data sources the
/// explorer has loaded, optionally loading the others first: by part of the name, fuzzily or with a regular expression.
/// </summary>
public sealed partial class FindObjectsViewModel : DudeDocument
{
    public const string KindName = "findobjects";

    private readonly ExplorerToolViewModel _explorer;

    public FindObjectsViewModel(ExplorerToolViewModel explorer, string? id = null)
        : base(KindName, id ?? KindName, Loc.Instance["Search.Objects"], "Search.Objects")
    {
        _explorer = explorer;
        Scopes = [Loc.Instance["Search.AllSources"], .. explorer.Services.DataSources.All.Select(s => s.Name)];
        Scope = Scopes[0];
    }

    public static IReadOnlyList<MatchMode> Modes { get; } = [MatchMode.Contains, MatchMode.Fuzzy, MatchMode.Regex, MatchMode.Exact];

    /// <summary>"All data sources" followed by each data source's name.</summary>
    public IReadOnlyList<string> Scopes { get; }

    /// <summary>Kinds to look for: "All kinds" followed by the kind folders.</summary>
    public static IReadOnlyList<string> Kinds { get; } =
        [Loc.Instance["Search.AllKinds"], Loc.Instance["Explorer.Schemas"], Loc.Instance["Explorer.Columns"], Loc.Instance["Explorer.Indexes"], Loc.Instance["Explorer.Keys"], .. ObjectNode.GroupOrder.Select(g => Loc.Instance[g.Key]).Distinct()];

    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    [ObservableProperty]
    public partial MatchMode Mode { get; set; } = MatchMode.Contains;

    [ObservableProperty]
    public partial bool CaseSensitive { get; set; }

    /// <summary>Look in comments too.</summary>
    [ObservableProperty]
    public partial bool InComments { get; set; }

    /// <summary>Connect and load data sources that are not loaded yet.</summary>
    [ObservableProperty]
    public partial bool LoadOthers { get; set; }

    [ObservableProperty]
    public partial string Scope { get; set; }

    [ObservableProperty]
    public partial string KindFilter { get; set; } = Kinds[0];

    [ObservableProperty]
    public partial string? Status { get; set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    [ObservableProperty]
    public partial FoundObject? Selected { get; set; }

    public ObservableCollection<FoundObject> Results { get; } = [];

    /// <summary>Earlier searches of this tab, most recent first.</summary>
    public ObservableCollection<string> Recent { get; } = [];

    private bool KindMatches(DbObject model)
    {
        if (KindFilter == Kinds[0])
        {
            return true;
        }

        var label = model.Kind switch
        {
            ObjectKind.Schema => Loc.Instance["Explorer.Schemas"],
            ObjectKind.Column => Loc.Instance["Explorer.Columns"],
            ObjectKind.Index => Loc.Instance["Explorer.Indexes"],
            ObjectKind.PrimaryKey or ObjectKind.UniqueKey or ObjectKind.ForeignKey or ObjectKind.CheckConstraint or ObjectKind.ExclusionConstraint => Loc.Instance["Explorer.Keys"],
            _ => ObjectNode.GroupOrder.Where(g => g.Kind == model.Kind).Select(g => Loc.Instance[g.Key]).FirstOrDefault(),
        };
        return label == KindFilter;
    }

    [RelayCommand]
    public async Task SearchAsync()
    {
        Results.Clear();
        var text = Text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        Func<string, int?> match;
        try
        {
            match = Matcher(text, Mode, CaseSensitive);
        }
        catch (ArgumentException e)
        {
            Status = e.Message;
            StatusIsError = true;
            return;
        }

        Recent.Remove(text);
        Recent.Insert(0, text);
        var sources = _explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>()
            .Where(s => Scope == Scopes[0] || s.Label == Scope).ToList();
        if (LoadOthers)
        {
            foreach (var source in sources.Where(s => s.Model is null))
            {
                await source.RefreshAsync().ConfigureAwait(true);
            }
        }

        var found = new List<FoundObject>();
        foreach (var source in sources)
        {
            var roots = new List<(string?, DbObject)>();
            if (source.Model is { } model)
            {
                roots.Add((null, model));
            }

            roots.AddRange(source.LoadedDatabases.Select(d => ((string?)d.Key, d.Value)));
            foreach (var (database, root) in roots)
            {
                foreach (var item in root.Descendants().Skip(1).Where(KindMatches))
                {
                    var score = match(item.Name) ?? (InComments && item.Comment is { } comment ? match(comment) : null);
                    if (score is { } s)
                    {
                        found.Add(new FoundObject(source, database, item, s));
                    }
                }
            }
        }

        foreach (var item in found.OrderByDescending(f => f.Score).ThenBy(f => f.Location, StringComparer.Ordinal).ThenBy(f => f.Name, StringComparer.Ordinal))
        {
            Results.Add(item);
        }

        Status = Loc.Instance.Format("Search.Found", Results.Count);
        StatusIsError = false;
    }

    /// <summary>How a name is scored for the text (null: no match); a broken regular expression throws ArgumentException.</summary>
    internal static Func<string, int?> Matcher(string text, MatchMode mode, bool caseSensitive)
    {
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        switch (mode)
        {
            case MatchMode.Fuzzy:
                return name => FuzzyMatcher.Score(text, name);
            case MatchMode.Regex:
                var regex = new Regex(text, (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                return name => regex.IsMatch(name) ? 1 : null;
            case MatchMode.Exact:
                return name => string.Equals(name, text, comparison) ? 2 : null;
            default:
                return name => name.Equals(text, comparison) ? 2 : name.Contains(text, comparison) ? 1 : null;
        }
    }

    /// <summary>Shows the chosen result in the explorer tree.</summary>
    [RelayCommand]
    public void Locate()
    {
        if (Selected is { } found)
        {
            _explorer.Locate(found.Source, found.Database, found.Model.Path);
        }
    }

    [RelayCommand]
    public void UseRecent(string? text)
    {
        if (text is not null)
        {
            Text = text;
        }
    }
}

/// <summary>A column holding values that match the data search.</summary>
public sealed record DataMatch(string Schema, string Table, string Column, long Count)
{
    public string Where { get; init; } = string.Empty;

    public string Qualified => $"{Schema}.{Table}";
}

/// <summary>
/// Searches the data of a data source, a schema or one table for a value: in text columns, number columns or all
/// columns, by part, start, end, whole value or LIKE pattern, with a limit per column and the queries shown first.
/// </summary>
public sealed partial class FindInDataViewModel : SourceDocument
{
    public const string KindName = "finddata";

    private readonly Func<DbObject?> _model;

    public FindInDataViewModel(AppServices services, DataSource source, Func<DbObject?> model, string? schema = null, string? table = null, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}", Loc.Instance.Format("Search.DataTitle", source.Name))
    {
        _model = model;
        Schema = schema;
        Table = table;
    }

    public override string ObjectKey => Id!;

    public string? Schema { get; private set; }

    public string? Table { get; private set; }

    /// <summary>What is searched: the data source, a schema or a table.</summary>
    public string Target => Table is not null ? $"{Schema}.{Table}" : Schema ?? Source.Name;

    public static IReadOnlyList<MatchMode> Modes { get; } = [MatchMode.Contains, MatchMode.Exact, MatchMode.StartsWith, MatchMode.EndsWith, MatchMode.Pattern, MatchMode.Regex];

    /// <summary>The server of the data source once the explorer has connected (its product and version shape the SQL).</summary>
    public Func<Sdk.Servers.ServerProfile?>? Server { get; set; }

    /// <summary>The dialect of the server searched (the driver's until it is known).</summary>
    private Sdk.Dialects.SqlDialect SearchDialect => Server?.Invoke() is { } server ? Dialect.ForServer(server) : Dialect;

    public static IReadOnlyList<string> ColumnScopes { get; } = [Loc.Instance["Search.TextColumns"], Loc.Instance["Search.NumberColumns"], Loc.Instance["Search.AllColumns"]];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview))]
    public partial string Text { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview))]
    public partial MatchMode Mode { get; set; } = MatchMode.Contains;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview))]
    public partial bool CaseSensitive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview))]
    public partial string ColumnScope { get; set; } = ColumnScopes[0];

    /// <summary>Most matches counted per column.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview))]
    public partial string Limit { get; set; } = "100";

    [ObservableProperty]
    public partial string? Status { get; set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    [ObservableProperty]
    public partial DataMatch? Selected { get; set; }

    public ObservableCollection<DataMatch> Results { get; } = [];

    /// <summary>Raised to open a table's data filtered to the matching rows (schema, table, WHERE).</summary>
    public event EventHandler<DataMatch>? OpenRequested;

    private static readonly string[] NumberTypes = ["int", "numeric", "decimal", "real", "double", "float", "serial", "money"];

    private static readonly string[] TextTypes = ["char", "text", "name", "citext", "uuid", "json", "xml", "enum(", "set("];

    private int LimitValue => int.TryParse(Limit, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : 100;

    /// <summary>The (schema, table, column) the search looks at, from the explorer's loaded metadata.</summary>
    internal IEnumerable<(string Schema, string Table, DbObject Column)> Columns()
    {
        if (_model() is not { } database)
        {
            yield break;
        }

        var number = ColumnScope == ColumnScopes[1];
        var all = ColumnScope == ColumnScopes[2];
        var isNumber = decimal.TryParse(Text, NumberStyles.Number, CultureInfo.InvariantCulture, out _);
        foreach (var schema in database.ChildrenOf(ObjectKind.Schema).Where(s => Schema is null || s.Name == Schema))
        {
            foreach (var table in schema.ChildrenOf(ObjectKind.Table).Where(t => Table is null || t.Name == Table))
            {
                foreach (var column in table.ChildrenOf(ObjectKind.Column))
                {
                    var type = column.Column?.DataType ?? string.Empty;
                    var numeric = IsNumber(type);
                    var textual = TextTypes.Any(t => type.Contains(t, StringComparison.OrdinalIgnoreCase));
                    if (all || (number ? numeric && isNumber : textual))
                    {
                        yield return (schema.Name, table.Name, column);
                    }
                }
            }
        }
    }

    /// <summary>The condition a column's values must meet.</summary>
    internal string Condition(DbObject column)
    {
        var dialect = SearchDialect;
        var mySql = ObjectSql.IsMySql(dialect);
        var name = dialect.QuoteIfNeeded(column.Name);
        var type = column.Column?.DataType ?? string.Empty;
        if (ColumnScope == ColumnScopes[1] && IsNumber(type))
        {
            return $"{name} = {decimal.Parse(Text, NumberStyles.Number, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}";
        }

        var value = TextTypes.Any(t => type.Contains(t, StringComparison.OrdinalIgnoreCase)) && !type.Contains("json", StringComparison.OrdinalIgnoreCase) ? name
            : mySql ? $"CAST({name} AS CHAR)" : $"{name}::text";
        var literal = dialect.StringLiteral(Text);
        static string Escape(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
        var pattern = Mode switch
        {
            MatchMode.Exact or MatchMode.Regex => null,
            MatchMode.StartsWith => Escape(Text) + "%",
            MatchMode.EndsWith => "%" + Escape(Text),
            MatchMode.Pattern => Text,
            _ => "%" + Escape(Text) + "%",
        };
        if (ObjectSql.IsSqlServer(dialect))
        {
            return SqlServerCondition(name, dialect);
        }

        if (Mode == MatchMode.Regex)
        {
            return RegexCondition(value, literal, dialect);
        }

        if (mySql)
        {
            // MySQL compares by the column's collation (mostly case-insensitive): bytes compare case-sensitively.
            var compared = pattern is null ? literal : dialect.StringLiteral(pattern);
            var op = pattern is null ? "=" : "LIKE";
            return CaseSensitive ? $"CAST({value} AS BINARY) {op} CAST({compared} AS BINARY)" : $"LOWER({value}) {op} LOWER({compared})";
        }

        if (pattern is null)
        {
            return CaseSensitive ? $"{value} = {literal}" : $"lower({value}) = lower({literal})";
        }

        return $"{value} {(CaseSensitive ? "LIKE" : "ILIKE")} {dialect.StringLiteral(pattern)}";
    }

    /// <summary>A regular expression match: PostgreSQL's ~ and ~*; REGEXP_LIKE on MySQL 8, REGEXP with inline flags on MariaDB, REGEXP BINARY or REGEXP in a case-insensitive collation on MySQL 5.</summary>
    private string RegexCondition(string value, string literal, Sdk.Dialects.SqlDialect dialect)
    {
        if (!ObjectSql.IsMySql(dialect))
        {
            return $"{value} {(CaseSensitive ? "~" : "~*")} {literal}";
        }

        if (dialect.Product == "MariaDB")
        {
            return $"{value} REGEXP {dialect.StringLiteral((CaseSensitive ? "(?-i)" : "(?i)") + Text)}";
        }

        return dialect.ServerVersion is { Major: >= 8 }
            ? $"REGEXP_LIKE({value}, {literal}, '{(CaseSensitive ? 'c' : 'i')}')"
            : CaseSensitive ? $"{value} REGEXP BINARY {literal}"
            : $"CONVERT({value} USING utf8mb4) COLLATE utf8mb4_general_ci REGEXP {literal}"; // case ignored whatever the column's collation
    }

    /// <summary>
    /// SQL Server's condition: the value as nvarchar(max) compared under a case-sensitive or case-insensitive collation
    /// (whatever the column's own), LIKE with backslash escapes, REGEXP_LIKE from SQL Server 2025.
    /// </summary>
    private string SqlServerCondition(string name, Sdk.Dialects.SqlDialect dialect)
    {
        var value = $"CAST({name} AS nvarchar(max)) COLLATE {(CaseSensitive ? "Latin1_General_100_CS_AS" : "Latin1_General_100_CI_AS")}";
        static string Escape(string s) =>
            s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal).Replace("[", "\\[", StringComparison.Ordinal);
        string Like(string pattern) => $"{value} LIKE {dialect.StringLiteral(pattern)} ESCAPE '\\'";
        return Mode switch
        {
            MatchMode.Exact => $"{value} = {dialect.StringLiteral(Text)}",
            MatchMode.Regex => $"REGEXP_LIKE(CAST({name} AS nvarchar(max)), {dialect.StringLiteral(Text)}, '{(CaseSensitive ? 'c' : 'i')}')",
            MatchMode.StartsWith => Like(Escape(Text) + "%"),
            MatchMode.EndsWith => Like("%" + Escape(Text)),
            MatchMode.Pattern => $"{value} LIKE {dialect.StringLiteral(Text)}",
            _ => Like("%" + Escape(Text) + "%"),
        };
    }

    /// <summary>A number type (not a geometric point or an interval, whose names hold "int").</summary>
    private static bool IsNumber(string type) =>
        NumberTypes.Any(t => type.Contains(t, StringComparison.OrdinalIgnoreCase))
        && !type.Contains("point", StringComparison.OrdinalIgnoreCase) && !type.Contains("interval", StringComparison.OrdinalIgnoreCase);

    private string Query(string schema, string table, DbObject column) =>
        $"SELECT count(*) FROM ({ObjectSql.FirstRows($"{SearchDialect.Qualify(schema, table)} WHERE {Condition(column)}", LimitValue, SearchDialect, ObjectSql.IsSqlServer(SearchDialect) ? "1 AS hit" : "1")}) AS found";

    /// <summary>The queries the search runs, shown before running them.</summary>
    public string Preview
    {
        get
        {
            if (Text.Length == 0)
            {
                return string.Empty;
            }

            var sql = new StringBuilder();
            foreach (var (schema, table, column) in Columns())
            {
                sql.Append(Query(schema, table, column)).AppendLine(";");
            }

            return sql.ToString();
        }
    }

    [RelayCommand]
    public async Task SearchAsync()
    {
        Results.Clear();
        if (Text.Length == 0)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await using var connection = await Services.Connections.OpenAsync(Source, Services.DataSources).ConfigureAwait(true);
            foreach (var (schema, table, column) in Columns().ToList())
            {
                var count = Convert.ToInt64((await ObjectSql.QueryAsync(connection.Session, Query(schema, table, column)).ConfigureAwait(true))[0][0], CultureInfo.InvariantCulture);
                if (count > 0)
                {
                    Results.Add(new DataMatch(schema, table, column.Name, count) { Where = Condition(column) });
                }
            }

            Status = Loc.Instance.Format("Search.DataFound", Results.Count);
            StatusIsError = false;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = e.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Opens the selected table's data, filtered to the matching rows.</summary>
    [RelayCommand]
    public void OpenMatch()
    {
        if (Selected is { } match)
        {
            OpenRequested?.Invoke(this, match);
        }
    }

    public override Dictionary<string, string> CaptureState() => new()
    {
        ["schema"] = Schema ?? string.Empty,
        ["table"] = Table ?? string.Empty,
        ["text"] = Text,
    };

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Schema = state.GetValueOrDefault("schema") is { Length: > 0 } schema ? schema : null;
        Table = state.GetValueOrDefault("table") is { Length: > 0 } table ? table : null;
        Text = state.GetValueOrDefault("text", string.Empty);
        OnPropertyChanged(nameof(Target));
    }
}

/// <summary>A schema in the schema chooser, ticked when the explorer shows it.</summary>
public sealed partial class SchemaChoice(string name) : ObservableObject
{
    public string Name => name;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }
}

/// <summary>
/// Chooses which schemas of a data source the explorer loads: tick them in the list of every schema on the server,
/// or describe them with names, "sales_*" patterns and "/regex/" expressions. Shows "N of M".
/// </summary>
public sealed partial class SchemaScopeViewModel : SourceDocument
{
    public const string KindName = "schemas";

    private readonly ExplorerToolViewModel _explorer;

    public SchemaScopeViewModel(AppServices services, ExplorerToolViewModel explorer, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("Scope.Title", source.Name))
    {
        _explorer = explorer;
        Patterns = string.Join(", ", source.VisibleSchemas.Where(e => !SchemaScope.IsPlain([e])));
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    public ObservableCollection<SchemaChoice> Schemas { get; } = [];

    /// <summary>Comma-separated patterns: "sales_*", "tmp?", "/^app_/".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial string Patterns { get; set; }

    [ObservableProperty]
    public partial string? Status { get; set; }

    /// <summary>"3 of 12 schemas".</summary>
    public string Summary => Loc.Instance.Format("Scope.Summary", Schemas.Count(s => SchemaScope.Matches(Entries(), s.Name)), Schemas.Count);

    private bool _started;

    /// <summary>Loads the schema names the first time the tab shows.</summary>
    public async Task EnsureLoadedAsync()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        try
        {
            var connection = await _explorer.MetadataConnectionAsync(Source).ConfigureAwait(true);
            var all = await ((ISchemaInspector)connection.Session).InspectAsync(new InspectionScope { Level = IntrospectionLevel.NamesOnly }).ConfigureAwait(true);
            foreach (var schema in all.ChildrenOf(ObjectKind.Schema).OrderBy(s => s.Name, NaturalComparer.Instance))
            {
                var choice = new SchemaChoice(schema.Name) { IsChecked = Source.VisibleSchemas.Count == 0 || Source.VisibleSchemas.Contains(schema.Name) };
                choice.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Summary));
                Schemas.Add(choice);
            }

            OnPropertyChanged(nameof(Summary));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = e.Message;
        }
    }

    /// <summary>What would be saved: the patterns plus the ticked names (nothing when every schema is ticked and no pattern is given).</summary>
    internal IReadOnlyList<string> Entries()
    {
        var patterns = Patterns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var ticked = Schemas.Where(s => s.IsChecked).Select(s => s.Name).ToList();
        return patterns.Length == 0 && ticked.Count == Schemas.Count ? [] : [.. ticked, .. patterns];
    }

    [RelayCommand]
    public void SelectAll(string? value)
    {
        foreach (var schema in Schemas)
        {
            schema.IsChecked = value == "true";
        }
    }

    /// <summary>Saves the choice on the data source and reloads its tree.</summary>
    [RelayCommand]
    public async Task SaveAsync()
    {
        var saved = Services.DataSources.Save(Source with { VisibleSchemas = Entries() });
        SourceChanged(saved);
        Status = Summary;
        if (_explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().FirstOrDefault(n => n.Source.Id == Source.Id && n.Model is not null) is { } node)
        {
            await node.RefreshAsync().ConfigureAwait(true);
        }
    }
}
