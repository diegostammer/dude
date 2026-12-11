using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.Controls;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Backup;
using Dude.Sdk.Connections;
using Dude.Sdk.Drivers;
using Dude.Sdk.Metadata;
using Dude.Sdk.Monitoring;
using Dude.Sdk.Plans;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>The MySQL and MariaDB tools' edge cases that need no server: empty selections, missing counters, other engines.</summary>
public class MySqlToolsUnitTests
{
    private static DataSource MySql(Harness h, string name = "My") =>
        h.Services.DataSources.Save(new DataSource { Name = name, DriverId = "mysql", Host = "localhost", Port = 1, Database = "shop", User = "root" });

    [AvaloniaFact]
    public void Plan_rows_colour_every_access_type_and_engine_formats_need_a_choice_and_an_explainer()
    {
        PlanRowViewModel Row(string? type, string key = "type")
        {
            var node = new PlanNode("Table");
            if (type is not null)
            {
                node.Details[key] = type;
            }

            return new PlanRowViewModel(node, 0, false);
        }

        Row("system").AccessColor.ShouldBe("#1F6FEB");
        Row("const", "access_type").AccessColor.ShouldBe("#1F6FEB");
        Row("eq_ref").AccessColor.ShouldBe("#1F6FEB");
        foreach (var type in new[] { "ref", "ref_or_null", "fulltext", "unique_subquery", "index_subquery" })
        {
            Row(type).AccessColor.ShouldBe("#2DA44E");
        }

        Row("range").AccessColor.ShouldBe("#BF8700");
        Row("index_merge").AccessColor.ShouldBe("#BF8700");
        Row("index").AccessColor.ShouldBe("#E8743B");
        Row("ALL").AccessColor.ShouldBe("#CF222E");
        Row("unknown").AccessColor.ShouldBeNull();
        Row(null).AccessType.ShouldBeNull();

        var plain = new PlanViewModel(new QueryPlan(new PlanNode("Seq Scan"), "plan", "text"));
        plain.HasEngineFormats.ShouldBeFalse();
        plain.EngineFormat = "JSON"; // nobody explains it again
        plain.RawText.ShouldBe("plan");
        var failing = new PlanViewModel(new QueryPlan(new PlanNode("Table"), "{}", "json")) { EngineFormats = ["JSON"], ExplainAs = _ => throw new InvalidOperationException("gone") };
        failing.EngineFormat = "JSON";
        failing.RawText.ShouldBe("gone");
        failing.EngineFormat = null;
        failing.RawText.ShouldBe("gone");
    }

    [AvaloniaFact]
    public void Plans_offer_the_engine_formats_its_product_and_version_have()
    {
        var plan = new QueryPlan(new PlanNode("Table"), "{}", "json");
        PlanViewModel Of(string product, Version version, bool analyze = false) => QueryConsoleViewModel.PlanOf(plan, FakeSession.For(product, version), "SELECT 1", analyze);

        Of("PostgreSQL", new Version(17, 0)).HasEngineFormats.ShouldBeFalse();
        Of("MySQL", new Version(8, 4), analyze: true).HasEngineFormats.ShouldBeFalse();
        Of("MySQL", new Version(8, 4)).EngineFormats.ShouldBe(["JSON", "TRADITIONAL", "TREE"]);
        Of("MySQL", new Version(8, 0, 15)).EngineFormats.ShouldBe(["JSON", "TRADITIONAL"]);
        Of("MariaDB", new Version(11, 4)).EngineFormats.ShouldBe(["JSON", "TRADITIONAL"]);
    }

    [AvaloniaFact]
    public void Text_tables_show_values_and_counters_read_as_numbers()
    {
        MySqlQueries.Text(new NoText()).ShouldBeEmpty();
        MySqlQueries.Text("x").ShouldBe("x");
        var values = new Dictionary<string, string> { ["n"] = "12.5", ["t"] = "text" };
        MySqlQueries.Number(values, "n").ShouldBe(12.5);
        MySqlQueries.Number(values, "t").ShouldBe(0);
        MySqlQueries.Number(values, "missing").ShouldBe(0);

        var grid = new TextTableGrid { Table = new TextTable(["a"], [["1"]]), SelectedRows = new List<object>() };
        grid.Columns.Count.ShouldBe(1);
        grid.Table = null;
        grid.Columns.ShouldBeEmpty();
        grid.SelectedRows.ShouldNotBeNull().Count.ShouldBe(0);
    }

