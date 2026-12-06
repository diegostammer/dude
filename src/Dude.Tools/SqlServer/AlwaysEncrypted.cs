using System.Buffers.Binary;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Dude.Sdk;
using Microsoft.Data.SqlClient;

namespace Dude.Tools.SqlServer;

/// <summary>
/// A column master key kept in a certificate file (PKCS #12, no password) on the user's machine: DUDE's own key store for
/// Always Encrypted, usable on every system (the Windows certificate store is not). The key path is the file's full path.
/// Column encryption keys are wrapped with RSA-OAEP in the layout Microsoft documents for its key stores: a version byte,
/// the lengths and text of the key path, the ciphertext, and an RSA signature over all of it.
/// </summary>
public sealed class CertificateFileKeyStoreProvider : SqlColumnEncryptionKeyStoreProvider
{
    /// <summary>The provider's name in CREATE COLUMN MASTER KEY (KEY_STORE_PROVIDER_NAME).</summary>
    public const string Name = "DUDE_CERTIFICATE_FILE";

    /// <summary>The only wrapping algorithm of column encryption keys.</summary>
    public const string Algorithm = "RSA_OAEP";

    private const byte Version = 1;

    private static RSA Key(string path, bool withPrivate)
    {
        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(path, null, X509KeyStorageFlags.Exportable);
        return (withPrivate ? certificate.GetRSAPrivateKey() : certificate.GetRSAPublicKey())
            ?? throw new CryptographicException($"The certificate in {path} has no RSA key.");
    }

    private static void CheckAlgorithm(string algorithm)
    {
        if (!string.Equals(algorithm, Algorithm, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Column encryption keys are wrapped with {Algorithm}, not {algorithm}.", nameof(algorithm));
        }
    }

    public override byte[] EncryptColumnEncryptionKey(string masterKeyPath, string encryptionAlgorithm, byte[] columnEncryptionKey)
    {
        ArgumentNullException.ThrowIfNull(masterKeyPath);
        CheckAlgorithm(encryptionAlgorithm);
        using var rsa = Key(masterKeyPath, withPrivate: true);
        var path = Encoding.Unicode.GetBytes(masterKeyPath.ToLowerInvariant());
        var cipher = rsa.Encrypt(columnEncryptionKey, RSAEncryptionPadding.OaepSHA1);
        var body = new byte[1 + 2 + 2 + path.Length + cipher.Length];
        body[0] = Version;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), (ushort)path.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(3), (ushort)cipher.Length);
        path.CopyTo(body, 5);
        cipher.CopyTo(body, 5 + path.Length);
        var signature = rsa.SignData(body, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return [.. body, .. signature];
    }

