using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>
/// The SQL Server tabs: the tools (Agent, Activity Monitor, Query Store, Extended Events, reports, tSQLt) and the
/// administration tabs (security, logs, backup, restore, permissions), what opens them and what they open.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>A SQL Server tool tab of a kind for a data source; null when the kind is not a SQL Server tool or the source is gone.</summary>
    internal DudeDocument? SqlServerDocument(string kind, DataSource? source, string? id = null)
    {
        if (source is null)
        {
            return null;
        }

        SqlServerToolDocument? document = kind switch
        {
            SqlAgentViewModel.KindName => new SqlAgentViewModel(_services, source, id),
            ActivityMonitorViewModel.KindName => new ActivityMonitorViewModel(_services, source, id),
            QueryStoreViewModel.KindName => new QueryStoreViewModel(_services, source, id),
            XEventSessionsViewModel.KindName => new XEventSessionsViewModel(_services, source, id),
            TSqltViewModel.KindName => new TSqltViewModel(_services, source, id),
            ReportsViewModel.KindName => new ReportsViewModel(_services, source, id),
            TuningAdvisorViewModel.KindName => new TuningAdvisorViewModel(_services, source, id),
            AssessmentViewModel.KindName => new AssessmentViewModel(_services, source, id),
            SsisCatalogViewModel.KindName => new SsisCatalogViewModel(_services, source, id),
            DataCollectorViewModel.KindName => new DataCollectorViewModel(_services, source, id),
            InsightsViewModel.KindName => new InsightsViewModel(_services, source, id) { OpenAdmin = (kind, database) => OpenFromAdmin(source, kind, null, database ?? string.Empty) },
            _ => null,
        };
        return document is null ? null : WireSqlServer(document);
    }

    /// <summary>Gives a SQL Server tool what it asks of the window.</summary>
    internal T WireSqlServer<T>(T document)
        where T : SqlServerToolDocument
    {
        document.Confirm = Confirm.AskAsync;
        document.AskText = (title, text) => Prompt.AskAsync(title, text);
        document.SaveFile = (title, name) => FileDialogs?.SaveFileAsync(title, name) ?? Task.FromResult<string?>(null);
        document.PickFiles = (title, multiple) => FileDialogs?.OpenFilesAsync(title, multiple) ?? Task.FromResult<IReadOnlyList<string>>([]);
        document.Copy = CopyToClipboard;
        document.OpenConsole = sql => OpenConsole(document.Source, sql);
        document.OpenDocument = tab => Factory.OpenDocument(tab switch
        {
            SqlPlanViewModel plan => WirePlan(plan),
            SqlServerToolDocument tool => WireSqlServer(tool),
            _ => tab,
        });
        return document;
    }

    /// <summary>Gives a showplan tab the window's file pickers.</summary>
    internal SqlPlanViewModel WirePlan(SqlPlanViewModel plan)
    {
        plan.SaveFile = (title, name) => FileDialogs?.SaveFileAsync(title, name) ?? Task.FromResult<string?>(null);
        plan.PickFiles = (title, multiple) => FileDialogs?.OpenFilesAsync(title, multiple) ?? Task.FromResult<IReadOnlyList<string>>([]);
        plan.Copy = CopyToClipboard;
        return plan;
    }

    private MsAdminViewModel MsAdmin(DataSource source, string? database, string? category, string? id = null)
    {
        var document = Admin(new MsAdminViewModel(_services, source, database, category, id));
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        document.ScriptRequested += (_, sql) => OpenConsole(document.Source, sql);
        document.OpenRequested += (_, request) => OpenFromAdmin(document.Source, request.Kind, request.Database, request.Name);
        document.JobRequested += (_, request) => OpenJob(document.Source, request);
        return document;
    }

    /// <summary>Opens the administration tab at a policy or condition the explorer chose, and starts the action asked.</summary>
    internal MsAdminViewModel OpenPolicy(PolicyActionRequest request)
    {
        var document = (MsAdminViewModel)Factory.OpenDocument(MsAdmin(request.Source, null, request.Category));
        document.Open(request.Category, request.Row, request.Action);
        return document;
    }

    private MsLogViewModel MsLog(DataSource source, MsLogKind kind = MsLogKind.ErrorLog, string? audit = null, string? id = null)
    {
        var document = Admin(new MsLogViewModel(_services, source, kind, audit, id));
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        return document;
    }

    private MsBackupViewModel MsBackup(DataSource source, string? database, string? id = null)
    {
        var document = Admin(new MsBackupViewModel(_services, source, database, id));
        document.Storage.AskText = (title, text) => Prompt.AskAsync(title, text);
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        document.ScriptRequested += (_, sql) => OpenConsole(document.Source, sql);
        document.JobRequested += (_, request) => OpenJob(document.Source, request);
        return document;
    }

    private MsRestoreViewModel MsRestore(DataSource source, string? database, string? id = null)
    {
        var document = Admin(new MsRestoreViewModel(_services, source, database, id));
        document.Storage.AskText = (title, text) => Prompt.AskAsync(title, text);
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        document.ScriptRequested += (_, sql) => OpenConsole(document.Source, sql);
        document.JobRequested += (_, request) => OpenJob(document.Source, request);
        return document;
    }

    private MaintenanceDesignerViewModel MaintenanceDesigner(DataSource source, string? plan, string? id = null)
    {
        var document = Admin(new MaintenanceDesignerViewModel(_services, source, plan, id));
        document.ScriptRequested += (_, sql) => OpenConsole(document.Source, sql);
        return document;
    }

    private MsPermissionsViewModel MsPermissions(DataSource source, string? database, string? principal, string? securable, string? id = null)
    {
        var document = Admin(new MsPermissionsViewModel(_services, source, database, principal, securable, id));
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        return document;
    }

    /// <summary>Opens the tuning advisor of the server with a statement of a console as its workload.</summary>
    private void OpenTuningAdvisor(DataSource source, string sql, string? database)
    {
        if (Factory.OpenDocument(WireSqlServer(new TuningAdvisorViewModel(_services, source))) is TuningAdvisorViewModel advisor)
        {
            advisor.Analyze(sql, database);
        }
    }

    /// <summary>Opens the Agent tab of the server with a new job that runs a script, ready to be saved.</summary>
    private void OpenJob(DataSource source, JobRequest request)
    {
        if (Factory.OpenDocument(WireSqlServer(new SqlAgentViewModel(_services, source))) is SqlAgentViewModel agent)
        {
            agent.EditNewJob(Dude.Tools.SqlServer.SqlAgent.JobFor(request.Name, request.Script, request.Database));
        }
    }

    /// <summary>Opens what an action of the administration tab asked for.</summary>
    private void OpenFromAdmin(DataSource source, string kind, string? database, string name) =>
        Factory.OpenDocument(kind switch
        {
            "audit-log" => MsLog(source, MsLogKind.Audit, name),
            "backup" => MsBackup(source, name),
            "restore" => MsRestore(source, name),
            "permissions" => MsPermissions(source, database, name, null),
            "schema-permissions" => MsPermissions(source, database, null, $"SCHEMA::{MsSql.Q(name)}"),
            "maintenance-designer" => MaintenanceDesigner(source, name.Length == 0 ? null : name),
            _ => MsLog(source, MsLogKind.Mail),
        });

    /// <summary>The database a node of the explorer stands for, if it is a database.</summary>
    private static string? DatabaseOf(ExplorerNode node) => node is DatabaseNode database ? database.Info.Name : null;

    /// <summary>Opens the SQL Server tool the explorer asked for.</summary>
    private DudeDocument SqlServerTool(string kind, DataSource source, ExplorerNode node) => kind switch
    {
        MsLogViewModel.KindName => MsLog(source),
        MsBackupViewModel.KindName => MsBackup(source, DatabaseOf(node)),
        MsRestoreViewModel.KindName => MsRestore(source, DatabaseOf(node)),
        MsDependenciesViewModel.KindName when node is ObjectNode { Model: var model } item =>
            Admin(new MsDependenciesViewModel(_services, source with { Database = item.Database ?? source.Database }, model.Ancestor(Sdk.Metadata.ObjectKind.Schema)?.Name ?? "dbo", model.Name)),
        _ => MsAdmin(source, DatabaseOf(node), DatabaseOf(node) is null ? "logins" : "users"),
    };
}
