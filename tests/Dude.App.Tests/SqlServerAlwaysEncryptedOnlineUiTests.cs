using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Microsoft.Data.SqlClient;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The encryption wizard's other two methods. Online: columns of a table the application keeps writing are encrypted in
/// batches into encrypted copies, the rows changed meanwhile encrypted again, then the copies take the columns' place in
/// a short switch; every change the application made before the switch is there, in ciphertext. In place: the
/// ALTER COLUMN … ENCRYPTED WITH statement with an enclave-enabled master key, which a server without a secure enclave
/// (SQL Server on Linux has none) refuses, leaving the column as it was.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerAlwaysEncryptedOnlineUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server), IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dude-ae-online-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private const string Setup = """
        CREATE TABLE dbo.accounts (id int NOT NULL CONSTRAINT pk_accounts PRIMARY KEY, holder nvarchar(50) NOT NULL, iban varchar(34) NULL);
        INSERT dbo.accounts SELECT value, CONCAT(N'holder ', value), IIF(value % 7 = 0, NULL, CONCAT('DE', value)) FROM GENERATE_SERIES(1, 20000);
        CREATE TABLE dbo.notes (n int NOT NULL, v varchar(10) NULL);
        INSERT dbo.notes VALUES (1, 'one');
        CREATE TABLE dbo.clash (id int NOT NULL PRIMARY KEY, v varchar(10) NULL, v_dude_ae int NULL);
        CREATE TABLE dbo.bound (id int NOT NULL PRIMARY KEY, v varchar(10) NULL);
        INSERT dbo.bound VALUES (1, 'b');
        GO
        CREATE VIEW dbo.bound_view WITH SCHEMABINDING AS SELECT id, v FROM dbo.bound;
        """;

    private Task<object?> Encryption(string db, string table, string column) => Server.ScalarAsync($"""
        SELECT CONCAT(c.encryption_type_desc COLLATE DATABASE_DEFAULT, ':', k.name, ':', c.is_nullable) FROM sys.columns c
        LEFT JOIN sys.column_encryption_keys k ON k.column_encryption_key_id = c.column_encryption_key_id WHERE c.object_id = OBJECT_ID('dbo.{table}') AND c.name = '{column}'
        """, db);

    [AvaloniaFact]
    [Feature("ADMN-0109")]
    public async Task Columns_are_encrypted_online_while_rows_change_and_in_place_where_an_enclave_exists()
    {
        var db = await Server.NewDatabaseAsync("aeon", Setup);
        var path = Path.Combine(_folder, "enclave.pfx");
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "column-master-keys");
                await u.Database(admin, db);

                // A master key allowed in secure enclaves: its metadata signed with the certificate.
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "CMK_Enclave");
                u.Pick("KEY_STORE_PROVIDER_NAME", "DUDE_CERTIFICATE_FILE");
                u.Fill("KEY_PATH", path);
                u.Check(T("Ms.F.EnclaveComputations"));
                admin.Task!.Script.ShouldEndWith(", ENCLAVE_COMPUTATIONS (SIGNATURE = 0x…));");
                await u.RunForm(admin);
                (await Server.ScalarAsync("SELECT allow_enclave_computations FROM sys.column_master_keys WHERE name = 'CMK_Enclave'", db)).ShouldBe(1);
                await u.Category(admin, "column-encryption-keys");
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "CEK_Enclave");
                u.Pick("COLUMN_MASTER_KEY", "CMK_Enclave");
                await u.RunForm(admin);

                // Online: the holder and IBAN of 20,000 accounts, in batches of 500, while the application updates some.
                await u.Category(admin, "encrypted-columns");
                await u.NewObject(admin);
                await u.Tick("dbo.accounts.holder");
                await u.Tick("dbo.accounts.iban");
                u.Pick("ENCRYPTION_TYPE", "RANDOMIZED");
                u.Pick("COLUMN_ENCRYPTION_KEY", "CEK_Enclave");
                u.Pick(T("Ms.F.EncryptionMethod"), T("Ms.F.MethodOnline"));
                u.Fill(T("Ms.F.BatchSize"), "0");
                admin.Task!.Script.ShouldContain("in batches of 1000"); // not a batch size: the default
                u.Fill(T("Ms.F.BatchSize"), "many");
                admin.Task!.Script.ShouldContain("in batches of 1000");
                u.Fill(T("Ms.F.BatchSize"), "500");
                var script = admin.Task!.Script;
                script.ShouldContain("ALTER TABLE [dbo].[accounts] ADD [holder_dude_ae] nvarchar(50) COLLATE Latin1_General_BIN2 ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = [CEK_Enclave], ENCRYPTION_TYPE = RANDOMIZED");
                script.ShouldContain("CREATE TRIGGER [dbo].[accounts_dude_ae_tr] ON [dbo].[accounts] AFTER UPDATE");
                script.ShouldContain("-- rows of [dbo].[accounts] encrypted by DUDE in batches of 500");
                script.ShouldContain("EXEC sp_rename N'[dbo].[accounts].[iban_dude_ae]', N'iban', 'COLUMN';");
                script.ShouldContain("ALTER TABLE [dbo].[accounts] ALTER COLUMN [holder] nvarchar(50) COLLATE Latin1_General_BIN2 ENCRYPTED WITH");
                script.ShouldNotContain("ALTER COLUMN [iban]"); // nullable: nothing to put back
                h.Screenshot("mssql-encrypt-online");

                using var stop = new CancellationTokenSource();
                var updates = 0;
                var application = Task.Run(async () =>
                {
                    await using var connection = new SqlConnection(Server.ConnectionString(db));
                    await connection.OpenAsync(stop.Token);
                    while (!stop.IsCancellationRequested)
                    {
                        try
                        {
                            await using var update = new SqlCommand("UPDATE dbo.accounts SET iban = CONCAT('UPD', id) WHERE id % 1000 = 0", connection);
                            await update.ExecuteNonQueryAsync(stop.Token);
                            updates++;
                        }
                        catch (SqlException)
                        {
                            return; // the column is encrypted now: plaintext no longer goes in
                        }

                        await Task.Delay(20, stop.Token).ConfigureAwait(false);
                    }
                }, stop.Token);
                await Until(() => updates > 0, "the application's first update");
                await u.RunForm(admin);
                await stop.CancelAsync();
                try
                {
                    await application;
                }
                catch (OperationCanceledException)
                {
                }

                updates.ShouldBeGreaterThan(1);
                (await Encryption(db, "accounts", "holder")).ShouldBe("RANDOMIZED:CEK_Enclave:0");
                (await Encryption(db, "accounts", "iban")).ShouldBe("RANDOMIZED:CEK_Enclave:1");
                (await Server.ScalarAsync("SELECT COUNT(*) FROM sys.objects WHERE name LIKE 'accounts[_]dude[_]ae%'", db)).ShouldBe(0);
                await using (var connection = new SqlConnection(new SqlConnectionStringBuilder(Server.ConnectionString(db)) { ColumnEncryptionSetting = SqlConnectionColumnEncryptionSetting.Enabled }.ConnectionString))
                {
                    await connection.OpenAsync(TestContext.Current.CancellationToken);
                    await using var read = new SqlCommand("SELECT id, holder, iban FROM dbo.accounts ORDER BY id", connection);
                    await using var reader = await read.ExecuteReaderAsync(TestContext.Current.CancellationToken);
                    var rows = 0;
                    while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                    {
                        var id = reader.GetInt32(0);
                        reader.GetString(1).ShouldBe($"holder {id}");
                        var iban = reader.IsDBNull(2) ? null : reader.GetString(2);
                        iban.ShouldBe(id % 1000 == 0 ? $"UPD{id}" : id % 7 == 0 ? null : $"DE{id}", $"row {id}");
                        rows++;
                    }

                    rows.ShouldBe(20000);
                }

                // A table without a primary key cannot be encrypted online: the script says why, and so does the run.
                await u.NewObject(admin);
                await u.Tick("dbo.notes.v");
                u.Pick("COLUMN_ENCRYPTION_KEY", "CEK_Enclave");
                u.Pick(T("Ms.F.EncryptionMethod"), T("Ms.F.MethodOnline"));
                admin.Task!.Script.ShouldContain("-- [dbo].[notes]: no primary key");
                await u.RunForm(admin, succeeds: false);
                admin.Status.ShouldNotBeNull().ShouldContain("no primary key");
                (await Encryption(db, "notes", "v")).ShouldBe("::1");

                // In place, with the enclave-enabled key: the statement, then the server's refusal.
                u.Pick(T("Ms.F.EncryptionMethod"), T("Ms.F.MethodInPlace"));
                admin.Task!.Script.ShouldBe("ALTER TABLE [dbo].[notes] ALTER COLUMN [v] varchar(10) COLLATE Latin1_General_BIN2 ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = [CEK_Enclave], ENCRYPTION_TYPE = DETERMINISTIC, ALGORITHM = 'AEAD_AES_256_CBC_HMAC_SHA_256') NULL WITH (ONLINE = ON);");
                h.Screenshot("mssql-encrypt-in-place");
                await u.RunForm(admin, succeeds: false);
                admin.Status.ShouldNotBeNull().ShouldContain("does not support enclave based computations");
                admin.StatusIsError.ShouldBeTrue();
                (await Encryption(db, "notes", "v")).ShouldBe("::1");

                // A failure before the switch takes away only what the encryption made: here the copy's name is taken, so
                // nothing was made; there a schema-bound view keeps the column from being dropped at the switch, so the
                // trigger, the batch table and the copy go and the column stays as it was.
                await u.NewObject(admin);
                await u.Tick("dbo.clash.v");
                u.Pick("COLUMN_ENCRYPTION_KEY", "CEK_Enclave");
                u.Pick(T("Ms.F.EncryptionMethod"), T("Ms.F.MethodOnline"));
                await u.RunForm(admin, succeeds: false);
                (await Server.ScalarAsync("SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.clash')", db)).ShouldBe(3);
                await u.NewObject(admin);
                await u.Tick("dbo.bound.v");
                u.Pick("COLUMN_ENCRYPTION_KEY", "CEK_Enclave");
                u.Pick(T("Ms.F.EncryptionMethod"), T("Ms.F.MethodOnline"));
                await u.RunForm(admin, succeeds: false);
                admin.Status.ShouldNotBeNull().ShouldContain("bound_view");
                (await Server.ScalarAsync("SELECT COUNT(*) FROM sys.objects WHERE name LIKE 'bound[_]dude[_]ae%'", db)).ShouldBe(0);
                (await Server.ScalarAsync("SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.bound')", db)).ShouldBe(2);
                (await Encryption(db, "bound", "v")).ShouldBe("::1");

                // The table rebuilt, as before, is still the first method.
                await u.NewObject(admin);
                await u.Tick("dbo.notes.v");
                u.Pick("COLUMN_ENCRYPTION_KEY", "CEK_Enclave");
                u.Pick(T("Ms.F.EncryptionMethod"), T("Ms.F.MethodRebuild"));
                admin.Task!.Script.ShouldContain("CREATE TABLE [dbo].[notes_dude_ae]");
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.DropDatabaseAsync(db);
        }
    }
}
