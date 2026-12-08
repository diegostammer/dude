using Dude.App.Localization;
using Dude.Tools.SqlServer;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// Always Encrypted in the SQL Server administration tab: column master keys (kept by DUDE in certificate files, or in
/// another key store named by its path), column encryption keys wrapped by them, master keys rotated, and the
/// encryption wizard that assesses the tables, encrypts columns (making keys as needed), decrypts them or encrypts them
/// again with another key or type.
/// </summary>
public static partial class MsCategories
{
    private static readonly string[] KeyStores = [CertificateFileKeyStoreProvider.Name, "MSSQL_CERTIFICATE_STORE", "AZURE_KEY_VAULT", "MSSQL_CNG_STORE", "MSSQL_CSP_PROVIDER", "MSSQL_JAVA_KEYSTORE"];

    /// <summary>The choice of a key to make in the wizard (a key name cannot look like it).</summary>
    private static string NewKeyChoice => Loc.Instance["Ms.F.NewKey"];

    private const string MasterKeys = "SELECT name, key_store_provider_name, key_path FROM sys.column_master_keys ORDER BY name";

    /// <summary>Why a column cannot be encrypted by the wizard (empty: it can), from the catalog, as T-SQL.</summary>
    private const string Assessment = """
        SELECT CONCAT(s.name, '.', t.name) AS table_name, c.name AS column_name, ty.name AS type_name, ISNULL(c.encryption_type_desc, '') AS encryption,
          CASE
            WHEN c.column_encryption_key_id IS NOT NULL THEN 'ENCRYPTED'
            WHEN ty.is_user_defined = 1 OR ty.name IN ('xml', 'text', 'ntext', 'image', 'timestamp', 'sql_variant', 'hierarchyid', 'geography', 'geometry') THEN 'TYPE'
            WHEN c.is_computed = 1 THEN 'COMPUTED'
            WHEN c.is_identity = 1 THEN 'IDENTITY'
            WHEN c.is_sparse = 1 OR c.is_column_set = 1 THEN 'SPARSE'
            WHEN t.temporal_type <> 0 THEN 'TEMPORAL'
            WHEN EXISTS (SELECT 1 FROM sys.foreign_keys f WHERE f.parent_object_id = t.object_id OR f.referenced_object_id = t.object_id) THEN 'FOREIGN KEY'
            WHEN EXISTS (SELECT 1 FROM sys.triggers tr WHERE tr.parent_id = t.object_id) THEN 'TRIGGER'
            WHEN EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = t.object_id AND i.index_id > 0 AND i.is_primary_key = 0) THEN 'INDEX'
            WHEN EXISTS (SELECT 1 FROM sys.default_constraints d WHERE d.parent_object_id = t.object_id) OR EXISTS (SELECT 1 FROM sys.check_constraints k WHERE k.parent_object_id = t.object_id) THEN 'CONSTRAINT'
            WHEN EXISTS (SELECT 1 FROM sys.columns x WHERE x.object_id = t.object_id AND x.is_computed = 1) THEN 'COMPUTED'
            ELSE '' END AS reason
        FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id JOIN sys.columns c ON c.object_id = t.object_id
        JOIN sys.types ty ON ty.user_type_id = c.user_type_id
        WHERE t.is_ms_shipped = 0 ORDER BY 1, c.column_id
        """;

