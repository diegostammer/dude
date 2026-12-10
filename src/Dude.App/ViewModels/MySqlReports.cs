using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>A report the reports tab offers: its title, the query behind it, and whether it is a log read by pages.</summary>
public sealed record ReportChoice(string Title, string Sql, bool IsLog = false, string? OrderBy = null)
{
    public override string ToString() => Title;
}

/// <summary>
/// Reports on a MySQL or MariaDB server from the sys schema (memory, I/O hot spots, costly statements, schema and
/// index statistics, waits, InnoDB, users), unused indexes and full table scans, and the error, slow and general
/// logs read page by page; rows are copied or saved to a file, and the query behind a report copied.
/// </summary>
public sealed partial class MySqlReportsViewModel : AdminDocument
{
    public const string KindName = "reports";

    /// <summary>Rows per page.</summary>
    internal const int PageSize = 100;

    /// <summary>The sys schema views offered as reports, by what they tell.</summary>
    internal static readonly string[] SysReports =
    [
        "host_summary", "user_summary", "user_summary_by_statement_type", "memory_global_by_current_bytes", "memory_by_user_by_current_bytes",
        "io_global_by_file_by_bytes", "io_global_by_wait_by_latency", "latest_file_io", "statement_analysis", "statements_with_errors_or_warnings",
        "statements_with_temp_tables", "statements_with_sorting", "statements_with_runtimes_in_95th_percentile", "schema_table_statistics",
        "schema_index_statistics", "schema_object_overview", "schema_auto_increment_columns", "schema_redundant_indexes", "waits_global_by_latency",
        "wait_classes_global_by_avg_latency", "innodb_buffer_stats_by_schema", "innodb_lock_waits", "processlist",
    ];

