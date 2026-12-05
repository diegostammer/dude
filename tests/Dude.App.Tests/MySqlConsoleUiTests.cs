using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using MySqlConnector;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// One MySQL or MariaDB server for the console tests, started when a test asks for its image (the other one stops
/// first: one container at a time). DUDE_TEST_MYSQL_IMAGE and DUDE_TEST_MARIADB_IMAGE choose other versions.
/// </summary>
public sealed class MySqlConsoleServers : IAsyncLifetime
{
    public const string Password = "dude-test";

    private IContainer? _container;

    public string? Image { get; private set; }

    public static string MySqlImage => Environment.GetEnvironmentVariable("DUDE_TEST_MYSQL_IMAGE") is { Length: > 0 } image ? image : "mysql:8.4";

    public static string MariaDbImage => Environment.GetEnvironmentVariable("DUDE_TEST_MARIADB_IMAGE") is { Length: > 0 } image ? image : "mariadb:11";

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>Runs <paramref name="image"/> with a "shop" database holding orders.</summary>
    public async Task StartAsync(string image)
    {
        if (Image == image)
        {
            return;
        }

        await DisposeAsync();
        _container = new ContainerBuilder(image)
            .WithName($"dude-test-my-con-{Guid.NewGuid():N}"[..28])
            .WithEnvironment("MYSQL_ROOT_PASSWORD", Password)
            .WithEnvironment("MYSQL_DATABASE", "shop")
            .WithEnvironment("MARIADB_ROOT_PASSWORD", Password)
            .WithEnvironment("MARIADB_DATABASE", "shop")
            .WithPortBinding(3306, true)
            .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(), o => o.WithTimeout(TimeSpan.FromMinutes(4))))
            .Build();
        await _container.StartAsync();
        Image = image;
        await using var db = new MySqlConnection(LoginWorks.ConnectionString(_container));
        await db.OpenAsync();
        await using var create = new MySqlCommand(
            "CREATE TABLE orders (id INT AUTO_INCREMENT PRIMARY KEY, total DECIMAL(10,2) NOT NULL, note VARCHAR(50));" +
            "INSERT INTO orders (total, note) VALUES (10, 'first'), (20, NULL), (30, 'third');", db);
        await create.ExecuteNonQueryAsync();
    }

    /// <summary>A data source for the running server (password saved).</summary>
    public DataSource Add(Harness h, string name)
    {
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = name,
            DriverId = "mysql",
            Host = _container!.Hostname,
            Port = _container.GetMappedPublicPort(3306),
            Database = "shop",
            User = "root",
            PasswordSource = PasswordSource.Saved,
            Tls = new TlsSettings { Mode = TlsMode.Prefer },
        });
        h.Services.Secrets.Set(source.SecretKey, Password);
        return source;
    }

    /// <summary>Ready when root can log in over TCP (the entrypoint's temporary server listens on the socket only).</summary>
    private sealed class LoginWorks : DotNet.Testcontainers.Configurations.IWaitUntil
    {
        public static string ConnectionString(IContainer container) =>
            $"Server={container.Hostname};Port={container.GetMappedPublicPort(3306)};User ID=root;Password={Password};Database=shop;" +
            "Pooling=false;Connection Timeout=3;SSL Mode=None;Allow Public Key Retrieval=true;Allow User Variables=true";

        public async Task<bool> UntilAsync(IContainer container)
        {
            try
            {
                await using var db = new MySqlConnection(ConnectionString(container));
                await db.OpenAsync();
                return true;
            }
            catch (Exception e) when (e is MySqlException or System.Net.Sockets.SocketException or TimeoutException or InvalidOperationException or IOException)
            {
                await Task.Delay(500);
                return false;
            }
        }
    }
}

[CollectionDefinition(Name)]
public sealed class MySqlConsoleCollection : ICollectionFixture<MySqlConsoleServers>
{
    public const string Name = "mysql-console";
}

