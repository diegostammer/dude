using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Metadata;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// A SQL Server driver without a server: its dialect object is a plain one (the console must still speak T-SQL), its
/// session records what it is sent and answers every batch with one row, and its metadata is one database.
/// </summary>
internal sealed class FakeSqlServerDriver : IDriver
{
    public List<string> Executed { get; } = [];

    /// <summary>When set, a batch it accepts fails with this server error (null: the batch runs).</summary>
    public Func<string, string?>? Refuse { get; set; }

    /// <summary>When set, batches answer without rows instead of with one number.</summary>
    public bool NoRows { get; set; }

    /// <summary>
    /// When set, a batch it accepts throws as SqlClient does on a dead connection, the session closed when
    /// <see cref="BreakCloses"/> (the server ended it) or still open otherwise.
    /// </summary>
    public Func<string, bool>? Breaks { get; set; }

    public bool BreakCloses { get; set; } = true;

    /// <summary>When set, new sessions are refused (the server is gone).</summary>
    public bool RefuseConnections { get; set; }

    /// <summary>How many sessions were opened.</summary>
    public int Opened { get; private set; }

    public DriverInfo Info { get; } = new() { Id = "sqlserver", Name = "SQL Server (fake)", DefaultPort = 1433, UrlSchemes = ["sqlserver"] };

    public SqlDialect Dialect { get; } = new() { Name = "plain" };

    public ConnectionSettings ParseUrl(string url) => new() { DriverId = "sqlserver" };

    public string BuildUrl(ConnectionSettings settings) => "sqlserver://";

    public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        if (RefuseConnections)
        {
            throw new InvalidOperationException("The server refused the connection.");
        }

        Opened++;
        return Task.FromResult<IDbSession>(new Session(this));
    }

    private sealed class Session(FakeSqlServerDriver driver) : IDbSession, ISchemaInspector
    {
        public ServerProfile Server { get; } = new()
        {
            Product = "Microsoft SQL Server",
            Version = new Version(13, 0, 6300),
            Settings = new Dictionary<string, string> { ["engine_edition"] = "3" },
        };

        public string SessionId => "52";

        public bool IsOpen { get; private set; } = true;

        public string? CurrentDatabase => "shop";

        public string? CurrentSchema => "dbo";

        public TransactionMode TransactionMode => TransactionMode.Auto;

        public TransactionStatus TransactionStatus => TransactionStatus.Idle;

        public event EventHandler<ServerMessage>? MessageReceived
        {
            add { }
            remove { }
        }

        public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            lock (driver.Executed)
            {
                driver.Executed.Add(sql);
            }

            await Task.Yield();
            if (driver.Breaks?.Invoke(sql) == true)
            {
                IsOpen = !driver.BreakCloses;
                throw new InvalidOperationException("BeginExecuteReader requires an open and available Connection. The connection's current state is closed.");
            }

            if (driver.Refuse?.Invoke(sql) is { } refusal)
            {
                yield return new RequestCompleted(TimeSpan.FromMilliseconds(1), new ServerMessage(MessageSeverity.Error, refusal), false);
                yield break;
            }

            if (!driver.NoRows)
            {
                yield return new ResultSetStarted(0, [new ColumnInfo { Ordinal = 0, Name = "n", TypeName = "int" }]);
                yield return new RowsChunk(0, [[1]]);
                yield return new ResultSetCompleted(0, 1, false);
            }

            yield return new RequestCompleted(TimeSpan.FromMilliseconds(1), null, false);
        }

        public Task CancelAsync() => Task.CompletedTask;

        public Task<bool> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task SetTransactionModeAsync(TransactionMode mode, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetIsolationLevelAsync(IsolationLevel level, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<IReadOnlyList<DbObject>> ListDatabasesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DbObject>>([new DbObject(ObjectKind.Database, "shop")]);

        public Task<DbObject> InspectAsync(InspectionScope scope, CancellationToken cancellationToken = default)
        {
            var shop = new DbObject(ObjectKind.Database, "shop");
            var orders = shop.Add(new DbObject(ObjectKind.Schema, "dbo")).Add(new DbObject(ObjectKind.Table, "orders"));
            orders.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) });
            orders.Add(new DbObject(ObjectKind.Column, "total") { Column = new ColumnDetails("money", true, 2) });
            return Task.FromResult(shop);
        }

        public Task<DbObject?> InspectObjectAsync(DbObject target, CancellationToken cancellationToken = default) => Task.FromResult<DbObject?>(null);

        public Task<string?> GetDefinitionAsync(DbObject target, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}

