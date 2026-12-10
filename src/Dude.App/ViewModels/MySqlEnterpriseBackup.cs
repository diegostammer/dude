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

/// <summary>Where a MySQL Enterprise Backup goes: a folder, or a single-file image.</summary>
public enum EnterpriseTarget
{
    Folder,
    Image,
}

/// <summary>How often a backup profile runs (the crontab line DUDE writes for it).</summary>
public enum BackupSchedule
{
    None,
    Daily,
    Weekly,
}

/// <summary>
/// MySQL Enterprise Backup (mysqlbackup): full, incremental and redo-only backups to a folder or a single-file image,
/// compressed, partial (tables included or excluded) or with transportable tablespaces, encrypted tables' keyring data
/// protected by a password; saved as profiles with a schedule; and the image tools (list, validate, extract). It runs
/// where the server's files are: this computer, the server's Docker container or WSL.
/// </summary>
public sealed partial class EnterpriseBackupViewModel : BackupToolDocument
{
    public const string KindName = "enterprise-backup";

    public EnterpriseBackupViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}", Loc.Instance.Format("Meb.Title", source.Name))
    {
        Kinds = [new(EnterpriseBackupKind.Full, Loc.Instance["Meb.Kind.Full"]), new(EnterpriseBackupKind.Incremental, Loc.Instance["Meb.Kind.Incremental"]),
            new(EnterpriseBackupKind.RedoOnly, Loc.Instance["Meb.Kind.RedoOnly"])];
        Targets = [new(EnterpriseTarget.Folder, Loc.Instance["Meb.Target.Folder"]), new(EnterpriseTarget.Image, Loc.Instance["Meb.Target.Image"])];
        Compressions = [new(EnterpriseCompression.None, Loc.Instance["Meb.Compression.None"]), new(EnterpriseCompression.Lz4, "LZ4"),
            new(EnterpriseCompression.Zlib, "ZLIB"), new(EnterpriseCompression.Lzma, "LZMA")];
        TtsChoices = [new(EnterpriseTts.Off, Loc.Instance["Meb.Tts.Off"]), new(EnterpriseTts.MinimumLocking, Loc.Instance["Meb.Tts.Minimum"]),
            new(EnterpriseTts.FullLocking, Loc.Instance["Meb.Tts.Full"])];
        Schedules = [new(BackupSchedule.None, Loc.Instance["Meb.Schedule.None"]), new(BackupSchedule.Daily, Loc.Instance["Meb.Schedule.Daily"]),
            new(BackupSchedule.Weekly, Loc.Instance["Meb.Schedule.Weekly"])];
        Days = [.. Enumerable.Range(0, 7).Select(d => new Choice<int>(d, CultureInfo.CurrentUICulture.DateTimeFormat.GetDayName((DayOfWeek)d)))];
        BackupKind = Kinds[0];
        Target = Targets[0];
        Compression = Compressions[0];
        Tts = TtsChoices[0];
        Schedule = Schedules[0];
        Day = Days[0];
        FilePath = "/backups/meb";
        WithTimestamp = true;
        WorkDir = "/backups/work-{date}-{time}";
        Image = "/backups/{source}-{date}.mbi";
        Initialize();
    }

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("Meb.Title", source.Name);

    protected override string TaskTitle => Loc.Instance.Format("Meb.Title", Source.Name);

    public override string RunLabel => Loc.Instance["Backup.Run"];

    public override string CopyLabel => Loc.Instance["Backup.CopyOut"];

    protected override void ProductChanged()
    {
    }

    public IReadOnlyList<Choice<EnterpriseBackupKind>> Kinds { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIncremental), nameof(CanApplyLog), nameof(CanCompress))]
    public partial Choice<EnterpriseBackupKind> BackupKind { get; set; }

    public bool IsIncremental => BackupKind.Value != EnterpriseBackupKind.Full;

    /// <summary>A redo-only backup copies the redo log as it is, uncompressed.</summary>
    public bool CanCompress => BackupKind.Value != EnterpriseBackupKind.RedoOnly;

    public IReadOnlyList<Choice<EnterpriseTarget>> Targets { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsImage), nameof(CanApplyLog))]
    public partial Choice<EnterpriseTarget> Target { get; set; }

    public bool IsImage => Target.Value == EnterpriseTarget.Image;

    /// <summary>A full backup to a folder can be made ready to restore at once.</summary>
    public bool CanApplyLog => !IsImage && !IsIncremental;

    /// <summary>The image file (single-file backups); <see cref="BackupToolDocument.FilePath"/> is then the working folder.</summary>
    [ObservableProperty]
    public partial string Image { get; set; }

    /// <summary>The working folder of an image backup.</summary>
    [ObservableProperty]
    public partial string WorkDir { get; set; }

    /// <summary>The base folder of an incremental backup; empty takes the server's last backup.</summary>
    [ObservableProperty]
    public partial string IncrementalBase { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ApplyLog { get; set; }

    [ObservableProperty]
    public partial bool WithTimestamp { get; set; }

    public IReadOnlyList<Choice<EnterpriseCompression>> Compressions { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLevel))]
    public partial Choice<EnterpriseCompression> Compression { get; set; }

    /// <summary>ZLIB and LZMA have levels; LZ4 has none.</summary>
    public bool HasLevel => Compression.Value is EnterpriseCompression.Zlib or EnterpriseCompression.Lzma;

    [ObservableProperty]
    public partial decimal Level { get; set; } = 1;

    [ObservableProperty]
    public partial bool SkipUnusedPages { get; set; }

    /// <summary>A regular expression on database.table: only matching tables are backed up.</summary>
    [ObservableProperty]
    public partial string IncludeTables { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ExcludeTables { get; set; } = string.Empty;

    public IReadOnlyList<Choice<EnterpriseTts>> TtsChoices { get; }

    [ObservableProperty]
    public partial Choice<EnterpriseTts> Tts { get; set; }

    /// <summary>The password protecting the keyring data of encrypted tables; never saved with a profile, never on the command line.</summary>
    [ObservableProperty]
    public partial string EncryptPassword { get; set; } = string.Empty;

    // ---- Schedule ------------------------------------------------------------------------------

    public IReadOnlyList<Choice<BackupSchedule>> Schedules { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScheduled), nameof(IsWeekly))]
    public partial Choice<BackupSchedule> Schedule { get; set; }

    public bool IsScheduled => Schedule.Value != BackupSchedule.None;

    public bool IsWeekly => Schedule.Value == BackupSchedule.Weekly;

    public IReadOnlyList<Choice<int>> Days { get; }

    [ObservableProperty]
    public partial Choice<int> Day { get; set; }

    /// <summary>The time of day, HH:mm.</summary>
    [ObservableProperty]
    public partial string Time { get; set; } = "02:30";

    /// <summary>The crontab line that runs this profile's command (the password comes from the account's option file there).</summary>
    [ObservableProperty]
    public partial string CronLine { get; private set; } = string.Empty;

    [RelayCommand]
    public void CopyCronLine() => RaiseCopy(CronLine);

    // ---- Image tools ---------------------------------------------------------------------------

    /// <summary>The files of the image, as list-image printed them.</summary>
    public ObservableCollection<string> ImageEntries { get; } = [];

    /// <summary>The folder an image is extracted into.</summary>
    [ObservableProperty]
    public partial string ExtractDir { get; set; } = "/backups/extracted-{date}-{time}";

    [RelayCommand]
    public Task ListImage() => ImageToolAsync(EnterpriseBackup.ListImage(Expand(Image)), lines =>
    {
        ImageEntries.Clear();
        foreach (var line in lines.Where(l => l.Contains("[File]", StringComparison.Ordinal) || l.Contains("[Dir]", StringComparison.Ordinal)))
        {
            ImageEntries.Add(line[(line.LastIndexOf("]:", StringComparison.Ordinal) + 2)..].Trim()); // "[File]: [Size: 255]: backup-my.cnf"
        }
    });

    [RelayCommand]
    public Task ValidateImage() => ImageToolAsync(EnterpriseBackup.Validate(Expand(Image), EncryptPassword), _ => { });

    [RelayCommand]
    public Task ExtractImage() => ImageToolAsync(EnterpriseBackup.Extract(Expand(Image), Expand(ExtractDir), EncryptPassword), _ => { });

    private async Task ImageToolAsync(NativeCommand command, Action<IReadOnlyList<string>> done)
    {
        IsBusy = true;
        try
        {
            done(await RunToolAsync(command).ConfigureAwait(true));
            (Status, StatusIsError) = (Loc.Instance["Meb.ImageDone"], false);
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

    // ---- Command -------------------------------------------------------------------------------

    /// <summary>The options; <paramref name="map"/> expands the placeholders of the image and working folder (a run) or keeps them (the preview).</summary>
    public EnterpriseBackupOptions Options(string folder, Func<string, string> map) => new()
    {
        BackupDir = IsImage ? map(WorkDir.Trim()) : folder,
        Image = IsImage ? map(Image.Trim()) : null,
        Kind = BackupKind.Value,
        IncrementalBase = IncrementalBase.Trim(),
        ApplyLog = ApplyLog && CanApplyLog,
        Compression = Compression.Value,
        CompressionLevel = HasLevel ? (int)Level : null,
        SkipUnusedPages = SkipUnusedPages,
        IncludeTables = IncludeTables.Trim(),
        ExcludeTables = ExcludeTables.Trim(),
        Tts = Tts.Value,
        EncryptPassword = EncryptPassword,
        WithTimestamp = WithTimestamp,
    };

    /// <summary>The preview, and the crontab line of a scheduled profile (placeholders as typed; with timestamps each run has its own folder).</summary>
    protected override NativeCommand? BuildCommand(ConnectionSettings settings)
    {
        var command = EnterpriseBackup.Backup(settings, Options(FilePath.Trim(), f => f));
        CronLine = IsScheduled ? Cron() + " " + NativeTools.Render(command with { Input = null }, Location, windows: false) : string.Empty;
        return command;
    }

    protected override NativeCommand? BuildCommand(ConnectionSettings settings, string file) => EnterpriseBackup.Backup(settings, Options(file, Expand));

    private string Cron()
    {
        var at = TimeOnly.TryParseExact(Time.Trim(), "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : new TimeOnly(2, 30);
        return string.Create(CultureInfo.InvariantCulture, $"{at.Minute} {at.Hour} * * {(IsWeekly ? Day.Value.ToString(CultureInfo.InvariantCulture) : "*")}");
    }

    protected override string? Validate() =>
        base.Validate() ?? (IsImage && Image.Trim().Length == 0 ? Loc.Instance["Meb.NoImage"] : null);

    protected override Task<string?> PickAsync(IFileDialogs dialogs) => dialogs.OpenFolderAsync(Loc.Instance["Meb.Folder"]);

    protected override Task RunBuiltInAsync(string file, Action<double> report, Action<string> log, CancellationToken token) =>
        throw new NotSupportedException(Loc.Instance["Backup.NoBuiltIn"]);

    protected override void CaptureOptions(Dictionary<string, string> state)
    {
        state["kind"] = BackupKind.Value.ToString();
        state["target"] = Target.Value.ToString();
        state["image"] = Image;
        state["work"] = WorkDir;
        state["base"] = IncrementalBase;
        state["applyLog"] = Text(ApplyLog);
        state["timestamp"] = Text(WithTimestamp);
        state["compression"] = Compression.Value.ToString();
        state["level"] = Level.ToString(CultureInfo.InvariantCulture);
        state["skipUnused"] = Text(SkipUnusedPages);
        state["include"] = IncludeTables;
        state["exclude"] = ExcludeTables;
        state["tts"] = Tts.Value.ToString();
        state["schedule"] = Schedule.Value.ToString();
        state["day"] = Day.Value.ToString(CultureInfo.InvariantCulture);
        state["time"] = Time;
        state["extract"] = ExtractDir;
    }

    protected override void RestoreSpecific(IReadOnlyDictionary<string, string> state)
    {
        BackupKind = Pick(Kinds, state, "kind", BackupKind);
        Target = Pick(Targets, state, "target", Target);
        Image = state.GetValueOrDefault("image", Image);
        WorkDir = state.GetValueOrDefault("work", WorkDir);
        IncrementalBase = state.GetValueOrDefault("base", IncrementalBase);
        ApplyLog = Flag(state, "applyLog", ApplyLog);
        WithTimestamp = Flag(state, "timestamp", WithTimestamp);
        Compression = Pick(Compressions, state, "compression", Compression);
        Level = decimal.TryParse(state.GetValueOrDefault("level"), NumberStyles.Number, CultureInfo.InvariantCulture, out var level) ? level : Level;
        SkipUnusedPages = Flag(state, "skipUnused", SkipUnusedPages);
        IncludeTables = state.GetValueOrDefault("include", IncludeTables);
        ExcludeTables = state.GetValueOrDefault("exclude", ExcludeTables);
        Tts = Pick(TtsChoices, state, "tts", Tts);
        Schedule = Pick(Schedules, state, "schedule", Schedule);
        Day = Pick(Days, state, "day", Day);
        Time = state.GetValueOrDefault("time", Time);
        ExtractDir = state.GetValueOrDefault("extract", ExtractDir);
    }
}