    private static IEnumerable<MsCategory> Encryption() =>
    [
        new("column-master-keys", true, "SELECT name, key_store_provider_name AS provider, key_path FROM sys.column_master_keys ORDER BY name")
        {
            New = vm => Task.FromResult(MasterKey(vm)),
            Actions =
            [
                new("Ms.A.Rotate") { When = r => AlwaysEncrypted.CanUse(r["provider"]), Form = Rotate },
                Drop with { Run = (_, r) => [$"DROP COLUMN MASTER KEY {Q(r.Name)};"] },
            ],
        },
        new("column-encryption-keys", true, """
            SELECT k.name, STRING_AGG(m.name, ', ') AS master_keys
            FROM sys.column_encryption_keys k JOIN sys.column_encryption_key_values v ON v.column_encryption_key_id = k.column_encryption_key_id
            JOIN sys.column_master_keys m ON m.column_master_key_id = v.column_master_key_id GROUP BY k.name ORDER BY k.name
            """)
        {
            New = EncryptionKey,
            Actions = [Drop with { Run = (_, r) => [$"DROP COLUMN ENCRYPTION KEY {Q(r.Name)};"] }],
        },
        new("encrypted-columns", true, """
            SELECT CONCAT(s.name, '.', t.name, '.', c.name) AS name, c.encryption_type_desc AS encryption, k.name AS encryption_key
            FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id JOIN sys.schemas s ON s.schema_id = t.schema_id
            JOIN sys.column_encryption_keys k ON k.column_encryption_key_id = c.column_encryption_key_id ORDER BY 1
            """)
        {
            New = vm => EncryptColumns(vm, null),
            Actions =
            [
                new("Ms.A.Reencrypt") { Form = EncryptColumns },
                new("Ms.A.Decrypt") { Form = Decrypt },
            ],
            Tools = [new MsTool("Ms.A.Assess") { Query = _ => Assessment }],
        },
    ];