    public MySqlReportsViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("Reports.Title", source.Name))
    {
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("Reports.Title", source.Name);

    public ObservableCollection<ReportChoice> Reports { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLog))]
    public partial ReportChoice? Report { get; set; }

    /// <summary>A log is read newest first, a page at a time.</summary>
    public bool IsLog => Report?.IsLog == true;

    [ObservableProperty]
    public partial TextTable Table { get; private set; } = TextTable.Empty;

    /// <summary>The rows the user selected in the grid (copied instead of all when there are any).</summary>
    public List<string[]> SelectedRows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageText), nameof(CanGoBack))]
    public partial int Page { get; set; }

    [ObservableProperty]
    public partial bool CanGoForward { get; private set; }

    public bool CanGoBack => Page > 0;

    public string PageText => Loc.Instance.Format("Reports.Page", Page + 1);

    /// <summary>The server has no sys schema: the reports need it installed.</summary>
    [ObservableProperty]
    public partial bool SysMissing { get; private set; }

    /// <summary>Chooses a file to save to (title, suggested name); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? SaveFile { get; set; }

    /// <summary>Chooses a file to open (title); null when cancelled.</summary>
    public Func<string, Task<string?>>? PickFile { get; set; }

    /// <summary>Raised to put text on the clipboard.</summary>
    public event EventHandler<string>? CopyRequested;

    /// <summary>The read of the report last chosen (awaited by a reload so its status comes last).</summary>
    private Task _showing = Task.CompletedTask;

    partial void OnReportChanged(ReportChoice? value)
    {
        Page = 0;
        _showing = ShowAsync();
    }

    protected override async Task LoadAsync()
    {
        var session = await SessionAsync().ConfigureAwait(true);
        var schemas = (await MySqlQueries.TableAsync(session, "SHOW DATABASES").ConfigureAwait(true)).Rows.Select(r => r[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        SysMissing = !schemas.Contains("sys");
        var server = session.Server;
        var loc = Loc.Instance;
        var reports = new List<ReportChoice>
        {
            new(loc["Reports.UnusedIndexes"], "SELECT * FROM sys.schema_unused_indexes"),
            new(loc["Reports.FullScanStatements"], "SELECT * FROM sys.statements_with_full_table_scans"),
            new(loc["Reports.FullScanTables"], "SELECT * FROM sys.schema_tables_with_full_table_scans"),
        };
        reports.AddRange(SysReports.Select(r => new ReportChoice("sys." + r, $"SELECT * FROM sys.{r}")));
        if (SysMissing)
        {
            reports.Clear();
        }

        if (server.Product == "MySQL" && server.Version >= new Version(8, 0, 22))
        {
            reports.Add(new(loc["Reports.ErrorLog"], "SELECT LOGGED, PRIO, ERROR_CODE, SUBSYSTEM, DATA FROM performance_schema.error_log", true, "LOGGED DESC"));
        }

        reports.Add(new(loc["Reports.SlowLog"], "SELECT start_time, user_host, query_time, lock_time, rows_sent, rows_examined, db, CONVERT(sql_text USING utf8mb4) AS sql_text FROM mysql.slow_log", true, "start_time DESC"));
        reports.Add(new(loc["Reports.GeneralLog"], "SELECT event_time, user_host, thread_id, command_type, CONVERT(argument USING utf8mb4) AS argument FROM mysql.general_log", true, "event_time DESC"));
        var current = Report?.Title;
        Reports.Clear();
        foreach (var report in reports)
        {
            Reports.Add(report);
        }

        var wanted = Reports.FirstOrDefault(r => r.Title == current) ?? Reports[0];
        if (wanted == Report)
        {
            await ShowAsync().ConfigureAwait(true);
        }
        else
        {
            Report = wanted;
            await _showing.ConfigureAwait(true);
        }
    }

    /// <summary>The query that reads the shown page.</summary>
    internal string? PageSql() => Report is not { } report ? null
        : report.IsLog ? $"{report.Sql} ORDER BY {report.OrderBy} LIMIT {PageSize + 1} OFFSET {(Page * PageSize).ToString(CultureInfo.InvariantCulture)}"
        : $"{report.Sql} LIMIT 1000";

    private async Task ShowAsync()
    {
        if (PageSql() is not { } sql)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var table = await MySqlQueries.TableAsync(await SessionAsync().ConfigureAwait(true), sql).ConfigureAwait(true);
            CanGoForward = IsLog && table.Rows.Count > PageSize;
            Table = CanGoForward ? table with { Rows = [.. table.Rows.Take(PageSize)] } : table;
            Status = Loc.Instance.Format("Reports.Rows", Table.Rows.Count);
            StatusIsError = false;
        }
        catch (InvalidOperationException e)
        {
            Table = TextTable.Empty;
            CanGoForward = false;
            Status = e.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public Task NextPage()
    {
        if (!CanGoForward)
        {
            return Task.CompletedTask;
        }

        Page++;
        return ShowAsync();
    }

    [RelayCommand]
    public Task PreviousPage()
    {
        if (!CanGoBack)
        {
            return Task.CompletedTask;
        }

        Page--;
        return ShowAsync();
    }

    /// <summary>The selected rows (or all shown) as tab-separated text with a header line.</summary>
    [RelayCommand]
    public void CopyRows() => CopyRequested?.Invoke(this, (SelectedRows.Count > 0 ? Table with { Rows = [.. SelectedRows] } : Table).ToTsv());

    /// <summary>The query behind the report.</summary>
    [RelayCommand]
    public void CopyQuery()
    {
        if (PageSql() is { } sql)
        {
            CopyRequested?.Invoke(this, sql);
        }
    }

    /// <summary>Saves the shown rows as a CSV file.</summary>
    [RelayCommand]
    public async Task Export()
    {
        if (Report is not { } report || SaveFile is null
            || await SaveFile(Loc.Instance["Reports.Export"], string.Concat(report.Title.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_') + ".csv").ConfigureAwait(true) is not { } path)
        {
            return;
        }

        await File.WriteAllTextAsync(path, Table.ToCsv(), new UTF8Encoding(false)).ConfigureAwait(true);
        Status = Loc.Instance.Format("Reports.Saved", path);
        StatusIsError = false;
    }

    /// <summary>Runs an installer script for the sys schema (or any script with DELIMITER changes) chosen by the user.</summary>
    [RelayCommand]
    public async Task InstallSys()
    {
        if (PickFile is null || await PickFile(Loc.Instance["Reports.InstallSys"]).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        var statements = ScriptStatements(await File.ReadAllTextAsync(path).ConfigureAwait(true));
        if (Confirm is { } confirm && !await confirm(Loc.Instance["Reports.InstallSys"], Loc.Instance.Format("Reports.InstallConfirm", statements.Count, path)).ConfigureAwait(true))
        {
            return;
        }

        try
        {
            var session = await SessionAsync().ConfigureAwait(true);
            foreach (var statement in statements)
            {
                await ObjectSql.QueryAsync(session, statement).ConfigureAwait(true);
            }
        }
        catch (InvalidOperationException e)
        {
            Status = e.Message;
            StatusIsError = true;
            return;
        }

        await RefreshAsync().ConfigureAwait(true);
        Status = Loc.Instance.Format("Admin.Done", statements.Count);
    }

    /// <summary>Splits a mysql-client script into statements, following DELIMITER lines (as the installers write them).</summary>
    internal static List<string> ScriptStatements(string script)
    {
        var statements = new List<string>();
        var delimiter = ";";
        var current = new StringBuilder();
        foreach (var raw in script.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.TrimEnd();
            if (current.Length == 0 && line.TrimStart().StartsWith("DELIMITER ", StringComparison.OrdinalIgnoreCase))
            {
                delimiter = line.TrimStart()[10..].Trim();
                continue;
            }

            if (current.Length == 0 && (line.Length == 0 || line.TrimStart().StartsWith("--", StringComparison.Ordinal)))
            {
                continue;
            }

            if (line.EndsWith(delimiter, StringComparison.Ordinal))
            {
                current.Append(line.AsSpan(0, line.Length - delimiter.Length));
                var statement = current.ToString().Trim();
                if (statement.Length > 0)
                {
                    statements.Add(statement);
                }

                current.Clear();
            }
            else
            {
                current.Append(line).Append('\n');
            }
        }

        var last = current.ToString().Trim();
        if (last.Length > 0)
        {
            statements.Add(last);
        }

        return statements;
    }
}

/// <summary>What a table maintenance run does.</summary>
public enum MaintenanceOperation
{
    Optimize,
    Check,
    Analyze,
    Repair,
    Checksum,
}

/// <summary>
/// Table maintenance on a MySQL or MariaDB database: the tables ticked are optimized, checked (quick, fast, medium,
/// extended or changed only), analyzed, repaired or checksummed in one statement, and the server's answer per table shown.
/// </summary>
public sealed partial class MySqlMaintenanceViewModel : AdminDocument
{
    public const string KindName = "table-maintenance";

    public MySqlMaintenanceViewModel(AppServices services, DataSource source, string? database, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("Maintenance.Title", source.Name))
    {
        Database = database;
        CheckModes = ["", "QUICK", "FAST", "MEDIUM", "EXTENDED", "CHANGED"];
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("Maintenance.Title", source.Name);

    public ObservableCollection<string> Databases { get; } = [];

    [ObservableProperty]
    public partial string? Database { get; set; }

    /// <summary>The database's tables, ticked to take part.</summary>
    public ObservableCollection<GrantChoice> Tables { get; } = [];

    /// <summary>How thoroughly CHECK TABLE looks (empty: the server's default).</summary>
    public IReadOnlyList<string> CheckModes { get; }

    [ObservableProperty]
    public partial string CheckMode { get; set; } = string.Empty;

    /// <summary>Keeps OPTIMIZE, ANALYZE and REPAIR out of the binary log (replicas do not repeat them).</summary>
    [ObservableProperty]
    public partial bool Local { get; set; }

    /// <summary>REPAIR … EXTENDED rebuilds the index row by row.</summary>
    [ObservableProperty]
    public partial bool ExtendedRepair { get; set; }

    [ObservableProperty]
    public partial TextTable Results { get; private set; } = TextTable.Empty;

    /// <summary>The load of the tables the last database choice started.</summary>
    private Task _tablesLoad = Task.CompletedTask;

    partial void OnDatabaseChanged(string? value) => _tablesLoad = LoadTablesAsync();

    protected override async Task LoadAsync()
    {
        var session = await SessionAsync().ConfigureAwait(true);
        var databases = (await MySqlQueries.TableAsync(session, "SHOW DATABASES").ConfigureAwait(true)).Rows.Select(r => r[0]).ToList();
        var wanted = Database; // the list below may clear the choice while it refills
        Databases.Clear();
        foreach (var database in databases)
        {
            Databases.Add(database);
        }

        var chosen = wanted is not null && Databases.Contains(wanted)
            ? wanted
            : Databases.FirstOrDefault(d => d is not ("information_schema" or "mysql" or "performance_schema" or "sys")) ?? Databases.FirstOrDefault();
        if (Database == chosen)
        {
            await LoadTablesAsync().ConfigureAwait(true);
        }
        else
        {
            Database = chosen;
        }
    }

    private async Task LoadTablesAsync()
    {
        if (Database is not { } database)
        {
            return;
        }

        var tables = await MySqlQueries.TableAsync(await SessionAsync().ConfigureAwait(true),
            $"SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = {Dialect.StringLiteral(database)} AND TABLE_TYPE = 'BASE TABLE' ORDER BY 1").ConfigureAwait(true);
        Tables.Clear();
        foreach (var table in tables.Rows)
        {
            Tables.Add(new GrantChoice(table[0], false));
        }

        await LoadTriggersAsync(database).ConfigureAwait(true);
    }

    [RelayCommand]
    public void SelectAll() => Tick(true);

    [RelayCommand]
    public void SelectNone() => Tick(false);

    private void Tick(bool value)
    {
        foreach (var table in Tables)
        {
            table.IsChecked = value;
        }
    }

    /// <summary>The statement for the ticked tables, or null when none is ticked.</summary>
    internal string? Statement(MaintenanceOperation operation)
    {
        var names = Tables.Where(t => t.IsChecked).Select(t => $"{Dialect.Quote(Database!)}.{Dialect.Quote(t.Name)}").ToList();
        if (names.Count == 0)
        {
            return null;
        }

        var list = string.Join(", ", names);
        var local = Local ? "NO_WRITE_TO_BINLOG " : string.Empty;
        return operation switch
        {
            MaintenanceOperation.Optimize => $"OPTIMIZE {local}TABLE {list}",
            MaintenanceOperation.Check => $"CHECK TABLE {list}{(CheckMode.Length > 0 ? " " + CheckMode : string.Empty)}",
            MaintenanceOperation.Analyze => $"ANALYZE {local}TABLE {list}",
            MaintenanceOperation.Repair => $"REPAIR {local}TABLE {list}{(ExtendedRepair ? " EXTENDED" : string.Empty)}",
            _ => $"CHECKSUM TABLE {list}",
        };
    }

    [RelayCommand]
    public Task Run(MaintenanceOperation operation)
    {
        LastOperation = operation;
        return RunMaintenanceAsync(Statement(operation));
    }

    private async Task RunMaintenanceAsync(string? statement)
    {
        if (statement is null)
        {
            Status = Loc.Instance["Maintenance.NoTables"];
            StatusIsError = true;
            return;
        }

        if (Confirm is { } confirm && !await confirm(Loc.Instance["Maintenance.Run"], Loc.Instance.Format("Explorer.RunConfirm", statement)).ConfigureAwait(true))
        {
            return;
        }

        IsBusy = true;
        try
        {
            Results = await MySqlQueries.TableAsync(await SessionAsync().ConfigureAwait(true), statement).ConfigureAwait(true);
            Status = statement;
            StatusIsError = false;
        }
        catch (InvalidOperationException e)
        {
            Status = e.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
