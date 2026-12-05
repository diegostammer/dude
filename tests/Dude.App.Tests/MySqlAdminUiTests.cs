using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.BackupUserExtensions;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// MySQL and MariaDB administration from the explorer, as a user does it: the server status page, the variables browser,
/// the performance dashboard and the accounts designer, on a real server.
/// </summary>
[Collection(MySqlUiCollection.Name)]
public class MySqlAdminUiTests(MySqlUi my)
{
    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private async Task<TDocument> Open<TDocument>(Harness h, User u, string item)
        where TDocument : DudeDocument
    {
        my.Add(h);
        await u.ExpandSource(h, "My shop");
        u.ChooseFromSubmenu(u.TreeRow("My shop"), T("Explorer.AdminMenu"), T(item));
        return h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TDocument>();
    }

    [AvaloniaFact]
    [Feature("ADMN-0062")]
    public async Task The_server_status_page_shows_features_folders_replication_security_and_graphs()
    {
        using var h = new Harness();
        var u = new User(h);
        var status = await Open<ServerStatusViewModel>(h, u, "Explorer.ServerStatus");
        await Until(() => status.Sections.Count == 5, "the status page");
        status.IsRunning.ShouldBeTrue();
        var server = status.Sections[0].Rows;
        server.Single(r => r.Name == "version").Value.ShouldStartWith(my.Version.ToString(2));
        server.Single(r => r.Name == "port").Value.ShouldBe("3306");
        status.Sections[2].Rows.Single(r => r.Name == "datadir").Value.ShouldContain("/var/lib/mysql");
        status.Sections[3].Rows.Single(r => r.Name == T("Status.Source")).Value.ShouldBe(T("Status.NotReplica"));
        status.Sections[4].Rows.Single(r => r.Name == "local_infile").Value.ShouldBe("ON");
        u.Find<SelectableTextBlock>("datadir").Text.ShouldNotBeNull().ShouldContain("/var/lib/mysql");
        status.Tiles[0].Value.ShouldContain(" / ");

        // A second reading moves the graphs; the refresh interval and auto refresh are the user's.
        u.Click(u.Find<Button>(T("Monitor.Refresh")));
        await Until(() => status.Tiles[2].History.Count >= 2, "a second reading");
        status.Tiles[4].Value.ShouldEndWith("%");
        u.Pick(T("Monitor.Interval"), "1 s");
        u.Check(T("Monitor.AutoRefresh"), false);
        status.AutoRefresh.ShouldBeFalse();
        u.Check(T("Monitor.AutoRefresh"));
        h.Screenshot("mysql-server-status");
    }

    [AvaloniaFact]
    [Feature("MONI-0041", "MONI-0042", "MONI-0043")]
    public async Task The_performance_dashboard_graphs_traffic_connections_statements_and_innodb_with_details_on_hover()
    {
        using var h = new Harness();
        var u = new User(h);
        var dashboard = await Open<PerformanceDashboardViewModel>(h, u, "Explorer.Performance");
        await Until(() => dashboard.Tiles[0].History.Count >= 1, "the first reading");
        await my.ExecuteAsync("SELECT COUNT(*) FROM shop.customers");
        u.Click(u.Find<Button>(T("Monitor.Refresh")));
        await Until(() => dashboard.Tiles[0].History.Count >= 2, "a second reading");
        u.Pick(T("Monitor.Interval"), "1 s");
        u.Check(T("Monitor.AutoRefresh"), false);
        dashboard.AutoRefresh.ShouldBeFalse();
        u.Check(T("Monitor.AutoRefresh"));
        dashboard.Tiles.Select(t => t.Title).ShouldContain(T("Perf.Incoming"));
        dashboard.Tiles.Select(t => t.Title).ShouldContain(T("Perf.DataWritten"));
        dashboard.Tiles[0].Value.ShouldEndWith("/s");
        dashboard.Tiles.Single(t => t.Title == T("Perf.BufferUsage")).Value.ShouldEndWith("%");

        // The pointer on a graph tells its total and per-second rate.
        var incoming = u.Find<TextBlock>(T("Perf.Incoming")).FindAncestorOfType<Border>()!;
        var tip = await u.Hover(h, incoming);
        tip.ShouldNotBeNull().ShouldStartWith(T("Perf.RateDetail")[..3]);
        tip.ShouldBe(dashboard.Tiles[0].Detail);

        // Command counts as bars, the busiest first.
        dashboard.Commands.ShouldNotBeEmpty();
        dashboard.Commands.Select(c => c.Name).ShouldContain("SELECT");
        dashboard.Commands[0].Percent.ShouldBe(100);
        u.Find<ProgressBar>("SELECT").Value.ShouldBeGreaterThan(0);
        h.Screenshot("mysql-performance");
    }

