using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// What SQL Server offers on Windows, as a user meets it: the shared memory option of the connection dialog (on Windows
/// only), the client aliases of the Windows registry beside DUDE's own, the service state of registered servers read
/// through WMI, and error logs opened from a share. Windows itself is faked here (its registry, WMI and shares); the
/// live Windows tests run them for real when DUDE_TEST_MSSQL_WINDOWS is set.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerWindowsUiTests(SqlServerUi ms)
{
    private string Port => ms.Port.ToString(CultureInfo.InvariantCulture);

    private static DataSourceNode Node(Harness h, string name) => h.Nodes().OfType<DataSourceNode>().Single(n => n.Source.Name == name);

    private static async Task<object?> Query(User u, Harness h, QueryConsoleViewModel console, string sql)
    {
        var before = console.Log.Count;
        u.Write(h, console, sql);
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Log.Count > before, "the query: " + string.Join(" / ", console.Output));
        return console.Results.Count == 0 ? null : console.Results[^1].Rows[0][0];
    }

    [AvaloniaFact]
    [Feature("CONN-0112")]
    public async Task Shared_memory_is_offered_on_windows_only_and_goes_into_the_connection()
    {
        using (var windows = new Harness(platform: new WindowsHost()))
        {
            var u = new User(windows);
            var editor = u.NewDataSource(windows);
            u.Pick(T("DataSource.Driver"), "SQL Server");
            u.FillField(T("DataSource.Name"), "Local");
            u.FillField(T("DataSource.Host"), "localhost");
            u.Tab("DataSource.TabAdvanced");
            u.Check(SqlServerDriverNames.SharedMemory);
            windows.Screenshot("mssql-shared-memory");
            u.Tab("DataSource.TabGeneral");
            u.Click(T("DataSource.CopyUrl"));
            var copied = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(windows.Window.Clipboard!);
            copied.ShouldNotBeNull().ShouldContain("shared_memory=true");
            u.Click(T("DataSource.Save"));
            windows.Services.DataSources.All.Single().Properties[SqlServerDriverNames.SharedMemory].ShouldBe("true");
            editor.StatusIsError.ShouldBeFalse(editor.Status);
        }

        // Elsewhere the option is not offered; a data source that has it keeps it, among the other properties.
        using var linux = new Harness(platform: new LinuxHost());
        var user = new User(linux);
        linux.Services.DataSources.Save(new DataSource { Name = "FromWindows", DriverId = "sqlserver", Host = "localhost", Properties = { [SqlServerDriverNames.SharedMemory] = "true" } });
        user.ChooseFromMenu(user.TreeRow("FromWindows"), T("Explorer.Edit"));
        user.Tab("DataSource.TabAdvanced");
        user.TryFind<CheckBox>(SqlServerDriverNames.SharedMemory).ShouldBeNull();
        user.TextOf(T("DataSource.OtherProperties")).ShouldBe("shared_memory=true");
    }

    [AvaloniaFact]
    [Feature("CONN-0012")]
    public async Task Client_aliases_of_the_windows_registry_connect_beside_dudes_own()
    {
        var registry = new FakeAliasRegistry(
            ("WinOrders", $"DBMSSOCN,{ms.Host},{Port}"),
            ("Piped", @"DBNMPNTW,\\winbox\pipe\sql\query"),
            ("Local", "DBMSLPCN,localhost"),
            ("Dyn", "DBMSSOCN,dynbox"),
            ("Mine", "DBMSSOCN,nowhere.invalid,1"),
            ("Old", "DBMSRPCN,legacy"),
            ("WinOrders", "DBMSSOCN,second-view.invalid,1"));
        using var h = new Harness(s => s.ClientAliasReader = registry);
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Connections"));
        u.TextOf(T("Settings.ClientAliases")).ShouldBe($"WinOrders = {ms.Host},{Port}\nPiped = np:\\\\winbox\\pipe\\sql\\query\nLocal = lpc:localhost\nDyn = dynbox\nMine = nowhere.invalid,1");
        u.Click(u.Find<TextBox>(T("Settings.ClientAliases"))); // read-only: the user selects and copies from it
        h.Screenshot("mssql-client-aliases");

        // An alias of DUDE's own wins over the registry's of the same name.
        u.TypeInto(u.Find<TextBox>(T("Settings.ServerAliases")), $"sqlserver:mine = {ms.Host},{Port}");
        foreach (var alias in new[] { "WinOrders", "Mine" })
        {
            var source = ms.Add(h, "By " + alias, "master");
            h.Services.DataSources.Save(source with { Host = alias.ToLowerInvariant(), Port = null });
            var console = h.ViewModel.OpenConsole(h.Services.DataSources.Find(source.Id)!);
            (await Query(u, h, console, "SELECT DB_NAME()")).ShouldBe("master", alias);
        }

        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CONN-0012")]
    public void Without_a_registry_no_client_aliases_show()
    {
        using var h = new Harness(s => s.ClientAliasReader = null);
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Connections"));
        u.TryFind<TextBox>(T("Settings.ClientAliases")).ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("EXPL-0216")]
    public async Task Registered_servers_show_their_windows_service_state_through_wmi()
    {
        var wmi = new FakeServices();
        wmi.States[(".", "MSSQLSERVER")] = new ServiceStatus("MSSQLSERVER", "Running", "Auto");
        wmi.States[("oldbox", "MSSQL$ARCHIVE")] = new ServiceStatus("MSSQL$ARCHIVE", "Stopped", "Manual");
        wmi.States[("named", "MSSQL$SALES")] = new ServiceStatus("MSSQL$SALES", "Running", "Auto");
        wmi.States[("pipebox", "MSSQL$NIGHT")] = new ServiceStatus("MSSQL$NIGHT", "Paused", "Auto");
        wmi.Broken.Add("127.0.0.1");
        using var h = new Harness(s => s.ServiceStatusReader = wmi);
        var u = new User(h);
        var store = h.Services.DataSources;
        store.Save(ms.Add(h, "Here", "master", "Fleet") with { Host = "localhost" });
        store.Save(new DataSource { Name = "Archive", DriverId = "sqlserver", Host = "oldbox", Folder = "Fleet", Properties = { ["instance"] = "ARCHIVE" } });
        store.Save(new DataSource { Name = "Sales", DriverId = "sqlserver", Host = @"named\SALES", Port = 1, Folder = "Fleet" });
        store.Save(new DataSource { Name = "Denied", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1, Folder = "Fleet" });
        store.Save(new DataSource { Name = "Unknown", DriverId = "sqlserver", Host = "nobox.invalid", Port = 1, Folder = "Fleet" });
        store.Save(new DataSource { Name = "Piped", DriverId = "sqlserver", Transport = Sdk.Connections.Transport.Socket, SocketPath = @"\\pipebox\pipe\MSSQL$NIGHT\sql\query", Folder = "Fleet" });
        store.Save(new DataSource { Name = "LocalPipe", DriverId = "sqlserver", Transport = Sdk.Connections.Transport.Socket, Folder = "Fleet" });
        store.Save(new DataSource { Name = "Warehouse", DriverId = "postgresql", Host = "127.0.0.1", Port = 1, Folder = "Fleet" });

        u.ChooseFromMenu(u.TreeRow("Fleet"), T("Explorer.CheckStatus"));
        await Until(() => h.Nodes().OfType<DataSourceNode>().All(n => n.State != ServerState.Unknown), "the fleet's status: " + string.Join(", ", h.Nodes().OfType<DataSourceNode>().Select(n => $"{n.Source.Name}={n.State}")));
        Node(h, "Here").IsRunning.ShouldBeTrue();
        Node(h, "Here").StateText.ShouldBe(string.Format(CultureInfo.CurrentCulture, T("Explorer.ServiceState"), "MSSQLSERVER", "Running", "Auto"));
        Node(h, "Archive").IsStopped.ShouldBeTrue();
        Node(h, "Archive").StateText.ShouldBe(string.Format(CultureInfo.CurrentCulture, T("Explorer.ServiceState"), "MSSQL$ARCHIVE", "Stopped", "Manual"));
        Node(h, "Sales").IsRunning.ShouldBeTrue("the instance named in the host");
        Node(h, "Piped").IsStopped.ShouldBeTrue("the instance its pipe names, paused");
        Node(h, "LocalPipe").IsRunning.ShouldBeTrue("the default pipe of this computer");
        u.Find<Control>(T("Explorer.StateStopped")).ShouldNotBeNull();
        h.Screenshot("mssql-registered-wmi");

        // Where WMI cannot tell (access denied, no such service), and for other engines, a connection test does.
        foreach (var name in new[] { "Denied", "Unknown", "Warehouse" })
        {
            Node(h, name).IsUnreachable.ShouldBeTrue(name);
        }

        wmi.Asked.ShouldBe([(".", "MSSQLSERVER"), ("oldbox", "MSSQL$ARCHIVE"), ("named", "MSSQL$SALES"), ("127.0.0.1", "MSSQLSERVER"), ("nobox.invalid", "MSSQLSERVER"), ("pipebox", "MSSQL$NIGHT"), (".", "MSSQLSERVER")], ignoreOrder: true);
    }

    [AvaloniaFact]
    [Feature("EXPL-0217")]
    public async Task Error_logs_open_from_a_windows_share_and_from_the_folder_a_connected_server_names()
    {
        var share = @"\\winbox\C$\Program Files\Microsoft SQL Server\MSSQL16.MSSQLSERVER\MSSQL\Log";
        var folders = new FakeFolders();
        using var h = new Harness(s => s.FileSystem = folders, platform: new WindowsHost());
        var u = new User(h);
        var copied = Directory.CreateDirectory(Path.Combine(h.Root, "share-copy")).FullName;
        File.WriteAllText(Path.Combine(copied, "ERRORLOG"), "2026-12-01 09:00:00.12 Server      Microsoft SQL Server 2022 on Windows.\n", Encoding.Unicode);
        File.WriteAllText(Path.Combine(copied, "ERRORLOG.1"), "2026-11-30 09:00:00.12 Server      The previous start.\n", Encoding.Unicode);
        folders.Folders[share] = [Path.Combine(copied, "ERRORLOG"), Path.Combine(copied, "ERRORLOG.1")];
        h.Services.DataSources.Save(new DataSource { Name = "WinBox", DriverId = "sqlserver", Host = "winbox", Port = 1 });
        void Open(string row) => u.ChooseFromSubmenu(u.TreeRow(row), T("Explorer.AdminMenu"), T("MsLog.OpenOffline"));

        // A stopped Windows server: its log folder on the administrative share.
        Open("WinBox");
        await Until(() => h.ViewModel.Prompt.IsOpen, "the folder question");
        u.AnswerPrompt(share);
        await Until(() => h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Count() == 2, "the logs from the share");
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().First().Text.ShouldContain("on Windows");

        // A connected server suggests the folder of its own current log.
        ms.Add(h, "Live", "master");
        await u.ExpandSource(h, "Live");
        Open("Live");
        await Until(() => h.ViewModel.Prompt.IsOpen, "the folder question");
        var log = (string)(await ms.ScalarAsync("SELECT CAST(SERVERPROPERTY('ErrorLogFileName') AS nvarchar(4000))", "master"))!;
        h.ViewModel.Prompt.Text.ShouldBe(log.StartsWith('/') ? "/var/opt/mssql/log" : log[..log.LastIndexOf('\\')], "the folder of the server's current log, on this computer");
        u.Press(Avalonia.Input.PhysicalKey.Escape);
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EXPL-0217")]
    public async Task A_share_path_is_refused_where_only_windows_opens_shares()
    {
        using var h = new Harness(platform: new LinuxHost());
        var u = new User(h);
        h.Services.DataSources.Save(new DataSource { Name = "WinBox", DriverId = "sqlserver", Host = "winbox", Port = 1 });
        u.ChooseFromSubmenu(u.TreeRow("WinBox"), T("Explorer.AdminMenu"), T("MsLog.OpenOffline"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the folder question");
        u.AnswerPrompt(@"\\winbox\logs");
        await Until(() => h.Services.Notifications.History.Any(n => n.Message == string.Format(CultureInfo.CurrentCulture, T("MsLog.UncNeedsWindows"), @"\\winbox\logs")), "the warning");
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().ShouldBeEmpty();
    }

    /// <summary>
    /// Named pipes and shared memory off Windows: SqlClient cannot use them there, so checking such a server's status
    /// fails at once with the reason instead of asking for a password first (a question nobody answers in a test, which
    /// hung it). Bounded: the status must come within 20 seconds.
    /// </summary>
    [AvaloniaFact]
    [Feature("EXPL-0216", "CONN-0112")]
    public async Task Pipes_and_shared_memory_fail_at_once_off_windows_without_asking_for_a_password()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has named pipes and shared memory.");
        using var h = new Harness();
        var u = new User(h);
        var asked = new List<string>();
        h.Services.PasswordPrompt = (request, _) =>
        {
            asked.Add(request.Source.Name);
            return Task.FromResult<PasswordAnswer?>(null);
        };
        var store = h.Services.DataSources;
        store.Save(new DataSource { Name = "Piped", DriverId = "sqlserver", Transport = Sdk.Connections.Transport.Socket, SocketPath = @"\\pipebox\pipe\sql\query", Folder = "Fleet" });
        store.Save(new DataSource { Name = "LocalPipe", DriverId = "sqlserver", Transport = Sdk.Connections.Transport.Socket, Folder = "Fleet" });
        store.Save(new DataSource { Name = "Memory", DriverId = "sqlserver", Host = "localhost", Folder = "Fleet", Properties = { [SqlServerDriverNames.SharedMemory] = "true" } });

        u.ChooseFromMenu(u.TreeRow("Fleet"), T("Explorer.CheckStatus"));
        await Until(() => h.Nodes().OfType<DataSourceNode>().All(n => n.State != ServerState.Unknown), "the fleet's status", seconds: 20);
        Node(h, "Piped").IsUnreachable.ShouldBeTrue();
        Node(h, "Piped").StateText.ShouldBe("Piped: named pipes connect only from Windows; on this computer connect over TCP (host and port).");
        Node(h, "LocalPipe").StateText.ShouldNotBeNull().ShouldContain("named pipes connect only from Windows");
        Node(h, "Memory").IsUnreachable.ShouldBeTrue();
        Node(h, "Memory").StateText.ShouldBe("Memory: shared memory connects only from Windows; on this computer connect over TCP (host and port).");
        asked.ShouldBeEmpty();
    }
}

/// <summary>The SQL Server driver's property names the tests type.</summary>
internal static class SqlServerDriverNames
{
    public const string SharedMemory = Drivers.SqlServer.SqlServerDriver.SharedMemory;
}