    /// <summary>A column master key: DUDE's certificate file (made now when asked) or a key in another store named by its path.</summary>
    private static MsTask MasterKey(MsAdminViewModel vm)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dude", "keys");
        return new MsTask(string.Empty, vm.Database, MasterKeyStatements,
            Text("name", "DataSource.Name"),
            Choice("provider", "KEY_STORE_PROVIDER_NAME", KeyStores),
            Text("path", "KEY_PATH", Path.Combine(folder, "dude-cmk.pfx")),
            Check("create", "Ms.F.CreateCertificate", true).When(t => AlwaysEncrypted.CanUse(t["provider"])),
            Check("enclave", "Ms.F.EnclaveComputations").When(t => AlwaysEncrypted.CanUse(t["provider"])))
        {
            Hint = Loc.Instance["Ms.H.MasterKey"],
            Execute = async admin =>
            {
                var task = admin.Task!;
                if (AlwaysEncrypted.CanUse(task["provider"]) && task.On("create") && !File.Exists(task["path"]))
                {
                    AlwaysEncrypted.CreateCertificate(task["path"], "DUDE Always Encrypted " + task["name"]);
                }

                await admin.ExecuteAsync(MasterKeyStatements(task)).ConfigureAwait(true); // signed now that the certificate exists
            },
        };
    }

    /// <summary>
    /// The CREATE statement of a column master key; one allowed in secure enclaves carries the signature of its
    /// metadata, made with the certificate (a placeholder until the certificate exists).
    /// </summary>
    private static IReadOnlyList<string> MasterKeyStatements(MsTask t)
    {
        if (t["name"].Length == 0 || t["path"].Length == 0)
        {
            return [];
        }

        var enclave = AlwaysEncrypted.CanUse(t["provider"]) && t.On("enclave")
            ? $", ENCLAVE_COMPUTATIONS (SIGNATURE = {(File.Exists(t["path"]) ? AlwaysEncrypted.Signature(t["path"]) : "0x…")})" : string.Empty;
        return [$"CREATE COLUMN MASTER KEY {Q(t["name"])} WITH (KEY_STORE_PROVIDER_NAME = {S(t["provider"])}, KEY_PATH = {S(t["path"])}{enclave});"];
    }

    /// <summary>The key stores and paths of the database's column master keys.</summary>
    private static async Task<Dictionary<string, (string Provider, string Path)>> MasterKeysAsync(MsAdminViewModel vm) =>
        (await vm.TableAsync(MasterKeys).ConfigureAwait(true)).Rows.ToDictionary(r => r[0], r => (r[1], r[2]));

    /// <summary>
    /// The CREATE statement of a new column encryption key wrapped by a master key DUDE can use (the key made once, as
    /// the form opened); for another store the user pastes the value made there.
    /// </summary>
    private static Func<string, string, string, string?> KeyMaker(Dictionary<string, (string Provider, string Path)> masters)
    {
        var key = AlwaysEncrypted.NewKey();
        var wrapped = new Dictionary<string, string>();
        return (name, master, pasted) =>
        {
            if (name.Length == 0 || !masters.TryGetValue(master, out var store))
            {
                return null;
            }

            string? value = pasted.Length > 0 ? pasted : null;
            if (AlwaysEncrypted.CanUse(store.Provider))
            {
                if (!wrapped.TryGetValue(master, out value))
                {
                    value = wrapped[master] = AlwaysEncrypted.Wrap(store.Path, key);
                }
            }

            return value is null ? null
                : $"CREATE COLUMN ENCRYPTION KEY {Q(name)} WITH VALUES (COLUMN_MASTER_KEY = {Q(master)}, ALGORITHM = '{CertificateFileKeyStoreProvider.Algorithm}', ENCRYPTED_VALUE = {value});";
        };
    }

    private static async Task<MsTask> EncryptionKey(MsAdminViewModel vm)
    {
        var masters = await MasterKeysAsync(vm).ConfigureAwait(true);
        var make = KeyMaker(masters);
        return new MsTask(string.Empty, vm.Database, t => make(t["name"], t["master"], t["value"]) is { } create ? [create] : [],
            Text("name", "DataSource.Name"),
            Choice("master", "COLUMN_MASTER_KEY", masters.Keys),
            Text("value", "ENCRYPTED_VALUE").When(t => masters.TryGetValue(t["master"], out var store) && !AlwaysEncrypted.CanUse(store.Provider)));
    }

    /// <summary>
    /// Rotates a column master key: every column encryption key it wraps gets a value wrapped by the new master key, then
    /// loses the old one; the old master key can be dropped afterwards.
    /// </summary>
    private static async Task<MsTask> Rotate(MsAdminViewModel vm, MsRow row)
    {
        var masters = await MasterKeysAsync(vm).ConfigureAwait(true);
        var values = (await vm.TableAsync($"""
            SELECT k.name, CONVERT(varchar(max), v.encrypted_value, 1) FROM sys.column_encryption_key_values v
            JOIN sys.column_encryption_keys k ON k.column_encryption_key_id = v.column_encryption_key_id
            JOIN sys.column_master_keys m ON m.column_master_key_id = v.column_master_key_id WHERE m.name = {S(row.Name)} ORDER BY k.name
            """).ConfigureAwait(true)).Rows;
        var keys = values.ToDictionary(v => v[0], v => AlwaysEncrypted.Unwrap(row["key_path"], v[1]));
        var wrapped = new Dictionary<(string, string), string>();
        return new MsTask(string.Empty, vm.Database, t =>
        {
            if (!masters.TryGetValue(t["target"], out var target))
            {
                return [];
            }

            List<string> statements = [];
            foreach (var (name, key) in keys)
            {
                if (!wrapped.TryGetValue((name, t["target"]), out var value))
                {
                    value = wrapped[(name, t["target"])] = AlwaysEncrypted.Wrap(target.Path, key);
                }

                statements.Add($"ALTER COLUMN ENCRYPTION KEY {Q(name)} ADD VALUE (COLUMN_MASTER_KEY = {Q(t["target"])}, ALGORITHM = '{CertificateFileKeyStoreProvider.Algorithm}', ENCRYPTED_VALUE = {value});");
                statements.Add($"ALTER COLUMN ENCRYPTION KEY {Q(name)} DROP VALUE (COLUMN_MASTER_KEY = {Q(row.Name)});");
            }

            return statements;
        },
        Choice("target", "Ms.F.NewMasterKey", masters.Where(m => m.Key != row.Name && AlwaysEncrypted.CanUse(m.Value.Provider)).Select(m => m.Key)));
    }

    /// <summary>The user tables the wizard can rebuild (nothing else depends on them), by name.</summary>
    private static async Task<Dictionary<string, EncryptedTableShape>> ShapesAsync(MsAdminViewModel vm)
    {
        var blocked = (await vm.TableAsync(Assessment).ConfigureAwait(true)).Rows
            .Where(r => r[4] is "FOREIGN KEY" or "TRIGGER" or "INDEX" or "CONSTRAINT" or "TEMPORAL" or "COMPUTED").Select(r => r[0]).ToHashSet(StringComparer.Ordinal);
        return AlwaysEncrypted.Shapes((await vm.TableAsync(AlwaysEncrypted.ShapeQuery).ConfigureAwait(true)).Rows)
            .Where(s => !blocked.Contains($"{s.Schema}.{s.Table}")).ToDictionary(s => $"{s.Schema}.{s.Table}", StringComparer.Ordinal);
    }

    /// <summary>The table and column of a "schema.table.column" name.</summary>
    private static (string Table, string Column) Split(string name)
    {
        var last = name.LastIndexOf('.');
        return (name[..last], name[(last + 1)..]);
    }

    /// <summary>
    /// The encryption wizard: columns ticked (every column the wizard can encrypt, or the selected encrypted column to
    /// encrypt again), the encryption type and the key, a new one made with a master key when asked.
    /// </summary>
    private static async Task<MsTask> EncryptColumns(MsAdminViewModel vm, MsRow? row)
    {
        var shapes = await ShapesAsync(vm).ConfigureAwait(true);
        var masters = await MasterKeysAsync(vm).ConfigureAwait(true);
        var keys = await vm.NamesAsync("SELECT name FROM sys.column_encryption_keys ORDER BY name").ConfigureAwait(true);
        var make = KeyMaker(masters);
        string[] blockedTypes = ["xml", "text", "ntext", "image", "timestamp", "sql_variant", "hierarchyid", "geography", "geometry"];
        var columns = row is { } selected ? [selected.Name]
            : shapes.Values.SelectMany(s => s.Columns.Where(c => c.Key is null && c.Identity is null && !blockedTypes.Contains(c.Type)).Select(c => $"{s.Schema}.{s.Table}.{c.Name}")).ToList();
        return new MsTask(string.Empty, vm.Database, t => PlanOf(t, shapes, make).Statements,
            Items("columns", "Explorer.Columns", columns, row is null ? [] : columns),
            Choice("method", "Ms.F.EncryptionMethod", EncryptionMethods.Keys, EncryptionMethods.Keys.First()),
            Text("batch", "Ms.F.BatchSize", "1000").When(t => Method(t) == EncryptionMethod.Online),
            Choice("type", "ENCRYPTION_TYPE", ["DETERMINISTIC", "RANDOMIZED"]),
            Choice("key", "COLUMN_ENCRYPTION_KEY", [.. keys, NewKeyChoice]),
            Text("new_key", "Ms.F.NewKeyName", "CEK_DUDE").When(t => t["key"] == NewKeyChoice),
            Choice("master", "COLUMN_MASTER_KEY", masters.Keys).When(t => t["key"] == NewKeyChoice),
            Text("value", "ENCRYPTED_VALUE").When(t => t["key"] == NewKeyChoice && masters.TryGetValue(t["master"], out var store) && !AlwaysEncrypted.CanUse(store.Provider)))
        {
            Hint = Loc.Instance["Ms.H.EncryptColumns"],
            Execute = admin => MigrateAsync(admin, PlanOf(admin.Task!, shapes, make)),
        };
    }

    /// <summary>How the wizard changes the columns.</summary>
    private enum EncryptionMethod
    {
        /// <summary>The table made again with the rows copied (offline: the table is replaced).</summary>
        Rebuild,

        /// <summary>Encrypted copies of the columns filled in batches while the application works, then a short switch.</summary>
        Online,

        /// <summary>ALTER COLUMN … ENCRYPTED WITH, the server encrypting in its secure enclave.</summary>
        InPlace,
    }

    private static Dictionary<string, EncryptionMethod> EncryptionMethods => new()
    {
        [Loc.Instance["Ms.F.MethodRebuild"]] = EncryptionMethod.Rebuild,
        [Loc.Instance["Ms.F.MethodOnline"]] = EncryptionMethod.Online,
        [Loc.Instance["Ms.F.MethodInPlace"]] = EncryptionMethod.InPlace,
    };

    private static EncryptionMethod Method(MsTask t) => EncryptionMethods.GetValueOrDefault(t["method"]);

    /// <summary>The rows of a batch of the online encryption (1000 when the field holds no positive number).</summary>
    private static int Batch(MsTask t) => int.TryParse(t["batch"], System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 ? n : 1000;

    /// <summary>Decrypts the selected column: its table made again with the column in plaintext.</summary>
    private static async Task<MsTask> Decrypt(MsAdminViewModel vm, MsRow row)
    {
        var shapes = await ShapesAsync(vm).ConfigureAwait(true);
        var (table, column) = Split(row.Name);
        var plan = shapes.TryGetValue(table, out var shape) ? new EncryptionPlan(null, [(shape, [new ColumnEncryptionTarget(column, null)])]) : EncryptionPlan.None;
        return new MsTask(string.Empty, vm.Database, _ => plan.Statements)
        {
            Hint = Loc.Instance["Ms.H.EncryptColumns"],
            Execute = admin => MigrateAsync(admin, plan),
        };
    }

    /// <summary>The key to make first (if any) and the tables to rebuild with their columns' new encryption.</summary>
    private sealed record EncryptionPlan(string? CreateKey, IReadOnlyList<(EncryptedTableShape Shape, List<ColumnEncryptionTarget> Targets)> Tables)
    {
        public static EncryptionPlan None { get; } = new(null, []);

        public EncryptionMethod Method { get; init; }

        public int Batch { get; init; } = 1000;

        public IReadOnlyList<string> Statements =>
            Tables.Count == 0 ? [] : [.. CreateKey is null ? [] : new[] { CreateKey }, .. Tables.SelectMany(t => Script(t.Shape, t.Targets))];

        private IEnumerable<string> Script(EncryptedTableShape shape, List<ColumnEncryptionTarget> targets) => Method switch
        {
            EncryptionMethod.Online => AlwaysEncrypted.OnlineRefusal(shape, targets) is { } refusal ? [$"-- {refusal}"] : AlwaysEncrypted.OnlineScript(shape, targets, Batch),
            EncryptionMethod.InPlace => AlwaysEncrypted.InPlace(shape, targets),
            _ => AlwaysEncrypted.Script(shape, targets),
        };
    }

    private static EncryptionPlan PlanOf(MsTask t, Dictionary<string, EncryptedTableShape> shapes, Func<string, string, string, string?> make)
    {
        var create = t["key"] == NewKeyChoice ? make(t["new_key"], t["master"], t["value"]) : null;
        var key = t["key"] == NewKeyChoice ? t["new_key"] : t["key"];
        if (key.Length == 0 || (t["key"] == NewKeyChoice && create is null))
        {
            return EncryptionPlan.None;
        }

        var tables = t.Ticked("columns").Select(i => Split(i.Name)).Where(c => shapes.ContainsKey(c.Table)).GroupBy(c => c.Table)
            .Select(g => (shapes[g.Key], g.Select(c => new ColumnEncryptionTarget(c.Column, key, t["type"])).ToList())).ToList();
        return new EncryptionPlan(create, tables) { Method = Method(t), Batch = Batch(t) };
    }

    /// <summary>Makes the new key, then rebuilds each table with its rows copied through an Always Encrypted connection.</summary>
    private static async Task MigrateAsync(MsAdminViewModel admin, EncryptionPlan plan)
    {
        if (plan.CreateKey is { } create)
        {
            await admin.ExecuteAsync([create]).ConfigureAwait(true);
        }

        foreach (var (shape, targets) in plan.Tables)
        {
            // On the thread pool: SqlClient decrypting what it reads must not wait for the UI thread.
            switch (plan.Method)
            {
                case EncryptionMethod.Online:
                    var progress = new Progress<long>(rows => admin.Status = Loc.Instance.Format("Ms.EncryptedRows", rows, shape.Qualified));
                    await admin.WithConnectionAsync(admin.Database, connection => Task.Run(() => AlwaysEncrypted.EncryptOnlineAsync(connection, shape, targets, plan.Batch, progress))).ConfigureAwait(true);
                    break;
                case EncryptionMethod.InPlace:
                    await admin.WithConnectionAsync(admin.Database, connection => Task.Run(() => AlwaysEncrypted.EncryptInPlaceAsync(connection, AlwaysEncrypted.InPlace(shape, targets)))).ConfigureAwait(true);
                    break;
                default:
                    await admin.WithConnectionAsync(admin.Database, connection => Task.Run(() => AlwaysEncrypted.MigrateAsync(connection, shape, targets))).ConfigureAwait(true);
                    break;
            }
        }
    }
}
