using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Platform;
using Dude.Sdk.Backup;
using Dude.Sdk.Connections;
using Dude.Tools.Backup;

namespace Dude.App.ViewModels;

/// <summary>A backup of mysql.backup_history (MySQL Enterprise Backup's record of its runs).</summary>
public sealed record BackupHistoryEntry(
    long Id, string Start, string End, string Type, string Format, string Destination, string State, string Error, string BinlogFile, long BinlogPosition, string DataDir,
    string Command)
{
    public bool IsImage => Format.Equals("IMAGE", StringComparison.OrdinalIgnoreCase);

    /// <summary>The image file of an image backup (its command line names it; the destination is the working folder).</summary>
    public string Location => IsImage && System.Text.RegularExpressions.Regex.Match(Command, @"--backup-image=(\S+)") is { Success: true } image ? image.Groups[1].Value : Destination;

    public override string ToString() => $"{Start} · {Type} · {Location}";

    /// <summary>The query that reads the entries, newest first.</summary>
    internal const string Query =
        "SELECT backup_id, start_time, end_time, backup_type, backup_format, backup_destination, exit_state, last_error, binlog_file, binlog_pos, mysql_data_dir, tool_name " +
        "FROM mysql.backup_history ORDER BY start_time DESC, backup_id DESC LIMIT 500";

    internal static BackupHistoryEntry From(string[] row) => new(
        long.Parse(row[0], CultureInfo.InvariantCulture), row[1], row[2], row[3], row[4], row[5], row[6], row[7], row[8],
        long.TryParse(row[9], NumberStyles.Integer, CultureInfo.InvariantCulture, out var position) ? position : 0, row[10], row[11]);
}

/// <summary>One check before a restore: what was checked, whether it passed, and why.</summary>
public sealed record RestoreCheck(string Name, bool Passed, string Detail)
{
    public string Mark => Passed ? "✓" : "✗";
}

/// <summary>
/// The recovery wizard of MySQL Enterprise Backup: (1) the backup, a folder or an image, chosen by hand or from the
/// server's backup history, with a preview of its contents; (2) the data folder to restore into, checked first (it must
/// be empty, and not the folder of a running server); (3) the restore, copy-back-and-apply-log; (4) optionally the
/// point in time: the binary log replayed from the backup's position into the restored server.
/// </summary>
public sealed partial class EnterpriseRestoreViewModel : BackupToolDocument
{
    public const string KindName = "enterprise-restore";

