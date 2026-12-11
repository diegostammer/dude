using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The SQL Server administration pack (DUDE's equivalent of the tools SQL Server Management Studio bundles): from one
/// SQL Server data source a user reaches the Agent, the Extended Events profiler, data import into a table, the
/// data-tier application (dacpac) tasks, schema comparison, and the management-studio work of the administration tab
/// and the script generator, each opening on that data source.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerAdminPackUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    [AvaloniaFact]
    [Feature("ADMN-0001")]
    public async Task Every_tool_of_the_admin_pack_opens_from_a_sql_server_data_source()
    {
        var db = await Server.NewDatabaseAsync("pack", "CREATE TABLE dbo.items (id int PRIMARY KEY, name nvarchar(40));");
        try
        {
            var (h, u, _) = Open(db);
            using (h)
            {
                await u.ExpandSource(h, "Ms");

                // Agent and the profiler, from the SQL Server tools.
                (await OpenTool<SqlAgentViewModel>(h, u, "Agent.Menu")).Source.Name.ShouldBe("Ms");
                (await OpenTool<XEventSessionsViewModel>(h, u, "XEvents.Menu")).Source.Name.ShouldBe("Ms");

                // Management Studio's own work: the administration tab and the script generator.
                var admin = await u.OpenMsAdminOn(h);
                admin.Source.Name.ShouldBe("Ms");
                u.Open("dbo");
                u.ChooseFromSubmenu(u.TreeRow("dbo"), T("Explorer.AdminMenu"), T("MsScripts.Open"));
                var scripts = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsScriptsViewModel>();
                await Until(() => !scripts.IsBusy && scripts.Items.Count > 0, "the script generator");
                scripts.Items.ShouldContain(i => i.Title == "Table · dbo.items");

                // Import into a table, from the explorer.
                u.Open(T("Explorer.Tables"));
                u.Click(u.TreeRow("items"));
                u.ChooseFromMenu(u.TreeRow("items"), T("Explorer.ImportData"));
                h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ImportViewModel>();

                // Schema comparison of SQL Server databases (DacFx), from the command palette.
                u.RunCommand("SqlCmp.Command");
                h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SchemaCompareViewModel>().IsSqlServer.ShouldBeTrue();

                // The data-tier application tasks (extract, deploy, export, import a dacpac or bacpac) on the data source.
                u.RunCommand("Dac.Title");
                var dac = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlDacViewModel>();
                u.Pick(T("Console.DataSource"), "Ms");
                dac.Source.ShouldNotBeNull().Name.ShouldBe("Ms");
                h.Screenshot("mssql-admin-pack");
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.DropDatabaseAsync(db);
        }
    }
}
