using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server server and database properties as a user edits them: configuration options and the server properties
/// form, a database's options, files, filegroups, scoped configuration and extended properties, and the permissions
/// grid of server and database securables with effective permissions.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerPropertiesUiTests(SqlServerUi ms)
{
    [AvaloniaFact]
    [Feature("ADMN-0003")]
    public async Task Server_configuration_options_and_properties_are_changed_and_put_back()
    {
        var before = await ms.ScalarAsync("SELECT CONCAT(CAST((SELECT value FROM sys.configurations WHERE name = 'cost threshold for parallelism') AS int), '|', CAST((SELECT value FROM sys.configurations WHERE name = 'max degree of parallelism') AS int), '|', CAST((SELECT value FROM sys.configurations WHERE name = 'backup checksum default') AS int))", "master");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms);
            await u.Category(admin, "configuration");
            admin.Objects.Single(o => o.Name == "cost threshold for parallelism")["advanced"].ShouldBe("ADVANCED");
            u.Select(admin, "cost threshold for parallelism");
            await u.Act(admin, "Ms.A.SetValue");
            admin.Task!.Hint.ShouldContain("32767");
            u.Fill(T("Ms.F.Value"), "42");
            admin.Task!.Script.ShouldBe("EXEC sp_configure 'show advanced options', 1; RECONFIGURE;\nGO\nEXEC sp_configure N'cost threshold for parallelism', 42; RECONFIGURE;");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == "cost threshold for parallelism")["in_use"].ShouldBe("42");

            await u.Act(admin, "Ms.A.ServerProperties");
            admin.Task!.Hint.ShouldContain("CPU");
            u.Fill("max degree of parallelism", "2");
            u.Check("backup checksum default", true);
            admin.Task!.Statements.Count.ShouldBe(4);
            h.Screenshot("mssql-server-properties");
            await u.RunForm(admin);
            (await ms.ScalarAsync("SELECT CONCAT(CAST((SELECT value_in_use FROM sys.configurations WHERE name = 'max degree of parallelism') AS int), '|', CAST((SELECT value_in_use FROM sys.configurations WHERE name = 'backup checksum default') AS int))", "master"))
                .ShouldBe("2|1");
            await u.Act(admin, "Ms.A.ServerProperties");
            admin.Task!.Statements.ShouldBeEmpty(); // nothing changed yet
            u.Click(u.Find<Button>(T("Common.Cancel")));
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            var values = ((string)before!).Split('|');
            await ms.SqlAsync($"EXEC sp_configure 'show advanced options', 1; RECONFIGURE; EXEC sp_configure 'cost threshold for parallelism', {values[0]}; EXEC sp_configure 'max degree of parallelism', {values[1]}; EXEC sp_configure 'backup checksum default', {values[2]}; RECONFIGURE;", "master");
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0116", "ADMN-0117", "EXPL-0206")]
    public async Task A_databases_options_files_filegroups_scoped_configuration_and_extended_properties_are_edited()
    {
        var db = await ms.NewDatabaseAsync("props");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms, db);

            // Options: only what changed is written.
            await u.Category(admin, "databases");
            u.Select(admin, db);
            await u.Act(admin, "Properties.Title");
            admin.Task!.Statements.ShouldBeEmpty();
            u.Pick("RECOVERY", "SIMPLE");
            u.Pick("PAGE_VERIFY", "TORN_PAGE_DETECTION");
            u.Pick("COMPATIBILITY_LEVEL", "140");
            u.Check("AUTO_SHRINK");
            u.Check("READ_COMMITTED_SNAPSHOT");
            u.Check("CHANGE_TRACKING");
            u.Fill("CHANGE_RETENTION (DAYS)", "5");
            if (ms.Major >= 13)
            {
                u.Check("QUERY_STORE", !u.Find<CheckBox>("QUERY_STORE").IsChecked!.Value);
            }

            u.Pick(T("Ms.F.UserAccess"), "RESTRICTED_USER");
            admin.Task!.Script.ShouldContain($"ALTER DATABASE [{db}] SET CHANGE_TRACKING = ON (CHANGE_RETENTION = 5 DAYS, AUTO_CLEANUP = ON);");
            h.Screenshot("mssql-database-properties");
            await u.RunForm(admin);
            (await ms.ScalarAsync($"""
                SELECT CONCAT(recovery_model_desc, '|', page_verify_option_desc, '|', compatibility_level, '|', is_auto_shrink_on, '|', is_read_committed_snapshot_on, '|', user_access_desc, '|',
                  (SELECT retention_period FROM sys.change_tracking_databases c WHERE c.database_id = d.database_id))
                FROM sys.databases d WHERE name = '{db}'
                """, "master")).ShouldBe("SIMPLE|TORN_PAGE_DETECTION|140|1|1|RESTRICTED_USER|5");
            u.Select(admin, db);
            await u.Act(admin, "Properties.Title");
            u.Pick(T("Ms.F.UserAccess"), "MULTI_USER");
            u.Check("CHANGE_TRACKING", false);
            u.Check("READ_ONLY");
            await u.RunForm(admin);
            (await ms.ScalarAsync($"SELECT CONCAT(is_read_only, user_access_desc) FROM sys.databases WHERE name = '{db}'", "master")).ShouldBe("1MULTI_USER");
            u.Select(admin, db);
            await u.Act(admin, "Properties.Title");
            u.Check("READ_ONLY", false);
            await u.RunForm(admin);

            // Filegroups and files.
            await u.Category(admin, "filegroups");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "archive");
            await u.RunForm(admin);
            await u.Category(admin, "files");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "archive1");
            u.Pick("TO FILEGROUP", "archive");
            u.Fill("SIZE (MB)", "16");
            u.Fill("MAXSIZE (MB)", "256");
            admin.Task!.Script.ShouldBe($"ALTER DATABASE [{db}] ADD FILE (NAME = N'archive1', FILENAME = N'/var/opt/mssql/data/{db}_archive1.ndf', SIZE = 16MB, FILEGROWTH = 64MB, MAXSIZE = 256MB) TO FILEGROUP [archive];");
            await u.RunForm(admin);
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "log2");
            u.Pick(T("Properties.Kind"), "LOG");
            u.TryFind<ComboBox>("TO FILEGROUP").ShouldBeNull();
            await u.RunForm(admin);
            admin.Objects.Select(o => $"{o.Name}|{o["filegroup"]}|{o["size_mb"]}|{o["max_size"]}").ShouldContain("archive1|archive|16|256 MB");
            u.Select(admin, "archive1");
            await u.Act(admin, "Properties.Title");
            u.Fill("SIZE (MB)", "24");
            u.Fill("FILEGROWTH", "10%");
            u.Fill("MAXSIZE", "UNLIMITED");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == "archive1")["growth"].ShouldBe("10%");
            admin.Objects.Single(o => o.Name == "archive1")["max_size"].ShouldBe("UNLIMITED");
            u.Select(admin, "log2");
            await u.Do(admin, "Design.Action.drop");

            await u.Category(admin, "filegroups");
            u.Select(admin, "archive");
            await u.Do(admin, "Ms.A.MakeDefault");
            u.Select(admin, "archive");
            await u.Do(admin, "Ms.A.ReadOnly");
            admin.Objects.Single(o => o.Name == "archive")["read_only"].ShouldBe("READ_ONLY");
            u.Select(admin, "archive");
            await u.Do(admin, "Ms.A.ReadWrite");
            u.Select(admin, "PRIMARY");
            await u.Do(admin, "Ms.A.MakeDefault");
            await u.Category(admin, "files");
            u.Select(admin, "archive1");
            await u.Do(admin, "Design.Action.drop");
            await u.Category(admin, "filegroups");
            u.Select(admin, "archive");
            await u.Do(admin, "Design.Action.drop");
            admin.Objects.Select(o => o.Name).ShouldBe(["PRIMARY"]);

            // Scoped configuration.
            await u.Category(admin, "scoped-configuration");
            u.Select(admin, "MAXDOP");
            await u.Act(admin, "Ms.A.SetValue");
            u.Fill(T("Ms.F.Value"), "2");
            await u.RunForm(admin);
            u.Select(admin, "LEGACY_CARDINALITY_ESTIMATION");
            await u.Act(admin, "Ms.A.SetValue");
            u.Pick(T("Ms.F.Value"), "ON");
            await u.RunForm(admin);
            u.Select(admin, "LEGACY_CARDINALITY_ESTIMATION");
            await u.Act(admin, "Ms.A.SetValue");
            u.Pick(T("Ms.F.Value"), "PRIMARY");
            u.Check("FOR SECONDARY");
            admin.Task!.Script.ShouldBe("ALTER DATABASE SCOPED CONFIGURATION FOR SECONDARY SET LEGACY_CARDINALITY_ESTIMATION = PRIMARY;");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == "MAXDOP")["value"].ShouldBe("2");
            admin.Objects.Single(o => o.Name == "LEGACY_CARDINALITY_ESTIMATION")["value"].ShouldBe("1");
            await u.Act(admin, "Ms.A.ClearPlans");
            await u.RunForm(admin);

            // Extended properties of the database.
            await u.Category(admin, "extended-properties");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "owner_team");
            u.Fill(T("Ms.F.Value"), "data platform");
            await u.RunForm(admin);
            u.Select(admin, "owner_team");
            await u.Act(admin, "Properties.Title");
            u.Fill(T("Ms.F.Value"), "analytics");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == "owner_team")["value"].ShouldBe("analytics");
            u.Select(admin, "owner_team");
            await u.Do(admin, "Design.Action.drop");
            admin.Objects.ShouldBeEmpty();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0103")]
    public async Task Permissions_are_granted_denied_and_revoked_on_securables_and_the_effective_ones_shown()
    {
        var db = await ms.NewDatabaseAsync("perm", """
            CREATE TABLE dbo.orders (id int PRIMARY KEY);
            CREATE TABLE dbo.audit (id int PRIMARY KEY);
            CREATE USER clerk WITHOUT LOGIN;
            CREATE ROLE readers;
            ALTER ROLE readers ADD MEMBER clerk;
            GRANT SELECT ON dbo.audit TO readers;
            """);
        var login = $"perm_{Guid.NewGuid():N}"[..13];
        await ms.SqlAsync($"CREATE LOGIN [{login}] WITH PASSWORD = 'Perm-Pass-123', CHECK_POLICY = OFF;", "master");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms, db);
            await u.Category(admin, "users");
            u.Select(admin, "clerk");
            await u.Act(admin, "Settings.Page.Permissions");
            var grid = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsPermissionsViewModel>();
            await Until(() => !grid.IsBusy && grid.Permissions.Count > 0, "the permissions");
            grid.Scope.ShouldBe(db);
            grid.Principal.ShouldBe("clerk");
            grid.Securable.ShouldBe("DATABASE");
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !grid.IsBusy && grid.Permissions.Count > 0, "the permissions read again");
            u.Click(u.Find<TextBox>(T("Ms.ScriptPreview")));

            // On a table found by search: SELECT with grant option, DELETE denied.
            u.Fill(T("MsPermissions.Search"), "ord");
            grid.Securables.ShouldBe(["OBJECT::[dbo].[orders]"]);
            u.ClickInList(u.Find<ListBox>(T("MsPermissions.Securables")), "OBJECT::[dbo].[orders]");
            await Until(() => !grid.IsBusy && grid.Permissions.Any(p => p.Name == "SELECT"), "the table's permissions");
            u.Check("SELECT WITH GRANT");
            u.Find<CheckBox>("SELECT GRANT").IsChecked.ShouldBe(true);
            u.Check("DELETE DENY");
            u.Check("INSERT GRANT");
            grid.Script.ShouldBe("DENY DELETE ON OBJECT::[dbo].[orders] TO [clerk];\nGRANT INSERT ON OBJECT::[dbo].[orders] TO [clerk];\nGRANT SELECT ON OBJECT::[dbo].[orders] TO [clerk] WITH GRANT OPTION;");
            h.Screenshot("mssql-permissions");
            await ApplyAsync(u, grid);
            (await ms.ScalarAsync("SELECT STRING_AGG(CONCAT(permission_name, ':', state), ',') WITHIN GROUP (ORDER BY permission_name) FROM sys.database_permissions WHERE grantee_principal_id = DATABASE_PRINCIPAL_ID('clerk') AND class = 1", db))
                .ShouldBe("DELETE:D,INSERT:G,SELECT:W");

            // Back to plain grants, then revoked; the deny turned into a grant.
            u.Check("SELECT WITH GRANT", false);
            u.Check("INSERT GRANT", false);
            u.Check("DELETE GRANT");
            u.Find<CheckBox>("DELETE DENY").IsChecked.ShouldBe(false);
            grid.Statements.ShouldBe(["GRANT DELETE ON OBJECT::[dbo].[orders] TO [clerk];", "REVOKE INSERT ON OBJECT::[dbo].[orders] FROM [clerk];", "REVOKE GRANT OPTION FOR SELECT ON OBJECT::[dbo].[orders] FROM [clerk] CASCADE;"]);
            await ApplyAsync(u, grid);
            (await ms.ScalarAsync("SELECT STRING_AGG(CONCAT(permission_name, ':', state), ',') WITHIN GROUP (ORDER BY permission_name) FROM sys.database_permissions WHERE grantee_principal_id = DATABASE_PRINCIPAL_ID('clerk') AND class = 1", db))
                .ShouldBe("DELETE:G,SELECT:G");

            // Effective permissions include what the role gives.
            u.Fill(T("MsPermissions.Search"), "audit");
            u.ClickInList(u.Find<ListBox>(T("MsPermissions.Securables")), "OBJECT::[dbo].[audit]");
            await Until(() => !grid.IsBusy && grid.Permissions.Any(p => p.Name == "SELECT"), "the audit table's permissions");
            grid.Permissions.ShouldAllBe(p => p.State == string.Empty);
            u.Click(u.Find<Button>(T("MsPermissions.Effective")));
            await Until(() => !grid.IsBusy && grid.Effective.Rows.Count > 0, "the effective permissions");
            grid.Effective.Rows.Select(r => r[0]).ShouldContain("SELECT");
            grid.Effective.Rows.Select(r => r[0]).ShouldNotContain("DELETE");
            u.Click(u.Find<Button>(T("Model.CopyScript")));
            (await h.ClipboardText()).ShouldBe(string.Empty);
            u.Click(u.Find<Button>(T("MsPermissions.Apply")));
            grid.Status.ShouldBe(T("Admin.NoChanges"));

            // A schema's permissions open from the schemas list; server permissions for a login.
            u.Pick(T("MsPermissions.Scope"), "SERVER");
            await Until(() => !grid.IsBusy && grid.Principals.Contains(login), "the server principals");
            u.Pick(T("MsPermissions.Principal"), login);
            await Until(() => !grid.IsBusy && grid.Principal == login && grid.Permissions.Any(p => p.Name == "VIEW SERVER STATE"), "the server permissions");
            grid.Securable.ShouldBe("SERVER");
            u.Check("VIEW SERVER STATE GRANT");
            u.Check("CONNECT SQL DENY");
            await ApplyAsync(u, grid);
            (await ms.ScalarAsync($"SELECT STRING_AGG(CONCAT(permission_name, ':', state), ',') WITHIN GROUP (ORDER BY permission_name) FROM sys.server_permissions WHERE grantee_principal_id = SUSER_ID('{login}')", "master"))
                .ShouldBe("CONNECT SQL:D,VIEW SERVER STATE:G");
            u.Check("CONNECT SQL GRANT");
            await ApplyAsync(u, grid);
            u.Click(u.Find<Button>(T("MsPermissions.Effective")));
            await Until(() => !grid.IsBusy && grid.Effective.Rows.Count > 0, "the login's effective permissions");
            grid.Effective.Rows.Select(r => r[0]).ShouldContain("VIEW SERVER STATE");

            u.Click(u.TabHeader(h, admin));
            await u.Category(admin, "schemas");
            u.Select(admin, "dbo");
            await u.Act(admin, "Settings.Page.Permissions");
            var schema = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsPermissionsViewModel>();
            await Until(() => !schema.IsBusy && schema.Permissions.Count > 0, "the schema's permissions");
            schema.Securable.ShouldBe("SCHEMA::[dbo]");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
            await ms.SqlAsync($"DROP LOGIN [{login}];", "master");
        }
    }

    private static async Task ApplyAsync(User u, MsPermissionsViewModel grid)
    {
        u.Click(u.Find<Button>(T("MsPermissions.Apply")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !grid.IsBusy && grid.Statements.Count == 0, "the permissions to apply", 60);
        grid.StatusIsError.ShouldBeFalse(grid.Status);
    }
}
