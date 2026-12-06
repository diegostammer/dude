using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Core.Tasks;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;
using Dude.Tools.Import;

namespace Dude.App.ViewModels;

/// <summary>A column of the file and where it goes: a target column (and its type when the table is created), or nowhere.</summary>
public sealed partial class ImportColumn(string source, string target, string typeName) : ObservableObject
{
    public string Source => source;

    [ObservableProperty]
    public partial bool Include { get; set; } = true;

    [ObservableProperty]
    public partial string Target { get; set; } = target;

    [ObservableProperty]
    public partial string TypeName { get; set; } = typeName;

    /// <summary>The created column takes NULLs (inferred from the data: some value is missing).</summary>
    [ObservableProperty]
    public partial bool AllowNull { get; set; } = true;

    /// <summary>The created column is part of the primary key.</summary>
    [ObservableProperty]
    public partial bool IsKey { get; set; }

    /// <summary>SQL Server cannot index nvarchar(max): a key column takes the longest text a key holds.</summary>
    partial void OnIsKeyChanged(bool value)
    {
        if (value && string.Equals(TypeName.Trim(), "nvarchar(max)", StringComparison.OrdinalIgnoreCase))
        {
            TypeName = "nvarchar(450)";
        }
    }

    public string AllowNullLabel => Loc.Instance.Format("Import.AllowNullColumn", source);

    public string KeyLabel => Loc.Instance.Format("Import.KeyColumn", source);

    public string IncludeLabel => Loc.Instance.Format("Import.IncludeColumn", source);

    public string TargetLabel => Loc.Instance.Format("Import.TargetColumn", source);

    public string TypeLabel => Loc.Instance.Format("Import.TypeColumn", source);
}

/// <summary>
/// The import wizard (a tab): a CSV, JSON or Excel file read and previewed, its columns mapped to a table (existing
/// or created from the inferred types), loaded in batches as a background task with an error report.
/// </summary>
public sealed partial class ImportViewModel : DudeDocument
{
    public const string KindName = "import";

    /// <summary>Every export, import or comparison is a tab of its own.</summary>
    public override string ObjectKey => Id;

    public const int PreviewRowCount = 50;

    private readonly AppServices _services;
    private TabularData? _data;
    private BackgroundTask? _task;

