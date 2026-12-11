using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Sdk.Modeling;
using MySqlConnector;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// One MySQL (or MariaDB) server for the modeling tests: DUDE_TEST_MYSQL_IMAGE picks the image (mysql:8.4 by default;
/// mariadb:11, mysql:5.7 and mariadb:10.6 too).
/// </summary>
public sealed class ModelServer : IAsyncLifetime
{
    public const string Password = "dude-test";

    public static string Image => Environment.GetEnvironmentVariable("DUDE_TEST_MYSQL_IMAGE") is { Length: > 0 } custom ? custom : "mysql:8.4";

    private IContainer _container = null!;

    private static IContainer Build() => new ContainerBuilder(Image)
        .WithName($"dude-test-my-model-{Guid.NewGuid():N}"[..27])
        .WithEnvironment("MYSQL_ROOT_PASSWORD", Password)
        .WithEnvironment("MYSQL_DATABASE", "shop")
        .WithEnvironment("MARIADB_ROOT_PASSWORD", Password)
        .WithEnvironment("MARIADB_DATABASE", "shop")
        .WithPortBinding(3306, true)
        .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(), o => o.WithTimeout(Containers.ReadyTimeout)))
        .Build();

    public string ConnectionString => LoginWorks.ConnectionString(_container);

    public async ValueTask InitializeAsync()
    {
        _container = await Containers.StartAsync(Build);
        await Run("""
            CREATE TABLE customers (id INT NOT NULL AUTO_INCREMENT PRIMARY KEY, name VARCHAR(40) NOT NULL);
            CREATE TABLE orders (id INT NOT NULL PRIMARY KEY, customer_id INT, total DECIMAL(10,2),
                CONSTRAINT fk_orders_customer FOREIGN KEY (customer_id) REFERENCES customers (id));
            CREATE VIEW big_orders AS SELECT id, total FROM orders WHERE total > 100;
            CREATE PROCEDURE order_count() SELECT COUNT(*) FROM orders;
            """);
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Runs statements as root in the shop database.</summary>
    public async Task Run(string sql)
    {
        await using var db = new MySqlConnection(ConnectionString + "Allow User Variables=true;");
        await db.OpenAsync();
        await using var command = new MySqlCommand(sql, db);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The first value of a query.</summary>
    public async Task<object?> Scalar(string sql)
    {
        await using var db = new MySqlConnection(ConnectionString);
        await db.OpenAsync();
        await using var command = new MySqlCommand(sql, db);
        return await command.ExecuteScalarAsync();
    }

    /// <summary>Adds a data source for this server (password saved) and returns it.</summary>
    public DataSource Add(Harness h, string name = "Shop")
    {
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = name,
            DriverId = "mysql",
            Host = _container.Hostname,
            Port = _container.GetMappedPublicPort(3306),
            Database = "shop",
            User = "root",
            PasswordSource = PasswordSource.Saved,
            Tls = new TlsSettings { Mode = TlsMode.Disable },
        });
        h.Services.Secrets.Set(source.SecretKey, Password);
        return source;
    }

    /// <summary>Ready when root can log in over TCP (the entrypoint's temporary server listens on the socket only).</summary>
    private sealed class LoginWorks : DotNet.Testcontainers.Configurations.IWaitUntil
    {
        public static string ConnectionString(IContainer container) =>
            $"Server={container.Hostname};Port={container.GetMappedPublicPort(3306)};User ID=root;Password={Password};Database=shop;" +
            "Pooling=false;Connection Timeout=3;SSL Mode=None;Allow Public Key Retrieval=true;";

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
public sealed class ModelServerCollection : ICollectionFixture<ModelServer>
{
    public const string Name = "model-mysql";
}

/// <summary>
/// Modeling against a live MySQL/MariaDB server, as a user does it: reverse engineering a database into a model,
/// forward engineering a model onto the server, and the table designer on live tables (ALTER and CREATE review).
/// </summary>
[Collection(ModelServerCollection.Name)]
public class ModelMySqlUiTests(ModelServer server)
{
    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    /// <summary>Waits until a tree row with this label is shown.</summary>
    private static async Task<Control> Row(User u, string label)
    {
        Control? row = null;
        await Until(() =>
        {
            try
            {
                row = u.TreeRow(label);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }, label + " in the tree");
        return row!;
    }

    [AvaloniaFact]
    [Feature("MODL-0060", "MODL-0069")]
    public async Task A_live_database_is_reverse_engineered_into_the_model_with_an_object_filter()
    {
        using var h = new Harness();
        var u = new User(h);
        server.Add(h);
        var model = await u.NewModel(h);
        u.ModelMenu("Model.Menu.Engineering", T("Model.ReverseEngineer"));
        var reverse = model.ActiveTask.ShouldBeOfType<ReverseEngineerViewModel>();
        u.Pick(T("Console.DataSource"), "Shop");
        u.Tap(T("Model.LoadObjects"));
        await Until(() => reverse.IsIdle && reverse.HasObjects, "the database's objects");
        reverse.StatusIsError.ShouldBeFalse(reverse.Status);
        reverse.Objects.Select(o => o.Label).ShouldContain("shop.customers (" + T("Model.ObjectKind.Table") + ")");
        u.Tap(T("Model.SelectNone"));
        reverse.Objects.ShouldAllBe(o => !o.IsChosen);
        u.Tap(T("Model.SelectAll"));
        u.Check("shop.big_orders (" + T("Model.ObjectKind.View") + ")", false);
        u.Pick(T("Model.ConflictRule"), T("Model.Rule.Overwrite"));
        u.Check(T("Model.PlaceOnDiagram"), false);
        u.Check(T("Model.PlaceOnDiagram"));
        h.Screenshot("model-reverse-engineer");
        u.Tap(T("Model.Import"));
        await Until(() => reverse.IsIdle && reverse.Status.Length > 0 && model.Model.Schemas.Any(s => s.Name == "shop"), "the objects to be imported");
        reverse.StatusIsError.ShouldBeFalse(reverse.Status);
        var shop = model.Model.Schemas.Single(s => s.Name == "shop");
        shop.Tables.Select(t => t.Name).Order().ShouldBe(["customers", "orders"]);
        shop.Views.ShouldBeEmpty("the view was left out");
        shop.Routines.ShouldContain(r => r.Name == "order_count");
        shop.Tables.Single(t => t.Name == "orders").ForeignKeys.ShouldHaveSingleItem().ReferencedTable.ShouldBe("customers");
        model.Model.Diagrams.Count.ShouldBe(2);
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("MODL-0063", "MODL-0054", "MODL-0064")]
    public async Task A_model_is_forward_engineered_onto_a_live_server_after_review()
    {
        var schema = Unique("fwd");
        using var h = new Harness();
        var u = new User(h);
        server.Add(h);
        var model = await u.NewModel(h);
        u.ModelMenu("Model.Menu.Engineering", T("Model.ImportScript"));
        u.Field(T("Model.ScriptToImport"), "CREATE TABLE things (id INT NOT NULL PRIMARY KEY, label VARCHAR(30));");
        u.Field(T("DataSource.DefaultSchema"), schema);
        u.Tap(T("Model.Import"));
        u.ModelMenu("Model.Menu.Engineering", T("Model.ForwardToServer"));
        var forward = model.ActiveTask.ShouldBeOfType<ForwardEngineerViewModel>();
        forward.ToServer.ShouldBeTrue();
        u.Pick(T("Model.TargetVersion"), ModelServer.Image.Contains("5.7", StringComparison.Ordinal) ? "5.7" : "8.0");
        u.Pick(T("Console.DataSource"), "Shop");
        forward.Script.ShouldContain($"`{schema}`");
        forward.Script.ShouldContain("`things`");
        h.Screenshot("model-forward-server");
        u.Tap(T("Model.RunOnServer"));
        await Until(() => forward.IsIdle && forward.Status.Length > 0, "the script to run");
        forward.StatusIsError.ShouldBeFalse(forward.Status);
        forward.Status.ShouldBe(Localization.Loc.Instance.Format("Model.ForwardDone", "Shop"));
        (await server.Scalar($"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = '{schema}' AND table_name = 'things'")).ShouldBe(1L);
        await server.Run($"DROP DATABASE `{schema}`");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("DSGN-0011", "DSGN-0071", "DSGN-0072", "DSGN-0074")]
    public async Task The_table_designer_alters_and_creates_live_tables_after_review()
    {
        var table = Unique("people");
        await server.Run($"CREATE TABLE {table} (id INT NOT NULL PRIMARY KEY, name VARCHAR(20))");
        using var h = new Harness();
        var u = new User(h);
        server.Add(h);
        await u.ExpandSource(h, "Shop");
        u.Open("shop");
        await Row(u, T("Explorer.Tables"));
        u.Open(T("Explorer.Tables"));
        u.ChooseFromMenu(await Row(u, table), T("Explorer.EditObject"));
        var design = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableDesignDocumentViewModel>();
        await Until(() => !design.IsWorking && design.Designer.Table.Name == table, "the table to load");
        design.IsNew.ShouldBeFalse();
        design.Script.ShouldBeEmpty();

        // A change shows its ALTER TABLE with the algorithm and lock; Apply runs it.
        u.Tap(T("Model.AddColumn"));
        u.Field(T("Design.Field.name"), "email");
        u.Pick(T("Design.Field.algorithm"), "INPLACE");
        u.Pick(T("Design.Field.lock"), "NONE");
        design.Script.ShouldContain($"ALTER TABLE `shop`.`{table}`");
        design.Script.ShouldContain("ALGORITHM = INPLACE");
        design.Script.ShouldContain("LOCK = NONE");
        h.Screenshot("model-live-table-designer");
        u.Tap(T("Model.ApplyChanges"));
        await Until(() => !design.IsWorking && design.Status.Length > 0, "the ALTER to run");
        design.StatusIsError.ShouldBeFalse(design.Status);
        (await server.Scalar($"SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = 'shop' AND table_name = '{table}' AND column_name = 'email'")).ShouldBe(1L);

        // Revert drops unsaved edits; the console button opens the script instead of running it.
        u.Tap(T("Model.AddColumn"));
        design.Script.ShouldNotBeEmpty();
        u.Tap(T("File.Revert"));
        await Until(() => !design.IsWorking && design.Script.Length == 0, "the table to load again");
        u.Tap(T("Model.AddColumn"));
        var script = design.Script;
        u.Tap(T("Ddl.OpenInConsole"));
        await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel, "the console");
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe(script);

        // A new table starts from a template of Settings › Modeling and is created after review.
        var created = Unique("audit");
        u.ChooseFromSubmenu(await Row(u, "shop"), T("Explorer.NewObject"), T("Design.Kind.table"));
        var fresh = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableDesignDocumentViewModel>();
        fresh.IsNew.ShouldBeTrue();
        u.Pick(T("Design.Field.template"), "audit");
        fresh.Designer.Table.Columns.Select(c => c.Name).ShouldBe(["id", "created_at", "updated_at"]);
        u.HeaderTab(h, T("DataSource.TabOptions"));
        u.Field(T("Design.Field.name"), created);
        fresh.Script.ShouldStartWith($"CREATE TABLE IF NOT EXISTS `shop`.`{created}`");
        u.Tap(T("Model.ApplyChanges"));
        await Until(() => !fresh.IsWorking && fresh.Status.Length > 0, "the CREATE to run");
        fresh.StatusIsError.ShouldBeFalse(fresh.Status);
        fresh.IsNew.ShouldBeFalse();
        (await server.Scalar($"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'shop' AND table_name = '{created}'")).ShouldBe(1L);
        await server.Run($"DROP TABLE {table}; DROP TABLE {created}");
        await h.Services.Connections.DisconnectAllAsync();
    }
}
