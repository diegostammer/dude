using System.Globalization;
using Dude.Sdk.Backup;
using Dude.Sdk.Connections;

namespace Dude.Tools.Backup;

/// <summary>What a MySQL Enterprise Backup run takes.</summary>
public enum EnterpriseBackupKind
{
    /// <summary>Every file of the server.</summary>
    Full,

    /// <summary>The pages changed since a base backup.</summary>
    Incremental,

    /// <summary>Only the redo log written since a base backup (fast, for busy servers without much change).</summary>
    RedoOnly,
}

/// <summary>Compression of a MySQL Enterprise Backup.</summary>
public enum EnterpriseCompression
{
    None,
    Lz4,
    Zlib,
    Lzma,
}

/// <summary>Transportable tablespaces: InnoDB tables backed up so they can be imported into another server.</summary>
public enum EnterpriseTts
{
    Off,

    /// <summary>Tables are locked only while their files are copied.</summary>
    MinimumLocking,

    /// <summary>All tables are locked for the whole backup.</summary>
    FullLocking,
}

/// <summary>Options of a backup with MySQL Enterprise Backup (mysqlbackup).</summary>
public sealed record EnterpriseBackupOptions
{
    /// <summary>The backup folder: the backup itself, or the working folder of an image backup.</summary>
    public required string BackupDir { get; init; }

    /// <summary>A single-file image (backup-to-image) instead of a folder; null writes a folder.</summary>
    public string? Image { get; init; }

    public EnterpriseBackupKind Kind { get; init; }

    /// <summary>The base of an incremental backup: a folder, or null for the server's last backup (its backup history).</summary>
    public string? IncrementalBase { get; init; }

    /// <summary>Make a folder backup ready to restore at once (backup-and-apply-log).</summary>
    public bool ApplyLog { get; init; }

    public EnterpriseCompression Compression { get; init; }

    /// <summary>Compression level (1–9 for zlib and lzma; lz4 has none), or null for the tool's default.</summary>
    public int? CompressionLevel { get; init; }

    /// <summary>Leave out unused pages of InnoDB tablespaces (smaller full backups).</summary>
    public bool SkipUnusedPages { get; init; }

    /// <summary>Tables to back up: a regular expression on "database.table" (partial backup); null takes all.</summary>
    public string? IncludeTables { get; init; }

    /// <summary>Tables left out: a regular expression on "database.table".</summary>
    public string? ExcludeTables { get; init; }

    public EnterpriseTts Tts { get; init; }

    /// <summary>The password that protects the keyring data of encrypted InnoDB tables in the backup; never on the command line.</summary>
    public string? EncryptPassword { get; init; }

    /// <summary>Put each backup in a subfolder named after its start time.</summary>
    public bool WithTimestamp { get; init; }
}

/// <summary>How a backup is brought back.</summary>
public sealed record EnterpriseRestoreOptions
{
    /// <summary>The data folder to fill; mysqlbackup wants it empty.</summary>
    public required string DataDir { get; init; }

    /// <summary>The backup folder (or the working folder of an image restore).</summary>
    public required string BackupDir { get; init; }

    /// <summary>The image file to restore, or null for a folder backup.</summary>
    public string? Image { get; init; }

    /// <summary>The password of a backup with encrypted tables.</summary>
    public string? EncryptPassword { get; init; }

    /// <summary>Overwrite files that are already in the data folder.</summary>
    public bool Force { get; init; }
}

/// <summary>
/// Command lines of MySQL Enterprise Backup (mysqlbackup, a commercial MySQL tool that runs where the server's files
/// are): backups to folders and single-file images, full, incremental and redo-only, compressed, partial and with
/// transportable tablespaces; image listing, extraction and validation; restores (copy-back-and-apply-log). The password
/// travels in MYSQL_PWD; the encryption password on standard input.
/// </summary>
public static class EnterpriseBackup
{
    public const string Tool = "mysqlbackup";

