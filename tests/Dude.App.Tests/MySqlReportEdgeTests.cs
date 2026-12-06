using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The MySQL reports and table maintenance tabs for an account that may see little: no sys schema, logs it may not
/// read, scripts it may not run, tables it may not change, and questions cancelled or declined.
/// </summary>
[Collection(MySqlUiCollection.Name)]
public class MySqlReportEdgeTests(MySqlUi my)
{
    private const string Password = "Low-pass1";

    private async Task<string> LowUser(string grant)
    {
        var user = $"lo_{Guid.NewGuid():N}"[..11];
        await my.ExecuteAsync($"CREATE USER '{user}'@'%' IDENTIFIED BY '{Password}'");
        if (grant.Length > 0)
        {
            await my.ExecuteAsync($"GRANT {grant} TO '{user}'@'%'");
        }

        return user;
    }

    [AvaloniaFact]
    [Feature("MONI-0044", "ADMN-0051")]
    public async Task Without_the_sys_schema_only_the_logs_are_offered_and_what_may_not_be_read_or_run_is_reported()
    {
        var user = await LowUser("SELECT ON shop.*");
        try
        {
            using var h = new Harness();
            var reports = new MySqlReportsViewModel(h.Services, my.Add(h, "Low", user, Password));
            reports.EnsureStarted();
            await Until(() => !reports.IsBusy && reports.Reports.Count > 0 && reports.Status is not null, "the reports");
            reports.SysMissing.ShouldBeTrue();
            reports.Reports.ShouldAllBe(r => r.IsLog);

            // The slow log is not this account's to read.
            reports.Report = reports.Reports.Single(r => r.Title == Dude.App.Localization.Loc.Instance["Reports.SlowLog"]);
            await Until(() => !reports.IsBusy && reports.StatusIsError, "the refusal");
            reports.Table.Rows.ShouldBeEmpty();

            // Read again: the same report is shown again.
            var shown = reports.Report;
            await reports.RefreshAsync();
            reports.Report.ShouldBe(shown);
            reports.Status.ShouldNotBeNull().ShouldContain("denied");
            reports.StatusIsError.ShouldBeTrue(); // the reload's own error keeps its flag

            // Exported nowhere when no file is chosen.
            reports.SaveFile = (_, _) => Task.FromResult<string?>(null);
            await reports.ExportCommand.ExecuteAsync(null);

            // An installer: nobody to ask, no file chosen, declined, then refused by the server.
            await reports.InstallSysCommand.ExecuteAsync(null);
            reports.PickFile = _ => Task.FromResult<string?>(null);
            await reports.InstallSysCommand.ExecuteAsync(null);
            var script = Path.Combine(h.Root, "sys.sql");
            await File.WriteAllTextAsync(script, "CREATE DATABASE lo_not_allowed;\n", TestContext.Current.CancellationToken);
            reports.PickFile = _ => Task.FromResult<string?>(script);
            reports.Status = null;
            reports.Confirm = (_, _) => Task.FromResult(false);
            await reports.InstallSysCommand.ExecuteAsync(null);
            reports.Status.ShouldBeNull();
            reports.Confirm = null;
            await reports.InstallSysCommand.ExecuteAsync(null);
            reports.StatusIsError.ShouldBeTrue();
            reports.Status.ShouldNotBeNull().ShouldContain("denied");
        }
        finally
        {
            await my.ExecuteAsync($"DROP USER IF EXISTS '{user}'@'%'");
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0046")]
    public async Task Maintenance_falls_back_to_a_database_there_is_and_reports_what_it_may_not_do()
    {
        await my.ExecuteAsync("CREATE TABLE IF NOT EXISTS shop.maint_edge (id INT PRIMARY KEY)");
        var reader = await LowUser("SELECT ON shop.*");
        var nobody = await LowUser(string.Empty);
        try
        {
            using var h = new Harness();
            var maintenance = new MySqlMaintenanceViewModel(h.Services, my.Add(h, "Reader", reader, Password), null);
            maintenance.EnsureStarted();
            await Until(() => !maintenance.IsBusy && maintenance.Database == "shop" && maintenance.Tables.Any(t => t.Name == "maint_edge"), "the tables");

            // A database that is gone is not kept when the list is read again.
            maintenance.Database = "no_such_database";
            await maintenance.RefreshAsync();
            await Until(() => maintenance.Database == "shop" && maintenance.Tables.Any(t => t.Name == "maint_edge"), "the tables again");

            // Declined, then refused: reading is all this account may do.
            maintenance.Tables.Single(t => t.Name == "maint_edge").IsChecked = true;
            maintenance.Confirm = (_, _) => Task.FromResult(false);
            maintenance.Status = null;
            await maintenance.RunCommand.ExecuteAsync(MaintenanceOperation.Optimize);
            maintenance.Status.ShouldBeNull();
            maintenance.Confirm = null;
            await maintenance.RunCommand.ExecuteAsync(MaintenanceOperation.Optimize);
            maintenance.StatusIsError.ShouldBeTrue();

            // An account that sees only the server's own databases is shown the first of them.
            var bare = new MySqlMaintenanceViewModel(h.Services, h.Services.DataSources.Save(my.Add(h, "Nobody", nobody, Password) with { Database = null }), null);
            bare.EnsureStarted();
            await Until(() => !bare.IsBusy && bare.Databases.Count > 0, "the databases");
            bare.Database.ShouldBe(bare.Databases[0]);
            bare.Databases.ShouldNotContain("shop");
        }
        finally
        {
            await my.ExecuteAsync($"DROP USER IF EXISTS '{reader}'@'%'; DROP USER IF EXISTS '{nobody}'@'%'; DROP TABLE IF EXISTS shop.maint_edge");
        }
    }

    [AvaloniaFact]
    [Feature("MONI-0038", "MONI-0050", "EXPL-0165")]
    public async Task A_reader_gets_no_statement_statistics_and_may_not_analyze_a_table()
    {
        var user = await LowUser("SELECT ON shop.*");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = my.Add(h, "Low", user, Password);

            // A profiled run: the stage profile is the session's own, performance_schema is not this account's to read.
            var console = h.ViewModel.OpenConsole(source);
            u.Click(h.In<Avalonia.Controls.Primitives.ToggleButton>(console, T("Console.Options")));
            u.Click(h.In<Avalonia.Controls.CheckBox>(console, T("Console.QueryStatisticsOption")));
            u.Write(h, console, "SELECT name FROM customers ORDER BY name;");
            u.Click(h.In<Avalonia.Controls.Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Results.Any(r => r.Title == T("Console.Profile")), "the profile");
            console.Results.ShouldNotContain(r => r.Title == T("Console.QueryStatistics"));

            // The table inspector shows the table; analyzing it is refused.
            await u.ExpandSource(h, "Low");
            u.Open("shop");
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("customers"), T("Inspector.Open"));
            var inspector = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MySqlInspectorViewModel>();
            await Until(() => inspector.Tabs.Count > 0 && !inspector.IsBusy, "the table inspector");
            u.Click(u.Find<Avalonia.Controls.Button>(T("Inspector.Analyze")));
            await Until(() => !inspector.IsBusy && inspector.StatusIsError, "the refusal");
            inspector.Status.ShouldNotBeNull().ShouldContain("denied");
        }
        finally
        {
            await my.ExecuteAsync($"DROP USER IF EXISTS '{user}'@'%'");
        }
    }

