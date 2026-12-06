using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Tools.SqlServer;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// A native SQL Server backup: full, differential or log (with tail-log and no-truncate), copy-only, to disk files,
/// a backup device or a URL, with media options (append, overwrite, new media set, expiry), checksum, continue after
/// error, compression, encryption with a certificate or an asymmetric key, and verification afterwards. The script is
/// shown as it is built; the database's backup history is listed below it, and each finished backup is posted to the
/// notifications pane with how long it took.
/// </summary>
public sealed partial class MsBackupViewModel : AdminDocument
{
    public const string KindName = "mssql-backup";

    public MsBackupViewModel(AppServices services, DataSource source, string? database = null, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("MsBackup.Title", source.Name))
    {
        Database = database;
        Storage = new StorageBrowserViewModel(services, allowS3: false) { RunStatements = statements => RunAsync(statements, "Storage.CreateCredential") };
        Storage.ContainerChanged += (_, _) => ComposeUrl();
        Storage.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StorageBrowserViewModel.Region))
            {
                OnPropertyChanged(nameof(Script));
            }
        };
    }

    /// <summary>The storage account (or S3 store) a backup to URL goes to, and SQL Server's credential for it.</summary>
    public StorageBrowserViewModel Storage { get; }

    /// <summary>The blob a backup to URL writes, in the container chosen in the browser.</summary>
    [ObservableProperty]
    public partial string UrlFile { get; set; } = string.Empty;

    partial void OnUrlFileChanged(string value) => ComposeUrl();

    /// <summary>The URL of the file in the chosen container (a URL typed by hand stays until a container is chosen).</summary>
    private void ComposeUrl()
    {
        if (Storage.ContainerUrl is { Length: > 0 } container && UrlFile.Trim().Length > 0)
        {
            Url = $"{container}/{UrlFile.Trim()}";
        }
    }

    /// <summary>The URL is an S3 object: no INIT/NOINIT, a region, and the access key credential.</summary>
    public bool IsS3 => ToUrl && Dude.Tools.SqlServer.BackupUrls.IsS3(Url);

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("MsBackup.Title", source.Name);

    public ObservableCollection<string> Databases { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string? Database { get; set; }

    public IReadOnlyList<string> Types { get; } = ["FULL", "DIFFERENTIAL", "LOG"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script), nameof(IsLog))]
    public partial string BackupType { get; set; } = "FULL";

    public bool IsLog => BackupType == "LOG";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial bool CopyOnly { get; set; }

    /// <summary>Disk, backup device, and URL where the server backs up to one (see <see cref="UrlNote"/>).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Destinations { get; private set; } = ["DISK", "DEVICE", "URL"];

    /// <summary>Why URL is not offered: the server cannot back up to one (SQL Server 2017 and 2019 on Linux).</summary>
    [ObservableProperty]
    public partial string? UrlNote { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script), nameof(ToDisk), nameof(ToDevice), nameof(ToUrl))]
    public partial string Destination { get; set; } = "DISK";

    public bool ToDisk => Destination == "DISK";

    public bool ToDevice => Destination == "DEVICE";

    public bool ToUrl => Destination == "URL";

    /// <summary>Disk files, one per line: several make a striped media set.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string Files { get; set; } = string.Empty;

    public ObservableCollection<string> Devices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string? Device { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script), nameof(IsS3))]
    public partial string Url { get; set; } = string.Empty;

    /// <summary>The credentials of the server; empty when the URL's container has a shared access signature credential.</summary>
    public ObservableCollection<string> Credentials { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string? Credential { get; set; }

    /// <summary>What happens to the media: append (NOINIT), overwrite the backup sets (INIT), or a new media set (FORMAT).</summary>
    public IReadOnlyList<string> MediaModes { get; } = ["NOINIT", "INIT", "FORMAT"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script), nameof(IsFormat))]
    public partial string MediaMode { get; set; } = "NOINIT";

    public bool IsFormat => MediaMode == "FORMAT";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string MediaName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string BackupName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string Description { get; set; } = string.Empty;

    /// <summary>Days the backup set is kept before it may be overwritten; empty for no expiry.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string RetainDays { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial bool Checksum { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial bool ContinueAfterError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial bool Verify { get; set; } = true;

    /// <summary>The server default (empty), or compression on or off for this backup.</summary>
    public IReadOnlyList<string> Compressions { get; } = [string.Empty, "COMPRESSION", "NO_COMPRESSION"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string Compression { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial bool Encrypt { get; set; }

    public IReadOnlyList<string> Algorithms { get; } = ["AES_256", "AES_192", "AES_128", "TRIPLE_DES_3KEY"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string Algorithm { get; set; } = "AES_256";

    /// <summary>"SERVER CERTIFICATE = [name]" or "SERVER ASYMMETRIC KEY = [name]" for each one master holds.</summary>
    public ObservableCollection<string> Encryptors { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string? Encryptor { get; set; }

    /// <summary>For a log backup: truncate as usual (empty), NO_TRUNCATE (a damaged database), or NORECOVERY (a tail-log backup that leaves the database restoring).</summary>
    public IReadOnlyList<string> LogOptions { get; } = [string.Empty, "NO_TRUNCATE", "NORECOVERY"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string LogOption { get; set; } = string.Empty;

    [ObservableProperty]
    public partial TextTable History { get; private set; } = TextTable.Empty;

    public event EventHandler<string>? CopyRequested;

    public event EventHandler<string>? ScriptRequested;

    private string _folder = "/var/opt/mssql/data/";

    partial void OnDatabaseChanged(string? value)
    {
        if (value is not null && !Quiet)
        {
            Files = DefaultFile(value);
            UrlFile = Path.GetFileName(Files.Replace('\\', '/'));
            _ = RefreshAsync();
        }
    }

    partial void OnBackupTypeChanged(string value)
    {
        if (Database is { } database && !Quiet)
        {
            Files = DefaultFile(database);
            UrlFile = Path.GetFileName(Files.Replace('\\', '/'));
        }
    }

    private bool Quiet { get; set; } = true;

    private string DefaultFile(string database) =>
        $"{_folder}{database}_{(BackupType == "LOG" ? "log" : BackupType == "DIFFERENTIAL" ? "diff" : "full")}_{DateTime.Now:yyyyMMdd_HHmmss}{(BackupType == "LOG" ? ".trn" : ".bak")}";

    /// <summary>Where the backup goes, as BACKUP and RESTORE write it.</summary>
    public string Target => Destination switch
    {
        "DEVICE" => Device is null ? string.Empty : Q(Device),
        "URL" => Url.Trim().Length == 0 ? string.Empty : $"URL = {S(Url.Trim())}",
        _ => string.Join(", ", Lines(Files).Select(f => $"DISK = {S(f)}")),
    };

    internal static IEnumerable<string> Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The statements the backup runs: the backup, then a verification of the set it wrote when asked.</summary>
    public IReadOnlyList<string> Statements
    {
        get
        {
            if (Database is null || Target.Length == 0)
            {
                return [];
            }

            List<string> with = [];
            if (BackupType == "DIFFERENTIAL")
            {
                with.Add("DIFFERENTIAL");
            }

            if (CopyOnly && BackupType != "DIFFERENTIAL")
            {
                with.Add("COPY_ONLY");
            }

            if (ToUrl)
            {
                if (MediaMode != "NOINIT")
                {
                    with.Add("FORMAT"); // a blob or object is written whole: overwriting it is FORMAT
                }
            }
            else
            {
                with.Add(MediaMode == "NOINIT" ? "NOINIT" : "INIT");
            }

            if (IsFormat)
            {
                if (!ToUrl)
                {
                    with.Add("FORMAT");
                }

                if (MediaName.Trim().Length > 0)
                {
                    with.Add($"MEDIANAME = {S(MediaName.Trim())}");
                }
            }

            if (BackupName.Trim().Length > 0)
            {
                with.Add($"NAME = {S(BackupName.Trim())}");
            }

            if (Description.Trim().Length > 0)
            {
                with.Add($"DESCRIPTION = {S(Description.Trim())}");
            }

            if (Number(RetainDays, 0) > 0)
            {
                with.Add($"RETAINDAYS = {Number(RetainDays, 0)}");
            }

            with.Add(Checksum ? "CHECKSUM" : "NO_CHECKSUM");
            if (ContinueAfterError)
            {
                with.Add("CONTINUE_AFTER_ERROR");
            }

            if (Compression.Length > 0)
            {
                with.Add(Compression);
            }

            if (Encrypt && Encryptor is not null)
            {
                with.Add($"ENCRYPTION (ALGORITHM = {Algorithm}, {Encryptor})");
            }

            if (ToUrl && !IsS3 && Credential is { Length: > 0 } credential)
            {
                with.Add($"CREDENTIAL = {S(credential)}");
            }

            if (IsS3 && Storage.Region.Trim() is { Length: > 0 } region && region != "us-east-1")
            {
                with.Add($"BACKUP_OPTIONS = {S("{\"s3\": {\"region\": \"" + region + "\"}}")}");
            }

            if (IsLog && LogOption.Length > 0)
            {
                with.Add(LogOption);
            }

            with.Add("STATS = 10");
            List<string> statements = [$"BACKUP {(IsLog ? "LOG" : "DATABASE")} {Q(Database)} TO {Target} WITH {string.Join(", ", with)};"];
            if (Verify)
            {
                statements.Add($"""
                    DECLARE @position int = (SELECT TOP (1) position FROM msdb.dbo.backupset WHERE database_name = {S(Database)} ORDER BY backup_set_id DESC);
                    RESTORE VERIFYONLY FROM {Target} WITH FILE = @position{(Checksum ? ", CHECKSUM" : string.Empty)}{(ToUrl && !IsS3 && Credential is { Length: > 0 } c ? $", CREDENTIAL = {S(c)}" : string.Empty)};
                    """);
            }

            return statements;
        }
    }

    public string Script => string.Join("\nGO\n", Statements);

    protected override async Task LoadAsync()
    {
        var session = await SessionAsync().ConfigureAwait(true);
        if (Databases.Count == 0)
        {
            Quiet = true;
            try
            {
                var choices = await MySqlQueries.TableAsync(session, """
                    SELECT name COLLATE DATABASE_DEFAULT, 'db' FROM sys.databases WHERE name <> 'tempdb' AND source_database_id IS NULL AND state = 0
                    UNION ALL SELECT name COLLATE DATABASE_DEFAULT, 'device' FROM sys.backup_devices
                    UNION ALL SELECT name COLLATE DATABASE_DEFAULT, 'credential' FROM sys.credentials
                    UNION ALL SELECT CONCAT('SERVER CERTIFICATE = ', QUOTENAME(name)) COLLATE DATABASE_DEFAULT, 'encryptor' FROM master.sys.certificates WHERE name NOT LIKE '##%' AND pvt_key_encryption_type = 'MK'
                    UNION ALL SELECT CONCAT('SERVER ASYMMETRIC KEY = ', QUOTENAME(name)) COLLATE DATABASE_DEFAULT, 'encryptor' FROM master.sys.asymmetric_keys WHERE name NOT LIKE '##%'
                    UNION ALL SELECT COALESCE(CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(4000)), CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000))) COLLATE DATABASE_DEFAULT, 'folder'
                    UNION ALL SELECT CAST(SERVERPROPERTY('ProductMajorVersion') AS nvarchar(10)) COLLATE DATABASE_DEFAULT, 'major'
                    UNION ALL SELECT (SELECT TOP (1) host_platform FROM sys.dm_os_host_info) COLLATE DATABASE_DEFAULT, 'platform'
                    """).ConfigureAwait(true);
                var major = Number(choices.Rows.First(r => r[1] == "major")[0], 0);
                Storage.AllowS3(major >= 16); // backups to S3 from SQL Server 2022 on
                if (!BackupUrls.CanBackUpToUrl(major, choices.Rows.First(r => r[1] == "platform")[0]))
                {
                    Destinations = ["DISK", "DEVICE"];
                    UrlNote = Loc.Instance["Ms.UrlBackupUnavailable"];
                    Destination = ToUrl ? "DISK" : Destination;
                }
                Fill(Databases, choices, "db");
                Fill(Devices, choices, "device");
                Fill(Credentials, choices, "credential");
                Fill(Encryptors, choices, "encryptor");
                var folder = choices.Rows.First(r => r[1] == "folder")[0];
                _folder = folder.TrimEnd('/', '\\') + MsCategories.Separator(folder);
                Device ??= Devices.FirstOrDefault();
                Encryptor ??= Encryptors.FirstOrDefault();
                Database = Database is { } chosen && Databases.Contains(chosen) ? chosen : Databases.FirstOrDefault(d => !MsCategories.IsSystem(d)) ?? "master";
                Files = DefaultFile(Database);
                UrlFile = Path.GetFileName(Files.Replace('\\', '/'));
            }
            finally
            {
                Quiet = false;
            }
        }

        History = await MySqlQueries.TableAsync(session, $"""
            SELECT b.backup_set_id AS id, CASE b.type WHEN 'D' THEN 'FULL' WHEN 'I' THEN 'DIFFERENTIAL' WHEN 'L' THEN 'LOG' ELSE b.type END AS type,
              CONVERT(varchar(19), b.backup_start_date, 120) AS started, CONVERT(varchar(19), b.backup_finish_date, 120) AS finished,
              CAST(b.backup_size / 1048576.0 AS decimal(12, 2)) AS size_mb, CAST(b.compressed_backup_size / 1048576.0 AS decimal(12, 2)) AS compressed_mb,
              b.is_copy_only AS copy_only, b.has_backup_checksums AS checksum, ISNULL(b.encryptor_type, '') AS encryption, ISNULL(b.name, '') AS name, m.physical_device_name AS location
            FROM msdb.dbo.backupset b JOIN msdb.dbo.backupmediafamily m ON m.media_set_id = b.media_set_id
            WHERE b.database_name = {S(Database ?? "master")} ORDER BY b.backup_set_id DESC
            """).ConfigureAwait(true);
        Status = Loc.Instance.Format("Ms.Rows", History.Rows.Count);
    }

    private static void Fill(ObservableCollection<string> list, TextTable table, string kind)
    {
        list.Clear();
        foreach (var row in table.Rows.Where(r => r[1] == kind))
        {
            list.Add(row[0]);
        }
    }

    /// <summary>Runs the backup (and its verification) and posts how it went to the notifications pane.</summary>
    [RelayCommand]
    public async Task BackUp()
    {
        if (Statements.Count == 0)
        {
            Status = Loc.Instance["Ms.Incomplete"];
            StatusIsError = true;
            return;
        }

        var database = Database!;
        var clock = Stopwatch.StartNew();
        IsBusy = true;
        try
        {
            var done = await RunAsync(Statements, "MsBackup.Run").ConfigureAwait(true);
            if (done)
            {
                if (ToUrl)
                {
                    UrlFile = Path.GetFileName(DefaultFile(database).Replace('\\', '/'));
                }

                Services.Notifications.Post(Loc.Instance["MsBackup.Run"], Loc.Instance.Format("MsBackup.Finished", BackupType, database, clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture)), NotificationSeverity.Success, KindName);
                Files = DefaultFile(database);
            }
            else if (StatusIsError)
            {
                var explained = BackupUrls.Explained(Status!, Loc.Instance["Ms.UrlRefused"]);
                Status = explained;
                Services.Notifications.Post(Loc.Instance["MsBackup.Run"], explained, NotificationSeverity.Error, KindName);
            }
        }
        finally
        {
            Completed++;
            IsBusy = false;
        }
    }

    /// <summary>How many backups ended (done, failed or declined); a test waits for it to move.</summary>
    public int Completed { get; private set; }

    [RelayCommand]
    public void CopyScript() => CopyRequested?.Invoke(this, Script);

    [RelayCommand]
    public void OpenScript() => ScriptRequested?.Invoke(this, Script);

    /// <summary>Asks for a new Agent job that runs the script.</summary>
    [RelayCommand]
    public void ScriptToJob() => JobRequested?.Invoke(this, new JobRequest(Title, Script, "master"));

    /// <summary>A new Agent job is wanted for the script.</summary>
    public event EventHandler<JobRequest>? JobRequested;
}
