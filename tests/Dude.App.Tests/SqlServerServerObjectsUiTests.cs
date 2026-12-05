using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server server objects as a user manages them: linked servers (made, tested, browsed, dropped), backup devices,
/// Resource Governor pools, workload groups and a classifier, Database Mail (account and profile set up, a test
/// message sent and found in the mail log), and server and database triggers.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerServerObjectsUiTests(SqlServerUi ms)
{
    private static string Id(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    [AvaloniaFact]
    [Feature("ADMN-0125", "BKUP-0050")]
    public async Task Linked_servers_and_backup_devices_are_made_used_and_dropped()
    {
        var linked = Id("LOOP").ToUpperInvariant();
        var device = Id("dev");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms);
            await u.Category(admin, "linked-servers");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), linked);
            u.Pick("@srvproduct", "OLE DB");
            var provider = ms.Major >= 15 ? "MSOLEDBSQL" : "SQLNCLI11"; // 2017 on Linux links through the Native Client only
            u.Pick("@provider", provider);
            u.Fill("@datasrc", "localhost");
            u.Fill("@catalog", "shop");
            u.Pick(T("Ms.F.LinkedSecurity"), "@rmtuser");
            u.Fill("@rmtuser", "sa");
            u.Fill("@rmtpassword", SqlServerUi.SaPassword);
            u.Check("DATA ACCESS");
            u.Check("RPC OUT", false);
            h.Screenshot("mssql-linked-server");
            await u.RunForm(admin);
            (await ms.ScalarAsync($"SELECT CONCAT(provider, '|', data_source, '|', catalog, '|', is_rpc_out_enabled) FROM sys.servers WHERE name = '{linked}'", "master"))
                .ShouldBe($"{provider}|localhost|shop|0");
            u.Select(admin, linked);
            await u.Act(admin, "DataSource.Test");
            admin.StatusIsError.ShouldBeFalse(admin.Status);
            admin.Results.Rows.ShouldHaveSingleItem()[1].ShouldBe("OK");
            u.Select(admin, linked);
            await u.Act(admin, "Ms.A.Catalogs");
            admin.Results.Rows.Select(r => r[0]).ShouldContain("shop");
            u.Select(admin, linked);
            await u.Do(admin, "Design.Action.drop");
            (await ms.ScalarAsync($"SELECT COUNT(*) FROM sys.servers WHERE name = '{linked}'", "master")).ShouldBe(0);

            // A device, a backup written to it, its contents read; then dropped.
            await u.Category(admin, "backup-devices");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), device);
            u.Fill(T("Backup.File"), $"/var/opt/mssql/data/{device}.bak");
            await u.RunForm(admin);
            await ms.SqlAsync($"BACKUP DATABASE shop TO [{device}] WITH INIT, COPY_ONLY;", "master");
            u.Select(admin, device);
            await u.Act(admin, "Ms.A.Contents");
            admin.Results.Rows.ShouldHaveSingleItem();
            admin.Results.Columns.ShouldContain("DatabaseName");
            u.Select(admin, device);
            await u.Do(admin, "Design.Action.drop");
            (await ms.ScalarAsync($"SELECT COUNT(*) FROM sys.backup_devices WHERE name = '{device}'", "master")).ShouldBe(0);

            // The "SQL Server" kind names the server itself; other kinds and logins are written as asked.
            await u.Category(admin, "linked-servers");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "OTHERHOST");
            admin.Task!.Script.ShouldBe("EXEC master.dbo.sp_addlinkedserver @server = N'OTHERHOST', @srvproduct = N'SQL Server';\nGO\nEXEC master.dbo.sp_addlinkedsrvlogin @rmtsrvname = N'OTHERHOST', @useself = N'True';\nGO\n"
                + "EXEC master.dbo.sp_serveroption @server = N'OTHERHOST', @optname = N'rpc out', @optvalue = N'true';\nGO\nEXEC master.dbo.sp_serveroption @server = N'OTHERHOST', @optname = N'data access', @optvalue = N'true';");
            u.Pick(T("Ms.F.LinkedSecurity"), "NONE");
            admin.Task!.Script.ShouldContain("sp_droplinkedsrvlogin @rmtsrvname = N'OTHERHOST', @locallogin = NULL;");
            u.Click(u.Find<Button>(T("Common.Cancel")));
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.SqlAsync($"IF EXISTS (SELECT 1 FROM sys.servers WHERE name = '{linked}') EXEC sp_dropserver '{linked}', 'droplogins'; IF EXISTS (SELECT 1 FROM sys.backup_devices WHERE name = '{device}') EXEC sp_dropdevice '{device}', 'delfile';", "master");
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0126")]
    public async Task Resource_governor_pools_groups_and_a_classifier_are_set_up_and_removed()
    {
        var pool = Id("pool");
        var group = Id("grp");
        var login = Id("rg");
        await ms.SqlAsync($"CREATE LOGIN [{login}] WITH PASSWORD = 'Str0ng-Pass-1', CHECK_POLICY = OFF;", "master");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms);
            await u.Category(admin, "resource-pools");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), pool);
            u.Fill("MAX_CPU_PERCENT", "40");
            u.Fill("CAP_CPU_PERCENT", "50");
            u.Fill("MAX_MEMORY_PERCENT", "30");
            u.Fill("MIN_CPU_PERCENT", "5");
            u.Fill("MIN_MEMORY_PERCENT", "1");
            await u.RunForm(admin);
            u.Select(admin, pool);
            await u.Act(admin, "Properties.Title");
            u.Fill("MAX_CPU_PERCENT", "60");
            await u.RunForm(admin);
            (await ms.ScalarAsync($"SELECT CONCAT(min_cpu_percent, '|', max_cpu_percent, '|', cap_cpu_percent, '|', min_memory_percent, '|', max_memory_percent) FROM sys.resource_governor_resource_pools WHERE name = '{pool}'", "master"))
                .ShouldBe("5|60|50|1|30");

            await u.Category(admin, "workload-groups");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), group);
            u.Pick("USING", pool);
            u.Pick("IMPORTANCE", "HIGH");
            u.Fill("REQUEST_MAX_MEMORY_GRANT_PERCENT", "20");
            u.Fill("MAX_DOP", "2");
            await u.RunForm(admin);
            u.Select(admin, group);
            await u.Act(admin, "Ms.A.Classifier");
            u.Fill("CLASSIFIER_FUNCTION", "dbo.dude_rg_test");
            u.Pick(T("Ms.F.ClassifyBy"), "SUSER_SNAME()");
            u.Fill(T("Ms.F.ClassifierRules"), $"{login} = {group}");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == group)["classifier"].ShouldBe("dbo.dude_rg_test");
            await using (var connection = new Microsoft.Data.SqlClient.SqlConnection($"Server={ms.Host},{ms.Port};User ID={login};Password=Str0ng-Pass-1;Pooling=false;Encrypt=Optional;TrustServerCertificate=true"))
            {
                await connection.OpenAsync(TestContext.Current.CancellationToken);
                await using var command = new Microsoft.Data.SqlClient.SqlCommand("SELECT @@SPID", connection);
                var spid = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
                (await ms.ScalarAsync($"SELECT g.name FROM sys.dm_exec_sessions s JOIN sys.dm_resource_governor_workload_groups g ON g.group_id = s.group_id WHERE s.session_id = {spid}", "master")).ShouldBe(group);
            }

            // The classifier removed (empty function name), the group and pool dropped, the governor turned off.
            u.Select(admin, group);
            await u.Act(admin, "Ms.A.Classifier");
            u.Fill("CLASSIFIER_FUNCTION", string.Empty);
            await u.RunForm(admin);
            u.Select(admin, group);
            await u.Do(admin, "Design.Action.drop");
            await u.Category(admin, "resource-pools");
            u.Select(admin, pool);
            await u.Do(admin, "Ms.A.Reconfigure");
            u.Select(admin, pool);
            await u.Do(admin, "Design.Action.drop");
            u.Select(admin, "default");
            await u.Do(admin, "Ms.A.GovernorOff");
            (await ms.ScalarAsync("SELECT CONCAT(is_enabled, classifier_function_id) FROM sys.resource_governor_configuration", "master")).ShouldBe("00");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.SqlAsync($"""
                ALTER RESOURCE GOVERNOR WITH (CLASSIFIER_FUNCTION = NULL); ALTER RESOURCE GOVERNOR RECONFIGURE;
                IF EXISTS (SELECT 1 FROM sys.resource_governor_workload_groups WHERE name = '{group}') DROP WORKLOAD GROUP [{group}];
                IF EXISTS (SELECT 1 FROM sys.resource_governor_resource_pools WHERE name = '{pool}') DROP RESOURCE POOL [{pool}];
                ALTER RESOURCE GOVERNOR RECONFIGURE; ALTER RESOURCE GOVERNOR DISABLE;
                DROP FUNCTION IF EXISTS dbo.dude_rg_test; DROP LOGIN [{login}];
                """, "master");
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0096", "ADMN-0097", "ADMN-0098")]
    public async Task Database_mail_is_set_up_sends_a_test_message_and_logs_it()
    {
        var profile = Id("prof");
        var account = Id("acct");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms);
            await u.Category(admin, "mail-profiles");
            await u.NewObject(admin);
            if (u.TryFind<CheckBox>("Database Mail XPs") is { } enable)
            {
                enable.IsChecked.ShouldBe(true);
            }

            u.Fill(T("Ms.F.Profile"), profile);
            u.Check(T("Ms.F.DefaultProfile"), false);
            u.Fill(T("Ms.F.Account"), account);
            u.Fill("@email_address", "dude@example.com");
            u.Fill("@display_name", "DUDE tests");
            u.Fill("@replyto_address", "noreply@example.com");
            u.Fill("@mailserver_name", "127.0.0.1");
            u.Fill("@port", "2525");
            u.Check("@enable_ssl");
            u.Fill("@username", "mailer");
            u.Fill("@password", "Mail-Pass-1");
            u.Fill("AccountRetryAttempts", "0");
            u.Fill("MaxFileSize", "2000000");
            h.Screenshot("mssql-database-mail");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == profile)["accounts"].ShouldBe(account);
            (await ms.ScalarAsync($"SELECT CONCAT(a.email_address, '|', s.servername, '|', s.port, '|', s.enable_ssl, '|', s.username) FROM msdb.dbo.sysmail_account a JOIN msdb.dbo.sysmail_server s ON s.account_id = a.account_id WHERE a.name = '{account}'", "master"))
                .ShouldBe("dude@example.com|127.0.0.1|2525|1|mailer");
            (await ms.ScalarAsync("SELECT paramvalue FROM msdb.dbo.sysmail_configuration WHERE paramname = 'MaxFileSize'", "master")).ShouldBe("2000000");

            u.Select(admin, profile);
            await u.Act(admin, "Ms.A.SendTest");
            u.Fill("@recipients", "someone@example.com");
            u.Fill("@subject", "DUDE test message");
            u.Fill("@body", "Sent from the administration tab.");
            await u.RunForm(admin);
            (await ms.ScalarAsync("SELECT TOP (1) subject FROM msdb.dbo.sysmail_allitems ORDER BY mailitem_id DESC", "master")).ShouldBe("DUDE test message");

            u.Select(admin, profile);
            await u.Act(admin, "Ms.A.MailLog");
            var log = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsLogViewModel>();
            await Until(() => !log.IsBusy && log.Table.Rows.Any(r => r.Contains("DUDE test message")), "the mail log");
            log.Table.Rows.First(r => r.Contains("DUDE test message")).ShouldContain(profile);
            u.Click(u.TabHeader(h, admin));

            await u.Category(admin, "mail-accounts");
            admin.Objects.Single(o => o.Name == account)["port"].ShouldBe("2525");
            await u.NewObject(admin);
            admin.Task!.Field("profile").Text.ShouldNotBeEmpty();
            u.Click(u.Find<Button>(T("Common.Cancel")));
            u.Select(admin, account);
            await u.Do(admin, "Design.Action.drop");
            await u.Category(admin, "mail-profiles");
            u.Select(admin, profile);
            await u.Do(admin, "Design.Action.drop");
            (await ms.ScalarAsync($"SELECT COUNT(*) FROM msdb.dbo.sysmail_profile WHERE name = '{profile}'", "master")).ShouldBe(0);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.SqlAsync($"""
                IF EXISTS (SELECT 1 FROM msdb.dbo.sysmail_profile WHERE name = '{profile}') EXEC msdb.dbo.sysmail_delete_profile_sp @profile_name = '{profile}';
                IF EXISTS (SELECT 1 FROM msdb.dbo.sysmail_account WHERE name = '{account}') EXEC msdb.dbo.sysmail_delete_account_sp @account_name = '{account}';
                """, "master");
        }
    }

    [AvaloniaFact]
    public async Task Server_and_database_triggers_are_made_disabled_enabled_and_dropped()
    {
        var trigger = Id("srvtrg");
        var db = await ms.NewDatabaseAsync("trg");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms, db);
            await u.Category(admin, "server-triggers");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), trigger);
            await u.Tick("CREATE_LOGIN");
            await u.Tick("DROP_LOGIN");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == trigger)["events"].Split(", ").Order().ShouldBe(["CREATE_LOGIN", "DROP_LOGIN"]);
            u.Select(admin, trigger);
            await u.Do(admin, "Design.Action.disable");
            u.Select(admin, trigger);
            await u.Do(admin, "Design.Action.enable");
            u.Select(admin, trigger);
            await u.Do(admin, "Design.Action.drop");
            (await ms.ScalarAsync($"SELECT COUNT(*) FROM sys.server_triggers WHERE name = '{trigger}'", "master")).ShouldBe(0);

            await u.Category(admin, "database-triggers");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "no_drops");
            await u.Tick("DROP_TABLE");
            u.Fill(T("Design.Field.body"), "ROLLBACK;");
            await u.RunForm(admin);
            await ms.SqlAsync("CREATE TABLE dbo.kept (id int);", db);
            await Should.ThrowAsync<Microsoft.Data.SqlClient.SqlException>(() => ms.SqlAsync("DROP TABLE dbo.kept;", db));
            u.Select(admin, "no_drops");
            await u.Do(admin, "Design.Action.disable");
            await ms.SqlAsync("DROP TABLE dbo.kept;", db);
            u.Select(admin, "no_drops");
            await u.Do(admin, "Design.Action.enable");
            u.Select(admin, "no_drops");
            await u.Do(admin, "Design.Action.drop");
            (await ms.ScalarAsync("SELECT COUNT(*) FROM sys.triggers WHERE parent_class = 0", db)).ShouldBe(0);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.SqlAsync($"IF EXISTS (SELECT 1 FROM sys.server_triggers WHERE name = '{trigger}') DROP TRIGGER [{trigger}] ON ALL SERVER;", "master");
            await ms.DropDatabaseAsync(db);
        }
    }
}
