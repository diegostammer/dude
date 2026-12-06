using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Settings;
using Dude.Core.Tasks;
using Dude.Tools.Export;

namespace Dude.App.ViewModels;

/// <summary>A file the user is asked to choose: to save (export) or to open (import).</summary>
public sealed record FileChoice(string Title, bool Save, string SuggestedName, IReadOnlyList<string> Patterns);

/// <summary>
/// The export dialog (a tab): the rows of a table, a query result or a selection written to a file in one of eleven
/// formats, with the format's options. The export runs as a background task with progress and can be cancelled; the
/// choices can be saved as the defaults for next time.
/// </summary>
public sealed partial class ExportViewModel : DudeDocument
{
    public const string KindName = "export";

    /// <summary>Every export, import or comparison is a tab of its own.</summary>
    public override string ObjectKey => Id;

    private readonly AppServices _services;
    private readonly ExportRequest _request;
    private BackgroundTask? _task;

    public ExportViewModel(AppServices services, ExportRequest request)
        : base(KindName, $"{KindName}:{Guid.NewGuid():N}", Loc.Instance.Format("Export.Title", Checked(request).Name))
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        _request = request;
        var saved = File.Exists(SettingsFile) ? ExportSettings.FromJson(File.ReadAllText(SettingsFile)) : null;
        Load(saved ?? new ExportOptions());
        TableName = request.Name;
        SelectionOnly = request.Selection.Count > 0;
        FilePath = Path.Combine(services.Settings.Policy.ExportDirectories.FirstOrDefault() ?? services.Platform.HomeDirectory,
            (request.More.Count > 0 ? "${table}" : SafeName(request.Name)) + ExportSettings.Extension(Format));
    }

    private static ExportRequest Checked(ExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request;
    }

    /// <summary>Where saved export settings live.</summary>
    public string SettingsFile => Path.Combine(_services.Paths.Config, "export.json");

    public string Description => _request.Count is { } count
        ? Loc.Instance.Format("Export.RowsKnown", _request.Name, count)
        : Loc.Instance.Format("Export.Rows", _request.Name);

    public static IReadOnlyList<ExportFormat> Formats { get; } = Enum.GetValues<ExportFormat>();

    public static IReadOnlyList<QuoteMode> QuoteModes { get; } = Enum.GetValues<QuoteMode>();

    public static IReadOnlyList<BinaryFormat> BinaryFormats { get; } = Enum.GetValues<BinaryFormat>();

    public static IReadOnlyList<string> LineEndings { get; } = ["LF", "CRLF"];

    public static IReadOnlyList<string> Encodings => ExportSettings.Encodings;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDelimited), nameof(IsDsv), nameof(IsSql), nameof(IsTextFile), nameof(HasPretty), nameof(HasHeader), nameof(IsExcel))]
    public partial ExportFormat Format { get; set; }

    public bool IsDelimited => Format is ExportFormat.Csv or ExportFormat.Tsv or ExportFormat.Dsv;

    public bool IsDsv => Format == ExportFormat.Dsv;

    public bool IsSql => Format == ExportFormat.SqlInsert;

    public bool IsTextFile => Format != ExportFormat.Xlsx;

    /// <summary>The format is Excel's (its number format applies).</summary>
    public bool IsExcel => Format == ExportFormat.Xlsx;

    /// <summary>Excel's format of numeric cells ("#,##0.00"); empty keeps General.</summary>
    [ObservableProperty]
    public partial string NumberFormat { get; set; } = string.Empty;

    /// <summary>Excel limits the last export went past.</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<ExcelLimit> _limits = new();

    public bool HasPretty => Format is ExportFormat.Json or ExportFormat.Xml;

    public bool HasHeader => Format is ExportFormat.Csv or ExportFormat.Tsv or ExportFormat.Dsv or ExportFormat.Text or ExportFormat.Xlsx;

    [ObservableProperty]
    public partial string FilePath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Delimiter { get; set; } = ",";

    [ObservableProperty]
    public partial QuoteMode Quoting { get; set; }

    [ObservableProperty]
    public partial bool Header { get; set; }

    [ObservableProperty]
    public partial string NullText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LineEnding { get; set; } = "LF";

    [ObservableProperty]
    public partial string EncodingName { get; set; } = "utf-8";

    [ObservableProperty]
    public partial bool ByteOrderMark { get; set; }

    /// <summary>.NET date format for date-time values (empty: ISO 8601).</summary>
    [ObservableProperty]
    public partial string DateFormat { get; set; } = string.Empty;

    [ObservableProperty]
    public partial BinaryFormat Binary { get; set; }

    [ObservableProperty]
    public partial bool Pretty { get; set; }

    [ObservableProperty]
    public partial string RowsPerInsert { get; set; } = "1";

    [ObservableProperty]
    public partial string TableName { get; set; } = string.Empty;

    public bool HasSelection => _request.Selection.Count > 0;

    public string SelectionText => Loc.Instance.Format("Export.SelectionOnly", _request.Selection.Count);

    [ObservableProperty]
    public partial bool SelectionOnly { get; set; }

    /// <summary>Saves these choices as the defaults of the next export.</summary>
    [ObservableProperty]
    public partial bool SaveSettings { get; set; }

    /// <summary>Writes the file into a ZIP archive (the file name plus ".zip").</summary>
    [ObservableProperty]
    public partial bool Zip { get; set; }

    /// <summary>The file name with its ${table}, ${source}, ${date}, ${time} and ${timestamp} variables filled in.</summary>

    private string ExpandedPath(DateTime now, ExportRequest request) => ExportSettings.ExpandVariables(FilePath, new Dictionary<string, string>
    {
        ["table"] = SafeName(request.Name),
        ["source"] = SafeName(request.Source.Name),
        ["date"] = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["time"] = now.ToString("HHmmss", CultureInfo.InvariantCulture),
        ["timestamp"] = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture),
    });

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsRunning { get; private set; }

    public bool IsIdle => !IsRunning;

    /// <summary>0–1 while the row count is known, else null.</summary>
    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    /// <summary>Asks for a file (set by the view: the platform's file chooser).</summary>
    public Func<FileChoice, Task<string?>>? PickFile { get; set; }

    partial void OnFormatChanged(ExportFormat value)
    {
        if (FilePath.Length > 0)
        {
            FilePath = Path.ChangeExtension(FilePath, ExportSettings.Extension(value));
        }
    }

    private static string SafeName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '"' ? '_' : c));

    private void Load(ExportOptions options)
    {
        Format = options.Format;
        Delimiter = options.Delimiter;
        Quoting = options.Quoting;
        Header = options.Header;
        NullText = options.NullText;
        LineEnding = options.LineEnding == "\r\n" ? "CRLF" : "LF";
        EncodingName = options.Encoding.WebName;
        ByteOrderMark = options.ByteOrderMark;
        DateFormat = options.DateTimeFormat ?? string.Empty;
        Binary = options.Binary;
        Pretty = options.Pretty;
        RowsPerInsert = options.RowsPerInsert.ToString(CultureInfo.InvariantCulture);
        NumberFormat = options.NumberFormat ?? string.Empty;
    }

    /// <summary>The options as chosen (null with a message when one is not valid).</summary>
    public ExportOptions? Options()
    {
        if (!int.TryParse(RowsPerInsert, NumberStyles.Integer, CultureInfo.InvariantCulture, out var perInsert) || perInsert < 1)
        {
            Fail(Loc.Instance["Export.BadRowsPerInsert"]);
            return null;
        }

        if (IsDsv && Delimiter.Length == 0)
        {
            Fail(Loc.Instance["Export.NoDelimiter"]);
            return null;
        }

        return new ExportOptions
        {
            Format = Format,
            Delimiter = Delimiter,
            Quoting = Quoting,
            Header = Header,
            NullText = NullText,
            LineEnding = LineEnding == "CRLF" ? "\r\n" : "\n",
            Encoding = ExportSettings.EncodingNamed(EncodingName),
            ByteOrderMark = ByteOrderMark,
            DateTimeFormat = DateFormat.Length == 0 ? null : DateFormat,
            Binary = Binary,
            Pretty = Pretty,
            RowsPerInsert = perInsert,
            NumberFormat = NumberFormat.Trim().Length == 0 ? null : NumberFormat.Trim(),
            ExcelLimitReached = _limits.Enqueue,
            TableName = TableName.Length == 0 || _request.More.Count > 0 ? _request.Name : TableName,
        };
    }

    private void Fail(string message)
    {
        Status = message;
        StatusIsError = true;
    }

    [RelayCommand]
    public async Task BrowseAsync()
    {
        if (PickFile is not null && await PickFile(new FileChoice(Title ?? string.Empty, true, Path.GetFileName(FilePath), ["*" + ExportSettings.Extension(Format)])).ConfigureAwait(true) is { } path)
        {
            FilePath = path;
        }
    }

    /// <summary>Starts the export as a background task.</summary>
    [RelayCommand]
    public void Export()
    {
        if (IsRunning || Options() is not { } options)
        {
            return;
        }

        if (!_services.Allows(Restriction.Export))
        {
            Fail(PolicyGuard.Blocked(Restriction.Export));
            return;
        }

        // Several tables go to one file each: the name must tell them apart.
        List<ExportRequest> requests = [_request, .. _request.More];
        if (requests.Count > 1 && !FilePath.Contains("${table}", StringComparison.Ordinal))
        {
            Fail(Loc.Instance["Export.NeedsTable"]);
            return;
        }

        var now = DateTime.Now;
        var targets = requests.Select(r => ExpandedPath(now, r) + (Zip ? ".zip" : string.Empty)).ToList();
        foreach (var each in targets)
        {
            if (FilePath.Trim().Length == 0 || Path.GetDirectoryName(Path.GetFullPath(each)) is not { } folder || !Directory.Exists(folder))
            {
                Fail(Loc.Instance["Export.BadFile"]);
                return;
            }

            // Exports go only where the administrator allows, and never through a link or onto a device.
            if (_services.Settings.Policy.CheckExport(each) is { } refusal)
            {
                Fail(Loc.Instance.Format("Export.Refused." + refusal, string.Join(", ", _services.Settings.Policy.ExportDirectories)));
                return;
            }
        }

        if (requests.Count > 1)
        {
            ExportMany(requests, targets, options);
            return;
        }

        var target = targets[0];

        if (SaveSettings)
        {
            File.WriteAllText(SettingsFile, ExportSettings.ToJson(options));
        }

        var path = Path.GetFullPath(target);
        var zip = Zip;
        var selection = SelectionOnly && HasSelection ? _request.Selection : null;
        var total = selection?.Count ?? _request.Count;
        IsRunning = true;
        _cancelled = false;
        Progress = 0;
        StatusIsError = false;
        Status = Loc.Instance["Export.Running"];
        var dialect = _services.Drivers.Get(_request.Source.DriverId).Dialect;
        _task = _services.Tasks.Run(Loc.Instance.Format("Export.Task", _request.Name), async (progress, cancellationToken) =>
        {
            await using var file = File.Create(path);
            var rows = Counted(selection is null ? _request.Rows(cancellationToken) : selection.ToAsyncEnumerable(), total, progress, cancellationToken);
            long count;
            if (zip)
            {
                await using var archive = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Create);
                await using var entry = await archive.CreateEntry(Path.GetFileNameWithoutExtension(path)).OpenAsync(cancellationToken).ConfigureAwait(false);
                count = await RowExporter.WriteAsync(entry, _request.Columns, rows, options, dialect, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                count = await RowExporter.WriteAsync(file, _request.Columns, rows, options, dialect, cancellationToken).ConfigureAwait(false);
            }

            Dispatcher.UIThread.Post(() => Finish(Loc.Instance.Format("Export.Done", count, path) + Limits(), false));
        });
        _ = WatchAsync(_task, path);
    }

    /// <summary>The Excel limits the export went past, as sentences after its result (empty when none).</summary>
    private string Limits()
    {
        var text = string.Concat(_limits.Distinct().Select(l => " " + Loc.Instance["Export.ExcelLimit." + l]));
        _limits.Clear();
        return text;
    }

    /// <summary>Writes each table to its own file, one after the other, in one background task.</summary>
    private void ExportMany(List<ExportRequest> requests, List<string> targets, ExportOptions options)
    {
        var zip = Zip;
        var paths = targets.Select(Path.GetFullPath).ToList();
        IsRunning = true;
        _cancelled = false;
        Progress = 0;
        StatusIsError = false;
        Status = Loc.Instance["Export.Running"];
        var current = paths[0];
        _task = _services.Tasks.Run(Loc.Instance.Format("Export.Task", string.Join(", ", requests.Select(r => r.Name))), async (progress, cancellationToken) =>
        {
            long count = 0;
            for (var i = 0; i < requests.Count; i++)
            {
                var request = requests[i];
                current = paths[i];
                var dialect = _services.Drivers.Get(request.Source.DriverId).Dialect;
                var tableOptions = options with { TableName = request.Name };
                await using var file = File.Create(current);
                if (zip)
                {
                    await using var archive = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Create);
                    await using var entry = await archive.CreateEntry(Path.GetFileNameWithoutExtension(current)).OpenAsync(cancellationToken).ConfigureAwait(false);
                    count += await RowExporter.WriteAsync(entry, request.Columns, request.Rows(cancellationToken), tableOptions, dialect, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    count += await RowExporter.WriteAsync(file, request.Columns, request.Rows(cancellationToken), tableOptions, dialect, cancellationToken).ConfigureAwait(false);
                }

                var done = (double)(i + 1) / requests.Count;
                progress.Report(done);
                Dispatcher.UIThread.Post(() => Progress = done);
            }

            Dispatcher.UIThread.Post(() => Finish(Loc.Instance.Format("Export.DoneMany", count, requests.Count, Path.GetDirectoryName(paths[0])), false));
        });
        _ = WatchAsync(_task, current);
    }

    /// <summary>Counts rows as they are written and reports progress (when the total is known) to the task and the dialog.</summary>
    private async IAsyncEnumerable<object?[]> Counted(IAsyncEnumerable<object?[]> rows, long? total, IProgress<double> progress, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long count = 0;
        await foreach (var row in rows.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return row;
            count++;
            if (total is > 0 && count % 100 == 0)
            {
                var done = Math.Min(1, (double)count / total.Value);
                progress.Report(done);
                Dispatcher.UIThread.Post(() => Progress = done);
            }
        }
    }

    private async Task WatchAsync(BackgroundTask task, string path)
    {
        await task.Completion.ConfigureAwait(true);
        switch (task.State)
        {
            case BackgroundTaskState.Cancelled:
            case BackgroundTaskState.Failed when _cancelled:
                Finish(Loc.Instance["Export.Cancelled"], true);
                TryDelete(path);
                break;
            case BackgroundTaskState.Failed:
                Finish(task.Error!, true); // a failed task always has its error
                break;
        }
    }

    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Deleting a file this process just closed fails only on file systems that lock files, which the test machines do not.")]
    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // A partial file that cannot be removed stays; the message says the export was cancelled.
        }
    }

    private void Finish(string message, bool error)
    {
        IsRunning = false;
        Progress = error ? 0 : 1;
        Status = message;
        StatusIsError = error;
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

/// <summary>Reads every row of a query on a connection of its own (an export runs while the editor stays usable).</summary>
public static class TableRows
{
    /// <param name="ordinals">The columns to keep, by ordinal (null keeps all).</param>
    public static async IAsyncEnumerable<object?[]> ReadAsync(AppServices services, Core.Connections.DataSource source, string sql, IReadOnlyList<int>? ordinals, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        await using var connection = await services.Connections.OpenAsync(source, services.DataSources, cancellationToken: cancellationToken).ConfigureAwait(false);
        await foreach (var e in connection.Session.ExecuteAsync(sql, new Sdk.Sessions.ExecutionOptions(), cancellationToken).ConfigureAwait(false))
        {
            switch (e)
            {
                case Sdk.Sessions.RowsChunk chunk:
                    foreach (var row in chunk.Rows)
                    {
                        yield return ordinals is null ? row : [.. ordinals.Select(i => row[i])];
                    }

                    break;
                case Sdk.Sessions.RequestCompleted { Error: { } failed }:
                    throw new InvalidOperationException(failed.Text);
            }
        }
    }
}
