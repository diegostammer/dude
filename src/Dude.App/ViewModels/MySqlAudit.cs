using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>How MySQL Enterprise Audit is installed: not at all, as a component (MySQL 8.4 and later) or as the older plugin.</summary>
public enum AuditInstall
{
    None,
    Component,
    Plugin,
}

/// <summary>One event of the audit log, read with audit_log_read() (JSON format).</summary>
public sealed record AuditEvent(string Time, string Class, string Event, string Connection, string User, string Host, string Statement, string Status, string Json)
{
    /// <summary>An event from its JSON object.</summary>
    internal static AuditEvent From(JsonObject e)
    {
        string Text(JsonNode? node) => node is null ? string.Empty : node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString();
        var account = e["account"] ?? e["login"];
        var data = e["general_data"] ?? e["table_access_data"] ?? e["query_data"] ?? e["connection_data"];
        return new AuditEvent(Text(e["timestamp"]), Text(e["class"]), Text(e["event"]), Text(e["connection_id"]), Text(account?["user"]), Text(account?["host"]),
            Text(data?["query"]), Text(data?["status"]), e.ToJsonString());
    }
}

/// <summary>A filter of the audit log (mysql.audit_log_filter): its name and JSON definition.</summary>
public sealed record AuditFilter(string Name, string Definition)
{
    public override string ToString() => Name;
}

/// <summary>An account's filter (mysql.audit_log_user); "%" is every account without one of its own.</summary>
public sealed record AuditAssignment(string User, string Host, string Filter)
{
    public string Account => Host.Length == 0 ? User : $"{User}@{Host}";
}

/// <summary>
/// The Audit Inspector of MySQL Enterprise Audit: installs or checks the audit log (the component, or the plugin of older
/// versions), manages its filters and which accounts they apply to, and reads the log through audit_log_read() page by
/// page from a start time, filtered by time, user, event class and statement text, with the results exported to CSV or JSON.
/// </summary>
public sealed partial class MySqlAuditViewModel : AdminDocument
{
    public const string KindName = "audit-inspector";

    /// <summary>Filter definitions offered to start from.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Presets { get; } =
    [
        new("log_all", """{ "filter": { "log": true } }"""),
        new("log_none", """{ "filter": { "log": false } }"""),
        new("log_connections", """{ "filter": { "class": { "name": "connection" } } }"""),
        new("log_queries", """{ "filter": { "class": [ { "name": "general" }, { "name": "table_access" } ] } }"""),
    ];

    private readonly List<List<AuditEvent>> _pages = [];
    private bool _atEnd;

