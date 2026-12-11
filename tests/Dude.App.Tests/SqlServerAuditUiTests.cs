using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server encryption and auditing as a user sets them up: certificates (made, backed up, read back from file),
/// master, symmetric and asymmetric keys, transparent data encryption of a database, server audits with server and
/// database audit specifications, and the log viewer on audit files (one audit's or several merged) and on the error
/// log (searched, recycled, archives, the number kept).
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerAuditUiTests(SqlServerUi ms)
{
    private static string Id(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    [AvaloniaFact]
    [Feature("ADMN-0114")]
    public async Task Certificates_and_keys_are_made_and_backed_up_and_a_database_is_encrypted_and_decrypted()
    {
        var db = await ms.NewDatabaseAsync("enc", "CREATE TABLE dbo.t (id int); INSERT dbo.t VALUES (1);");
        var other = await ms.NewDatabaseAsync("enc2");
        var tde = Id("tde");
        var file = $"/var/opt/mssql/data/{Id("cert")}";
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms, db);

            // A master key, then a certificate it protects, backed up with its private key and read back elsewhere.
            await u.Category(admin, "keys");
            await u.NewObject(admin);
            u.Pick(T("Properties.Kind"), "MASTER KEY");
            u.Fill("PASSWORD", "Mk-Pass-2026!");
            await u.RunForm(admin);
            admin.Objects.Select(o => o.Name).ShouldContain("##MS_DatabaseMasterKey##");
            await u.Category(admin, "certificates");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "signer");
            u.Fill("SUBJECT", "DUDE signer");
            u.Fill("EXPIRY_DATE", "2036-01-01");
            await u.RunForm(admin);
            (await ms.ScalarAsync("SELECT CONCAT(subject COLLATE DATABASE_DEFAULT, '|', CONVERT(varchar(10), expiry_date, 23), '|', pvt_key_encryption_type COLLATE DATABASE_DEFAULT) FROM sys.certificates WHERE name = 'signer'", db))
                .ShouldBe("DUDE signer|2036-01-01|MK");
            u.Select(admin, "signer");
            await u.Act(admin, "Ms.A.BackupKey");
            u.Fill("FILE", file + ".cer");
            u.Fill("PRIVATE KEY FILE", file + ".pvk");
            u.Fill("ENCRYPTION BY PASSWORD", "Pvk-Pass-2026!");
            await u.RunForm(admin);
            await u.Database(admin, other);
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "signer_copy");
            u.Pick(T("Ms.F.CertificateSource"), "FROM FILE");
            u.Fill("FILE", file + ".cer");
            u.Fill("PRIVATE KEY FILE", file + ".pvk");
            u.Fill("DECRYPTION BY PASSWORD", "Pvk-Pass-2026!");
            u.Fill("ENCRYPTION BY PASSWORD", "Copy-Pass-2026!");
            await u.RunForm(admin);
            (await ms.ScalarAsync("SELECT CONCAT(subject COLLATE DATABASE_DEFAULT, '|', pvt_key_encryption_type COLLATE DATABASE_DEFAULT) FROM sys.certificates WHERE name = 'signer_copy'", other)).ShouldBe("DUDE signer|PW");
            u.Select(admin, "signer_copy");
            await u.Do(admin, "Design.Action.drop");

            // Symmetric keys by password and by certificate, an asymmetric key; the master key backed up; all dropped.
            await u.Database(admin, db);
            await u.Category(admin, "keys");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "k_password");
            u.Pick("ALGORITHM", "AES_128");
            u.Fill("PASSWORD", "Key-Pass-2026!");
            await u.RunForm(admin);
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "k_cert");
            u.Pick("ENCRYPTION BY", "CERTIFICATE");
            u.Pick("CERTIFICATE", "signer");
            admin.Task!.Script.ShouldBe("CREATE SYMMETRIC KEY [k_cert] WITH ALGORITHM = AES_256 ENCRYPTION BY CERTIFICATE [signer];");
            await u.RunForm(admin);
            await u.NewObject(admin);
            u.Pick(T("Properties.Kind"), "ASYMMETRIC KEY");
            u.Fill(T("DataSource.Name"), "k_rsa");
            u.Pick("ALGORITHM", "RSA_3072");
            await u.RunForm(admin);
            (await ms.ScalarAsync("SELECT CONCAT((SELECT algorithm_desc COLLATE DATABASE_DEFAULT FROM sys.symmetric_keys WHERE name = 'k_password'), '|', (SELECT algorithm_desc COLLATE DATABASE_DEFAULT FROM sys.symmetric_keys WHERE name = 'k_cert'), '|', (SELECT algorithm_desc COLLATE DATABASE_DEFAULT FROM sys.asymmetric_keys WHERE name = 'k_rsa'))", db))
                .ShouldBe("AES_128|AES_256|RSA_3072");
            u.Select(admin, "##MS_DatabaseMasterKey##");
            await u.Act(admin, "Ms.A.BackupKey");
            u.Fill("FILE", file + ".key");
            u.Fill("ENCRYPTION BY PASSWORD", "Bak-Pass-2026!");
            await u.RunForm(admin);
            foreach (var key in new[] { "k_password", "k_cert", "k_rsa" })
            {
                u.Select(admin, key);
                await u.Do(admin, "Design.Action.drop");
            }

            admin.Objects.Select(o => o.Name).ShouldBe(["##MS_DatabaseMasterKey##"]);

            // Transparent data encryption with a new server certificate (and the master key of master when it has none).
            await u.Category(admin, "databases");
            u.Select(admin, db);
            await u.Act(admin, "Ms.A.Encryption");
            u.Pick("ALGORITHM", "AES_256");
            u.Pick("ENCRYPTION BY SERVER CERTIFICATE", "+");
            u.Fill("CREATE CERTIFICATE", tde);
            if (u.TryFind<TextBox>("CREATE MASTER KEY … PASSWORD") is not null)
            {
                u.Fill("CREATE MASTER KEY … PASSWORD", "Master-Pass-2026!");
            }

            h.Screenshot("mssql-admin-tde");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == db)["tde"].ShouldBe("ENCRYPTED");
            await Until(() => Convert.ToInt32(ms.Scalar($"SELECT encryption_state FROM sys.dm_database_encryption_keys WHERE database_id = DB_ID('{db}')", "master"), System.Globalization.CultureInfo.InvariantCulture) == 3, "the encryption scan", 120);
            u.Select(admin, db);
            await u.Act(admin, "Ms.A.Encryption");
            u.Check("ENCRYPTION ON", false);
            admin.Task!.Script.ShouldBe($"USE master; ALTER DATABASE [{db}] SET ENCRYPTION OFF;");
            await u.RunForm(admin);
            (await ms.ScalarAsync($"SELECT is_encrypted FROM sys.databases WHERE name = '{db}'", "master")).ShouldBe(false);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
            await ms.DropDatabaseAsync(other);
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0105", "ADMN-0106")]
    public async Task Audits_with_server_and_database_specifications_write_files_the_log_viewer_reads_and_merges()
    {
        var db = await ms.NewDatabaseAsync("aud", "CREATE TABLE dbo.watched (id int); INSERT dbo.watched VALUES (1);");
        var audit = Id("audit");
        var serverSpec = Id("sspec");
        var dbSpec = Id("dspec");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms, db);
            await u.Category(admin, "audits");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), audit);
            u.Fill("MAXSIZE (MB)", "5");
            u.Fill("MAX_ROLLOVER_FILES", "3");
            u.Fill("QUEUE_DELAY", "1000");
            u.Pick("ON_FAILURE", "CONTINUE");
            u.Fill("WHERE", "server_principal_name = 'sa'");
            await u.RunForm(admin);
            (await ms.ScalarAsync($"SELECT CONCAT(a.type COLLATE DATABASE_DEFAULT, '|', f.max_file_size, '|', f.max_rollover_files, '|', a.predicate COLLATE DATABASE_DEFAULT) FROM sys.server_audits a JOIN sys.server_file_audits f ON f.audit_id = a.audit_id WHERE a.name = '{audit}'", "master"))
                .ShouldBe("FL|5|3|([server_principal_name]='sa')");

            await u.Category(admin, "server-audit-specs");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), serverSpec);
            u.Pick("FOR SERVER AUDIT", audit);
            await u.Tick("DATABASE_CHANGE_GROUP");
            await u.RunForm(admin);
            await u.Category(admin, "database-audit-specs");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), dbSpec);
            u.Pick("FOR SERVER AUDIT", audit);
            u.Fill(T("Ms.F.AuditActions"), "SELECT ON dbo.watched BY public");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == dbSpec)["state"].ShouldBe("ENABLED");

            await u.Category(admin, "audits");
            u.Select(admin, audit);
            await u.Do(admin, "Design.Action.enable");
            await ms.SqlAsync("SELECT * FROM dbo.watched;", db);
            var scratch = await ms.NewDatabaseAsync("audscratch");
            await ms.DropDatabaseAsync(scratch);
            u.Select(admin, audit);
            await u.Do(admin, "Design.Action.disable"); // flushes the files

            // The audit's own files, searched; then every audit file of the folder merged.
            u.Select(admin, audit);
            await u.Act(admin, "Ms.A.ViewLog");
            var log = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsLogViewModel>();
            await Until(() => !log.IsBusy && log.Table.Rows.Count > 0, "the audit records");
            log.Audit.ShouldBe(audit);
            log.Table.Rows.ShouldContain(r => r[1].Trim() == "SL" && r[6].Contains("dbo.watched", StringComparison.Ordinal));
            log.Table.Rows.ShouldContain(r => r[1].Trim() == "CR" && r[6].Contains(scratch, StringComparison.Ordinal));
            u.Fill(T("MsLog.Search"), "watched");
            u.Click(u.Find<Button>(T("MsLog.Find")));
            await Until(() => !log.IsBusy && log.Table.Rows.All(r => r[6].Contains("watched", StringComparison.Ordinal)), "the search");
            u.Fill(T("MsLog.Search"), string.Empty);
            u.Fill(T("MsLog.AuditFiles"), "/var/opt/mssql/data/*.sqlaudit");
            u.Click(u.Find<Button>(T("MsLog.Find")));
            await Until(() => !log.IsBusy && log.Table.Rows.Any(r => r[1].Trim() == "SL"), "the merged files");
            u.Pick(T("MsLog.Audit"), audit);
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !log.IsBusy && log.Table.Rows.Count > 0, "the audit read again");
            h.Screenshot("mssql-audit-log");
            u.Click(u.TabHeader(h, admin));

            // Specifications and the audit dropped.
            await u.Category(admin, "database-audit-specs");
            u.Select(admin, dbSpec);
            await u.Do(admin, "Design.Action.disable");
            u.Select(admin, dbSpec);
            await u.Do(admin, "Design.Action.enable");
            u.Select(admin, dbSpec);
            await u.Do(admin, "Design.Action.drop");
            await u.Category(admin, "server-audit-specs");
            u.Select(admin, serverSpec);
            await u.Do(admin, "Design.Action.disable");
            u.Select(admin, serverSpec);
            await u.Do(admin, "Design.Action.enable");
            u.Select(admin, serverSpec);
            await u.Do(admin, "Design.Action.drop");
            await u.Category(admin, "audits");
            u.Select(admin, audit);
            await u.Do(admin, "Design.Action.drop");
            (await ms.ScalarAsync($"SELECT COUNT(*) FROM sys.server_audits WHERE name = '{audit}'", "master")).ShouldBe(0);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.SqlAsync($"""
                IF EXISTS (SELECT 1 FROM sys.server_audit_specifications WHERE name = '{serverSpec}') BEGIN ALTER SERVER AUDIT SPECIFICATION [{serverSpec}] WITH (STATE = OFF); DROP SERVER AUDIT SPECIFICATION [{serverSpec}]; END
                IF EXISTS (SELECT 1 FROM sys.server_audits WHERE name = '{audit}') BEGIN ALTER SERVER AUDIT [{audit}] WITH (STATE = OFF); DROP SERVER AUDIT [{audit}]; END
                """, "master");
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0129")]
    public async Task The_error_log_is_read_searched_recycled_and_its_archives_opened()
    {
        using var h = new Harness();
        var u = new User(h);
        ms.Add(h);
        await u.ExpandSource(h, "Shop");
        u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.AdminMenu"), T("MsLog.Open"));
        var log = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsLogViewModel>();
        await Until(() => !log.IsBusy && log.Table.Rows.Count > 0, "the error log");
        log.StatusIsError.ShouldBeFalse(log.Status);
        var archives = log.Archives.Count;
        u.Fill(T("MsLog.Search"), "Server process ID");
        u.Click(u.Find<Button>(T("MsLog.Find")));
        await Until(() => !log.IsBusy && log.Table.Rows.Count > 0 && log.Table.Rows.All(r => r[2].Contains("Server process ID", StringComparison.Ordinal)), "the search");
        u.Click(u.Find<Button>(T("Reports.CopyRows")));
        (await h.ClipboardText()).ShouldNotBeNull().ShouldContain("Server process ID");

        // Recycled: a new current log, the old one an archive (searched in too).
        u.Click(u.Find<Button>(T("MsLog.Recycle")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !log.IsBusy && log.Archives.Count > archives, "the new archive");
        u.Pick(T("MsLog.Archive"), "1");
        await Until(() => !log.IsBusy && log.Archive == "1" && log.Table.Rows.Count > 0, "the archive");

        // The number of archives kept: SQL Server on Windows keeps it in its registry; on Linux mssql-conf sets it.
        u.Fill(T("MsLog.Retention"), "12");
        u.Click(u.Find<Button>(T("MsLog.Apply")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !log.IsBusy && log.Status!.Length > 0 && (log.Status.StartsWith(T("MsLog.RetentionElsewhere"), StringComparison.Ordinal) || log.Status.Contains("12", StringComparison.Ordinal)), "the retention");
        h.Screenshot("mssql-error-log");

        // The other logs from the same tab.
        u.Pick(T("MsLog.Kind"), T("MsLog.Mail"));
        await Until(() => !log.IsBusy && log.Table.Columns.Contains("recipients"), "the mail log");
        await h.Services.Connections.DisconnectAllAsync();
    }
}
