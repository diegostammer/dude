using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Always Encrypted in place on SQL Server on Windows (DUDE_TEST_MSSQL_WINDOWS), the platform whose VBS enclaves
/// SQL Server 2022 supports: an enclave-enabled master key and its column key made in the administration tab, then a
/// column encrypted in place (ALTER COLUMN … ENCRYPTED WITH). A server without a configured enclave refuses it and the
/// column stays as it was; the test records the server's answer and its enclave settings. Skipped without the server.
/// </summary>
[Collection(WindowsServerCollection.Name)]
public sealed class WindowsEncryptionUiTests(WindowsTestServer server) : SqlServerToolUiTests(server), IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dude-ae-win-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [AvaloniaFact]
    [Feature("ADMN-0109")]
    public async Task A_column_is_encrypted_in_place_only_where_the_server_has_an_enclave()
    {
        ((WindowsTestServer)Server).Require();
        var db = await Server.NewDatabaseAsync("aewin", "CREATE TABLE dbo.cards (id int NOT NULL PRIMARY KEY, holder nvarchar(40) NULL); INSERT dbo.cards VALUES (1, N'Ana');");
        var enclave = (await Server.RowsAsync("SELECT CAST(value_in_use AS int) FROM sys.configurations WHERE name = 'column encryption enclave type'")).ShouldHaveSingleItem()[0];
        TestContext.Current.TestOutputHelper?.WriteLine($"column encryption enclave type in use: {enclave}");
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "column-master-keys");
                await u.Database(admin, db);
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "CMK_Vbs");
                u.Pick("KEY_STORE_PROVIDER_NAME", "DUDE_CERTIFICATE_FILE");
                u.Fill("KEY_PATH", Path.Combine(_folder, "vbs.pfx"));
                u.Check(T("Ms.F.EnclaveComputations"));
                await u.RunForm(admin);
                (await Server.ScalarAsync("SELECT allow_enclave_computations FROM sys.column_master_keys WHERE name = 'CMK_Vbs'", db)).ShouldBe(1);
                await u.Category(admin, "column-encryption-keys");
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "CEK_Vbs");
                u.Pick("COLUMN_MASTER_KEY", "CMK_Vbs");
                await u.RunForm(admin);

                await u.Category(admin, "encrypted-columns");
                await u.NewObject(admin);
                await u.Tick("dbo.cards.holder");
                u.Pick("ENCRYPTION_TYPE", "RANDOMIZED");
                u.Pick("COLUMN_ENCRYPTION_KEY", "CEK_Vbs");
                u.Pick(T("Ms.F.EncryptionMethod"), T("Ms.F.MethodInPlace"));
                admin.Task!.Script.ShouldBe("ALTER TABLE [dbo].[cards] ALTER COLUMN [holder] nvarchar(40) COLLATE Latin1_General_BIN2 ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = [CEK_Vbs], ENCRYPTION_TYPE = RANDOMIZED, ALGORITHM = 'AEAD_AES_256_CBC_HMAC_SHA_256') NULL WITH (ONLINE = ON);");
                await u.RunForm(admin, succeeds: enclave is 1);
                TestContext.Current.TestOutputHelper?.WriteLine($"in place: {admin.Status}");
                var encryption = await Server.ScalarAsync("SELECT encryption_type_desc FROM sys.columns WHERE object_id = OBJECT_ID('dbo.cards') AND name = 'holder'", db);
                if (enclave is 1)
                {
                    encryption.ShouldBe("RANDOMIZED");
                }
                else
                {
                    admin.StatusIsError.ShouldBeTrue();
                    admin.Status.ShouldNotBeNull().ShouldContain("does not support enclave based computations");
                    encryption.ShouldBeNull();
                }

                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.DropDatabaseAsync(db);
        }
    }
}
