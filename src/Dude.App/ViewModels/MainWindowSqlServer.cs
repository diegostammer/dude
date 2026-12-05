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
        return document;
    }

    /// <summary>The database a node of the explorer stands for, if it is a database.</summary>
    private static string? DatabaseOf(ExplorerNode node) => node is DatabaseNode database ? database.Info.Name : null;

    /// <summary>Opens the SQL Server tool the explorer asked for.</summary>
    private DudeDocument SqlServerTool(string kind, DataSource source, ExplorerNode node) => kind switch
    {
        _ => MsAdmin(source, DatabaseOf(node), DatabaseOf(node) is null ? "logins" : "users"),
    };
}