    [AvaloniaFact]
    [Feature("MONI-0044")]
    public async Task Tables_read_only_the_first_result_and_quote_what_csv_must_quote()
    {
        using var h = new Harness();
        var source = my.Add(h);

        // Nothing to export before a report is shown.
        var reports = new MySqlReportsViewModel(h.Services, source) { SaveFile = (_, _) => throw new InvalidOperationException("not asked") };
        await reports.ExportCommand.ExecuteAsync(null);

        await using var connection = await h.Services.Connections.OpenAsync(source, h.Services.DataSources);
        await my.ExecuteAsync("DROP PROCEDURE IF EXISTS two_sets; CREATE PROCEDURE two_sets() BEGIN SELECT 1 AS first; SELECT 2 AS second; END");
        try
        {
            var table = await MySqlQueries.TableAsync(connection.Session, "CALL two_sets()", TestContext.Current.CancellationToken);
            table.Columns.ShouldBe(["first"]);
            table.Rows.Single().ShouldBe(["1"]);
        }
        finally
        {
            await my.ExecuteAsync("DROP PROCEDURE IF EXISTS two_sets"); // the shared database's objects are counted by other tests
        }

        new TextTable(["a,b", "plain"], [["say \"hi\"", "x"]]).ToCsv().ShouldBe("\"a,b\",plain\r\n\"say \"\"hi\"\"\",x\r\n");
    }
}