    [AvaloniaFact]
    [Feature("ADMN-0063", "ADMN-0064", "ADMN-0065", "ADMN-0066", "MONI-0040")]
    public async Task Variables_are_filtered_grouped_edited_persisted_and_copied()
    {
        var group = Unique("mine");
        using var h = new Harness();
        var u = new User(h);
        var variables = await Open<ServerVariablesViewModel>(h, u, "Explorer.ServerVariables");
        await Until(() => variables.Variables.Count > 100, "the variables");
        u.Click(u.Find<Button>(T("Monitor.Refresh")));
        await Until(() => !variables.IsBusy && variables.Variables.Count > 100, "the variables read again");
        var grid = u.Find<DataGrid>(T("Variables.List"));

        // Status counters, then the settings again; a filter by name.
        u.Pick(T("Variables.Kind"), T("Variables.Status"));
        await Until(() => variables.Variables.Any(v => v.Name == "Uptime"), "the status counters");
        variables.IsSystem.ShouldBeFalse();
        u.Pick(T("Variables.Kind"), T("Variables.System"));
        await Until(() => variables.Variables.Any(v => v.Name == "max_connections"), "the system variables");
        u.Fill(T("Variables.Filter"), "max_connect_errors");
        variables.Variables.Select(v => v.Name).ShouldBe(["max_connect_errors"]);

        // A double-click edits the value; global scope changes it on the server.
        u.ClickCell(grid, 0, T("Monitor.Metric"));
        u.DoubleClick(grid.Cell(0, T("Monitor.Metric")));
        u.Type("150");
        u.Pick(T("Variables.Scope"), T("Variables.Scope.Global"));
        variables.SetStatement().ShouldBe("SET GLOBAL max_connect_errors = 150");
        u.Click(u.Find<Button>(T("Variables.Apply")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => variables.Status == "SET GLOBAL max_connect_errors = 150", "the change");
        Convert.ToInt64(await my.ScalarAsync("SELECT @@GLOBAL.max_connect_errors"), CultureInfo.InvariantCulture).ShouldBe(150);

        // Kept across restarts where the server can (MySQL 8.0+), and the kept value reset.
        if (variables.CanPersist)
        {
            u.ClickCell(grid, 0, T("Monitor.Metric"));
            u.TypeInto(u.Find<TextBox>(T("Variables.NewValue")), "160");
            u.Pick(T("Variables.Scope"), T("Variables.Scope.Persist"));
            u.Click(u.Find<Button>(T("Variables.Apply")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => variables.Variables.FirstOrDefault()?.Persisted == true, "the persisted value");
            u.Find<DataGrid>(T("Variables.List")).Cell(0, T("Variables.Persisted")).Content.ShouldBeOfType<TextBlock>().Text.ShouldBe(T("Common.Yes"));
            u.ClickCell(grid, 0, T("Monitor.Metric"));
            u.Pick(T("Variables.Scope"), T("Variables.Scope.PersistOnly"));
            variables.SetStatement().ShouldBe("SET PERSIST_ONLY max_connect_errors = 160");
            u.Click(u.Find<Button>(T("Variables.ResetPersisted")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => variables.Variables.FirstOrDefault()?.Persisted == false, "the reset");
            (await my.ScalarAsync("SELECT COUNT(*) FROM performance_schema.persisted_variables WHERE VARIABLE_NAME = 'max_connect_errors'")).ShouldBe(0L);
        }
        else
        {
            u.TryFind<Button>(T("Variables.ResetPersisted")).ShouldBeNull();
        }

        // Session scope quotes text values; the change stays in the view's own session.
        u.Fill(T("Variables.Filter"), "sql_mode");
        u.ClickCell(grid, variables.Variables.ToList().FindIndex(v => v.Name == "sql_mode"), T("Monitor.Metric"));
        u.TypeInto(u.Find<TextBox>(T("Variables.NewValue")), "ANSI_QUOTES");
        u.Pick(T("Variables.Scope"), T("Variables.Scope.Session"));
        variables.SetStatement().ShouldBe("SET SESSION sql_mode = 'ANSI_QUOTES'");
        u.Click(u.Find<Button>(T("Variables.Apply")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => variables.Status == "SET SESSION sql_mode = 'ANSI_QUOTES'", "the session change");

        // Copy the selected variable and all shown ones.
        u.Fill(T("Variables.Filter"), "max_connect_errors");
        u.ClickCell(grid, 0, T("Monitor.Metric"));
        u.Click(u.Find<Button>(T("Variables.CopySelected")));
        var current = variables.CanPersist ? "160" : "150"; // RESET PERSIST keeps the running value
        (await h.ClipboardText()).ShouldBe($"max_connect_errors = {current}");
        u.Fill(T("Variables.Filter"), "max_");
        u.Click(u.Find<Button>(T("Variables.CopyAll")));
        var all = (await h.ClipboardText()).ShouldNotBeNull();
        all.Split('\n').Length.ShouldBe(variables.Variables.Count);
        all.ShouldContain($"max_connect_errors = {current}");

        // A group of the user's own: add to it, show it, take out of it, delete it.
        u.ClickCell(grid, variables.Variables.ToList().FindIndex(v => v.Name == "max_connections"), T("Monitor.Metric"));
        u.Click(u.Find<Button>(T("Variables.AddToGroup")));
        u.Answer(group);
        await Until(() => variables.Groups.Contains(group), "the new group");
        u.Fill(T("Variables.Filter"), string.Empty);
        u.ClickRow(u.Find<ListBox>(T("Variables.Groups")), group);
        variables.IsCustomGroup.ShouldBeTrue();
        variables.Variables.Select(v => v.Name).ShouldBe(["max_connections"]);
        u.ClickCell(grid, 0, T("Monitor.Metric"));
        u.Click(u.Find<Button>(T("Variables.RemoveFromGroup")));
        variables.Variables.ShouldBeEmpty();
        u.Click(u.Find<Button>(T("Variables.DeleteGroup")));
        variables.Groups.ShouldNotContain(group);
        variables.Group.ShouldBe(T("Variables.All"));

        // A built-in group shows its own variables.
        if (variables.Groups.Count > 1)
        {
            var builtIn = variables.Groups[1];
            u.ClickRow(u.Find<ListBox>(T("Variables.Groups")), builtIn);
            variables.Variables.ShouldAllBe(v => v.Category == builtIn);
        }

        await my.ExecuteAsync("SET GLOBAL max_connect_errors = 100");
        h.Screenshot("mysql-variables");
    }

    [AvaloniaFact]
    [Feature("ADMN-0036", "ADMN-0055", "ADMN-0056", "ADMN-0057", "ADMN-0058", "ADMN-0059", "ADMN-0060", "ADMN-0061", "ADMN-0069", "ADMN-0070")]
    public async Task Accounts_are_created_given_logins_limits_locks_privileges_and_roles_and_dropped()
    {
        var name = Unique("acct");
        var role = Unique("role");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var accounts = await Open<MySqlUsersViewModel>(h, u, "Explorer.Accounts");
            await Until(() => accounts.Accounts.Count > 0 && !accounts.IsBusy, "the accounts");
            accounts.Accounts.Select(a => a.Label).ShouldContain("root@%");

            // A role first (where the server has roles), then the account.
            if (accounts.HasRoles)
            {
                u.Click(u.Find<Button>(T("Accounts.NewRole")));
                u.Answer(role);
                u.Click(u.Find<Button>("ConfirmYes"));
                await Until(() => accounts.Roles.Any(r => r.Name.StartsWith(role, StringComparison.Ordinal)), "the new role");
            }

            u.Click(u.Find<Button>(T("Accounts.New")));
            u.Answer($"{name}@%");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => accounts.Selected?.User == name && accounts.GlobalPrivileges.Count > 0, "the new account");

            // Login: host pattern, plugin and password (the two must agree).
            u.Tab("Accounts.Login");
            u.Fill(T("Accounts.Host"), "10.0.%");
            u.Fill(T("Accounts.Password"), "Pa55-word!");
            u.Fill(T("Accounts.Confirm"), "other");
            u.Click(u.Find<Button>(T("Accounts.Save")));
            accounts.Status.ShouldBe(T("Accounts.PasswordsDiffer"));
            u.Fill(T("Accounts.Confirm"), "Pa55-word!");
            var plugin = my.IsMariaDb ? "mysql_native_password" : accounts.Plugins.Contains("caching_sha2_password") ? "caching_sha2_password" : "mysql_native_password";
            u.Pick(T("Accounts.Plugin"), plugin);

            // Limits, TLS, expiry, lock and failed-login lock.
            u.Tab("Accounts.Limits");
            u.Number(T("Accounts.MaxQueries"), 100);
            u.Number(T("Accounts.MaxUpdates"), 50);
            u.Number(T("Accounts.MaxConnections"), 20);
            u.Number(T("Accounts.MaxUserConnections"), 3);
            u.Pick(T("Accounts.Tls"), "SSL");
            if (accounts.HasAlterUser)
            {
                u.Pick(T("Accounts.Expiry"), T("Accounts.Expiry.Interval"));
                u.Number(T("Accounts.ExpiryDays"), 30);
                u.Check(T("Accounts.Locked"));
            }

            if (accounts.HasLoginLock)
            {
                u.Number(T("Accounts.FailedLogins"), 3);
                u.Number(T("Accounts.LockDays"), 0);
            }

            // A preset ticks its privileges; one more by hand.
            u.Tab("Accounts.Administration");
            u.Check(T("Accounts.Preset.Monitoring"));
            accounts.GlobalPrivileges.Single(p => p.Name == "PROCESS").IsChecked.ShouldBeTrue();
            u.Check("RELOAD");
            u.Check("PROCESS", false);
            accounts.RolePresets.Single(p => p.Key == "Accounts.Preset.Monitoring").IsChecked.ShouldBeFalse();
            u.Check("PROCESS");
            accounts.RolePresets.Single(p => p.Key == "Accounts.Preset.Monitoring").IsChecked.ShouldBeTrue();

            // Schema privileges by name and by pattern.
            u.Tab("Accounts.Schemas");
            u.TypeInto(u.Find<AutoCompleteBox>(T("Accounts.SchemaPattern")), "shop");
            u.Press(Avalonia.Input.PhysicalKey.Escape);
            u.Click(u.Find<Button>(T("Accounts.AddSchema")));
            u.Check(string.Format(CultureInfo.InvariantCulture, T("Accounts.SchemaPrivilege"), "SELECT"));
            u.Check(string.Format(CultureInfo.InvariantCulture, T("Accounts.SchemaPrivilege"), "CREATE VIEW"));
            u.Check(string.Format(CultureInfo.InvariantCulture, T("Accounts.SchemaPrivilege"), "LOCK TABLES"));
            u.TypeInto(u.Find<AutoCompleteBox>(T("Accounts.SchemaPattern")), "crm%");
            u.Press(Avalonia.Input.PhysicalKey.Escape);
            u.Click(u.Find<Button>(T("Accounts.AddSchema")));
            u.Check(string.Format(CultureInfo.InvariantCulture, T("Accounts.SchemaPrivilege"), "INSERT"));
            u.TypeInto(u.Find<AutoCompleteBox>(T("Accounts.SchemaPattern")), "scratch");
            u.Press(Avalonia.Input.PhysicalKey.Escape);
            u.Click(u.Find<Button>(T("Accounts.AddSchema")));
            accounts.SchemaGrants.Count.ShouldBe(3);
            u.Click(u.Find<Button>(T("Accounts.RemoveSchema")));
            accounts.SchemaGrants.Count.ShouldBe(2);

            if (accounts.HasRoles)
            {
                u.Tab("Accounts.Roles");
                u.Check(accounts.Roles.First(r => r.Name.StartsWith(role, StringComparison.Ordinal)).Name);
            }

            u.Tab("Accounts.Sql");
            var preview = u.Find<TextBox>(T("Accounts.SqlPreview")).Text.ShouldNotBeNull();
            preview.ShouldContain($"RENAME USER '{name}'@'%' TO '{name}'@'10.0.%'");
            preview.ShouldNotContain("Pa55-word!");
            preview.ShouldContain("MAX_QUERIES_PER_HOUR 100 MAX_UPDATES_PER_HOUR 50 MAX_CONNECTIONS_PER_HOUR 20 MAX_USER_CONNECTIONS 3");
            preview.ShouldContain("GRANT SELECT, CREATE VIEW, LOCK TABLES ON `shop`.* TO");
            h.Screenshot("mysql-accounts");
            var done = string.Format(CultureInfo.InvariantCulture, T("Admin.Done"), accounts.Statements().Count);
            u.Click(u.Find<Button>(T("Accounts.Save")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => accounts.Status == done || accounts.StatusIsError, "the save");
            accounts.StatusIsError.ShouldBeFalse(accounts.Status);
            var host = "10.0.%";
            (await my.ScalarAsync($"SELECT CONCAT(max_questions, ',', max_updates, ',', max_connections, ',', max_user_connections, ',', ssl_type, ',', plugin) FROM mysql.user WHERE User = '{name}' AND Host = '{host}'"))
                .ShouldBe($"100,50,20,3,ANY,{plugin}");
            (await my.ScalarAsync($"SELECT COUNT(*) FROM information_schema.USER_PRIVILEGES WHERE GRANTEE = '''{name}''@''{host}''' AND PRIVILEGE_TYPE IN ('PROCESS', 'REPLICATION CLIENT', 'BINLOG MONITOR', 'RELOAD')")).ShouldBe(3L); // MariaDB 10.5+ calls REPLICATION CLIENT BINLOG MONITOR
            (await my.ScalarAsync($"SELECT COUNT(*) FROM information_schema.SCHEMA_PRIVILEGES WHERE GRANTEE = '''{name}''@''{host}'''")).ShouldBe(4L);
            if (accounts.HasAlterUser)
            {
                (await my.ScalarAsync(my.IsMariaDb
                    ? $"SELECT CONCAT(JSON_VALUE(Priv, '$.password_lifetime'), JSON_VALUE(Priv, '$.account_locked')) FROM mysql.global_priv WHERE User = '{name}'"
                    : $"SELECT CONCAT(password_lifetime, account_locked) FROM mysql.user WHERE User = '{name}'")).ShouldBe(my.IsMariaDb ? "301" : "30Y");
            }

            if (accounts.HasLoginLock)
            {
                (await my.ScalarAsync($"SELECT User_attributes->>'$.Password_locking.failed_login_attempts' FROM mysql.user WHERE User = '{name}'")).ShouldBe("3");
            }

            // The account reloads as saved; a random password, an expired one, expire, revoke all and drop.
            await Until(() => accounts.Selected?.Host == host && accounts.SchemaGrants.Count == 2, "the saved account");
            accounts.MaxUserConnections.ShouldBe(3);
            accounts.TlsRequirement.ShouldBe("SSL");
            var list = u.Find<ListBox>(T("Accounts.List"));
            list.ScrollIntoView(accounts.Selected!);
            Harness.Pump();
            u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First(i => Equals(i.DataContext, accounts.Selected)));
            u.Tab("Accounts.Schemas");
            u.Click(u.Find<ListBox>(T("Accounts.SchemaList")).GetVisualDescendants().OfType<ListBoxItem>().First());
            u.Tab("Accounts.Sql");
            u.Click(u.Find<TextBox>(T("Accounts.SqlPreview")));
            u.Tab("Accounts.Login");
            u.Fill(T("Accounts.UserName"), name);
            accounts.Statements().ShouldBeEmpty("the same name again changes nothing");
            u.Click(u.Find<Button>(T("Accounts.RandomPassword")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => accounts.GeneratedPassword.Length > 0, "the random password");
            u.Find<SelectableTextBlock>(T("Accounts.GeneratedPassword")).Text.ShouldBe(accounts.GeneratedPassword);
            u.Click(u.Find<Button>(T("Accounts.CopyGenerated")));
            (await h.ClipboardText()).ShouldBe(accounts.GeneratedPassword);
            var first = accounts.GeneratedPassword;
            u.Click(u.Find<Button>(T("Accounts.ResetExpired")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => accounts.GeneratedPassword != first && accounts.PasswordExpired, "the expired random password");
            (await my.ScalarAsync($"SELECT password_expired FROM mysql.user WHERE User = '{name}'")).ShouldBe("Y");
            await my.ExecuteAsync($"ALTER USER '{name}'@'{host}' IDENTIFIED BY 'fresh-Pa55'");
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !accounts.IsBusy && !accounts.PasswordExpired, "the fresh password");
            u.Click(u.Find<Button>(T("Accounts.Expire")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => accounts.PasswordExpired, "the expired password");
            u.Click(u.Find<Button>(T("Accounts.RevokeAll")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => accounts.SchemaGrants.Count == 0 && !accounts.IsBusy, "no privileges");
            (await my.ScalarAsync($"SELECT COUNT(*) FROM information_schema.SCHEMA_PRIVILEGES WHERE GRANTEE = '''{name}''@''{host}'''")).ShouldBe(0L);
            u.Click(u.Find<Button>(T("Accounts.Drop")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => accounts.Accounts.All(a => a.User != name), "the dropped account");
        }
        finally
        {
            await my.ExecuteAsync($"DROP USER IF EXISTS '{name}'@'%', '{name}'@'10.0.%'");
            if (my.IsMariaDb || my.Version.Major >= 8)
            {
                await my.ExecuteAsync(my.IsMariaDb ? $"DROP ROLE IF EXISTS {role}" : $"DROP ROLE IF EXISTS '{role}'@'%'");
            }
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0244")]
    public async Task An_account_with_a_pre_4_1_password_hash_is_upgraded_to_native_hashing()
    {
        if (!my.IsMariaDb)
        {
            return; // MySQL 5.7.5 removed the old hashing; MariaDB still creates such accounts
        }

        var name = Unique("old");
        await my.ExecuteAsync($"SET SESSION old_passwords = 1; CREATE USER '{name}'@'%' IDENTIFIED BY 'Old-pass1'; SET SESSION old_passwords = 0");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var accounts = await Open<MySqlUsersViewModel>(h, u, "Explorer.Accounts");
            await Until(() => !accounts.IsBusy && accounts.Accounts.Any(a => a.User == name), "the accounts");
            var list = u.Find<ListBox>(T("Accounts.List"));
            var account = accounts.Accounts.Single(a => a.User == name);
            list.ScrollIntoView(account);
            Harness.Pump();
            u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First(i => Equals(i.DataContext, account)));
            await Until(() => accounts.Selected == account && accounts.HasOldPassword, "the old hash");
            u.Tab("Accounts.Login");
            u.Click(u.Find<Button>(T("Accounts.Upgrade")));
            u.Answer("New-pass1");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => !accounts.HasOldPassword || accounts.StatusIsError, "the upgrade");
            accounts.StatusIsError.ShouldBeFalse(accounts.Status);
            (await my.ScalarAsync($"SELECT LENGTH(Password) FROM mysql.user WHERE User = '{name}'")).ShouldBe(41L);
        }
        finally
        {
            await my.ExecuteAsync($"DROP USER '{name}'@'%'");
        }
    }

    [AvaloniaFact]
    [Feature("MONI-0044", "MONI-0045", "MONI-0046", "MONI-0047", "MONI-0049", "ADMN-0051")]
    public async Task Reports_and_logs_are_shown_paged_copied_and_exported_and_a_sys_installer_runs()
    {
        var folder = DumpFolder();
        var csv = Path.Combine(folder, "report.csv");
        var installer = Path.Combine(folder, "sys-install.sql");
        await File.WriteAllTextAsync(installer, """
            -- an installer script as the mysql client reads it
            CREATE OR REPLACE VIEW sys.dude_probe AS SELECT 1 AS one;

            DELIMITER $$
            CREATE PROCEDURE sys.dude_probe_proc()
            BEGIN
              SELECT 1;
              SELECT 2;
            END$$
            DELIMITER ;
            """, TestContext.Current.CancellationToken);
        await my.ExecuteAsync("SET GLOBAL general_log = 1");
        try
        {
            for (var i = 0; i < 110; i++)
            {
                await my.ExecuteAsync($"SELECT id FROM shop.customers WHERE name <> 'x{i}'");
            }

            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            var reports = await Open<MySqlReportsViewModel>(h, u, "Explorer.Reports");
            await Until(() => reports.Reports.Count > 0 && !reports.IsBusy && reports.Table.Columns.Count > 0, "the first report");
            reports.SysMissing.ShouldBeFalse();
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !reports.IsBusy && reports.Table.Columns.Count > 0, "the report read again");

            // Unused indexes and full table scans.
            reports.Report!.Title.ShouldBe(T("Reports.UnusedIndexes"));
            reports.Table.Columns.ShouldContain("index_name");
            u.PickScrolling(T("Reports.Report"), T("Reports.FullScanStatements"));
            await Until(() => reports.Table.Columns.Contains("no_index_used_count"), "the full scan statements");
            if (!my.IsMariaDb)
            {
                reports.Table.Rows.ShouldContain(r => r[1] == "shop"); // the statements read the whole table (MariaDB starts with performance_schema off)
            }
            u.PickScrolling(T("Reports.Report"), T("Reports.FullScanTables"));
            await Until(() => reports.Table.Columns.Contains("rows_full_scanned"), "the full scan tables");

            // A sys report: copy rows (the selected ones, then all), copy the query, export.
            // (one that reads information_schema: MariaDB starts with performance_schema off.)
            u.PickScrolling(T("Reports.Report"), "sys.schema_object_overview");
            await Until(() => reports.Table.Columns.Contains("object_type") && reports.Table.Rows.Count > 1, "the object overview");
            var grid = u.Find<DataGrid>(T("Reports.Grid"));
            u.ClickCell(grid, 0, "db");
            u.Click(u.Find<Button>(T("Reports.CopyRows")));
            var copied = (await h.ClipboardText()).ShouldNotBeNull().Split('\n');
            copied.Length.ShouldBe(2);
            copied[0].ShouldStartWith("db\tobject_type");
            u.Click(u.Find<Button>(T("Reports.CopyQuery")));
            (await h.ClipboardText()).ShouldBe("SELECT * FROM sys.schema_object_overview LIMIT 1000");
            dialogs.SaveAs.Enqueue(csv);
            u.Click(u.Find<Button>(T("Reports.Export")));
            await Until(() => File.Exists(csv), "the exported file");
            (await File.ReadAllLinesAsync(csv, TestContext.Current.CancellationToken)).Length.ShouldBe(reports.Table.Rows.Count + 1);
            dialogs.Asked.ShouldContain(T("Reports.Export") + ": sys.schema_object_overview.csv");

            // The slow log, a page at a time; the general log; the error log where the server keeps it in a table.
            u.PickScrolling(T("Reports.Report"), T("Reports.SlowLog"));
            await Until(() => reports.IsLog && reports.Table.Rows.Count == MySqlReportsViewModel.PageSize, "the first page of the slow log");
            reports.CanGoForward.ShouldBeTrue();
            u.Find<TextBlock>(string.Format(System.Globalization.CultureInfo.InvariantCulture, T("Reports.Page"), 1)).ShouldNotBeNull();
            u.Click(u.Find<Button>(T("Reports.Next")));
            await Until(() => reports.Page == 1 && !reports.IsBusy, "the second page");
            u.Click(u.Find<Button>(T("Reports.Previous")));
            await Until(() => reports.Page == 0 && !reports.IsBusy, "the first page again");
            u.PickScrolling(T("Reports.Report"), T("Reports.GeneralLog"));
            await Until(() => reports.Table.Columns.Contains("command_type") && reports.Table.Rows.Count > 0, "the general log");
            if (!my.IsMariaDb && my.Version >= new Version(8, 0, 22))
            {
                u.PickScrolling(T("Reports.Report"), T("Reports.ErrorLog"));
                await Until(() => reports.Table.Columns.Contains("SUBSYSTEM") && reports.Table.Rows.Count > 0, "the error log");
            }
            else
            {
                reports.Reports.Select(r => r.Title).ShouldNotContain(T("Reports.ErrorLog"));
            }

            // An installer script for the sys schema, DELIMITER changes and all.
            dialogs.Files.Enqueue([installer]);
            u.Click(u.Find<Button>(T("Reports.InstallSys")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => reports.Status == string.Format(System.Globalization.CultureInfo.InvariantCulture, T("Admin.Done"), 2) || reports.StatusIsError, "the installer");
            reports.StatusIsError.ShouldBeFalse(reports.Status);
            (await my.ScalarAsync("SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = 'sys' AND ROUTINE_NAME = 'dude_probe_proc'")).ShouldBe(1L);
            h.Screenshot("mysql-reports");
        }
        finally
        {
            await my.ExecuteAsync("SET GLOBAL general_log = 0");
            await my.ExecuteAsync("DROP VIEW IF EXISTS sys.dude_probe");
            await my.ExecuteAsync("DROP PROCEDURE IF EXISTS sys.dude_probe_proc");
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0046")]
    public async Task Tables_are_optimized_checked_analyzed_repaired_and_checksummed()
    {
        using var h = new Harness();
        var u = new User(h);
        var maintenance = await Open<MySqlMaintenanceViewModel>(h, u, "Explorer.TableMaintenance");
        await Until(() => maintenance.Databases.Count > 0 && !maintenance.IsBusy, "the databases");
        u.Pick(T("DataSource.Database"), "shop");
        await Until(() => maintenance.Tables.Any(t => t.Name == "customers"), "the tables of shop");
        u.Click(u.Find<Button>(T("Monitor.Refresh")));
        await Until(() => !maintenance.IsBusy && maintenance.Tables.Any(t => t.Name == "customers"), "the tables read again");

        // Nothing ticked says so; all and none tick every table.
        u.Click(u.Find<Button>("OPTIMIZE"));
        maintenance.Status.ShouldBe(T("Maintenance.NoTables"));
        u.Click(u.Find<Button>(T("Maintenance.All")));
        maintenance.Tables.ShouldAllBe(t => t.IsChecked);
        u.Click(u.Find<Button>(T("Maintenance.None")));
        maintenance.Tables.ShouldAllBe(t => !t.IsChecked);
        u.Check("customers");
        u.Check("orders");

        async Task Run(string button, string statement)
        {
            u.Click(u.Find<Button>(button));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => maintenance.Status == statement || maintenance.StatusIsError, button);
            maintenance.StatusIsError.ShouldBeFalse(maintenance.Status);
            maintenance.Results.Rows.Select(r => r[0]).ShouldContain("shop.customers");
        }

        u.Check(T("Maintenance.Local"));
        await Run("OPTIMIZE", "OPTIMIZE NO_WRITE_TO_BINLOG TABLE `shop`.`customers`, `shop`.`orders`");
        maintenance.Results.Columns.ShouldContain("Msg_text");
        await Run("ANALYZE", "ANALYZE NO_WRITE_TO_BINLOG TABLE `shop`.`customers`, `shop`.`orders`");
        u.Check(T("Maintenance.Local"), false);
        u.Pick(T("Maintenance.CheckMode"), "QUICK");
        await Run("CHECK", "CHECK TABLE `shop`.`customers`, `shop`.`orders` QUICK");
        maintenance.Results.Rows.ShouldContain(r => r[1] == "check" && r[3] == "OK");
        u.Check(T("Maintenance.Extended"));
        await Run("REPAIR", "REPAIR TABLE `shop`.`customers`, `shop`.`orders` EXTENDED");
        await Run("CHECKSUM", "CHECKSUM TABLE `shop`.`customers`, `shop`.`orders`");
        maintenance.Results.Columns.ShouldBe(["Table", "Checksum"]);
        u.Find<DataGrid>(T("Maintenance.Results")).ShouldNotBeNull();
        h.Screenshot("mysql-maintenance");
    }

    [AvaloniaFact]
    [Feature("MONI-0051", "MONI-0052", "MONI-0056")]
    public async Task A_plan_colours_access_types_labels_keys_and_switches_views_and_engine_formats()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(my.Add(h));
        u.Write(h, console, "SELECT o.total, c.name FROM shop.orders o IGNORE INDEX (customer_id) JOIN shop.customers c ON c.id = o.customer_id WHERE c.id = 2");
        u.Click(h.In<Button>(console, T("Console.Explain")));
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is not null), "the plan");
        var plan = console.Results.Single(r => r.Plan is not null).Plan!;

        // Full scans red, single-row lookups blue; each box names its table and key.
        plan.All.First(r => r.AccessType == "ALL").AccessColor.ShouldBe("#CF222E");
        var keyed = plan.All.First(r => r.Node.Index is not null);
        keyed.AccessColor.ShouldBeOneOf("#1F6FEB", "#2DA44E"); // a unique or plain index lookup, as the engine chooses
        keyed.BoxLabel.ShouldContain("key " + keyed.Node.Index);
        plan.All.Where(r => r.AccessType is null).ShouldAllBe(r => r.AccessColor == null);

        // The drop-down switches between the diagram and the table; the engine's own formats replace the raw text.
        u.Pick(h.In<ComboBox>(console, T("Plan.View")), T("Plan.Diagram"));
        plan.ViewIndex.ShouldBe(1);
        h.In<TabControl>(console, "PlanTabs").SelectedIndex.ShouldBe(1);
        h.Screenshot("mysql-plan-diagram");
        u.Pick(h.In<ComboBox>(console, T("Plan.View")), T("Plan.Table"));
        h.In<TabControl>(console, "PlanTabs").SelectedIndex.ShouldBe(3);
        u.Click(h.In<TabItem>(console, T("Plan.Text")));
        plan.View!.Label.ShouldBe(T("Plan.Text"));
        u.Pick(h.In<ComboBox>(console, T("Plan.Format")), "TRADITIONAL");
        await Until(() => plan.RawText.Contains("select_type", StringComparison.Ordinal), "the traditional plan");
        plan.ViewIndex.ShouldBe(7);
        plan.RawText.ShouldContain(keyed.AccessType!);
        if (plan.EngineFormats.Contains("TREE"))
        {
            u.Pick(h.In<ComboBox>(console, T("Plan.Format")), "TREE");
            await Until(() => plan.RawText.StartsWith("->", StringComparison.Ordinal), "the tree plan");
        }

        u.Pick(h.In<ComboBox>(console, T("Plan.Format")), "JSON");
        await Until(() => plan.RawText.Contains("\"query_block\"", StringComparison.Ordinal), "the JSON plan");
    }

    [AvaloniaFact]
    [Feature("ADMN-0050")]
    public async Task A_session_shows_its_thread_metadata_locks_and_client_attributes()
    {
        using var h = new Harness();
        var u = new User(h);

        // Another client holds a table's metadata lock in an open transaction.
        await using var holder = new MySqlConnector.MySqlConnection(my.ConnectionString() + ";Application Name=lock-holder");
        await holder.OpenAsync(TestContext.Current.CancellationToken);
        await using (var begin = new MySqlConnector.MySqlCommand("START TRANSACTION; SELECT count(*) FROM audit;", holder))
        {
            await begin.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var id = holder.ServerThread.ToString(CultureInfo.InvariantCulture);
        var sessions = await Open<SessionsDocumentViewModel>(h, u, "Explorer.Sessions");
        await Until(() => sessions.Sessions.Any(s => s.Id == id), "the lock holder");
        u.Click(u.Find<TextBlock>(id));
        u.Click(u.Find<TabItem>(T("Monitor.DetailsTab")));
        if (my.IsMariaDb)
        {
            // MariaDB starts with performance_schema off: the details stay empty rather than failing.
            await Until(() => !sessions.IsBusy, "the details");
            sessions.StatusIsError.ShouldBeFalse(sessions.Status);
            return;
        }

        await Until(() => sessions.Thread.Rows.Any(r => r[0] == "PROCESSLIST_ID" && r[1] == id), "the thread details");
        if (my.AtLeast(new Version(8, 0), null))
        {
            sessions.MetadataLocks.Rows.ShouldContain(r => r[2] == "audit" && r[5] == "GRANTED"); // 5.7 ships with the MDL instrument off
        }
        sessions.Attributes.Rows.ShouldContain(r => r[0] == "program_name" && r[1] == "lock-holder");

        h.Screenshot("mysql-session-details");

        // Picking DUDE's own session reads its details instead.
        u.Click(u.Find<TabItem>(T("Monitor.SessionsTab")));
        var own = sessions.Sessions.First(s => s.Id != id).Id;
        u.Click(u.Find<TextBlock>(own));
        await Until(() => sessions.Thread.Rows.Any(r => r[0] == "PROCESSLIST_ID" && r[1] == own), "the other session's details");
    }

    [AvaloniaFact]
    [Feature("MONI-0048")]
    public async Task Performance_schema_instruments_and_consumers_are_switched_all_at_once_or_one_by_one()
    {
        using var h = new Harness();
        var u = new User(h);
        var setup = await Open<MySqlPerformanceSetupViewModel>(h, u, "Explorer.PerformanceSetup");
        await Until(() => setup.Consumers.Count > 0 || !setup.IsAvailable, "the setup");
        u.Click(u.Find<Button>(T("Monitor.Refresh")));
        await Until(() => !setup.IsBusy && (setup.Consumers.Count > 0 || !setup.IsAvailable), "the setup read again");
        if (!setup.IsAvailable)
        {
            // MariaDB images start with performance_schema off: the tab says how to turn it on.
            u.Find<TextBlock>(T("PerfSetup.Off")).IsEffectivelyVisible.ShouldBeTrue();
            return;
        }

        const string Instrument = "wait/io/file/sql/binlog";
        const string Consumer = "events_waits_history_long";
        async Task<string> Instrumented(string column) => (string)(await my.ScalarAsync($"SELECT {column} FROM performance_schema.setup_instruments WHERE NAME = '{Instrument}'"))!;
        async Task<string> Consuming() => (string)(await my.ScalarAsync($"SELECT ENABLED FROM performance_schema.setup_consumers WHERE NAME = '{Consumer}'"))!;
        async Task<long> Enabled() => Convert.ToInt64(await my.ScalarAsync("SELECT COUNT(*) FROM performance_schema.setup_instruments WHERE ENABLED = 'YES'"), CultureInfo.InvariantCulture);
        var restore = await PerformanceSchemaRestoreAsync();
        try
        {
            setup.Summary.ShouldNotBeEmpty();
            setup.Instruments.Count.ShouldBe(MySqlPerformanceSetupViewModel.MaxShown);
            u.TypeInto(u.Find<TextBox>(T("PerfSetup.Filter")), "wait/io/file/sql/bin");
            await Until(() => setup.Instruments.Any(i => i.Name == Instrument), "the filtered instruments");
            setup.Instruments.ShouldAllBe(i => i.Name.Contains("wait/io/file/sql/bin", StringComparison.Ordinal));
            var instrument = setup.Instruments.Single(i => i.Name == Instrument);
            var wasOn = instrument.Enabled;
            u.Click(u.Find<CheckBox>(instrument.EnabledName));
            u.Click(u.Find<CheckBox>(instrument.TimedName));
            var consumer = setup.Consumers.Single(c => c.Name == Consumer);
            var consumed = consumer.Enabled;
            u.Click(u.Find<CheckBox>(consumer.EnabledName));
            setup.Statements().Count.ShouldBe(2);
            u.Click(u.Find<Button>(T("PerfSetup.Apply")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => setup.Status == string.Format(CultureInfo.InvariantCulture, T("Admin.Done"), 2), "the changes");
            (await Instrumented("ENABLED")).ShouldBe(wasOn ? "NO" : "YES");
            (await Consuming()).ShouldBe(consumed ? "NO" : "YES");
            h.Screenshot("mysql-performance-setup");

            u.Click(u.Find<Button>(T("PerfSetup.AllOff")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => setup.Consumers.All(c => !c.Enabled), "everything off");
            (await Instrumented("ENABLED")).ShouldBe("NO"); // only the server's always-on memory instruments stay
            (await Enabled()).ShouldBeLessThan(100);
            u.Click(u.Find<Button>(T("PerfSetup.AllOn")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => setup.Consumers.All(c => c.Enabled), "everything on");
            (await Instrumented("TIMED")).ShouldBe("YES");
        }
        finally
        {
            try
            {
                u.Click(u.Find<Button>(T("PerfSetup.Defaults")));
                u.Click(u.Find<Button>("ConfirmYes"));
                await Until(() => setup.Consumers.Any(c => !c.Enabled), "the defaults");
                (await Consuming()).ShouldBe("NO");
                (await Enabled()).ShouldBeGreaterThan(0);
            }
            finally
            {
                await my.ExecuteAsync(restore); // exactly as before, for the other tests on this server
            }
        }
    }

    /// <summary>The statements that put performance_schema's instruments and consumers back as they are now.</summary>
    private async Task<string> PerformanceSchemaRestoreAsync()
    {
        await using var connection = new MySqlConnector.MySqlConnection(my.ConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        async Task<List<string[]>> Read(string sql)
        {
            await using var command = new MySqlConnector.MySqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            var rows = new List<string[]>();
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetValue(i)?.ToString() ?? string.Empty)]);
            }

            return rows;
        }

        static string Names(IEnumerable<string[]> rows) => string.Join(", ", rows.Select(r => "'" + r[0] + "'"));
        var statements = new List<string>();
        foreach (var group in (await Read("SELECT NAME, ENABLED, IFNULL(TIMED, 'NO') FROM performance_schema.setup_instruments")).GroupBy(r => (r[1], r[2])))
        {
            statements.Add($"UPDATE performance_schema.setup_instruments SET ENABLED = '{group.Key.Item1}', TIMED = '{group.Key.Item2}' WHERE NAME IN ({Names(group)})");
        }

        foreach (var group in (await Read("SELECT NAME, ENABLED FROM performance_schema.setup_consumers")).GroupBy(r => r[1]))
        {
            statements.Add($"UPDATE performance_schema.setup_consumers SET ENABLED = '{group.Key}' WHERE NAME IN ({Names(group)})");
        }

        return string.Join(";\n", statements);
    }

    [AvaloniaFact]
    [Feature("MONI-0038", "MONI-0050")]
    public async Task A_profiled_run_adds_its_stage_profile_statement_statistics_and_session_counters()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(my.Add(h));
        u.Click(h.In<Avalonia.Controls.Primitives.ToggleButton>(console, T("Console.Options")));
        u.Click(h.In<CheckBox>(console, T("Console.QueryStatisticsOption")));
        console.QueryStatistics.ShouldBeTrue();
        u.Write(h, console, "SELECT name FROM customers ORDER BY name;\nSELECT count(*) FROM orders WHERE total > 100;");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Title == T("Console.SessionStatus")), "the statistics");

        var profile = console.Results.Single(r => r.Title == T("Console.Profile"));
        profile.Rows.ShouldContain(r => (string)r[0]! == "executing" || (string)r[0]! == "Sending data");
        profile.Magics[2]!.Kind.ShouldBe(Dude.Tools.Grid.MagicKind.Progress);
        profile.Rows.Sum(r => (double)r[2]!).ShouldBeInRange(99, 101);
        var counters = console.Results.Single(r => r.Title == T("Console.SessionStatus"));
        counters.Rows.ShouldContain(r => (string)r[0]! == "Handler_read_first" || (string)r[0]! == "Select_scan");
        if (!my.IsMariaDb)
        {
            // performance_schema keeps each statement's time, rows and scans; the slowest fills its bar.
            var statements = console.Results.Single(r => r.Title == T("Console.QueryStatistics"));
            statements.Rows.Count.ShouldBe(2, string.Join(" // ", statements.Rows.Select(r => r[0])));
            statements.Rows[0][0].ShouldBe("SELECT name FROM customers ORDER BY name");
            statements.Rows.Max(r => (double)r[2]!).ShouldBe(100);
            ((double)statements.Rows[1][5]!).ShouldBeGreaterThan(0); // rows examined
        }

        u.ResultTab(h, console, T("Console.Profile"));
        h.Screenshot("mysql-query-profile");

        // Off again: the next run adds no statistics.
        u.Click(h.In<CheckBox>(console, T("Console.QueryStatisticsOption")));
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count == 2, "the plain run");
        console.Results.ShouldNotContain(r => r.Title == T("Console.Profile"));
    }