    [AvaloniaFact]
    public void The_status_page_reads_replicas_of_both_spellings_and_servers_without_counters()
    {
        using var h = new Harness();
        var status = new ServerStatusViewModel(h.Services, MySql(h));
        var none = new Dictionary<string, string>();
        status.Show(none, none, new Dictionary<string, string> { ["Source_Host"] = "primary", ["Source_Port"] = "3306" }, DateTime.UtcNow);
        string Source() => status.Sections[3].Rows.Single(r => r.Name == T("Status.Source")).Value;
        Source().ShouldBe("primary:3306");
        status.Sections[4].Rows.ShouldContain(r => r.Name == "default_authentication_plugin");
        status.Tiles[3].Value.ShouldStartWith("0");
        status.Tiles[4].Value.ShouldStartWith("100");

        status.Show(new Dictionary<string, string> { ["authentication_policy"] = "*" }, none, new Dictionary<string, string> { ["Master_Host"] = "old", ["Master_Port"] = "3307" }, DateTime.UtcNow);
        Source().ShouldBe("old:3307");
        status.Sections[4].Rows.ShouldContain(r => r.Name == "authentication_policy");
        status.Show(none, none, new Dictionary<string, string> { ["Channel_Name"] = string.Empty }, DateTime.UtcNow);
        Source().ShouldBe("–:");

        var dashboard = new PerformanceDashboardViewModel(h.Services, MySql(h, "Other"));
        dashboard.Show(none, DateTime.UtcNow);
        dashboard.Commands.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public void The_variables_browser_does_nothing_without_a_selection_a_group_or_a_listener()
    {
        using var h = new Harness();
        var variables = new ServerVariablesViewModel(h.Services, MySql(h));
        variables.SetStatement().ShouldBeNull();
        variables.ApplyCommand.Execute(null);
        variables.ResetPersistedCommand.Execute(null);
        variables.CopySelected();
        variables.CopyAll(); // nobody listens
        variables.Selected = new ServerVariableRow(new ServerVariable("port", "3306"), false);
        variables.CopySelected();
        variables.Selected = null;
        variables.RemoveFromGroup();
        variables.DeleteGroup();

        var copied = new List<string>();
        variables.CopyRequested += (_, text) => copied.Add(text);
        variables.CopySelected();
        copied.ShouldBeEmpty();

        var row = new ServerVariableRow(new ServerVariable("sql_mode", "STRICT", "session") { Category = "General" }, false);
        row.Scope.ShouldBe("session");
        (row.Category, row.PersistedText, new ServerVariableRow(new ServerVariable("x", "1"), true).Category).ShouldBe(("General", string.Empty, string.Empty));
        variables.Selected = row;
        variables.RemoveFromGroup(); // not one of the user's groups
        variables.ResetPersistedCommand.Execute(null); // not persisted
        variables.Scope = variables.Scopes[0];
        variables.NewValue = string.Empty;
        variables.SetStatement().ShouldBe("SET SESSION sql_mode = ''");
        variables.NewValue = "DEFAULT";
        variables.SetStatement().ShouldBe("SET SESSION sql_mode = DEFAULT");
        variables.NewValue = "off";
        variables.SetStatement().ShouldBe("SET SESSION sql_mode = off");
        variables.NewValue = "on";
        variables.SetStatement().ShouldBe("SET SESSION sql_mode = on");
        variables.NewValue = "1e3";
        variables.Scope = variables.Scopes[2];
        variables.SetStatement().ShouldBe("SET PERSIST sql_mode = 1e3");
    }

    [AvaloniaFact]
    public void Maintenance_statements_follow_the_options_and_reports_split_scripts_without_a_last_delimiter()
    {
        using var h = new Harness();
        var maintenance = new MySqlMaintenanceViewModel(h.Services, MySql(h, "Maintained"), "shop");
        maintenance.Statement(MaintenanceOperation.Check).ShouldBeNull();
        maintenance.Tables.Add(new GrantChoice("t", true));
        maintenance.Statement(MaintenanceOperation.Check).ShouldBe("CHECK TABLE `shop`.`t`");
        maintenance.CheckMode = "QUICK";
        maintenance.Statement(MaintenanceOperation.Check).ShouldBe("CHECK TABLE `shop`.`t` QUICK");
        maintenance.Statement(MaintenanceOperation.Repair).ShouldBe("REPAIR TABLE `shop`.`t`");
        maintenance.ExtendedRepair = true;
        maintenance.Local = true;
        maintenance.Statement(MaintenanceOperation.Repair).ShouldBe("REPAIR NO_WRITE_TO_BINLOG TABLE `shop`.`t` EXTENDED");
        maintenance.Statement(MaintenanceOperation.Checksum).ShouldBe("CHECKSUM TABLE `shop`.`t`");

        MySqlReportsViewModel.ScriptStatements("DELIMITER $$\n$$\nSELECT 1$$\nDELIMITER ;\nSELECT 2").ShouldBe(["SELECT 1", "SELECT 2"]);

        var reports = new MySqlReportsViewModel(h.Services, MySql(h, "Other"));
        reports.CanGoForward.ShouldBeFalse();
        reports.NextPageCommand.Execute(null);
        reports.PreviousPageCommand.Execute(null);
        reports.Page.ShouldBe(0);
        reports.CopyQuery();
        reports.CopyRows(); // nobody listens
    }

    [AvaloniaFact]
    public void Server_control_keeps_its_ssh_host_and_shows_the_options_of_other_server_groups()
    {
        using var h = new Harness();
        var source = MySql(h);
        var control = new MySqlServerControlViewModel(h.Services, source) { SshHost = "db.example" };
        control.SaveSettings();
        new MySqlServerControlViewModel(h.Services, source).SshHost.ShouldBe("db.example");

        control.Group = "mysqld"; // no file read yet
        control.Changed().ShouldBeNull();
        control.AddOptionCommand.Execute(null); // nobody to ask
        control.Categories.ShouldAllBe(c => c.All.Count == 0);

        var file = Path.Combine(h.Root, "my.cnf");
        File.WriteAllText(file, "[mariadb]\nport = 3307\n[client]\nuser = me\n");
        control.OptionsFile = file;
        control.LoadOptionsCommand.Execute(null);
        Harness.Pump();
        control.IsFileLoaded.ShouldBeTrue();
        control.Group.ShouldBe("mysqld");
        control.Group = "mariadb";
        control.Categories.SelectMany(c => c.All).Count().ShouldBeGreaterThan(1, "a server group also offers the common options");
        control.Group = "server";
        control.Categories.SelectMany(c => c.All).Count().ShouldBeGreaterThan(1);
        control.Changed().ShouldBeNull("nothing changed");
        var row = control.Categories.SelectMany(c => c.All).First(r => !r.IsSet);
        row.IsSet = true;
        control.Changed().ShouldNotBeNull().ShouldContain("\n" + row.Name + "\n", Case.Sensitive, "an option without a value");
        row.IsSet = false;
        control.Group = null;
        control.Changed().ShouldBeNull();
        control.AddOptionCommand.Execute(null); // no group
        control.AskName = (_, _) => Task.FromResult<string?>(string.Empty);
        control.Group = "client";
        control.AddOptionCommand.Execute(null); // the name was not given
        control.Categories.SelectMany(c => c.All).Count().ShouldBe(1);
    }

    [AvaloniaFact]
    public async Task Backups_fall_back_to_a_format_the_product_has_and_offer_a_consistency_only_where_the_tools_do()
    {
        using var h = new Harness();
        var source = MySql(h);
        var backup = new BackupDocumentViewModel(h.Services, source);
        backup.Format = backup.Formats.Single(f => f.Value == DumpFormat.Directory);
        backup.ServerProduct = "MySQL";
        backup.Format.Value.ShouldBe(DumpFormat.Directory);
        backup.ServerProduct = "MariaDB";
        backup.Format.Value.ShouldBe(DumpFormat.Plain, "MariaDB's dump writes one file");
        backup.Consistencies.Select(c => c.Value).ShouldContain(DumpConsistency.LockAll);
        backup.ShowsConsistency.ShouldBeTrue();
        backup.Method = backup.Methods.Single(m => m.Value == BackupMethod.BuiltIn);
        backup.Consistencies.Select(c => c.Value).ShouldNotContain(DumpConsistency.LockAll);
        backup.ShowsConsistency.ShouldBeTrue();

        var restore = new RestoreDocumentViewModel(h.Services, source);
        restore.Format = restore.Formats.Single(f => f.Value == DumpFormat.Directory);
        restore.ServerProduct = "MySQL";
        restore.Format.Value.ShouldBe(DumpFormat.Directory);
        restore.ServerProduct = "MariaDB";
        restore.Format.Value.ShouldBe(DumpFormat.Plain);

        backup.Compression = null;
        var state = backup.CaptureState();
        state["compression"].ShouldBeEmpty();
        backup.RestoreState(new Dictionary<string, string> { ["compression"] = "x" });
        backup.Compression.ShouldBeNull();

        // Reopened tabs take the server's product from the explorer, when it has the data source and has connected.
        h.ViewModel.CreateDocument(BackupDocumentViewModel.KindName, $"{BackupDocumentViewModel.KindName}:{source.Id:N}").ShouldBeOfType<BackupDocumentViewModel>().ServerProduct.ShouldBeNull();
        h.ViewModel.Factory.Explorer.Rebuild();
        h.ViewModel.CreateDocument(RestoreDocumentViewModel.KindName, $"{RestoreDocumentViewModel.KindName}:{source.Id:N}").ShouldBeOfType<RestoreDocumentViewModel>().ServerProduct.ShouldBeNull();

        var outside = new DataSource { Name = "Outside", DriverId = "mysql", Host = "localhost", Port = 1 };
        var dump = Path.Combine(h.Root, "outside.sql");
        File.WriteAllText(dump, "SELECT 1;");
        (await h.ViewModel.ImportDumpAsync(dump, outside)).ShouldNotBeNull().ServerProduct.ShouldBeNull("a data source the explorer does not show");

        var pg = h.Services.DataSources.Save(new DataSource { Name = "Pg", Host = "localhost", Port = 5432, Database = "shop" });
        new RestoreDocumentViewModel(h.Services, pg).Format.Value.ShouldBe(DumpFormat.Custom);
        var postgres = new BackupDocumentViewModel(h.Services, pg);
        postgres.Consistencies.Select(c => c.Value).ShouldNotContain(DumpConsistency.LockAll, "pg_dump has no consistency switch");
        postgres.ShowsConsistency.ShouldBeFalse();
        h.Services.Drivers.Register(new PlainDriver());
        var plain = new BackupDocumentViewModel(h.Services, h.Services.DataSources.Save(new DataSource { Name = "Plain", DriverId = "plain", Host = "localhost", Port = 1 }));
        plain.ShowsConsistency.ShouldBeFalse("an engine without tools has nothing to choose");
    }

    [AvaloniaFact]
    public void Account_editing_does_nothing_without_an_account_and_reads_any_login_lock()
    {
        using var h = new Harness();
        var accounts = new MySqlUsersViewModel(h.Services, MySql(h));
        accounts.RolePresets[0].IsChecked = true; // no privileges listed yet
        accounts.RolePresets[0].IsChecked.ShouldBeFalse();
        accounts.Statements().ShouldBeEmpty();
        accounts.DropAccountCommand.Execute(null);
        accounts.ExpirePasswordCommand.Execute(null);
        accounts.RevokeAllCommand.Execute(null);
        accounts.NewSchemaPattern = " ";
        accounts.AddSchemaGrant();
        accounts.NewSchemaPattern = "shop";
        accounts.AddSchemaGrant();
        accounts.AddSchemaGrant(); // already there
        accounts.SchemaGrants.Count.ShouldBe(1);
        var copied = new List<string>();
        accounts.CopyRequested += (_, text) => copied.Add(text);
        accounts.CopyGenerated();
        copied.ShouldBeEmpty();

        MySqlUsersViewModel.LoginLock("{}").ShouldBe((0m, 1m));
        MySqlUsersViewModel.LoginLock("""{"Password_locking": {}}""").ShouldBe((0m, 1m));
        MySqlUsersViewModel.LoginLock("""{"Password_locking": {"failed_login_attempts": 3, "password_lock_time_days": -1}}""").ShouldBe((3m, 0m));
    }

    [AvaloniaFact]
    public void Connection_tiles_name_where_they_connect_and_skip_what_the_filter_leaves_out()
    {
        using var h = new Harness();
        var file = new DataSource { Name = "Local file", DriverId = "unknown", Host = string.Empty, Database = "/data/app.db" };
        var bare = new DataSource { Name = "/odd", Host = "db" };
        var trailing = new DataSource { Name = "odd/", Host = "db", User = "u", Port = 5432 };
        ConnectionTiles.Detail(file).ShouldBe("/data/app.db");
        ConnectionTiles.Detail(file with { Database = null }).ShouldBeEmpty();
        ConnectionTiles.Detail(bare).ShouldBe("db");
        ConnectionTiles.Detail(trailing).ShouldBe("u@db:5432");
        ConnectionTiles.Split(bare).ShouldBe((string.Empty, "/odd"));
        ConnectionTiles.Split(trailing).ShouldBe((string.Empty, "odd/"));
        var groups = ConnectionTiles.Groups([file, bare, trailing], string.Empty, h.Services.Drivers);
        groups.ShouldHaveSingleItem().HasTitle.ShouldBeFalse();
        groups[0].Tiles.Single(t => t.Source == file).Driver.ShouldBe("unknown", "a driver that is not installed shows its id");
        ConnectionTiles.Groups([file, bare], "nothing like it", h.Services.Drivers).ShouldBeEmpty();
        ConnectionTiles.Groups([file], "UNKNOWN", h.Services.Drivers).ShouldHaveSingleItem();

        var welcome = new WelcomeDocumentViewModel(h.Services);
        welcome.HasConnections.ShouldBeFalse();
        h.Services.DataSources.Save(file);
        welcome.HasConnections.ShouldBeTrue();
        welcome.OpenTileCommand.Execute(welcome.ConnectionGroups[0].Tiles[0]); // nobody opens it
    }

    [AvaloniaFact]
    public void Explorer_entries_for_mysql_need_a_mysql_source_selected()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        explorer.IsMySqlSource.ShouldBeFalse();
        explorer.IsNotMySqlSource.ShouldBeFalse();
        explorer.OpenServerStatus(); // nothing selected
        var node = new DataSourceNode(explorer, MySql(h));
        explorer.Selected = node;
        explorer.IsMySqlSource.ShouldBeTrue();
        explorer.OpenServerStatus(); // nobody listens
    }

