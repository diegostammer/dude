using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Testcontainers.PostgreSql;

namespace Dude.App.Tests;

/// <summary>A PostgreSQL server with a small "shop" database for the UI tests.</summary>
public sealed class PostgresUi : IAsyncLifetime
{
    public const string Password = "dude-ui";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18-alpine")
        .WithName($"dude-test-ui-{Guid.NewGuid():N}"[..24])
        .WithDatabase("shop")
        .WithUsername("dude")
        .WithPassword(Password)
        .WithCommand("-c", "fsync=off")
        .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(), o => o.WithTimeout(TimeSpan.FromMinutes(2))))
        .Build();

    public string Host => _container.Hostname;

    public int Port => _container.GetMappedPublicPort(5432);

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        var result = await _container.ExecScriptAsync("""
            CREATE SCHEMA sales;
            CREATE TABLE sales.customers (id serial PRIMARY KEY, name text NOT NULL UNIQUE);
            CREATE TABLE sales.orders (id serial PRIMARY KEY, customer_id int REFERENCES sales.customers, total numeric(10,2) NOT NULL);
            CREATE TABLE sales.notes (id serial PRIMARY KEY, body text);
            CREATE VIEW sales.big_orders AS SELECT * FROM sales.orders WHERE total > 100;
            CREATE FUNCTION sales.order_count() RETURNS bigint LANGUAGE sql AS 'SELECT count(*) FROM sales.orders';
            INSERT INTO sales.customers (name) VALUES ('Ada'), ('Grace'), ('Linus');
            INSERT INTO sales.orders (customer_id, total) VALUES (1, 50), (2, 150), (3, 250);
            CREATE TYPE sales.state AS ENUM ('new', 'paid', 'sent');
            CREATE TABLE sales.items (id serial PRIMARY KEY, name text NOT NULL, price numeric(8,2), state sales.state DEFAULT 'new', note text);
            INSERT INTO sales.items (name, price, state) SELECT 'item ' || lpad(i::text, 3, '0'), i * 1.5, 'paid' FROM generate_series(1, 120) i;
            ANALYZE;
            """);
        result.ExitCode.ShouldBe(0, result.Stderr);
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Adds a data source for this server (password saved) and returns it.</summary>
    public DataSource Add(Harness h, string name = "Shop", string folder = "", PasswordSource password = PasswordSource.Saved)
    {
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = name,
            Folder = folder,
            Host = Host,
            Port = Port,
            Database = "shop",
            User = "dude",
            PasswordSource = password,
            Tls = new TlsSettings { Mode = TlsMode.Disable },
        });
        if (password == PasswordSource.Saved)
        {
            h.Services.Secrets.Set(source.SecretKey, Password);
        }

        return source;
    }

    /// <summary>
    /// Ready once dude signs in through the mapped port, as the tests do: pg_isready inside the container answered while
    /// the host's port did not take connections yet ("Failed to connect to 127.0.0.1:…" in the first test).
    /// </summary>
    private sealed class LoginWorks : DotNet.Testcontainers.Configurations.IWaitUntil
    {
        public async Task<bool> UntilAsync(IContainer container)
        {
            var connection = $"Host={container.Hostname};Port={container.GetMappedPublicPort(5432)};Database=shop;Username=dude;Password={Password};Pooling=false;Timeout=3";
            try
            {
                await using var db = new Npgsql.NpgsqlConnection(connection);
                await db.OpenAsync();
                return true;
            }
            catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException or IOException or System.Net.Sockets.SocketException)
            {
                await Task.Delay(1000);
                return false;
            }
        }
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresUiCollection : ICollectionFixture<PostgresUi>
{
    public const string Name = "postgres-ui";
}

