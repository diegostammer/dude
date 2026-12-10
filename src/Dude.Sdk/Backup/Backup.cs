using Dude.Sdk.Connections;

namespace Dude.Sdk.Backup;

/// <summary>File layout of a dump.</summary>
public enum DumpFormat
{
    /// <summary>A plain SQL script.</summary>
    Plain,

    /// <summary>A compressed archive for selective, parallel restores.</summary>
    Custom,

    /// <summary>One file per table in a folder; dumps and restores in parallel.</summary>
    Directory,

    /// <summary>A tar archive of the directory format.</summary>
    Tar,
}

/// <summary>What a dump or restore covers.</summary>
public enum DumpContent
{
    SchemaAndData,
    SchemaOnly,
    DataOnly,
}

/// <summary>How a built-in dump keeps its tables consistent with each other.</summary>
public enum DumpConsistency
{
    /// <summary>One read-only snapshot transaction for the whole dump.</summary>
    SingleTransaction,

    /// <summary>Lock the dumped tables against writes while reading them.</summary>
    LockTables,

    /// <summary>Read each table as it is.</summary>
    None,

    /// <summary>Lock every table of every database for the whole dump (MySQL's --lock-all-tables).</summary>
    LockAll,
}

/// <summary>How the rows of a dump are written (MySQL and MariaDB).</summary>
public enum DumpInsertMode
{
    /// <summary>INSERT: a row that exists already stops the restore.</summary>
    Insert,

    /// <summary>REPLACE: a row with the same key replaces the one there.</summary>
    Replace,

    /// <summary>INSERT IGNORE: a row with the same key is skipped.</summary>
    Ignore,
}

/// <summary>Which names a dump quotes (MySQL and MariaDB).</summary>
public enum DumpQuoting
{
    /// <summary>The tool's own way (mysqldump quotes every name, the built-in dump the names that need it).</summary>
    Default,

    /// <summary>Every table and column name in backquotes.</summary>
    All,

    /// <summary>As few as possible (mysqldump --skip-quote-names quotes none; the built-in dump only names that need it).</summary>
    Minimal,
}

/// <summary>A schema, or one table of it, to dump.</summary>
public sealed record DumpObject(string Schema, string? Table = null)
{
    public override string ToString() => Table is null ? Schema : $"{Schema}.{Table}";
}

/// <summary>Options of a database dump (native tool or built-in).</summary>
public sealed record DumpOptions
{
    /// <summary>The file (or folder, for <see cref="DumpFormat.Directory"/>) to write.</summary>
    public required string File { get; init; }

    public DumpFormat Format { get; init; } = DumpFormat.Plain;

    public DumpContent Content { get; init; } = DumpContent.SchemaAndData;

    /// <summary>Schemas and tables to dump; empty dumps the whole database.</summary>
    public IReadOnlyList<DumpObject> Objects { get; init; } = [];

    /// <summary>Tables (schema.table patterns) left out.</summary>
    public IReadOnlyList<string> ExcludeTables { get; init; } = [];

    /// <summary>Compression level 0–9, or null for the tool's default.</summary>
    public int? Compression { get; init; }

    /// <summary>Parallel jobs (directory format only); 1 or less runs one.</summary>
    public int Jobs { get; init; } = 1;

    /// <summary>Character set of the dump, e.g. "UTF8"; null keeps the database's.</summary>
    public string? Encoding { get; init; }

    /// <summary>Drop objects before creating them.</summary>
    public bool Clean { get; init; }

    /// <summary>With <see cref="Clean"/>: drop only what exists.</summary>
    public bool IfExists { get; init; }

    /// <summary>Include statements that create the database itself.</summary>
    public bool CreateDatabase { get; init; }

    /// <summary>Write rows as INSERT statements instead of COPY.</summary>
    public bool Inserts { get; init; }

    /// <summary>INSERT statements name their columns.</summary>
    public bool ColumnInserts { get; init; }

    /// <summary>Leave out ownership (ALTER … OWNER TO).</summary>
    public bool NoOwner { get; init; }

    /// <summary>Leave out privileges (GRANT/REVOKE).</summary>
    public bool NoPrivileges { get; init; }

    /// <summary>A note written at the top of a built-in dump.</summary>
    public string? Comment { get; init; }

    public DumpConsistency Consistency { get; init; } = DumpConsistency.SingleTransaction;

    /// <summary>Include stored functions and procedures (engines that dump them on request, e.g. mysqldump).</summary>
    public bool Routines { get; init; } = true;

    /// <summary>Include scheduled events.</summary>
    public bool Events { get; init; } = true;

    /// <summary>Include triggers.</summary>
    public bool Triggers { get; init; } = true;

    /// <summary>Write many rows per INSERT statement (smaller, faster to restore).</summary>
    public bool ExtendedInserts { get; init; } = true;

    /// <summary>Write the tool's comments (server version, table headers) into the dump.</summary>
    public bool Comments { get; init; } = true;

    /// <summary>Leave out DEFINER clauses of views, routines, triggers and events, so they restore under the restoring account.</summary>
    public bool StripDefiners { get; init; }

    /// <summary>Write binary columns as hexadecimal literals.</summary>
    public bool HexBlob { get; init; }

    /// <summary>INSERT, REPLACE or INSERT IGNORE for the rows.</summary>
    public DumpInsertMode InsertMode { get; init; }

    /// <summary>Which names are quoted.</summary>
    public DumpQuoting Quoting { get; init; }

    /// <summary>Each table's rows go between LOCK TABLES … WRITE and UNLOCK TABLES (faster restores).</summary>
    public bool AddLocks { get; init; } = true;
}