    [AvaloniaFact]
    public void Administration_tabs_reopen_for_their_data_source_only()
    {
        using var h = new Harness();
        var source = MySql(h);
        var kinds = new[]
        {
            ServerStatusViewModel.KindName, ServerVariablesViewModel.KindName, PerformanceDashboardViewModel.KindName, MySqlReportsViewModel.KindName,
            MySqlServerControlViewModel.KindName, MySqlPerformanceSetupViewModel.KindName, MySqlMaintenanceViewModel.KindName, MySqlUsersViewModel.KindName,
        };
        foreach (var kind in kinds)
        {
            h.ViewModel.CreateDocument(kind, $"{kind}:{Guid.NewGuid():N}").ShouldBeNull(kind);
            h.ViewModel.CreateDocument(kind, $"{kind}:{source.Id:N}").ShouldNotBeNull(kind).Id.ShouldBe($"{kind}:{source.Id:N}");
        }

        // MySQL's accounts and the linked (Azure, GitHub) accounts are different tabs
        AccountsViewModel.KindName.ShouldNotBe(MySqlUsersViewModel.KindName);
        h.ViewModel.CreateDocument(MySqlUsersViewModel.KindName, $"{MySqlUsersViewModel.KindName}:{source.Id:N}").ShouldBeOfType<MySqlUsersViewModel>();

        var explorer = h.ViewModel.Factory.Explorer;
        explorer.Selected = null;
        var node = new DataSourceNode(explorer, source);
        var database = new DbObject(ObjectKind.Database, "shop");
        node.Adopt(database);
        h.ViewModel.OpenAdmin(MySqlMaintenanceViewModel.KindName, new DatabaseNode(node, database)).ShouldBeOfType<MySqlMaintenanceViewModel>().Database.ShouldBe("shop");
        h.ViewModel.OpenAdmin(MySqlMaintenanceViewModel.KindName, node).ShouldBeOfType<MySqlMaintenanceViewModel>();
        var table = database.Add(new DbObject(ObjectKind.Table, "orders"));
        h.ViewModel.OpenAdmin(MySqlMaintenanceViewModel.KindName, new ObjectNode(node, null, table)).ShouldBeOfType<MySqlMaintenanceViewModel>().Database.ShouldBe("shop");
    }

