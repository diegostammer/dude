using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The MySQL tool tabs at their edges, as a user meets them: an older server (MySQL 5.7, a replica, no roles, no
/// persisted variables, no error log table), server control commands and options files that cannot run, be read or be
/// written, table maintenance questions declined and triggers that cannot come back, and variables the server refuses.
/// </summary>
[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlToolsEdgeUiTests(MySqlServerUi my) : MySqlServerTests(my, mariaDb: false)
{
    private static string F(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);

    private async Task<TDocument> Open<TDocument>(Harness h, User u, string item)
        where TDocument : DudeDocument
    {
        u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.AdminMenu"), T(item));
        await Until(() => h.ViewModel.Factory.ActiveDocument is TDocument, item);
        return (TDocument)h.ViewModel.Factory.ActiveDocument!;
    }

    [AvaloniaFact]
    [Feature("ADMN-0062", "ADMN-0063", "MONI-0044", "ADMN-0036")]
    public async Task A_mysql_5_7_replica_shows_its_source_plugins_and_no_roles_persisted_variables_or_error_log()
    {
        await My.StartAsync("mysql:5.7");
        await My.SqlAsync("INSTALL PLUGIN rpl_semi_sync_master SONAME 'semisync_master.so'", null);
        using var h = new Harness();
        var u = new User(h);
        My.Add(h);
        await u.ExpandSource(h, "Shop");

        // The status page: replication read with SHOW SLAVE STATUS (5.7 has no SHOW REPLICA STATUS), the plugins there and not there.
        var status = await Open<ServerStatusViewModel>(h, u, "Explorer.ServerStatus");
        await Until(() => status.Sections.Count == 5, "the status page");
        status.Sections[3].Rows.Single(r => r.Name == T("Status.Source")).Value.ShouldBe(T("Status.NotReplica"));
        status.Sections[1].Rows.Single(r => r.Name == "rpl_semi_sync").Value.ShouldBe(T("Status.Installed"));
        status.Sections[1].Rows.Single(r => r.Name == "mysql_firewall").Value.ShouldBe(T("Status.NotInstalled"));

        // Variables: nothing is kept across restarts before MySQL 8.0.
        var variables = await Open<ServerVariablesViewModel>(h, u, "Explorer.ServerVariables");
        await Until(() => variables.Variables.Count > 100 && !variables.IsBusy, "the variables");
        variables.CanPersist.ShouldBeFalse();
        u.TryFind<Button>(T("Variables.ResetPersisted")).ShouldBeNull();

        // Reports: the error log table came with MySQL 8.0.22.
        var reports = await Open<MySqlReportsViewModel>(h, u, "Explorer.Reports");
        await Until(() => reports.Reports.Count > 0 && !reports.IsBusy, "the reports");
        reports.Reports.ShouldNotContain(r => r.Title == T("Reports.ErrorLog"));
        reports.Reports.ShouldContain(r => r.Title == T("Reports.SlowLog"));

        // Accounts: roles came with MySQL 8.0.
        var accounts = await Open<MySqlUsersViewModel>(h, u, "Explorer.Accounts");
        await Until(() => accounts.Accounts.Count > 0 && !accounts.IsBusy, "the accounts");
        accounts.HasRoles.ShouldBeFalse();
        accounts.Roles.ShouldBeEmpty();
        h.Screenshot("mysql57-accounts");
    }

    [AvaloniaFact]
    [Feature("ADMN-0062")]
    public async Task A_replica_shows_the_source_it_replicates_from_on_every_reading()
    {
        await My.SqlAsync("CHANGE REPLICATION SOURCE TO SOURCE_HOST = '10.9.8.7', SOURCE_PORT = 3307", null);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            var status = await Open<ServerStatusViewModel>(h, u, "Explorer.ServerStatus");
            await Until(() => status.Sections.Count == 5, "the status page");
            status.Sections[3].Rows.Single(r => r.Name == T("Status.Source")).Value.ShouldBe("10.9.8.7:3307");
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => status.Tiles[2].History.Count >= 2, "a second reading");
            status.Sections[3].Rows.Single(r => r.Name == T("Status.Source")).Value.ShouldBe("10.9.8.7:3307");
        }
        finally
        {
            await My.SqlAsync("RESET REPLICA ALL", null);
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0052", "ADMN-0053")]
    public async Task Server_control_reports_commands_and_options_files_it_cannot_run_read_or_write()
    {
        using var h = new Harness();
        var u = new User(h);
        My.Add(h);
        await u.ExpandSource(h, "Shop");
        var control = await Open<MySqlServerControlViewModel>(h, u, "Explorer.ServerControl");
        u.Click(u.Find<TabItem>(T("Control.SettingsTab")));

        // Without a status command the state is unknown.
        u.TypeInto(u.Find<TextBox>(T("Control.StatusCommand")), " ");
        u.Click(u.Find<Button>(T("Control.CheckStatus")));
        control.Status.ShouldBe(T("Control.NoCommand"));
        control.IsServerRunning.ShouldBeNull();
        control.State.ShouldBe(T("Control.Unknown"));

        // Stopping is declined: nothing runs.
        u.TypeInto(u.Find<TextBox>(T("Control.StopCommand")), "exit 0");
        var logged = control.Log.Count;
        u.Click(u.Find<Button>(T("Control.Stop")));
        u.Click(u.Find<Button>("ConfirmNo"));
        control.Log.Count.ShouldBe(logged);

        // A command whose program cannot be started is reported in the log and the status line.
        var runner = control.Runner;
        control.Runner = (_, _, _) => throw new FileNotFoundException("no shell on this computer");
        u.TypeInto(u.Find<TextBox>(T("Control.StartCommand")), "start-it");
        u.Click(u.Find<Button>(T("Control.Start")));
        await Until(() => control.Status == "no shell on this computer", "the refusal");
        control.StatusIsError.ShouldBeTrue();
        control.Log.ShouldContain("no shell on this computer");
        control.Runner = runner;

        // An options file that is not there.
        var file = Path.Combine(h.Root, "my.cnf");
        u.TypeInto(u.Find<TextBox>(T("Control.OptionsFile")), file);
        u.Click(u.Find<TabItem>(T("Options.Tab")));
        u.Click(u.Find<Button>(T("Options.Load")));
        await Until(() => control.StatusIsError, "the missing file");
        control.Status.ShouldNotBeNull().ShouldContain("my.cnf");
        control.IsFileLoaded.ShouldBeFalse();

        // Read locally, changed, the save declined.
        await File.WriteAllTextAsync(file, "[mysqld]\nmax_connections = 151\n", TestContext.Current.CancellationToken);
        u.Click(u.Find<Button>(T("Options.Load")));
        await Until(() => control.IsFileLoaded, "the options file");
        u.Click(u.Find<TabItem>(T("Options.Category.Networking")));
        u.TypeInto(u.Find<TextBox>(F("Options.ValueOf", "max_connections")), "300");
        u.Click(u.Find<Button>(T("Options.Save")));
        u.Click(u.Find<Button>("ConfirmNo"));
        (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).ShouldContain("max_connections = 151");

        // Over SSH to a host where nobody listens: the file can neither be written nor read.
        u.Click(u.Find<TabItem>(T("Control.SettingsTab")));
        u.Pick(T("Control.Where"), T("Control.Ssh"));
        u.TypeInto(u.Find<TextBox>(T("Control.SshHost")), "127.0.0.1");
        u.Number(T("Control.SshPort"), 1);
        u.TypeInto(u.Find<TextBox>(T("Control.SshUser")), "nobody");
        u.Click(u.Find<TabItem>(T("Options.Tab")));
        control.Status = null;
        u.Click(u.Find<Button>(T("Options.Save")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => control.Status is not null, "the failed write");
        control.StatusIsError.ShouldBeTrue();
        control.Status = null;
        u.Click(u.Find<Button>(T("Options.Load")));
        await Until(() => control.Status is not null, "the failed read");
        control.StatusIsError.ShouldBeTrue();
        (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).ShouldContain("max_connections = 151");
    }

    [AvaloniaFact]
    [Feature("AUTO-0014", "ADMN-0046")]
    public async Task Maintenance_tasks_keep_their_options_and_database_and_a_trigger_that_cannot_come_back_is_reported()
    {
        var db = await My.NewDatabaseAsync("maintedge", """
            CREATE TABLE customers (id INT PRIMARY KEY, name VARCHAR(40));
            CREATE TABLE audit (note VARCHAR(40));
            CREATE TRIGGER customers_audit AFTER INSERT ON customers FOR EACH ROW INSERT INTO audit VALUES (NEW.name);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            var maintenance = await Open<MySqlMaintenanceViewModel>(h, u, "Explorer.TableMaintenance");
            await Until(() => maintenance.Databases.Contains(db) && !maintenance.IsBusy, "the databases");
            u.Pick(T("DataSource.Database"), db);
            await Until(() => maintenance.Tables.Any(t => t.Name == "customers") && maintenance.Triggers.Count == 1, "the tables and triggers");

            // Saving a task: the name asked for is cancelled, then left blank; then saved with local and extended options.
            u.Click(u.Find<Button>(T("Maintenance.SaveTask")));
            u.Press(PhysicalKey.Escape);
            u.Click(u.Find<Button>(T("Maintenance.SaveTask")));
            u.Answer(" ");
            maintenance.SavedTasks.ShouldBeEmpty();
            u.Check("customers");
            u.Check(T("Maintenance.Local"));
            u.Check(T("Maintenance.Extended"));
            u.Click(u.Find<Button>(T("Maintenance.SaveTask")));
            u.Answer("repair customers");
            var state = h.Services.SavedTasks.For(MySqlMaintenanceViewModel.TaskKind).Single().State;
            state["local"].ShouldBe("true");
            state["extended"].ShouldBe("true");
            state["database"].ShouldBe(db);

            // The task runs on its own database even when another one is shown.
            u.Pick(T("DataSource.Database"), "shop");
            await Until(() => !maintenance.IsBusy && maintenance.Database == "shop", "the other database");
            u.Pick(T("Maintenance.Tasks"), "repair customers");
            u.Click(u.Find<Button>(T("Maintenance.RunTask")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
            maintenance.Database.ShouldBe(db);
            u.Click(u.Find<Button>("ConfirmNo"));

            // Turning a trigger off is declined, then done; meanwhile a trigger of that name is made again, so it cannot come back.
            u.Check("customers_audit");
            u.Click(u.Find<Button>(T("Maintenance.DisableTriggers")));
            u.Click(u.Find<Button>("ConfirmNo"));
            maintenance.Triggers.Single().Label.ShouldBe("customers_audit");
            u.Click(u.Find<Button>(T("Maintenance.DisableTriggers")));
            u.Click(u.Find<Button>("ConfirmYes"));
            var off = F("Maintenance.TriggerOff", "customers_audit");
            await Until(() => maintenance.Triggers.Any(t => t.Label == off), "the trigger turned off");
            await My.SqlAsync("CREATE TRIGGER customers_audit AFTER INSERT ON customers FOR EACH ROW INSERT INTO audit VALUES ('again')", db);
            u.Check(off);
            u.Click(u.Find<Button>(T("Maintenance.EnableTriggers")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => !maintenance.IsBusy && maintenance.StatusIsError, "the refusal");
            maintenance.Status.ShouldNotBeNull().ShouldContain("exists");
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("MONI-0040", "ADMN-0065")]
    public async Task A_variable_value_the_server_refuses_is_reported_and_groups_gather_several_variables()
    {
        var group = $"g_{Guid.NewGuid():N}"[..10];
        using var h = new Harness();
        var u = new User(h);
        My.Add(h);
        await u.ExpandSource(h, "Shop");
        var variables = await Open<ServerVariablesViewModel>(h, u, "Explorer.ServerVariables");
        await Until(() => variables.Variables.Count > 100 && !variables.IsBusy, "the variables");
        var grid = u.Find<DataGrid>(T("Variables.List"));

        // A value the server refuses.
        u.Fill(T("Variables.Filter"), "max_connect_errors");
        u.ClickCell(grid, 0, T("Monitor.Metric"));
        u.TypeInto(u.Find<TextBox>(T("Variables.NewValue")), "many");
        u.Pick(T("Variables.Scope"), T("Variables.Scope.Global"));
        u.Click(u.Find<Button>(T("Variables.Apply")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => variables.StatusIsError, "the refusal");
        variables.Status.ShouldNotBeNull().ShouldContain("max_connect_errors");

        // A group: the name asked for is cancelled; then two variables go into one group.
        u.Click(u.Find<Button>(T("Variables.AddToGroup")));
        u.Press(PhysicalKey.Escape);
        variables.Groups.ShouldNotContain(group);
        u.Click(u.Find<Button>(T("Variables.AddToGroup")));
        u.Answer(group);
        await Until(() => variables.Groups.Contains(group), "the new group");
        u.Fill(T("Variables.Filter"), "max_connections");
        u.ClickCell(grid, 0, T("Monitor.Metric"));
        u.Click(u.Find<Button>(T("Variables.AddToGroup")));
        u.Answer(group);
        u.Fill(T("Variables.Filter"), string.Empty);
        u.ClickRow(u.Find<ListBox>(T("Variables.Groups")), group);
        variables.Variables.Select(v => v.Name).Order(StringComparer.Ordinal).ShouldBe(["max_connect_errors", "max_connections"]);
        u.Click(u.Find<Button>(T("Variables.DeleteGroup")));
    }

    [AvaloniaFact]
    [Feature("AUTO-0014")]
    public async Task A_maintenance_task_is_saved_only_when_a_name_is_asked_for_even_before_a_database_is_picked()
    {
        using var h = new Harness();
        h.Services.SavedTasks.Save(new Dude.Core.Tasks.SavedTask { Kind = MySqlMaintenanceViewModel.TaskKind, Name = "elsewhere", DataSourceId = Guid.NewGuid() });
        h.Services.SavedTasks.Save(new Dude.Core.Tasks.SavedTask { Kind = MySqlMaintenanceViewModel.TaskKind, Name = "nowhere" });
        var maintenance = new MySqlMaintenanceViewModel(h.Services, My.Add(h), null);
        await maintenance.SaveTaskAsync();
        maintenance.SavedTasks.ShouldBeEmpty("nobody to ask for a name, and tasks of another data source or of none are not listed");
        maintenance.AskText = (_, _) => Task.FromResult<string?>("no database");
        await maintenance.SaveTaskAsync();
        h.Services.SavedTasks.For(MySqlMaintenanceViewModel.TaskKind).Single(t => t.Name == "no database").State["database"].ShouldBeEmpty();
        maintenance.SavedTasks.ShouldHaveSingleItem().Name.ShouldBe("no database");

        // With a task picked, its name is offered.
        maintenance.SelectedTask = maintenance.SavedTasks[0];
        string? offered = null;
        maintenance.AskText = (_, suggested) =>
        {
            offered = suggested;
            return Task.FromResult<string?>(null);
        };
        await maintenance.SaveTaskAsync();
        offered.ShouldBe("no database");
    }
}
