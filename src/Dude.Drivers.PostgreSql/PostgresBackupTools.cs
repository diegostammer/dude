using System.Globalization;
using System.Text;
using Dude.Sdk.Backup;
using Dude.Sdk.Connections;

namespace Dude.Drivers.PostgreSql;

/// <summary>
/// Command lines of PostgreSQL's own clients: pg_dump, pg_restore, psql and pg_dumpall. The connection travels in libpq
/// environment variables (PGHOST, PGPORT, …) and the password in PGPASSWORD, so a copied command never shows it.
/// </summary>
public sealed class PostgresBackupTools : INativeBackupTools
{
    public static PostgresBackupTools Instance { get; } = new();

    private static readonly Dictionary<string, string> Flags = new(StringComparer.Ordinal)
    {
        [nameof(DumpOptions.Format)] = "--format",
        [nameof(DumpOptions.Compression)] = "--compress",
        [nameof(DumpOptions.Jobs)] = "--jobs",
        [nameof(DumpOptions.Encoding)] = "--encoding",
        [nameof(DumpContent.SchemaOnly)] = "--schema-only",
        [nameof(DumpContent.DataOnly)] = "--data-only",
        [nameof(DumpOptions.Objects)] = "--schema / --table",
        [nameof(DumpOptions.ExcludeTables)] = "--exclude-table",
        [nameof(DumpOptions.Clean)] = "--clean",
        [nameof(DumpOptions.IfExists)] = "--if-exists",
        [nameof(DumpOptions.CreateDatabase)] = "--create",
        [nameof(DumpOptions.Inserts)] = "--inserts",
        [nameof(DumpOptions.ColumnInserts)] = "--column-inserts",
        [nameof(DumpOptions.NoOwner)] = "--no-owner",
        [nameof(DumpOptions.NoPrivileges)] = "--no-privileges",
        [nameof(RestoreOptions.SingleTransaction)] = "--single-transaction",
        [nameof(RestoreOptions.ExitOnError)] = "--exit-on-error",
        [nameof(RestoreOptions.Schemas)] = "--schema",
        [nameof(RestoreOptions.Tables)] = "--table",
        [nameof(GlobalsOptions.RolesOnly)] = "--roles-only",
        [nameof(GlobalsOptions.TablespacesOnly)] = "--tablespaces-only",
        [nameof(GlobalsOptions.NoRolePasswords)] = "--no-role-passwords",
    };

    public IReadOnlyList<string> ToolNames { get; } = ["pg_dump", "pg_restore", "psql", "pg_dumpall"];

    public string? FlagOf(string option) => Flags.GetValueOrDefault(option);

    public NativeCommand Dump(ConnectionSettings settings, DumpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var args = new List<string> { "--verbose", "--no-password", "--format=" + FormatName(options.Format), "--file=" + options.File };
        if (options.Compression is { } level)
        {
            args.Add("--compress=" + level.ToString(CultureInfo.InvariantCulture));
        }

        if (options.Format == DumpFormat.Directory && options.Jobs > 1)
        {
            args.Add("--jobs=" + options.Jobs.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(options.Encoding))
        {
            args.Add("--encoding=" + options.Encoding.Trim());
        }

        AddContent(args, options.Content);
        foreach (var target in options.Objects)
        {
            args.Add(target.Table is null ? "--schema=" + Pattern(target.Schema) : $"--table={Pattern(target.Schema)}.{Pattern(target.Table)}");
        }

        args.AddRange(options.ExcludeTables.Select(t => "--exclude-table=" + t));
        AddIf(args, options.Clean, "--clean");
        AddIf(args, options.Clean && options.IfExists, "--if-exists");
        AddIf(args, options.CreateDatabase, "--create");
        AddIf(args, options.Inserts && !options.ColumnInserts, "--inserts");
        AddIf(args, options.ColumnInserts, "--column-inserts");
        AddIf(args, options.NoOwner, "--no-owner");
        AddIf(args, options.NoPrivileges, "--no-privileges");
        return Command("pg_dump", settings, args, settings?.Database);
    }

    public NativeCommand Restore(ConnectionSettings settings, RestoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);
        if (options.Format == DumpFormat.Plain)
        {
            // A plain script runs through psql; ON_ERROR_STOP makes it stop (and fail) at the first error.
            var plain = new List<string> { "--no-password", "--echo-errors", "--file=" + options.File };
            AddIf(plain, options.SingleTransaction, "--single-transaction");
            if (options.ExitOnError)
            {
                plain.AddRange(["--set", "ON_ERROR_STOP=1"]);
            }

            return Command("psql", settings, plain, settings.Database);
        }

        // pg_restore connects with --dbname; to create the database it connects to the maintenance database first.
        var database = options.CreateDatabase ? "postgres" : settings.Database ?? "postgres";
        var args = new List<string> { "--verbose", "--no-password", "--format=" + FormatName(options.Format), "--dbname=" + database };
        AddContent(args, options.Content);
        AddIf(args, options.Clean, "--clean");
        AddIf(args, options.Clean && options.IfExists, "--if-exists");
        AddIf(args, options.CreateDatabase, "--create");
        AddIf(args, options.NoOwner, "--no-owner");
        AddIf(args, options.NoPrivileges, "--no-privileges");
        AddIf(args, options.SingleTransaction, "--single-transaction");
        AddIf(args, options.ExitOnError, "--exit-on-error");
        if (options.Jobs > 1 && !options.SingleTransaction)
        {
            args.Add("--jobs=" + options.Jobs.ToString(CultureInfo.InvariantCulture));
        }

        args.AddRange(options.Schemas.Select(s => "--schema=" + s));
        args.AddRange(options.Tables.Select(t => "--table=" + t));
        args.Add(options.File);
        return Command("pg_restore", settings, args, database);
    }