/// <summary>The query console on MySQL and on MariaDB, as a user drives it: completion, formatting, DELIMITER scripts, warnings, guards, plans.</summary>
[Collection(MySqlConsoleCollection.Name)]
public class MySqlConsoleUiTests(MySqlConsoleServers servers)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    private static string Loc(string key, params object[] args) => Dude.App.Localization.Loc.Instance.Format(key, args);

    [AvaloniaFact]
    [Feature("CODE-0003", "CODE-0154", "CODE-0155", "EDIT-0045", "EDIT-0139", "EDIT-0145", "EXEC-0123", "EXEC-0125", "EXEC-0128", "EXEC-0134")]
    public Task A_mysql_console_completes_formats_runs_delimiter_scripts_and_explains() => DriveAsync(MySqlConsoleServers.MySqlImage, "My shop");

    [AvaloniaFact]
    [Feature("CODE-0003", "CODE-0155", "EDIT-0045", "EDIT-0139", "EDIT-0145", "EXEC-0123", "EXEC-0125", "EXEC-0128", "EXEC-0134")]
    public Task A_mariadb_console_completes_formats_runs_delimiter_scripts_and_explains() => DriveAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    private async Task DriveAsync(string image, string name)
    {
        await servers.StartAsync(image);
        using var h = new Harness();
        var u = new User(h);
        var source = servers.Add(h, name);
        var node = await u.ExpandSource(h, name);
        var mariaDb = node.Server!.Product == "MariaDB";
        var console = h.ViewModel.OpenConsole(source);

        // Run the statement at the caret: the session opens and the dialect follows the server.
        u.Write(h, console, "SELECT VERSION() AS v");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the version");
        console.Dialect.Product.ShouldBe(node.Server.Product);
        console.Dialect.ServerVersion.ShouldBe(node.Server.Version);

        // Completion: statements of this server, database.table, columns, system variables after @@.
        u.Write(h, console, "REP");
        u.Press(PhysicalKey.Space, Ctrl);
        u.TryFind<TextBlock>("REPLACE INTO").ShouldNotBeNull();
        u.Press(PhysicalKey.Escape);
        u.Write(h, console, "BEGI");
        u.Press(PhysicalKey.Space, Ctrl);
        (u.TryFind<TextBlock>("BEGIN NOT ATOMIC") is not null).ShouldBe(mariaDb, "MariaDB's compound statement only");
        u.Press(PhysicalKey.Escape);
        u.Write(h, console, "SELECT * FROM shop.ord");
        u.Press(PhysicalKey.End, Ctrl);
        u.Press(PhysicalKey.Space, Ctrl);
        u.Press(PhysicalKey.Enter);
        console.Text.ShouldBe("SELECT * FROM shop.orders");
        u.Write(h, console, "SELECT @@sql_mod");
        u.Press(PhysicalKey.Space, Ctrl);
        u.Press(PhysicalKey.Enter);
        console.Text.ShouldBe("SELECT @@sql_mode");
        u.Write(h, console, "SELECT group_c");
        u.Press(PhysicalKey.Space, Ctrl);
        u.TryFind<TextBlock>("group_concat").ShouldNotBeNull();
        u.Press(PhysicalKey.Escape);
        h.Screenshot(mariaDb ? "mariadb-console-completion" : "mysql-console-completion");

        // Format: MySQL keywords, the statement's own delimiter and \G kept.
        u.Write(h, console, "select id,total from `orders` where total>1 and note is not null # mine\n;");
        u.Click(h.In<Button>(console, T("Console.Format")));
        console.Text.ShouldStartWith("SELECT id,\n    total\nFROM `orders`\nWHERE total > 1\n    AND note IS NOT NULL # mine");

        // A script with DELIMITER and a procedure runs like the mysql client runs it.
        u.Write(h, console, """
            DROP PROCEDURE IF EXISTS add_order;
            DELIMITER //
            CREATE PROCEDURE add_order(IN amount DECIMAL(10,2))
            BEGIN
              INSERT INTO orders (total) VALUES (amount);
              SELECT COUNT(*) AS n FROM orders;
            END//
            DELIMITER ;
            CALL add_order(40);
            """);
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Columns[0].Name == "n"), "the procedure's result");
        Convert.ToInt64(console.Results.First(r => r.Columns[0].Name == "n").Rows[0][0], System.Globalization.CultureInfo.InvariantCulture).ShouldBe(4);
        console.Output.ShouldContain(o => o.StartsWith("3 statements, 0 failed", StringComparison.Ordinal));

        // Warnings reach the output.
        u.Write(h, console, "SELECT CAST('12abc' AS SIGNED) AS v");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Output.Any(o => o.StartsWith("Warning: ", StringComparison.Ordinal) && o.Contains("12abc", StringComparison.Ordinal)), "the warning");

        // \G: the rows vertically, like the mysql client.
        u.Write(h, console, "SELECT 1 AS a, 'x' AS bee, NULL AS c\\G");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Output.Any(o => o.Contains("1. row", StringComparison.Ordinal)), "the vertical rows");
        console.Output.Last(o => o.Contains("1. row", StringComparison.Ordinal)).ShouldContain("  a: 1\nbee: x\n  c: NULL\n" + Loc("Console.RowsInSet", 1));

        // Executable comments run as the server runs them (MariaDB skips MySQL 5.7+ versions).
        u.Write(h, console, "SELECT 1 /*!50700 + 1 */ AS v");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Columns[0].Name == "v", "the executable comment");
        Convert.ToInt64(console.Results[0].Rows[0][0], System.Globalization.CultureInfo.InvariantCulture).ShouldBe(mariaDb || node.Server.Version < new Version(5, 7) ? 1 : 2);

        // The TODO window reads # comments of a MySQL console.
        u.Write(h, console, "SELECT 1 # TODO: a mysql task\n-- FIXME: a dash comment");
        u.RunFromPalette(T("Todo.Title"));
        h.ViewModel.Factory.TodoTool.Rows.Select(r => r.Text).ShouldBe(["TODO: a mysql task", "FIXME: a dash comment"]);

        // Dangerous statements are flagged before they run.
        u.Write(h, console, "DELETE FROM `orders`");
        console.Dangers.ShouldHaveSingleItem();
        h.In<TextBlock>(console, "DangerText").Text.ShouldBe(Loc("Console.Danger.NoWhere", "`orders`"));

        // Explain the statement at the caret, then show a pasted plan.
        u.Write(h, console, "SELECT * FROM orders WHERE id = 1");
        u.Click(h.In<Button>(console, T("Console.Explain")));
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is not null), "the plan");
        var raw = console.Results.Single(r => r.Plan is not null).Plan!.RawText;
        u.Write(h, console, "-> Filter: (orders.id = 1)  (cost=0.35 rows=1)\n    -> Table scan on orders  (cost=0.35 rows=3)");
        u.ChooseFromMenu(h.EditorOf(console), T("Console.VisualizePlan"));
        console.Results[^1].Title.ShouldBe(T("Plan.Pasted"));
        console.Results[^1].Plan!.Roots.ShouldNotBeEmpty();
        raw.ShouldNotBeEmpty();
        u.Write(h, console, """{ "query_block": { "select_id": 1, "table": { "table_name": "orders", "access_type": "ALL", "rows_examined_per_scan": 3 } } }""");
        u.ChooseFromMenu(h.EditorOf(console), T("Console.VisualizePlan"));
        console.Results[^1].Plan!.Roots.ShouldNotBeEmpty();
        u.Write(h, console, """{ "query_block": { "select_id": 1, "r_total_time_ms": 0.05, "table": { "table_name": "orders", "access_type": "ALL", "r_rows": 3 } } }""");
        u.ChooseFromMenu(h.EditorOf(console), T("Console.VisualizePlan"));
        console.Results[^1].Plan!.Roots.ShouldNotBeEmpty();

        // SET sql_mode: the editor reads "…" as a name from now on.
        console.Dialect.DoubleQuotedStrings.ShouldBeTrue();
        u.Write(h, console, "SET SESSION sql_mode = 'ANSI_QUOTES'");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && !console.Dialect.DoubleQuotedStrings, "the new sql_mode");
        console.Dialect.Modes.ShouldContain("ANSI_QUOTES");
        u.Write(h, console, "SELECT \"total\" FROM orders WHERE id = 1");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Columns[0].Name == "total", "the quoted name");
        h.Screenshot(mariaDb ? "mariadb-console" : "mysql-console");

        // Disconnected, the console falls back to the driver's dialect.
        await console.NewSessionAsync();
        console.Dialect.DoubleQuotedStrings.ShouldBeTrue();
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EDIT-0145")]
    public void Files_without_a_data_source_can_use_the_mysql_dialect()
    {
        using var h = new Harness();
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Language"));
        u.Pick(T("Settings.OfflineDialect"), "MySQL / MariaDB");
        h.Services.Settings.Current.Text.OfflineDialect.ShouldBe("mysql");
        h.Services.OfflineDialect.ShouldBeSameAs(Dude.Drivers.MySql.MySqlDialect.Instance);
        u.Pick(T("Settings.OfflineDialect"), "PostgreSQL");
        h.Services.OfflineDialect.ShouldBeSameAs(Dude.Drivers.PostgreSql.PostgresDialect.Instance);
        u.Pick(T("Settings.OfflineDialect"), T("Settings.StandardSql"));
        h.Services.OfflineDialect.Name.ShouldBe(Dude.App.Services.StandardSql.Dialect.Name);
    }
}