    [AvaloniaFact]
    public void Administration_views_without_their_document_do_nothing()
    {
        using var h = new Harness();
        foreach (var view in new Control[] { new MySqlMaintenanceView(), new MySqlPerformanceSetupView(), new MySqlReportsView(), new MySqlUsersView(), new PerformanceDashboardView(), new ServerStatusView() })
        {
            var window = new Window { Content = view };
            window.Show();
            Harness.Pump();
            window.Close();
        }

        var variables = new ServerVariablesView();
        var host = new Window { Content = variables, Width = 800, Height = 600 };
        host.Show();
        Harness.Pump();
        var u = new User(h);
        var grid = variables.GetVisualDescendants().OfType<DataGrid>().Single(g => g.Name == "VariablesGrid");
        void DoubleClick()
        {
            u.ClickAt(grid, new Avalonia.Point(5, 5));
            u.ClickAt(grid, new Avalonia.Point(5, 5));
        }

        DoubleClick(); // no document
        var status = new ServerVariablesViewModel(h.Services, MySql(h));
        status.VariableKind = status.Kinds[1];
        status.Selected = new ServerVariableRow(new ServerVariable("Uptime", "1"), false);
        variables.DataContext = status;
        DoubleClick(); // a counter is not edited
        variables.FindControl<TextBox>("NewValueBox")!.IsFocused.ShouldBeFalse();
        host.Close();
    }

