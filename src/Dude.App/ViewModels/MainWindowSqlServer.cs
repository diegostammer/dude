using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>The SQL Server administration tabs: what opens them and what they open.</summary>
public sealed partial class MainWindowViewModel
{
    private MsAdminViewModel MsAdmin(DataSource source, string? database, string? category, string? id = null)
    {
        var document = Admin(new MsAdminViewModel(_services, source, database, category, id));
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        document.ScriptRequested += (_, sql) => OpenConsole(document.Source, sql);
        document.OpenRequested += (_, request) => OpenFromAdmin(document.Source, request.Kind, request.Database, request.Name);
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
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        document.ScriptRequested += (_, sql) => OpenConsole(document.Source, sql);
        return document;
    }

    private MsRestoreViewModel MsRestore(DataSource source, string? database, string? id = null)
    {
        var document = Admin(new MsRestoreViewModel(_services, source, database, id));
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        document.ScriptRequested += (_, sql) => OpenConsole(document.Source, sql);
        return document;
    }

    private MsPermissionsViewModel MsPermissions(DataSource source, string? database, string? principal, string? securable, string? id = null)
    {
        var document = Admin(new MsPermissionsViewModel(_services, source, database, principal, securable, id));
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        return document;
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
        _ => MsAdmin(source, DatabaseOf(node), DatabaseOf(node) is null ? "logins" : "users"),
    };
}
