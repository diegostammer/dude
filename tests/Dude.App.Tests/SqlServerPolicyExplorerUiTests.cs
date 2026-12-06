using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Policy-Based Management from the explorer, as a user works with it: Management › Policy Management under a SQL Server
/// data source, conditions and policies made, changed (a policy put on a schedule and enabled), evaluated, applied and
/// dropped from their rows; the policy health marks on the data source, the failing database and the policy; and the
/// policies of one server evaluated on every server of a folder or of a Central Management Server group, with a line
/// per server.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerPolicyExplorerUiTests(SqlServerUi ms)
{
    private static void ViewOption(User u, string item)
    {
        u.Click(u.Find<MenuItem>(T("Explorer.ViewOptions")));
        u.Click(u.Find<MenuItem>(item));
        Harness.Pump();
    }

    /// <summary>Chooses a Policy Management entry from a tree row's menu and waits for the form or the rows it opens in the administration tab.</summary>
    private static async Task<MsAdminViewModel> FromRow(User u, Harness h, string row, string item)
    {
        var open = h.ViewModel.Factory.OpenDocuments.OfType<MsAdminViewModel>().FirstOrDefault();
        var (task, results) = (open?.Task, open?.Results);
        u.ChooseFromMenu(u.TreeRow(row), T(item));
        await Until(() => h.ViewModel.Factory.ActiveDocument is MsAdminViewModel { Major: > 0, IsBusy: false } a
            && ((a.Task is not null && a.Task != task) || (a.HasResults && a.Results != results)), item);
        return (MsAdminViewModel)h.ViewModel.Factory.ActiveDocument!;
    }

    /// <summary>Drops a policy or condition from its tree row, answering yes to the statement shown.</summary>
    private static async Task DropFromRow(User u, Harness h, string row)
    {
        var admin = h.ViewModel.Factory.OpenDocuments.OfType<MsAdminViewModel>().Single();
        var before = admin.Completed;
        u.ChooseFromMenu(u.TreeRow(row), T("Design.Action.drop"));
        await Until(() => u.TryFind<Button>("ConfirmYes") is not null, "the question");
        await u.Confirm(admin, before);
        admin.Objects.ShouldNotContain(o => o.Name == row);
    }

    /// <summary>Runs the evaluation form and waits for its rows (target, value, result).</summary>
    private static async Task Evaluate(User u, MsAdminViewModel admin)
    {
        var before = admin.Results;
        u.Click(u.Find<Button>(T("Design.Run")));
        await Until(() => !admin.IsBusy && ((admin.Results != before && admin.Results.Columns.Contains("value")) || admin.StatusIsError), "the evaluation");
        admin.StatusIsError.ShouldBeFalse(admin.Status);
    }

    private static async Task Reload(User u, Harness h)
    {
        u.ChooseFromMenu(u.TreeRow(T("Explorer.PolicyManagement")), T("Explorer.ReloadPolicies"));
        await Until(() => h.Nodes().OfType<PolicyManagementNode>().Single() is { IsLoaded: true, IsLoading: false }, "Policy Management");
    }

    private async Task DropAsync(string policy, string condition) => await ms.SqlAsync($"""
        IF EXISTS (SELECT 1 FROM msdb.dbo.syspolicy_policies WHERE name = N'{policy}')
          EXEC msdb.dbo.sp_syspolicy_update_policy @name = N'{policy}', @execution_mode = 0, @schedule_uid = '00000000-0000-0000-0000-000000000000', @is_enabled = 0;
        IF EXISTS (SELECT 1 FROM msdb.dbo.syspolicy_policies WHERE name = N'{policy}') EXEC msdb.dbo.sp_syspolicy_delete_policy @name = N'{policy}';
        IF EXISTS (SELECT 1 FROM msdb.dbo.syspolicy_object_sets WHERE object_set_name = N'{policy}_ObjectSet') EXEC msdb.dbo.sp_syspolicy_delete_object_set @object_set_name = N'{policy}_ObjectSet';
        IF EXISTS (SELECT 1 FROM msdb.dbo.syspolicy_conditions WHERE name = N'{condition}') EXEC msdb.dbo.sp_syspolicy_delete_condition @name = N'{condition}';
        WHILE EXISTS (SELECT 1 FROM msdb.dbo.sysschedules WHERE name = N'{policy}_Schedule')
          BEGIN DECLARE @id int = (SELECT TOP (1) schedule_id FROM msdb.dbo.sysschedules WHERE name = N'{policy}_Schedule'); EXEC msdb.dbo.sp_delete_schedule @schedule_id = @id, @force_delete = 1; END;
        """, "msdb");

    [AvaloniaFact]
    [Feature("EXPL-0208")]
    public async Task Policies_are_made_changed_evaluated_applied_and_dropped_from_the_explorer_with_health_marks()
    {
        const string condition = "dude_tree_condition";
        const string policy = "dude_tree_policy";
        var db = await ms.NewDatabaseAsync("pbmtree");
        var other = await ms.NewDatabaseAsync("pbmother");
        await ms.SqlAsync($"ALTER DATABASE [{db}] SET AUTO_CLOSE ON; ALTER DATABASE [{other}] SET AUTO_CLOSE ON;", "master");
        await FailingLoginPolicyAsync();
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, "Ms", "master");
            await u.ExpandSource(h, "Ms");
            u.Open(T("Explorer.Management"));
            u.Open(T("Explorer.PolicyManagement"));
            var management = h.Nodes().OfType<PolicyManagementNode>().Single();
            await Until(() => management.IsLoaded && !management.IsLoading, "Policy Management");
            u.Open(T("Ms.A.Facets"));
            u.Open("Database");
            u.TreeRow("AutoClose").ShouldNotBeNull();
            h.Screenshot("mssql-policy-explorer");

            // A condition, from the folder's menu: the administration tab opens on a new one.
            var admin = await FromRow(u, h, T("Explorer.PolicyManagement"), "Explorer.NewCondition");
            admin.Category.Key.ShouldBe("policy-conditions");
            u.Fill(T("DataSource.Name"), condition);
            u.Pick(T("Inspector.Property"), "Database.AutoClose");
            u.Pick(T("Ms.F.Operator"), "EQ");
            u.Fill(T("Ms.F.Value"), "True");
            u.Pick(T("Ms.F.Junction"), "AND");
            u.Pick(T("Ms.F.Property2"), "Database.PageVerify");
            u.Fill(T("Ms.F.Value2"), "CHECKSUM");
            await u.RunForm(admin);

            // A policy on it, from the conditions folder.
            await Reload(u, h);
            u.Open(T("Ms.Cat.policy-conditions"));
            u.TreeRow(condition).ShouldNotBeNull();
            admin = await FromRow(u, h, T("Ms.Cat.policy-conditions"), "Explorer.NewPolicy");
            admin.Category.Key.ShouldBe("policies");
            u.Fill(T("DataSource.Name"), policy);
            u.Pick(T("Design.Field.condition"), condition);
            await u.RunForm(admin);

            // The condition changed from its row: its comparison filled in, the value set right.
            u.ChooseFromMenu(u.TreeRow(T("Ms.Cat.policies")), T("Explorer.ReloadPolicies"));
            await Until(() => management.IsLoaded && !management.IsLoading && h.Nodes().OfType<PolicyNode>().Any(p => p.Name == policy), "Policy Management again");
            u.Open(T("Ms.Cat.policy-conditions"));
            admin = await FromRow(u, h, condition, "Ms.A.EditSubplan");
            u.Find<ComboBox>(T("Inspector.Property")).SelectedItem.ShouldBe("Database.AutoClose");
            u.TextOf(T("Ms.F.Value")).ShouldBe("True");
            u.Find<ComboBox>(T("Ms.F.Junction")).SelectedItem.ShouldBe("AND");
            u.Find<ComboBox>(T("Ms.F.Property2")).SelectedItem.ShouldBe("Database.PageVerify");
            u.TextOf(T("Ms.F.Value2")).ShouldBe("CHECKSUM");
            u.Fill(T("Ms.F.Value"), "False");
            u.Fill(T("DataSource.About"), "Auto close stays off");
            admin.Task!.Script.ShouldContain($"EXEC msdb.dbo.sp_syspolicy_update_condition @name = N'{condition}'");
            await u.RunForm(admin);

            // The policy put on a schedule of its own and enabled: the server keeps its failures as the health state.
            u.Open(T("Ms.Cat.policies"));
            admin = await FromRow(u, h, policy, "Ms.A.EditSubplan");
            u.Pick(T("Ms.F.EvaluationMode"), "ON SCHEDULE");
            u.Find<ComboBox>(T("Ms.F.Schedule")).SelectedItem.ShouldBe("NEW DAILY");
            u.Find<CheckBox>(T("Agent.Enabled")).IsChecked.ShouldBe(true);
            admin.Task!.Script.ShouldContain("@execution_mode = 4, @schedule_uid = @schedule, @is_enabled = 1");
            h.Screenshot("mssql-policy-schedule");
            await u.RunForm(admin);
            (await ms.ScalarAsync($"SELECT is_enabled FROM msdb.dbo.syspolicy_policies WHERE name = N'{policy}'", "msdb")).ShouldBe(true);

            // Evaluated from its row and written to the history: the database with auto close fails.
            admin = await FromRow(u, h, policy, "Ms.A.Evaluate");
            await Evaluate(u, admin);
            admin.Results.Rows.Single(r => r[0] == db)[2].ShouldBe("FAIL");

            // The health marks: the data source, the failing database and the policy.
            ViewOption(u, T("Explorer.ShowPolicyHealth"));
            h.Services.Settings.Current.Explorer.ShowPolicyHealth.ShouldBeTrue();
            var source = h.SourceNode("Ms");
            await Until(() => source.HealthIssue is not null && !source.IsLoading, "the health state");
            source.HealthIssue.ShouldNotBeNull().ShouldContain($"{policy}: {db}");
            source.HealthIssue.ShouldContain($"{policy}: {other}");
            source.HealthIssue.ShouldContain($"{LoginPolicy}: dude_pbm_lax");
            h.Nodes().OfType<DatabaseNode>().Single(d => d.Label == other).HealthIssue.ShouldNotBeNull().ShouldNotContain(db);
            h.Nodes().OfType<DatabaseNode>().Single(d => d.Label == db).HealthIssue.ShouldNotBeNull().ShouldContain(policy);
            h.Nodes().OfType<DatabaseNode>().Single(d => d.Label == "master").HealthIssue.ShouldBeNull();
            u.Open(T("Explorer.Management"));
            u.Open(T("Explorer.PolicyManagement"));
            await Until(() => h.Nodes().OfType<PolicyNode>().Any(p => p.Name == policy), "the policies");
            u.Open(T("Ms.Cat.policies"));
            h.Nodes().OfType<PolicyNode>().Single(p => p.Name == policy).HealthIssue.ShouldNotBeNull();
            u.Find<Control>(T("Explorer.PolicyCritical")).ShouldNotBeNull();
            h.Screenshot("mssql-policy-health");

            // Applied from its row: the database is brought in line; the history lists the run.
            admin = await FromRow(u, h, policy, "Ms.A.Apply");
            admin.Task!.Script.ShouldContain($"ALTER DATABASE [{db}] SET AUTO_CLOSE OFF;");
            await u.RunForm(admin);
            admin = await FromRow(u, h, policy, "Agent.History");
            admin.Results.Rows.ShouldContain(r => r.Contains($"SQLSERVER:\\{db}"));

            // Evaluated again: nothing fails, and its marks go (the login policy's stay on the data source).
            admin = await FromRow(u, h, policy, "Ms.A.Evaluate");
            await Evaluate(u, admin);
            admin.Results.Rows.ShouldAllBe(r => r[2] == "PASS");
            (await ms.ScalarAsync($"SELECT COUNT(*) FROM msdb.dbo.syspolicy_system_health_state h JOIN msdb.dbo.syspolicy_policies p ON p.policy_id = h.policy_id WHERE p.name = N'{policy}'", "msdb")).ShouldBe(0);
            u.ChooseFromMenu(u.TreeRow("Ms"), T("Explorer.Refresh"));
            await Until(() => !source.IsLoading && source.HealthIssue is { } issue && !issue.Contains(policy + ":", StringComparison.Ordinal), "the health state, without the policy");
            h.Nodes().OfType<DatabaseNode>().Single(d => d.Label == db).HealthIssue.ShouldBeNull();

            // Back on demand (disabled), then dropped with its condition.
            u.Open(T("Explorer.Management"));
            u.Open(T("Explorer.PolicyManagement"));
            await Until(() => h.Nodes().OfType<PolicyNode>().Any(p => p.Name == policy), "the policies");
            u.Open(T("Ms.Cat.policies"));
            admin = await FromRow(u, h, policy, "Ms.A.EditSubplan");
            u.Pick(T("Ms.F.EvaluationMode"), "ON DEMAND");
            u.TryFind<CheckBox>(T("Agent.Enabled")).ShouldBeNull();
            admin.Task!.Script.ShouldContain("@execution_mode = 0, @schedule_uid = '00000000-0000-0000-0000-000000000000', @is_enabled = 0");
            await u.RunForm(admin);
            await DropFromRow(u, h, policy);
            u.Open(T("Ms.Cat.policy-conditions"));
            await DropFromRow(u, h, condition);
            admin.Category.Key.ShouldBe("policy-conditions");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await DropAsync(policy, condition);
            await DropAsync(LoginPolicy, LoginCondition);
            await ms.SqlAsync("IF SUSER_ID(N'dude_pbm_lax') IS NOT NULL DROP LOGIN [dude_pbm_lax];", "master");
            await ms.DropDatabaseAsync(db);
            await ms.DropDatabaseAsync(other);
        }
    }

    private const string LoginPolicy = "dude_tree_logins";

    private const string LoginCondition = "dude_tree_strict_logins";

    /// <summary>An enabled policy on logins (password policy enforced) that a lax login failed at its last run.</summary>
    private async Task FailingLoginPolicyAsync()
    {
        var login = PolicyManagement.Facet("Login")!;
        var strict = new PolicyComparison("PasswordPolicyEnforced", "EQ", "True");
        await ms.SqlAsync("IF SUSER_ID(N'dude_pbm_lax') IS NULL CREATE LOGIN [dude_pbm_lax] WITH PASSWORD = N'Lax-pass-2026!', CHECK_POLICY = OFF;", "master");
        await ms.SqlAsync(PolicyManagement.AddCondition(LoginCondition, login, strict, string.Empty), "msdb");
        await ms.SqlAsync(PolicyManagement.AddPolicy(LoginPolicy, LoginCondition, login, string.Empty, string.Empty), "msdb");
        await ms.SqlAsync(PolicyManagement.UpdatePolicy(LoginPolicy, LoginCondition, string.Empty, string.Empty, PolicyManagement.OnSchedule, PolicyManagement.NewSchedule, enabled: true).Single(), "msdb");
        var id = Convert.ToInt32(await ms.ScalarAsync($"SELECT policy_id FROM msdb.dbo.syspolicy_policies WHERE name = N'{LoginPolicy}'", "msdb"), CultureInfo.InvariantCulture);
        await ms.SqlAsync(PolicyManagement.LoggedEvaluation(PolicyManagement.Evaluation(login, strict)!, id, fullRun: true, login.Level), "master");
    }

    /// <summary>A condition on databases, as the server keeps it (its expression XML).</summary>
    private Task AddConditionAsync(string name, string expression) => ms.SqlAsync($"""
        DECLARE @id int;
        EXEC msdb.dbo.sp_syspolicy_add_condition @name = N'{name}', @description = N'', @facet = N'Database', @expression = N'{expression}',
          @is_name_condition = 0, @obj_name = N'', @condition_id = @id OUTPUT;
        """, "msdb");

    /// <summary>A comparison DUDE does not read: a function of the server's own (the length of a text).</summary>
    private const string Opaque = "<Operator><TypeClass>Bool</TypeClass><OpType>EQ</OpType><Count>2</Count><Attribute><TypeClass>Numeric</TypeClass><Name>Size</Name></Attribute><Function><TypeClass>Numeric</TypeClass><FunctionType>Len</FunctionType><ReturnType>Numeric</ReturnType><Count>1</Count><Constant><TypeClass>String</TypeClass><ObjType>System.String</ObjType><Value>x</Value></Constant></Function></Operator>";

    [AvaloniaFact]
    [Feature("EXPL-0208")]
    public async Task Conditions_the_form_cannot_hold_and_a_health_state_dude_may_not_read_are_left_alone()
    {
        var database = PolicyManagement.Facet("Database")!;
        PolicyCondition Is(string property, string value) => new PolicyComparison(property, "EQ", value);
        var shapes = new Dictionary<string, string>
        {
            ["dude_tree_opaque"] = Opaque,
            ["dude_tree_plain"] = PolicyManagement.Expression(database, Is("AutoClose", "False")),
            ["dude_tree_nested_right"] = PolicyManagement.Expression(database, new PolicyJunction("AND", Is("AutoClose", "False"), new PolicyJunction("OR", Is("AutoShrink", "False"), Is("ReadOnly", "True")))),
            ["dude_tree_nested_left"] = PolicyManagement.Expression(database, new PolicyJunction("OR", new PolicyJunction("AND", Is("AutoClose", "False"), Is("AutoShrink", "False")), Is("ReadOnly", "True"))),
        };
        foreach (var (name, expression) in shapes)
        {
            await AddConditionAsync(name, expression);
        }

        await ms.SqlAsync("""
            IF SUSER_ID(N'dude_pbm_reader') IS NULL CREATE LOGIN [dude_pbm_reader] WITH PASSWORD = N'Reader-pass-2026!', CHECK_POLICY = OFF;
            USE msdb;
            IF USER_ID(N'dude_pbm_reader') IS NULL CREATE USER [dude_pbm_reader] FOR LOGIN [dude_pbm_reader];
            DENY SELECT ON dbo.syspolicy_system_health_state TO [dude_pbm_reader];
            """, "master");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, "Ms", "master");
            await u.ExpandSource(h, "Ms");
            u.Open(T("Explorer.Management"));
            u.Open(T("Explorer.PolicyManagement"));
            await Until(() => h.Nodes().OfType<PolicyNode>().Any(p => p.Name == "dude_tree_opaque"), "the conditions");
            u.Open(T("Ms.Cat.policy-conditions"));
            foreach (var name in shapes.Keys.Where(n => n != "dude_tree_plain"))
            {
                var admin = await FromRow(u, h, name, "Ms.A.EditSubplan");
                admin.Task!.Hint.ShouldBe(T("Ms.H.NotEvaluated"), name);
                admin.Task.Fields.ShouldBeEmpty();
            }

            // One comparison: the form holds it, without a second one.
            await FromRow(u, h, "dude_tree_plain", "Ms.A.EditSubplan");
            u.Find<ComboBox>(T("Inspector.Property")).SelectedItem.ShouldBe("Database.AutoClose");
            u.Find<ComboBox>(T("Ms.F.Junction")).SelectedItem.ShouldBe(string.Empty);
            u.TryFind<ComboBox>(T("Ms.F.Property2")).ShouldBeNull();

            // A login that may not read the health state: no marks, and the tree loads all the same.
            var reader = h.Services.DataSources.Save(ms.Add(h, "Reader", "master") with { User = "dude_pbm_reader" });
            h.Services.Secrets.Set(reader.SecretKey, "Reader-pass-2026!");
            ViewOption(u, T("Explorer.ShowPolicyHealth"));
            var node = await u.ExpandSource(h, "Reader");
            node.PolicyHealth.ShouldBeEmpty();
            node.HealthIssue.ShouldBeNull();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            foreach (var name in shapes.Keys)
            {
                await DropAsync("dude_tree_none", name);
            }

            await ms.SqlAsync("""
                USE msdb;
                IF USER_ID(N'dude_pbm_reader') IS NOT NULL DROP USER [dude_pbm_reader];
                USE master;
                IF SUSER_ID(N'dude_pbm_reader') IS NOT NULL DROP LOGIN [dude_pbm_reader];
                """, "master");
        }
    }

    [AvaloniaFact]
    [Feature("EXEC-0149")]
    public async Task Policies_are_evaluated_on_every_server_of_a_folder_and_of_a_central_server_group()
    {
        const string condition = "dude_group_condition";
        const string policy = "dude_group_policy";
        var db = await ms.NewDatabaseAsync("pbmgroup");
        await ms.SqlAsync($"ALTER DATABASE [{db}] SET AUTO_CLOSE ON;", "master");
        var team = "Pbm" + Guid.NewGuid().ToString("N")[..6];
        var address = $"{ms.Host},{ms.Port.ToString(CultureInfo.InvariantCulture)}";
        var expression = "<Operator><TypeClass>Bool</TypeClass><OpType>EQ</OpType><Count>2</Count><Attribute><TypeClass>Bool</TypeClass><Name>AutoClose</Name></Attribute><Function><TypeClass>Bool</TypeClass><FunctionType>False</FunctionType><ReturnType>Bool</ReturnType><Count>0</Count></Function></Operator>";
        await ms.SqlAsync($"""
            DECLARE @condition int, @set int, @target int, @level int, @policy int, @team int, @id int;
            EXEC msdb.dbo.sp_syspolicy_add_condition @name = N'{condition}', @description = N'', @facet = N'Database', @expression = N'{expression}', @is_name_condition = 0, @obj_name = N'', @condition_id = @condition OUTPUT;
            EXEC msdb.dbo.sp_syspolicy_add_object_set @object_set_name = N'{policy}_ObjectSet', @facet = N'Database', @object_set_id = @set OUTPUT;
            EXEC msdb.dbo.sp_syspolicy_add_target_set @object_set_name = N'{policy}_ObjectSet', @type_skeleton = N'Server/Database', @type = N'DATABASE', @enabled = 1, @target_set_id = @target OUTPUT;
            EXEC msdb.dbo.sp_syspolicy_add_target_set_level @target_set_id = @target, @type_skeleton = N'Server/Database', @level_name = N'Database', @condition_name = N'', @target_set_level_id = @level OUTPUT;
            EXEC msdb.dbo.sp_syspolicy_add_policy @name = N'{policy}', @condition_name = N'{condition}', @execution_mode = 0, @is_enabled = 0, @object_set = N'{policy}_ObjectSet', @policy_id = @policy OUTPUT;
            EXEC msdb.dbo.sp_syspolicy_add_condition @name = N'{condition}_opaque', @description = N'', @facet = N'Database', @expression = N'{Opaque}', @is_name_condition = 0, @obj_name = N'', @condition_id = @condition OUTPUT;
            EXEC msdb.dbo.sp_syspolicy_add_object_set @object_set_name = N'{policy}_opaque_ObjectSet', @facet = N'Database', @object_set_id = @set OUTPUT;
            EXEC msdb.dbo.sp_syspolicy_add_target_set @object_set_name = N'{policy}_opaque_ObjectSet', @type_skeleton = N'Server/Database', @type = N'DATABASE', @enabled = 1, @target_set_id = @target OUTPUT;
            EXEC msdb.dbo.sp_syspolicy_add_target_set_level @target_set_id = @target, @type_skeleton = N'Server/Database', @level_name = N'Database', @condition_name = N'', @target_set_level_id = @level OUTPUT;
            EXEC msdb.dbo.sp_syspolicy_add_policy @name = N'{policy}_opaque', @condition_name = N'{condition}_opaque', @execution_mode = 0, @is_enabled = 0, @object_set = N'{policy}_opaque_ObjectSet', @policy_id = @policy OUTPUT;
            EXEC msdb.dbo.sp_sysmanagement_add_shared_server_group @name = N'{team}', @description = N'', @parent_id = 1, @server_type = 0, @server_group_id = @team OUTPUT;
            EXEC msdb.dbo.sp_sysmanagement_add_shared_registered_server @name = N'Orders', @server_group_id = @team, @server_name = N'{address}', @description = N'', @server_type = 0, @server_id = @id OUTPUT;
            EXEC msdb.dbo.sp_sysmanagement_add_shared_registered_server @name = N'Retired', @server_group_id = @team, @server_name = N'127.0.0.1,1', @description = N'', @server_type = 0, @server_id = @id OUTPUT;
            """, "msdb");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var store = h.Services.DataSources;
            ms.Add(h, "One", "master", "Fleet");
            ms.Add(h, "Two", "master", "Fleet/East");
            store.Save(ms.Add(h, "Gone", "master", "Fleet") with { Port = 1 });
            store.Save(new Core.Connections.DataSource { Name = "Warehouse", DriverId = "postgresql", Host = "127.0.0.1", Port = 1, Folder = "Fleet" });

            // The folder: its SQL Server data sources (subfolders too), the policies read from the first.
            u.ChooseFromMenu(u.TreeRow("Fleet"), T("Ms.A.EvaluatePolicies"));
            var group = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<PolicyGroupEvaluationViewModel>();
            group.Servers.Select(s => s.Name).ShouldBe(["Gone", "One", "Two"]);
            await Until(() => !group.IsBusy && group.Status is not null, "the policies");
            group.StatusIsError.ShouldBeTrue("the first server does not answer");
            u.Pick(T("PolicyGroup.From"), "One");
            await Until(() => !group.IsBusy && group.Policies.Any(p => p.Name == policy), "the policies of One");
            group.Policies.ShouldNotContain(p => p.Name == policy + "_opaque", "DUDE does not read its condition");
            foreach (var other in group.Policies.Where(p => p.Name != policy))
            {
                u.Check(other.Name, false);
            }

            u.Check(policy, false);
            u.Click(u.Find<Button>(T("Ms.A.EvaluatePolicies")));
            group.Status.ShouldBe(T("PolicyGroup.NoPolicies"));
            u.Check(policy);
            u.Click(u.Find<Button>(T("Ms.A.EvaluatePolicies")));
            await Until(() => !group.IsBusy && group.Summary.Rows.Count == 3, "the evaluation");
            var lines = group.Summary.Rows.ToDictionary(r => r[0]);
            lines["One"][1].ShouldBe(T("PolicyGroup.Failed"));
            lines["Two"][1].ShouldBe(T("PolicyGroup.Failed"));
            lines["Gone"][1].ShouldBe(T("PolicyGroup.Error"));
            lines["Gone"][4].ShouldNotBeEmpty();
            group.Results.Rows.ShouldContain(r => r[0] == "Two" && r[1] == policy && r[2] == db && r[3] == "FAIL");
            group.Results.Rows.ShouldContain(r => r[0] == "One" && r[2] == "master" && r[3] == "PASS");
            group.Status.ShouldBe(string.Format(CultureInfo.CurrentCulture, T("PolicyGroup.Done"), 3, 3));
            h.Screenshot("mssql-policy-group");

            // The failing database fixed: every server that answers passes.
            await ms.SqlAsync($"ALTER DATABASE [{db}] SET AUTO_CLOSE OFF;", "master");
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !group.IsBusy && group.Policies.Any(p => p.Name == policy), "the policies again");
            foreach (var other in group.Policies.Where(p => p.Name != policy))
            {
                u.Check(other.Name, false);
            }

            u.Click(u.Find<Button>(T("Ms.A.EvaluatePolicies")));
            await Until(() => !group.IsBusy && group.Status == string.Format(CultureInfo.CurrentCulture, T("PolicyGroup.Done"), 3, 1), "the second evaluation: " + group.Status);
            group.Summary.Rows.Single(r => r[0] == "One")[1].ShouldBe(T("PolicyGroup.Passed"));

            // A folder without SQL Server data sources says so.
            store.Save(new Core.Connections.DataSource { Name = "Lake", DriverId = "postgresql", Host = "127.0.0.1", Port = 1, Folder = "Other" });
            u.ChooseFromMenu(u.TreeRow("Other"), T("Ms.A.EvaluatePolicies"));
            h.Services.Notifications.History.ShouldContain(n => n.Message == T("PolicyGroup.NoServers"));

            // A group of the Central Management Server: its registrations, signing in as the central server does.
            u.ChooseFromSubmenu(u.TreeRow("One"), T("Explorer.SqlServerTools"), T("PolicyGroup.Central"));
            await Until(() => h.ViewModel.Choice.IsOpen, "the group question");
            u.Answer(h, T("Common.Cancel"));
            u.ChooseFromSubmenu(u.TreeRow("One"), T("Explorer.SqlServerTools"), T("PolicyGroup.Central"));
            await Until(() => h.ViewModel.Choice.IsOpen, "the group question");
            u.Answer(h, team);
            await Until(() => h.ViewModel.Factory.ActiveDocument is PolicyGroupEvaluationViewModel { Servers.Count: 2 } g && g.Policies.Any(p => p.Name == policy), "the group of the central server");
            var central = (PolicyGroupEvaluationViewModel)h.ViewModel.Factory.ActiveDocument!;
            central.Servers.Select(s => s.Name).ShouldBe(["Orders", "Retired"], ignoreOrder: true);
            foreach (var other in central.Policies.Where(p => p.Name != policy))
            {
                u.Check(other.Name, false);
            }

            u.Click(u.Find<Button>(T("Ms.A.EvaluatePolicies")));
            await Until(() => !central.IsBusy && central.Summary.Rows.Count == 2, "the central evaluation");
            central.Summary.Rows.Single(r => r[0] == "Orders")[1].ShouldBe(T("PolicyGroup.Passed"));
            central.Summary.Rows.Single(r => r[0] == "Retired")[1].ShouldBe(T("PolicyGroup.Error"));

            // The top group: every registration of the central server.
            u.ChooseFromSubmenu(u.TreeRow("One"), T("Explorer.SqlServerTools"), T("PolicyGroup.Central"));
            await Until(() => h.ViewModel.Choice.IsOpen, "the group question");
            u.Answer(h, T("Cms.TopGroup"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is PolicyGroupEvaluationViewModel g && g != central, "the top group");
            var top = (PolicyGroupEvaluationViewModel)h.ViewModel.Factory.ActiveDocument!;
            top.Servers.Select(s => s.Name).ShouldContain("Orders");
            top.Servers.Select(s => s.Name).ShouldContain("Retired");
            top.DefaultTitle.ShouldBe(string.Format(CultureInfo.CurrentCulture, T("PolicyGroup.Title"), "One", top.Servers.Count));

            // A central server that does not answer, or whose group has no servers, says so.
            await ms.SqlAsync($"DECLARE @g int; EXEC msdb.dbo.sp_sysmanagement_add_shared_server_group @name = N'{team}_empty', @description = N'', @parent_id = 1, @server_type = 0, @server_group_id = @g OUTPUT;", "msdb");
            u.ChooseFromSubmenu(u.TreeRow("One"), T("Explorer.SqlServerTools"), T("PolicyGroup.Central"));
            await Until(() => h.ViewModel.Choice.IsOpen, "the group question");
            u.Answer(h, team + "_empty");
            await Until(() => h.Services.Notifications.History.Count(n => n.Message == T("PolicyGroup.NoServers")) == 2, "the empty group");
            u.ChooseFromSubmenu(u.TreeRow("Gone"), T("Explorer.SqlServerTools"), T("PolicyGroup.Central"));
            await Until(() => h.Services.Notifications.History.Any(n => n.Title == T("Ms.A.EvaluatePolicies") && n.Severity == Core.Notifications.NotificationSeverity.Error), "the central error");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await DropAsync(policy, condition);
            await DropAsync(policy + "_opaque", condition + "_opaque");
            await ms.SqlAsync($"""
                DECLARE @id int;
                WHILE EXISTS (SELECT 1 FROM msdb.dbo.sysmanagement_shared_server_groups WHERE name LIKE N'{team}%')
                BEGIN
                  SET @id = (SELECT TOP (1) server_group_id FROM msdb.dbo.sysmanagement_shared_server_groups WHERE name LIKE N'{team}%');
                  EXEC msdb.dbo.sp_sysmanagement_delete_shared_server_group @server_group_id = @id;
                END;
                """, "msdb");
            await ms.DropDatabaseAsync(db);
        }
    }
}
