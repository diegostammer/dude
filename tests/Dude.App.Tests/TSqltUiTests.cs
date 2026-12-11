using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The tSQLt test runner as a user works with it on a real server: tSQLt downloaded from tsqlt.org and installed into a
/// database, a test class made and a test started in a console, the tests run (all, a class, one) with their failures
/// first or alone, a test opened to change, tSQLt removed, then installed into another database from a release zip.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class TSqltUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string Tests = """
        CREATE PROCEDURE pricing.[test the table starts empty] AS
        BEGIN
          EXEC tSQLt.FakeTable @TableName = N'dbo.price';
          DECLARE @n int = (SELECT COUNT(*) FROM dbo.price);
          EXEC tSQLt.AssertEquals @Expected = 0, @Actual = @n;
        END
        GO
        CREATE PROCEDURE pricing.[test two is three] AS EXEC tSQLt.AssertEquals @Expected = 2, @Actual = 3;
        GO
        CREATE PROCEDURE pricing.[test divides by zero] AS SELECT 1 / 0;
        """;

    private static async Task Ran(TSqltViewModel tool, int total, int passed, int failed, int errors)
    {
        await Until(() => !tool.IsBusy, "the run"); // busy from the click on
        tool.Status.ShouldBe(Format("TSqlt.Summary", total, passed, failed, errors));
        tool.StatusIsError.ShouldBe(passed < total);
    }

    [AvaloniaFact]
    [Feature("DBUG-0011")]
    public async Task tSQLt_is_installed_tests_are_written_and_run_and_it_is_removed()
    {
        var db = await Server.NewDatabaseAsync("tq", "CREATE TABLE dbo.price (id int PRIMARY KEY, amount decimal(9, 2))");
        var other = await Server.NewDatabaseAsync("tr");
        try
        {
            var (h, u, dialogs) = Open(db);
            using (h)
            {
                var tool = await OpenTool<TSqltViewModel>(h, u, "TSqlt.Menu");
                tool.Title.ShouldStartWith(Format("TSqlt.Title", "Ms"));
                tool.Database.ShouldBe(db);
                tool.VersionText.ShouldBe(T("TSqlt.NotInstalled"));
                u.Find<Button>(T("TSqlt.Uninstall")).IsEffectivelyEnabled.ShouldBeFalse();

                // Downloaded from tsqlt.org and installed, once the user agrees.
                u.Click(u.Find<Button>(T("TSqlt.Install")));
                h.ViewModel.Confirm.Message.ShouldBe(Format("TSqlt.InstallConfirm", db));
                await Yes(h, u);
                await Until(() => !tool.IsBusy && tool.Status is not null && (tool.IsInstalled || tool.StatusIsError), "the install", 300);
                tool.Status.ShouldBe(Format("TSqlt.Installed", db));
                tool.VersionText.ShouldBe(Format("TSqlt.Version", tool.Version!));
                u.Find<Button>(T("TSqlt.Install")).IsEffectivelyEnabled.ShouldBeFalse();

                // A test class, and a new test of it to write in a console.
                u.Click(u.Find<Button>(T("TSqlt.NewClass")));
                await u.AnswerPrompt(h, "pricing");
                await Done(tool, Format("TSqlt.ClassCreated", "pricing"));
                tool.Classes.ShouldBe(["pricing"]);
                tool.SelectedClass.ShouldBe("pricing");
                u.Click(u.Find<Button>(T("TSqlt.NewTest")));
                await u.AnswerPrompt(h, "test it works");
                var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
                console.Text.ShouldStartWith($"USE [{db}];\nGO\nCREATE PROCEDURE [pricing].[test it works]");
                u.Click(u.TabHeader(h, tool));
                Harness.Pump();

                // Tests written elsewhere show on refresh.
                await Server.ExecuteAsync(Tests, db);
                await RefreshUntil(u, tool, () => tool.Tests.Count == 3, "the tests");

                // Every test: the failures first, or alone.
                u.Click(u.Find<Button>(T("TSqlt.RunAll")));
                await Ran(tool, 3, 1, 1, 1);
                tool.Results.Rows.Select(r => r[2]).Take(2).ShouldBe(["Error", "Failure"], ignoreOrder: true);
                tool.Results.Rows[2][2].ShouldBe("Success"); // failures first
                tool.Results.Rows.Single(r => r[1] == "test two is three")[3].ShouldContain("Expected: <2> but was: <3>");
                u.ClickCell(u.Find<DataGrid>(T("TSqlt.Results")), 1, T("TSqlt.Result"));
                u.Click(u.Find<CheckBox>(T("TSqlt.FailuresOnly")));
                tool.Results.Rows.Count.ShouldBe(2);
                h.Screenshot("sqlserver-tsqlt");
                u.Click(u.Find<CheckBox>(T("TSqlt.FailuresOnly")));
                tool.Results.Rows.Count.ShouldBe(3);

                // A class, then one test.
                ClickItem(u, T("TSqlt.Classes"), "pricing");
                u.Click(u.Find<Button>(T("TSqlt.RunClass")));
                await Ran(tool, 3, 1, 1, 1);
                var grid = u.Find<DataGrid>(T("TSqlt.Tests"));
                u.ClickCell(grid, tool.Tests.IndexOf(new TSqltTest("pricing", "test the table starts empty")), T("TSqlt.Test"));
                u.Click(u.Find<Button>(T("TSqlt.RunTest")));
                await Ran(tool, 1, 1, 0, 0);

                // A test opened to change.
                u.ClickCell(grid, tool.Tests.IndexOf(new TSqltTest("pricing", "test two is three")), T("TSqlt.Test"));
                u.Click(u.Find<Button>(T("TSqlt.EditTest")));
                await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel c && c != console, "the test's code");
                var code = ((QueryConsoleViewModel)h.ViewModel.Factory.ActiveDocument!).Text;
                code.ShouldStartWith($"USE [{db}];\nGO\n");
                code.ShouldContain("CREATE OR ALTER PROCEDURE pricing.[test two is three] AS EXEC tSQLt.AssertEquals @Expected = 2, @Actual = 3;");
                u.Click(u.TabHeader(h, tool));
                Harness.Pump();

                // With no console host the code is read and opens nowhere.
                var consoles = tool.OpenConsole;
                tool.OpenConsole = null;
                var before = h.ViewModel.Factory.ActiveDocument;
                await tool.EditTestCommand.ExecuteAsync(null);
                h.ViewModel.Factory.ActiveDocument.ShouldBe(before);
                tool.OpenConsole = consoles;

                // Removed: the test classes stay.
                u.Click(u.Find<Button>(T("TSqlt.Uninstall")));
                h.ViewModel.Confirm.Message.ShouldBe(Format("TSqlt.UninstallConfirm", db));
                await Yes(h, u);
                await Done(tool, Format("TSqlt.Uninstalled", db));
                (tool.IsInstalled, tool.Tests.Count, tool.Results.Rows.Count).ShouldBe((false, 0, 0));
                (await Scalar("SELECT COUNT(*) FROM sys.schemas WHERE name = N'pricing'", db)).ShouldBe(1);

                // Another database, installed from a release zip.
                var zip = Path.Combine(h.Root, "tSQLt.zip");
                using (var http = new HttpClient())
                {
                    await File.WriteAllBytesAsync(zip, await http.GetByteArrayAsync(TSqlt.DownloadUri, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
                }

                u.PickScrolling(T("Agent.Database"), other);
                await Until(() => !tool.IsBusy && tool.Status == Format("TSqlt.Loaded", 0), "the other database");
                dialogs.Files.Enqueue([zip]);
                u.Click(u.Find<Button>(T("TSqlt.InstallFromFile")));
                await Yes(h, u);
                await Until(() => !tool.IsBusy && tool.Status is not null && (tool.IsInstalled || tool.StatusIsError), "the install from the zip", 300);
                tool.Status.ShouldBe(Format("TSqlt.Installed", other));
                (await Scalar(TSqlt.VersionQuery, other)).ShouldBe(tool.Version);


                // Removed again without the question (no one to ask).
                tool.Confirm = null;
                u.Click(u.Find<Button>(T("TSqlt.Uninstall")));
                await Done(tool, Format("TSqlt.Uninstalled", other));
            }
        }
        finally
        {
            await Server.DropDatabaseAsync(db);
            await Server.DropDatabaseAsync(other);
        }
    }
}