/// <summary>Options of a restore.</summary>
public sealed record RestoreOptions
{
    /// <summary>The dump file or folder.</summary>
    public required string File { get; init; }

    /// <summary>The dump's format (<see cref="DumpFormat.Plain"/> restores with the SQL client).</summary>
    public DumpFormat Format { get; init; } = DumpFormat.Custom;

    public DumpContent Content { get; init; } = DumpContent.SchemaAndData;

    /// <summary>Restore only these schemas (archives).</summary>
    public IReadOnlyList<string> Schemas { get; init; } = [];

    /// <summary>Restore only these tables (archives).</summary>
    public IReadOnlyList<string> Tables { get; init; } = [];

    /// <summary>Drop objects before recreating them.</summary>
    public bool Clean { get; init; }

    /// <summary>With <see cref="Clean"/>: drop only what exists.</summary>
    public bool IfExists { get; init; }

    /// <summary>Create the database first (connecting to another database of the server).</summary>
    public bool CreateDatabase { get; init; }

    public bool NoOwner { get; init; }

    public bool NoPrivileges { get; init; }

    /// <summary>All or nothing: one transaction for the whole restore.</summary>
    public bool SingleTransaction { get; init; }

    /// <summary>Stop at the first error.</summary>
    public bool ExitOnError { get; init; } = true;

    /// <summary>Parallel jobs (archives).</summary>
    public int Jobs { get; init; } = 1;
}

/// <summary>Options of a dump of the server's global objects (roles and tablespaces).</summary>
public sealed record GlobalsOptions
{
    public required string File { get; init; }

    public bool RolesOnly { get; init; }

    public bool TablespacesOnly { get; init; }

    /// <summary>Leave out role passwords.</summary>
    public bool NoRolePasswords { get; init; }

    public bool Clean { get; init; }

    public bool IfExists { get; init; }
}

/// <summary>
/// A native client command: the tool, its arguments and the environment that carries the connection. Secrets
/// travel only in <see cref="Secrets"/> (environment variables), never on the command line.
/// </summary>
public sealed record NativeCommand(string Tool, IReadOnlyList<string> Arguments)
{
    /// <summary>Environment variables with the connection (host, port, user, database, TLS).</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Environment variables holding secrets (the password).</summary>
    public IReadOnlyDictionary<string, string> Secrets { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Output lines starting with this text report a failure even when the tool exits with 0 (the mysql client's
    /// "source" command stops at an error but exits normally); null when the exit code tells.
    /// </summary>
    public string? FailurePrefix { get; init; }

    /// <summary>A secret written to the tool's standard input (e.g. a password for --passwords-from-stdin), never shown.</summary>
    public string? Input { get; init; }

    /// <summary>Arguments naming local files or folders (they are translated for WSL and containers).</summary>
    public IReadOnlyList<int> PathArguments { get; init; } = [];

    /// <summary>The argument that is a path, as "--file=" style prefix plus path, or the whole argument.</summary>
    public static (string Prefix, string Path) SplitPath(string argument)
    {
        ArgumentNullException.ThrowIfNull(argument);
        var equals = argument.StartsWith('-') ? argument.IndexOf('=', StringComparison.Ordinal) : -1;
        return equals < 0 ? (string.Empty, argument) : (argument[..(equals + 1)], argument[(equals + 1)..]);
    }
}

/// <summary>
/// A driver whose engine has native dump and restore clients (pg_dump, pg_restore, psql, pg_dumpall): it builds their
/// command lines. Running them is up to the caller.
/// </summary>
public interface INativeBackupTools
{
    /// <summary>Executable names the commands use (looked up on PATH or in a configured folder).</summary>
    IReadOnlyList<string> ToolNames { get; }

    NativeCommand Dump(ConnectionSettings settings, DumpOptions options);

    /// <summary>Restores an archive with the restore tool, or a plain script with the SQL client.</summary>
    NativeCommand Restore(ConnectionSettings settings, RestoreOptions options);

    NativeCommand DumpGlobals(ConnectionSettings settings, GlobalsOptions options);

    /// <summary>The command-line flag behind an option (by the property names of the option records), for tooltips.</summary>
    string? FlagOf(string option);

    /// <summary>The format of an existing dump file or folder; null when it cannot be read.</summary>
    DumpFormat? DetectFormat(string path);

    /// <summary>
    /// The tools for a product the driver's protocol serves (e.g. MariaDB's own client programs for a MariaDB server);
    /// the same tools when the product needs none of its own.
    /// </summary>
    INativeBackupTools ForProduct(string? product) => this;

    /// <summary>The dump formats these tools write (and restore), in the order to offer them.</summary>
    IReadOnlyList<DumpFormat> Formats => [DumpFormat.Plain, DumpFormat.Custom, DumpFormat.Directory, DumpFormat.Tar];

    /// <summary>Whether <see cref="DumpGlobals"/> works: server-wide objects (roles, tablespaces) dumped on their own.</summary>
    bool DumpsGlobals => true;
}

/// <summary>A session that can write a plain SQL dump itself, without external tools.</summary>
public interface ISqlDumper
{
    /// <summary>
    /// Writes the selected objects (all non-system schemas when none) as SQL to <paramref name="output"/>, reporting
    /// progress 0–1 and a line per dumped object to <paramref name="log"/>.
    /// </summary>
    Task DumpAsync(DumpOptions options, TextWriter output, IProgress<double>? progress = null, Action<string>? log = null, CancellationToken cancellationToken = default);
}