    public EnterpriseRestoreViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}", Loc.Instance.Format("MebRestore.Title", source.Name))
    {
        Sources = [new(EnterpriseTarget.Folder, Loc.Instance["Meb.Target.Folder"]), new(EnterpriseTarget.Image, Loc.Instance["Meb.Target.Image"])];
        SourceKind = Sources[0];
        Steps = [Loc.Instance["MebRestore.Step.Source"], Loc.Instance["MebRestore.Step.Target"], Loc.Instance["MebRestore.Step.Restore"], Loc.Instance["MebRestore.Step.PointInTime"]];
        FilePath = "/backups/meb";
        WorkDir = "/backups/restore-work-{date}-{time}";
        DataDir = "/var/lib/mysql-restored";
        ReplayHost = "127.0.0.1";
        Initialize();
    }

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("MebRestore.Title", source.Name);

    protected override string TaskTitle => Loc.Instance.Format("MebRestore.Title", Source.Name);

    public override string RunLabel => Loc.Instance["Restore.Run"];

    public override string CopyLabel => Loc.Instance["Restore.CopyIn"];

    protected override void ProductChanged()
    {
    }

    // ---- Steps ---------------------------------------------------------------------------------

    public IReadOnlyList<string> Steps { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StepTitle), nameof(IsSourceStep), nameof(IsTargetStep), nameof(IsRestoreStep), nameof(IsPointInTimeStep), nameof(CanGoBack), nameof(CanGoNext))]
    public partial int Step { get; set; }

    public string StepTitle => Loc.Instance.Format("MebRestore.StepOf", Step + 1, Steps.Count, Steps[Step]);

    public bool IsSourceStep => Step == 0;

    public bool IsTargetStep => Step == 1;

    public bool IsRestoreStep => Step == 2;

    public bool IsPointInTimeStep => Step == 3;

    public bool CanGoBack => Step > 0;

    public bool CanGoNext => Step < Steps.Count - 1;

    [RelayCommand]
    public void Next() => Step = Math.Min(Step + 1, Steps.Count - 1);

    [RelayCommand]
    public void Back() => Step = Math.Max(Step - 1, 0);

    // ---- Source --------------------------------------------------------------------------------

    public IReadOnlyList<Choice<EnterpriseTarget>> Sources { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsImage))]
    public partial Choice<EnterpriseTarget> SourceKind { get; set; }

    public bool IsImage => SourceKind.Value == EnterpriseTarget.Image;

    /// <summary>The working folder of an image restore.</summary>
    [ObservableProperty]
    public partial string WorkDir { get; set; }

    /// <summary>The server's backups (mysql.backup_history), to pick one from.</summary>
    public ObservableCollection<BackupHistoryEntry> Backups { get; } = [];

    [ObservableProperty]
    public partial BackupHistoryEntry? SelectedBackup { get; set; }

    partial void OnSelectedBackupChanged(BackupHistoryEntry? value)
    {
        if (value is not null)
        {
            Use(value);
        }
    }

    /// <summary>Takes a backup of the history: its folder or image, and where its binary log position is.</summary>
    public void Use(BackupHistoryEntry backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        SourceKind = Sources[backup.IsImage ? 1 : 0];
        FilePath = backup.Location;
        StartPosition = backup.BinlogPosition.ToString(CultureInfo.InvariantCulture);
        BinlogFiles = backup.BinlogFile.Length == 0 ? string.Empty : backup.DataDir.TrimEnd('/') + "/" + backup.BinlogFile;
    }

    [RelayCommand]
    public async Task LoadBackups()
    {
        IsBusy = true;
        try
        {
            await using var connection = await Services.Connections.OpenAsync(Source, Services.DataSources).ConfigureAwait(true);
            var rows = (await MySqlQueries.TableAsync(connection.Session, BackupHistoryEntry.Query).ConfigureAwait(true)).Rows;
            Backups.Clear();
            foreach (var row in rows.Where(r => r[6] == "SUCCESS"))
            {
                Backups.Add(BackupHistoryEntry.From(row));
            }

            (Status, StatusIsError) = (Loc.Instance.Format("MebRestore.BackupsFound", Backups.Count), false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            (Status, StatusIsError) = (e.Message, true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>What the backup holds: the image's files, or the folder's.</summary>
    public ObservableCollection<string> Contents { get; } = [];

    [RelayCommand]
    public async Task Preview()
    {
        IsBusy = true;
        try
        {
            var lines = await RunToolAsync(IsImage ? EnterpriseBackup.ListImage(Expand(FilePath.Trim())) : new NativeCommand("ls", ["-R", Expand(FilePath.Trim())]) { PathArguments = [1] })
                .ConfigureAwait(true);
            Contents.Clear();
            foreach (var line in lines.Where(l => l.Trim().Length > 0))
            {
                Contents.Add(line.Trim());
            }

            (Status, StatusIsError) = (Loc.Instance.Format("MebRestore.ContentsRead", Contents.Count), false);
        }
        catch (Exception e) when (e is InvalidOperationException or FileNotFoundException)
        {
            (Status, StatusIsError) = (e.Message, true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- Target and checks ---------------------------------------------------------------------

    /// <summary>The data folder the backup is restored into.</summary>
    [ObservableProperty]
    public partial string DataDir { get; set; }

    partial void OnDataDirChanged(string value) => Checks.Clear();

    /// <summary>Overwrite files in a data folder that is not empty (mysqlbackup --force).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChecksPassed))]
    public partial bool Force { get; set; }

    [ObservableProperty]
    public partial string EncryptPassword { get; set; } = string.Empty;

    public ObservableCollection<RestoreCheck> Checks { get; } = [];

    /// <summary>The checks ran and passed (or the user chose to overwrite).</summary>
    public bool ChecksPassed => Force || (Checks.Count > 0 && Checks.All(c => c.Passed));

    [RelayCommand]
    public async Task RunChecks()
    {
        IsBusy = true;
        Checks.Clear();
        var folder = DataDir.Trim().TrimEnd('/');
        var backup = Expand(FilePath.Trim());
        Checks.Add(await ShellCheckAsync(Loc.Instance["MebRestore.Check.Backup"], "test -e \"$1\"", backup).ConfigureAwait(true));
        Checks.Add(await ShellCheckAsync(Loc.Instance["MebRestore.Check.Empty"], "test ! -e \"$1\" || test -z \"$(ls -A \"$1\")\"", folder).ConfigureAwait(true));
        Checks.Add(await ServerCheckAsync(folder).ConfigureAwait(true));
        IsBusy = false;
        OnPropertyChanged(nameof(ChecksPassed));
        (Status, StatusIsError) = ChecksPassed ? (Loc.Instance["MebRestore.ChecksPassed"], false) : (Loc.Instance["MebRestore.ChecksFailed"], true);
    }

    private async Task<RestoreCheck> ShellCheckAsync(string name, string test, string path)
    {
        try
        {
            await RunToolAsync(new NativeCommand("sh", ["-c", test, "sh", path]) { PathArguments = [3] }).ConfigureAwait(true);
            return new RestoreCheck(name, true, path);
        }
        catch (Exception e) when (e is InvalidOperationException or FileNotFoundException)
        {
            return new RestoreCheck(name, false, path);
        }
    }

    /// <summary>The data folder must not be the one of the server this data source reaches while it runs.</summary>
    private async Task<RestoreCheck> ServerCheckAsync(string folder)
    {
        var name = Loc.Instance["MebRestore.Check.Server"];
        string live;
        try
        {
            await using var connection = await Services.Connections.OpenAsync(Source, Services.DataSources).ConfigureAwait(true);
            live = (await MySqlQueries.TableAsync(connection.Session, "SELECT @@datadir").ConfigureAwait(true)).Rows[0][0].TrimEnd('/');
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new RestoreCheck(name, true, Loc.Instance["MebRestore.ServerDown"]);
        }

        return live == folder ? new RestoreCheck(name, false, Loc.Instance.Format("MebRestore.ServerUses", live)) : new RestoreCheck(name, true, live);
    }

    // ---- Restore -------------------------------------------------------------------------------

    public EnterpriseRestoreOptions Options(Func<string, string> map) => new()
    {
        DataDir = DataDir.Trim(),
        BackupDir = IsImage ? map(WorkDir.Trim()) : map(FilePath.Trim()),
        Image = IsImage ? map(FilePath.Trim()) : null,
        EncryptPassword = EncryptPassword,
        Force = Force,
    };

    protected override NativeCommand? BuildCommand(ConnectionSettings settings) => EnterpriseBackup.Restore(Options(f => f));

    protected override NativeCommand? BuildCommand(ConnectionSettings settings, string file) => EnterpriseBackup.Restore(Options(Expand));

    protected override string? Validate() =>
        base.Validate() ?? (ChecksPassed ? null : Loc.Instance["MebRestore.ChecksFirst"]);

    protected override async Task<string?> PickAsync(IFileDialogs dialogs) =>
        IsImage ? (await dialogs.OpenFilesAsync(Loc.Instance["Meb.Target.Image"], multiple: false).ConfigureAwait(true)).FirstOrDefault()
        : await dialogs.OpenFolderAsync(Loc.Instance["Meb.Folder"]).ConfigureAwait(true);

    protected override Task RunBuiltInAsync(string file, Action<double> report, Action<string> log, CancellationToken token) =>
        throw new NotSupportedException(Loc.Instance["Backup.NoBuiltIn"]);

    // ---- Point in time -------------------------------------------------------------------------

    /// <summary>The binary log files to replay (where the tools run), separated by spaces or commas.</summary>
    [ObservableProperty]
    public partial string BinlogFiles { get; set; } = string.Empty;

    /// <summary>Where the backup ends in the binary log (from the history).</summary>
    [ObservableProperty]
    public partial string StartPosition { get; set; } = "4";

    /// <summary>Stop before this time ("2026-12-07 10:30:00"); empty replays to the end.</summary>
    [ObservableProperty]
    public partial string StopDateTime { get; set; } = string.Empty;

    /// <summary>Stop before this position; empty replays to the end.</summary>
    [ObservableProperty]
    public partial string StopPosition { get; set; } = string.Empty;

    /// <summary>The restored server, as the tools reach it.</summary>
    [ObservableProperty]
    public partial string ReplayHost { get; set; }

    [ObservableProperty]
    public partial decimal ReplayPort { get; set; } = 3306;

    /// <summary>Replays the binary log into the restored (and started) server, with the data source's account.</summary>
    [RelayCommand]
    public async Task Replay()
    {
        var files = Items(BinlogFiles.Replace(' ', ','));
        if (files.Count == 0 || !long.TryParse(StartPosition, NumberStyles.Integer, CultureInfo.InvariantCulture, out var start))
        {
            (Status, StatusIsError) = (Loc.Instance["MebRestore.NoBinlog"], true);
            return;
        }

        IsBusy = true;
        try
        {
            await using var endpoint = await Services.Connections.OpenEndpointAsync(Source, Services.DataSources).ConfigureAwait(true);
            var target = endpoint.Settings with
            {
                Host = ReplayHost.Trim(),
                Port = (int)ReplayPort,
                Transport = Transport.Tcp,
            };
            long? stop = long.TryParse(StopPosition, NumberStyles.Integer, CultureInfo.InvariantCulture, out var position) ? position : null;
            await RunToolAsync(EnterpriseBackup.ReplayBinlog(target, files, start, StopDateTime.Trim(), stop)).ConfigureAwait(true);
            (Status, StatusIsError) = (Loc.Instance["MebRestore.Replayed"], false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            (Status, StatusIsError) = (e.Message, true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- State ---------------------------------------------------------------------------------

    protected override void CaptureOptions(Dictionary<string, string> state)
    {
        state["source"] = SourceKind.Value.ToString();
        state["work"] = WorkDir;
        state["datadir"] = DataDir;
        state["force"] = Text(Force);
        state["binlog"] = BinlogFiles;
        state["start"] = StartPosition;
        state["stopTime"] = StopDateTime;
        state["stopPosition"] = StopPosition;
        state["replayHost"] = ReplayHost;
        state["replayPort"] = ReplayPort.ToString(CultureInfo.InvariantCulture);
    }

    protected override void RestoreSpecific(IReadOnlyDictionary<string, string> state)
    {
        SourceKind = Pick(Sources, state, "source", SourceKind);
        WorkDir = state.GetValueOrDefault("work", WorkDir);
        DataDir = state.GetValueOrDefault("datadir", DataDir);
        Force = Flag(state, "force", Force);
        BinlogFiles = state.GetValueOrDefault("binlog", BinlogFiles);
        StartPosition = state.GetValueOrDefault("start", StartPosition);
        StopDateTime = state.GetValueOrDefault("stopTime", StopDateTime);
        StopPosition = state.GetValueOrDefault("stopPosition", StopPosition);
        ReplayHost = state.GetValueOrDefault("replayHost", ReplayHost);
        ReplayPort = decimal.TryParse(state.GetValueOrDefault("replayPort"), NumberStyles.Number, CultureInfo.InvariantCulture, out var port) ? port : ReplayPort;
    }
}

/// <summary>
/// MySQL Enterprise Backup's history on the server (mysql.backup_history): every run with its kind, folder or image,
/// outcome and binary log position, filtered by outcome, kind, text and dates; the details of one and its progress log
/// (mysql.backup_progress, where the version still keeps it); and a restore of it through the recovery wizard.
/// </summary>
public sealed partial class EnterpriseBackupHistoryViewModel : AdminDocument
{
    public const string KindName = "enterprise-backup-history";

    private List<BackupHistoryEntry> _all = [];

    public EnterpriseBackupHistoryViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("MebHistory.Title", source.Name))
    {
        States = [Loc.Instance["MebHistory.All"], "SUCCESS", "FAILURE"];
        State = States[0];
        Types = [Loc.Instance["MebHistory.All"]];
        Type = Types[0];
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("MebHistory.Title", source.Name);

    /// <summary>Raised to restore a backup through the recovery wizard.</summary>
    public event EventHandler<BackupHistoryEntry>? RestoreRequested;

    /// <summary>The server has a backup history (MySQL Enterprise Backup ran on it).</summary>
    [ObservableProperty]
    public partial bool HasHistory { get; private set; } = true;

    public ObservableCollection<BackupHistoryEntry> Backups { get; } = [];

    public IReadOnlyList<string> States { get; }

    [ObservableProperty]
    public partial string State { get; set; }

    public ObservableCollection<string> Types { get; }

    [ObservableProperty]
    public partial string Type { get; set; }

    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    /// <summary>From this day on (yyyy-MM-dd); empty: no limit.</summary>
    [ObservableProperty]
    public partial string From { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string To { get; set; } = string.Empty;

    partial void OnStateChanged(string value) => Show();

    partial void OnTypeChanged(string value) => Show();

    partial void OnSearchChanged(string value) => Show();

    partial void OnFromChanged(string value) => Show();

    partial void OnToChanged(string value) => Show();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial BackupHistoryEntry? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    /// <summary>Every column of the selected backup.</summary>
    public ObservableCollection<string> Details { get; } = [];

    /// <summary>The progress log of the selected backup (time, state, message).</summary>
    public ObservableCollection<string> Progress { get; } = [];

    async partial void OnSelectedChanged(BackupHistoryEntry? value)
    {
        Details.Clear();
        Progress.Clear();
        if (value is null)
        {
            return;
        }

        try
        {
            var session = await SessionAsync().ConfigureAwait(true);
            var row = await MySqlQueries.TableAsync(session, $"SELECT * FROM mysql.backup_history WHERE backup_id = {value.Id}").ConfigureAwait(true);
            foreach (var (column, index) in row.Columns.Select((c, i) => (c, i)))
            {
                Details.Add($"{column} = {row.Rows[0][index]}");
            }

            var progress = await MySqlQueries.TableAsync(session,
                "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = 'mysql' AND TABLE_NAME = 'backup_progress'").ConfigureAwait(true);
            if (progress.Rows[0][0] != "0")
            {
                foreach (var line in (await MySqlQueries.TableAsync(session,
                    $"SELECT `current_time`, current_state, error_message FROM mysql.backup_progress WHERE backup_id = {value.Id} ORDER BY current_time").ConfigureAwait(true)).Rows)
                {
                    Progress.Add(string.Join("  ", line.Where(v => v.Length > 0)));
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            (Status, StatusIsError) = (e.Message, true);
        }
    }

    protected override async Task LoadAsync()
    {
        var session = await SessionAsync().ConfigureAwait(true);
        HasHistory = (await MySqlQueries.TableAsync(session,
            "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = 'mysql' AND TABLE_NAME = 'backup_history'").ConfigureAwait(true)).Rows[0][0] != "0";
        _all = HasHistory ? [.. (await MySqlQueries.TableAsync(session, BackupHistoryEntry.Query).ConfigureAwait(true)).Rows.Select(BackupHistoryEntry.From)] : [];
        var type = Type;
        Types.Clear();
        Types.Add(States[0]);
        foreach (var kind in _all.Select(b => b.Type).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            Types.Add(kind);
        }

        Type = Types.Contains(type) ? type : Types[0];
        Show();
        Status = HasHistory ? Loc.Instance.Format("MebHistory.Count", _all.Count) : Loc.Instance["MebHistory.None"];
    }

    private void Show()
    {
        var all = States[0];
        var text = Search.Trim();
        var from = Day(From);
        var to = Day(To);
        Backups.Clear();
        foreach (var backup in _all.Where(b => (State == all || b.State == State) && (Type == all || b.Type == Type)
            && (text.Length == 0 || b.Location.Contains(text, StringComparison.OrdinalIgnoreCase) || b.Error.Contains(text, StringComparison.OrdinalIgnoreCase))
            && (from is null || string.CompareOrdinal(b.Start, from) >= 0) && (to is null || string.CompareOrdinal(b.Start[..Math.Min(10, b.Start.Length)], to) <= 0)))
        {
            Backups.Add(backup);
        }
    }

    /// <summary>A day typed as yyyy-MM-dd, or null when the text is not one.</summary>
    private static string? Day(string text) =>
        DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;

    [RelayCommand]
    public void RestoreSelected()
    {
        if (Selected is { } backup)
        {
            RestoreRequested?.Invoke(this, backup);
        }
    }
}
