using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>A server whose statements run what the test says: succeed, wait to be cancelled, or fail.</summary>
internal sealed class ScriptedDriver(string id = "scripted") : IDriver
{
    /// <summary>Runs before each statement completes; throws to fail it.</summary>
    public Func<string, CancellationToken, Task> OnExecute { get; set; } = (_, _) => Task.CompletedTask;

    public List<string> Statements { get; } = [];

    /// <summary>What a statement returns before it completes (result sets, rows).</summary>
    public Func<string, IReadOnlyList<ExecutionEvent>> Results { get; set; } = _ => [];

    public DriverInfo Info { get; } = new() { Id = id, Name = "Scripted DB", DefaultPort = 4322, UrlSchemes = [id] };

    public SqlDialect Dialect { get; } = new() { Name = id };

    public ConnectionSettings ParseUrl(string url) => new() { DriverId = id };

    public string BuildUrl(ConnectionSettings settings) => id + "://";

    public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => Task.FromResult<IDbSession>(new Session(this));

    private sealed class Session(ScriptedDriver driver) : IDbSession
    {
        public ServerProfile Server { get; } = new() { Product = "Scripted DB", Version = new Version(1, 0) };

        public string SessionId => "1";

        public bool IsOpen => true;

        public string? CurrentDatabase => "main";

        public string? CurrentSchema => "main";

        public TransactionMode TransactionMode => TransactionMode.Auto;

        public TransactionStatus TransactionStatus => TransactionStatus.Idle;

        public event EventHandler<ServerMessage>? MessageReceived
        {
            add { }
            remove { }
        }

        public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            lock (driver.Statements)
            {
                driver.Statements.Add(sql);
            }

            await driver.OnExecute(sql, cancellationToken).ConfigureAwait(false);
            foreach (var e in driver.Results(sql))
            {
                yield return e;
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
    }
}

/// <summary>
/// The import tab at its edges: every file kind and delimiter, the file chooser, a refused data source, an import started
/// twice, and a run that completes, is cancelled, fails, or fails after Cancel (a driver reporting the stop as its error).
/// </summary>
public class ImportEdgeTests
{
    private static DataSource Source(Harness h, bool refused = false) => h.Services.DataSources.Save(new DataSource
    {
        Name = refused ? "Refused" : "Scripted",
        DriverId = "scripted",
        Host = "localhost",
        PasswordSource = PasswordSource.None,
        Restrictions = new ConnectionRestrictions { NoImport = refused },
    });

    private static TextBox Box(User u, string key) => u.Find<TextBox>(T(key));

    [AvaloniaFact]
    [Feature("IOEX-0026")]
    public async Task Files_of_every_kind_are_read_and_chosen_through_the_file_chooser()
    {
        var driver = new ScriptedDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var u = new User(h);
        var import = h.ViewModel.OpenImport(Source(h), "main", "t");
        var folder = Path.Combine(h.Root, "files");
        Directory.CreateDirectory(folder);

        async Task<string> Write(string name, string text)
        {
            var path = Path.Combine(folder, name);
            await File.WriteAllTextAsync(path, text, TestContext.Current.CancellationToken);
            return path;
        }

        async Task Read(string path, int columns)
        {
            u.TypeInto(Box(u, "Import.File"), path);
            u.Button(T("Import.Read"));
            await Until(() => import.IsLoaded || import.StatusIsError, "the file");
            import.StatusIsError.ShouldBeFalse(import.Status);
            import.Mapping.Count.ShouldBe(columns, path);
        }

        // JSON, Markdown (both extensions), INSERT statements, DUDE table data and CSV.
        await Read(await Write("rows.json", """[{"a":1,"b":"x"}]"""), 2);
        await Read(await Write("rows.md", "| a | b | c |\n|---|---|---|\n| 1 | 2 | 3 |\n"), 3);
        await Read(await Write("rows.markdown", "| a |\n|---|\n| 1 |\n"), 1);
        await Read(await Write("rows.sql", "INSERT INTO t (a, b) VALUES (1, 'x');"), 2);
        await Read(await Write("rows" + Dude.Tools.Export.TableDataFile.Extension, """
            {"format":"dude-table-data","version":1,"columns":[{"name":"k","type":"text"}]}
            ["v"]
            """), 1);

        // CSV: the delimiter detected, a tab written as \t, or a character.
        var tabs = await Write("tabs.csv", "a\tb\n1\t2\n");
        await Read(tabs, 2);
        u.TypeInto(Box(u, "Import.Delimiter"), "\\t");
        await Read(tabs, 2);
        u.TypeInto(Box(u, "Import.Delimiter"), ";");
        await Read(await Write("semi.csv", "a;b;c\n1;2;3\n"), 3);

        // Browse: the chooser cancelled, then a file chosen; without a chooser nothing happens.
        var chosen = await Write("chosen.csv", "x,y\n1,2\n");
        var choices = new Queue<string?>([null, chosen]);
        import.PickFile = _ => Task.FromResult(choices.Dequeue());
        u.Button(T("Prompt.Browse"));
        Harness.Pump();
        import.FilePath.ShouldBe(Path.Combine(folder, "semi.csv"));
        u.TypeInto(Box(u, "Import.Delimiter"), string.Empty);
        u.Button(T("Prompt.Browse"));
        await Until(() => import.FilePath == chosen && import.Mapping.Count == 2, "the chosen file");
        import.PickFile = null;
        await import.BrowseAsync();
        import.FilePath.ShouldBe(chosen);
    }