    public NativeCommand DumpGlobals(ConnectionSettings settings, GlobalsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var args = new List<string>
        {
            "--verbose", "--no-password",
            options.RolesOnly ? "--roles-only" : options.TablespacesOnly ? "--tablespaces-only" : "--globals-only",
            "--file=" + options.File,
        };
        AddIf(args, options.NoRolePasswords, "--no-role-passwords");
        AddIf(args, options.Clean, "--clean");
        AddIf(args, options.Clean && options.IfExists, "--if-exists");
        if (settings?.Database is { } database)
        {
            args.Add("--database=" + database);
        }

        return Command("pg_dumpall", settings, args, null);
    }

    public DumpFormat? DetectFormat(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (System.IO.Directory.Exists(path))
        {
            return File.Exists(Path.Combine(path, "toc.dat")) ? DumpFormat.Directory : null;
        }

        if (!File.Exists(path))
        {
            return null;
        }

        var head = new byte[512];
        int read;
        using (var stream = File.OpenRead(path))
        {
            read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        }

        if (read >= 5 && Encoding.ASCII.GetString(head, 0, 5) == "PGDMP")
        {
            return DumpFormat.Custom;
        }

        // A tar header has "ustar" at offset 257.
        return read >= 262 && Encoding.ASCII.GetString(head, 257, 5) == "ustar" ? DumpFormat.Tar : DumpFormat.Plain;
    }

    internal static string FormatName(DumpFormat format) => format switch
    {
        DumpFormat.Custom => "custom",
        DumpFormat.Directory => "directory",
        DumpFormat.Tar => "tar",
        _ => "plain",
    };

    /// <summary>A name as a pg_dump pattern: quoted when it is not a plain lower-case identifier (patterns fold case otherwise).</summary>
    internal static string Pattern(string name) => PostgresDialect.Instance.QuoteIfNeeded(name);

    private static void AddContent(List<string> args, DumpContent content)
    {
        AddIf(args, content == DumpContent.SchemaOnly, "--schema-only");
        AddIf(args, content == DumpContent.DataOnly, "--data-only");
    }

    private static void AddIf(List<string> args, bool condition, string flag)
    {
        if (condition)
        {
            args.Add(flag);
        }
    }

    private static NativeCommand Command(string tool, ConnectionSettings? settings, List<string> args, string? database)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PGHOST"] = settings.Transport == Transport.Socket ? settings.SocketPath ?? settings.Host : settings.Host,
            ["PGPORT"] = settings.PortOr(PostgresUrl.DefaultPort).ToString(CultureInfo.InvariantCulture),
        };
        Set(environment, "PGUSER", settings.User);
        Set(environment, "PGDATABASE", database);
        Set(environment, "PGAPPNAME", settings.ApplicationName);
        environment["PGSSLMODE"] = settings.Tls.Mode switch
        {
            TlsMode.Disable => "disable",
            TlsMode.Allow => "allow",
            TlsMode.Prefer => "prefer",
            TlsMode.Require => "require",
            TlsMode.VerifyCa => "verify-ca",
            _ => "verify-full",
        };
        Set(environment, "PGSSLROOTCERT", settings.Tls.RootCertificate);
        Set(environment, "PGSSLCERT", settings.Tls.ClientCertificate);
        Set(environment, "PGSSLKEY", settings.Tls.ClientKey);
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        Set(secrets, "PGPASSWORD", settings.Password);
        var paths = args.Select((a, i) => (a, i))
            .Where(p => p.a.StartsWith("--file=", StringComparison.Ordinal) || (p.i == args.Count - 1 && tool == "pg_restore"))
            .Select(p => p.i).ToList();
        return new NativeCommand(tool, args) { Environment = environment, Secrets = secrets, PathArguments = paths };
    }

    private static void Set(Dictionary<string, string> environment, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            environment[name] = value;
        }
    }
}
