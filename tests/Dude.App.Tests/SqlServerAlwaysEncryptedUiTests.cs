using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Microsoft.Data.SqlClient;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Always Encrypted as a user sets it up: two column master keys kept in certificate files DUDE makes, a column
/// encryption key, the tables assessed, columns encrypted (one with a key made on the way), a column encrypted again
/// with another key and type, another decrypted, the first master key rotated to the second and dropped, and the data
/// read in plaintext through an Always Encrypted connection all along.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerAlwaysEncryptedUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server), IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dude-ae-ui-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private const string Setup = """
        CREATE TABLE dbo.customers (id int NOT NULL CONSTRAINT pk_customers PRIMARY KEY, name nvarchar(50) NOT NULL, ssn char(11) NULL, note nvarchar(100) NULL);
        INSERT dbo.customers VALUES (1, N'Ana', '123-45-6789', N'first'), (2, N'Bo', NULL, NULL);
        CREATE TABLE dbo.orders (id int PRIMARY KEY, customer int REFERENCES dbo.customers (id));
        """;

    /// <summary>The rows as an Always Encrypted connection reads them.</summary>
    private async Task<string> Plain(string db)
    {
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(Server.ConnectionString(db)) { ColumnEncryptionSetting = SqlConnectionColumnEncryptionSetting.Enabled }.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new SqlCommand("SELECT id, name, ssn, note FROM dbo.customers ORDER BY id", connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add(string.Join('|', Enumerable.Range(0, 4).Select(i => reader.IsDBNull(i) ? "-" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)!.Trim())));
        }

        return string.Join(", ", rows);
    }

    private Task<object?> Encryption(string db, string column) =>
        Server.ScalarAsync($"SELECT CONCAT(c.encryption_type_desc COLLATE DATABASE_DEFAULT, ':', k.name) FROM sys.columns c LEFT JOIN sys.column_encryption_keys k ON k.column_encryption_key_id = c.column_encryption_key_id WHERE c.object_id = OBJECT_ID('dbo.customers') AND c.name = '{column}'", db);

    private static async Task NewMasterKey(User u, MsAdminViewModel admin, string name, string path)
    {
        await u.NewObject(admin);
        u.Fill(T("DataSource.Name"), name);
        u.Pick("KEY_STORE_PROVIDER_NAME", "DUDE_CERTIFICATE_FILE");
        u.Fill("KEY_PATH", path);
        u.Check(T("Ms.F.CreateCertificate"));
        await u.RunForm(admin);
        File.Exists(path).ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("ADMN-0107", "ADMN-0108", "ADMN-0110")]
    public async Task Columns_are_encrypted_with_keys_in_certificate_files_reencrypted_decrypted_and_the_master_key_rotated()
    {
        var db = await Server.NewDatabaseAsync("aeui", Setup);
        var first = Path.Combine(_folder, "first.pfx");
        var second = Path.Combine(_folder, "second.pfx");
        const string Expected = "1|Ana|123-45-6789|first, 2|Bo|-|-";
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "column-master-keys");
                await u.Database(admin, db);
                await NewMasterKey(u, admin, "CMK_First", first);
                h.Screenshot("mssql-column-master-key");
                await NewMasterKey(u, admin, "CMK_Second", second);
                admin.Objects.Select(o => o.Name).ShouldBe(["CMK_First", "CMK_Second"]);
                admin.Objects[0]["provider"].ShouldBe("DUDE_CERTIFICATE_FILE");

                // A key store DUDE does not hold: only the statement, with the path the user names.
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "CMK_Vault");
                u.Pick("KEY_STORE_PROVIDER_NAME", "AZURE_KEY_VAULT");
                u.Fill("KEY_PATH", "https://vault.example/keys/cmk/1");
                u.TryFind<CheckBox>(T("Ms.F.CreateCertificate")).ShouldBeNull();
                admin.Task!.Script.ShouldBe("CREATE COLUMN MASTER KEY [CMK_Vault] WITH (KEY_STORE_PROVIDER_NAME = N'AZURE_KEY_VAULT', KEY_PATH = N'https://vault.example/keys/cmk/1');");
                await u.RunForm(admin);

                // A column encryption key wrapped by the first master key.
                await u.Category(admin, "column-encryption-keys");
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "CEK_One");
                u.Pick("COLUMN_MASTER_KEY", "CMK_First");
                admin.Task!.Script.ShouldStartWith("CREATE COLUMN ENCRYPTION KEY [CEK_One] WITH VALUES (COLUMN_MASTER_KEY = [CMK_First], ALGORITHM = 'RSA_OAEP', ENCRYPTED_VALUE = 0x01");
                u.TryFind<TextBox>("ENCRYPTED_VALUE").ShouldBeNull();
                u.Pick("COLUMN_MASTER_KEY", "CMK_Vault");
                admin.Task!.Script.ShouldBeEmpty(); // the vault's key needs the value made where the vault is
                u.Fill("ENCRYPTED_VALUE", "0x0102");
                admin.Task!.Script.ShouldContain("COLUMN_MASTER_KEY = [CMK_Vault], ALGORITHM = 'RSA_OAEP', ENCRYPTED_VALUE = 0x0102");
                u.Pick("COLUMN_MASTER_KEY", "CMK_First");
                await u.RunForm(admin);
                admin.Objects.ShouldHaveSingleItem().Detail.ShouldBe("CMK_First");

                // The assessment: the customers' columns can be encrypted, the orders' (a foreign key) cannot.
                await u.Category(admin, "encrypted-columns");
                await u.Act(admin, "Ms.A.Assess");
                var reason = admin.Results.Columns.ToList().IndexOf("reason");
                admin.Results.Rows.Where(r => r[0] == "dbo.orders").Select(r => r[reason]).ShouldAllBe(r => r == "FOREIGN KEY");
                admin.Results.Rows.Where(r => r[0] == "dbo.customers").Select(r => r[reason]).ShouldAllBe(r => r == "FOREIGN KEY");
                await Server.ExecuteAsync("DROP TABLE dbo.orders", db);
                u.Click(u.Find<Button>(T("Monitor.Refresh")));
                await Until(() => !admin.IsBusy, "the refresh");
                await u.Act(admin, "Ms.A.Assess");
                admin.Results.Rows.Where(r => r[0] == "dbo.customers").Select(r => r[reason]).ShouldAllBe(r => r == string.Empty);

                // Name and SSN encrypted with the key; the wizard shows the table it makes.
                await u.NewObject(admin);
                await u.Tick("dbo.customers.name");
                await u.Tick("dbo.customers.ssn");
                u.Pick("ENCRYPTION_TYPE", "DETERMINISTIC");
                u.Pick("COLUMN_ENCRYPTION_KEY", "CEK_One");
                admin.Task!.Script.ShouldContain("[name] nvarchar(50) COLLATE Latin1_General_BIN2 ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = [CEK_One], ENCRYPTION_TYPE = DETERMINISTIC");
                admin.Task!.Script.ShouldContain("EXEC sp_rename N'[dbo].[customers_dude_ae]', N'customers';");
                h.Screenshot("mssql-encrypt-columns");
                await u.RunForm(admin);
                (await Encryption(db, "name")).ShouldBe("DETERMINISTIC:CEK_One");
                (await Encryption(db, "ssn")).ShouldBe("DETERMINISTIC:CEK_One");
                (await Server.RowsAsync("SELECT ssn FROM dbo.customers WHERE id = 1", db))[0][0].ShouldBeOfType<byte[]>();
                (await Plain(db)).ShouldBe(Expected);
                admin.Objects.Select(o => o.Name).ShouldBe(["dbo.customers.name", "dbo.customers.ssn"]);

                // The note with a new key made on the way, wrapped by the second master key.
                await u.NewObject(admin);
                await u.Tick("dbo.customers.note");
                u.Pick("ENCRYPTION_TYPE", "RANDOMIZED");
                u.Pick("COLUMN_ENCRYPTION_KEY", T("Ms.F.NewKey"));
                u.Fill(T("Ms.F.NewKeyName"), "CEK_Two");
                u.Pick("COLUMN_MASTER_KEY", "CMK_Second");
                admin.Task!.Script.ShouldStartWith("CREATE COLUMN ENCRYPTION KEY [CEK_Two] WITH VALUES (COLUMN_MASTER_KEY = [CMK_Second]");
                await u.RunForm(admin);
                (await Encryption(db, "note")).ShouldBe("RANDOMIZED:CEK_Two");
                (await Plain(db)).ShouldBe(Expected);

                // The name encrypted again, randomized with the new key; the SSN decrypted.
                u.Select(admin, "dbo.customers.name");
                await u.Act(admin, "Ms.A.Reencrypt");
                u.Pick("ENCRYPTION_TYPE", "RANDOMIZED");
                u.Pick("COLUMN_ENCRYPTION_KEY", "CEK_Two");
                await u.RunForm(admin);
                (await Encryption(db, "name")).ShouldBe("RANDOMIZED:CEK_Two");
                u.Select(admin, "dbo.customers.ssn");
                await u.Act(admin, "Ms.A.Decrypt");
                admin.Task!.Script.ShouldContain("[ssn] char(11) NULL");
                await u.RunForm(admin);
                (await Encryption(db, "ssn")).ShouldBe(":");
                (await Server.ScalarAsync("SELECT ssn FROM dbo.customers WHERE id = 1", db)).ShouldBe("123-45-6789");
                (await Plain(db)).ShouldBe(Expected);

                // The first master key rotated to the second, then dropped; the data still reads.
                await u.Category(admin, "column-master-keys");
                u.Select(admin, "CMK_First");
                await u.Act(admin, "Ms.A.Rotate");
                u.Pick(T("Ms.F.NewMasterKey"), "CMK_Second");
                admin.Task!.Script.ShouldContain("ALTER COLUMN ENCRYPTION KEY [CEK_One] ADD VALUE (COLUMN_MASTER_KEY = [CMK_Second], ALGORITHM = 'RSA_OAEP', ENCRYPTED_VALUE = 0x01");
                admin.Task!.Script.ShouldContain("ALTER COLUMN ENCRYPTION KEY [CEK_One] DROP VALUE (COLUMN_MASTER_KEY = [CMK_First]);");
                await u.RunForm(admin);
                u.Select(admin, "CMK_First");
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.Select(o => o.Name).ShouldBe(["CMK_Second", "CMK_Vault"]);
                File.Delete(first); // the old certificate is no longer needed
                await Server.ExecuteAsync("ALTER TABLE dbo.customers ADD extra int NULL; ", db);
                await u.Category(admin, "encrypted-columns");
                await u.NewObject(admin);
                await u.Tick("dbo.customers.ssn");
                u.Pick("COLUMN_ENCRYPTION_KEY", "CEK_One"); // now wrapped by the second master key only
                await u.RunForm(admin);
                (await Plain(db)).ShouldBe(Expected);

                // A key that stays in use cannot be dropped: the server says so in the status line.
                await u.Category(admin, "column-encryption-keys");
                u.Select(admin, "CEK_Two");
                await u.Do(admin, "Design.Action.drop", succeeds: false);
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.DropDatabaseAsync(db);
        }
    }
}
