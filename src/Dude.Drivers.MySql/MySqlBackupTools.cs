using System.Globalization;
using Dude.Sdk.Backup;
using Dude.Sdk.Connections;

namespace Dude.Drivers.MySql;

/// <summary>
/// Command lines of the MySQL and MariaDB clients: mysqldump (mariadb-dump) for plain SQL dumps, mysql (mariadb) to
/// restore them, and MySQL Shell's dump and load utilities for parallel dumps into a folder. The password travels in
/// MYSQL_PWD (or on standard input for MySQL Shell), so a copied command never shows it.
/// </summary>
public sealed class MySqlBackupTools : INativeBackupTools
{
    private MySqlBackupTools(bool mariaDb) => MariaDb = mariaDb;

    /// <summary>MySQL's programs (mysqldump, mysql, mysqlsh).</summary>
    public static MySqlBackupTools Instance { get; } = new(false);

    /// <summary>MariaDB's programs (mariadb-dump, mariadb): MariaDB 11 no longer installs the mysql names.</summary>
    public static MySqlBackupTools MariaDbInstance { get; } = new(true);

    /// <summary>True for MariaDB's program names and TLS options.</summary>
    public bool MariaDb { get; }

    private string DumpTool => MariaDb ? "mariadb-dump" : "mysqldump";

    private string Client => MariaDb ? "mariadb" : "mysql";

    private const string Shell = "mysqlsh";

    private static readonly Dictionary<string, string> Flags = new(StringComparer.Ordinal)
    {
        [nameof(DumpOptions.Format)] = "mysqldump / mysqlsh util dump-schemas",
        [nameof(DumpOptions.Compression)] = "--compression",
        [nameof(DumpOptions.Jobs)] = "--threads",
        [nameof(DumpOptions.Encoding)] = "--default-character-set",
        [nameof(DumpContent.SchemaOnly)] = "--no-data",
        [nameof(DumpContent.DataOnly)] = "--no-create-info",
        [nameof(DumpOptions.Objects)] = "--databases / database table …",
        [nameof(DumpOptions.ExcludeTables)] = "--ignore-table",
        [nameof(DumpOptions.Clean)] = "--add-drop-table",
        [nameof(DumpOptions.CreateDatabase)] = "--databases",
        [nameof(DumpOptions.ColumnInserts)] = "--complete-insert",
        [nameof(DumpOptions.Routines)] = "--routines",
        [nameof(DumpOptions.Events)] = "--events",
        [nameof(DumpOptions.Triggers)] = "--skip-triggers",
        [nameof(DumpOptions.ExtendedInserts)] = "--skip-extended-insert",
        [nameof(DumpOptions.Comments)] = "--skip-comments",
        [nameof(DumpOptions.HexBlob)] = "--hex-blob",
        [nameof(DumpOptions.InsertMode)] = "--replace / --insert-ignore",
        [nameof(DumpOptions.Quoting)] = "--quote-names / --skip-quote-names",
        [nameof(DumpOptions.AddLocks)] = "--skip-add-locks",
        [nameof(DumpOptions.StripDefiners)] = "DEFINER=…",
        [nameof(DumpOptions.Consistency)] = "--single-transaction / --lock-tables / --lock-all-tables",
        [nameof(RestoreOptions.ExitOnError)] = "--force",
        [nameof(RestoreOptions.Tables)] = "--includeTables",
    };

    public IReadOnlyList<string> ToolNames => MariaDb ? ["mariadb-dump", "mariadb"] : ["mysqldump", "mysql", Shell];

    /// <summary>Plain SQL with mysqldump; a folder with MySQL Shell (MySQL only).</summary>
    public IReadOnlyList<DumpFormat> Formats => MariaDb ? [DumpFormat.Plain] : [DumpFormat.Plain, DumpFormat.Directory];

    /// <summary>The flag behind an option; tables are chosen only in MySQL Shell's dump folders (MySQL).</summary>
    public string? FlagOf(string option) => MariaDb && option == nameof(RestoreOptions.Tables) ? null : Flags.GetValueOrDefault(option);

    public INativeBackupTools ForProduct(string? product) =>
        string.Equals(product, "MariaDB", StringComparison.OrdinalIgnoreCase) ? MariaDbInstance : Instance;

