using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Monitoring;
using Dude.Sdk.Sessions;

namespace Dude.App.ViewModels;

/// <summary>Rows of text under column headers: a report, a log page or the results of a maintenance run.</summary>
public sealed record TextTable(IReadOnlyList<string> Columns, IReadOnlyList<string[]> Rows)
{
    public static TextTable Empty { get; } = new([], []);

    /// <summary>Tab-separated, with a header line (what "copy" puts on the clipboard).</summary>
    public string ToTsv() => string.Join('\n', Rows.Select(r => string.Join('\t', r)).Prepend(string.Join('\t', Columns)));

    /// <summary>Comma-separated with quotes where needed, for saving to a file.</summary>
    public string ToCsv()
    {
        static string Cell(string value) => value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
        return string.Join("\r\n", Rows.Select(r => string.Join(',', r.Select(Cell))).Prepend(string.Join(',', Columns.Select(Cell)))) + "\r\n";
    }
}

/// <summary>Queries the MySQL tools run on their own sessions.</summary>
public static class MySqlQueries
{
    /// <summary>The first result set of <paramref name="sql"/> as text (NULL as empty text), with its column names.</summary>
    public static async Task<TextTable> TableAsync(IDbSession session, string sql, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        IReadOnlyList<string> columns = [];
        var rows = new List<string[]>();
        await foreach (var e in session.ExecuteAsync(sql, new ExecutionOptions { SavepointOnError = false }, cancellationToken).ConfigureAwait(true))
        {
            switch (e)
            {
                case ResultSetStarted { Index: 0 } started:
                    columns = [.. started.Columns.Select(c => c.Name)];
                    break;
                case RowsChunk { ResultIndex: 0 } chunk:
                    rows.AddRange(chunk.Rows.Select(r => r.Select(Text).ToArray()));
                    break;
                case RequestCompleted { Error: { } error }:
                    throw new InvalidOperationException(error.Text);
            }
        }

        return new TextTable(columns, rows);
    }

    /// <summary>A value as the tools show it: invariant numbers, bytes as hex, NULL as empty text.</summary>
    public static string Text(object? value) => value switch
    {
        null => string.Empty,
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        DateTime time => time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>A table as aligned text columns under a header, as the mysql client prints it.</summary>
    public static string Aligned(TextTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var widths = table.Columns.Select((c, i) => Math.Max(c.Length, table.Rows.Select(r => r[i].Length).DefaultIfEmpty(0).Max())).ToList();
        string Line(IReadOnlyList<string> cells) => string.Join(" | ", cells.Select((c, i) => c.PadRight(widths[i]))).TrimEnd();
        return string.Join('\n', table.Rows.Select(Line).Prepend(string.Join("-+-", widths.Select(w => new string('-', w)))).Prepend(Line(table.Columns)));
    }

    /// <summary>Name/value rows (SHOW … VARIABLES, SHOW … STATUS) as a dictionary.</summary>
    public static async Task<Dictionary<string, string>> PairsAsync(IDbSession session, string sql)
    {
        var table = await TableAsync(session, sql).ConfigureAwait(true);
        var pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in table.Rows)
        {
            pairs[row[0]] = row[1];
        }

        return pairs;
    }

    /// <summary>A counter as a number (0 when missing or not a number).</summary>
    public static double Number(IReadOnlyDictionary<string, string> values, string name) =>
        values.TryGetValue(name, out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
}

/// <summary>A section of the server status page: a title and its name/value rows.</summary>
public sealed record StatusSection(string Title, IReadOnlyList<PropertyRow> Rows);

/// <summary>
/// A MySQL or MariaDB server at a glance: whether it runs, its version and features, its folders, replication and
/// security settings, and small charts of connections, traffic, statements and the InnoDB buffer pool.
/// </summary>
public sealed partial class ServerStatusViewModel : MonitorDocument
{
    public const string KindName = "server-status";

    private Dictionary<string, string>? _last;
    private DateTime _lastAt;

    public ServerStatusViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id, Loc.Instance.Format("Status.Title", source.Name))
    {
        Tiles =
        [
            new("connections", Loc.Instance["Monitor.Connections"]),
            new("traffic", Loc.Instance["Status.Traffic"]),
            new("queries", Loc.Instance["Status.QueriesPerSecond"]),
            new("buffer", Loc.Instance["Status.BufferUsage"]),
            new("hits", Loc.Instance["Status.HitRate"]),
        ];
    }

