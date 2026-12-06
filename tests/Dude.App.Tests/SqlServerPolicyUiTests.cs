using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Policy-Based Management as a user works with it: a condition on two database properties, a policy on it, the policy
/// evaluated against every database (the run written to the history), the failing database brought in line, the policy
/// evaluated again from the database itself, the facets listed, and the policy and condition dropped.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerPolicyUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string Condition = "dude_safe_database";

    private const string Policy = "dude_safe_policy";

    private static int Column(MsAdminViewModel admin, string name) => admin.Results.Columns.ToList().IndexOf(name);

    private static async Task Query(User u, MsAdminViewModel admin, string column)
    {
        u.Click(u.Find<Button>(T("Design.Run")));
        await Until(() => !admin.IsBusy && admin.Results.Columns.Contains(column), "the results");
        admin.StatusIsError.ShouldBeFalse(admin.Status);
    }

    [AvaloniaFact]
    [Feature("ADMN-0138", "ADMN-0139")]
    public async Task A_policy_is_evaluated_logged_applied_and_evaluated_from_a_database()
    {
        var db = await Server.NewDatabaseAsync("pbm");
        await Server.ExecuteAsync($"ALTER DATABASE [{db}] SET AUTO_CLOSE ON;");
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);

                // A condition: auto close off and the pages checked by checksum.
                await u.Category(admin, "policy-conditions");
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), Condition);
                u.Pick(T("Inspector.Property"), "Database.AutoClose");
                u.Pick(T("Ms.F.Operator"), "EQ");
                u.Fill(T("Ms.F.Value"), "False");
                u.Pick(T("Ms.F.Junction"), "AND");
                u.Pick(T("Ms.F.Property2"), "Database.PageVerify");
                u.Pick(T("Ms.F.Operator2"), "EQ");
                u.Fill(T("Ms.F.Value2"), "CHECKSUM");
                u.Fill(T("DataSource.About"), "Safe database options");
                admin.Task!.Script.ShouldContain("EXEC msdb.dbo.sp_syspolicy_add_condition @name = N'dude_safe_database'");
                admin.Task.Script.ShouldContain("<OpType>AND</OpType>");
                h.Screenshot("mssql-policy-condition");
                await u.RunForm(admin);
                var condition = admin.Objects.Single(o => o.Name == Condition);
                condition["facet"].ShouldBe("Database");

                // A policy on it, checked on demand against every database.
                await u.Category(admin, "policies");
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), Policy);
                u.Pick(T("Design.Field.condition"), Condition);
                await u.RunForm(admin);
                var policy = admin.Objects.Single(o => o.Name == Policy);
                policy["mode"].ShouldBe("ON DEMAND");
                policy["object_set"].ShouldBe(Policy + "_ObjectSet");

                // Evaluated against every database: the new one fails, and the run is in the history.
                u.Select(admin, Policy);
                await u.Act(admin, "Ms.A.Evaluate");
                u.Find<CheckBox>(T("Ms.F.LogHistory")).IsChecked.ShouldBe(true);
                await Query(u, admin, "result");
                var row = admin.Results.Rows.Single(r => r[0] == db);
                row[Column(admin, "result")].ShouldBe("FAIL");
                row[Column(admin, "value")].ShouldContain("AutoClose = 1");
                admin.Results.Rows.Single(r => r[0] == "master")[Column(admin, "result")].ShouldBe("PASS");
                u.Click(u.Find<Button>(T("Common.Close")));

                u.Select(admin, Policy);
                await u.Act(admin, "Agent.History");
                admin.StatusIsError.ShouldBeFalse(admin.Status);
                var logged = admin.Results.Rows.Single(r => r[Column(admin, "target")] == $"SQLSERVER:\\{db}");
                logged[Column(admin, "result")].ShouldBe("FAIL");
                logged[Column(admin, "run")].ShouldBe("FAIL");
                u.Click(u.Find<Button>(T("Common.Close")));

                // One database alone, not written to the history.
                u.Select(admin, Policy);
                await u.Act(admin, "Ms.A.Evaluate");
                u.Pick(T("Ms.F.Target"), "master");
                u.Check(T("Ms.F.LogHistory"), false);
                admin.Task!.Script.ShouldNotContain("sp_syspolicy_log_policy_execution_start");
                await Query(u, admin, "result");
                admin.Results.Rows.ShouldHaveSingleItem()[Column(admin, "result")].ShouldBe("PASS");
                u.Click(u.Find<Button>(T("Common.Close")));

                // The failing database brought in line.
                u.Select(admin, Policy);
                await u.Act(admin, "Ms.A.Apply");
                admin.Task!.Script.ShouldContain($"ALTER DATABASE [{db}] SET AUTO_CLOSE OFF;\nGO\nALTER DATABASE [{db}] SET PAGE_VERIFY CHECKSUM;");
                h.Screenshot("mssql-policy-apply");
                await u.RunForm(admin);
                (await Server.ScalarAsync($"SELECT is_auto_close_on FROM sys.databases WHERE name = '{db}'")).ShouldBe(false);

                // Evaluated from the database itself.
                await u.Category(admin, "databases");
                u.Select(admin, db);
                await u.Act(admin, "Ms.A.EvaluatePolicies");
                u.Pick(T("Ms.Cat.policies"), Policy);
                await Query(u, admin, "result");
                var own = admin.Results.Rows.ShouldHaveSingleItem();
                own[0].ShouldBe(db);
                own[Column(admin, "result")].ShouldBe("PASS");
                u.Click(u.Find<Button>(T("Common.Close")));

                // The facets of the server, the ones DUDE evaluates marked.
                await u.Category(admin, "policies");
                await u.Act(admin, "Ms.A.Facets");
                admin.Results.Rows.Single(r => r[0] == "Database")[1].ShouldBe("DUDE");
                admin.Results.Rows.Count.ShouldBeGreaterThan(50);
                u.Click(u.Find<Button>(T("Common.Close")));

                // The policy and the condition dropped.
                u.Select(admin, Policy);
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.ShouldNotContain(o => o.Name == Policy);
                (await Server.ScalarAsync($"SELECT COUNT(*) FROM msdb.dbo.syspolicy_object_sets WHERE object_set_name = N'{Policy}_ObjectSet'")).ShouldBe(0);
                await u.Category(admin, "policy-conditions");
                u.Select(admin, Condition);
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.ShouldNotContain(o => o.Name == Condition);
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.ExecuteAsync($"""
                IF EXISTS (SELECT 1 FROM msdb.dbo.syspolicy_policies WHERE name = N'{Policy}') EXEC msdb.dbo.sp_syspolicy_delete_policy @name = N'{Policy}';
                IF EXISTS (SELECT 1 FROM msdb.dbo.syspolicy_object_sets WHERE object_set_name = N'{Policy}_ObjectSet') EXEC msdb.dbo.sp_syspolicy_delete_object_set @object_set_name = N'{Policy}_ObjectSet';
                IF EXISTS (SELECT 1 FROM msdb.dbo.syspolicy_conditions WHERE name = N'{Condition}') EXEC msdb.dbo.sp_syspolicy_delete_condition @name = N'{Condition}';
                """);
            await Server.DropDatabaseAsync(db);
        }
    }
}
