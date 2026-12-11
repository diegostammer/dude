using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// T-SQL in a console as a user runs it: sqlcmd mode on and off, the console's own SET options (NOCOUNT, XACT_ABORT,
/// ARITHABORT, ANSI settings, ROWCOUNT, TEXTSIZE, LOCK_TIMEOUT, DEADLOCK_PRIORITY, NOEXEC, STATISTICS IO and TIME), their
/// defaults in Settings, actual plans with the results, client statistics across runs, Parse, estimated and actual plans
/// and a pasted showplan.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerConsoleUiTests(SqlServerUi ms)
{
    private const string Numbers = """
        CREATE TABLE dbo.nums (n int PRIMARY KEY, label nvarchar(10));
        INSERT dbo.nums VALUES (1, N'one'), (2, N'two'), (3, N'three'), (4, N'four'), (5, N'five');
        """;

    private static string Loc(string key, params object[] args) => Dude.App.Localization.Loc.Instance.Format(key, args);

    private static async Task Run(User u, Harness h, QueryConsoleViewModel console, string sql)
    {
        var before = console.Log.Count;
        u.Write(h, console, sql);
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Settled(console, () => console.Log.Count > before, "the script to run");
    }

    /// <summary>Waits for the console to finish with <paramref name="done"/>; a timeout tells what the console printed.</summary>
    private static async Task Settled(QueryConsoleViewModel console, Func<bool> done, string what)
    {
        try
        {
            await Until(() => !console.IsRunning && done(), what);
        }
        catch (TimeoutException e)
        {
            throw new TimeoutException(e.Message + ": " + string.Join(" | ", console.Output), e);
        }
    }

    private static int Int(object? value) => Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);

    [AvaloniaFact]
    [Feature("EDIT-0007", "EXEC-0153", "EXEC-0152", "EXEC-0157")]
    public async Task Sqlcmd_mode_and_the_session_set_options_are_the_consoles_own()
    {
        var db = await ms.NewDatabaseAsync("con", Numbers);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var console = h.ViewModel.OpenConsole(ms.Add(h, database: db));

            // sqlcmd mode (on by default): :setvar and $(name) are the console's.
            console.SqlCmdMode.ShouldBeTrue();
            await Run(u, h, console, ":setvar tbl dbo.nums\nSELECT COUNT(*) AS n FROM $(tbl);");
            Int(console.Results.Single().Rows[0][0]).ShouldBe(5);

            // Off, the same text goes to the server, which rejects it.
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.Check(T("Console.SqlCmdMode"), false);
            u.Pick(h.In<ComboBox>(console, T("Console.OnError")), "Continue");
            console.Dialect.SqlCmdCommands.ShouldBeFalse();
            await Run(u, h, console, "SELECT COUNT(*) AS n FROM $(tbl);");
            console.Log[^1].Status.ShouldBe(Dude.Core.History.RunStatus.Failed);
            u.Check(T("Console.SqlCmdMode"));

            // The SET options go to the console's session before it runs anything.
            u.Check(T("Console.SetNoCount"));
            u.Check(T("Console.SetXactAbort"));
            u.Check(T("Console.SetArithAbort"), false);
            u.Check(T("Console.SetAnsiWarnings"), false);
            u.Check(T("Console.SetAnsiNulls"), false);
            u.SetNumber(T("Console.LockTimeout"), 5000);
            u.SetNumber(T("Console.TextSize"), 4096);
            u.Pick(h.In<ComboBox>(console, T("Console.DeadlockPriority")), "LOW");
            await Run(u, h, console, """
                SELECT @@LOCK_TIMEOUT AS lock_timeout, @@TEXTSIZE AS text_size, CAST(SESSIONPROPERTY('ARITHABORT') AS int) AS arithabort,
                  CAST(SESSIONPROPERTY('ANSI_WARNINGS') AS int) AS ansi_warnings, CAST(SESSIONPROPERTY('ANSI_NULLS') AS int) AS ansi_nulls,
                  @@OPTIONS & 512 AS nocount, @@OPTIONS & 16384 AS xact_abort,
                  (SELECT deadlock_priority FROM sys.dm_exec_sessions WHERE session_id = @@SPID) AS deadlock;
                """);
            var row = console.Results.Single().Rows[0];
            row.Select(Int).ShouldBe([5000, 4096, 0, 0, 0, 512, 16384, -5]);

            // ROWCOUNT stops statements after that many rows.
            u.SetNumber(T("Console.RowCountLimit"), 2);
            await Run(u, h, console, "SELECT n FROM dbo.nums;");
            console.Results.Single().Rows.Count.ShouldBe(2);
            u.SetNumber(T("Console.RowCountLimit"), 0);

            // NOEXEC compiles without running; the next run executes again.
            u.Check(T("Console.SetNoExec"));
            await Run(u, h, console, "INSERT dbo.nums VALUES (9, N'nine');");
            u.Check(T("Console.SetNoExec"), false);
            Int(ms.Scalar("SELECT COUNT(*) FROM dbo.nums", db)).ShouldBe(5);
            await Run(u, h, console, "SELECT COUNT(*) AS n FROM dbo.nums;");
            Int(console.Results.Single().Rows[0][0]).ShouldBe(5);

            // STATISTICS IO and TIME report in the output.
            u.Check(T("Console.StatisticsIo"));
            u.Check(T("Console.StatisticsTime"));
            await Run(u, h, console, "SELECT n FROM dbo.nums;");
            await Until(() => console.Output.Any(o => o.Contains("Scan count", StringComparison.Ordinal)), "the I/O statistics");
            console.Output.ShouldContain(o => o.Contains("CPU time", StringComparison.Ordinal));

            // Quick actions on the name at the caret: the first rows with TOP, the row count.
            u.Write(h, console, "dbo.nums");
            u.CaretTo(3);
            u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuQuickActions"), T("Console.SelectFirstRows"));
            await Settled(console, () => console.Results.Any(r => r.Columns.Count == 2 && r.Rows.Count == 5), "the first rows");
            u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuQuickActions"), T("Console.CountRows"));
            await Settled(console, () => console.Results.Any(r => r.Columns.Count == 1 && r.Rows.Count == 1 && Int(r.Rows[0][0]) == 5), "the row count");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("MONI-0075", "EXEC-0155", "EXEC-0156", "EXEC-0151", "EDIT-0010", "MONI-0001")]
    public async Task Actual_plans_client_statistics_and_parse_follow_the_settings_and_the_toolbar()
    {
        var db = await ms.NewDatabaseAsync("plan", Numbers);
        try
        {
            using var h = new Harness();
            var u = new User(h);

            // New consoles start from Settings.
            u.OpenSettingsPage(T("Settings.Page.Execution"));
            u.Check(T("Console.IncludeActualPlan"));
            u.Check(T("Console.ClientStatistics"));
            u.Check(T("Console.SqlCmdMode"), false);
            u.SetNumber(T("Console.RowCountLimit"), 3);
            u.SetNumber(T("Console.TextSize"), 2048);
            var execution = h.Services.Settings.Current.Execution;
            (execution.IncludeActualPlan, execution.ClientStatistics, execution.SqlCmdMode, execution.SqlServerRowCount, execution.SqlServerTextSize)
                .ShouldBe((true, true, false, 3, 2048));
            var console = h.ViewModel.OpenConsole(ms.Add(h, database: db));
            (console.IncludeActualPlan, console.ClientStatistics, console.SqlCmdMode, console.RowCountLimit, console.TextSize).ShouldBe((true, true, false, 3, 2048));

            // TEXTSIZE cuts long text, the plans' XML too: the console's own option lifts it again.
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.SetNumber(T("Console.TextSize"), 0);

            // The results come with the actual plan and the run's client statistics.
            await Run(u, h, console, "SELECT n, label FROM dbo.nums WHERE n > 1 ORDER BY n;");
            await Until(() => console.Results.Any(r => r.Title == T("Console.ClientStatistics")), "the client statistics");

            console.Results.Single(r => r.Plan is null && r.Title != T("Console.ClientStatistics")).Rows.Count.ShouldBe(3);
            var plan = console.Results.Single(r => r.Plan is not null).Plan!;
            plan.Plan.Analyzed.ShouldBeTrue();
            plan.Roots.ShouldNotBeEmpty();
            var statistics = console.Results.Single(r => r.Title == T("Console.ClientStatistics"));
            statistics.Columns.Count.ShouldBe(3, "the statistic, the run and the average");
            statistics.Rows.Select(r => r[0]).ShouldContain(T("Console.ClientRowsReturned"));

            // Runs compare side by side, newest first.
            await Run(u, h, console, "SELECT n FROM dbo.nums;");
            await Until(() => console.Results.Single(r => r.Title == T("Console.ClientStatistics")).Columns.Count == 4, "two runs compared");
            statistics = console.Results.Single(r => r.Title == T("Console.ClientStatistics"));
            statistics.Columns[1].Name.ShouldStartWith(Loc("Console.ClientRun", 2, string.Empty).TrimEnd(' ', '(', ')'));
            h.Screenshot("mssql-console-plan-statistics");

            // The console's own switches turn both off for its next runs.
            u.Click(h.In<CheckBox>(console, T("Console.IncludeActualPlan")));
            u.Click(h.In<CheckBox>(console, T("Console.ClientStatistics")));
            (console.IncludeActualPlan, console.ClientStatistics).ShouldBe((false, false));
            await Run(u, h, console, "SELECT n FROM dbo.nums WHERE n = 1;");
            console.Results.ShouldNotContain(r => r.Plan != null || r.Title == T("Console.ClientStatistics"));

            // Parse checks the syntax on the server without running anything.
            u.Write(h, console, "SELECT n FROM WHERE dbo.nums;");
            u.Click(h.In<Button>(console, T("Console.Parse")));
            await Settled(console, () => console.Output.Count > 0 && console.Output[^1] == T("Console.ParseFailed"), "the parse error");
            u.Write(h, console, "SELECT 1 / 0 AS boom;");
            u.Click(h.In<Button>(console, T("Console.Parse")));
            await Settled(console, () => console.Output.Count > 0 && console.Output[^1] == T("Console.ParseOk"), "a clean parse");
            console.Results.ShouldNotContain(r => r.Columns.Any(c => c.Name == "boom"));

            // The estimated and the actual plan of the statement at the caret; a showplan pasted into the editor.
            u.Write(h, console, "SELECT label FROM dbo.nums WHERE n = 2;");
            u.Click(h.In<Button>(console, T("Console.Explain")));
            await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is { Plan.Analyzed: false }), "the estimated plan");
            var xml = console.Results.Single(r => r.Plan is not null).Plan!.Plan.RawText;
            u.Click(h.In<Button>(console, T("Console.ExplainAnalyze")));
            await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is { Plan.Analyzed: true }), "the actual plan");
            u.Write(h, console, xml);
            u.ChooseFromMenu(h.EditorOf(console), T("Console.VisualizePlan"));
            console.Results[^1].Title.ShouldBe(T("Plan.Pasted"));
            console.Results[^1].Plan!.Roots.ShouldNotBeEmpty();
            u.Write(h, console, "<ShowPlanXML");
            u.ChooseFromMenu(h.EditorOf(console), T("Console.VisualizePlan"));
            console.Output[^1].ShouldBe(T("SqlPlan.NotAPlan")); // a SQL Server console names its own plan format
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0223", "GRID-0224")]
    public async Task Results_go_to_text_or_to_a_file()
    {
        var db = await ms.NewDatabaseAsync("cout", Numbers);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            var console = h.ViewModel.OpenConsole(ms.Add(h, database: db));

            // Results to text: each batch's rows printed in the output.
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.Check(T("Console.ResultsAsText"));
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            await Run(u, h, console, "SELECT label FROM dbo.nums WHERE n = 3;\nGO\nSELECT N'ünï' AS word;");
            console.Output.ShouldContain(line => line.Contains("three", StringComparison.Ordinal));
            console.Output.ShouldContain(line => line.Contains("ünï", StringComparison.Ordinal));
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.Check(T("Console.ResultsAsText"), false);
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));

            // Results to a file: every row, in the format of the file's extension.
            u.Write(h, console, "SELECT n, label FROM dbo.nums ORDER BY n");
            var file = Path.Combine(h.Root, "nums.csv");
            dialogs.SaveAs.Enqueue(file);
            u.ChooseFromMenu(h.EditorOf(console), T("Console.RunToFile"));
            await Settled(console, () => console.Output.Any(o => o == Loc("Console.WrittenToFile", 5, file)), "the file");
            var lines = await File.ReadAllLinesAsync(file, TestContext.Current.CancellationToken);
            lines.Length.ShouldBe(6);
            lines[^1].ShouldBe("5,five");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("MONI-0080")]
    public async Task Live_query_statistics_follow_a_running_statement()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(ms.Add(h, database: "master"));
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Check(T("Console.LiveStatistics"));
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));

        // A statement that runs until it is stopped: its operators' rows grow in the live tab.
        u.Write(h, console, "SELECT COUNT_BIG(*) FROM sys.all_columns a CROSS JOIN sys.all_columns b CROSS JOIN sys.all_columns c OPTION (MAXDOP 1);");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => console.Results.Any(r => r.Title == T("Console.LiveStatistics") && r.Rows.Any(row => row[2] is long and > 0)), "live statistics", 60);
        var live = console.Results.Single(r => r.Title == T("Console.LiveStatistics"));
        live.Columns.Select(c => c.Name).ShouldBe([T("Console.LiveNode"), T("Console.LiveOperator"), T("Console.LiveRows"), T("Console.LiveEstimate"), T("Console.LiveProgress"), T("Console.LiveElapsed")]);
        live.Rows.Select(row => row[1] as string).ShouldContain("Nested Loops");
        h.Screenshot("mssql-live-statistics");
        await Until(() => console.Results.Single(r => r.Title == T("Console.LiveStatistics")) != live, "the statistics read again", 60);
        console.IsRunning.ShouldBeTrue(string.Join(" | ", console.Output));
        u.Click(h.In<Button>(console, T("Console.Cancel")));
        await Settled(console, () => true, "the cancel");

        // Switched off: a run shows none.
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Check(T("Console.LiveStatistics"), false);
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        await Run(u, h, console, "SELECT 1 AS one;");
        console.Results.ShouldNotContain(r => r.Title == T("Console.LiveStatistics"));
        await h.Services.Connections.DisconnectAllAsync();
    }
}
