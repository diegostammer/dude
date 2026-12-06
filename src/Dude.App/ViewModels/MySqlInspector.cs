using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>A page of an inspector: rows under column headers, or a text (the DDL).</summary>
public sealed record InspectorTab(string Key, TextTable Table, string? Text = null)
{
    public string Title => Loc.Instance["Inspector." + Key];

    public bool IsText => Text is not null;

    public bool IsTable => Text is null;
}

/// <summary>
/// The schema inspector and the table inspector of a MySQL or MariaDB database: what the server's catalog says about a
/// database (its tables with sizes, indexes, triggers, views, routines, events, foreign keys and DDL) or one table (its
/// details, columns, indexes, triggers, foreign keys, partitions and DDL). Tables are analysed from here, and a new
/// index is designed for the table.
/// </summary>
public sealed partial class MySqlInspectorViewModel : AdminDocument
{
    public const string KindName = "inspector";

    public MySqlInspectorViewModel(AppServices services, DataSource source, string schema, string? table, string? id = null)
        : base(services, source, KindName, id ?? IdOf(source, schema, table), TitleOf(schema, table))
    {
        Schema = schema;
        TableName = table;
    }

    /// <summary>"inspector:source:schema/table" (or "…:schema/" for the schema inspector).</summary>
    public static string IdOf(DataSource source, string schema, string? table)
    {
        ArgumentNullException.ThrowIfNull(source);
        return $"{KindName}:{source.Id:N}:{schema}/{table}";
    }

    /// <summary>The schema and table an inspector id names, or null.</summary>
    public static (string Schema, string? Table)? TargetOf(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var parts = id.Split(':', 3);
        return parts.Length == 3 && parts[2].LastIndexOf('/') is var slash and > 0
            ? (parts[2][..slash], parts[2][(slash + 1)..] is { Length: > 0 } table ? table : null)
            : null;
    }

    private static string TitleOf(string schema, string? table) =>
        table is null ? Loc.Instance.Format("Inspector.SchemaTitle", schema) : Loc.Instance.Format("Inspector.TableTitle", $"{schema}.{table}");

    public override string ObjectKey => Id!;

    protected override string? TitleFor(DataSource source) => TitleOf(Schema, TableName);

    public string Schema { get; }

    /// <summary>The inspected table; null for the schema inspector.</summary>
    public string? TableName { get; }

    public bool IsTableInspector => TableName is not null;

    public bool IsSchemaInspector => TableName is null;

    public ObservableCollection<InspectorTab> Tabs { get; } = [];

    [ObservableProperty]
    public partial InspectorTab? SelectedTab { get; set; }

    partial void OnSelectedTabChanged(InspectorTab? value) => SelectedRows.Clear();

    /// <summary>Rows selected in the shown page (the tables page picks the table to inspect).</summary>
    public List<string[]> SelectedRows { get; } = [];

    /// <summary>Finds the explorer's model of a table (for the index form), or null when the explorer has not loaded it.</summary>
    public Func<string, string, DbObject?>? FindTable { get; set; }

    /// <summary>Raised to open a designer form (a new index).</summary>
    public event EventHandler<DesignRequest>? DesignRequested;

    /// <summary>Raised to open the table inspector of a table of this schema.</summary>
    public event EventHandler<string>? TableRequested;