    protected override string TitleFor(DataSource source) => Loc.Instance.Format("Status.Title", source.Name);

    public IReadOnlyList<MetricTile> Tiles { get; }

    public ObservableCollection<StatusSection> Sections { get; } = [];

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    protected override async Task LoadAsync(IServerMonitor monitor)
    {
        var session = await SessionAsync().ConfigureAwait(true);
        var variables = await MySqlQueries.PairsAsync(session, "SHOW GLOBAL VARIABLES").ConfigureAwait(true);
        var status = await MySqlQueries.PairsAsync(session, "SHOW GLOBAL STATUS").ConfigureAwait(true);
        var replica = await ReplicaAsync(session).ConfigureAwait(true);
        IsRunning = true;
        Show(variables, status, replica, DateTime.UtcNow);
    }

    /// <summary>The replica status row (empty when the server replicates from nobody).</summary>
    private static async Task<IReadOnlyDictionary<string, string>> ReplicaAsync(IDbSession session)
    {
        TextTable table;
        try
        {
            table = await MySqlQueries.TableAsync(session, "SHOW REPLICA STATUS").ConfigureAwait(true);
        }
        catch (InvalidOperationException)
        {
            table = await MySqlQueries.TableAsync(session, "SHOW SLAVE STATUS").ConfigureAwait(true);
        }

        return table.Rows.Count == 0 ? new Dictionary<string, string>() : table.Columns.Zip(table.Rows[0]).ToDictionary(p => p.First, p => p.Second, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Fills the sections and moves the charts on with the values read at <paramref name="at"/>.</summary>
    internal void Show(IReadOnlyDictionary<string, string> v, IReadOnlyDictionary<string, string> s, IReadOnlyDictionary<string, string> replica, DateTime at)
    {
        var loc = Loc.Instance;

        // Rows carry the server's own variable and plugin names, as its documentation and option files spell them.
        PropertyRow Row(string name) => new(name, v.TryGetValue(name, out var value) && value.Length > 0 ? value : "–");
        PropertyRow Plugin(string prefix) => new(prefix, v.Keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) ? loc["Status.Installed"] : loc["Status.NotInstalled"]);
        Sections.Clear();
        Sections.Add(new StatusSection(loc["Status.Server"],
        [
            new(loc["Status.Running"], loc["Common.Yes"]),
            new(loc["Monitor.Uptime"], TimeSpan.FromSeconds(MySqlQueries.Number(s, "Uptime")).ToString("g", CultureInfo.CurrentCulture)),
            Row("version"), Row("version_comment"), Row("hostname"), Row("port"), Row("socket"), Row("server_id"),
        ]));
        Sections.Add(new StatusSection(loc["Status.Features"],
        [
            Row("performance_schema"), Row("thread_handling"), Row("have_ssl"), Row("log_bin"), Row("gtid_mode"), Row("event_scheduler"),
            Plugin("validate_password"), Plugin("rpl_semi_sync"), Plugin("audit_log"), Plugin("mysql_firewall"),
        ]));
        Sections.Add(new StatusSection(loc["Status.Directories"],
        [
            Row("basedir"), Row("datadir"), Row("plugin_dir"), Row("tmpdir"), Row("log_error"), Row("general_log_file"), Row("slow_query_log_file"), Row("secure_file_priv"),
        ]));
        Sections.Add(new StatusSection(loc["Status.Replication"],
        [
            Row("binlog_format"), Row("read_only"),
            new(loc["Status.Source"], replica.Count == 0 ? loc["Status.NotReplica"]
                : (replica.GetValueOrDefault("Source_Host") ?? replica.GetValueOrDefault("Master_Host") ?? "–") + ":" + (replica.GetValueOrDefault("Source_Port") ?? replica.GetValueOrDefault("Master_Port"))),
        ]));
        Sections.Add(new StatusSection(loc["Status.Security"],
        [
            Row("require_secure_transport"), Row(v.ContainsKey("authentication_policy") ? "authentication_policy" : "default_authentication_plugin"),
            Row("tls_version"), Row("ssl_ca"), Row("ssl_cert"), Row("local_infile"),
        ]));
        var seconds = _last is null ? 0 : (at - _lastAt).TotalSeconds;
        double Rate(params string[] names) => seconds <= 0 ? 0 : names.Sum(n => MySqlQueries.Number(s, n) - MySqlQueries.Number(_last!, n)) / seconds;
        var max = MySqlQueries.Number(v, "max_connections");
        var connected = MySqlQueries.Number(s, "Threads_connected");
        Tiles[0].Add(connected, $"{connected.ToString("N0", CultureInfo.CurrentCulture)} / {max.ToString("N0", CultureInfo.CurrentCulture)}");
        var traffic = Rate("Bytes_received", "Bytes_sent");
        Tiles[1].Add(traffic, PropertiesToolViewModel.FormatBytes(traffic) + "/s");
        var queries = Rate("Questions");
        Tiles[2].Add(queries, queries.ToString("0.#", CultureInfo.CurrentCulture));
        var pages = MySqlQueries.Number(s, "Innodb_buffer_pool_pages_total");
        var usage = pages == 0 ? 0 : (pages - MySqlQueries.Number(s, "Innodb_buffer_pool_pages_free")) * 100 / pages;
        Tiles[3].Add(usage, usage.ToString("0.#", CultureInfo.CurrentCulture) + " %");
        var requests = MySqlQueries.Number(s, "Innodb_buffer_pool_read_requests");
        var hits = requests == 0 ? 100 : (requests - MySqlQueries.Number(s, "Innodb_buffer_pool_reads")) * 100 / requests;
        Tiles[4].Add(hits, hits.ToString("0.##", CultureInfo.CurrentCulture) + " %");
        _last = new Dictionary<string, string>(s, StringComparer.OrdinalIgnoreCase);
        _lastAt = at;
    }
}

/// <summary>Counts of one kind of statement since the server started (Com_select, Com_insert, …).</summary>
public sealed record CommandStatistic(string Name, double Count, double Share)
{
    public string CountText => Count.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>The bar's length in percent of the busiest command.</summary>
    public double Percent => Share * 100;
}

/// <summary>
/// Live graphs of a MySQL server: network traffic, connections, statement rates and the InnoDB buffer pool and I/O,
/// with totals and per-second detail in their tooltips, and the counts of each kind of statement as bars.
/// </summary>
public sealed partial class PerformanceDashboardViewModel : MonitorDocument
{
    public const string KindName = "performance";

