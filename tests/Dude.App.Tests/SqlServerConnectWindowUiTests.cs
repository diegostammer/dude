using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Drivers.SqlServer;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Connecting to SQL Server as a user does it, the same way as on every engine: a data source made from a pasted
/// connection string, saved in a group, copied out and reset; the welcome page's modern layout with pinned and recent
/// connections (sorted, the last one selected, Enter connects); servers found by the SQL Server Browser; server aliases;
/// the explorer left closed at start.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerConnectWindowUiTests(SqlServerUi ms)
{
    private string Port => ms.Port.ToString(CultureInfo.InvariantCulture);

    private static async Task<object?> Query(User u, Harness h, QueryConsoleViewModel console, string sql)
    {
        var before = console.Log.Count;
        u.Write(h, console, sql);
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Log.Count > before, "the query: " + string.Join(" / ", console.Output));
        return console.Results.Count == 0 ? null : console.Results[^1].Rows[0][0];
    }

    [AvaloniaFact]
    [Feature("CONN-0001", "CONN-0282", "CONN-0284")]
    public async Task A_data_source_is_made_from_a_pasted_connection_string_saved_in_a_group_copied_and_reset()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.Pick(T("DataSource.Driver"), "SQL Server");
        u.FillField(T("DataSource.Name"), "Orders");
        u.FillField(T("DataSource.Folder"), "Production");
        u.FillField(T("DataSource.Url"), $"Server=tcp:{ms.Host},{Port};Database=master;User Id=sa;Password={SqlServerUi.SaPassword};Encrypt=Optional;TrustServerCertificate=True");
        editor.Host.ShouldBe(ms.Host);
        editor.Port.ShouldBe(Port);
        editor.Database.ShouldBe("master");
        editor.User.ShouldBe("sa");
        editor.Password.ShouldBe(SqlServerUi.SaPassword);
        u.Click(T("DataSource.Test"));
        await Until(() => !editor.IsBusy, "the connection test");
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        h.Screenshot("mssql-connect-pasted");
        u.Click(T("DataSource.Save"));
        var saved = h.Services.DataSources.All.Single();
        (saved.Name, saved.Folder, saved.Host, saved.Port, saved.Database).ShouldBe(("Orders", "Production", ms.Host, (int?)ms.Port, "master"));

        // The settings copied out as a connection URL, without the password.
        u.Click(T("DataSource.CopyUrl"));
        var copied = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(h.Window.Clipboard!);
        copied.ShouldNotBeNull().ShouldStartWith("sqlserver://sa@");
        copied.ShouldNotContain(SqlServerUi.SaPassword);

        // One button clears the connection's fields; the name and group stay.
        u.Click(T("DataSource.ResetConnection"));
        (editor.Host, editor.Port, editor.Database, editor.User, editor.Password).ShouldBe((string.Empty, string.Empty, (string?)null, (string?)null, (string?)null));
        (editor.Name, editor.Folder).ShouldBe(("Orders", "Production"));
        editor.Status.ShouldBe(T("DataSource.ResetDone"));
    }

    [AvaloniaFact]
    [Feature("CONN-0277", "CONN-0278", "CONN-0279", "CONN-0280", "CONN-0283", "EXPL-0210")]
    public async Task The_modern_welcome_page_lists_pinned_and_recent_connections_and_connects_the_last_one()
    {
        var db = await ms.NewDatabaseAsync("recent", "CREATE TABLE dbo.t (id int);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var zulu = ms.Add(h, "Zulu", db);
            var alpha = ms.Add(h, "Alpha", db);
            var welcome = h.ViewModel.Factory.Welcome;
            welcome.IsClassic.ShouldBeTrue("the classic tiles are the default");

            // Options: the modern layout, the last connection selected, no explorer at the next start.
            u.OpenSettingsPage(T("Settings.Page.Startup"));
            u.Pick(T("Settings.ConnectionsLayout"), T("Enum.ConnectionsLayout.Modern"));
            u.Check(T("Settings.SelectLastConnection"));
            u.Check(T("Settings.ShowExplorer"), false);
            u.RunCommand("Cmd.ShowWelcome");
            welcome.IsModern.ShouldBeTrue();
            welcome.ConnectSelectedCommand.CanExecute(null).ShouldBeFalse("nothing is selected before a connection is made");
            foreach (var section in new[] { "Welcome.PinnedConnections", "Welcome.RecentConnections", "Welcome.AllConnections" })
            {
                var expander = u.Find<Expander>(T(section));
                var header = expander.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First();
                u.Click(header);
                expander.IsExpanded.ShouldBeFalse(section + " folds");
                u.Click(header);
                expander.IsExpanded.ShouldBeTrue(section + " unfolds");
            }

            u.Find<TextBlock>(T("Welcome.NoRecent")).ShouldNotBeNull();
            u.Find<TextBlock>(T("Welcome.NoPinned")).ShouldNotBeNull();

            // Connections opened from the tiles become recent ones, the latest first or by name.
            u.Click(u.Find<Button>("Alpha"));
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            (await Query(u, h, console, "SELECT 1")).ShouldBe(1);
            u.RunCommand("Cmd.ShowWelcome");
            u.Click(u.Find<Button>("Zulu"));
            console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            (await Query(u, h, console, "SELECT 2")).ShouldBe(2);
            u.RunCommand("Cmd.ShowWelcome");
            await Until(() => welcome.Recent.Count == 2, "two recent connections");
            welcome.Recent.Select(r => r.Tile.Title).ShouldBe(["Zulu", "Alpha"]);
            u.Pick(T("Welcome.SortBy"), T("Enum.RecentSort.Name"));
            welcome.Recent.Select(r => r.Tile.Title).ShouldBe(["Alpha", "Zulu"]);
            h.Services.Settings.Current.RecentConnections.Select(r => r.DataSourceId).ShouldBe([zulu.Id, alpha.Id]);

            // Pinned: a click on a tile's pin; the pin comes off the same way.
            u.Click(u.Find<Button>(string.Format(CultureInfo.CurrentCulture, T("Welcome.Pin"), "Zulu")));
            welcome.Pinned.ShouldHaveSingleItem().Title.ShouldBe("Zulu");
            h.Services.DataSources.Find(zulu.Id)!.Starred.ShouldBeTrue();
            h.Screenshot("mssql-welcome-modern");
            u.Click(u.Find<Button>(string.Format(CultureInfo.CurrentCulture, T("Welcome.Unpin"), "Zulu")));
            welcome.HasPinned.ShouldBeFalse();
            await h.Services.Connections.DisconnectAllAsync();

            // The connection used last is selected: the Connect button or Enter connects it.
            u.RunCommand("Cmd.ShowWelcome");
            welcome.SelectedRecent.ShouldNotBeNull().Tile.Title.ShouldBe("Zulu");
            u.Click(u.Find<Button>(T("Welcome.Connect")));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Source.Id.ShouldBe(zulu.Id);
            await h.Services.Connections.DisconnectAllAsync();
            u.RunCommand("Cmd.ShowWelcome");
            await Until(() => welcome.SelectedRecent?.Tile.Title == "Zulu", "the last connection selected");
            var list = u.Find<ListBox>(T("Welcome.RecentConnections"));
            u.Click(list.ContainerFromItem(welcome.SelectedRecent)!);
            u.Press(PhysicalKey.Enter);
            console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            console.Source.Id.ShouldBe(zulu.Id);
            (await Query(u, h, console, "SELECT DB_NAME()")).ShouldBe(db);

            // Back to the classic tiles.
            u.OpenSettingsPage(T("Settings.Page.Startup"));
            u.Pick(T("Settings.ConnectionsLayout"), T("Enum.ConnectionsLayout.Classic"));
            welcome.IsClassic.ShouldBeTrue();
            await h.Services.Connections.DisconnectAllAsync();

            // The next start leaves the explorer closed.
            using var next = new Harness(s => s.Settings.Current.Startup.ShowExplorerOnStartup = false);
            next.ViewModel.Factory.IsToolVisible(next.ViewModel.Factory.Explorer).ShouldBeFalse();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0285")]
    public async Task Servers_found_by_the_sql_server_browser_become_data_sources()
    {
        var (targets, port, wait) = (SqlServerBrowser.Targets, SqlServerBrowser.Port, ConnectionCommands.DiscoveryWait);
        using var browser = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        try
        {
            using var h = new Harness(s => s.Settings.Current.Startup.ConnectionsLayout = Core.Settings.ConnectionsLayout.Modern);
            var u = new User(h);

            // A browser on this machine lists the test server's instance.
            SqlServerBrowser.Targets = [IPAddress.Loopback];
            SqlServerBrowser.Port = ((IPEndPoint)browser.Client.LocalEndPoint!).Port;
            ConnectionCommands.DiscoveryWait = TimeSpan.FromMilliseconds(800);
            var answering = Task.Run(async () =>
            {
                var request = await browser.ReceiveAsync(TestContext.Current.CancellationToken);
                var body = Encoding.ASCII.GetBytes($"ServerName;TESTBOX;InstanceName;MSSQLSERVER;IsClustered;No;Version;16.0.4315.2;tcp;{Port};;");
                byte[] answer = [0x05, (byte)(body.Length & 0xFF), (byte)(body.Length >> 8), .. body];
                await browser.SendAsync(answer, request.RemoteEndPoint, TestContext.Current.CancellationToken);
            });
            u.RunCommand("Cmd.ShowWelcome");
            u.Click(u.Find<Expander>(T("Welcome.Browse")));
            u.Click(T("Cmd.FindServers"));
            await answering;
            await Until(() => h.ViewModel.Factory.ActiveDocument is FoundDatabasesViewModel, "the servers found");
            var found = (FoundDatabasesViewModel)h.ViewModel.Factory.ActiveDocument!;
            found.Where.ShouldBe(T("Found.Network"));
            var item = found.Items.ShouldHaveSingleItem();
            item.Name.ShouldBe("TESTBOX");
            item.Detail.ShouldContain("SQL Server 16.0.4315.2");
            h.Screenshot("mssql-browse-network");
            u.Click(T("Found.Add"));
            var added = h.Services.DataSources.All.ShouldHaveSingleItem();
            (added.DriverId, added.Host, added.Port).ShouldBe(("sqlserver", "127.0.0.1", (int?)ms.Port));
        }
        finally
        {
            (SqlServerBrowser.Targets, SqlServerBrowser.Port, ConnectionCommands.DiscoveryWait) = (targets, port, wait);
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0012")]
    public async Task A_data_source_connects_through_a_server_alias()
    {
        using var h = new Harness();
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Connections"));
        u.TypeInto(u.Find<TextBox>(T("Settings.ServerAliases")), $"sqlserver:orders = {ms.Host},{Port}\nbroken = h,port");
        u.Find<TextBlock>(string.Format(CultureInfo.CurrentCulture, T("Settings.AliasProblems"), "broken = h,port")).ShouldNotBeNull();
        h.Services.Settings.Current.Connectivity.ServerAliases.ShouldHaveSingleItem().Name.ShouldBe("orders");
        u.TypeInto(u.Find<TextBox>(T("Settings.ServerAliases")), $"sqlserver:orders = {ms.Host},{Port}");
        u.TryFind<TextBlock>(string.Format(CultureInfo.CurrentCulture, T("Settings.AliasProblems"), "broken = h,port")).ShouldBeNull();
        var source = ms.Add(h, "By alias", "master");
        h.Services.DataSources.Save(source with { Host = "orders", Port = null });
        var console = h.ViewModel.OpenConsole(h.Services.DataSources.Find(source.Id)!);
        (await Query(u, h, console, "SELECT DB_NAME()")).ShouldBe("master");
        await h.Services.Connections.DisconnectAllAsync();
    }
}