    public MySqlAuditViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("EntAudit.Title", source.Name))
    {
        InstallChoices = [new(AuditInstall.Component, Loc.Instance["Enterprise.Component"]), new(AuditInstall.Plugin, Loc.Instance["Enterprise.Plugin"])];
        InstallChoice = InstallChoices[0];
        Classes = [Loc.Instance["MebHistory.All"], "connection", "general", "table_access", "query", "audit", "command", "message", "stored_program"];
        EventClass = Classes[0];
        Start = DateTime.UtcNow.AddHours(-1).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); // the log keeps UTC times
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("EntAudit.Title", source.Name);

    /// <summary>Asks for the file to export to (title, suggested name); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? SaveFile { get; set; }

    // ---- Installation ------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstalled), nameof(InstallState))]
    public partial AuditInstall Installed { get; private set; }

    public bool IsInstalled => Installed != AuditInstall.None;

    public string InstallState => Loc.Instance["EntAudit.State." + Installed];

    public IReadOnlyList<Choice<AuditInstall>> InstallChoices { get; }

    [ObservableProperty]
    public partial Choice<AuditInstall> InstallChoice { get; set; }

    /// <summary>The audit log's settings (its variables), name and value.</summary>
    public ObservableCollection<string> Settings { get; } = [];

    /// <summary>The audit log tables and the component, or the plugin and its functions.</summary>
    internal static IReadOnlyList<string> InstallStatements(AuditInstall how)
    {
        List<string> statements =
        [
            "CREATE TABLE IF NOT EXISTS mysql.audit_log_filter (NAME VARCHAR(64) BINARY NOT NULL PRIMARY KEY, FILTER JSON NOT NULL) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_as_ci",
            "CREATE TABLE IF NOT EXISTS mysql.audit_log_user (USER VARCHAR(32) BINARY NOT NULL, HOST VARCHAR(255) CHARACTER SET ascii NOT NULL, " +
                "FILTERNAME VARCHAR(64) BINARY NOT NULL, PRIMARY KEY (USER, HOST), FOREIGN KEY (FILTERNAME) REFERENCES mysql.audit_log_filter (NAME)) " +
                "ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_as_ci",
        ];
        if (how == AuditInstall.Component)
        {
            statements.Add("INSTALL COMPONENT 'file://component_audit_log'");
        }
        else
        {
            statements.Add("INSTALL PLUGIN audit_log SONAME 'audit_log.so'");
            statements.AddRange(new[]
            {
                "audit_log_filter_set_filter", "audit_log_filter_remove_filter", "audit_log_filter_set_user", "audit_log_filter_remove_user",
                "audit_log_filter_flush", "audit_log_read_bookmark", "audit_log_read", "audit_log_encryption_password_get", "audit_log_rotate",
            }.Select(f => $"CREATE FUNCTION {f} RETURNS STRING SONAME 'audit_log.so'"));
            statements.Add("CREATE FUNCTION audit_log_encryption_password_set RETURNS INTEGER SONAME 'audit_log.so'");

            // audit_log_read() reads JSON logs only; the format is read when the server starts.
            statements.Add("SET PERSIST_ONLY audit_log_format = 'JSON'");
        }

        statements.Add("GRANT AUDIT_ADMIN ON *.* TO CURRENT_USER()");

        return statements;
    }

    [RelayCommand]
    public Task Install() => RunAsync(InstallStatements(InstallChoice.Value), "EntAudit.Install");

    protected override async Task LoadAsync()
    {
        var session = await SessionAsync().ConfigureAwait(true);
        var component = (await MySqlQueries.TableAsync(session,
            "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = 'mysql' AND TABLE_NAME = 'component'").ConfigureAwait(true)).Rows[0][0] != "0"
            && (await MySqlQueries.TableAsync(session, "SELECT COUNT(*) FROM mysql.component WHERE component_urn = 'file://component_audit_log'").ConfigureAwait(true)).Rows[0][0] != "0";
        var plugin = (await MySqlQueries.TableAsync(session,
            "SELECT COUNT(*) FROM information_schema.PLUGINS WHERE PLUGIN_NAME = 'audit_log' AND PLUGIN_STATUS = 'ACTIVE'").ConfigureAwait(true)).Rows[0][0] != "0";
        Installed = component ? AuditInstall.Component : plugin ? AuditInstall.Plugin : AuditInstall.None;
        Settings.Clear();
        foreach (var row in (await MySqlQueries.TableAsync(session, "SHOW GLOBAL VARIABLES WHERE Variable_name LIKE 'audit_log%'").ConfigureAwait(true)).Rows)
        {
            Settings.Add($"{row[0]} = {row[1]}");
        }

        var assign = AssignFilter?.Name; // a reload keeps the filter chosen for the next assignment
        Filters.Clear();
        Assignments.Clear();
        if (IsInstalled)
        {
            foreach (var row in (await MySqlQueries.TableAsync(session, "SELECT NAME, FILTER FROM mysql.audit_log_filter ORDER BY NAME").ConfigureAwait(true)).Rows)
            {
                Filters.Add(new AuditFilter(row[0], row[1]));
            }

            foreach (var row in (await MySqlQueries.TableAsync(session, "SELECT USER, HOST, FILTERNAME FROM mysql.audit_log_user ORDER BY USER, HOST").ConfigureAwait(true)).Rows)
            {
                Assignments.Add(new AuditAssignment(row[0], row[1], row[2]));
            }
        }

        AssignFilter = Filters.FirstOrDefault(f => f.Name == assign);
        Status = InstallState;
    }

    // ---- Filters and assignments -------------------------------------------------------------------

    public ObservableCollection<AuditFilter> Filters { get; } = [];

    [ObservableProperty]
    public partial AuditFilter? SelectedFilter { get; set; }

    partial void OnSelectedFilterChanged(AuditFilter? value)
    {
        if (value is not null)
        {
            FilterName = value.Name;
            FilterDefinition = value.Definition;
        }
    }

    [ObservableProperty]
    public partial string FilterName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FilterDefinition { get; set; } = Presets[0].Value;

    public IReadOnlyList<string> PresetNames => [.. Presets.Select(p => p.Key)];

    [ObservableProperty]
    public partial string? Preset { get; set; }

    partial void OnPresetChanged(string? value)
    {
        if (value is not null)
        {
            FilterName = value;
            FilterDefinition = Presets.First(p => p.Key == value).Value;
        }
    }

    public ObservableCollection<AuditAssignment> Assignments { get; } = [];

    [ObservableProperty]
    public partial AuditAssignment? SelectedAssignment { get; set; }

    /// <summary>The account to assign a filter to: user@host, or % for every account without its own.</summary>
    [ObservableProperty]
    public partial string Account { get; set; } = "%";

    [ObservableProperty]
    public partial AuditFilter? AssignFilter { get; set; }

    /// <summary>Saves the filter under its name (replacing one of the same name): audit_log_filter_set_filter.</summary>
    [RelayCommand]
    public Task SaveFilter()
    {
        try
        {
            JsonNode.Parse(FilterDefinition);
        }
        catch (JsonException e)
        {
            (Status, StatusIsError) = (Loc.Instance.Format("EntAudit.BadJson", e.Message), true);
            return Task.CompletedTask;
        }

        return CallAsync($"SELECT audit_log_filter_set_filter({Dialect.StringLiteral(FilterName.Trim())}, {Dialect.StringLiteral(FilterDefinition)})", "EntAudit.SaveFilter");
    }

    [RelayCommand]
    public Task RemoveFilter() => SelectedFilter is { } filter
        ? CallAsync($"SELECT audit_log_filter_remove_filter({Dialect.StringLiteral(filter.Name)})", "EntAudit.RemoveFilter")
        : Task.CompletedTask;

    [RelayCommand]
    public Task Assign() => AssignFilter is { } filter
        ? CallAsync($"SELECT audit_log_filter_set_user({Dialect.StringLiteral(Account.Trim())}, {Dialect.StringLiteral(filter.Name)})", "EntAudit.Assign")
        : Task.CompletedTask;

    [RelayCommand]
    public Task Unassign() => SelectedAssignment is { } assignment
        ? CallAsync($"SELECT audit_log_filter_remove_user({Dialect.StringLiteral(assignment.Account)})", "EntAudit.Unassign")
        : Task.CompletedTask;

    /// <summary>Runs one of the audit functions, which answer "OK" or "ERROR: …", after the user confirmed it.</summary>
    private async Task CallAsync(string sql, string titleKey)
    {
        if (Confirm is { } confirm && !await confirm(Loc.Instance[titleKey], Loc.Instance.Format("Explorer.RunConfirm", sql)).ConfigureAwait(true))
        {
            return;
        }

        try
        {
            var answer = (await MySqlQueries.TableAsync(await SessionAsync().ConfigureAwait(true), sql).ConfigureAwait(true)).Rows[0][0];
            if (!answer.StartsWith("OK", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(answer);
            }

            await RefreshAsync().ConfigureAwait(true);
            (Status, StatusIsError) = (Loc.Instance.Format("Admin.Done", 1), false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            (Status, StatusIsError) = (e.Message, true);
        }
    }

    // ---- Reading the log -----------------------------------------------------------------------------

    /// <summary>Where reading starts (yyyy-MM-dd HH:mm:ss).</summary>
    [ObservableProperty]
    public partial string Start { get; set; }

    /// <summary>Events after this time are left out; empty: none.</summary>
    [ObservableProperty]
    public partial string End { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string UserFilter { get; set; } = string.Empty;

    public IReadOnlyList<string> Classes { get; }

    [ObservableProperty]
    public partial string EventClass { get; set; }

    [ObservableProperty]
    public partial string StatementFilter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial decimal PageSize { get; set; } = 100;

    partial void OnEndChanged(string value) => ShowPage();

    partial void OnUserFilterChanged(string value) => ShowPage();

    partial void OnEventClassChanged(string value) => ShowPage();

    partial void OnStatementFilterChanged(string value) => ShowPage();

    /// <summary>The events of the page shown that pass the filters.</summary>
    public ObservableCollection<AuditEvent> Events { get; } = [];

    [ObservableProperty]
    public partial AuditEvent? SelectedEvent { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageText), nameof(HasPrevious), nameof(HasNext))]
    public partial int Page { get; private set; }

    public string PageText => Loc.Instance.Format("EntAudit.Page", Page + 1, _pages.Count);

    public bool HasPrevious => Page > 0;

    public bool HasNext => Page < _pages.Count - 1 || !_atEnd;

    /// <summary>Reads the first page from the start time (a new reading context).</summary>
    [RelayCommand]
    public async Task Read()
    {
        _pages.Clear();
        _atEnd = false;
        var start = JsonSerializer.Serialize(Start.Trim());
        await ReadPageAsync($"{{\"start\": {{\"timestamp\": {start}}}, \"max_array_length\": {(int)PageSize}}}").ConfigureAwait(true);
    }

    /// <summary>The next page: one read before, or the next events from the server.</summary>
    [RelayCommand]
    public async Task NextPage()
    {
        if (Page < _pages.Count - 1)
        {
            Page++;
            ShowPage();
            return;
        }

        await ReadPageAsync($"{{\"max_array_length\": {(int)PageSize}}}").ConfigureAwait(true);
    }

    [RelayCommand]
    public void PreviousPage()
    {
        Page = Math.Max(0, Page - 1);
        ShowPage();
    }

    private async Task ReadPageAsync(string arguments)
    {
        IsBusy = true;
        try
        {
            var session = await SessionAsync().ConfigureAwait(true);
            var text = (await MySqlQueries.TableAsync(session, $"SELECT audit_log_read({Dialect.StringLiteral(arguments)})").ConfigureAwait(true)).Rows[0][0];
            var page = JsonNode.Parse(text.Length == 0 ? "[]" : text) is JsonArray array ? array.OfType<JsonObject>().Select(AuditEvent.From).ToList() : [];
            _atEnd = page.Count < (int)PageSize;
            if (page.Count > 0 || _pages.Count == 0)
            {
                _pages.Add(page);
            }

            Page = _pages.Count - 1;
            ShowPage();
            (Status, StatusIsError) = (Loc.Instance.Format("EntAudit.Read", page.Count), false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            (Status, StatusIsError) = (e.Message, true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ShowPage()
    {
        Events.Clear();
        if (_pages.Count == 0)
        {
            return;
        }

        var end = End.Trim();
        var all = Classes[0];
        foreach (var e in _pages[Page].Where(e => (end.Length == 0 || string.CompareOrdinal(e.Time, end) <= 0)
            && (UserFilter.Trim().Length == 0 || e.User.Contains(UserFilter.Trim(), StringComparison.OrdinalIgnoreCase))
            && (EventClass == all || e.Class == EventClass)
            && (StatementFilter.Trim().Length == 0 || e.Statement.Contains(StatementFilter.Trim(), StringComparison.OrdinalIgnoreCase))))
        {
            Events.Add(e);
        }

        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(HasNext));
    }

    // ---- Export ------------------------------------------------------------------------------------

    /// <summary>The events shown as CSV (with a header) or as a JSON array of the server's events.</summary>
    internal string Export(bool json)
    {
        if (json)
        {
            return "[\n" + string.Join(",\n", Events.Select(e => e.Json)) + "\n]\n";
        }

        static string Field(string value) => value.IndexOfAny([',', '"', '\n', '\r']) < 0 ? value : "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        var csv = new StringBuilder("time,class,event,connection,user,host,statement,status\n");
        foreach (var e in Events)
        {
            csv.AppendJoin(',', new[] { e.Time, e.Class, e.Event, e.Connection, e.User, e.Host, e.Statement, e.Status }.Select(Field)).Append('\n');
        }

        return csv.ToString();
    }

    /// <summary>Writes the events shown to a file: JSON when its name ends with .json, CSV otherwise.</summary>
    [RelayCommand]
    public async Task ExportEvents()
    {
        if (SaveFile is null || await SaveFile(Loc.Instance["EntAudit.Export"], "audit.csv").ConfigureAwait(true) is not { } file)
        {
            return;
        }

        await File.WriteAllTextAsync(file, Export(file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))).ConfigureAwait(true);
        (Status, StatusIsError) = (Loc.Instance.Format("EntAudit.Exported", Events.Count, file), false);
    }
}