    [AvaloniaFact]
    public void Status_dashboard_and_variables_take_both_sides_of_every_reading()
    {
        using var h = new Harness();
        var none = new Dictionary<string, string>();

        // Replicas of either spelling, a replica without a host, and no replica; buffer and hit rates with and without pages.
        var status = new ServerStatusViewModel(h.Services, MySql(h));
        string Source() => status.Sections[3].Rows.Single(r => r.Name == T("Status.Source")).Value;
        status.Show(none, none, none, DateTime.UtcNow);
        Source().ShouldBe(T("Status.NotReplica"));
        status.Show(none, none, new Dictionary<string, string> { ["Source_Host"] = "a", ["Source_Port"] = "1" }, DateTime.UtcNow);
        Source().ShouldBe("a:1");
        status.Show(none, none, new Dictionary<string, string> { ["Master_Host"] = "b", ["Master_Port"] = "2" }, DateTime.UtcNow);
        Source().ShouldBe("b:2");
        status.Show(none, none, new Dictionary<string, string> { ["Channel_Name"] = "c" }, DateTime.UtcNow);
        Source().ShouldBe("–:");
        var counters = new Dictionary<string, string>
        {
            ["Innodb_buffer_pool_pages_total"] = "100",
            ["Innodb_buffer_pool_pages_free"] = "25",
            ["Innodb_buffer_pool_read_requests"] = "200",
            ["Innodb_buffer_pool_reads"] = "20",
        };
        status.Show(none, counters, none, DateTime.UtcNow);
        status.Tiles[3].Value.ShouldStartWith("75");
        status.Tiles[4].Value.ShouldStartWith("90");

        var dashboard = new PerformanceDashboardViewModel(h.Services, MySql(h, "Dashboard"));
        dashboard.Show(none, DateTime.UtcNow);
        dashboard.Show(counters, DateTime.UtcNow.AddSeconds(1));

        // Variables: literal values, persisted resets, copies and the user's groups.
        var variables = new ServerVariablesViewModel(h.Services, MySql(h, "Variables")) { Confirm = (_, _) => Task.FromResult(false) };
        variables.Selected = new ServerVariableRow(new ServerVariable("sql_mode", "STRICT"), false);
        variables.Scope = variables.Scopes[0];
        foreach (var (value, expected) in new[] { ("", "''"), ("12", "12"), ("ON", "ON"), ("off", "off"), ("default", "default"), ("text", "'text'") })
        {
            variables.NewValue = value;
            variables.SetStatement().ShouldBe($"SET SESSION sql_mode = {expected}");
        }

        variables.ResetPersistedCommand.Execute(null); // not persisted
        variables.Selected = new ServerVariableRow(new ServerVariable("max_connections", "151"), true);
        variables.ResetPersistedCommand.Execute(null); // persisted: asked, and declined
        variables.Selected = null;
        variables.ResetPersistedCommand.Execute(null);
        var copied = new List<string>();
        variables.Selected = new ServerVariableRow(new ServerVariable("port", "3306"), false);
        variables.CopySelected();
        variables.CopyAll();
        variables.CopyRequested += (_, text) => copied.Add(text);
        variables.CopySelected();
        variables.CopyAll();
        variables.CopyAll();
        copied.ShouldBe(["port = 3306", string.Empty, string.Empty]);

        variables.Selected = null;
        variables.RemoveFromGroup();
        h.Services.SavedTasks.SetDefaults(ServerVariablesViewModel.GroupsKey, new Dictionary<string, string> { ["Mine"] = "port,max_connections" });
        variables.Selected = new ServerVariableRow(new ServerVariable("port", "3306"), false);
        variables.RemoveFromGroup(); // the shown group is not one of the user's
        variables.Group = "Mine";
        variables.IsCustomGroup.ShouldBeTrue();
        variables.Selected = new ServerVariableRow(new ServerVariable("port", "3306"), false);
        variables.RemoveFromGroup();
        h.Services.SavedTasks.Defaults(ServerVariablesViewModel.GroupsKey)["Mine"].ShouldBe("max_connections");
    }