    public NativeCommand Dump(ConnectionSettings settings, DumpOptions options)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);
        return options.Format == DumpFormat.Directory ? ShellDump(settings, options) : SqlDump(settings, options);
    }

    private NativeCommand SqlDump(ConnectionSettings settings, DumpOptions options)
    {
        var args = new List<string> { "--verbose", "--result-file=" + options.File };
        if (!string.IsNullOrWhiteSpace(options.Encoding))
        {
            args.Add("--default-character-set=" + options.Encoding.Trim());
        }

        AddIf(args, options.Content == DumpContent.SchemaOnly, "--no-data");
        AddIf(args, options.Content == DumpContent.DataOnly, "--no-create-info");
        args.AddRange(options.Consistency switch
        {
            DumpConsistency.SingleTransaction => ["--single-transaction", "--skip-lock-tables"],
            DumpConsistency.LockTables => ["--lock-tables"],
            DumpConsistency.LockAll => ["--lock-all-tables"],
            _ => ["--skip-lock-tables"],
        });
        AddIf(args, options.Routines && options.Content != DumpContent.DataOnly, "--routines");
        AddIf(args, options.Events && options.Content != DumpContent.DataOnly, "--events");
        AddIf(args, !options.Triggers || options.Content == DumpContent.DataOnly, "--skip-triggers");
        AddIf(args, !options.ExtendedInserts, "--skip-extended-insert");
        AddIf(args, options.ColumnInserts, "--complete-insert");
        AddIf(args, !options.Comments, "--skip-comments");
        AddIf(args, options.HexBlob, "--hex-blob");
        AddIf(args, options.InsertMode == DumpInsertMode.Replace, "--replace");
        AddIf(args, options.InsertMode == DumpInsertMode.Ignore, "--insert-ignore");
        AddIf(args, options.Quoting == DumpQuoting.All, "--quote-names");
        AddIf(args, options.Quoting == DumpQuoting.Minimal, "--skip-quote-names");
        AddIf(args, !options.AddLocks, "--skip-add-locks");
        args.Add(options.Clean ? "--add-drop-table" : "--skip-add-drop-table");

        var database = settings.Database;
        foreach (var table in options.ExcludeTables)
        {
            args.Add("--ignore-table=" + (table.Contains('.', StringComparison.Ordinal) || database is null ? table : $"{database}.{table}"));
        }

        var schemas = options.Objects.Where(o => o.Table is null).Select(o => o.Schema).ToList();
        var tables = options.Objects.Where(o => o.Table is not null && !schemas.Contains(o.Schema, StringComparer.Ordinal)).ToList();
        if (tables.Count > 0 && (schemas.Count > 0 || tables.Select(t => t.Schema).Distinct(StringComparer.Ordinal).Count() > 1))
        {
            throw new ArgumentException("mysqldump dumps the tables of one database at a time: choose whole databases, or tables of one database.", nameof(options));
        }

        if (tables.Count > 0)
        {
            // "database table …": a database's chosen tables, without CREATE DATABASE.
            args.Add(tables[0].Schema);
            args.AddRange(tables.Select(t => t.Table!));
        }
        else if (schemas.Count == 1 && !options.CreateDatabase)
        {
            // One database without CREATE DATABASE and USE: the dump restores into any database.
            args.Add(schemas[0]);
        }
        else if (schemas.Count > 0 || database is null)
        {
            if (schemas.Count == 0)
            {
                args.Add("--all-databases");
            }
            else
            {
                args.Add("--databases");
                args.AddRange(schemas);
            }

            AddIf(args, !options.CreateDatabase, "--no-create-db");
            AddIf(args, options.CreateDatabase && options.Clean, "--add-drop-database");
        }
        else if (options.CreateDatabase)
        {
            args.AddRange(["--databases", database]);
            AddIf(args, options.Clean, "--add-drop-database");
        }
        else
        {
            args.Add(database);
        }

        return Command(DumpTool, settings, Connection(settings, args), a => a.StartsWith("--result-file=", StringComparison.Ordinal));
    }

    /// <summary>MySQL Shell: util dump-schemas (or dump-tables, dump-instance) into a folder, in parallel threads.</summary>
    private static NativeCommand ShellDump(ConnectionSettings settings, DumpOptions options)
    {
        var schemas = options.Objects.Where(o => o.Table is null).Select(o => o.Schema).ToList();
        var tables = options.Objects.Where(o => o.Table is not null && !schemas.Contains(o.Schema, StringComparer.Ordinal)).ToList();
        if (tables.Count > 0 && (schemas.Count > 0 || tables.Select(t => t.Schema).Distinct(StringComparer.Ordinal).Count() > 1))
        {
            throw new ArgumentException("MySQL Shell dumps the tables of one database at a time: choose whole databases, or tables of one database.", nameof(options));
        }

        var util = new List<string> { "util" };
        if (tables.Count > 0)
        {
            util.AddRange(["dump-tables", tables[0].Schema, string.Join(',', tables.Select(t => t.Table))]);
        }
        else if (schemas.Count > 0 || settings.Database is { Length: > 0 })
        {
            util.AddRange(["dump-schemas", schemas.Count > 0 ? string.Join(',', schemas) : settings.Database!]);
        }
        else
        {
            util.Add("dump-instance");
        }

        util.Add("--outputUrl=" + options.File);
        util.Add("--threads=" + Math.Max(1, options.Jobs).ToString(CultureInfo.InvariantCulture));
        if (options.Compression is { } level)
        {
            util.Add("--compression=" + (level == 0 ? "none" : "zstd;level=" + level.ToString(CultureInfo.InvariantCulture)));
        }

        AddIf(util, options.Content == DumpContent.SchemaOnly, "--ddlOnly=true");
        AddIf(util, options.Content == DumpContent.DataOnly, "--dataOnly=true");
        AddIf(util, options.Consistency == DumpConsistency.None, "--consistent=false");
        if (tables.Count == 0)
        {
            util.Add("--routines=" + Bool(options.Routines));
            util.Add("--events=" + Bool(options.Events));
        }

        util.Add("--triggers=" + Bool(options.Triggers));
        AddIf(util, options.StripDefiners, "--compatibility=strip_definers");
        if (options.ExcludeTables.Count > 0 && tables.Count == 0)
        {
            var database = schemas.FirstOrDefault() ?? settings.Database;
            util.Add("--excludeTables=" + string.Join(',', options.ExcludeTables.Select(t => t.Contains('.', StringComparison.Ordinal) || database is null ? t : $"{database}.{t}")));
        }

        var args = ShellConnection(settings);
        args.Add("--");
        args.AddRange(util);
        return Command(Shell, settings, args, a => a.StartsWith("--outputUrl=", StringComparison.Ordinal), viaStdin: true);
    }

    public NativeCommand Restore(ConnectionSettings settings, RestoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);
        if (options.Format == DumpFormat.Directory)
        {
            var util = new List<string> { "--", "util", "load-dump", options.File, "--threads=" + Math.Max(1, options.Jobs).ToString(CultureInfo.InvariantCulture) };
            AddIf(util, options.Content == DumpContent.SchemaOnly, "--loadData=false");
            AddIf(util, options.Content == DumpContent.DataOnly, "--loadDdl=false");
            if (options.Schemas.Count == 1)
            {
                util.Add("--schema=" + options.Schemas[0]);
            }
            else if (settings.Database is { Length: > 0 } target && options.CreateDatabase)
            {
                util.Add("--schema=" + target);
            }

            if (options.Tables.Count > 0)
            {
                var schema = options.Schemas.FirstOrDefault() ?? settings.Database;
                util.Add("--includeTables=" + string.Join(',', options.Tables.Select(t => t.Contains('.', StringComparison.Ordinal) || schema is null ? t : $"{schema}.{t}")));
            }

            util.Add("--resetProgress=true");
            var shell = ShellConnection(settings);
            shell.AddRange(util);
            return Command(Shell, settings, shell, a => a == options.File, viaStdin: true);
        }

        // A plain script runs through the client's "source" command; without --force it stops at the first error.
        var database = settings.Database;
        var args = new List<string>();
        AddIf(args, !options.ExitOnError, "--force");
        var source = "source " + options.File;
        if ((options.CreateDatabase || options.Clean) && database is { Length: > 0 })
        {
            // Dropping the database first removes every object in it; creating it first lets the dump fill a new one.
            // One statement per line: after other statements on its line, "source" makes the client exit with 1.
            var name = MySqlDialect.Instance.Quote(database);
            var drop = options.Clean ? $"DROP DATABASE IF EXISTS {name};\n" : string.Empty;
            args.Add($"--execute={drop}CREATE DATABASE IF NOT EXISTS {name};\nUSE {name};\n{source}");
        }
        else
        {
            if (database is { Length: > 0 })
            {
                args.Add("--database=" + database);
            }

            args.Add("--execute=" + source);
        }

        return Command(Client, settings, Connection(settings, args), a => a.StartsWith("--execute=", StringComparison.Ordinal)) with
        {
            FailurePrefix = options.ExitOnError ? "ERROR " : null,
        };
    }

    /// <summary>MySQL has no server-wide dump of its own: accounts live in the mysql database, which a database dump takes.</summary>
    public bool DumpsGlobals => false;

    public NativeCommand DumpGlobals(ConnectionSettings settings, GlobalsOptions options) =>
        throw new NotSupportedException("MySQL keeps its accounts in the mysql database: dump that database instead.");

    public DumpFormat? DetectFormat(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (Directory.Exists(path))
        {
            return File.Exists(Path.Combine(path, "@.json")) ? DumpFormat.Directory : null;
        }

        return File.Exists(path) ? DumpFormat.Plain : null;
    }

    /// <summary>The connection options of mysqldump and mysql: host and port over TCP (or the socket), user and TLS.</summary>
    private List<string> Connection(ConnectionSettings settings, List<string> args)
    {
        var connection = new List<string>();
        if (settings.Transport == Transport.Socket)
        {
            connection.AddRange(["--protocol=SOCKET", "--socket=" + (settings.SocketPath ?? MySqlUrl.DefaultSocket)]);
        }
        else
        {
            connection.AddRange(["--protocol=TCP", "--host=" + settings.Host, "--port=" + settings.PortOr(MySqlUrl.DefaultPort).ToString(CultureInfo.InvariantCulture)]);
        }

        if (settings.User is { Length: > 0 } user)
        {
            connection.Add("--user=" + user);
        }

        connection.AddRange(Tls(settings.Tls));
        connection.AddRange(args);
        return connection;
    }

    /// <summary>TLS options in MySQL's (--ssl-mode) or MariaDB's (--ssl, --ssl-verify-server-cert) spelling.</summary>
    internal IEnumerable<string> Tls(TlsSettings tls)
    {
        if (MariaDb)
        {
            yield return tls.Mode switch
            {
                TlsMode.Disable => "--skip-ssl",
                TlsMode.Allow or TlsMode.Prefer => "--skip-ssl-verify-server-cert",
                TlsMode.Require => "--ssl",
                _ => "--ssl-verify-server-cert",
            };
        }
        else
        {
            yield return "--ssl-mode=" + SslMode(tls.Mode);
        }

        foreach (var file in Files(tls))
        {
            yield return file;
        }
    }

    private static string SslMode(TlsMode mode) => mode switch
    {
        TlsMode.Disable => "DISABLED",
        TlsMode.Allow or TlsMode.Prefer => "PREFERRED",
        TlsMode.Require => "REQUIRED",
        TlsMode.VerifyCa => "VERIFY_CA",
        _ => "VERIFY_IDENTITY",
    };

    private static IEnumerable<string> Files(TlsSettings tls)
    {
        if (tls.Mode != TlsMode.Disable)
        {
            if (tls.RootCertificate is { Length: > 0 } ca)
            {
                yield return "--ssl-ca=" + ca;
            }

            if (tls.ClientCertificate is { Length: > 0 } certificate)
            {
                yield return "--ssl-cert=" + certificate;
            }

            if (tls.ClientKey is { Length: > 0 } key)
            {
                yield return "--ssl-key=" + key;
            }
        }
    }

    /// <summary>MySQL Shell's connection options; the password comes on standard input.</summary>
    private static List<string> ShellConnection(ConnectionSettings settings)
    {
        var args = new List<string> { "--passwords-from-stdin" };
        if (settings.Transport == Transport.Socket)
        {
            args.Add("--socket=" + (settings.SocketPath ?? MySqlUrl.DefaultSocket));
        }
        else
        {
            args.AddRange(["--host=" + settings.Host, "--port=" + settings.PortOr(MySqlUrl.DefaultPort).ToString(CultureInfo.InvariantCulture)]);
        }

        if (settings.User is { Length: > 0 } user)
        {
            args.Add("--user=" + user);
        }

        args.Add("--ssl-mode=" + SslMode(settings.Tls.Mode));
        args.AddRange(Files(settings.Tls));
        return args;
    }

    private static string Bool(bool value) => value ? "true" : "false";

    private static void AddIf(List<string> args, bool condition, string flag)
    {
        if (condition)
        {
            args.Add(flag);
        }
    }

    /// <summary>The command; <paramref name="isPath"/> picks the argument naming the dump file or folder.</summary>
    private static NativeCommand Command(string tool, ConnectionSettings settings, List<string> args, Func<string, bool> isPath, bool viaStdin = false)
    {
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!viaStdin && !string.IsNullOrEmpty(settings.Password))
        {
            secrets["MYSQL_PWD"] = settings.Password;
        }

        return new NativeCommand(tool, args)
        {
            Secrets = secrets,
            Input = viaStdin ? settings.Password ?? string.Empty : null,
            PathArguments = [args.FindIndex(a => isPath(a))],
        };
    }
}
