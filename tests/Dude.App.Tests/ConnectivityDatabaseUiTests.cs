using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Npgsql;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>Connectivity features end to end against the PostgreSQL test server.</summary>
[Collection(PostgresUiCollection.Name)]
public class ConnectivityDatabaseUiTests(PostgresUi pg)
{
    private string AdminConnection => $"Host={pg.Host};Port={pg.Port};Database=shop;Username=dude;Password={PostgresUi.Password};Pooling=false";

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(AdminConnection);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    private static DataSourceNode Node(Harness h, string name) => h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().Single(n => n.Label == name);

    [AvaloniaFact]
    [Feature("CONN-0171", "CONN-0220", "CONN-0209", "CONN-0126", "CONN-0125")]
    public async Task Several_connections_connect_together_and_open_transactions_are_settled_on_disconnect()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h, "Alpha");
        pg.Add(h, "Beta");
        var table = "conn_e2e_tx_" + Guid.NewGuid().ToString("N")[..8];
        await ScalarAsync($"CREATE TABLE sales.{table} (id int)");

        // Both saved sessions selected and connected at once.
        u.Click(u.TreeRow("Alpha"));
        u.Click(u.TreeRow("Beta"), MouseButton.Left, RawInputModifiers.Control);
        u.ChooseFromMenu(u.TreeRow("Beta"), T("Explorer.Connect"));
        await Until(() => Node(h, "Alpha").IsConnected && Node(h, "Beta").IsConnected, "both data sources to connect");

        // One window, a console on each, both running.
        u.Click(u.TreeRow("Beta"));
        u.Click(u.Find<Button>(T("Explorer.Console")));
        (await u.RunInConsole(h, "SELECT 'beta';")).Results.Single().Rows.Single()[0].ShouldBe("beta");
        u.Click(u.TreeRow("Alpha"));
        u.Click(u.Find<Button>(T("Explorer.Console")));
        (await u.RunInConsole(h, "SELECT 'alpha';")).Results.Single().Rows.Single()[0].ShouldBe("alpha");
        h.Services.Connections.Open.Select(c => c.Source.Name).Distinct().Order().ShouldBe(["Alpha", "Beta"]);

        // A transaction left open: disconnecting asks; cancel keeps it, roll back undoes it.
        u.Pick(T("Console.TransactionMode"), nameof(Sdk.Sessions.TransactionMode.Manual));
        await u.RunInConsole(h, $"INSERT INTO sales.{table} VALUES (1);");
        u.Click(u.TreeRow("Alpha"));
        u.ChooseFromMenu(u.TreeRow("Alpha"), T("Explorer.Disconnect"));
        await Until(() => h.ViewModel.Choice.IsOpen, "the question");
        h.ViewModel.Choice.Message.ShouldContain("Alpha");
        h.Screenshot("80-open-transaction");
        u.Answer(h, T("Common.Cancel"));
        Node(h, "Alpha").IsConnected.ShouldBeTrue();
        u.Click(u.TreeRow("Alpha"));
        u.ChooseFromMenu(u.TreeRow("Alpha"), T("Explorer.Disconnect"));
        await Until(() => h.ViewModel.Choice.IsOpen, "the question");
        u.Press(PhysicalKey.Escape);
        await Until(() => !h.ViewModel.Choice.IsOpen, "the question to close");
        Node(h, "Alpha").IsConnected.ShouldBeTrue("Escape cancels");
        u.Click(u.TreeRow("Alpha"));
        u.ChooseFromMenu(u.TreeRow("Alpha"), T("Explorer.Disconnect"));
        await Until(() => h.ViewModel.Choice.IsOpen, "the question");
        u.Answer(h, T("Console.Rollback"));
        await Until(() => !Node(h, "Alpha").IsConnected, "the disconnect");
        (await ScalarAsync($"SELECT count(*) FROM sales.{table}")).ShouldBe(0L);

        // Reconnecting with an open transaction: commit keeps the row.
        h.ViewModel.Factory.Show(h.ViewModel.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().First(c => c.Source.Name == "Alpha"));
        await u.RunInConsole(h, $"INSERT INTO sales.{table} VALUES (2);");
        u.Click(u.TreeRow("Alpha"));
        u.ChooseFromMenu(u.TreeRow("Alpha"), T("Explorer.Reconnect"));
        await Until(() => h.ViewModel.Choice.IsOpen, "the question");
        u.Answer(h, T("Console.Commit"));
        await Until(() => Node(h, "Alpha").IsConnected, "the reconnect");
        (await ScalarAsync($"SELECT count(*) FROM sales.{table}")).ShouldBe(1L);

        // Without a transaction nobody is asked.
        u.Click(u.TreeRow("Beta"));
        u.ChooseFromMenu(u.TreeRow("Beta"), T("Explorer.Disconnect"));
        await Until(() => !Node(h, "Beta").IsConnected, "the disconnect");
        h.ViewModel.Choice.IsOpen.ShouldBeFalse();
        await h.Services.Connections.DisconnectAllAsync();
        await ScalarAsync($"DROP TABLE sales.{table}");
    }

    [AvaloniaFact]
    [Feature("CONN-0325", "UIUX-0127")]
    public void A_data_source_opens_in_a_window_of_its_own()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h, "Solo");
        u.ChooseFromMenu(u.TreeRow("Solo"), T("Explorer.OpenInNewWindow"));
        var windows = h.ViewModel.Windows!.Windows;
        windows.Count.ShouldBe(2);
        var other = (MainWindowViewModel)windows[1].DataContext!;
        other.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Source.Name.ShouldBe("Solo");
        windows[1].Close();
    }

    [AvaloniaFact]
    [Feature("CONN-0187", "ADMN-0025")]
    public async Task The_database_password_is_changed_from_the_explorer()
    {
        var role = "e2e_pw_" + Guid.NewGuid().ToString("N")[..8];
        await ScalarAsync($"CREATE ROLE {role} LOGIN PASSWORD 'old-pw'");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = h.Services.DataSources.Save(new DataSource
            {
                Name = "Rotating",
                Host = pg.Host,
                Port = pg.Port,
                Database = "shop",
                User = role,
                Tls = new TlsSettings { Mode = TlsMode.Disable },
            });
            h.Services.Secrets.Set(source.SecretKey, "old-pw");

            // Typed twice; a mismatch changes nothing.
            u.ChooseFromSubmenu(u.TreeRow("Rotating"), T("Explorer.AdminMenu"), T("Explorer.ChangePassword"));
            u.AnswerPrompt("new-pw");
            u.AnswerPrompt("other");
            await Until(() => h.ViewModel.Toasts.Any(t => t.Message == T("Explorer.PasswordsDiffer")), "the warning");
            u.ChooseFromSubmenu(u.TreeRow("Rotating"), T("Explorer.AdminMenu"), T("Explorer.ChangePassword"));
            u.AnswerPrompt("new-pw");
            u.AnswerPrompt("new-pw");
            await Until(() => h.ViewModel.Toasts.Any(t => t.Message == Dude.App.Localization.Loc.Instance.Format("Explorer.PasswordChanged", "Rotating")), "the change");
            h.Services.Secrets.Get(source.SecretKey).ShouldBe("new-pw");
            await using var check = new NpgsqlConnection($"Host={pg.Host};Port={pg.Port};Database=shop;Username={role};Password=new-pw;Pooling=false");
            await check.OpenAsync(TestContext.Current.CancellationToken);

            // A refused change says why.
            await ScalarAsync($"ALTER ROLE {role} NOLOGIN");
            await h.Services.Connections.DisconnectAllAsync();
            u.ChooseFromSubmenu(u.TreeRow("Rotating"), T("Explorer.AdminMenu"), T("Explorer.ChangePassword"));
            u.AnswerPrompt("third-pw");
            u.AnswerPrompt("third-pw");
            await Until(() => h.ViewModel.Toasts.Any(t => t.Title == T("Explorer.ChangePassword") && t.Notification.Severity == Core.Notifications.NotificationSeverity.Error), "the error");
        }
        finally
        {
            await ScalarAsync($"DROP ROLE IF EXISTS {role}");
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0045", "CONN-0168", "CONN-0080")]
    public async Task A_url_only_data_source_connects_and_tells_the_server_its_name_only_when_asked()
    {
        using var h = new Harness();
        var u = new User(h);
        u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), "Shop by URL");
        u.Pick(T("DataSource.ConnectBy"), T("DataSource.ByUrl"));
        u.FillField(T("DataSource.DatabaseUrl"), $"postgresql://dude:{PostgresUi.Password}@{pg.Host}:{pg.Port}/shop?sslmode=disable");
        u.Tab("DataSource.TabOptions");
        u.Check(T("DataSource.SendAppName"), false);
        u.Click(T("DataSource.Save"));

        u.Click(u.TreeRow("Shop by URL"));
        u.Click(u.Find<Button>(T("Explorer.Console")));
        var console = await u.RunInConsole(h, "SELECT current_database(), current_setting('application_name');");
        console.Results.Single().Rows.Single().ShouldBe(["shop", string.Empty]);

        // Sending the name again: new sessions show DUDE.
        h.ViewModel.Factory.Show(h.ViewModel.Factory.OpenDocuments.OfType<DataSourceEditorViewModel>().Single());
        u.Tab("DataSource.TabOptions");
        u.Check(T("DataSource.SendAppName"));
        u.Click(T("DataSource.Save"));
        await h.Services.Connections.DisconnectAllAsync();
        u.Click(u.TreeRow("Shop by URL"));
        u.Click(u.Find<Button>(T("Explorer.Console")));
        (await u.RunInConsole(h, "SELECT current_setting('application_name');")).Results.Single().Rows.Single()[0].ShouldBe("DUDE");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CONN-0194", "ADMN-0041", "ADMN-0145")]
    public async Task Production_protection_reads_asks_before_changes_and_refuses_updates_and_deletes()
    {
        var table = "conn_e2e_prod_" + Guid.NewGuid().ToString("N")[..8];
        await ScalarAsync($"CREATE TABLE sales.{table} (id int)");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = pg.Add(h, "Live");
            h.Services.DataSources.Save(h.Services.DataSources.Find(source.Id)! with { ConnectionType = ConnectionTypes.Production });

            // The Production type gets production protection.
            h.ViewModel.OpenConnectionTypes();
            u.Click(u.Find<TextBlock>(ConnectionTypes.Production));
            u.Pick(T("Types.TransactionMode"), nameof(Sdk.Sessions.TransactionMode.Manual));
            u.Pick(T("Types.SafeMode"), nameof(SafeModeLevel.ProtectData));
            u.Click(T("Types.Save"));
            ConnectionTypes.SafeModeOf(h.Services.DataSources.Find(source.Id)!, h.Services.DataSources.ConnectionTypes).ShouldBe(SafeModeLevel.ProtectData);

            u.Click(u.TreeRow("Live"));
            u.Click(u.Find<Button>(T("Explorer.Console")));
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            u.Pick(T("Console.TransactionMode"), nameof(Sdk.Sessions.TransactionMode.Auto));
            (await u.RunInConsole(h, "SELECT 7;")).Results.Single().Rows.Single()[0].ShouldBe(7);

            // An insert is confirmed first.
            u.TypeInto(u.Find<Control>(T("Console.Editor")), $"INSERT INTO sales.{table} VALUES (1);");
            u.Click(u.Find<Button>(T("Console.RunScript")));
            await Until(() => console.Question is not null, "the confirmation");
            u.Click(u.Find<Button>(T("Common.Ok")));
            await Until(() => !console.IsRunning, "the insert");
            (await ScalarAsync($"SELECT count(*) FROM sales.{table}")).ShouldBe(1L);

            // Updates and deletes are refused.
            var refused = await u.RunInConsole(h, $"DELETE FROM sales.{table} WHERE id = 1;");
            refused.Output.ShouldContain(line => line.Contains("Production protection", StringComparison.Ordinal));
            (await ScalarAsync($"SELECT count(*) FROM sales.{table}")).ShouldBe(1L);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ScalarAsync($"DROP TABLE sales.{table}");
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0153")]
    public async Task Browsing_and_each_console_use_their_own_server_sessions()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h, "Sessions");
        u.ChooseFromMenu(u.TreeRow("Sessions"), T("Explorer.Connect"));
        await Until(() => Node(h, "Sessions").IsConnected, "the explorer to connect");

        async Task<int> Pid()
        {
            u.Click(u.TreeRow("Sessions"));
            u.Click(u.Find<Button>(T("Explorer.Console")));
            return (int)(await u.RunInConsole(h, "SELECT pg_backend_pid();")).Results.Single().Rows.Single()[0]!;
        }

        var first = await Pid();
        var second = await Pid();
        first.ShouldNotBe(second, "each console has its own session");
        var sessions = h.Services.Connections.Open.Where(c => c.Source.Name == "Sessions").Select(c => c.Session.SessionId).Distinct().ToList();
        sessions.Count.ShouldBeGreaterThanOrEqualTo(3, "the explorer reads metadata on sessions of its own");
        await h.Services.Connections.DisconnectAllAsync();
    }
}