    [AvaloniaFact]
    [Feature("IOEX-0026")]
    public async Task Imports_complete_are_cancelled_fail_or_are_refused()
    {
        var driver = new ScriptedDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var u = new User(h);
        var csv = Path.Combine(h.Root, "rows.csv");
        await File.WriteAllTextAsync(csv, "a,b\n1,2\n3,4\n", TestContext.Current.CancellationToken);

        // A data source that may not take imports says so.
        var refused = h.ViewModel.OpenImport(Source(h, refused: true), "main", "t");
        u.TypeInto(Box(u, "Import.File"), csv);
        u.Button(T("Import.Read"));
        await Until(() => refused.IsLoaded, "the file");
        u.Button(T("Import.Start"));
        await Until(() => refused.StatusIsError, "the refusal");
        refused.Status.ShouldBe(Loc.Instance.Format("Policy.SourceBlocked", "Refused", T("Policy.Restriction.Import")));
        driver.Statements.ShouldBeEmpty();

        var import = h.ViewModel.OpenImport(Source(h), "main", "t");
        u.TypeInto(Box(u, "Import.File"), csv);
        u.Button(T("Import.Read"));
        await Until(() => import.IsLoaded, "the file");

        // It completes.
        u.Button(T("Import.Start"));
        await Until(() => !import.IsRunning && import.Status != T("Import.Running"), "the import");
        import.StatusIsError.ShouldBeFalse(import.Status);
        driver.Statements.ShouldContain(s => s.StartsWith("INSERT INTO", StringComparison.Ordinal));

        // A statement that waits: a second start does nothing while it runs; Cancel stops it.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.OnExecute = (sql, token) => sql.StartsWith("INSERT", StringComparison.Ordinal) ? Task.Delay(Timeout.Infinite, token) : Task.CompletedTask;
        u.Button(T("Import.Start"));
        await Until(() => import.IsRunning && import.Status == T("Import.Running"), "the waiting import");
        await import.ImportAsync(); // started again while it runs: ignored
        import.IsRunning.ShouldBeTrue();
        u.Button(T("Common.Cancel"));
        await Until(() => !import.IsRunning, "the cancelled import");
        import.Status.ShouldBe(T("Import.Cancelled"));

        // A driver that reports the stop as an error of its own: still cancelled.
        driver.OnExecute = async (sql, _) =>
        {
            if (sql.StartsWith("INSERT", StringComparison.Ordinal))
            {
                await gate.Task.ConfigureAwait(false);
                throw new InvalidOperationException("canceling statement due to user request");
            }
        };
        u.Button(T("Import.Start"));
        await Until(() => import.IsRunning && import.Status == T("Import.Running"), "the import that fails when stopped");
        u.Button(T("Common.Cancel"));
        gate.TrySetResult();
        await Until(() => !import.IsRunning, "the stopped import");
        import.Status.ShouldBe(T("Import.Cancelled"));

        // A failure nobody asked for is shown as it is.
        driver.OnExecute = (sql, _) => sql.StartsWith("INSERT", StringComparison.Ordinal) ? throw new InvalidOperationException("the disk is full") : Task.CompletedTask;
        u.Button(T("Import.Start"));
        await Until(() => !import.IsRunning && import.StatusIsError, "the failed import");
        import.Status.ShouldBe("the disk is full");
    }
}
