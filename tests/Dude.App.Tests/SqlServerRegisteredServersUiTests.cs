using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Registered servers on SQL Server, the same way as on every engine: data sources in folders (groups), shown one engine
/// at a time, a group's status checked and the whole group connected, a connected server put in a group, groups exported
/// and imported; and SQL Server's Central Management Servers, whose shared registrations come in as data sources (from
/// the explorer or the welcome page's browse section) and take new ones.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerRegisteredServersUiTests(SqlServerUi ms)
{
    private static void ViewOption(User u, params string[] path)
    {
        u.Click(u.Find<MenuItem>(T("Explorer.ViewOptions")));
        foreach (var item in path)
        {
            u.Click(u.Find<MenuItem>(item));
        }

        Harness.Pump();
    }

    private static DataSourceNode Node(Harness h, string name) => h.Nodes().OfType<DataSourceNode>().Single(n => n.Source.Name == name);

    [AvaloniaFact]
    [Feature("EXPL-0212", "EXPL-0213", "EXPL-0214", "EXPL-0215", "EXPL-0216")]
    public async Task Groups_of_registered_servers_are_shown_per_engine_checked_connected_and_carried_elsewhere()
    {
        using var h = new Harness();
        var u = new User(h);
        var store = h.Services.DataSources;
        ms.Add(h, "Sales", "master", "Production");
        ms.Add(h, "Reports", "master", "Production/Reporting");
        store.Save(ms.Add(h, "Old", "master", "Retired") with { Port = 1 });
        ms.Add(h, "Adhoc", "master");
        store.Save(new DataSource { Name = "Warehouse", DriverId = "postgresql", Host = "warehouse.invalid", Folder = "Analytics" });

        // One engine's registrations at a time, then all again.
        ViewOption(u, T("Explorer.Engines"), "SQL Server");
        h.Nodes().OfType<DataSourceNode>().Select(n => n.Source.Name).Order().ShouldBe(["Adhoc", "Old", "Reports", "Sales"]);
        h.Screenshot("mssql-registered-engine");
        ViewOption(u, T("Explorer.Engines"), T("Explorer.AllEngines"));
        h.Nodes().OfType<DataSourceNode>().Count().ShouldBe(5);

        // A group's status: every server in it (and its subgroups) answers; a retired one does not.
        u.ChooseFromMenu(u.TreeRow("Production"), T("Explorer.CheckStatus"));
        await Until(() => Node(h, "Sales").IsRunning && Node(h, "Reports").IsRunning, "the group's status");
        u.Find<Control>(T("Explorer.StateRunning")).ShouldNotBeNull();
        u.ChooseFromMenu(u.TreeRow("Old"), T("Explorer.CheckStatus"));
        await Until(() => Node(h, "Old").IsUnreachable, "the retired server's status");
        Node(h, "Old").StateText.ShouldNotBeNullOrEmpty();
        u.Find<Control>(T("Explorer.StateUnreachable")).ShouldNotBeNull();
        h.Screenshot("mssql-registered-status");

        // The whole group connected at once.
        u.ChooseFromMenu(u.TreeRow("Production"), T("Explorer.ConnectGroup"));
        await Until(() => Node(h, "Sales").IsConnected && Node(h, "Reports").IsConnected, "the group connected");
        Node(h, "Adhoc").IsConnected.ShouldBeFalse();
        u.ToggleExpanded("Production"); // the group's loaded servers folded away again
        await Until(() => !h.Nodes().OfType<FolderNode>().Single(f => f.Path == "Production").IsExpanded, "the group folded");

        // A server connected on its own goes into a group in one step.
        (await u.ExpandSource(h, "Adhoc")).IsConnected.ShouldBeTrue();
        u.ChooseFromMenu(u.TreeRow("Adhoc"), T("Explorer.MoveTo"));
        u.AnswerPrompt("Production");
        await Until(() => store.FindByName("Adhoc")!.Folder == "Production", "the server in the group");
        await h.Services.Connections.DisconnectAllAsync();

        // The group written to a file and read back elsewhere, its subgroups kept.
        var file = Path.Combine(h.Root, "production.zip");
        h.ViewModel.Factory.Explorer.PickFile = _ => Task.FromResult<string?>(file);
        u.ChooseFromSubmenu(u.TreeRow("Production"), T("Explorer.ImportExport"), T("Explorer.ExportFile"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the export password");
        u.Answer(string.Empty);
        await Until(() => File.Exists(file), "the export");
        using var other = new Harness();
        var v = new User(other);
        other.Services.DataSources.Save(new DataSource { Name = "Anchor" });
        other.ViewModel.Factory.Explorer.PickFile = _ => Task.FromResult<string?>(file);
        v.ChooseFromSubmenu(v.TreeRow("Anchor"), T("Explorer.ImportExport"), T("Explorer.ImportFile"));
        await Until(() => other.Services.DataSources.All.Count == 4, "the import");
        other.Services.DataSources.All.Where(s => s.Name != "Anchor").Select(s => (s.Name, s.Folder)).OrderBy(s => s.Name)
            .ShouldBe([("Adhoc", "Production"), ("Reports", "Production/Reporting"), ("Sales", "Production")]);
    }

    [AvaloniaFact]
    [Feature("EXPL-0016", "CONN-0288")]
    public async Task A_central_management_servers_registrations_come_in_as_data_sources_and_take_new_ones()
    {
        var team = "Team" + Guid.NewGuid().ToString("N")[..6];
        var address = $"{ms.Host},{ms.Port.ToString(CultureInfo.InvariantCulture)}";
        await ms.SqlAsync($"""
            DECLARE @team int, @reporting int, @id int;
            EXEC msdb.dbo.sp_sysmanagement_add_shared_server_group @name = N'{team}', @description = N'', @parent_id = 1, @server_type = 0, @server_group_id = @team OUTPUT;
            EXEC msdb.dbo.sp_sysmanagement_add_shared_server_group @name = N'Reporting', @description = N'', @parent_id = @team, @server_type = 0, @server_group_id = @reporting OUTPUT;
            EXEC msdb.dbo.sp_sysmanagement_add_shared_registered_server @name = N'Sales', @server_group_id = @team, @server_name = N'{address}', @description = N'orders', @server_type = 0, @server_id = @id OUTPUT;
            """, "msdb");
        try
        {
            using var h = new Harness(s => s.Settings.Current.Startup.ConnectionsLayout = Core.Settings.ConnectionsLayout.Modern);
            var u = new User(h);
            var store = h.Services.DataSources;
            ms.Add(h, "Central", "master");
            store.Save(ms.Add(h, "Broken", "master") with { Port = 1 });

            // The shared list, read from the explorer: each registration in a folder of its group, to add.
            u.ChooseFromSubmenu(u.TreeRow("Central"), T("Explorer.SqlServerTools"), T("Cms.Show"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is FoundDatabasesViewModel, "the registered servers");
            var found = (FoundDatabasesViewModel)h.ViewModel.Factory.ActiveDocument!;
            found.Where.ShouldBe(string.Format(CultureInfo.CurrentCulture, T("Cms.Where"), "Central"));
            found.Items.Single(i => i.Found.Source.Name == "Sales").Found.Source.Folder.ShouldBe($"Central/{team}");
            h.Screenshot("mssql-cms-found");
            foreach (var item in found.Items.Where(i => i.Found.Source.Name != "Sales"))
            {
                item.IsChecked = false;
            }

            u.Click(T("Found.Add"));
            var sales = store.FindByName("Sales").ShouldNotBeNull();
            (sales.Folder, sales.Host, sales.Port, sales.Comment).ShouldBe(($"Central/{team}", ms.Host, (int?)ms.Port, "orders"));
            var console = h.ViewModel.OpenConsole(sales);
            await u.RunInConsole(h, "SELECT 1");
            console.Results.Single().Rows[0][0].ShouldBe(1);
            await h.Services.Connections.DisconnectAllAsync();

            // A data source registered in one of its groups: the choice can be dropped at either question.
            ms.Add(h, "Local", "master");
            u.ChooseFromSubmenu(u.TreeRow("Local"), T("Explorer.SqlServerTools"), T("Cms.Register"));
            u.Answer(h, T("Common.Cancel"));
            u.ChooseFromSubmenu(u.TreeRow("Local"), T("Explorer.SqlServerTools"), T("Cms.Register"));
            u.Answer(h, "Central");
            await Until(() => h.ViewModel.Choice.IsOpen, "the group question");
            u.Answer(h, T("Common.Cancel"));
            u.ChooseFromSubmenu(u.TreeRow("Local"), T("Explorer.SqlServerTools"), T("Cms.Register"));
            u.Answer(h, "Central");
            await Until(() => h.ViewModel.Choice.IsOpen, "the group question");
            u.Answer(h, $"{team}/Reporting");
            await Until(() => h.Services.Notifications.History.Any(n => n.Message == string.Format(CultureInfo.CurrentCulture, T("Cms.Registered"), 1, "Central")), "the registration");
            (await ms.ScalarAsync("SELECT server_name FROM msdb.dbo.sysmanagement_shared_registered_servers WHERE name = N'Local'", "msdb")).ShouldBe(address);

            // A server that does not answer: the reason is shown.
            u.ChooseFromSubmenu(u.TreeRow("Local"), T("Explorer.SqlServerTools"), T("Cms.Register"));
            u.Answer(h, "Broken");
            await Until(() => h.Services.Notifications.History.Any(n => n.Title == T("Cms.Register") && n.Severity == Core.Notifications.NotificationSeverity.Error), "the registration error");
            u.ChooseFromSubmenu(u.TreeRow("Broken"), T("Explorer.SqlServerTools"), T("Cms.Show"));
            await Until(() => h.Services.Notifications.History.Any(n => n.Title == T("Cms.Show")), "the reading error");

            // The connect window's browse section lists the shared registrations too.
            u.RunCommand("Cmd.ShowWelcome");
            u.Click(u.Find<Expander>(T("Welcome.Browse")));
            u.Click(T("Cmd.CentralServers"));
            u.Answer(h, T("Common.Cancel"));
            u.Click(T("Cmd.CentralServers"));
            u.Answer(h, "Central");
            await Until(() => h.ViewModel.Factory.ActiveDocument is FoundDatabasesViewModel f && f.Items.Any(i => i.Found.Source.Name == "Local"), "the registrations, the new one too");
            u.RunCommand("Cmd.ShowWelcome");
            u.Click(T("Cmd.CentralServers"));
            u.Answer(h, "Broken");
            await Until(() => h.Services.Notifications.History.Any(n => n.Title == T("Cmd.CentralServers")), "the browse error");
        }
        finally
        {
            await ms.SqlAsync($"""
                DECLARE @id int = (SELECT server_group_id FROM msdb.dbo.sysmanagement_shared_server_groups WHERE name = N'{team}');
                DELETE FROM msdb.dbo.sysmanagement_shared_registered_servers_internal WHERE name = N'Local';
                EXEC msdb.dbo.sp_sysmanagement_delete_shared_server_group @server_group_id = @id;
                """, "msdb");
        }
    }
}