    public ImportViewModel(AppServices services, DataSource source, string? schema, string? table)
        : base(KindName, $"{KindName}:{Guid.NewGuid():N}", Loc.Instance["Import.Title"])
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(source);
        _services = services;
        DataSource = source;
        TableName = table is null ? schema is null ? string.Empty : schema + "." : schema is null ? table : $"{schema}.{table}";
        CreateTable = table is null;
    }

    public DataSource DataSource { get; }

    public static IReadOnlyList<ImportMode> Modes { get; } = Enum.GetValues<ImportMode>();

    [ObservableProperty]
    public partial string FilePath { get; set; } = string.Empty;

    /// <summary>The field delimiter of CSV files (empty: detect it).</summary>
    [ObservableProperty]
    public partial string Delimiter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool Header { get; set; } = true;

    public ObservableCollection<string> Sheets { get; } = [];

    [ObservableProperty]
    public partial string? Sheet { get; set; }

    public bool HasSheets => Sheets.Count > 0;

    /// <summary>"schema.table" to load into.</summary>
    [ObservableProperty]
    public partial string TableName { get; set; }

    /// <summary>Create the table from the file's columns and their inferred types.</summary>
    [ObservableProperty]
    public partial bool CreateTable { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsKey))]
    public partial ImportMode Mode { get; set; }

    public bool NeedsKey => Mode is ImportMode.Upsert or ImportMode.SkipDuplicates;

    /// <summary>Key columns for Upsert and Skip duplicates, comma-separated.</summary>
    [ObservableProperty]
    public partial string KeyColumns { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool DisableTriggers { get; set; }

    /// <summary>The target's engine can switch its triggers off for the load (MySQL cannot).</summary>
    public bool CanDisableTriggers => ImportPlan.CanDisableTriggers(Dialect);

    private Sdk.Dialects.SqlDialect Dialect => _services.Drivers.Get(DataSource.DriverId).Dialect;

    [ObservableProperty]
    public partial bool StopOnError { get; set; } = true;

    public ObservableCollection<ImportColumn> Mapping { get; } = [];

    /// <summary>The first rows of the file, for the preview grid.</summary>
    public IReadOnlyList<object?[]> PreviewRows => _data?.Rows.Take(PreviewRowCount).ToList() ?? [];

    public IReadOnlyList<string> PreviewColumns => _data?.Columns ?? [];

    public bool IsLoaded => _data is not null;

    public string? FileSummary => _data is null ? null : Loc.Instance.Format("Import.FileSummary", _data.Rows.Count, _data.Columns.Count);

    /// <summary>Raised after a file was read (the view rebuilds the preview grid).</summary>
    public event EventHandler? PreviewChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsRunning { get; private set; }

    public bool IsIdle => !IsRunning;

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    /// <summary>Rows that failed, as "row n: message".</summary>
    public ObservableCollection<string> Errors { get; } = [];

    public Func<FileChoice, Task<string?>>? PickFile { get; set; }

    /// <summary>Reads the clipboard's text.</summary>
    public Func<Task<string?>>? ReadClipboard { get; set; }

    /// <summary>
    /// Reads the clipboard's text instead of a file: JSON, a Markdown table, or delimited text (cells copied from a
    /// spreadsheet are tab-separated).
    /// </summary>
    [RelayCommand]
    public async Task PasteAsync()
    {
        StatusIsError = false;
        Status = null;
        if (ReadClipboard is null || await ReadClipboard().ConfigureAwait(true) is not { Length: > 0 } text)
        {
            Fail(Loc.Instance["Import.ClipboardEmpty"]);
            return;
        }

        FilePath = string.Empty;
        Sheets.Clear();
        try
        {
            _data = TabularReaders.ReadPasted(text, Header);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or FormatException)
        {
            _data = null;
            Fail(Loc.Instance.Format("Import.CannotRead", e.Message));
        }

        Loaded();
    }

    private void Fail(string message)
    {
        Status = message;
        StatusIsError = true;
    }

    [RelayCommand]
    public async Task BrowseAsync()
    {
        if (PickFile is not null && await PickFile(new FileChoice(Title ?? string.Empty, false, string.Empty, ["*.csv", "*.tsv", "*.txt", "*.json", "*.md", "*.xlsx", "*.sql", "*" + Dude.Tools.Export.TableDataFile.Extension, "*.zip"])).ConfigureAwait(true) is { } path)
        {
            FilePath = path;
            await LoadAsync().ConfigureAwait(true);
        }
    }

    private bool IsExcel => FilePath.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase);

    /// <summary>The text of a file, or of the first file of a .zip archive; with the name whose extension says the format.</summary>
    private static async Task<(string Name, string Text)> ReadTextAsync(string path)
    {
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return (path, await File.ReadAllTextAsync(path).ConfigureAwait(true));
        }

        using var archive = await System.IO.Compression.ZipFile.OpenReadAsync(path).ConfigureAwait(true);
        var entry = archive.Entries.FirstOrDefault(e => e.Name.Length > 0) ?? throw new InvalidOperationException(Loc.Instance["Import.EmptyArchive"]);
        await using var stream = await entry.OpenAsync().ConfigureAwait(true);
        using var reader = new StreamReader(stream);
        return (entry.Name, await reader.ReadToEndAsync().ConfigureAwait(true));
    }

    /// <summary>
    /// Reads the file: CSV (delimiter detected unless given), JSON (an array of objects), an Excel sheet, INSERT statements,
    /// DUDE table data, or a .zip archive holding one of these (its first such file).
    /// </summary>
    [RelayCommand]
    public async Task LoadAsync()
    {
        StatusIsError = false;
        Status = null;
        try
        {
            if (IsExcel)
            {
                await using (var sheets = File.OpenRead(FilePath))
                {
                    var names = TabularReaders.XlsxSheets(sheets);
                    if (!Sheets.SequenceEqual(names))
                    {
                        Sheets.Clear();
                        foreach (var name in names)
                        {
                            Sheets.Add(name);
                        }

                        Sheet = names.FirstOrDefault();
                    }
                }

                await using var stream = File.OpenRead(FilePath);
                _data = TabularReaders.ReadXlsx(stream, Sheet, Header);
            }
            else
            {
                Sheets.Clear();
                var (name, text) = await ReadTextAsync(FilePath).ConfigureAwait(true);
                _data = Path.GetExtension(name).ToLowerInvariant() switch
                {
                    ".json" => TabularReaders.ReadJson(text),
                    ".md" or ".markdown" => TabularReaders.ReadMarkdown(text),
                    ".sql" => SqlInsertReader.Read(text, Dialect.BackslashEscapes),
                    Dude.Tools.Export.TableDataFile.Extension => Dude.Tools.Export.TableDataFile.Read(text),
                    _ => TabularReaders.ReadCsv(text, new CsvReadOptions { Delimiter = Delimiter.Length == 0 ? null : Delimiter == "\\t" ? '\t' : Delimiter[0], Header = Header }),
                };
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or FormatException or InvalidOperationException or System.Text.Json.JsonException or NotSupportedException)
        {
            _data = null;
            Fail(Loc.Instance.Format("Import.CannotRead", e.Message));
        }

        Loaded();
    }

    private void Loaded()
    {
        OnPropertyChanged(nameof(HasSheets));
        BuildMapping();
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(FileSummary));
        OnPropertyChanged(nameof(PreviewRows));
        PreviewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void BuildMapping()
    {
        Mapping.Clear();
        if (_data is null)
        {
            return;
        }

        var types = TypeInference.Infer(_data);
        var nulls = TypeInference.HasNulls(_data);
        for (var i = 0; i < _data.Columns.Count; i++)
        {
            Mapping.Add(new ImportColumn(_data.Columns[i], _data.Columns[i], TypeInference.TypeName(types[i], Dialect)) { AllowNull = nulls[i] });
        }
    }

    /// <summary>"schema.table" or "table" as a table reference; null when a part is missing.</summary>
    internal static TableRef? TargetOf(string name)
    {
        var parts = name.Trim().Split('.', 2, StringSplitOptions.TrimEntries);
        if (Array.Exists(parts, p => p.Length == 0))
        {
            return null;
        }

        return parts.Length == 1 ? new TableRef(null, parts[0]) : new TableRef(parts[0], parts[1]);
    }

    /// <summary>Starts the import as a background task.</summary>
    [RelayCommand]
    public async Task ImportAsync()
    {
        if (IsRunning)
        {
            return;
        }

        if (_services.Refusal(Restriction.Import, DataSource) is { } refusal)
        {
            Fail(refusal);
            return;
        }

        // Started while the file is still being read (a large one): the import takes it once it is read.
        await (LoadCommand.ExecutionTask ?? Task.CompletedTask).ConfigureAwait(true);
        if (_data is not { } data)
        {
            Fail(Loc.Instance["Import.NoFile"]);
            return;
        }

        if (TargetOf(TableName) is not { } target)
        {
            Fail(Loc.Instance["Import.NoTable"]);
            return;
        }

        var columns = Mapping.Where(m => m.Include && m.Target.Trim().Length > 0).ToList();
        if (columns.Count == 0)
        {
            Fail(Loc.Instance["Import.NoColumns"]);
            return;
        }

        var keys = KeyColumns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (NeedsKey && keys.Length == 0)
        {
            Fail(Loc.Instance["Import.NoKey"]);
            return;
        }

        var dialect = Dialect;
        var plan = new ImportPlan
        {
            Target = target,
            Columns = [.. columns.Select(c => new ColumnMapping(c.Source, c.Target.Trim()))],
            Mode = Mode,
            KeyColumns = keys,
            StopOnError = StopOnError,
            SingleTransaction = StopOnError,
            CreateTableSql = CreateTable
                ? TypeInference.CreateTable(target, [.. columns.Select(c => c.Target.Trim())], [.. columns.Select(c => c.TypeName.Trim())], dialect,
                    [.. columns.Select(c => !c.AllowNull || c.IsKey)], [.. columns.Where(c => c.IsKey).Select(c => c.Target.Trim())])
                : null,
        };
        if (DisableTriggers && CanDisableTriggers)
        {
            plan = plan.WithoutTriggers(dialect);
        }

        Errors.Clear();
        _cancelled = false;
        IsRunning = true;
        Progress = 0;
        StatusIsError = false;
        Status = Loc.Instance["Import.Running"];
        ImportResult? result = null;
        _task = _services.Tasks.Run(Loc.Instance.Format("Import.Task", target.ToSql(dialect)), async (progress, cancellationToken) =>
        {
            await using var connection = await _services.Connections.OpenAsync(DataSource, _services.DataSources, cancellationToken: cancellationToken).ConfigureAwait(false);
            var rows = new Progress<long>(done =>
            {
                progress.Report((double)done / Math.Max(1, data.Rows.Count));
                Dispatcher.UIThread.Post(() => Progress = (double)done / Math.Max(1, data.Rows.Count));
            });
            result = await ImportRunner.RunAsync(connection.Session, dialect, data, plan, rows, cancellationToken).ConfigureAwait(false);
        });
        await _task.Completion.ConfigureAwait(true);
        IsRunning = false;
        switch (_task.State)
        {
            case BackgroundTaskState.Completed:
                foreach (var error in result!.Errors)
                {
                    Errors.Add(Loc.Instance.Format("Import.RowError", error.Row, error.Message));
                }

                Progress = 1;
                Status = Loc.Instance.Format(result.Completed ? "Import.Done" : "Import.Stopped", result.Imported, result.Failed, result.Elapsed.TotalSeconds);
                StatusIsError = !result.Completed || result.Failed > 0;
                CreateTable = CreateTable && !result.Completed;
                break;
            case BackgroundTaskState.Cancelled:
            case BackgroundTaskState.Failed when _cancelled:
                Fail(Loc.Instance["Import.Cancelled"]);
                break;
            default:
                Fail(_task.Error!); // a failed task always has its error
                break;
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        _cancelled = true;
        _task?.Cancel();
    }

    /// <summary>Set by Cancel: a driver may report the stop as an error of its own.</summary>
    private bool _cancelled;
}