    /// <summary>Each graph: its key, the counters it adds up, whether it is a rate (per second) or a level, and its unit.</summary>
    internal static readonly (string Key, string[] Counters, bool Rate, string Unit)[] Graphs =
    [
        ("Perf.Incoming", ["Bytes_received"], true, "B"),
        ("Perf.Outgoing", ["Bytes_sent"], true, "B"),
        ("Perf.Connected", ["Threads_connected"], false, ""),
        ("Perf.Running", ["Threads_running"], false, ""),
        ("Perf.NewConnections", ["Connections"], true, ""),
        ("Perf.Questions", ["Questions"], true, ""),
        ("SELECT", ["Com_select"], true, ""),
        ("INSERT", ["Com_insert", "Com_insert_select"], true, ""),
        ("UPDATE", ["Com_update", "Com_update_multi"], true, ""),
        ("DELETE", ["Com_delete", "Com_delete_multi"], true, ""),
        ("Perf.BufferUsage", ["Innodb_buffer_pool_pages_data"], false, "%"),
        ("Perf.DiskReads", ["Innodb_buffer_pool_reads"], true, ""),
        ("Perf.WriteRequests", ["Innodb_buffer_pool_write_requests"], true, ""),
        ("Perf.DataRead", ["Innodb_data_read"], true, "B"),
        ("Perf.DataWritten", ["Innodb_data_written"], true, "B"),
    ];

    private Dictionary<string, string>? _last;
    private DateTime _lastAt;

    public PerformanceDashboardViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id, Loc.Instance.Format("Perf.Title", source.Name))
    {
        Tiles = [.. Graphs.Select(g => new MetricTile(g.Key, g.Key.StartsWith("Perf.", StringComparison.Ordinal) ? Loc.Instance[g.Key] : g.Key))];
    }

    protected override string TitleFor(DataSource source) => Loc.Instance.Format("Perf.Title", source.Name);

    public IReadOnlyList<MetricTile> Tiles { get; }

    /// <summary>The busiest kinds of statement since the server started.</summary>
    public ObservableCollection<CommandStatistic> Commands { get; } = [];