    public static NativeCommand Backup(ConnectionSettings settings, EnterpriseBackupOptions options)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);
        var args = Connection(settings);

        // An incremental backup to a folder names its folder with its own option; images keep a working folder.
        var folder = options.Kind != EnterpriseBackupKind.Full && options.Image is not { Length: > 0 } ? "--incremental-backup-dir=" : "--backup-dir=";
        args.Add(folder + options.BackupDir);
        if (options.Image is { Length: > 0 } image)
        {
            args.Add("--backup-image=" + image);
        }

        if (options.Kind != EnterpriseBackupKind.Full)
        {
            args.Add(options.Kind == EnterpriseBackupKind.RedoOnly ? "--incremental-with-redo-log-only" : "--incremental");
            args.Add("--incremental-base=" + (options.IncrementalBase is { Length: > 0 } dir ? "dir:" + dir : "history:last_backup"));
        }

        // A redo-only backup copies the redo log as it is: mysqlbackup refuses to compress it.
        if (options.Compression != EnterpriseCompression.None && options.Kind != EnterpriseBackupKind.RedoOnly)
        {
            args.Add("--compress-method=" + options.Compression.ToString().ToLowerInvariant());
            if (options.CompressionLevel is { } level && options.Compression != EnterpriseCompression.Lz4)
            {
                args.Add("--compress-level=" + level.ToString(CultureInfo.InvariantCulture));
            }
        }

        AddIf(args, options.SkipUnusedPages, "--skip-unused-pages");
        if (options.IncludeTables is { Length: > 0 } include)
        {
            args.Add("--include-tables=" + include);
        }

        if (options.ExcludeTables is { Length: > 0 } exclude)
        {
            args.Add("--exclude-tables=" + exclude);
        }

        if (options.Tts != EnterpriseTts.Off)
        {
            args.Add("--use-tts=" + (options.Tts == EnterpriseTts.FullLocking ? "with-full-locking" : "with-minimum-locking"));
        }

        AddIf(args, options.EncryptPassword is { Length: > 0 }, "--encrypt-password");
        AddIf(args, options.WithTimestamp, "--with-timestamp");
        args.Add(options.Image is { Length: > 0 } ? "backup-to-image" : options.ApplyLog && options.Kind == EnterpriseBackupKind.Full ? "backup-and-apply-log" : "backup");
        var target = options.Image is { Length: > 0 } ? "--backup-image=" : folder;
        return Command(args, settings.Password, options.EncryptPassword, args.FindIndex(a => a.StartsWith(target, StringComparison.Ordinal)));
    }

    /// <summary>Lists the files in an image (one line each).</summary>
    public static NativeCommand ListImage(string image) => ImageCommand(image, null, null, "list-image");

    /// <summary>Checks an image's checksums; a server with encrypted tables needs the backup's encryption password.</summary>
    public static NativeCommand Validate(string image, string? encryptPassword = null) => ImageCommand(image, null, encryptPassword, "validate");

    /// <summary>Extracts an image into a folder.</summary>
    public static NativeCommand Extract(string image, string folder, string? encryptPassword = null) => ImageCommand(image, folder, encryptPassword, "extract");

    private static NativeCommand ImageCommand(string image, string? folder, string? encryptPassword, string operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(image);
        var args = new List<string> { "--backup-image=" + image };
        if (folder is not null)
        {
            args.Add("--backup-dir=" + folder);
        }

        AddIf(args, encryptPassword is { Length: > 0 }, "--encrypt-password");
        args.Add(operation);
        return Command(args, null, encryptPassword, 0);
    }

    /// <summary>Restores a folder or image backup into an (empty) data folder and makes it consistent (copy-back-and-apply-log).</summary>
    public static NativeCommand Restore(EnterpriseRestoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var args = new List<string> { "--datadir=" + options.DataDir, "--backup-dir=" + options.BackupDir };
        if (options.Image is { Length: > 0 } image)
        {
            args.Add("--backup-image=" + image);
        }

        AddIf(args, options.EncryptPassword is { Length: > 0 }, "--encrypt-password");
        AddIf(args, options.Force, "--force");
        args.Add("copy-back-and-apply-log");
        return Command(args, null, options.EncryptPassword, 1);
    }

    /// <summary>
    /// Replays the binary log from a backup's position up to a time or a position into a server: point-in-time recovery
    /// after a restore. mysqlbinlog's output goes to the mysql client through a shell pipe.
    /// </summary>
    public static NativeCommand ReplayBinlog(ConnectionSettings target, IReadOnlyList<string> binlogFiles, long startPosition, string? stopDateTime, long? stopPosition)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(binlogFiles);
        var binlog = new List<string> { "mysqlbinlog", "--start-position=" + startPosition.ToString(CultureInfo.InvariantCulture) };
        if (stopDateTime is { Length: > 0 } time)
        {
            binlog.Add("--stop-datetime=" + time);
        }

        if (stopPosition is { } position)
        {
            binlog.Add("--stop-position=" + position.ToString(CultureInfo.InvariantCulture));
        }

        binlog.AddRange(binlogFiles);
        var client = new List<string> { "mysql" };
        client.AddRange(Connection(target));
        var script = CommandLine.Join(binlog) + " | " + CommandLine.Join(client);
        return new NativeCommand("sh", ["-c", script])
        {
            Secrets = target.Password is { Length: > 0 } password ? new Dictionary<string, string>(StringComparer.Ordinal) { ["MYSQL_PWD"] = password } : new Dictionary<string, string>(StringComparer.Ordinal),
        };
    }

    /// <summary>The connection: host and port over TCP (or the socket), and the user; mysqlbackup reads MYSQL_PWD.</summary>
    private static List<string> Connection(ConnectionSettings settings)
    {
        var args = settings.Transport == Transport.Socket
            ? new List<string> { "--protocol=SOCKET", "--socket=" + (settings.SocketPath ?? "/var/run/mysqld/mysqld.sock") }
            : ["--protocol=TCP", "--host=" + settings.Host, "--port=" + settings.PortOr(3306).ToString(CultureInfo.InvariantCulture)];
        if (settings.User is { Length: > 0 } user)
        {
            args.Add("--user=" + user);
        }

        return args;
    }

    private static void AddIf(List<string> args, bool condition, string flag)
    {
        if (condition)
        {
            args.Add(flag);
        }
    }

    private static NativeCommand Command(List<string> args, string? password, string? encryptPassword, int pathArgument) => new(Tool, args)
    {
        Secrets = password is { Length: > 0 } ? new Dictionary<string, string>(StringComparer.Ordinal) { ["MYSQL_PWD"] = password } : new Dictionary<string, string>(StringComparer.Ordinal),
        Input = encryptPassword is { Length: > 0 } ? encryptPassword : null,
        PathArguments = [pathArgument],
    };
}