    [AvaloniaFact]
    public async Task Backups_and_restores_take_both_sides_of_their_choices()
    {
        using var h = new Harness();
        h.Services.Drivers.Register(new PlainDriver());
        var pg = h.Services.DataSources.Save(new DataSource { Name = "Pg", Host = "127.0.0.1", Port = 1, Database = "shop", PasswordSource = PasswordSource.None });
        var plain = h.Services.DataSources.Save(new DataSource { Name = "Plain", DriverId = "plain", Host = "127.0.0.1", Port = 1 });

        // The command copies when someone listens.
        var backup = new BackupDocumentViewModel(h.Services, pg);
        backup.CommandText.ShouldNotBeEmpty();
        backup.CopyCommand();
        var copied = new List<string>();
        backup.CopyRequested += (_, text) => copied.Add(text);
        backup.CopyCommand();
        copied.ShouldHaveSingleItem();

        // Saved tasks: none chosen, one that is gone, one that is there.
        backup.SelectedTask = null;
        backup.DeleteTask();
        backup.SelectedTask = new Dude.Core.Tasks.SavedTask { Kind = backup.Kind, Name = "ghost" };
        backup.DeleteTask();
        var kept = new Dude.Core.Tasks.SavedTask { Kind = backup.Kind, Name = "nightly", DataSourceId = pg.Id };
        h.Services.SavedTasks.Save(kept);
        backup.SelectedTask = kept;
        backup.DeleteTask();
        h.Services.SavedTasks.For(backup.Kind).ShouldNotContain(t => t.Name == "nightly");

        // Cancelling before and after a run (the built-in backup fails on the closed port).
        backup.Cancel();
        backup.Method = backup.Methods[1];
        backup.FilePath = Path.Combine(h.Root, "shop.sql");
        await backup.Run();
        backup.Cancel();

        // Row options: only for a database backup of an engine whose dump writes rows its own ways.
        var mysql = new BackupDocumentViewModel(h.Services, MySql(h));
        mysql.ShowsRowOptions.ShouldBeTrue();
        var postgres = new BackupDocumentViewModel(h.Services, pg);
        postgres.ShowsRowOptions.ShouldBeFalse();
        postgres.Scope = postgres.Scopes[1];
        postgres.ShowsRowOptions.ShouldBeFalse();
        new BackupDocumentViewModel(h.Services, plain).ShowsRowOptions.ShouldBeFalse();

        // A chosen restore file sets the format: from its content, plain SQL for the built-in restore, nothing natively without tools.
        var dump = Path.Combine(h.Root, "shop.sql");
        File.WriteAllText(dump, "SELECT 1;");
        var restore = new RestoreDocumentViewModel(h.Services, pg) { FilePath = " " };
        restore.FilePath = dump;
        restore.Format.Value.ShouldBe(DumpFormat.Plain);
        var plainRestore = new RestoreDocumentViewModel(h.Services, plain);
        plainRestore.Method = plainRestore.Methods[0];
        plainRestore.FilePath = dump;
        plainRestore.Method = plainRestore.Methods[1];
        plainRestore.FilePath = Path.Combine(h.Root, "other.sql");
        plainRestore.Format.Value.ShouldBe(DumpFormat.Plain);
    }

    /// <summary>PostgreSQL's dialect under another id, with no backup tools.</summary>
    private sealed class PlainDriver : IDriver
    {
        public DriverInfo Info { get; } = PostgresDriver.Instance.Info with { Id = "plain", Name = "Plain" };

        public Sdk.Dialects.SqlDialect Dialect => PostgresDriver.Instance.Dialect;

        public ConnectionSettings ParseUrl(string url) => throw new NotSupportedException();

        public string BuildUrl(ConnectionSettings settings) => "plain://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class NoText
    {
        public override string? ToString() => null;
    }

    /// <summary>A session that only knows its server.</summary>
    public class FakeSession : DispatchProxy
    {
        private ServerProfile? _server;