    [AvaloniaFact]
    [Feature("ADMN-0052", "CONN-0240")]
    public async Task The_server_is_stopped_started_and_checked_with_custom_commands_and_a_startup_log()
    {
        using var h = new Harness();
        var u = new User(h);
        var control = await Open<MySqlServerControlViewModel>(h, u, "Explorer.ServerControl");
        u.Click(u.Find<TabItem>(T("Control.SettingsTab")));

        // Over SSH the host, port, user and key are asked for; here the commands run on this computer (the server is a container).
        u.Pick(T("Control.Where"), T("Control.Ssh"));
        u.TypeInto(u.Find<TextBox>(T("Control.SshHost")), "db.example.com");
        u.Number(T("Control.SshPort"), 2222);
        u.TypeInto(u.Find<TextBox>(T("Control.SshUser")), "admin");
        u.TypeInto(u.Find<TextBox>(T("Control.SshKey")), "~/.ssh/id_ed25519");
        control.Settings().ShouldBe(control.Settings() with { Host = Dude.Tools.Admin.ControlHost.Ssh, SshHost = "db.example.com", SshPort = 2222, SshUser = "admin", SshKey = "~/.ssh/id_ed25519" });
        u.Pick(T("Control.Where"), T("Control.Local"));
        u.TryFind<TextBox>(T("Control.SshHost")).ShouldBeNull();
        u.TypeInto(u.Find<TextBox>(T("Control.StartCommand")), $"docker unpause {my.Name} && echo started");
        u.TypeInto(u.Find<TextBox>(T("Control.StopCommand")), $"docker pause {my.Name}");
        u.TypeInto(u.Find<TextBox>(T("Control.StatusCommand")), $"docker inspect -f '{{{{.State.Paused}}}}' {my.Name} | grep -q false");
        u.Click(u.Find<Button>(T("Control.SaveSettings")));
        control.Status.ShouldBe(T("Control.Saved"));
        h.Services.SavedTasks.Defaults($"server-control:{control.Source.Id:N}")["start"].ShouldStartWith("docker unpause");

        u.Click(u.Find<Button>(T("Control.CheckStatus")));
        await Until(() => control.IsServerRunning == true, "the running state");
        control.State.ShouldBe(T("Control.Running"));
        try
        {
            u.Click(u.Find<Button>(T("Control.Stop")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => control.IsServerRunning == false, "the stopped state");
            control.State.ShouldBe(T("Control.Stopped"));
            u.Click(u.Find<Button>(T("Control.Start")));
            await Until(() => control.IsServerRunning == true, "the started state");
            (await my.ScalarAsync("SELECT 1")).ShouldBe(1L);
        }
        finally
        {
            await System.Diagnostics.Process.Start("docker", ["unpause", my.Name]).WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        // The log keeps each command with its output and exit code.
        u.Click(u.Find<TabItem>(T("Control.LogTab")));
        control.Log.ShouldContain(l => l.EndsWith($"$ docker pause {my.Name}", StringComparison.Ordinal));
        control.Log.ShouldContain(l => l.EndsWith($"$ docker unpause {my.Name} && echo started", StringComparison.Ordinal));
        control.Log.ShouldContain("started");
        u.Click(u.Find<ListBox>(T("Control.Log")));
        control.Log.ShouldContain(string.Format(CultureInfo.InvariantCulture, T("Control.ExitCode"), 0));
        h.Screenshot("mysql-server-control");
        u.Click(u.Find<Button>(T("Control.ClearLog")));
        control.Log.ShouldBeEmpty();

        // An empty command is refused; a command that fails is reported with its exit code.
        u.Click(u.Find<TabItem>(T("Control.SettingsTab")));
        u.TypeInto(u.Find<TextBox>(T("Control.StartCommand")), " ");
        u.Click(u.Find<Button>(T("Control.Start")));
        control.Status.ShouldBe(T("Control.NoCommand"));
        u.TypeInto(u.Find<TextBox>(T("Control.StartCommand")), "exit 3");
        u.Click(u.Find<Button>(T("Control.Start")));
        await Until(() => control.Status == string.Format(CultureInfo.InvariantCulture, T("Control.ExitCode"), 3), "the failure");
        control.StatusIsError.ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("ADMN-0053")]
    public async Task The_options_file_is_edited_by_category_with_search_and_option_groups()
    {
        using var h = new Harness();
        var u = new User(h);
        var folder = DumpFolder();
        var file = Path.Combine(folder, "my.cnf");
        await File.WriteAllTextAsync(file, """
            # Server options
            [client]
            port = 3306

            [mysqld]
            datadir = /var/lib/mysql
            log-bin
            max_connections = 151 # default
            custom_tuning = 5
            !includedir /etc/mysql/conf.d/
            """, TestContext.Current.CancellationToken);
        var control = await Open<MySqlServerControlViewModel>(h, u, "Explorer.ServerControl");
        u.Click(u.Find<TabItem>(T("Control.SettingsTab")));
        u.TypeInto(u.Find<TextBox>(T("Control.OptionsFile")), file);
        u.Click(u.Find<TabItem>(T("Options.Tab")));
        u.Click(u.Find<Button>(T("Options.Load")));
        await Until(() => control.IsFileLoaded, "the options file");
        control.Group.ShouldBe("mysqld");
        control.Groups.ShouldContain("client");

        // Networking: change a value; Replication: unset an option; Other: the options the catalogue does not know.
        u.Click(u.Find<TabItem>(T("Options.Category.Networking")));
        u.TypeInto(u.Find<TextBox>(string.Format(CultureInfo.InvariantCulture, T("Options.ValueOf"), "max_connections")), "300");
        u.Click(u.Find<TabItem>(T("Options.Category.Replication")));
        u.Click(u.Find<CheckBox>(string.Format(CultureInfo.InvariantCulture, T("Options.SetOf"), "log-bin")));
        u.Click(u.Find<TabItem>(T("Options.Category.Other")));
        u.Find<TextBox>(string.Format(CultureInfo.InvariantCulture, T("Options.ValueOf"), "custom_tuning")).Text.ShouldBe("5");

        // Search narrows every category; typing a value sets the option.
        u.TypeInto(u.Find<TextBox>(T("Options.Search")), "buffer_pool_size");
        u.Click(u.Find<TabItem>(T("Options.Category.InnoDb")));
        control.Categories.Single(c => c.Category == Dude.Tools.Admin.OptionCategory.InnoDb).Visible.Select(r => r.Name).ShouldBe(["innodb_buffer_pool_size"]);
        u.TypeInto(u.Find<TextBox>(string.Format(CultureInfo.InvariantCulture, T("Options.ValueOf"), "innodb_buffer_pool_size")), "256M");
        h.Screenshot("mysql-options-file");
        u.Click(u.Find<Button>(T("Options.Save")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => control.Status == string.Format(CultureInfo.InvariantCulture, T("Options.Saved"), file), "the saved file");
        var text = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        text.ShouldContain("max_connections = 300");
        text.ShouldNotContain("log-bin");
        text.ShouldContain("innodb_buffer_pool_size = 256M");
        text.ShouldContain("!includedir /etc/mysql/conf.d/");
        text.ShouldContain("# Server options");

        // Another group: the client's options, and a new one added by name.
        u.TypeInto(u.Find<TextBox>(T("Options.Search")), string.Empty);
        u.Pick(T("Options.Group"), "client");
        u.Click(u.Find<TabItem>(T("Options.Category.General")));
        u.Find<TextBox>(string.Format(CultureInfo.InvariantCulture, T("Options.ValueOf"), "port")).Text.ShouldBe("3306");
        u.Click(u.Find<Button>(T("Options.Add")));
        u.Answer("default-character-set");
        u.Click(u.Find<TabItem>(T("Options.Category.Other")));
        u.TypeInto(u.Find<TextBox>(string.Format(CultureInfo.InvariantCulture, T("Options.ValueOf"), "default-character-set")), "utf8mb4");
        u.Click(u.Find<Button>(T("Options.Save")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => File.ReadAllText(file).Contains("default-character-set = utf8mb4", StringComparison.Ordinal), "the client option");
        File.ReadAllText(file).IndexOf("default-character-set", StringComparison.Ordinal).ShouldBeLessThan(File.ReadAllText(file).IndexOf("[mysqld]", StringComparison.Ordinal));

        // Nothing changed: nothing to write.
        u.Click(u.Find<Button>(T("Options.Save")));
        control.Status.ShouldBe(T("Admin.NoChanges"));
    }
}