/// <summary>The query console on SQL Server, as a user drives it: T-SQL dangers, inspections and their fixes, formatting, GO batches and sqlcmd commands.</summary>
public class TSqlConsoleUiTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    private static string Loc(string key, params object[] args) => Dude.App.Localization.Loc.Instance.Format(key, args);

    [AvaloniaFact]
    [Feature("EXEC-0160", "EDIT-0220", "EDIT-0226", "EDIT-0227", "CODE-0107", "CODE-0123", "EXEC-0018")]
    public async Task A_sql_server_console_speaks_transact_sql()
    {
        var driver = new FakeSqlServerDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var u = new User(h);
        var source = h.Services.DataSources.Save(new DataSource { Name = "Fake SQL Server", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1433, Database = "shop", User = "sa", PasswordSource = PasswordSource.None });
        var console = h.ViewModel.OpenConsole(source);
        console.Dialect.ShouldBeOfType<TSqlDialect>("the driver's plain dialect gives way to T-SQL");

        // Dangers of SQL Server are explained under the editor.
        u.Write(h, console, "ALTER DATABASE shop SET OFFLINE");
        h.In<TextBlock>(console, "DangerText").Text.ShouldBe(Loc("Console.Danger.AlterDatabase", "shop"));
        u.Write(h, console, "KILL 53");
        h.In<TextBlock>(console, "DangerText").Text.ShouldBe(Loc("Console.Danger.Kill", "53"));
        u.Write(h, console, "SHUTDOWN");
        h.In<TextBlock>(console, "DangerText").Text.ShouldBe(Loc("Console.Danger.Shutdown", string.Empty));

        // A script with sqlcmd variables and GO 2 runs batch by batch, the second one twice.
        u.Write(h, console, ":setvar Table orders\nSELECT COUNT(*) FROM $(Table)\nGO\nINSERT INTO log DEFAULT VALUES\nGO 2");
        var editor = h.EditorOf(console);
        var view = editor.TextArea.TextView;
        bool Shaded(int line) => view.GetOrConstructVisualLine(editor.Document.GetLineByNumber(line)).Elements
            .Any(e => e.TextRunProperties.BackgroundBrush == Dude.App.Controls.SqlColorizer.CommandShade);
        Shaded(1).ShouldBeTrue("the sqlcmd line is shaded");
        Shaded(2).ShouldBeFalse();
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && driver.Executed.Count == 3, "the batches");
        driver.Executed.ShouldBe(["SELECT COUNT(*) FROM orders", "INSERT INTO log DEFAULT VALUES", "INSERT INTO log DEFAULT VALUES"]);
        console.Dialect.ShouldBeOfType<TSqlDialect>().LanguageVersion.ShouldBe(13, "connected: the server's version");
        h.Screenshot("tsql-console-batches");

        // Inspections: text without N, a function the server lacks, a view after other statements; the fixes apply.
        u.Write(h, console, "SELECT 'café', STRING_AGG(total, ',') FROM orders\nCREATE VIEW v AS SELECT 1 AS a");
        u.RunFromPalette(T("Cmd.InspectScript"));
        await Until(() => h.ViewModel.Toasts.Any(t => t.Message == Loc("Inspect.NationalText", "'café'")), "the national text warning");
        h.ViewModel.Toasts.ShouldContain(t => t.Message == Loc("Inspect.FunctionVersion", "STRING_AGG", "2017"));
        h.ViewModel.Toasts.ShouldContain(t => t.Message == Loc("Inspect.FirstInBatch", "CREATE VIEW"));
        h.Screenshot("tsql-console-inspections");
        u.Click(u.Find<Button>(T("Inspect.AddNPrefix")));
        console.Text.ShouldStartWith("SELECT N'café'");
        u.DismissToasts();
        u.RunFromPalette(T("Cmd.InspectScript"));
        await Until(() => u.TryFind<Button>(T("Inspect.AddGo")) is not null, "the batch warning again");
        u.Click(u.Find<Button>(T("Inspect.AddGo")));
        console.Text.ShouldEndWith("FROM orders\nGO\nCREATE VIEW v AS SELECT 1 AS a");
        u.DismissToasts();
        u.Write(h, console, "SELECT ISNULL(total) FROM orders");
        u.RunFromPalette(T("Cmd.InspectScript"));
        await Until(() => h.ViewModel.Toasts.Any(t => t.Message == Loc("Inspect.ArgumentCount", "ISNULL", "2", "1")), "the argument count warning");
        u.DismissToasts();
        u.Write(h, console, "SELECT * FROM (SELECT id FROM orders ORDER BY id) d");
        u.RunFromPalette(T("Cmd.InspectScript"));
        await Until(() => h.ViewModel.Toasts.Any(t => t.Message == Loc("Inspect.OrderBySubquery")), "the ORDER BY warning");
        u.DismissToasts();

        // Format: statements without semicolons on lines of their own, blocks indented, GO kept.
        u.Write(h, console, "if 1 = 1 begin select id from orders end\ngo\nprint 'done'");
        u.Click(h.In<Button>(console, T("Console.Format")));
        console.Text.ShouldBe("IF 1 = 1\nBEGIN\n    SELECT id\n    FROM orders\nEND\ngo\n\nPRINT 'done'\n");

        // Completion: T-SQL statements, variables of the batch and system functions.
        u.Write(h, console, "DECLARE @total money\nSELECT @to");
        u.Press(PhysicalKey.Space, Ctrl);
        u.Press(PhysicalKey.Enter);
        console.Text.ShouldBe("DECLARE @total money\nSELECT @total");
        u.Write(h, console, "SELECT @@ROWC");
        u.Press(PhysicalKey.Space, Ctrl);
        u.Press(PhysicalKey.Enter);
        console.Text.ShouldBe("SELECT @@ROWCOUNT");
    }

    [AvaloniaFact]
    [Feature("EXPL-0205")]
    public async Task A_drop_is_still_confirmed_when_what_depends_on_the_object_cannot_be_read()
    {
        // The server refuses to tell what depends on the table (no rights on its catalog views, say).
        var driver = new FakeSqlServerDriver { NoRows = true, Refuse = sql => sql.Contains("sys.sql_expression_dependencies", StringComparison.Ordinal) ? "VIEW DEFINITION permission denied" : null };
        using var h = new Harness(s => s.Drivers.Register(driver));
        var u = new User(h);
        h.Services.DataSources.Save(new DataSource { Name = "Fake SQL Server", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1433, Database = "shop", User = "sa", PasswordSource = PasswordSource.None });
        await u.ExpandSource(h, "Fake SQL Server");
        u.Open("dbo");
        u.Open(T("Explorer.Tables"));
        u.ChooseFromSubmenu(u.TreeRow("orders"), T("Explorer.ChangeMenu"), T("Explorer.Drop"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the drop confirmation");
        h.ViewModel.Confirm.Message.ShouldNotContain(Loc("Explorer.DropDependents", string.Empty).Trim());
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => driver.Executed.Any(sql => sql.Contains("DROP TABLE", StringComparison.Ordinal)), "the drop");
    }

    [AvaloniaFact]
    [Feature("CONN-0307")]
    public async Task A_console_connects_again_when_its_session_breaks_under_a_run()
    {
        // The server ended the session: the run's first batch finds the connection closed.
        var breaks = 0;
        var driver = new FakeSqlServerDriver { Breaks = sql => sql.Contains("DB_NAME", StringComparison.Ordinal) && breaks++ == 0 };
        using var h = new Harness(s => s.Drivers.Register(driver));
        var u = new User(h);
        var source = h.Services.DataSources.Save(new DataSource { Name = "Fake SQL Server", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1433, Database = "shop", User = "sa", PasswordSource = PasswordSource.None });
        var console = h.ViewModel.OpenConsole(source);
        u.Write(h, console, "SELECT DB_NAME()");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the run on a new session");
        console.Output.ShouldContain(T("Console.Reconnecting"));
        driver.Opened.ShouldBe(2);

        // A failure that leaves the session open is reported, and nothing connects again.
        (driver.BreakCloses, breaks) = (false, 0);
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Output[^1].StartsWith("BeginExecuteReader", StringComparison.Ordinal), "the failure");
        driver.Opened.ShouldBe(2);

        // Lost again, and the server is gone: the run connects once more, is refused, and says so.
        (driver.BreakCloses, driver.RefuseConnections, breaks) = (true, true, 0);
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Output[^1] == "The server refused the connection.", "the refusal");
        driver.Opened.ShouldBe(2);
    }
}