[Collection(PostgresUiCollection.Name)]
public class DatabaseUiTests(PostgresUi pg)
{
    /// <summary>Waits (pumping the UI) until the condition holds.</summary>
    private static async Task Until(Func<bool> done, string what, int seconds = 60)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > end)
            {
                throw new TimeoutException("Timed out waiting for " + what);
            }

            Harness.Pump();
            await Task.Delay(25);
        }

        Harness.Pump();
    }

    private static async Task<DataSourceNode> Expand(Harness h, string name = "Shop")
    {
        var node = h.ViewModel.Factory.Explorer.Roots.SelectMany(Flatten).OfType<DataSourceNode>().Single(n => n.Label == name);
        node.IsExpanded = true;
        await Until(() => node is { IsConnected: true, IsLoading: false } || node.Error is not null, "the data source to load");
        node.Error.ShouldBeNull();
        return node;
    }

    private static IEnumerable<ExplorerNode> Flatten(ExplorerNode node) => node.Children.SelectMany(Flatten).Prepend(node);

    private static ObjectNode Find(DataSourceNode node, string name) =>
        Flatten(node).OfType<ObjectNode>().First(n => n.Label == name);

    private static T? Visual<T>(Harness h, Func<T, bool>? match = null)
        where T : class =>
        h.Window.GetVisualDescendants().OfType<T>().FirstOrDefault(c => match?.Invoke(c) ?? true);

    [AvaloniaFact]
    [Feature("CONN-0121", "CONN-0046", "CONN-0199", "CONN-0044", "CONN-0031", "CONN-0055", "EXPL-0092", "CONN-0054")]
    public async Task Data_source_editor_fills_fields_from_a_URL_tests_and_saves()
    {
        using var h = new Harness();
        var explorer = h.ViewModel.Factory.Explorer;
        explorer.HasNoDataSources.ShouldBeTrue();
        h.Screenshot("20-explorer-empty");

        explorer.NewDataSourceCommand.Execute(null);
        var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
        editor.IsNew.ShouldBeTrue();

        editor.Url = $"jdbc:postgresql://{pg.Host}:{pg.Port}/shop?user=dude&sslmode=disable&application_name=dude-ui";
        editor.Host.ShouldBe(pg.Host);
        editor.Port.ShouldBe(pg.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        editor.Database.ShouldBe("shop");
        editor.User.ShouldBe("dude");
        editor.Tls.ShouldBe(TlsMode.Disable);
        editor.Properties.ShouldContain("application_name=dude-ui");
        editor.StatusIsError.ShouldBeFalse();

        editor.Name = "Shop";
        editor.Folder = "Work/Local";
        editor.Color = "#E5534B";
        editor.Password = PostgresUi.Password;
        await editor.TestAsync();
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        editor.Diagnostics.ShouldNotBeNullOrWhiteSpace();
        h.Screenshot("21-data-source-editor");

        editor.Url = "not a url";
        editor.StatusIsError.ShouldBeTrue();
        editor.Save();
        editor.StatusIsError.ShouldBeFalse();
        editor.IsNew.ShouldBeFalse();
        editor.Title.ShouldBe("Shop");

        var saved = h.Services.DataSources.All.ShouldHaveSingleItem();
        saved.Folder.ShouldBe("Work/Local");
        saved.Color.ShouldBe("#E5534B");
        h.Services.Secrets.Get(saved.SecretKey).ShouldBe(PostgresUi.Password);

        // The explorer shows it under nested folders, in its colour.
        var work = explorer.Roots.ShouldHaveSingleItem().ShouldBeOfType<FolderNode>();
        work.Label.ShouldBe("Work");
        var local = work.Children.ShouldHaveSingleItem().ShouldBeOfType<FolderNode>();
        local.Label.ShouldBe("Local");
        var node = local.Children.ShouldHaveSingleItem().ShouldBeOfType<DataSourceNode>();
        node.Color.ShouldBe("#E5534B");
        node.Detail.ShouldBe($"shop@{pg.Host}");

        // A name is required.
        editor.Name = " ";
        editor.Save();
        editor.StatusIsError.ShouldBeTrue();

        // Editing again loads the saved values, including the password.
        explorer.Selected = node;
        explorer.EditCommand.Execute(null);
        var again = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
        again.Password.ShouldBe(PostgresUi.Password);
        again.Folder.ShouldBe("Work/Local");
    }

    [AvaloniaFact]
    [Feature("EXPL-0038", "EXPL-0042", "EXPL-0043", "EXPL-0117", "EXPL-0039", "EXPL-0045")]
    public async Task Explorer_browses_objects_grouped_by_kind_with_row_counts()
    {
        using var h = new Harness();
        pg.Add(h);
        pg.Add(h, "Archive", "Old");
        var explorer = h.ViewModel.Factory.Explorer;
        explorer.HasNoDataSources.ShouldBeFalse();

        var node = await Expand(h);
        var sales = Find(node, "sales");
        sales.Children.Select(c => c.Label).ShouldBe(["Tables", "Views", "Sequences", "Functions", "Types"]);
        var tables = sales.Children[0];
        tables.Detail.ShouldBe("4");
        tables.Children.Select(c => c.Label).ShouldBe(["customers", "items", "notes", "orders"]);
        var orders = Find(node, "orders");
        orders.Detail.ShouldBe("~3 rows");

        // Table children are grouped; the primary key shows once (under Keys), not again as its index.
        orders.Children.Select(c => c.Label).ShouldBe(["Columns", "Keys", "Foreign keys"]);
        orders.Children[0].Children.Select(c => c.Label).ShouldBe(["id", "customer_id", "total"]);
        orders.Children[1].Children.Select(c => c.Label).ShouldBe(["orders_pkey"]);
        Find(node, "customers").Children.Select(c => c.Label).ShouldBe(["Columns", "Keys"]);
        Find(node, "customers").Children[1].Children.Select(c => c.Label).ShouldBe(["customers_pkey", "customers_name_key"], ignoreOrder: true);
        Find(node, "total").Detail.ShouldBe("numeric(10,2)");
        Find(node, "order_count").Model.Kind.ShouldBe(Sdk.Metadata.ObjectKind.Function);

        explorer.Selected = orders;
        explorer.SelectedSource.ShouldBe(node);
        explorer.SelectedReference.ShouldBe("sales.orders");

        sales.IsExpanded = true;
        tables.IsExpanded = true;
        orders.IsExpanded = true;
        orders.Children[0].IsExpanded = true;
        orders.Children[1].IsExpanded = true;
        h.Screenshot("22-explorer-tree");

        // The filter matches data source names and keeps folders.
        explorer.Filter = "arch";
        explorer.Roots.ShouldHaveSingleItem().Label.ShouldBe("Old");
        explorer.Filter = "nothing like it";
        explorer.Roots.ShouldBeEmpty();
        explorer.HasNoDataSources.ShouldBeFalse(); // empty because of the filter, not because there are none
        explorer.Filter = string.Empty;
        explorer.Roots.Count.ShouldBe(2);

        // Rebuilding keeps loaded nodes; Refresh reloads metadata (new objects appear).
        var console = h.ViewModel.OpenConsole(node.Source, "CREATE TABLE sales.returns (id int);");
        await console.RunScriptAsync();
        explorer.Selected = node;
        await explorer.RefreshCommand.ExecuteAsync(null);
        Find(node, "returns").ShouldNotBeNull();
        console.Text = "DROP TABLE sales.returns;";
        await console.RunScriptAsync();
    }

    [AvaloniaFact]
    [Feature("EXPL-0061", "EXPL-0101", "EDIT-0023", "EDIT-0017", "GRID-0137")]
    public async Task Query_in_console_shows_a_tables_rows_in_a_console()
    {
        using var h = new Harness();
        pg.Add(h);
        var node = await Expand(h);
        var explorer = h.ViewModel.Factory.Explorer;
        explorer.Selected = Find(node, "orders");
        explorer.QueryInConsoleCommand.Execute(null);

        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        console.Source.Id.ShouldBe(node.Source.Id);
        console.Text.ShouldBe("SELECT * FROM sales.orders;");
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the table rows");
        var result = console.Results[0];
        result.Columns.Select(c => c.Name).ShouldBe(["id", "customer_id", "total"]);
        result.Rows.Count.ShouldBe(3);
        result.Summary.ShouldStartWith("3 rows");

        // The view shows the SQL with colours and one grid per result, before the Output tab.
        var view = Visual<QueryConsoleView>(h).ShouldNotBeNull();
        var editor = view.FindControl<AvaloniaEdit.TextEditor>("Editor").ShouldNotBeNull();
        editor.Text.ShouldBe(console.Text);
        editor.TextArea.TextView.LineTransformers.ShouldNotBeEmpty();
        var tabs = view.FindControl<TabControl>("ResultTabs").ShouldNotBeNull();
        tabs.Items.OfType<TabItem>().Skip(1).Select(t => t.Name).ShouldBe(
            ["OutputTab", "LogTab", "ProblemsTab", "ChangesTab", "VariablesTab", "HistoryTab", "OutlineTab"]); // after the result
        var grid = ((TabItem)tabs.Items[0]!).Content.ShouldBeOfType<DockPanel>().GetVisualDescendants().OfType<DataGrid>().Single(); // editable: one table, key included
        grid.Columns.Select(c => c.Header).ShouldBe(["id", "customer_id", "total"]);
        h.Screenshot("23-console-table-rows");

        // Closing the console tab closes its own server connection (the explorer keeps its metadata connection).
        var before = h.Services.Connections.Open.Count;
        h.ViewModel.Factory.CloseDockable(console);
        await Until(() => h.Services.Connections.Open.Count == before - 1, "the console connection to close");

        // "Open console" on the data source starts an empty console on it.
        explorer.Selected = node;
        explorer.OpenConsoleCommand.Execute(null);
        var empty = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        empty.ShouldNotBe(console);
        empty.Text.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("EXEC-0096", "EXEC-0053", "EDIT-0153", "EXEC-0039", "EXEC-0097", "EDIT-0091")]
    public async Task Console_runs_scripts_into_result_tabs_and_controls_transactions()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        var console = h.ViewModel.OpenConsole(source);
        console.Text = """
            -- Customers
            SELECT name FROM sales.customers ORDER BY name;
            SELECT count(*) AS n FROM sales.orders;
            UPDATE sales.orders SET total = total WHERE id = 1;
            """;
        await console.RunScriptAsync();
        console.Results.Select(r => r.Title).ShouldBe(["Customers", "Result 2"]);
        console.Results[0].Rows.Select(r => r[0]).ShouldBe(["Ada", "Grace", "Linus"]);
        console.Results[1].Rows.ShouldHaveSingleItem()[0].ShouldBe(3L);
        console.Output.ShouldContain("UPDATE 1");
        console.Output.ShouldContain(o => o.Contains("Done in", StringComparison.Ordinal));
        h.Screenshot("24-console-script");

        // Running only the statement at the caret.
        console.Caret = console.Text.IndexOf("count", StringComparison.Ordinal);
        await console.RunAsync();
        console.Results.ShouldHaveSingleItem().Title.ShouldBe("Result 1");

        // Manual transactions: rollback discards, commit keeps.
        var marker = Guid.NewGuid().ToString("N");
        console.TransactionMode = Sdk.Sessions.TransactionMode.Manual;
        console.Text = $"INSERT INTO sales.notes (body) VALUES ('{marker}');";
        await console.RunScriptAsync();
        console.InTransaction.ShouldBeTrue();
        h.Screenshot("25-console-transaction");
        await console.RollbackAsync();
        console.InTransaction.ShouldBeFalse();
        console.Output.ShouldContain("Rolled back.");
        await console.RunScriptAsync();
        await console.CommitAsync();
        console.Output.ShouldContain("Committed.");
        console.TransactionMode = Sdk.Sessions.TransactionMode.Auto;
        console.Text = $"SELECT count(*) FROM sales.notes WHERE body = '{marker}';";
        await console.RunScriptAsync();
        console.Results.ShouldHaveSingleItem().Rows.ShouldHaveSingleItem()[0].ShouldBe(1L);

        // Format lays out the statement.
        console.Text = "select id,total from sales.orders where total>100 order by total desc";
        console.Format();
        console.Text.ShouldContain("\n");
        console.Text.ShouldContain("ORDER BY");
    }

    [AvaloniaFact]
    [Feature("EXEC-0022", "EXEC-0007")]
    public async Task Console_asks_for_parameters_and_what_to_do_on_errors()
    {
        using var h = new Harness();
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        console.Text = "SELECT CAST(:n AS int) + 1 AS v;";
        var run = console.RunScriptAsync();
        await Until(() => console.Question is not null, "the parameter question");
        var question = console.Question!;
        question.Fields.ShouldHaveSingleItem().Name.ShouldBe("n");
        question.Fields[0].Value = "41";
        h.Screenshot("26-console-parameters");
        question.Accept("yes");
        await run;
        console.Results.ShouldHaveSingleItem().Rows.ShouldHaveSingleItem()[0].ShouldBe(42);

        console.Text = "SELECT 1/0;\nSELECT 2 AS two;";
        run = console.RunScriptAsync();
        await Until(() => console.Question is not null, "the error question");
        console.Question!.IsError.ShouldBeTrue();
        console.Question.Detail.ShouldBe("division by zero");
        console.Question.Text.ShouldBe("Stop the script, continue with the next statement, or retry?");
        h.Screenshot("27-console-error");
        console.Question.Accept("continue");
        await run;
        console.Results.ShouldHaveSingleItem().Columns.ShouldHaveSingleItem().Name.ShouldBe("two");

        run = console.RunScriptAsync();
        await Until(() => console.Question is not null, "the error question");
        console.Question!.Decline();
        await run;
        console.Results.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("CONN-0211")]
    public async Task Password_is_asked_when_the_data_source_does_not_save_it()
    {
        using var h = new Harness();
        pg.Add(h, password: PasswordSource.Prompt);
        var node = h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().Single();
        node.IsExpanded = true;
        var prompt = h.ViewModel.Prompt;
        await Until(() => prompt.IsOpen, "the password prompt");
        prompt.IsSecret.ShouldBeTrue();
        prompt.Title.ShouldContain("dude");
        prompt.Title.ShouldContain("Shop");
        var box = h.Window.FindControl<TextBox>("PromptText").ShouldNotBeNull();
        box.RevealPassword.ShouldBeFalse();
        prompt.Text = PostgresUi.Password;
        h.Screenshot("28-password-prompt");
        prompt.Accept();
        await Until(() => node is { IsConnected: true, IsLoading: false }, "the connection");
        node.Error.ShouldBeNull();

        // Cancelling the prompt fails the connection with a message instead of hanging.
        var other = pg.Add(h, "Other", password: PasswordSource.Prompt);
        var second = h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().Single(n => n.Source.Id == other.Id);
        second.IsExpanded = true;
        await Until(() => prompt.IsOpen, "the second password prompt");
        prompt.Cancel();
        await Until(() => !second.IsLoading && second.Error is not null, "the cancelled connection");
        second.IsConnected.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("CONN-0326", "CONN-0049")]
    public async Task Data_sources_can_be_duplicated_disconnected_and_deleted_after_confirming()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        var explorer = h.ViewModel.Factory.Explorer;
        var node = await Expand(h);

        explorer.Selected = node;
        explorer.DuplicateCommand.Execute(null);
        var copy = h.Services.DataSources.All.Single(d => d.Id != source.Id);
        copy.Name.ShouldNotBe(source.Name);
        copy.Host.ShouldBe(source.Host);
        h.Services.Secrets.Get(copy.SecretKey).ShouldBe(PostgresUi.Password);
        explorer.Roots.Count.ShouldBe(2);

        explorer.Selected = node;
        await explorer.DisconnectCommand.ExecuteAsync(null);
        node.IsConnected.ShouldBeFalse();
        node.IsExpanded.ShouldBeFalse();

        // Delete asks first; "No" keeps the data source.
        explorer.Selected = node;
        var deleting = explorer.DeleteCommand.ExecuteAsync(null);
        await Until(() => h.ViewModel.Confirm.IsOpen, "the delete question");
        h.ViewModel.Confirm.Message.ShouldContain("Shop");
        h.Screenshot("29-delete-confirm");
        h.ViewModel.Confirm.No();
        await deleting;
        h.Services.DataSources.Find(source.Id).ShouldNotBeNull();

        deleting = explorer.DeleteCommand.ExecuteAsync(null);
        await Until(() => h.ViewModel.Confirm.IsOpen, "the delete question");
        h.ViewModel.Confirm.Yes();
        await deleting;
        h.Services.DataSources.Find(source.Id).ShouldBeNull();
        h.Services.Secrets.Get(source.SecretKey).ShouldBeNull();
        explorer.Roots.ShouldHaveSingleItem().Label.ShouldBe(copy.Name);
    }

    [AvaloniaFact]
    [Feature("EDIT-0078")]
    public void Consoles_and_editors_reopen_on_their_data_source_with_the_session()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        var console = h.ViewModel.OpenConsole(source, "SELECT 42;");
        h.ViewModel.OpenDataSourceEditor(source);
        h.ViewModel.Windows!.SaveSession();

        var saved = h.Services.Session.Load().Windows.Single();
        var restored = h.ViewModel.Windows.Open(saved, show: true);
        var rvm = (MainWindowViewModel)restored.DataContext!;
        var reopened = rvm.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().ShouldHaveSingleItem();
        reopened.Source.Id.ShouldBe(source.Id);
        reopened.Text.ShouldBe("SELECT 42;");
        reopened.Id.ShouldBe(console.Id);
        rvm.Factory.OpenDocuments.OfType<DataSourceEditorViewModel>().ShouldHaveSingleItem().DataSourceId.ShouldBe(source.Id);
        restored.Close();

        // A console whose data source was deleted is not restored.
        h.Services.DataSources.Remove(source.Id);
        var again = h.ViewModel.Windows.Open(saved, show: true);
        ((MainWindowViewModel)again.DataContext!).Factory.OpenDocuments.OfType<QueryConsoleViewModel>().ShouldBeEmpty();
        again.Close();
    }

    private static async Task<TableEditorViewModel> OpenItems(Harness h, DataSourceNode node)
    {
        var explorer = h.ViewModel.Factory.Explorer;
        explorer.Selected = Find(node, "items");
        explorer.OpenCommand.Execute(null);
        var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>();
        await Until(() => editor.Buffer is not null && !editor.IsBusy, "the table data");
        return editor;
    }

    private static async Task<object?> Scalar(QueryConsoleViewModel console, string sql)
    {
        console.Text = sql;
        await console.RunScriptAsync();
        return console.Results.Single().Rows.Single()[0];
    }

    [AvaloniaFact]
    [Feature("GRID-0031", "GRID-0169", "GRID-0243", "DATA-0063", "GRID-0032", "GRID-0048", "GRID-0120", "GRID-0095", "GRID-0045", "GRID-0046", "GRID-0049", "GRID-0050", "GRID-0035", "GRID-0036", "GRID-0096", "GRID-0056", "GRID-0163")]
    public async Task Data_editor_pages_sorts_and_filters_on_the_server()
    {
        using var h = new Harness();
        pg.Add(h);
        var editor = await OpenItems(h, await Expand(h));
        editor.Table.ShouldBe(new Sdk.Editing.TableRef("sales", "items"));
        editor.Columns.Select(c => c.Name).ShouldBe(["id", "name", "price", "state", "note"]);
        editor.CanEdit.ShouldBeTrue();
        editor.PageSize = 50;
        await editor.FirstPageAsync();
        editor.Rows.Count.ShouldBe(50);
        editor.HasMore.ShouldBeTrue();
        editor.PageText.ShouldBe("1–50 of 120"); // the first load (500 per page) reached the end, so the total is known
        editor.SubmitCommand.CanExecute(null).ShouldBeTrue();

        var view = Visual<TableEditorView>(h).ShouldNotBeNull();
        var grid = view.FindControl<DataGrid>("Grid").ShouldNotBeNull();
        grid.Columns.Select(c => c.Header).ShouldBe(["id", "name", "price", "state", "note"]);
        h.Screenshot("30-data-editor");

        await editor.NextPageAsync();
        editor.Rows[0][1].ShouldBe("item 051");
        await editor.CountRowsAsync();
        editor.TotalRows.ShouldBe(120);
        editor.PageText.ShouldBe("51–100 of 120");
        await editor.LastPageAsync();
        editor.Offset.ShouldBe(100);
        editor.Rows.Count.ShouldBe(20);
        editor.HasMore.ShouldBeFalse();

        // Header clicks sort on the server: ascending, descending; Shift adds a level.
        await editor.ToggleSortAsync("price");
        await editor.ToggleSortAsync("price");
        editor.Sort.ShouldBe([new Tools.Editing.SortKey("price", Descending: true)]);
        editor.Rows[0][1].ShouldBe("item 120");
        grid.Columns[2].Header.ShouldBe("price ↓");
        await editor.ToggleSortAsync("state", add: true);
        grid.Columns[3].Header.ShouldBe("state ↑2");
        await editor.ToggleSortAsync("price"); // a plain click on a descending column ends sorting
        editor.Sort.ShouldBeEmpty();

        // All rows at once.
        editor.PageSize = 0;
        await editor.FirstPageAsync();
        editor.Rows.Count.ShouldBe(120);
        editor.HasMore.ShouldBeFalse();
        editor.PageSize = 50;

        // A typed WHERE, then a quick filter on a cell's value narrows it further.
        editor.Where = "price < 30";
        await editor.ApplyFilterAsync();
        editor.Rows.Count.ShouldBe(19);
        await editor.FilterByValueAsync(1, "item 007");
        editor.Where.ShouldBe("(price < 30) AND (name = 'item 007')");
        editor.Rows.ShouldHaveSingleItem()[2].ShouldBe(10.50m);
        await editor.ClearFilterAsync();
        editor.Rows.Count.ShouldBe(50);

        // Statistics of the selected cells.
        editor.SelectedCells = [.. editor.Rows.Take(3).Select(r => (r, 2))];
        editor.SelectionChanged();
        editor.SelectionSummary.ShouldNotBeNull().ShouldStartWith("3 cells · sum 9");

        // A filter error is shown, not thrown.
        editor.Where = "no_such_column = 1";
        await editor.ApplyFilterAsync();
        editor.StatusIsError.ShouldBeTrue();
        editor.Status.ShouldNotBeNull().ShouldContain("no_such_column");
    }

    [AvaloniaFact]
    [Feature("DATA-0003", "DATA-0007", "DATA-0015", "DATA-0031", "DATA-0043", "DATA-0060", "DATA-0016", "DATA-0011", "DATA-0052", "DATA-0084", "DATA-0018", "DATA-0045")]
    public async Task Data_editor_stages_edits_previews_the_sql_and_submits_them()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        var editor = await OpenItems(h, await Expand(h));
        var first = editor.Rows[0];
        var id = first[0];
        first[2] = "99.99";                      // typed text into numeric
        first[3] = "sent";                       // into an enum
        first[2].ShouldBe("99.99");
        first.State.ShouldBe(Tools.Editing.RowState.Modified);
        first.Changed.ShouldBe([false, false, true, true, false]);
        editor.HasChanges.ShouldBeTrue();

        editor.SelectedRows = [editor.Rows[1]];
        editor.SelectedCells = [(editor.Rows[1], 4)];
        editor.SetNull();
        editor.SetExpression("upper('x')");
        editor.Rows[1].Pending[4].ShouldBe("upper('x')");
        editor.Undo();
        editor.Rows[1].Pending[4].ShouldBeNull();

        editor.AddRow();
        var added = editor.Rows[2];
        added.State.ShouldBe(Tools.Editing.RowState.Inserted);
        added.Pending[0].ShouldBe("DEFAULT");
        added[1] = "brand new";
        added.Pending[1].ShouldBeNull();
        var deletedId = editor.Rows[3][0];
        editor.SelectedRows = [editor.Rows[3]];
        editor.DeleteRows();
        editor.Rows[3].State.ShouldBe(Tools.Editing.RowState.Deleted);
        editor.PreviewText.ShouldNotBeNull();
        editor.PreviewText.ShouldContain("UPDATE sales.items SET price = '99.99', state = 'sent' WHERE id = " + id);
        editor.PreviewText.ShouldContain("INSERT INTO sales.items (name) VALUES ('brand new')");
        editor.PreviewText.ShouldContain("DELETE FROM sales.items WHERE id = ");
        var view = Visual<TableEditorView>(h).ShouldNotBeNull();
        h.Screenshot("31-data-editor-changes");

        // Revert one row, then submit the rest in one transaction.
        editor.SelectedRows = [editor.Rows[1]];
        editor.RevertSelected();
        await editor.SubmitAsync();
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        editor.Status.ShouldBe("Saved: 3 rows changed.");
        editor.HasChanges.ShouldBeFalse();

        var console = h.ViewModel.OpenConsole(source);
        (await Scalar(console, $"SELECT price::text || ' ' || state FROM sales.items WHERE id = {id}")).ShouldBe("99.99 sent");
        (await Scalar(console, "SELECT state::text FROM sales.items WHERE name = 'brand new'")).ShouldBe("new"); // the column default
        (await Scalar(console, "SELECT count(*) FROM sales.items")).ShouldBe(120L);
        await Scalar(console, $"UPDATE sales.items SET price = 1.5, state = 'paid' WHERE id = {id} RETURNING 1");
        await Scalar(console, "DELETE FROM sales.items WHERE name = 'brand new' RETURNING 1");
        await Scalar(console, $"INSERT INTO sales.items (id, name, price, state) VALUES ({deletedId}, 'item ' || lpad('{deletedId}', 3, '0'), {deletedId} * 1.5, 'paid') RETURNING 1");
    }

    [AvaloniaFact]
    [Feature("GRID-0099", "GRID-0146", "DATA-0005", "DATA-0024")]
    public async Task Data_editor_copies_pastes_and_reports_conflicts()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        var editor = await OpenItems(h, await Expand(h));
        editor.Where = "id <= 2";
        await editor.ApplyFilterAsync();
        editor.SelectedRows = [editor.Rows[0]];
        (await editor.CopyAsync(Tools.Export.ExportFormat.Tsv, header: false)).ShouldBe("1\titem 001\t1.50\tpaid\t\n");
        (await editor.CopyAsync(Tools.Export.ExportFormat.SqlInsert)).ShouldStartWith("INSERT INTO sales.items (id, name, price, state, note) VALUES (1, 'item 001', 1.50, 'paid', NULL);");

        // Pasting spreadsheet cells fills from the selected cell and adds rows past the end.
        editor.SelectedCells = [(editor.Rows[1], 4)];
        editor.Paste("first note\nsecond note\n");
        editor.Rows[1][4].ShouldBe("first note");
        editor.Rows[2].State.ShouldBe(Tools.Editing.RowState.Inserted);
        editor.RevertAll();

        // Someone else deletes the row being edited: the submit stops and says so.
        editor.Rows[0][4] = "mine";
        var console = h.ViewModel.OpenConsole(source);
        await Scalar(console, "DELETE FROM sales.items WHERE id = 1 RETURNING 1");
        await editor.SubmitAsync();
        editor.StatusIsError.ShouldBeTrue();
        editor.Status.ShouldNotBeNull().ShouldStartWith("A row was changed or deleted by someone else");
        editor.HasChanges.ShouldBeTrue();
        await Scalar(console, "INSERT INTO sales.items (id, name, price, state) VALUES (1, 'item 001', 1.5, 'paid') RETURNING 1");
    }

    [AvaloniaFact]
    public void Data_editor_tabs_reopen_with_the_session()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        var editor = h.ViewModel.OpenTable(source, new Sdk.Editing.TableRef("sales", "items"));
        editor.Where = "price > 10";
        h.ViewModel.Windows!.SaveSession();
        var saved = h.Services.Session.Load().Windows.Single();
        var restored = h.ViewModel.Windows.Open(saved, show: true);
        var reopened = ((MainWindowViewModel)restored.DataContext!).Factory.OpenDocuments.OfType<TableEditorViewModel>().ShouldHaveSingleItem();
        reopened.Table.ShouldBe(new Sdk.Editing.TableRef("sales", "items"));
        reopened.Where.ShouldBe("price > 10");
        restored.Close();
        TableEditorViewModel.TableOf("table:x").ShouldBeNull();
        TableEditorViewModel.TableOf(TableEditorViewModel.NewId(source, new Sdk.Editing.TableRef(null, "a:b"))).ShouldBe(new Sdk.Editing.TableRef(null, "a:b"));
    }

    [AvaloniaFact]
    [Feature("DATA-0042", "DATA-0047", "GRID-0133")]
    public async Task Query_results_from_one_table_with_its_key_can_be_edited_in_place()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        var console = h.ViewModel.OpenConsole(source);
        console.Text = "SELECT id, name AS label, price * 2 AS doubled FROM sales.items WHERE id <= 3 ORDER BY id;";
        await console.RunScriptAsync();
        var result = console.Results.Single();
        var buffer = result.Buffer.ShouldNotBeNull();
        buffer.Table.ShouldBe(new Sdk.Editing.TableRef("sales", "items"));
        buffer.Columns.Select(c => c.Name).ShouldBe(["id", "name", "doubled"]); // the alias edits the real column
        buffer.IsReadOnly(2).ShouldBeTrue();                                    // an expression cannot be edited

        var view = Visual<QueryConsoleView>(h).ShouldNotBeNull();
        var tabs = view.FindControl<TabControl>("ResultTabs").ShouldNotBeNull();
        ((TabItem)tabs.Items[0]!).Content.ShouldBeOfType<DockPanel>().GetVisualDescendants().OfType<DataGrid>().ShouldHaveSingleItem().Columns.Select(c => c.Header).ShouldBe(["id", "label", "doubled"]); // headers keep the alias

        result.GridRows[1][1] = "renamed";
        result.HasChanges.ShouldBeTrue();
        h.Screenshot("32-console-editable-result");
        await console.SubmitResultAsync();
        result.HasChanges.ShouldBeFalse();
        console.Output.ShouldContain("Saved: 1 rows changed.");

        console.Text = "SELECT name FROM sales.items WHERE id = 2;";
        await console.RunScriptAsync();
        console.Results.Single().Rows.Single()[0].ShouldBe("renamed");
        console.Results.Single().Buffer.ShouldBeNull(); // without the key it stays read-only

        console.Text = "UPDATE sales.items SET name = 'item 002' WHERE id = 2; SELECT i.id, o.id FROM sales.items i JOIN sales.orders o ON o.id = i.id;";
        await console.RunScriptAsync();
        console.Results.Single().Buffer.ShouldNotBeNull().Sources.Count.ShouldBe(2); // rows from two tables are edited table by table
    }
}