        public static IDbSession For(string product, Version version)
        {
            var session = Create<IDbSession, FakeSession>();
            ((FakeSession)(object)session)._server = new ServerProfile { Product = product, Version = version };
            return session;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == "get_Server" ? _server : throw new NotSupportedException(targetMethod?.Name);
    }
}

/// <summary>The account designer's statements for every server generation, read from real accounts.</summary>
[Collection(MySqlUiCollection.Name)]
public class MySqlAccountStatementTests(MySqlUi my)
{
    [AvaloniaFact]
    public async Task Accounts_name_users_and_roles_and_ask_before_changing_the_selected_one()
    {
        new AccountItem("app", "%").Label.ShouldBe("app@%");
        new AccountItem("reader", string.Empty, IsRole: true).Label.ShouldBe("reader");
        new AccountItem("reader", "%", IsRole: true).Label.ShouldBe("reader@%");
        using var h = new Harness();
        var accounts = new MySqlUsersViewModel(h.Services, my.Add(h)) { Confirm = (_, _) => Task.FromResult(false) };
        accounts.Name(new AccountItem("app", "%")).ShouldBe("'app'@'%'");
        accounts.Name(new AccountItem("reader", string.Empty, IsRole: true)).ShouldBe("'reader'");
        accounts.Name(new AccountItem("reader", "%", IsRole: true)).ShouldBe("'reader'@'%'");
        accounts.EnsureStarted();
        await Until(() => !accounts.IsBusy && accounts.Accounts.Count > 0, "the accounts");
        accounts.Selected = null;
        await accounts.DropAccount();
        await accounts.ExpirePassword();
        await accounts.RevokeAll();
        accounts.Selected = accounts.Accounts[0];
        await Until(() => !accounts.IsBusy, "the account");
        await accounts.DropAccount(); // asked, and declined
        await accounts.ExpirePassword();
        await accounts.RevokeAll();
        accounts.Accounts.ShouldContain(accounts.Selected!);
    }

    [AvaloniaFact]
    public async Task Each_change_is_spelled_the_way_the_server_generation_expects()
    {
        if (!my.AtLeast(new Version(8, 0, 19), null))
        {
            return; // the accounts below use the failed-login lock of MySQL 8.0.19+
        }

        var id = Guid.NewGuid().ToString("N")[..8];
        var (locked, open, role) = ($"lk_{id}", $"op_{id}", $"rl_{id}");
        await my.ExecuteAsync($"CREATE ROLE '{role}'");
        await my.ExecuteAsync($"CREATE USER '{locked}'@'%' IDENTIFIED BY 'Pa55-word!' REQUIRE X509 PASSWORD EXPIRE INTERVAL 30 DAY FAILED_LOGIN_ATTEMPTS 2 PASSWORD_LOCK_TIME UNBOUNDED ACCOUNT LOCK");
        await my.ExecuteAsync($"GRANT '{role}' TO '{locked}'@'%'");
        await my.ExecuteAsync($"CREATE USER '{open}'@'%' IDENTIFIED BY 'Pa55-word!' REQUIRE SSL PASSWORD EXPIRE NEVER");
        try
        {
            using var h = new Harness();
            var accounts = new MySqlUsersViewModel(h.Services, my.Add(h));
            accounts.EnsureStarted();
            await Until(() => !accounts.IsBusy && accounts.GlobalPrivileges.Count > 0 && accounts.Accounts.Any(a => a.User == open), "the accounts");
            accounts.Selected = accounts.Accounts.Single(a => a.User == locked);
            await Until(() => accounts.Roles.Any(r => r.WasGranted), "the account");
            accounts.Statements().ShouldBeEmpty();
            (accounts.TlsRequirement, accounts.Expiry.Value, accounts.ExpiryDays, accounts.Locked, accounts.FailedLogins, accounts.LockDays)
                .ShouldBe(("X509", ExpiryPolicy.Interval, 30m, true, 2m, 0m));
            var name = $"'{locked}'@'%'";
            var plugin = accounts.Plugin;

            // A plugin, with and without a password, as MySQL 8, MariaDB and MySQL before 5.7.6 spell it.
            accounts.Plugin = string.Empty;
            accounts.Statements().ShouldBeEmpty();
            accounts.Plugin = "sha256_password";
            accounts.Statements().ShouldBe([$"ALTER USER {name} IDENTIFIED WITH sha256_password"]);
            accounts.IsMariaDb = true;
            accounts.Statements().ShouldBe([$"ALTER USER {name} IDENTIFIED VIA sha256_password"]);
            accounts.Password = "secret";
            accounts.Preview.ShouldBe($"ALTER USER {name} IDENTIFIED VIA sha256_password USING PASSWORD('…')");
            accounts.Plugin = plugin;
            accounts.Statements().ShouldBe([$"ALTER USER {name} IDENTIFIED BY 'secret'"]);
            accounts.IsMariaDb = false;
            accounts.HasAlterUser = false;
            accounts.Preview.ShouldBe($"SET PASSWORD FOR {name} = PASSWORD('…')");
            accounts.Password = string.Empty;
            accounts.Plugin = "sha256_password";
            accounts.Statements().ShouldBe([$"SET PASSWORD FOR {name} = PASSWORD('')"]);
            accounts.Plugin = plugin;

            // Limits and TLS through GRANT where there is no ALTER USER.
            accounts.MaxQueries = 5;
            accounts.TlsRequirement = "SSL";
            accounts.Statements().ShouldBe([$"GRANT USAGE ON *.* TO {name} WITH MAX_QUERIES_PER_HOUR 5", $"GRANT USAGE ON *.* TO {name} REQUIRE SSL"]);
            accounts.MaxQueries = 0;
            accounts.TlsRequirement = "X509";
            accounts.HasAlterUser = true;

            // Expiry, lock, login lock and roles.
            accounts.Expiry = accounts.ExpiryPolicies[0];
            accounts.Statements().ShouldBe([$"ALTER USER {name} PASSWORD EXPIRE DEFAULT"]);
            accounts.Expiry = accounts.ExpiryPolicies[1];
            accounts.Statements().ShouldBe([$"ALTER USER {name} PASSWORD EXPIRE NEVER"]);
            accounts.Expiry = accounts.ExpiryPolicies[2];
            accounts.ExpiryDays = 31;
            accounts.Statements().ShouldBe([$"ALTER USER {name} PASSWORD EXPIRE INTERVAL 31 DAY"]);
            accounts.ExpiryDays = 30;
            accounts.Locked = false;
            accounts.FailedLogins = 3;
            accounts.LockDays = 2;
            accounts.Roles.Single(r => r.WasGranted).IsChecked = false;
            accounts.Statements().ShouldBe(
            [
                $"ALTER USER {name} ACCOUNT UNLOCK", $"ALTER USER {name} FAILED_LOGIN_ATTEMPTS 3 PASSWORD_LOCK_TIME 2", $"REVOKE '{role}'@'%' FROM {name}",
            ]);
            accounts.HasLoginLock = false;
            accounts.Statements().Count.ShouldBe(2, "no login lock before MySQL 8.0.19");

            // An account that never expires, required to use TLS.
            accounts.Selected = accounts.Accounts.Single(a => a.User == open);
            await Until(() => accounts.TlsRequirement == "SSL" && accounts.Expiry.Value == ExpiryPolicy.Never && accounts.Statements().Count == 0, "the other account");
            accounts.Expiry = accounts.ExpiryPolicies[0];
            accounts.Statements().ShouldBe([$"ALTER USER '{open}'@'%' PASSWORD EXPIRE DEFAULT"]);

            // A random password, copied with nobody listening.
            await accounts.RandomPassword();
            accounts.GeneratedPassword.ShouldNotBeEmpty(accounts.Status);
            accounts.CopyGenerated();
        }
        finally
        {
            await my.ExecuteAsync($"DROP USER '{locked}'@'%', '{open}'@'%'; DROP ROLE '{role}'");
        }
    }
}

/// <summary>Report copies with nobody listening, on a real server.</summary>
[Collection(MySqlUiCollection.Name)]
public class MySqlReportsEdgeTests(MySqlUi my)
{
    [AvaloniaFact]
    public async Task Copies_with_nobody_listening_go_nowhere()
    {
        using var h = new Harness();
        var reports = new MySqlReportsViewModel(h.Services, my.Add(h));
        reports.EnsureStarted();
        await Until(() => reports.Report is not null && !reports.IsBusy && reports.Table.Columns.Count > 0, "the first report");
        reports.SelectedRows.Add([.. reports.Table.Columns]);
        reports.CopyRows();
        reports.CopyQuery();
        reports.PageSql().ShouldNotBeNull();
        reports.SelectedRows.Clear();
        var copied = new List<string>();
        reports.CopyRequested += (_, text) => copied.Add(text);
        reports.CopyRows();
        copied.ShouldHaveSingleItem().ShouldStartWith(string.Join('\t', reports.Table.Columns));
        reports.SelectedRows.Add([.. reports.Table.Columns]);
        reports.CopyRows();
        reports.CopyQuery();
        copied.Count.ShouldBe(3);
        copied[^1].ShouldBe(reports.PageSql());
    }

