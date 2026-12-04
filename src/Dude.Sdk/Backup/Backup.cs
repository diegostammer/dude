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
