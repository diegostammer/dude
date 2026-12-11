using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Monitoring;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using static Dude.App.Tests.ExplorerUserExtensions;
using static Dude.App.Tests.SqlServerEditorUiTests;

namespace Dude.App.Tests;

/// <summary>A server whose statements do not stop on Cancel: they end only when their session is ended from another one.</summary>
internal sealed class StallingDriver : IDriver
{
    private int _sessions;

    /// <summary>Ends the statement running now (as ending its session does).</summary>
    public TaskCompletionSource Ended { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool Running { get; private set; }

    public bool CancelWorks { get; set; }

    public bool RefuseTermination { get; set; }

    public bool RefuseSecondSession { get; set; }

    public List<string> Terminated { get; } = [];

    public DriverInfo Info { get; } = new() { Id = "stalling", Name = "Stalling DB", DefaultPort = 4321, UrlSchemes = ["stalling"] };

    public SqlDialect Dialect { get; } = new() { Name = "stalling" };

    public ConnectionSettings ParseUrl(string url) => new() { DriverId = "stalling" };

    public string BuildUrl(ConnectionSettings settings) => "stalling://";

    public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) =>
        _sessions > 0 && RefuseSecondSession
            ? throw new ConnectionException("No second session.")
            : Task.FromResult<IDbSession>(new Session(this, (++_sessions).ToString(System.Globalization.CultureInfo.InvariantCulture)));

    private sealed class Session(StallingDriver driver, string id) : IDbSession, IServerMonitor
    {
        public ServerProfile Server { get; } = new() { Product = "Stalling DB", Version = new Version(1, 0) };

        public string SessionId => id;

        public bool IsOpen => true;

        public string? CurrentDatabase => "main";

        public string? CurrentSchema => null;

        public TransactionMode TransactionMode => TransactionMode.Auto;

        public TransactionStatus TransactionStatus => TransactionStatus.Idle;

        public event EventHandler<ServerMessage>? MessageReceived
        {
            add { }
            remove { }
        }

        public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            driver.Running = true;
            await driver.Ended.Task.ConfigureAwait(false);
            driver.Running = false;
            yield return new RequestCompleted(TimeSpan.FromSeconds(1), null, true);
        }

        public Task CancelAsync()
        {
            if (driver.CancelWorks)
            {
                driver.Ended.TrySetResult();
            }

            return Task.CompletedTask;
        }