    [AvaloniaFact]
    public async Task A_long_log_report_pages_forward_and_back()
    {
        using var h = new Harness();
        var reports = new MySqlReportsViewModel(h.Services, my.Add(h));
        reports.EnsureStarted();
        await Until(() => reports.Report is not null && !reports.IsBusy, "the first report");
        await reports.PreviousPage(); // the first page
        reports.Report = new ReportChoice("Columns", "SELECT TABLE_SCHEMA, TABLE_NAME, COLUMN_NAME FROM information_schema.COLUMNS", IsLog: true, OrderBy: "1, 2, 3");
        await Until(() => reports.CanGoForward && !reports.IsBusy, "a page with more after it");
        await reports.NextPage();
        await Until(() => !reports.IsBusy && reports.Page == 1, "the second page");
        await reports.PreviousPage();
        await Until(() => !reports.IsBusy && reports.Page == 0, "the first page again");
        reports.Report = reports.Reports[0];
        await Until(() => !reports.IsBusy && !reports.CanGoForward, "a report without pages");
        await reports.NextPage(); // no page after it
        reports.Page.ShouldBe(0);
    }

    [AvaloniaFact]
    public async Task Maintenance_keeps_its_database_and_leaves_one_that_is_gone()
    {
        using var h = new Harness();
        var source = my.Add(h);
        var kept = new MySqlMaintenanceViewModel(h.Services, source, "shop");
        kept.EnsureStarted();
        await Until(() => kept.Tables.Any(t => t.Name == "customers"), "the tables of shop");
        var gone = new MySqlMaintenanceViewModel(h.Services, source, "dropped_long_ago");
        gone.EnsureStarted();
        await Until(() => gone.Database is { } other && other != "dropped_long_ago" && !gone.IsBusy, "another database");
    }
}
