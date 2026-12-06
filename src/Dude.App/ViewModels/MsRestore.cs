using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>A backup set a restore can use: where it is, what it holds and its place in the log chain.</summary>
public sealed partial class MsBackupSet : ObservableObject
{
    /// <summary>Where the set is, as RESTORE reads it ("DISK = N'…'", "[device]", "URL = N'…'", several for a striped set).</summary>
    public required string Media { get; init; }

    public required int Position { get; init; }

    /// <summary>FULL, DIFFERENTIAL or LOG.</summary>
    public required string Type { get; init; }

    public string Name { get; init; } = string.Empty;

    public string Database { get; init; } = string.Empty;

    public required DateTime Start { get; init; }

    public required DateTime Finish { get; init; }

    public decimal FirstLsn { get; init; }

    public decimal LastLsn { get; init; }

    public decimal CheckpointLsn { get; init; }

    public decimal DatabaseBackupLsn { get; init; }

    public bool HasChecksum { get; init; }

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    public string Label => $"{Type} · {Finish.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} · {Name}".TrimEnd(' ', '·');

    public override string ToString() => Label;
}

/// <summary>A file of the backed-up database: where it is restored to, and whether a file restore takes it.</summary>
public sealed partial class MsRestoreFile(string logicalName, string type, string fileGroup, string original) : ObservableObject
{
    public string LogicalName => logicalName;

    /// <summary>D for data, L for log, S for FILESTREAM and full-text.</summary>
    public string Type => type;

    public string FileGroup => fileGroup;

    public string Original { get; } = original;

    [ObservableProperty]
    public partial string Target { get; set; } = original;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }
}

/// <summary>
/// A native SQL Server restore: the backup sets of a database's history or of backup files, a plan built from them
/// (the latest full backup, its latest differential, the log chain) up to a point in time picked on a timeline, the
/// database restored whole (to its name or another, files moved), or only some files or pages (the suspect pages
/// listed) with the logs and a tail-log backup applied after them, with the restore options (replace, keep
/// replication, restricted access, recovery state) and a tail-log backup first; any set can be verified first.
/// </summary>
public sealed partial class MsRestoreViewModel : AdminDocument
{
    public const string KindName = "mssql-restore";

    public MsRestoreViewModel(AppServices services, DataSource source, string? database = null, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("MsRestore.Title", source.Name))
    {
        SourceDatabase = database;
        TargetDatabase = database ?? string.Empty;
        Storage = new StorageBrowserViewModel(services, allowS3: true) { RunStatements = statements => RunAsync(statements, "Storage.CreateCredential") };
        Storage.CheckedChanged += (_, _) =>
        {
            if (FromUrl)
            {
                BackupFiles = string.Join("\n", Storage.CheckedUrls);
            }
        };
    }

    /// <summary>The storage account (or S3 store) backups to URL are browsed in, and SQL Server's credential for it.</summary>
    public StorageBrowserViewModel Storage { get; }

    /// <summary>The backup sets come from blobs ticked in the storage browser.</summary>
    public bool FromUrl => SourceKind == "URL";

    /// <summary>The file list (typed paths, or the URLs of the ticked blobs).</summary>
    public bool FromFiles => SourceKind != "HISTORY";

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("MsRestore.Title", source.Name);

    /// <summary>Where the backup sets come from: the server's backup history of a database, or backup files.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> SourceKinds { get; private set; } = ["HISTORY", "FILES", "URL"];

