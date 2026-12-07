using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The assessment as a user runs it on a real server, opened like PostgreSQL's health checks: the best-practice checks find a database's risky options and
/// missing backups; the vulnerability checks find sa, a login without the password policy, sysadmin members, guest
/// access, TRUSTWORTHY and an orphaned user; the findings are approved as a baseline, so a later run shows only what is
/// new (another login without the policy); all databases are checked; the report is saved; and the baseline is cleared.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerAssessmentUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string Login = "dude_nopolicy";

    private const string Orphan = "dude_orphan";

    private static AssessmentRow Row(AssessmentViewModel tool, string rule, string target) =>
        tool.Findings.Single(r => r.Check == T("Assess.Rule." + rule) && r.Object == target);

    private static async Task Ran(AssessmentViewModel tool, int rules, int failed, int approved) =>
        await Done(tool, Format("Assess.Summary", rules, failed, approved));

    /// <summary>Runs the checks again, as the health checks' Refresh does.</summary>
    private static async Task Refresh(User u, AssessmentViewModel tool)
    {
        u.Click(u.Find<Button>(T("Monitor.Refresh")));
        await Until(() => !tool.IsBusy, "the checks");
        tool.StatusIsError.ShouldBeFalse(tool.Status);
    }

    [AvaloniaFact]
    [Feature("ADMN-0005", "ADMN-0111")]
    public async Task Best_practices_and_vulnerabilities_are_assessed_against_a_baseline()
    {
        var db = await Server.NewDatabaseAsync("asm", $"""
            ALTER DATABASE CURRENT SET AUTO_CLOSE ON;
            ALTER DATABASE CURRENT SET AUTO_SHRINK ON;
            ALTER DATABASE CURRENT SET PAGE_VERIFY TORN_PAGE_DETECTION;
            GRANT CONNECT TO guest;
            """);
        await Server.ExecuteAsync($"""
            ALTER DATABASE [{db}] SET TRUSTWORTHY ON;
            CREATE LOGIN {Login} WITH PASSWORD = N'short', CHECK_POLICY = OFF;
            CREATE LOGIN {Orphan} WITH PASSWORD = N'Orphan_Pass123!';
            """);
        await Server.ExecuteAsync($"CREATE USER {Orphan} FOR LOGIN {Orphan};", db);
        await Server.ExecuteAsync($"DROP LOGIN {Orphan};");
        try
        {
            var (h, u, dialogs) = Open(db);
            using (h)
            {
                // The health checks' entry, as on PostgreSQL: the best practices run in the data source's database.
                u.ChooseFromSubmenu(u.TreeRow("Ms"), T("Explorer.AdminMenu"), T("Explorer.HealthChecks"));
                var tool = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<AssessmentViewModel>();
                await Loaded(tool);
                tool.Title.ShouldStartWith(Format("Assess.Title", "Ms"));
                tool.Database.ShouldBe(db);
                var practices = SqlAssessment.Of(security: false).Count;
                Row(tool, "AutoClose", db).Severity.ShouldBe(T("Assess.Severity.Medium"));
                Row(tool, "AutoShrink", db).Status.ShouldBe(T("Assess.Failed"));
                Row(tool, "PageVerify", db).Detail.ShouldBe("TORN_PAGE_DETECTION");
                Row(tool, "NoBackup", db).Recommendation.ShouldBe(T("Assess.Fix.NoBackup"));
                Row(tool, "MaxMemory", "max server memory (MB)").Severity.ShouldBe(T("Assess.Severity.Low"));
                tool.Summary.ShouldBe(Format("Assess.Summary", practices, tool.Findings.Count, 0));
                tool.Status.ShouldBe(tool.Summary);
                h.Screenshot("mssql-assessment-practices");

                // In master: its options are fine and it has no AUTO_CLOSE finding.
                u.Pick(T("Agent.Database"), "master");
                await Refresh(u, tool);
                tool.Findings.ShouldNotContain(r => r.Object == db);

                // No database picked: master is checked.
                tool.Database = null;
                await Refresh(u, tool);
                tool.Findings.ShouldNotContain(r => r.Object == db);
                u.Pick(T("Agent.Database"), db);

                // Vulnerabilities: sa, the login without the policy, sysadmin's members, guest, TRUSTWORTHY, the orphan.
                u.Pick(T("Assess.Kind"), T("Assess.Kind.Security"));
                await Refresh(u, tool);
                var security = SqlAssessment.Of(security: true).Count;
                Row(tool, "SaEnabled", "sa").Severity.ShouldBe(T("Assess.Severity.High"));
                Row(tool, "LoginPolicy", Login).Detail.ShouldBe("CHECK_POLICY = OFF");
                Row(tool, "Sysadmins", "sa").Severity.ShouldBe(T("Assess.Severity.Information"));
                Row(tool, "GuestAccess", db).Detail.ShouldBe("guest");
                Row(tool, "Trustworthy", db).Status.ShouldBe(T("Assess.Failed"));
                Row(tool, "OrphanUsers", $"{db}.{Orphan}");
                tool.Findings.ShouldNotContain(r => r.Check == T("Assess.Rule.XpCmdShell"));
                var found = tool.Findings.Count;

                // A finding picked in the grid, to read its recommendation.
                var grid = u.Find<DataGrid>(T("Health.Findings"));
                var trustworthy = Row(tool, "Trustworthy", db);
                u.ClickCell(grid, tool.Findings.IndexOf(trustworthy), T("Health.Check"));
                grid.SelectedItem.ShouldBe(trustworthy);
                trustworthy.Recommendation.ShouldBe(T("Assess.Fix.Trustworthy"));

                // The findings approved: a run shows them approved, then another login without the policy is the one new finding.
                u.Click(u.Find<Button>(T("Assess.Approve")));
                File.ReadAllText(tool.BaselineFile).ShouldContain($"Trustworthy|{db}|TRUSTWORTHY ON");
                tool.Summary.ShouldBe(Format("Assess.Summary", security, 0, found));
                await Server.ExecuteAsync($"CREATE LOGIN {Login}2 WITH PASSWORD = N'short', CHECK_POLICY = OFF;");
                await Refresh(u, tool);
                await Ran(tool, security, 1, found);
                Row(tool, "LoginPolicy", Login + "2").Status.ShouldBe(T("Assess.Failed"));
                Row(tool, "LoginPolicy", Login).Status.ShouldBe(T("Assess.Approved"));
                Row(tool, "SaEnabled", "sa").Status.ShouldBe(T("Assess.Approved"));
                h.Screenshot("mssql-assessment-baseline");

                // Every database: master and the test's database are checked.
                u.Check(T("Assess.AllDatabases"));
                await Refresh(u, tool);
                Row(tool, "Trustworthy", db).Status.ShouldBe(T("Assess.Approved"));

                // The report, then the baseline cleared: everything fails again.
                var report = Path.Combine(h.Root, "assessment.txt");
                dialogs.SaveAs.Enqueue(report);
                u.Click(u.Find<Button>(T("Assess.SaveReport")));
                await Until(() => File.Exists(report), "the report");
                var text = await File.ReadAllTextAsync(report);
                text.ShouldStartWith($"{T("Assess.Kind.Security")} · Ms");
                text.ShouldContain($"{T("Health.Check")}\t{T("Health.Object")}\t{T("Health.Detail")}\t{T("Agent.Severity")}\t{T("Agent.Status")}\t{T("Assess.Recommendation")}");
                text.ShouldContain($"{T("Assess.Rule.LoginPolicy")}\t{Login}2\tCHECK_POLICY = OFF\t{T("Assess.Severity.Medium")}\t{T("Assess.Failed")}");
                u.Click(u.Find<Button>(T("Assess.ClearBaseline")));
                File.Exists(tool.BaselineFile).ShouldBeFalse();
                tool.Findings.ShouldAllBe(r => r.Status == T("Assess.Failed"));

                // The SQL Server tools' menu brings the same tab back.
                (await OpenTool<AssessmentViewModel>(h, u, "Assess.Menu")).Id.ShouldBe(tool.Id);
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
            await Server.ExecuteAsync($"IF SUSER_ID(N'{Login}') IS NOT NULL DROP LOGIN {Login}; IF SUSER_ID(N'{Login}2') IS NOT NULL DROP LOGIN {Login}2;");
            await Server.DropDatabaseAsync(db);
        }
    }
}