    public override byte[] DecryptColumnEncryptionKey(string masterKeyPath, string encryptionAlgorithm, byte[] encryptedColumnEncryptionKey)
    {
        ArgumentNullException.ThrowIfNull(masterKeyPath);
        ArgumentNullException.ThrowIfNull(encryptedColumnEncryptionKey);
        CheckAlgorithm(encryptionAlgorithm);
        var value = encryptedColumnEncryptionKey;
        if (value.Length < 5 || value[0] != Version)
        {
            throw new CryptographicException("The encrypted column encryption key is not in the expected format.");
        }

        var pathLength = BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(1));
        var cipherLength = BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(3));
        var signed = 5 + pathLength + cipherLength;
        using var rsa = Key(masterKeyPath, withPrivate: true);
        if (value.Length <= signed || !rsa.VerifyData(value.AsSpan(0, signed), value.AsSpan(signed), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
        {
            throw new CryptographicException($"The encrypted column encryption key was not made with the key in {masterKeyPath}.");
        }

        return rsa.Decrypt(value.AsSpan(5 + pathLength, cipherLength).ToArray(), RSAEncryptionPadding.OaepSHA1);
    }

    /// <summary>What the signature of a column master key's metadata covers: provider, path and enclave use, lower case.</summary>
    private static byte[] Metadata(string masterKeyPath, bool allowEnclaveComputations) =>
        Encoding.Unicode.GetBytes((Name + masterKeyPath + (allowEnclaveComputations ? "true" : "false")).ToLowerInvariant());

    public override byte[] SignColumnMasterKeyMetadata(string masterKeyPath, bool allowEnclaveComputations)
    {
        ArgumentNullException.ThrowIfNull(masterKeyPath);
        using var rsa = Key(masterKeyPath, withPrivate: true);
        return rsa.SignData(Metadata(masterKeyPath, allowEnclaveComputations), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    public override bool VerifyColumnMasterKeyMetadata(string masterKeyPath, bool allowEnclaveComputations, byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(masterKeyPath);
        using var rsa = Key(masterKeyPath, withPrivate: false);
        return rsa.VerifyData(Metadata(masterKeyPath, allowEnclaveComputations), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }
}

/// <summary>A column of a table as Always Encrypted sees it: its type and, when encrypted, its key and encryption type.</summary>
public sealed record EncryptedColumnShape(string Name, string Type, bool Nullable)
{
    /// <summary>IDENTITY(seed, increment) when it is an identity column.</summary>
    public string? Identity { get; init; }

    public string? Collation { get; init; }

    /// <summary>The column encryption key that protects it (null: plaintext).</summary>
    public string? Key { get; init; }

    /// <summary>DETERMINISTIC or RANDOMIZED when encrypted.</summary>
    public string? EncryptionType { get; init; }

    /// <summary>Whether the type holds text (char, varchar, nchar, nvarchar): encrypted, it takes a BIN2 collation.</summary>
    public bool IsText => Type.StartsWith("char", StringComparison.OrdinalIgnoreCase) || Type.StartsWith("varchar", StringComparison.OrdinalIgnoreCase)
        || Type.StartsWith("nchar", StringComparison.OrdinalIgnoreCase) || Type.StartsWith("nvarchar", StringComparison.OrdinalIgnoreCase);
}

/// <summary>How a column ends up: encrypted with a key (deterministic or randomized), or plaintext when Key is null.</summary>
public sealed record ColumnEncryptionTarget(string Column, string? Key, string EncryptionType = "DETERMINISTIC");

/// <summary>A table to encrypt, decrypt or re-encrypt: its columns in order and its primary key.</summary>
public sealed record EncryptedTableShape(string Schema, string Table, IReadOnlyList<EncryptedColumnShape> Columns)
{
    public string? PrimaryKey { get; init; }

    public IReadOnlyList<string> PrimaryKeyColumns { get; init; } = [];

    public bool PrimaryKeyClustered { get; init; } = true;

    public string Qualified => $"{TSql.Name(Schema)}.{TSql.Name(Table)}";
}

/// <summary>
/// Always Encrypted: DUDE's key store registered with SqlClient, certificate files made for it, column encryption keys
/// wrapped and unwrapped, and columns encrypted, decrypted or re-encrypted. Changing a column's encryption moves its
/// rows through the client (the server never sees the keys): DUDE makes the table again with the new column definitions,
/// copies the rows over an Always Encrypted connection that encrypts and decrypts them, drops the old table, renames the
/// new one and puts the primary key back, all in one transaction.
/// </summary>
public static class AlwaysEncrypted
{
    /// <summary>The cell encryption algorithm (the only one SQL Server has).</summary>
    public const string CellAlgorithm = "AEAD_AES_256_CBC_HMAC_SHA_256";

    /// <summary>The collation of encrypted text columns.</summary>
    public const string Bin2 = "Latin1_General_BIN2";

    private static readonly Lock Gate = new();

    private static bool _registered;

    /// <summary>DUDE's key store provider.</summary>
    public static CertificateFileKeyStoreProvider Provider { get; } = new();

    /// <summary>
    /// Registers DUDE's key store with SqlClient for the whole process (SqlClient allows it once), so that consoles with
    /// column encryption on and the column tools can use keys kept in certificate files.
    /// </summary>
    public static void Register()
    {
        lock (Gate)
        {
            if (!_registered)
            {
                SqlConnection.RegisterColumnEncryptionKeyStoreProviders(new Dictionary<string, SqlColumnEncryptionKeyStoreProvider> { [CertificateFileKeyStoreProvider.Name] = Provider });
                _registered = true;
            }
        }
    }

    /// <summary>Makes a self-signed certificate with a new RSA 2048 key pair and writes it to a PKCS #12 file.</summary>
    public static void CreateCertificate(string path, string subject)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest($"CN={subject}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.DataEncipherment | X509KeyUsageFlags.DigitalSignature, false));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12));
    }

    /// <summary>A new column encryption key: 32 random bytes.</summary>
    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(32);

    /// <summary>Bytes as a T-SQL binary literal (0x…).</summary>
    public static string Hex(byte[] bytes) => "0x" + Convert.ToHexString(bytes);

    /// <summary>A T-SQL binary literal (0x…) or hexadecimal text as bytes.</summary>
    public static byte[] Bytes(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        return Convert.FromHexString(hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? hex[2..] : hex);
    }

    /// <summary>Whether DUDE can use a key store (wrap and unwrap keys with it).</summary>
    public static bool CanUse(string provider) => provider == CertificateFileKeyStoreProvider.Name;

    /// <summary>A column encryption key wrapped by a column master key, as the ENCRYPTED_VALUE of the key.</summary>
    public static string Wrap(string keyPath, byte[] key) => Hex(Provider.EncryptColumnEncryptionKey(keyPath, CertificateFileKeyStoreProvider.Algorithm, key));

    /// <summary>A wrapped column encryption key unwrapped with its column master key.</summary>
    public static byte[] Unwrap(string keyPath, string encryptedValue) => Provider.DecryptColumnEncryptionKey(keyPath, CertificateFileKeyStoreProvider.Algorithm, Bytes(encryptedValue));

    /// <summary>The signature that lets a column master key be used in secure enclaves.</summary>
    public static string Signature(string keyPath) => Hex(Provider.SignColumnMasterKeyMetadata(keyPath, true));

    /// <summary>The definition of a column as it will be: its type, collation, encryption, identity and nullability.</summary>
    public static string Definition(EncryptedColumnShape column, ColumnEncryptionTarget? target)
    {
        ArgumentNullException.ThrowIfNull(column);
        var key = target is null ? column.Key : target.Key;
        var type = target is null ? column.EncryptionType : target.EncryptionType;
        var text = new StringBuilder($"{TSql.Name(column.Name)} {column.Type}");
        if (column.IsText && key is not null)
        {
            text.Append(" COLLATE ").Append(Bin2);
        }
        else if (column.IsText && column.Collation is { } collation && !collation.EndsWith("_BIN2", StringComparison.OrdinalIgnoreCase))
        {
            text.Append(" COLLATE ").Append(collation);
        }

        if (column.Identity is { } identity)
        {
            text.Append(' ').Append(identity);
        }

        if (key is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $" ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = {TSql.Name(key)}, ENCRYPTION_TYPE = {type}, ALGORITHM = '{CellAlgorithm}')");
        }

        return text.Append(column.Nullable ? " NULL" : " NOT NULL").ToString();
    }

    /// <summary>The name of the table made while the rows move.</summary>
    public static string WorkTable(EncryptedTableShape table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return table.Table + "_dude_ae";
    }

    /// <summary>The statements that make the new table (run before the rows move).</summary>
    public static string CreateTable(EncryptedTableShape table, IReadOnlyList<ColumnEncryptionTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(table);
        var byColumn = targets.ToDictionary(t => t.Column, StringComparer.OrdinalIgnoreCase);
        var columns = table.Columns.Select(c => "  " + Definition(c, byColumn.GetValueOrDefault(c.Name)));
        return $"CREATE TABLE {TSql.Name(table.Schema)}.{TSql.Name(WorkTable(table))} (\n{string.Join(",\n", columns)}\n);";
    }

    /// <summary>The statements that put the new table in the old one's place (run after the rows moved).</summary>
    public static IReadOnlyList<string> Swap(EncryptedTableShape table)
    {
        ArgumentNullException.ThrowIfNull(table);
        List<string> statements =
        [
            $"DROP TABLE {table.Qualified};",
            $"EXEC sp_rename {TSql.Literal(TSql.Name(table.Schema) + "." + TSql.Name(WorkTable(table)))}, {TSql.Literal(table.Table)};",
        ];
        if (table.PrimaryKey is { } key && table.PrimaryKeyColumns.Count > 0)
        {
            statements.Add($"ALTER TABLE {table.Qualified} ADD CONSTRAINT {TSql.Name(key)} PRIMARY KEY {(table.PrimaryKeyClustered ? "CLUSTERED" : "NONCLUSTERED")} ({string.Join(", ", table.PrimaryKeyColumns.Select(TSql.Name))});");
        }

        return statements;
    }

    /// <summary>The whole change as a script: the new table, a note where the rows move, the swap.</summary>
    public static IReadOnlyList<string> Script(EncryptedTableShape table, IReadOnlyList<ColumnEncryptionTarget> targets) =>
        [CreateTable(table, targets), $"-- rows of {table.Qualified} copied by DUDE through an Always Encrypted connection", .. Swap(table)];

    /// <summary>The query that reads the shape of a database's user tables (columns in order, with their encryption).</summary>
    public const string ShapeQuery = """
        SELECT s.name AS schema_name, t.name AS table_name, c.name AS column_name,
          CASE WHEN ty.name IN ('varchar', 'char', 'varbinary', 'binary') THEN CONCAT(ty.name, '(', IIF(c.max_length = -1, 'max', CAST(c.max_length AS varchar(10))), ')')
            WHEN ty.name IN ('nvarchar', 'nchar') THEN CONCAT(ty.name, '(', IIF(c.max_length = -1, 'max', CAST(c.max_length / 2 AS varchar(10))), ')')
            WHEN ty.name IN ('decimal', 'numeric') THEN CONCAT(ty.name, '(', c.precision, ', ', c.scale, ')')
            WHEN ty.name IN ('datetime2', 'time', 'datetimeoffset') THEN CONCAT(ty.name, '(', c.scale, ')')
            ELSE ty.name END AS type_name,
          c.is_nullable, IIF(ic.column_id IS NULL, NULL, CONCAT('IDENTITY(', CAST(ic.seed_value AS varchar(30)), ', ', CAST(ic.increment_value AS varchar(30)), ')')) AS identity_spec,
          c.collation_name, k.name AS key_name, c.encryption_type_desc,
          pk.name AS pk_name, IIF(pk.type = 1, 1, 0) AS pk_clustered,
          (SELECT STRING_AGG(pc.name, '|') WITHIN GROUP (ORDER BY pic.key_ordinal) FROM sys.index_columns pic JOIN sys.columns pc ON pc.object_id = pic.object_id AND pc.column_id = pic.column_id
            WHERE pic.object_id = pk.object_id AND pic.index_id = pk.index_id) AS pk_columns
        FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id JOIN sys.columns c ON c.object_id = t.object_id
        JOIN sys.types ty ON ty.user_type_id = c.user_type_id
        LEFT JOIN sys.identity_columns ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id
        LEFT JOIN sys.column_encryption_keys k ON k.column_encryption_key_id = c.column_encryption_key_id
        LEFT JOIN sys.indexes pk ON pk.object_id = t.object_id AND pk.is_primary_key = 1
        WHERE t.is_ms_shipped = 0 AND t.temporal_type = 0
        ORDER BY s.name, t.name, c.column_id
        """;

    /// <summary>The tables of a database from the rows of <see cref="ShapeQuery"/> (each value as text, empty for NULL).</summary>
    public static IReadOnlyList<EncryptedTableShape> Shapes(IEnumerable<IReadOnlyList<string>> rows) =>
        [.. rows.GroupBy(r => (r[0], r[1])).Select(g =>
        {
            var first = g.First();
            return new EncryptedTableShape(g.Key.Item1, g.Key.Item2, [.. g.Select(r => new EncryptedColumnShape(r[2], r[3], r[4] is "1" or "True")
            {
                Identity = Empty(r[5]),
                Collation = Empty(r[6]),
                Key = Empty(r[7]),
                EncryptionType = Empty(r[8]),
            })])
            {
                PrimaryKey = Empty(first[9]),
                PrimaryKeyClustered = first[10] is "1" or "True",
                PrimaryKeyColumns = first[11].Length > 0 ? first[11].Split('|') : [],
            };
        })];

    private static string? Empty(string value) => value.Length == 0 ? null : value;

    /// <summary>
    /// Changes the encryption of columns of a table: makes the new table, copies the rows through an Always Encrypted
    /// connection (DUDE's key store registered), then swaps the tables and puts the primary key back in one transaction;
    /// the old table stays as it was until the swap, and the new one goes away when anything fails before. The new table
    /// is made outside the swap's transaction: making it locks the keys it uses, and the rows read from the old table
    /// need those keys. Returns the rows copied.
    /// </summary>
    public static async Task<long> MigrateAsync(string connectionString, EncryptedTableShape table, IReadOnlyList<ColumnEncryptionTarget> targets, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        Register();
        var encrypted = new SqlConnectionStringBuilder(connectionString) { ColumnEncryptionSetting = SqlConnectionColumnEncryptionSetting.Enabled }.ConnectionString;
        await using var target = new SqlConnection(encrypted);
        await target.OpenAsync(cancellationToken).ConfigureAwait(false);
        var work = $"{TSql.Name(table.Schema)}.{TSql.Name(WorkTable(table))}";
        await RunAsync(target, null, CreateTable(table, targets), cancellationToken).ConfigureAwait(false);
        try
        {
            return await CopyAndSwapAsync(encrypted, target, table, work, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await RunAsync(target, null, $"IF OBJECT_ID({TSql.Literal(work)}) IS NOT NULL DROP TABLE {work};", CancellationToken.None).ConfigureAwait(false);
            throw e.Rethrow();
        }
    }

    /// <summary>Copies the rows into the work table, then puts it in the old table's place in one transaction.</summary>
    private static async Task<long> CopyAndSwapAsync(string connectionString, SqlConnection target, EncryptedTableShape table, string work, CancellationToken cancellationToken)
    {
        var copied = await CopyAsync(connectionString, target, table, work, cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await target.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var statement in Swap(table))
        {
            await RunAsync(target, transaction, statement, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return copied;
    }

    /// <summary>Copies the rows of the old table into the new one, decrypting and encrypting on the way.</summary>
    private static async Task<long> CopyAsync(string connectionString, SqlConnection target, EncryptedTableShape table, string work, CancellationToken cancellationToken)
    {
        await using var source = new SqlConnection(connectionString);
        await source.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var read = new SqlCommand($"SELECT {string.Join(", ", table.Columns.Select(c => TSql.Name(c.Name)))} FROM {table.Qualified}", source);
        await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var options = SqlBulkCopyOptions.KeepNulls | SqlBulkCopyOptions.UseInternalTransaction | (table.Columns.Any(c => c.Identity is not null) ? SqlBulkCopyOptions.KeepIdentity : SqlBulkCopyOptions.Default);
        using var bulk = new SqlBulkCopy(target, options, null) { DestinationTableName = work, BulkCopyTimeout = 0, NotifyAfter = 1 };
        var rows = 0L;
        bulk.SqlRowsCopied += (_, e) => rows = e.RowsCopied;
        foreach (var column in table.Columns)
        {
            bulk.ColumnMappings.Add(column.Name, column.Name);
        }

        await bulk.WriteToServerAsync(reader, cancellationToken).ConfigureAwait(false);
        return rows;
    }

    private static async Task RunAsync(SqlConnection connection, SqlTransaction? transaction, string sql, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(sql, connection, transaction) { CommandType = CommandType.Text, CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