    protected override async Task LoadAsync(IServerMonitor monitor)
    {
        var session = await SessionAsync().ConfigureAwait(true);
        Show(await MySqlQueries.PairsAsync(session, "SHOW GLOBAL STATUS").ConfigureAwait(true), DateTime.UtcNow);
    }

    /// <summary>Moves every graph on with the counters read at <paramref name="at"/>, and redraws the command bars.</summary>
    internal void Show(IReadOnlyDictionary<string, string> status, DateTime at)
    {
        var seconds = _last is null ? 0 : (at - _lastAt).TotalSeconds;
        foreach (var ((key, counters, rate, unit), tile) in Graphs.Zip(Tiles))
        {
            var total = counters.Sum(c => MySqlQueries.Number(status, c));
            double value;
            if (unit == "%")
            {
                var pages = MySqlQueries.Number(status, "Innodb_buffer_pool_pages_total");
                value = pages == 0 ? 0 : total * 100 / pages;
            }
            else
            {
                value = !rate ? total : seconds <= 0 ? 0 : (total - counters.Sum(c => MySqlQueries.Number(_last!, c))) / seconds;
            }

            string Format(double number) => unit switch
            {
                "B" => PropertiesToolViewModel.FormatBytes(number),
                "%" => number.ToString("0.#", CultureInfo.CurrentCulture) + " %",
                _ => number.ToString(rate ? "0.#" : "N0", CultureInfo.CurrentCulture),
            };

            tile.Add(value, rate ? Format(value) + "/s" : Format(value));
            tile.Detail = rate
                ? Loc.Instance.Format("Perf.RateDetail", Format(total), Format(value))
                : Loc.Instance.Format("Perf.LevelDetail", Format(value), Format(tile.History.Count == 0 ? value : tile.History.Max()));
        }

        var commands = status.Where(p => p.Key.StartsWith("Com_", StringComparison.OrdinalIgnoreCase) && !p.Key.StartsWith("Com_stmt", StringComparison.OrdinalIgnoreCase))
            .Select(p => (Name: p.Key[4..].Replace('_', ' '), Count: MySqlQueries.Number(status, p.Key)))
            .Where(c => c.Count > 0).OrderByDescending(c => c.Count).ThenBy(c => c.Name, StringComparer.Ordinal).Take(15).ToList();
        Commands.Clear();
        foreach (var (name, count) in commands)
        {
            Commands.Add(new CommandStatistic(name.ToUpperInvariant(), count, count / commands[0].Count));
        }

        _last = new Dictionary<string, string>(status, StringComparer.OrdinalIgnoreCase);
        _lastAt = at;
    }
}

/// <summary>A server variable as a row: its value at a scope, and whether it is persisted.</summary>
public sealed record ServerVariableRow(ServerVariable Variable, bool Persisted)
{
    public string Name => Variable.Name;

    public string Value => Variable.Value;

    public string Scope => Variable.Scope;

    public string Category => Variable.Category ?? string.Empty;

    public string PersistedText => Persisted ? Loc.Instance["Common.Yes"] : string.Empty;
}

/// <summary>Where a new value of a variable goes.</summary>
public enum VariableScope
{
    Session,
    Global,

    /// <summary>Global now and kept across restarts (SET PERSIST, MySQL 8.0+).</summary>
    Persist,

    /// <summary>Kept for the next start only (SET PERSIST_ONLY).</summary>
    PersistOnly,
}

/// <summary>
/// The server's system or status variables: filtered by name or by group (the built-in ones, by name prefix, and the
/// user's own), edited at session or global scope or persisted across restarts, and copied to the clipboard.
/// </summary>
public sealed partial class ServerVariablesViewModel : MonitorDocument
{
    public const string KindName = "variables";

    /// <summary>Where the user's own variable groups are kept (group name → comma-separated variable names).</summary>
    internal const string GroupsKey = "variable-groups";

    private IReadOnlyList<ServerVariable> _all = [];
    private HashSet<string> _persisted = new(StringComparer.OrdinalIgnoreCase);

