using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Transaction log shipping on the SQL Server test server, its primary and secondary databases on the one server (the
/// secondary reached through a second data source, as another server would be) and the server its own monitor: set up
/// from the database's row (backup and copy folders and schedules, compression, a standby secondary initialized from a
/// full backup, the monitor reached with a SQL login), a row added on the primary shipped with the backup, copy and
/// restore jobs and read on the standby secondary, the jobs' history and the monitor's report, and log shipping removed.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerLogShippingUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    /// <summary>The rows of the standby secondary's table; null while a restore keeps it from being opened.</summary>
    private async Task<object?> Rows(string database)
    {
        try
        {
            return await Server.ScalarAsync("SELECT COUNT(*) FROM dbo.t", database);
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return null;
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0137")]
    public async Task A_database_is_log_shipped_to_a_standby_secondary_and_removed()
    {
        var db = await Server.NewDatabaseAsync("ls", "CREATE TABLE dbo.t (id int PRIMARY KEY); INSERT dbo.t VALUES (1);");
        var secondary = db + "_ls";
        try
        {
            var (h, u, _) = Open();
            var other = h.Services.DataSources.Save(new DataSource { Name = "Ms2", DriverId = "sqlserver", Host = Server.Host, Port = Server.Port, User = Server.Login, PasswordSource = PasswordSource.Saved });
            h.Services.Secrets.Set(other.SecretKey, Server.LoginPassword);
            var gone = h.Services.DataSources.Save(new DataSource { Name = "Gone", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1, User = Server.Login, PasswordSource = PasswordSource.Saved });
            h.Services.Secrets.Set(gone.SecretKey, Server.LoginPassword);
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "databases");
                u.Select(admin, "master");
                admin.Actions.Select(a => a.Label).ShouldNotContain("Ms.A.LogShipping", "a system database");
                u.Select(admin, db);
                await u.Act(admin, "Ms.A.LogShipping");
                var form = admin.Task.ShouldNotBeNull();
                form.Hint.ShouldBe(T("Ms.H.LogShipping"));
                (form["secondary"], form["secondary_db"], form["mode"], form["compression"]).ShouldBe(("Ms", secondary, "NORECOVERY", "DEFAULT"));
                form["backup_folder"].ShouldEndWith("/logship");
                form.Script.ShouldContain("@backup_compression = 2");
                form.Script.ShouldContain("N' WITH ' + N'NORECOVERY' + N', MOVE '");
                form.Script.ShouldContain("@restore_mode = 0,");
                form.Script.ShouldContain("@disconnect_users = 0,");

                // What keeps it from running: no folder, the secondary the primary itself.
                u.Fill(T("Ms.F.SecondaryDatabase"), db);
                form.Statements.ShouldBeEmpty("the primary database itself");
                u.Fill(T("Ms.F.SecondaryDatabase"), secondary);
                u.Fill(T("Ms.F.CopyFolder"), string.Empty);
                form.Statements.ShouldBeEmpty("no copy folder");
                u.Fill(T("Ms.F.CopyFolder"), form["backup_folder"] + "/copy");
                // No share: the secondary reads the backup folder itself.
                u.Fill(T("Ms.F.BackupShare"), string.Empty);
                form.Script.ShouldContain($"@backup_source_directory = N'{form["backup_folder"]}'");
                u.Fill(T("Ms.F.BackupShare"), form["backup_folder"]);

                // A secondary that does not answer: nothing is set up, and the form stays for another try.
                u.Pick(T("Ms.F.SecondaryServer"), "Gone");
                await u.RunForm(admin, succeeds: false);
                (await Server.ScalarAsync($"SELECT COUNT(*) FROM msdb.dbo.log_shipping_primary_databases WHERE primary_database = N'{db}'")).ShouldBe(0);
                u.Pick(T("Ms.F.SecondaryServer"), "Ms");

                // Compression, schedules, initialization, monitor: each in the statements.
                u.Pick("COMPRESSION", "COMPRESSION");
                form.Script.ShouldContain("@backup_compression = 1");
                u.Pick("COMPRESSION", "NO_COMPRESSION");
                form.Script.ShouldContain("@backup_compression = 0");
                u.Fill(T("Ms.F.BackupEvery"), "x");
                form.Script.ShouldContain("@freq_subday_interval = 15");
                u.Fill(T("Ms.F.BackupEvery"), "5");
                u.Fill(T("Ms.F.KeepMinutes"), "60");
                u.Fill(T("Ms.F.BackupAlert"), "30");
                u.Fill(T("Ms.F.CopyEvery"), "5");
                u.Fill(T("Ms.F.RestoreEvery"), "5");
                u.Fill(T("Ms.F.RestoreDelay"), "x");
                form.Script.ShouldContain("@restore_delay = 0");
                u.Fill(T("Ms.F.RestoreDelay"), "0");
                u.Fill(T("Ms.F.RestoreAlert"), "30");
                u.Check(T("Ms.F.InitializeSecondary"), false);
                form.Script.ShouldNotContain("BACKUP DATABASE");
                form.Script.ShouldNotContain("RESTORE DATABASE");
                u.Check(T("Ms.F.InitializeSecondary"));
                u.Pick(T("Ms.F.MonitorServer"), "Ms");
                form.Script.ShouldContain("@monitor_server_security_mode = 1");
                form.Script.ShouldContain("EXEC master.dbo.sp_add_log_shipping_alert_job;");
                u.Fill(T("Ms.F.MonitorLogin"), Server.Login);
                u.Fill(T("DataSource.Password"), Server.LoginPassword);
                form.Script.ShouldContain($"@monitor_server_security_mode = 0, @monitor_server_login = N'{Server.Login}'");

                // A standby secondary, through the other data source.
                u.Pick(T("Ms.F.SecondaryServer"), "Ms2");
                u.Pick("RESTORE WITH", "STANDBY");
                u.Check(T("Ms.F.DisconnectUsers"));
                form.Script.ShouldContain("N'STANDBY = '");
                form.Script.ShouldContain("@restore_mode = 1,");
                form.Script.ShouldContain("@disconnect_users = 1,");
                form.Statements.ShouldContain("-- Ms2");
                h.Screenshot("mssql-log-shipping");
                await u.RunForm(admin);

                // The configuration as this server has it.
                await u.Category(admin, "log-shipping");
                var name = ((string)(await Server.ScalarAsync("SELECT @@SERVERNAME"))!).ToUpperInvariant();
                admin.Objects.Select(o => (o.Name, o["role"], o["partner"])).ShouldBe([(db, "PRIMARY", $"{name}.{secondary}"), (secondary, "SECONDARY", $"{name}.{db}")]);
                admin.Objects[0]["monitor"].ShouldBe(name, StringCompareShould.IgnoreCase);

                // A row shipped: the log backed up, copied and restored; the standby secondary reads it.
                await Server.ExecuteAsync("INSERT dbo.t VALUES (2);", db);
                u.Select(admin, db);
                await u.Do(admin, "Agent.Start");
                await BackupUserExtensions.UntilAsync(async () => await Server.ScalarAsync($"SELECT COUNT(*) FROM msdb.dbo.log_shipping_monitor_primary WHERE primary_database = N'{db}' AND last_backup_file IS NOT NULL") is 1, "the log backup", 60);
                u.Select(admin, secondary);
                await u.Do(admin, "Agent.Start");
                await BackupUserExtensions.UntilAsync(async () => await Rows(secondary) is 2, "the restore on the secondary", 90);
                u.Click(u.Find<Button>(T("Monitor.Refresh")));
                await Until(() => !admin.IsBusy && admin.Objects[0]["last_file"].EndsWith(".trn", StringComparison.Ordinal) && admin.Objects[1]["last_file"].EndsWith(".trn", StringComparison.Ordinal), "the last files");
                u.Select(admin, db);
                await u.Act(admin, "Agent.History");
                admin.Results.Rows.ShouldContain(r => r[0] == "LSBackup_" + db && r[2] == "SUCCEEDED");
                u.Select(admin, secondary);
                await u.Act(admin, "Agent.History");
                admin.Results.Rows.Select(r => (r[0], r[2])).ShouldContain(("LSRestore_" + secondary, "SUCCEEDED"));
                admin.Results.Rows.Select(r => (r[0], r[2])).ShouldContain(("LSCopy_" + secondary, "SUCCEEDED"));
                await u.Act(admin, "Ms.A.ShippingReport");
                admin.Results.Rows.ShouldContain(r => r.Contains(db));

                // Removed: the primary's side, then the secondary's.
                u.Select(admin, db);
                await u.Do(admin, "Ms.A.RemoveLogShipping");
                u.Select(admin, secondary);
                await u.Do(admin, "Ms.A.RemoveLogShipping");
                admin.Objects.ShouldBeEmpty();
                (await Server.ScalarAsync($"SELECT COUNT(*) FROM msdb.dbo.sysjobs WHERE name IN (N'LSBackup_{db}', N'LSCopy_{secondary}', N'LSRestore_{secondary}')")).ShouldBe(0);
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            Microsoft.Data.SqlClient.SqlConnection.ClearAllPools(); // the reads of the secondary
            await Server.ExecuteAsync($"""
                IF EXISTS (SELECT 1 FROM msdb.dbo.log_shipping_secondary_databases WHERE secondary_database = N'{secondary}') EXEC master.dbo.sp_delete_log_shipping_secondary_database @secondary_database = N'{secondary}';
                DECLARE @server sysname = @@SERVERNAME;
                IF EXISTS (SELECT 1 FROM msdb.dbo.log_shipping_primary_secondaries WHERE secondary_database = N'{secondary}')
                  EXEC master.dbo.sp_delete_log_shipping_primary_secondary @primary_database = N'{db}', @secondary_server = @server, @secondary_database = N'{secondary}';
                IF EXISTS (SELECT 1 FROM msdb.dbo.log_shipping_primary_databases WHERE primary_database = N'{db}') EXEC master.dbo.sp_delete_log_shipping_primary_database @database = N'{db}';
                EXEC master.dbo.sp_delete_log_shipping_alert_job;
                IF DB_ID(N'{secondary}') IS NOT NULL DROP DATABASE [{secondary}];
                """);
            await Server.DropDatabaseAsync(db);
        }
    }
}