    /// <summary>Why URL is not offered: the server cannot restore from one (SQL Server 2017 on Linux).</summary>
    [ObservableProperty]
    public partial string? UrlNote { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FromHistory), nameof(FromUrl), nameof(FromFiles))]
    public partial string SourceKind { get; set; } = "HISTORY";

    public bool FromHistory => SourceKind == "HISTORY";

    /// <summary>The databases the history has backups of.</summary>
    public ObservableCollection<string> SourceDatabases { get; } = [];

    [ObservableProperty]
    public partial string? SourceDatabase { get; set; }

    /// <summary>Backup files, one per line.</summary>
    [ObservableProperty]
    public partial string BackupFiles { get; set; } = string.Empty;

    public ObservableCollection<MsBackupSet> Sets { get; } = [];

    /// <summary>What is restored: the whole database, some of its files, or some pages.</summary>
    public IReadOnlyList<string> Modes { get; } = ["DATABASE", "FILE", "PAGE"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script), nameof(IsWhole), nameof(IsFiles), nameof(IsPages))]
    public partial string Mode { get; set; } = "DATABASE";

    public bool IsWhole => Mode == "DATABASE";

    public bool IsFiles => Mode == "FILE";

    public bool IsPages => Mode == "PAGE";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string TargetDatabase { get; set; }

    public ObservableCollection<MsRestoreFile> RestoreFiles { get; } = [];

    /// <summary>Pages to restore, "file:page" separated by commas.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string Pages { get; set; } = string.Empty;

    [ObservableProperty]
    public partial TextTable SuspectPages { get; private set; } = TextTable.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial bool PointInTime { get; set; }

    /// <summary>The point restored to, as the server writes times ("2026-12-05 16:27:19.337").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string StopAt { get; set; } = string.Empty;

    /// <summary>Where on the timeline the point is, from 0 (the first full backup's start) to 1000 (the last backup's end).</summary>
    [ObservableProperty]
    public partial double Timeline { get; set; } = 1000;

    public string Earliest => Sets.Count == 0 ? string.Empty : Time(Sets.Min(s => s.Start));

    public string Latest => Sets.Count == 0 ? string.Empty : Time(Sets.Max(s => s.Finish));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial bool Replace { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial bool KeepReplication { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial bool RestrictedUser { get; set; }

    public IReadOnlyList<string> RecoveryStates { get; } = ["RECOVERY", "NORECOVERY", "STANDBY"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script), nameof(IsStandby))]
    public partial string Recovery { get; set; } = "RECOVERY";

    public bool IsStandby => Recovery == "STANDBY";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string StandbyFile { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial bool TailLog { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial string TailFile { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Script))]
    public partial bool CloseConnections { get; set; } = true;

    [ObservableProperty]
    public partial TextTable Verification { get; private set; } = TextTable.Empty;

    public event EventHandler<string>? CopyRequested;

    public event EventHandler<string>? ScriptRequested;

    /// <summary>How many restores and verifications ended; a test waits for it to move.</summary>
    public int Completed { get; private set; }

    private string _folder = "/var/opt/mssql/data/";
    private string _backupFolder = "/var/opt/mssql/data/";
    private bool _quiet = true;

    internal static string Time(DateTime time) => time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    internal static DateTime? ParseTime(string text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    partial void OnSourceKindChanged(string value) => Reload();

    partial void OnSourceDatabaseChanged(string? value)
    {
        if (value is not null && !_quiet)
        {
            TargetDatabase = value;
            Reload();
        }
    }

    partial void OnModeChanged(string value)
    {
        if (!_quiet && value != "DATABASE" && SourceDatabase is { } database)
        {
            TargetDatabase = database; // files and pages go back into the database they came from
        }

        Reload();
    }

    partial void OnTargetDatabaseChanged(string value)
    {
        foreach (var file in RestoreFiles)
        {
            file.Target = Relocated(file, value);
        }

        if (!_quiet)
        {
            TailFile = $"{_backupFolder}{value}_tail_{DateTime.Now:yyyyMMdd_HHmmss}.trn";
        }
    }

    partial void OnPointInTimeChanged(bool value)
    {
        if (value && StopAt.Length == 0)
        {
            StopAt = Latest;
        }

        Replan();
    }

    partial void OnStopAtChanged(string value)
    {
        if (!_quiet && ParseTime(value) is { } time && Sets.Count > 0)
        {
            var (from, to) = (Sets.Min(s => s.Start), Sets.Max(s => s.Finish));
            _quiet = true;
            Timeline = to <= from ? 1000 : Math.Clamp((time - from).TotalMilliseconds / (to - from).TotalMilliseconds * 1000, 0, 1000);
            _quiet = false;
        }

        Replan();
    }

    partial void OnTimelineChanged(double value)
    {
        if (!_quiet && Sets.Count > 0)
        {
            var (from, to) = (Sets.Min(s => s.Start), Sets.Max(s => s.Finish));
            PointInTime = true;
            StopAt = Time(from.AddMilliseconds((to - from).TotalMilliseconds * value / 1000));
        }
    }

    private void Reload()
    {
        if (!_quiet)
        {
            _ = RefreshAsync();
        }
    }

    /// <summary>A file's target: where it was when the database keeps its name, else beside it under the new name.</summary>
    private string Relocated(MsRestoreFile file, string target)
    {
        if (target.Length == 0 || target == Sets.FirstOrDefault(s => s.IsChecked)?.Database || target == SourceDatabase)
        {
            return file.Original;
        }

        var separator = MsCategories.Separator(file.Original);
        var cut = file.Original.LastIndexOfAny(['/', '\\']);
        var folder = cut >= 0 ? file.Original[..(cut + 1)] : _folder;
        var extension = Path.GetExtension(file.Original.Replace('\\', separator[0]));
        return $"{folder}{target}_{file.LogicalName}{extension}";
    }

    protected override async Task LoadAsync()
    {
        var session = await SessionAsync().ConfigureAwait(true);
        _quiet = true;
        try
        {
            if (SourceDatabases.Count == 0)
            {
                var paths = await MySqlQueries.TableAsync(session, """
                    SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000)), COALESCE(CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(4000)), CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000))),
                      CAST(SERVERPROPERTY('ProductMajorVersion') AS nvarchar(10)), (SELECT TOP (1) host_platform FROM sys.dm_os_host_info)
                    """).ConfigureAwait(true);
                if (!BackupUrls.CanRestoreFromUrl(Number(paths.Rows[0][2], 0), paths.Rows[0][3]))
                {
                    SourceKinds = ["HISTORY", "FILES"];
                    UrlNote = Loc.Instance["Ms.UrlRestoreUnavailable"];
                    SourceKind = FromUrl ? "HISTORY" : SourceKind;
                }

                _folder = paths.Rows[0][0].TrimEnd('/', '\\') + MsCategories.Separator(paths.Rows[0][0]);
                _backupFolder = paths.Rows[0][1].TrimEnd('/', '\\') + MsCategories.Separator(paths.Rows[0][1]);
                foreach (var row in (await MySqlQueries.TableAsync(session, "SELECT DISTINCT database_name FROM msdb.dbo.backupset WHERE type IN ('D', 'I', 'L') ORDER BY database_name").ConfigureAwait(true)).Rows)
                {
                    SourceDatabases.Add(row[0]);
                }

                SourceDatabase = SourceDatabase is { } chosen && SourceDatabases.Contains(chosen) ? chosen : SourceDatabases.FirstOrDefault();
                TargetDatabase = TargetDatabase.Length > 0 ? TargetDatabase : SourceDatabase ?? string.Empty;
                TailFile = $"{_backupFolder}{TargetDatabase}_tail_{DateTime.Now:yyyyMMdd_HHmmss}.trn";
                StandbyFile = $"{_backupFolder}{TargetDatabase}_undo.bak";
            }

            Sets.Clear();
            foreach (var set in FromHistory ? await HistoryAsync(session).ConfigureAwait(true) : await HeadersAsync(session).ConfigureAwait(true))
            {
                set.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MsBackupSet.IsChecked))
                    {
                        OnPropertyChanged(nameof(Script));
                    }
                };
                Sets.Add(set);
            }

            OnPropertyChanged(nameof(Earliest));
            OnPropertyChanged(nameof(Latest));
            Replan();
            RestoreFiles.Clear();
            if (Sets.FirstOrDefault(s => s.IsChecked) is { } first)
            {
                foreach (var row in (await MySqlQueries.TableAsync(session, $"RESTORE FILELISTONLY FROM {first.Media} WITH FILE = {first.Position};").ConfigureAwait(true)).Rows)
                {
                    var file = new MsRestoreFile(row[0], row[2], row[3], row[1]);
                    file.Target = Relocated(file, TargetDatabase);
                    file.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Script));
                    RestoreFiles.Add(file);
                }
            }

            SuspectPages = SourceDatabase is null ? TextTable.Empty : await MySqlQueries.TableAsync(session, $"""
                SELECT CONCAT(file_id, ':', page_id) AS page, event_type, error_count, CONVERT(varchar(19), last_update_date, 120) AS updated
                FROM msdb.dbo.suspect_pages WHERE database_id = DB_ID({S(SourceDatabase)}) AND event_type IN (1, 2, 3) ORDER BY file_id, page_id
                """).ConfigureAwait(true);
            if (IsPages && Pages.Length == 0)
            {
                Pages = string.Join(", ", SuspectPages.Rows.Select(r => r[0]));
            }
        }
        finally
        {
            _quiet = false;
        }

        OnPropertyChanged(nameof(Script));
        Status = Loc.Instance.Format("MsRestore.SetCount", Sets.Count);
    }

    private async Task<List<MsBackupSet>> HistoryAsync(Dude.Sdk.Sessions.IDbSession session)
    {
        if (SourceDatabase is null)
        {
            return [];
        }

        var rows = await MySqlQueries.TableAsync(session, $"""
            SELECT b.backup_set_id, b.position, b.type, ISNULL(b.name, ''), CONVERT(varchar(23), b.backup_start_date, 121), CONVERT(varchar(23), b.backup_finish_date, 121),
              b.first_lsn, b.last_lsn, b.checkpoint_lsn, ISNULL(b.database_backup_lsn, 0), b.has_backup_checksums, m.physical_device_name, ISNULL(m.logical_device_name, ''), m.device_type
            FROM msdb.dbo.backupset b JOIN msdb.dbo.backupmediafamily m ON m.media_set_id = b.media_set_id
            WHERE b.database_name = {S(SourceDatabase)} AND b.type IN ('D', 'I', 'L') AND b.is_copy_only = 0 ORDER BY b.backup_set_id, m.family_sequence_number
            """).ConfigureAwait(true);
        return [.. rows.Rows.GroupBy(r => r[0]).Select(g =>
        {
            var r = g.First();
            var media = string.Join(", ", g.Select(f => f[12].Length > 0 ? Q(f[12]) : f[13] == "9" ? $"URL = {S(f[11])}" : $"DISK = {S(f[11])}").Distinct());
            return new MsBackupSet
            {
                Media = media,
                Position = Number(r[1], 1),
                Type = TypeOf(r[2]),
                Name = r[3],
                Database = SourceDatabase,
                Start = ParseTime(r[4]) ?? DateTime.MinValue,
                Finish = ParseTime(r[5]) ?? DateTime.MinValue,
                FirstLsn = Lsn(r[6]),
                LastLsn = Lsn(r[7]),
                CheckpointLsn = Lsn(r[8]),
                DatabaseBackupLsn = Lsn(r[9]),
                HasChecksum = r[10] == "True",
            };
        })];
    }

    private async Task<List<MsBackupSet>> HeadersAsync(Dude.Sdk.Sessions.IDbSession session)
    {
        List<MsBackupSet> sets = [];
        foreach (var file in MsBackupViewModel.Lines(BackupFiles))
        {
            var media = Dude.Tools.SqlServer.BackupUrls.IsUrl(file) ? $"URL = {S(file)}" : $"DISK = {S(file)}";
            var header = await MySqlQueries.TableAsync(session, $"RESTORE HEADERONLY FROM {media};").ConfigureAwait(true);
            int Column(string name) => header.Columns.ToList().IndexOf(name);
            foreach (var row in header.Rows)
            {
                sets.Add(new MsBackupSet
                {
                    Media = media,
                    Position = Number(row[Column("Position")], 1),
                    Type = TypeOf(row[Column("BackupType")]),
                    Name = row[Column("BackupName")],
                    Database = row[Column("DatabaseName")],
                    Start = ParseTime(row[Column("BackupStartDate")]) ?? DateTime.MinValue,
                    Finish = ParseTime(row[Column("BackupFinishDate")]) ?? DateTime.MinValue,
                    FirstLsn = Lsn(row[Column("FirstLSN")]),
                    LastLsn = Lsn(row[Column("LastLSN")]),
                    CheckpointLsn = Lsn(row[Column("CheckpointLSN")]),
                    DatabaseBackupLsn = Lsn(row[Column("DatabaseBackupLSN")]),
                    HasChecksum = row[Column("HasBackupChecksums")] is "True" or "1",
                });
            }
        }

        if (sets.Count > 0 && SourceDatabase is null)
        {
            SourceDatabase = sets[0].Database;
            TargetDatabase = TargetDatabase.Length > 0 ? TargetDatabase : sets[0].Database;
        }

        return [.. sets.OrderBy(s => s.Finish).ThenBy(s => s.FirstLsn)];
    }

    /// <summary>The backup type as msdb ("D", "I", "L") or RESTORE HEADERONLY (1, 5, 2) writes it.</summary>
    internal static string TypeOf(string code) => code switch
    {
        "D" or "1" => "FULL",
        "I" or "5" => "DIFFERENTIAL",
        _ => "LOG",
    };

    internal static decimal Lsn(string text) => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var lsn) ? lsn : 0;

    /// <summary>
    /// The sets a restore to <paramref name="stopAt"/> (or to the end) needs: the latest full backup finished by then,
    /// the latest differential based on it, then the unbroken log chain up to the first log that reaches the point.
    /// </summary>
    internal static List<MsBackupSet> Plan(IReadOnlyCollection<MsBackupSet> sets, DateTime? stopAt)
    {
        var full = sets.Where(s => s.Type == "FULL" && (stopAt is not { } at || s.Finish <= at)).MaxBy(s => s.Finish);
        if (full is null)
        {
            return [];
        }

        List<MsBackupSet> plan = [full];
        if (sets.Where(s => s.Type == "DIFFERENTIAL" && s.DatabaseBackupLsn == full.CheckpointLsn && (stopAt is not { } at || s.Finish <= at)).MaxBy(s => s.Finish) is { } differential)
        {
            plan.Add(differential);
        }

        var lsn = plan[^1].LastLsn;
        foreach (var log in sets.Where(s => s.Type == "LOG").OrderBy(s => s.FirstLsn))
        {
            if (log.FirstLsn <= lsn && log.LastLsn > lsn)
            {
                plan.Add(log);
                lsn = log.LastLsn;
                if (stopAt is { } point && log.Finish >= point)
                {
                    break;
                }
            }
        }

        return plan;
    }

    /// <summary>Ticks the sets the plan needs.</summary>
    private void Replan()
    {
        var plan = Plan(Sets, PointInTime ? ParseTime(StopAt) : null);
        foreach (var set in Sets)
        {
            set.IsChecked = plan.Contains(set);
        }

        OnPropertyChanged(nameof(Script));
    }

    /// <summary>The statements of the restore, in the order they run.</summary>
    public IReadOnlyList<string> Statements
    {
        get
        {
            var sets = Sets.Where(s => s.IsChecked).ToList();
            var target = TargetDatabase.Trim();
            var parts = IsFiles ? string.Join(", ", RestoreFiles.Where(f => f.IsChecked).Select(f => $"FILE = {S(f.LogicalName)}"))
                : IsPages ? (Pages.Trim().Length > 0 ? $"PAGE = {S(Pages.Trim())}" : string.Empty) : string.Empty;
            if (sets.Count == 0 || target.Length == 0 || (!IsWhole && parts.Length == 0))
            {
                return [];
            }

            List<string> statements = ["USE master;"];
            if (CloseConnections)
            {
                statements.Add($"IF DATABASEPROPERTYEX({S(target)}, 'Status') = 'ONLINE' ALTER DATABASE {Q(target)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;");
            }

            var tail = TailLog && TailFile.Trim().Length > 0 ? $"DISK = {S(TailFile.Trim())}" : null;
            if (IsWhole && tail is not null)
            {
                statements.Add($"BACKUP LOG {Q(target)} TO {tail} WITH INIT, NORECOVERY;");
            }

            var stopAt = PointInTime && ParseTime(StopAt) is { } point ? $", STOPAT = {S(Time(point))}" : string.Empty;
            var final = Recovery == "STANDBY" ? $"STANDBY = {S(StandbyFile.Trim())}" : Recovery;
            List<string> extras = [];
            if (RestrictedUser && Recovery == "RECOVERY")
            {
                extras.Add("RESTRICTED_USER");
            }

            if (KeepReplication && Recovery == "RECOVERY")
            {
                extras.Add("KEEP_REPLICATION");
            }

            var last = IsWhole && tail is null ? sets[^1] : null;
            foreach (var set in sets)
            {
                List<string> with = [$"FILE = {set.Position}"];
                if (set == sets[0] && IsWhole)
                {
                    with.AddRange(RestoreFiles.Where(f => f.Target.Trim() != f.Original).Select(f => $"MOVE {S(f.LogicalName)} TO {S(f.Target.Trim())}"));
                    if (Replace)
                    {
                        with.Add("REPLACE");
                    }
                }

                if (set.Type == "LOG" && stopAt.Length > 0)
                {
                    with.Add(stopAt[2..]);
                }

                with.AddRange(set == last ? [final, .. extras] : ["NORECOVERY"]);
                var what = set.Type == "LOG" ? $"LOG {Q(target)}" : $"DATABASE {Q(target)}{(IsWhole ? string.Empty : $" {parts}")}";
                statements.Add($"RESTORE {what} FROM {set.Media} WITH {string.Join(", ", with)};");
            }

            if (!IsWhole)
            {
                // The files or pages are behind the rest of the database: a log backup taken now brings them level.
                var file = tail ?? $"DISK = {S($"{_backupFolder}{target}_tail_{DateTime.Now:yyyyMMdd_HHmmss}.trn")}";
                statements.Add($"BACKUP LOG {Q(target)} TO {file} WITH INIT;");
                statements.Add($"RESTORE LOG {Q(target)} FROM {file} WITH {string.Join(", ", new[] { final }.Concat(extras))};");
            }
            else if (tail is not null)
            {
                statements.Add($"RESTORE LOG {Q(target)} FROM {tail} WITH {string.Join(", ", new[] { stopAt.Length > 0 ? stopAt[2..] : null, final }.OfType<string>().Concat(extras))};");
            }

            if (CloseConnections && Recovery == "RECOVERY" && !RestrictedUser)
            {
                statements.Add($"ALTER DATABASE {Q(target)} SET MULTI_USER;");
            }

            return statements;
        }
    }

    public string Script => string.Join("\nGO\n", Statements);

    [RelayCommand]
    public async Task Restore()
    {
        try
        {
            if (Statements.Count == 0)
            {
                Status = Loc.Instance["Ms.Incomplete"];
                StatusIsError = true;
                return;
            }

            IsBusy = true;
            if (await RunAsync(Statements, "MsRestore.Run").ConfigureAwait(true))
            {
                Status = Loc.Instance.Format("MsRestore.Done", TargetDatabase);
            }
            else if (StatusIsError)
            {
                Status = BackupUrls.Explained(Status!, Loc.Instance["Ms.UrlRefused"]);
            }
        }
        finally
        {
            Completed++;
            IsBusy = false;
        }
    }

    /// <summary>Checks that each ticked set (or every set when none is ticked) can be read, without restoring it.</summary>
    [RelayCommand]
    public async Task VerifySets()
    {
        IsBusy = true;
        try
        {
            List<string[]> rows = [];
            foreach (var set in Sets.Any(s => s.IsChecked) ? Sets.Where(s => s.IsChecked) : Sets)
            {
                try
                {
                    await QueryAsync($"RESTORE VERIFYONLY FROM {set.Media} WITH FILE = {set.Position}{(set.HasChecksum ? ", CHECKSUM" : string.Empty)};").ConfigureAwait(true);
                    rows.Add([set.Label, set.Media, "OK"]);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    rows.Add([set.Label, set.Media, e.Message]);
                }
            }

            Verification = new TextTable(["set", "media", "result"], rows);
            Status = Loc.Instance.Format("MsRestore.Verified", rows.Count(r => r[2] == "OK"), rows.Count);
            StatusIsError = rows.Any(r => r[2] != "OK");
        }
        finally
        {
            Completed++;
            IsBusy = false;
        }
    }

    /// <summary>Reads the sets of the backup files named.</summary>
    [RelayCommand]
    public Task ReadFiles() => RefreshAsync();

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