    public ServerVariablesViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id, Loc.Instance.Format("Variables.Title", source.Name))
    {
        Kinds = [new(Sdk.Monitoring.VariableKind.Settings, Loc.Instance["Variables.System"]), new(Sdk.Monitoring.VariableKind.Status, Loc.Instance["Variables.Status"])];
        VariableKind = Kinds[0];
        Scopes =
        [
            new(VariableScope.Session, Loc.Instance["Variables.Scope.Session"]), new(VariableScope.Global, Loc.Instance["Variables.Scope.Global"]),
            new(VariableScope.Persist, Loc.Instance["Variables.Scope.Persist"]), new(VariableScope.PersistOnly, Loc.Instance["Variables.Scope.PersistOnly"]),
        ];
        Scope = Scopes[1];
    }

    protected override string TitleFor(DataSource source) => Loc.Instance.Format("Variables.Title", source.Name);

    public IReadOnlyList<Choice<VariableKind>> Kinds { get; }

    /// <summary>System variables or status counters.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSystem))]
    public partial Choice<VariableKind> VariableKind { get; set; }

    /// <summary>System variables can be edited; status counters cannot.</summary>
    public bool IsSystem => VariableKind.Value == Sdk.Monitoring.VariableKind.Settings;

    /// <summary>"All", the built-in groups and the user's own groups.</summary>
    public ObservableCollection<string> Groups { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomGroup))]
    public partial string? Group { get; set; }

    /// <summary>The selected group is one of the user's own.</summary>
    public bool IsCustomGroup => Group is { } group && CustomGroups.ContainsKey(group);

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    public ObservableCollection<ServerVariableRow> Variables { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial ServerVariableRow? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    /// <summary>The value to set.</summary>
    [ObservableProperty]
    public partial string NewValue { get; set; } = string.Empty;

    public IReadOnlyList<Choice<VariableScope>> Scopes { get; }

    [ObservableProperty]
    public partial Choice<VariableScope> Scope { get; set; }

    /// <summary>The server keeps persisted values (MySQL 8.0 and later).</summary>
    [ObservableProperty]
    public partial bool CanPersist { get; private set; }

    /// <summary>Asks for a group name (title, suggestion); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? AskName { get; set; }

    /// <summary>Asks before changing the server (title, message); null answers yes.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Raised to put text on the clipboard.</summary>
    public event EventHandler<string>? CopyRequested;

    private Dictionary<string, List<string>> CustomGroups =>
        Services.SavedTasks.Defaults(GroupsKey).ToDictionary(p => p.Key, p => p.Value.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList(), StringComparer.Ordinal);

    partial void OnVariableKindChanged(Choice<VariableKind> value)
    {
        if (Refreshes > 0)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnGroupChanged(string? value) => ApplyFilter();

    partial void OnFilterChanged(string value) => ApplyFilter();

    partial void OnSelectedChanged(ServerVariableRow? value) => NewValue = value?.Value ?? string.Empty;

    protected override async Task LoadAsync(IServerMonitor monitor)
    {
        _all = await monitor.ListVariablesAsync(VariableKind.Value).ConfigureAwait(true);
        var session = await SessionAsync().ConfigureAwait(true);
        CanPersist = session.Server.Product == "MySQL" && session.Server.AtLeast(8);
        _persisted = CanPersist
            ? [.. (await MySqlQueries.TableAsync(session, "SELECT VARIABLE_NAME FROM performance_schema.persisted_variables").ConfigureAwait(true)).Rows.Select(r => r[0])]
            : [];
        LoadGroups();
        ApplyFilter();
    }

    private void LoadGroups()
    {
        var group = Group;
        Groups.Clear();
        Groups.Add(Loc.Instance["Variables.All"]);
        foreach (var custom in CustomGroups.Keys.Order(StringComparer.Ordinal))
        {
            Groups.Add(custom);
        }

        foreach (var category in _all.Select(v => v.Category ?? string.Empty).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!Groups.Contains(category))
            {
                Groups.Add(category);
            }
        }

        Group = group is not null && Groups.Contains(group) ? group : Groups[0];
    }

    private void ApplyFilter()
    {
        var selected = Selected?.Name;
        var text = Filter.Trim();
        var custom = Group is { } name ? CustomGroups.GetValueOrDefault(name) : null;
        Variables.Clear();
        foreach (var variable in _all.Where(v =>
            (text.Length == 0 || v.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || v.Value.Contains(text, StringComparison.OrdinalIgnoreCase))
            && (Group is null || Group == Loc.Instance["Variables.All"] || (custom is not null ? custom.Contains(v.Name, StringComparer.OrdinalIgnoreCase) : v.Category == Group))))
        {
            Variables.Add(new ServerVariableRow(variable, _persisted.Contains(variable.Name)));
        }

        Selected = Variables.FirstOrDefault(v => v.Name == selected);
    }

    /// <summary>The statement that sets the selected variable to the new value at the chosen scope.</summary>
    internal string? SetStatement()
    {
        if (Selected is not { } row)
        {
            return null;
        }

        var value = NewValue.Trim();
        var literal = value.Length > 0 && (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) || value.ToUpperInvariant() is "ON" or "OFF" or "DEFAULT")
            ? value
            : Dialect.StringLiteral(value);
        var scope = Scope.Value switch
        {
            VariableScope.Session => "SESSION",
            VariableScope.Global => "GLOBAL",
            VariableScope.Persist => "PERSIST",
            _ => "PERSIST_ONLY",
        };
        return $"SET {scope} {row.Name} = {literal}";
    }

    /// <summary>Sets the selected variable (after asking) and reads the variables again.</summary>
    [RelayCommand]
    public Task Apply() => RunAsync(SetStatement());

    /// <summary>Removes the selected variable's persisted value (RESET PERSIST).</summary>
    [RelayCommand]
    public Task ResetPersisted() => RunAsync(Selected is { Persisted: true } row ? $"RESET PERSIST {row.Name}" : null);

    private async Task RunAsync(string? statement)
    {
        if (statement is null)
        {
            return;
        }

        if (Confirm is { } confirm && !await confirm(Loc.Instance["Variables.Apply"], Loc.Instance.Format("Explorer.RunConfirm", statement)).ConfigureAwait(true))
        {
            return;
        }

        try
        {
            await ObjectSql.QueryAsync(await SessionAsync().ConfigureAwait(true), statement).ConfigureAwait(true);
        }
        catch (InvalidOperationException e)
        {
            Status = e.Message;
            StatusIsError = true;
            return;
        }

        await RefreshAsync().ConfigureAwait(true);
        Status = statement;
    }

    /// <summary>Copies the selected variable as "name = value".</summary>
    [RelayCommand]
    public void CopySelected()
    {
        if (Selected is { } row)
        {
            CopyRequested?.Invoke(this, $"{row.Name} = {row.Value}");
        }
    }

    /// <summary>Copies every shown variable, one "name = value" per line.</summary>
    [RelayCommand]
    public void CopyAll() => CopyRequested?.Invoke(this, string.Join('\n', Variables.Select(v => $"{v.Name} = {v.Value}")));

    /// <summary>Puts the selected variable into one of the user's groups (a new one when the name is new).</summary>
    [RelayCommand]
    public async Task AddToGroup()
    {
        if (Selected is not { } row || AskName is null
            || await AskName(Loc.Instance["Variables.AddToGroup"], IsCustomGroup ? Group! : string.Empty).ConfigureAwait(true) is not { Length: > 0 } name)
        {
            return;
        }

        var groups = CustomGroups;
        var members = groups.TryGetValue(name.Trim(), out var list) ? list : groups[name.Trim()] = [];
        if (!members.Contains(row.Name, StringComparer.OrdinalIgnoreCase))
        {
            members.Add(row.Name);
        }

        SaveGroups(groups);
    }

    /// <summary>Takes the selected variable out of the shown group of the user's.</summary>
    [RelayCommand]
    public void RemoveFromGroup()
    {
        if (Selected is { } row && IsCustomGroup)
        {
            var groups = CustomGroups;
            groups[Group!].RemoveAll(n => string.Equals(n, row.Name, StringComparison.OrdinalIgnoreCase));
            SaveGroups(groups);
        }
    }

    /// <summary>Deletes the shown group of the user's (the variables stay).</summary>
    [RelayCommand]
    public void DeleteGroup()
    {
        if (IsCustomGroup)
        {
            var groups = CustomGroups;
            groups.Remove(Group!);
            Group = null;
            SaveGroups(groups);
        }
    }

    private void SaveGroups(Dictionary<string, List<string>> groups)
    {
        Services.SavedTasks.SetDefaults(GroupsKey, groups.Where(g => g.Value.Count > 0 || g.Key.Length > 0).ToDictionary(g => g.Key, g => string.Join(',', g.Value), StringComparer.Ordinal));
        LoadGroups();
        OnPropertyChanged(nameof(IsCustomGroup));
        ApplyFilter();
    }
}