    private string Literal(string text) => "'" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "''", StringComparison.Ordinal) + "'";

    private string Name(string name) => "`" + name.Replace("`", "``", StringComparison.Ordinal) + "`";

    /// <summary>The queries behind the pages, by page key.</summary>
    internal IReadOnlyList<(string Key, string Sql)> Queries()
    {
        var s = Literal(Schema);
        if (TableName is not { } table)
        {
            return
            [
                ("Info", $"SELECT s.DEFAULT_CHARACTER_SET_NAME, s.DEFAULT_COLLATION_NAME, COUNT(t.TABLE_NAME) AS TABLES, SUM(t.TABLE_ROWS) AS TABLE_ROWS, SUM(t.DATA_LENGTH) AS DATA_LENGTH, " +
                    $"SUM(t.INDEX_LENGTH) AS INDEX_LENGTH FROM information_schema.SCHEMATA s LEFT JOIN information_schema.TABLES t ON t.TABLE_SCHEMA = s.SCHEMA_NAME WHERE s.SCHEMA_NAME = {s} " +
                    "GROUP BY s.DEFAULT_CHARACTER_SET_NAME, s.DEFAULT_COLLATION_NAME"),
                ("Tables", $"SELECT TABLE_NAME, TABLE_TYPE, ENGINE, TABLE_ROWS, DATA_LENGTH, INDEX_LENGTH, AUTO_INCREMENT, TABLE_COLLATION, TABLE_COMMENT FROM information_schema.TABLES WHERE TABLE_SCHEMA = {s} ORDER BY TABLE_NAME"),
                ("Indexes", $"SELECT TABLE_NAME, INDEX_NAME, NON_UNIQUE, GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX) AS COLUMNS, INDEX_TYPE FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = {s} " +
                    "GROUP BY TABLE_NAME, INDEX_NAME, NON_UNIQUE, INDEX_TYPE ORDER BY TABLE_NAME, INDEX_NAME"),
                ("ForeignKeys", ForeignKeys($"k.TABLE_SCHEMA = {s}")),
                ("Triggers", $"SELECT EVENT_OBJECT_TABLE, TRIGGER_NAME, ACTION_TIMING, EVENT_MANIPULATION, DEFINER FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = {s} ORDER BY EVENT_OBJECT_TABLE, TRIGGER_NAME"),
                ("Views", $"SELECT TABLE_NAME, IS_UPDATABLE, CHECK_OPTION, SECURITY_TYPE, DEFINER FROM information_schema.VIEWS WHERE TABLE_SCHEMA = {s} ORDER BY TABLE_NAME"),
                ("Routines", $"SELECT ROUTINE_NAME, ROUTINE_TYPE, DTD_IDENTIFIER, SECURITY_TYPE, DEFINER, CREATED, LAST_ALTERED FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = {s} ORDER BY ROUTINE_NAME"),
                ("Events", $"SELECT EVENT_NAME, STATUS, EVENT_TYPE, INTERVAL_VALUE, INTERVAL_FIELD, EXECUTE_AT, LAST_EXECUTED FROM information_schema.EVENTS WHERE EVENT_SCHEMA = {s} ORDER BY EVENT_NAME"),
                ("Ddl", $"SHOW CREATE DATABASE {Name(Schema)}"),
            ];
        }

        var where = $"TABLE_SCHEMA = {s} AND TABLE_NAME = {Literal(table)}";
        return
        [
            ("Info", $"SELECT TABLE_TYPE, ENGINE, ROW_FORMAT, TABLE_ROWS, AVG_ROW_LENGTH, DATA_LENGTH, INDEX_LENGTH, DATA_FREE, AUTO_INCREMENT, CREATE_TIME, UPDATE_TIME, " +
                $"TABLE_COLLATION, CREATE_OPTIONS, TABLE_COMMENT FROM information_schema.TABLES WHERE {where}"),
            ("Columns", $"SELECT COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, COLUMN_DEFAULT, COLUMN_KEY, EXTRA, CHARACTER_SET_NAME, COLLATION_NAME, COLUMN_COMMENT FROM information_schema.COLUMNS " +
                $"WHERE {where} ORDER BY ORDINAL_POSITION"),
            ("Indexes", $"SELECT INDEX_NAME, NON_UNIQUE, GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX) AS COLUMNS, INDEX_TYPE, MAX(CARDINALITY) AS CARDINALITY, INDEX_COMMENT " +
                $"FROM information_schema.STATISTICS WHERE {where} GROUP BY INDEX_NAME, NON_UNIQUE, INDEX_TYPE, INDEX_COMMENT ORDER BY INDEX_NAME"),
            ("ForeignKeys", ForeignKeys($"k.TABLE_SCHEMA = {s} AND k.TABLE_NAME = {Literal(table)}")),
            ("Triggers", $"SELECT TRIGGER_NAME, ACTION_TIMING, EVENT_MANIPULATION, ACTION_STATEMENT, DEFINER FROM information_schema.TRIGGERS " +
                $"WHERE EVENT_OBJECT_SCHEMA = {s} AND EVENT_OBJECT_TABLE = {Literal(table)} ORDER BY TRIGGER_NAME"),
            ("Partitions", $"SELECT PARTITION_NAME, SUBPARTITION_NAME, PARTITION_METHOD, PARTITION_EXPRESSION, PARTITION_DESCRIPTION, TABLE_ROWS, DATA_LENGTH " +
                $"FROM information_schema.PARTITIONS WHERE {where} AND PARTITION_NAME IS NOT NULL ORDER BY PARTITION_ORDINAL_POSITION, SUBPARTITION_ORDINAL_POSITION"),
            ("Ddl", $"SHOW CREATE TABLE {Name(Schema)}.{Name(table)}"),
        ];
    }

    private static string ForeignKeys(string where) =>
        "SELECT k.TABLE_NAME, k.CONSTRAINT_NAME, GROUP_CONCAT(k.COLUMN_NAME ORDER BY k.ORDINAL_POSITION) AS COLUMNS, k.REFERENCED_TABLE_SCHEMA, k.REFERENCED_TABLE_NAME, " +
        "GROUP_CONCAT(k.REFERENCED_COLUMN_NAME ORDER BY k.ORDINAL_POSITION) AS REFERENCED_COLUMNS, r.UPDATE_RULE, r.DELETE_RULE FROM information_schema.KEY_COLUMN_USAGE k " +
        "JOIN information_schema.REFERENTIAL_CONSTRAINTS r ON r.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME AND r.TABLE_NAME = k.TABLE_NAME " +
        $"WHERE {where} AND k.REFERENCED_TABLE_NAME IS NOT NULL GROUP BY k.TABLE_NAME, k.CONSTRAINT_NAME, k.REFERENCED_TABLE_SCHEMA, k.REFERENCED_TABLE_NAME, r.UPDATE_RULE, r.DELETE_RULE " +
        "ORDER BY k.TABLE_NAME, k.CONSTRAINT_NAME";

    protected override async Task LoadAsync()
    {
        var session = await SessionAsync().ConfigureAwait(true);
        var selected = SelectedTab?.Key;
        var tabs = new List<InspectorTab>();
        foreach (var (key, sql) in Queries())
        {
            var table = await MySqlQueries.TableAsync(session, sql).ConfigureAwait(true);
            tabs.Add(key switch
            {
                "Ddl" => new InspectorTab(key, TextTable.Empty, string.Concat(table.Rows.Take(1).Select(r => r[^1]))), // empty text without a row
                "Info" => new InspectorTab(key, new TextTable([Loc.Instance["Inspector.Property"], Loc.Instance["Inspector.Value"]],
                    [.. table.Columns.Select((c, i) => new[] { c, string.Concat(table.Rows.Take(1).Select(r => r[i])) })])),
                _ => new InspectorTab(key, table),
            });
        }

        Tabs.Clear();
        foreach (var tab in tabs)
        {
            Tabs.Add(tab);
        }

        SelectedTab = Tabs.FirstOrDefault(t => t.Key == selected) ?? Tabs[0];
    }

    /// <summary>Updates the index statistics of the table (every table of the schema in the schema inspector) and reads the pages again.</summary>
    [RelayCommand]
    public async Task AnalyzeAsync()
    {
        IsBusy = true;
        try
        {
            var session = await SessionAsync().ConfigureAwait(true);
            IReadOnlyList<string> tables = TableName is { } table
                ? [table]
                : [.. (await MySqlQueries.TableAsync(session, $"SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = {Literal(Schema)} AND TABLE_TYPE = 'BASE TABLE' ORDER BY TABLE_NAME")
                    .ConfigureAwait(true)).Rows.Select(r => r[0])];
            if (tables.Count == 0)
            {
                Status = Loc.Instance["Inspector.NothingToAnalyze"];
                StatusIsError = false;
                return;
            }

            var result = await MySqlQueries.TableAsync(session, "ANALYZE TABLE " + string.Join(", ", tables.Select(t => $"{Name(Schema)}.{Name(t)}"))).ConfigureAwait(true);
            await LoadAsync().ConfigureAwait(true);
            Status = string.Join("; ", result.Rows.Select(r => $"{r[0]}: {r[^1]}"));
            StatusIsError = result.Rows.Any(r => r[2] is "Error");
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

    /// <summary>Opens the form for a new index of the table (from the explorer's model of the table).</summary>
    [RelayCommand]
    public void CreateIndex()
    {
        if (TableName is not { } table || FindTable?.Invoke(Schema, table) is not { } model || Services.Drivers.Get(Source.DriverId).Designer is not { } designer)
        {
            Status = Loc.Instance["Inspector.TableNotLoaded"];
            StatusIsError = true;
            return;
        }

        DesignRequested?.Invoke(this, new DesignRequest(Source with { Database = Schema }, designer, designer.NewForm("index", model)));
    }

    /// <summary>Opens the table inspector of the table selected on the tables page.</summary>
    [RelayCommand]
    public void InspectTable()
    {
        if (SelectedTab?.Key == "Tables" && SelectedRows.FirstOrDefault() is [var table, ..])
        {
            TableRequested?.Invoke(this, table);
        }
        else
        {
            Status = Loc.Instance["Inspector.ChooseTable"];
            StatusIsError = false;
        }
    }
}