        public Task<bool> TerminateAsync(string sessionId, CancellationToken cancellationToken = default)
        {
            if (driver.RefuseTermination)
            {
                return Task.FromResult(false);
            }

            driver.Terminated.Add(sessionId);
            driver.Ended.TrySetResult();
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<ServerSession>> ListSessionsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ServerSession>>([]);

        public Task<IReadOnlyList<ServerLock>> ListLocksAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ServerLock>>([]);

        public Task<IReadOnlyList<ServerMetric>> ReadMetricsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ServerMetric>>([]);

        public Task<bool> CancelQueryAsync(string sessionId, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<bool> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task SetTransactionModeAsync(TransactionMode mode, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetIsolationLevelAsync(IsolationLevel level, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>A statement that ignores Cancel ended through its session, and changed files that ask to be saved when their tab closes.</summary>
public sealed class ConsoleCloseAndStallUiTests
{
    private static async Task CancelStalled(User u, Harness h, QueryConsoleViewModel console, StallingDriver driver)
    {
        driver.Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var before = console.Log.Count;
        u.Write(h, console, "SELECT 1;");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => driver.Running, "the statement to run");
        var outputs = console.Output.Count;
        u.Click(h.In<Button>(console, T("Console.Cancel")));
        await Until(() => !driver.Running || console.Output.Count > outputs, "the stalled statement to be handled", 20);
        if (driver.Running)
        {
            driver.Ended.TrySetResult();
        }

        await Settled(console, () => console.Log.Count > before, "the run to end");
    }

    [AvaloniaFact]
    [Feature("EXEC-0002")]
    public async Task A_cancelled_statement_that_goes_on_is_ended_through_its_session_when_the_setting_says_so()
    {
        var driver = new StallingDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.SetNumber(T("Settings.KillAfterCancelSeconds"), 1);
        var source = h.Services.DataSources.Save(new DataSource { Name = "Stalling", DriverId = "stalling", Host = "localhost", PasswordSource = PasswordSource.None });
        var console = h.ViewModel.OpenConsole(source);

        // Cancel does not stop it; a second later its session is ended.
        await CancelStalled(u, h, console, driver);
        driver.Terminated.ShouldBe(["1"]);
        console.Output.ShouldContain(Localization.Loc.Instance.Format("Console.SessionEnded", "1"));

        // The server refuses to end it; then a second session cannot be opened.
        driver.RefuseTermination = true;
        await CancelStalled(u, h, console, driver);
        console.Output.ShouldContain(Localization.Loc.Instance.Format("Console.SessionNotEnded", "1"));
        driver.RefuseSecondSession = true;
        await CancelStalled(u, h, console, driver);
        console.Output.ShouldContain("No second session.");

        // A statement that stops on Cancel is left alone; so is Cancel with nothing running.
        driver.CancelWorks = true;
        var output = console.Output.Count;
        await CancelStalled(u, h, console, driver);
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Harness.Pump();
        console.Output.Skip(output).ShouldNotContain(o => o.Contains("No second session.", StringComparison.Ordinal));
        u.RunFromPalette(T("Console.Cancel"));
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Harness.Pump();
        driver.Terminated.ShouldBe(["1"]);
    }

    [AvaloniaFact]
    [Feature("UIUX-0125")]
    public async Task Changed_files_ask_to_be_saved_when_their_tab_closes_when_the_setting_says_so()
    {
        using var h = new Harness();
        var u = new User(h);
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(h.Root, "asksave")).FullName, "query.sql");
        File.WriteAllText(path, "SELECT 1;");
        FileDocumentViewModel Open()
        {
            h.ViewModel.OpenFiles([path]);
            Harness.Pump();
            return h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        }

        void Change(FileDocumentViewModel file, string text)
        {
            var editor = u.Find<TextBox>(file.Title!);
            u.Click(editor);
            u.Press(PhysicalKey.End, RawInputModifiers.Control);
            u.Type(text);
            file.IsModified.ShouldBeTrue();
        }

        // Off (the default): a changed file closes without a question.
        var file = Open();
        Change(file, " -- lost");
        u.Menu("_Window", T("Cmd.CloseTab"));
        h.ViewModel.Factory.OpenDocuments.ShouldNotContain(file);
        File.ReadAllText(path).ShouldBe("SELECT 1;");

        // On: Cancel keeps the tab, Save writes the file, Don't save drops the change.
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.Check(T("Settings.AskToSaveOnClose"));
        file = Open();
        Change(file, " -- kept");
        u.Menu("_Window", T("Cmd.CloseTab"));
        await Until(() => h.ViewModel.Choice.IsOpen, "the question");
        h.ViewModel.Choice.Message.ShouldBe(Localization.Loc.Instance.Format("File.SaveChangesBody", file.Title));
        h.Screenshot("ask-to-save");
        u.Answer(h, T("Common.Cancel"));
        await Until(() => !h.ViewModel.Choice.IsOpen, "the answer");
        h.ViewModel.Factory.OpenDocuments.ShouldContain(file);
        u.Menu("_Window", T("Cmd.CloseTab"));
        await Until(() => h.ViewModel.Choice.IsOpen, "the question again");
        u.Answer(h, T("File.Save"));
        await Until(() => !h.ViewModel.Factory.OpenDocuments.Contains(file), "the file to close");
        File.ReadAllText(path).ShouldBe("SELECT 1; -- kept");
        file = Open();
        Change(file, " -- dropped");
        u.Menu("_Window", T("Cmd.CloseTab"));
        await Until(() => h.ViewModel.Choice.IsOpen, "the question");
        u.Answer(h, T("File.DontSave"));
        await Until(() => !h.ViewModel.Factory.OpenDocuments.Contains(file), "the file to close");
        File.ReadAllText(path).ShouldBe("SELECT 1; -- kept");

        // A new file that is not saved when asked where to save it stays open.
        h.ViewModel.FileDialogs = new FakeFileDialogs();
        u.Menu("_File", T("Cmd.NewFile"));
        var fresh = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        Change(fresh, "SELECT 2;");
        u.Menu("_Window", T("Cmd.CloseTab"));
        await Until(() => h.ViewModel.Choice.IsOpen, "the question");
        u.Answer(h, T("File.Save"));
        await Until(() => !h.ViewModel.Choice.IsOpen, "the answer");
        h.ViewModel.Factory.OpenDocuments.ShouldContain(fresh);
    }
}
