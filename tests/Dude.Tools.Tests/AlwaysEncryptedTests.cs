using System.Security.Cryptography;
using Dude.Testing;
using Dude.Tools.SqlServer;
using Microsoft.Data.SqlClient;

namespace Dude.Tools.Tests;

/// <summary>
/// DUDE's Always Encrypted key store (certificate files) and the column encryption that rebuilds a table: keys wrapped
/// and unwrapped, signatures checked, definitions and scripts written, and a real table encrypted, read through an
/// Always Encrypted connection and decrypted again.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class AlwaysEncryptedTests(SqlServerTestServer server) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dude-ae-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Certificate(string name)
    {
        var path = Path.Combine(_folder, "sub", name + ".pfx");
        AlwaysEncrypted.CreateCertificate(path, name);
        return path;
    }

    [Fact]
    public void Keys_are_wrapped_unwrapped_and_signed_with_a_certificate_file()
    {
        var path = Certificate("Cmk");
        var key = AlwaysEncrypted.NewKey();
        key.Length.ShouldBe(32);
        var wrapped = AlwaysEncrypted.Wrap(path, key);
        wrapped.ShouldStartWith("0x01");
        AlwaysEncrypted.Unwrap(path, wrapped).ShouldBe(key);
        AlwaysEncrypted.Bytes(wrapped[2..]).ShouldBe(AlwaysEncrypted.Bytes(wrapped));

        // Another certificate cannot unwrap it: the signature does not match.
        var other = Certificate("Other");
        Should.Throw<CryptographicException>(() => AlwaysEncrypted.Unwrap(other, wrapped));
        var provider = AlwaysEncrypted.Provider;
        Should.Throw<CryptographicException>(() => provider.DecryptColumnEncryptionKey(path, "RSA_OAEP", [2, 0, 0, 0, 0]));
        Should.Throw<CryptographicException>(() => provider.DecryptColumnEncryptionKey(path, "rsa_oaep", [1, 0]));
        Should.Throw<CryptographicException>(() => provider.DecryptColumnEncryptionKey(path, "RSA_OAEP", [1, 0, 0, 0, 0]));
        Should.Throw<ArgumentException>(() => provider.EncryptColumnEncryptionKey(path, "RSA_PKCS1", key));
        Should.Throw<ArgumentNullException>(() => provider.EncryptColumnEncryptionKey(null!, "RSA_OAEP", key));
        Should.Throw<ArgumentNullException>(() => provider.DecryptColumnEncryptionKey(null!, "RSA_OAEP", key));
        Should.Throw<ArgumentNullException>(() => provider.DecryptColumnEncryptionKey(path, "RSA_OAEP", null!));

        // The metadata signature covers the path and the enclave flag.
        var signature = AlwaysEncrypted.Signature(path);
        provider.VerifyColumnMasterKeyMetadata(path, true, AlwaysEncrypted.Bytes(signature)).ShouldBeTrue();
        provider.VerifyColumnMasterKeyMetadata(path, false, AlwaysEncrypted.Bytes(signature)).ShouldBeFalse();
        provider.VerifyColumnMasterKeyMetadata(path, false, provider.SignColumnMasterKeyMetadata(path, false)).ShouldBeTrue();
        Should.Throw<ArgumentNullException>(() => provider.SignColumnMasterKeyMetadata(null!, true));
        Should.Throw<ArgumentNullException>(() => provider.VerifyColumnMasterKeyMetadata(null!, true, []));

        // A certificate with an EC key has no RSA key to wrap with.
        var ec = Path.Combine(_folder, "ec.pfx");
        using (var curve = ECDsa.Create())
        {
            var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=ec", curve, HashAlgorithmName.SHA256);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
            File.WriteAllBytes(ec, certificate.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pkcs12));
        }

        Should.Throw<CryptographicException>(() => AlwaysEncrypted.Wrap(ec, key)).Message.ShouldContain("no RSA key");
        Should.Throw<CryptographicException>(() => provider.VerifyColumnMasterKeyMetadata(ec, true, []));
        AlwaysEncrypted.CanUse(CertificateFileKeyStoreProvider.Name).ShouldBeTrue();
        AlwaysEncrypted.CanUse("MSSQL_CERTIFICATE_STORE").ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.Bytes(null!));
        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.CreateCertificate(null!, "x"));
        AlwaysEncrypted.Register();
        AlwaysEncrypted.Register(); // once per process: the second call does nothing
    }

    [Fact]
    [Feature("ADMN-0109")]
    public async Task The_online_and_in_place_scripts_follow_the_targets()
    {
        var id = new EncryptedColumnShape("id", "int", false);
        var name = new EncryptedColumnShape("name", "nvarchar(50)", false);
        var note = new EncryptedColumnShape("note", "varchar(10)", true);
        var table = new EncryptedTableShape("dbo", "t", [id, name, note]) { PrimaryKey = "pk_t", PrimaryKeyColumns = ["id"] };
        ColumnEncryptionTarget[] targets = [new("NAME", "K", "RANDOMIZED"), new("note", "K")];

        AlwaysEncrypted.OnlineRefusal(table, targets).ShouldBeNull();
        AlwaysEncrypted.OnlineRefusal(table, [new("ID", "K")]).ShouldBe("[dbo].[t].[ID]: part of the primary key");
        AlwaysEncrypted.OnlineRefusal(table with { PrimaryKeyColumns = [] }, targets).ShouldBe("[dbo].[t]: no primary key");
        AlwaysEncrypted.ShadowColumn("v").ShouldBe("v_dude_ae");
        AlwaysEncrypted.ShadowTrigger(table).ShouldBe("[dbo].[t_dude_ae_tr]");
        AlwaysEncrypted.BatchTable(table).ShouldBe("[dbo].[t_dude_ae_batch]");

        var start = AlwaysEncrypted.OnlineStart(table, targets);
        start[0].ShouldBe("ALTER TABLE [dbo].[t] ADD [name_dude_ae] nvarchar(50) COLLATE Latin1_General_BIN2 ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = [K], ENCRYPTION_TYPE = RANDOMIZED, ALGORITHM = 'AEAD_AES_256_CBC_HMAC_SHA_256') NULL, "
            + "[note_dude_ae] varchar(10) COLLATE Latin1_General_BIN2 ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = [K], ENCRYPTION_TYPE = DETERMINISTIC, ALGORITHM = 'AEAD_AES_256_CBC_HMAC_SHA_256') NULL;");
        start[1].ShouldStartWith("CREATE TABLE [dbo].[t_dude_ae_batch] ([id] int NOT NULL, [name_dude_ae] nvarchar(50)");
        start[2].ShouldContain("IF UPDATE([name]) OR UPDATE([note])");
        start[2].ShouldContain("UPDATE x SET [name_dude_ae] = NULL, [note_dude_ae] = NULL FROM [dbo].[t] x JOIN inserted i ON x.[id] = i.[id];");

        AlwaysEncrypted.OnlineSwitch(table, targets).ShouldBe(
        [
            "DROP TRIGGER [dbo].[t_dude_ae_tr];",
            "DROP TABLE [dbo].[t_dude_ae_batch];",
            "ALTER TABLE [dbo].[t] DROP COLUMN [name];",
            "EXEC sp_rename N'[dbo].[t].[name_dude_ae]', N'name', 'COLUMN';",
            "ALTER TABLE [dbo].[t] ALTER COLUMN [name] nvarchar(50) COLLATE Latin1_General_BIN2 ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = [K], ENCRYPTION_TYPE = RANDOMIZED, ALGORITHM = 'AEAD_AES_256_CBC_HMAC_SHA_256') NOT NULL;",
            "ALTER TABLE [dbo].[t] DROP COLUMN [note];",
            "EXEC sp_rename N'[dbo].[t].[note_dude_ae]', N'note', 'COLUMN';",
        ]);
        AlwaysEncrypted.OnlineUndo(table, targets, 3).ShouldBe(["DROP TRIGGER [dbo].[t_dude_ae_tr];", "DROP TABLE [dbo].[t_dude_ae_batch];", "ALTER TABLE [dbo].[t] DROP COLUMN [name_dude_ae], [note_dude_ae];"]);
        AlwaysEncrypted.OnlineUndo(table, targets, 1).ShouldBe(["ALTER TABLE [dbo].[t] DROP COLUMN [name_dude_ae], [note_dude_ae];"]);
        AlwaysEncrypted.OnlineUndo(table, targets, 0).ShouldBeEmpty();
        var script = AlwaysEncrypted.OnlineScript(table, targets, 500);
        script.Count.ShouldBe(3 + 1 + 7);
        script[3].ShouldBe("-- rows of [dbo].[t] encrypted by DUDE in batches of 500 through an Always Encrypted connection, changed rows again until none are left");

        AlwaysEncrypted.InPlace(table, targets).ShouldBe(
        [
            "ALTER TABLE [dbo].[t] ALTER COLUMN [name] nvarchar(50) COLLATE Latin1_General_BIN2 ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = [K], ENCRYPTION_TYPE = RANDOMIZED, ALGORITHM = 'AEAD_AES_256_CBC_HMAC_SHA_256') NOT NULL WITH (ONLINE = ON);",
            "ALTER TABLE [dbo].[t] ALTER COLUMN [note] varchar(10) COLLATE Latin1_General_BIN2 ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = [K], ENCRYPTION_TYPE = DETERMINISTIC, ALGORITHM = 'AEAD_AES_256_CBC_HMAC_SHA_256') NULL WITH (ONLINE = ON);",
        ]);

        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.OnlineRefusal(null!, targets));
        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.OnlineRefusal(table, null!));
        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.ShadowTrigger(null!));
        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.BatchTable(null!));
        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.OnlineStart(null!, targets));
        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.OnlineSwitch(null!, targets));
        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.OnlineUndo(null!, targets, 0));
        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.InPlace(null!, targets));
        await Should.ThrowAsync<ArgumentNullException>(() => AlwaysEncrypted.EncryptInPlaceAsync("Server=x", null!));
        await Should.ThrowAsync<ArgumentNullException>(() => AlwaysEncrypted.EncryptOnlineAsync("Server=x", null!, targets, 10, new Progress<long>()));
        await Should.ThrowAsync<ArgumentNullException>(() => AlwaysEncrypted.EncryptOnlineAsync("Server=x", table, targets, 10, null!));
        await Should.ThrowAsync<InvalidOperationException>(() => AlwaysEncrypted.EncryptOnlineAsync("Server=x", table, [new("id", "K")], 10, new Progress<long>()));
    }

    [Fact]
    public void Definitions_and_scripts_follow_the_targets()
    {
        var name = new EncryptedColumnShape("name", "nvarchar(50)", true) { Collation = "SQL_Latin1_General_CP1_CI_AS" };
        AlwaysEncrypted.Definition(name, new ColumnEncryptionTarget("name", "K", "RANDOMIZED"))
            .ShouldBe("[name] nvarchar(50) COLLATE Latin1_General_BIN2 ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = [K], ENCRYPTION_TYPE = RANDOMIZED, ALGORITHM = 'AEAD_AES_256_CBC_HMAC_SHA_256') NULL");
        AlwaysEncrypted.Definition(name, null).ShouldBe("[name] nvarchar(50) COLLATE SQL_Latin1_General_CP1_CI_AS NULL");
        var encrypted = new EncryptedColumnShape("ssn", "char(11)", false) { Collation = "Latin1_General_BIN2", Key = "K", EncryptionType = "DETERMINISTIC" };
        AlwaysEncrypted.Definition(encrypted, null).ShouldContain("ENCRYPTION_TYPE = DETERMINISTIC");
        AlwaysEncrypted.Definition(encrypted, new ColumnEncryptionTarget("ssn", null)).ShouldBe("[ssn] char(11) NOT NULL");
        new EncryptedColumnShape("v", "varchar(10)", true).IsText.ShouldBeTrue();
        new EncryptedColumnShape("v", "nchar(10)", true).IsText.ShouldBeTrue();
        new EncryptedColumnShape("v", "varbinary(10)", true).IsText.ShouldBeFalse();
        var id = new EncryptedColumnShape("id", "int", false) { Identity = "IDENTITY(1, 1)" };
        AlwaysEncrypted.Definition(id, null).ShouldBe("[id] int IDENTITY(1, 1) NOT NULL");
        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.Definition(null!, null));

        var table = new EncryptedTableShape("dbo", "t", [id, name]) { PrimaryKey = "pk_t", PrimaryKeyColumns = ["id"], PrimaryKeyClustered = false };
        var script = AlwaysEncrypted.Script(table, [new ColumnEncryptionTarget("NAME", "K")]);
        script[0].ShouldBe("CREATE TABLE [dbo].[t_dude_ae] (\n  [id] int IDENTITY(1, 1) NOT NULL,\n  [name] nvarchar(50) COLLATE Latin1_General_BIN2 ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = [K], ENCRYPTION_TYPE = DETERMINISTIC, ALGORITHM = 'AEAD_AES_256_CBC_HMAC_SHA_256') NULL\n);");
        script[1].ShouldStartWith("-- rows of [dbo].[t]");
        script.Skip(2).ShouldBe(["DROP TABLE [dbo].[t];", "EXEC sp_rename N'[dbo].[t_dude_ae]', N't';", "ALTER TABLE [dbo].[t] ADD CONSTRAINT [pk_t] PRIMARY KEY NONCLUSTERED ([id]);"]);
        AlwaysEncrypted.Swap(table with { PrimaryKey = null }).Count.ShouldBe(2);
        AlwaysEncrypted.Swap(table with { PrimaryKeyColumns = [] }).Count.ShouldBe(2);
        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.CreateTable(null!, []));
        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.Swap(null!));
        Should.Throw<ArgumentNullException>(() => AlwaysEncrypted.WorkTable(null!));

        var shapes = AlwaysEncrypted.Shapes(
        [
            ["dbo", "t", "id", "int", "False", "IDENTITY(1, 1)", "", "", "", "pk_t", "1", "id"],
            ["dbo", "t", "name", "nvarchar(50)", "1", "", "Latin1_General_BIN2", "K", "RANDOMIZED", "pk_t", "1", "id"],
            ["dbo", "u", "x", "int", "True", "", "", "", "", "", "0", ""],
        ]);
        shapes.Count.ShouldBe(2);
        shapes[0].Columns[1].ShouldBe(new EncryptedColumnShape("name", "nvarchar(50)", true) { Collation = "Latin1_General_BIN2", Key = "K", EncryptionType = "RANDOMIZED" });
        shapes[0].PrimaryKeyColumns.ShouldBe(["id"]);
        shapes[0].PrimaryKeyClustered.ShouldBeTrue();
        shapes[1].PrimaryKey.ShouldBeNull();
        shapes[1].PrimaryKeyColumns.ShouldBeEmpty();
        shapes[1].PrimaryKeyClustered.ShouldBeFalse();
    }

    [Fact]
    public async Task A_table_is_encrypted_read_through_the_key_and_decrypted()
    {
        var path = Certificate("Live");
        var key = AlwaysEncrypted.NewKey();
        var db = await server.NewDatabaseAsync("ae", $"""
            CREATE COLUMN MASTER KEY cmk WITH (KEY_STORE_PROVIDER_NAME = N'DUDE_CERTIFICATE_FILE', KEY_PATH = N'{path}');
            GO
            CREATE COLUMN ENCRYPTION KEY cek WITH VALUES (COLUMN_MASTER_KEY = cmk, ALGORITHM = 'RSA_OAEP', ENCRYPTED_VALUE = {AlwaysEncrypted.Wrap(path, key)});
            GO
            CREATE TABLE dbo.people (id int IDENTITY(10, 5) CONSTRAINT pk_people PRIMARY KEY, name nvarchar(40) NULL, born date NOT NULL);
            INSERT dbo.people (name, born) VALUES (N'Ana', '1990-01-02'), (NULL, '2000-03-04');
            """);
        try
        {
            var connection = server.ConnectionString(db);
            async Task<AlwaysEncryptedShape> Shape()
            {
                var rows = (await server.RowsAsync(AlwaysEncrypted.ShapeQuery, db)).Select(r => (IReadOnlyList<string>)[.. r.Select(v => TSql.Text(v) ?? string.Empty)]);
                return new AlwaysEncryptedShape(AlwaysEncrypted.Shapes(rows).Single());
            }

            var shape = await Shape();
            shape.Table.PrimaryKeyColumns.ShouldBe(["id"]);
            (await AlwaysEncrypted.MigrateAsync(connection, shape.Table, [new ColumnEncryptionTarget("name", "cek"), new ColumnEncryptionTarget("born", "cek", "RANDOMIZED")], TestContext.Current.CancellationToken)).ShouldBe(2);
            (await server.ScalarAsync("SELECT STRING_AGG(CONCAT(name, ':', encryption_type_desc COLLATE DATABASE_DEFAULT), ',') WITHIN GROUP (ORDER BY column_id) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.people')", db))
                .ShouldBe("id:,name:DETERMINISTIC,born:RANDOMIZED");
            (await server.ScalarAsync("SELECT name FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID('dbo.people')", db)).ShouldBe("pk_people");
            (await server.RowsAsync("SELECT name FROM dbo.people WHERE id = 10", db))[0][0].ShouldBeOfType<byte[]>();

            // Through an Always Encrypted connection the values read as they were, identities kept.
            await using (var read = new SqlConnection(new SqlConnectionStringBuilder(connection) { ColumnEncryptionSetting = SqlConnectionColumnEncryptionSetting.Enabled }.ConnectionString))
            {
                await read.OpenAsync(TestContext.Current.CancellationToken);
                await using var command = new SqlCommand("SELECT id, name, born FROM dbo.people ORDER BY id", read);
                await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
                (await reader.ReadAsync(TestContext.Current.CancellationToken)).ShouldBeTrue();
                (reader.GetInt32(0), reader.GetString(1), reader.GetDateTime(2)).ShouldBe((10, "Ana", new DateTime(1990, 1, 2)));
                (await reader.ReadAsync(TestContext.Current.CancellationToken)).ShouldBeTrue();
                (reader.GetInt32(0), reader.IsDBNull(1)).ShouldBe((15, true));
            }

            // One column encrypted another way while the other stays encrypted: the rows go through decrypted.
            shape = await Shape();
            await AlwaysEncrypted.MigrateAsync(connection, shape.Table, [new ColumnEncryptionTarget("born", "cek", "DETERMINISTIC")], TestContext.Current.CancellationToken);
            (await server.ScalarAsync("SELECT STRING_AGG(CONCAT(name, ':', encryption_type_desc COLLATE DATABASE_DEFAULT), ',') WITHIN GROUP (ORDER BY column_id) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.people')", db))
                .ShouldBe("id:,name:DETERMINISTIC,born:DETERMINISTIC");

            // Decrypted again: plaintext, the data unchanged.
            shape = await Shape();
            shape.Table.Columns[1].Key.ShouldBe("cek");
            await AlwaysEncrypted.MigrateAsync(connection, shape.Table, [new ColumnEncryptionTarget("name", null), new ColumnEncryptionTarget("born", null)], TestContext.Current.CancellationToken);
            (await server.ScalarAsync("SELECT STRING_AGG(CONCAT(id, '=', ISNULL(name, '-'), '/', born), ',') WITHIN GROUP (ORDER BY id) FROM dbo.people", db)).ShouldBe("10=Ana/1990-01-02,15=-/2000-03-04");
            await Should.ThrowAsync<ArgumentNullException>(() => AlwaysEncrypted.MigrateAsync(connection, null!, []));

            // A copy that fails leaves the table as it was and takes the new one away.
            shape = await Shape();
            var ghost = shape.Table with { Columns = [.. shape.Table.Columns, new EncryptedColumnShape("ghost", "int", true)] };
            await Should.ThrowAsync<SqlException>(() => AlwaysEncrypted.MigrateAsync(connection, ghost, [new ColumnEncryptionTarget("name", "cek")]));
            (await server.ScalarAsync("SELECT COUNT(*) FROM sys.tables WHERE name = 'people_dude_ae'", db)).ShouldBe(0);
            (await server.ScalarAsync("SELECT COUNT(*) FROM dbo.people", db)).ShouldBe(2);

            // A table without an identity column is copied as it is.
            await server.ExecuteAsync("CREATE TABLE dbo.notes (n nvarchar(10) NULL); INSERT dbo.notes VALUES (N'x');", db);
            var notes = AlwaysEncrypted.Shapes((await server.RowsAsync(AlwaysEncrypted.ShapeQuery, db)).Select(r => (IReadOnlyList<string>)[.. r.Select(v => TSql.Text(v) ?? string.Empty)])).Single(t => t.Table == "notes");
            (await AlwaysEncrypted.MigrateAsync(connection, notes, [new ColumnEncryptionTarget("n", "cek")], TestContext.Current.CancellationToken)).ShouldBe(1);
        }
        finally
        {
            await server.DropDatabaseAsync(db);
        }
    }

    /// <summary>A table's shape as the test reads it back.</summary>
    private sealed record AlwaysEncryptedShape(EncryptedTableShape Table);
}
