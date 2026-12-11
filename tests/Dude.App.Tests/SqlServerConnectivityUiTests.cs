using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Cli;
using Dude.Core.Connections;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server connections as a user keeps them: several named connections to one server with their own login, colour and
/// password choice, cloud and local icons, idle connections closed per connection type, launching from a command line or a
/// dude:// link (with the confirmation, files run on the connection, solutions of SQL projects), pooled server connections
/// and clearing the pool, a console that lost its session or moves to another connection, a default database shown alone,
/// and connection lists exported and imported with or without their passwords.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerConnectivityUiTests(SqlServerUi ms)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    private string Port => ms.Port.ToString(CultureInfo.InvariantCulture);

    /// <summary>Fills a new SQL Server data source in the editor and saves it.</summary>
    private void NewSource(User u, Harness h, string name, string user, string? password, string database = "shop", string? color = null, string? host = null)
    {
        u.NewDataSource(h);
        u.Pick(T("DataSource.Driver"), "SQL Server");
        u.FillField(T("DataSource.Name"), name);
        u.FillField(T("DataSource.Host"), host ?? ms.Host);
        u.FillField(T("DataSource.Port"), host is null ? Port : "1433");
        u.FillField(T("DataSource.Database"), database);
        u.FillField(T("DataSource.User"), user);
        if (password is null)
        {
            u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Prompt"));
        }
        else
        {
            u.FillField(T("DataSource.Password"), password);
        }

        if (color is not null)
        {
            u.FillField(T("DataSource.OwnColor"), color);
        }

        u.Tab("DataSource.TabTls");
        u.Pick(T("DataSource.Ssl"), nameof(Sdk.Connections.TlsMode.Prefer));
        u.Tab("DataSource.TabGeneral");
        u.Click(T("DataSource.Save"));
    }

    /// <summary>Opens a console on a data source from the tree (its row, then the explorer's console button).</summary>
    private static QueryConsoleViewModel OpenConsole(User u, Harness h, string name)
    {
        u.Click(u.TreeRow(name));
        u.Click(u.Find<Button>(T("Explorer.Console")));
        return h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
    }

    /// <summary>Types a query into the console, runs it, and gives back the first value of the last result.</summary>
    private static async Task<object?> Query(User u, Harness h, QueryConsoleViewModel console, string sql, Func<bool>? beforeResults = null)
    {
        var before = console.Log.Count;
        u.Write(h, console, sql);
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        if (beforeResults is not null)
        {
            await Until(beforeResults, "the prompt before the query runs");
            return null;
        }

        await Until(() => !console.IsRunning && console.Log.Count > before, "the query: " + string.Join(" / ", console.Output));
        return console.Results.Count == 0 ? null : console.Results[^1].Rows[0][0];
    }

    private static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    [AvaloniaFact]
    [Feature("CONN-0013", "CONN-0281", "CONN-0295", "CONN-0296", "CONN-0313", "CONN-0135")]
    public async Task Several_named_connections_to_one_server_keep_their_own_login_colour_and_password_choice()
    {
        await ms.SqlAsync("IF SUSER_ID('dude_reader') IS NULL CREATE LOGIN dude_reader WITH PASSWORD = 'Reader-pw-2026', CHECK_POLICY = OFF", "master");
        using var h = new Harness();
        var u = new User(h);

        // Three connections to the same server, each under its own name: sa with the password remembered and a colour,
        // a reader whose password is asked every time, and sa again with the password printed by a shell command.
        NewSource(u, h, "Shop as admin", "sa", SqlServerUi.SaPassword, color: "#C0392B");
        NewSource(u, h, "Shop as reader", "dude_reader", password: null, database: "master");
        u.NewDataSource(h);
        u.Pick(T("DataSource.Driver"), "SQL Server");
        u.FillField(T("DataSource.Name"), "Shop by command");
        u.FillField(T("DataSource.Host"), ms.Host);
        u.FillField(T("DataSource.Port"), Port);
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), "sa");
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Command"));
        u.FillField(T("DataSource.PasswordCommand"), $"printf %s '{SqlServerUi.SaPassword}'");
        u.Click(T("DataSource.Save"));

        // A fourth one names an Azure SQL server: a cloud icon tells it from the local ones (nothing connects to it).
        NewSource(u, h, "Azure shop", "admin@contoso", "unused", host: "dude-e2e.database.windows.net");
        var store = h.Services.DataSources;
        store.All.Count.ShouldBe(4);
        store.All.Count(s => s.Host == ms.Host && s.Port == ms.Port).ShouldBe(3, "three connections to one server coexist");
        h.SourceNode("Azure shop").Icon.ShouldBe("Cloud");
        h.SourceNode("Shop as admin").Icon.ShouldBe("Database");
        h.Screenshot("mssql-connections-to-one-server");

        // The admin console: its tab shows the connection's own name, not the server's, and its bars take the colour.
        var admin = OpenConsole(u, h, "Shop as admin");
        admin.Title.ShouldBe("Shop as admin");
        admin.Title.ShouldNotContain(ms.Host);
        admin.Color.ShouldBe("#C0392B");
        Text(await Query(u, h, admin, "SELECT SUSER_NAME()")).ShouldBe("sa");
        h.Services.Secrets.Get(store.FindByName("Shop as admin")!.SecretKey).ShouldBe(SqlServerUi.SaPassword, "the remembered password is kept");

        // The reader: the password is asked, used and, not remembered, asked again next time.
        var reader = OpenConsole(u, h, "Shop as reader");
        await Query(u, h, reader, "SELECT SUSER_NAME()", () => h.ViewModel.Prompt is { IsOpen: true, IsSecret: true });
        u.Type("Reader-pw-2026");
        u.Check(T("DataSource.SavePassword"), false);
        u.Click(u.Find<Button>(T("Common.Ok")));
        await Until(() => !reader.IsRunning && reader.Results.Count == 1, "the reader's query");
        Text(reader.Results[0].Rows[0][0]).ShouldBe("dude_reader");
        h.Services.Secrets.Get(store.FindByName("Shop as reader")!.SecretKey).ShouldBeNull();

        // The shell command gives the password of the third.
        var command = OpenConsole(u, h, "Shop by command");
        Text(await Query(u, h, command, "SELECT SUSER_NAME() + '@' + DB_NAME()")).ShouldBe("sa@shop");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CONN-0131")]
    public async Task Idle_connections_close_after_their_types_limit_or_their_own_and_zero_keeps_them()
    {
        using var h = new Harness();
        var u = new User(h);
        var store = h.Services.DataSources;
        var typed = ms.Add(h, "Typed");
        store.Save(store.Find(typed.Id)! with { ConnectionType = ConnectionTypes.Test });
        var own = ms.Add(h, "Own limit");
        store.Save(store.Find(own.Id)! with { ConnectionType = ConnectionTypes.Test });
        ms.Add(h, "Kept");

        // The Test type closes connections idle for 5 minutes; "Own limit" waits 30 (its own setting); Development never.
        u.ChooseFromMenu(u.TreeRow("Typed"), T("Explorer.ConnectionTypes"));
        var types = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ConnectionTypesViewModel>();
        u.Click(u.Find<ListBox>(T("Types.Title")).ContainerFromIndex(1)!);
        types.Selected!.Name.ShouldBe(ConnectionTypes.Test);
        u.TypeInto(u.Find<TextBox>(T("Types.IdleDisconnect")), "-1");
        u.Click(u.Find<Button>(T("Types.Save")));
        types.Status.ShouldBe(T("Types.BadMinutes"));
        u.TypeInto(u.Find<TextBox>(T("Types.IdleDisconnect")), "5");
        u.Click(u.Find<Button>(T("Types.Save")));
        types.Status.ShouldBe(T("Types.Saved"));
        store.AllConnectionTypes.Single(t => t.Name == ConnectionTypes.Test).IdleDisconnectMinutes.ShouldBe(5);
        h.Screenshot("mssql-type-idle-disconnect");

        u.ChooseFromMenu(u.TreeRow("Own limit"), T("Explorer.Edit"));
        u.Tab("DataSource.TabOptions");
        u.FillField(T("DataSource.IdleDisconnect"), "30");
        u.Click(T("DataSource.Save"));

        foreach (var name in new[] { "Typed", "Own limit", "Kept" })
        {
            await u.ExpandSource(h, name);
        }

        bool Connected(string name) => h.Services.Connections.Open.Any(c => c.Source.Name == name);
        var start = DateTimeOffset.UtcNow;
        var offset = TimeSpan.FromMinutes(6);
        var monitor = h.Services.Monitor;
        monitor.Clock = () => start + offset;
        monitor.Interval = TimeSpan.FromMilliseconds(100);
        monitor.Start();
        await Until(() => !Connected("Typed"), "the type's idle limit");
        h.ViewModel.Toasts.ShouldContain(t => t.Title == "Typed" && t.Message == T("Monitor.IdleDisconnect"));
        Connected("Own limit").ShouldBeTrue("its own limit is longer than its type's");
        Connected("Kept").ShouldBeTrue("Development has no limit");

        offset = TimeSpan.FromMinutes(31);
        await Until(() => !Connected("Own limit"), "the data source's own limit");
        Connected("Kept").ShouldBeTrue();
        monitor.Stop();
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CONN-0017", "CONN-0018", "CONN-0304", "CONN-0305")]
    public async Task A_command_line_or_a_link_connects_after_confirmation_and_opens_scripts_and_solutions()
    {
        using var h = new Harness();
        var u = new User(h);

        // The user asks to confirm connections that come from outside.
        u.OpenSettingsPage(T("Settings.Page.Connections"));
        u.Check(T("Settings.ConfirmCommandLineConnections"));
        h.Services.Settings.Current.Connectivity.ConfirmCommandLineConnections.ShouldBeTrue();

        var script = Path.Combine(h.Root, "count.sql");
        File.WriteAllText(script, "SELECT COUNT(*) AS databases FROM sys.databases WHERE name = DB_NAME();");
        var spec = $"driver=sqlserver|host={ms.Host}|port={ms.Port}|database=shop|user=sa|password={SqlServerUi.SaPassword}|prop.encrypt=optional|prop.application_name=dude-cli|name=CLI shop";
        var options = CommandLineParser.Parse(["--connect", spec, script]).Options;

        // Declined: the script opens, nothing connects and no data source is added.
        h.ViewModel.AttachCommandLine(options, null);
        await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
        h.ViewModel.Confirm.Message.ShouldContain(ms.Host);
        h.ViewModel.Confirm.Message.ShouldContain("CLI shop");
        h.Screenshot("mssql-command-line-confirm");
        u.Click("ConfirmNo");
        Harness.Pump();
        h.Services.DataSources.FindByName("CLI shop").ShouldBeNull();
        h.ViewModel.Factory.CloseAllTabs();

        // Accepted: it connects, and the script opened with it runs on that connection.
        h.ViewModel.AttachCommandLine(options, null);
        await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
        u.Click("ConfirmYes");
        await Until(() => h.Services.DataSources.FindByName("CLI shop") is not null, "the command-line data source");
        var source = h.Services.DataSources.FindByName("CLI shop")!;
        var file = h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single(f => f.Path == script);
        file.Target.Selected!.Value.ShouldBe(source.Id);
        h.ViewModel.Factory.ActiveDocument.ShouldBe(file);
        u.Click(u.Find<Button>(T("File.Run")));
        await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel { IsRunning: false, Results.Count: 1 }, "the script's run");
        var console = (QueryConsoleViewModel)h.ViewModel.Factory.ActiveDocument!;
        console.Source.Id.ShouldBe(source.Id);
        Text(console.Results[0].Rows[0][0]).ShouldBe("1");
        Text(ms.Scalar("SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE program_name = 'dude-cli'")).ShouldNotBe("0");
        await h.Services.Connections.DisconnectAllAsync();

        // A dude:// link from a browser connects the same way.
        var link = $"dude://connect?driver=sqlserver&host={ms.Host}&port={ms.Port}&database=master&user=sa&password={Uri.EscapeDataString(SqlServerUi.SaPassword)}&name=Linked&console=true";
        h.ViewModel.AttachCommandLine(CommandLineParser.Parse([link]).Options, null);
        await Until(() => h.ViewModel.Confirm.IsOpen, "the link's confirmation");
        u.Click("ConfirmYes");
        await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel { Source.Name: "Linked" }, "the link's console");
        var linked = (QueryConsoleViewModel)h.ViewModel.Factory.ActiveDocument!;
        Text(await Query(u, h, linked, "SELECT DB_NAME()")).ShouldBe("master");
        await h.Services.Connections.DisconnectAllAsync();

        // A solution names SQL projects: they open in the Projects tool. One without any says so; a broken one says why.
        var project = Dude.Tools.SqlServer.SqlProject.Create(Path.Combine(h.Root, "Shop"), "Shop", Dude.Tools.SqlServer.SqlPlatform.Default);
        var solution = Path.Combine(h.Root, "Shop.sln");
        File.WriteAllText(solution, """
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{00D1A9C2-B5F0-4AF3-8072-F6C62B433612}") = "Shop", "Shop\Shop.sqlproj", "{9A3C1E2B-4C5D-4E6F-8A9B-0C1D2E3F4A5B}"
            EndProject
            Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "Tools", "Tools\Tools.csproj", "{1B2C3D4E-5F60-4718-92A3-B4C5D6E7F809}"
            EndProject
            """);
        h.ViewModel.AttachCommandLine(CommandLineParser.Parse([solution]).Options, null);
        await Until(() => h.ViewModel.Factory.SqlProjects.Projects.Any(p => p.FilePath == project.FilePath), "the solution's project");
        var empty = Path.Combine(h.Root, "Empty.slnx");
        File.WriteAllText(empty, "<Solution><Project Path=\"Tools/Tools.csproj\" /></Solution>");
        h.ViewModel.AttachCommandLine(CommandLineParser.Parse([empty]).Options, null);
        await Until(() => h.Services.Notifications.History.Any(n => n.Message == T("SqlProj.NoProjectsInSolution")), "the empty solution's warning");
        var broken = Path.Combine(h.Root, "Broken.slnx");
        File.WriteAllText(broken, "<Solution>");
        h.ViewModel.AttachCommandLine(CommandLineParser.Parse([broken]).Options, null);
        await Until(() => h.Services.Notifications.History.Any(n => n.Title == "Broken.slnx" && n.Severity == Core.Notifications.NotificationSeverity.Error), "the broken solution's error");
    }

    [AvaloniaFact]
    [Feature("CONN-0014", "CONN-0306")]
    public async Task Pooled_server_connections_are_reused_and_the_pool_is_cleared_on_request()
    {
        using var h = new Harness();
        var u = new User(h);
        ms.Add(h, "Pooled");
        u.ChooseFromMenu(u.TreeRow("Pooled"), T("Explorer.Edit"));
        u.Tab("DataSource.TabAdvanced");
        u.Check("pooling");
        u.FillField("application_name", "dude-pool-e2e");
        u.Click(T("DataSource.Save"));
        const string Sessions = "SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE program_name = 'dude-pool-e2e'";

        // A console's session: closing it leaves the server connection in the pool.
        var first = OpenConsole(u, h, "Pooled");
        var spid = Text(await Query(u, h, first, "SELECT @@SPID"));
        h.ViewModel.Factory.CloseTab(first);
        await h.Services.Connections.DisconnectAllAsync();
        Text(ms.Scalar(Sessions)).ShouldBe("1", "the pool keeps the closed session's connection");

        // The next one (a tool, a test, a console) reuses it: no new login.
        var second = OpenConsole(u, h, "Pooled");
        Text(await Query(u, h, second, "SELECT @@SPID")).ShouldBe(spid);
        h.ViewModel.Factory.CloseTab(second);
        await h.Services.Connections.DisconnectAllAsync();

        // Clear connection pools closes the idle ones.
        u.ChooseFromSubmenu(u.TreeRow("Pooled"), T("Explorer.SqlServerTools"), T("Explorer.ClearPools"));
        h.ViewModel.Toasts.ShouldContain(t => t.Message == T("Explorer.PoolsCleared"));
        await Until(() => Text(ms.Scalar(Sessions)) == "0", "the pooled connection to close");
    }

    [AvaloniaFact]
    [Feature("CONN-0307", "CONN-0308")]
    public async Task A_console_reconnects_after_losing_its_session_and_moves_to_another_connection_with_its_text()
    {
        using var h = new Harness();
        var u = new User(h);
        ms.Add(h, "Main");
        ms.Add(h, "Other", database: "master");
        var console = OpenConsole(u, h, "Main");
        var spid = Text(await Query(u, h, console, "SELECT @@SPID"));

        // The server ends the session: the next run connects again and runs, the script still there.
        await ms.SqlAsync($"KILL {spid}", "master");
        const string Script = "SELECT DB_NAME()";
        Text(await Query(u, h, console, Script)).ShouldBe("shop");
        console.Output.ShouldContain(T("Console.Reconnecting"));
        console.Text.ShouldBe(Script);

        // Another connection chosen in the console's bar: same text, the other server session.
        u.Pick(h.In<ComboBox>(console, T("Console.DataSource")), "Other");
        await Until(() => console.Source.Name == "Other", "the move");
        console.Text.ShouldBe(Script);
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count > 0 && Text(console.Results[^1].Rows[0][0]) == "master", "the run on the other connection");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CONN-0161", "CONN-0164")]
    public async Task A_default_database_shows_alone_and_connection_lists_travel_with_or_without_passwords()
    {
        var db = await ms.NewDatabaseAsync("only");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var store = h.Services.DataSources;
            ms.Add(h, "Alone", database: db);

            // The default database is the one the connection opens; the other databases are listed beside it.
            var node = await u.ExpandSource(h, "Alone");
            await Until(() => node.Model is not null && node.Children.Count > 0, "the tree");
            node.Model!.Name.ShouldBe(db);
            node.Children.ShouldContain(c => c.Label == T("Explorer.Databases"));
            u.ChooseFromMenu(u.TreeRow("Alone"), T("Explorer.Disconnect"));
            await Until(() => !h.Services.Connections.IsConnected(node.Source.Id), "the disconnect");

            // Shown alone, its schemas sit right under the connection and no other database is listed.
            u.ChooseFromMenu(u.TreeRow("Alone"), T("Explorer.Edit"));
            u.Tab("DataSource.TabOptions");
            u.Check(T("DataSource.SingleDatabase"));
            u.Click(T("DataSource.Save"));
            node = await u.ExpandSource(h, "Alone");
            await Until(() => node.Model is not null && node.Children.Count > 0, "the tree");
            node.Model!.Name.ShouldBe(db);
            node.Children.ShouldNotContain(c => c.Label == T("Explorer.Databases"));
            h.Nodes().OfType<DatabaseNode>().ShouldNotContain(d => d.Source == node);
            await h.Services.Connections.DisconnectAllAsync();

            // Exported with a password, the file carries the saved password encrypted; imported elsewhere, it connects.
            var file = Path.Combine(h.Root, "connections.zip");
            var explorer = h.ViewModel.Factory.Explorer;
            explorer.PickFile = _ => Task.FromResult<string?>(file);
            u.ChooseFromSubmenu(u.TreeRow("Alone"), T("Explorer.ImportExport"), T("Explorer.ExportFile"));
            await Until(() => h.ViewModel.Prompt.IsOpen, "the export password");
            u.Answer("travel-pw");
            await Until(() => File.Exists(file), "the export");
            store.Remove(store.FindByName("Alone")!.Id, h.Services.Secrets);
            store.Save(new DataSource { Name = "Anchor" });
            u.ChooseFromSubmenu(u.TreeRow("Anchor"), T("Explorer.ImportExport"), T("Explorer.ImportFile"));
            await Until(() => h.ViewModel.Prompt.IsOpen, "the import password");
            u.Answer("travel-pw");
            await Until(() => store.FindByName("Alone") is not null, "the import");
            var console = OpenConsole(u, h, "Alone");
            Text(await Query(u, h, console, "SELECT DB_NAME()")).ShouldBe(db);
            await h.Services.Connections.DisconnectAllAsync();

            // Without a password the list has no passwords: the connection asks for one.
            var plain = Path.Combine(h.Root, "plain.zip");
            explorer.PickFile = _ => Task.FromResult<string?>(plain);
            u.ChooseFromSubmenu(u.TreeRow("Alone"), T("Explorer.ImportExport"), T("Explorer.ExportFile"));
            await Until(() => h.ViewModel.Prompt.IsOpen, "the export password");
            u.Answer(string.Empty);
            await Until(() => File.Exists(plain), "the plain export");
            u.ChooseFromSubmenu(u.TreeRow("Anchor"), T("Explorer.ImportExport"), T("Explorer.ImportFile"));
            await Until(() => store.FindByName("Alone (2)") is not null, "the plain import");
            h.Services.Secrets.Get(store.FindByName("Alone (2)")!.SecretKey).ShouldBeNull();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
