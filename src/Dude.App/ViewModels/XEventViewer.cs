using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>How a viewer filter compares a field.</summary>
public enum XeOperator
{
    Equals,
    NotEquals,
    Contains,
    NotContains,
    Greater,
    Less,
}

/// <summary>How grouped events are summed up.</summary>
public enum XeAggregate
{
    Count,
    Sum,
    Average,
    Min,
    Max,
}

/// <summary>A filter of the viewer: a field compared to a value.</summary>
public sealed record XeFilter(string Column, XeOperator Operator, string Value)
{
    public override string ToString() => $"{Column} {Loc.Instance["XEvents.Op." + Operator]} {Value}";

    public bool Matches(XeEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var field = e[Column];
        var numbers = double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) & double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var b);
        return Operator switch
        {
            XeOperator.Equals => string.Equals(field, Value, StringComparison.OrdinalIgnoreCase),
            XeOperator.NotEquals => !string.Equals(field, Value, StringComparison.OrdinalIgnoreCase),
            XeOperator.Contains => field.Contains(Value, StringComparison.OrdinalIgnoreCase),
            XeOperator.NotContains => !field.Contains(Value, StringComparison.OrdinalIgnoreCase),
            XeOperator.Greater => numbers ? a > b : string.CompareOrdinal(field, Value) > 0,
            _ => numbers ? a < b : string.CompareOrdinal(field, Value) < 0,
        };
    }
}

/// <summary>
/// The events of a session as they come (its ring buffer read every second), or of .xel files on the server: columns
/// chosen and merged, filters, grouping with aggregation, bookmarks, find, the plan of an event, export to CSV or to a
/// table; for a Profiler trace also the batches replayed and the performance counters at the time of each event.
/// </summary>
public sealed partial class XEventViewerViewModel : SqlServerToolDocument
{
    public const string KindName = "xevent-viewer";

    /// <summary>The columns shown at first when the events have them.</summary>
    private static readonly string[] Usual = ["batch_text", "statement", "duration", "client_app_name", "database_name", "session_id"];

    private readonly DispatcherTimer _timer;
    private readonly List<XeEvent> _events = [];
    private readonly HashSet<XeEvent> _bookmarks = [];
    private readonly Dictionary<string, string[]> _merged = new(StringComparer.Ordinal);
    private readonly List<(DateTimeOffset At, IReadOnlyDictionary<string, double> Rates)> _samples = [];
    private List<XeEvent> _shown = [];
    private long _lastSequence;
    private string? _lastFile;
    private long? _lastOffset;
    private IReadOnlyDictionary<string, (long Value, bool Cumulative)>? _counters;
    private DateTimeOffset _countersAt;
    private bool _isShown;
    private readonly string _title;

    public XEventViewerViewModel(AppServices services, DataSource source, string? session, string? filePattern, bool trace)
        : base(services, source, KindName, $"{KindName}:{Guid.NewGuid():N}", "XEvents.Title")
    {
        SessionName = session;
        FilePattern = filePattern;
        IsTrace = trace;
        _title = filePattern is null ? Loc.Instance.Format(trace ? "XEvents.TraceTitle" : "XEvents.ViewerTitle", session) : Loc.Instance.Format("XEvents.FileTitle", filePattern);
        Title = _title;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        Watching = IsLive;
    }

    public string? SessionName { get; }

    protected override string? TitleFor(DataSource source) => _title;

    public string? FilePattern { get; }

    /// <summary>Reads a session's ring buffer (else .xel files).</summary>
    public bool IsLive => FilePattern is null;

    /// <summary>A Profiler trace: its session goes when it stops.</summary>
    public bool IsTrace { get; }

    /// <summary>Reads new events every second while the tab is shown.</summary>
    [ObservableProperty]
    public partial bool Watching { get; set; }

    partial void OnWatchingChanged(bool value) => _timer.IsEnabled = value && _isShown;

    public void Shown(bool shown)
    {
        _isShown = shown;
        _timer.IsEnabled = Watching && shown;
    }

    internal void Tick()
    {
        if (!IsBusy)
        {
            _ = RefreshAsync();
        }
    }

    protected override async Task LoadAsync()
    {
        var count = _events.Count;
        if (IsLive)
        {
            var xml = (await QueryAsync(ExtendedEvents.RingBufferQuery(SessionName!)).ConfigureAwait(true)).Select(r => TSql.Text(r[0])).FirstOrDefault();
            foreach (var e in ExtendedEvents.Parse(xml).Where(e => e.Sequence > _lastSequence).OrderBy(e => e.Sequence))
            {
                _events.Add(e);
                _lastSequence = e.Sequence;
            }

            await SampleCountersAsync().ConfigureAwait(true);
        }
        else
        {
            foreach (var row in await QueryAsync(ExtendedEvents.FileQuery(FilePattern!, _lastFile, _lastOffset)).ConfigureAwait(true))
            {
                _events.AddRange(ExtendedEvents.Parse(TSql.Text(row[0])));
                (_lastFile, _lastOffset) = (TSql.Text(row[1]), TSql.Number(row[2]));
            }
        }

        if (_events.Count != count || Table == TextTable.Empty)
        {
            AddColumns(_events.Skip(count));
            Show();
        }

        Status = Loc.Instance.Format("XEvents.EventCount", _events.Count);
    }

    private async Task SampleCountersAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var sample = ExtendedEvents.Sample(await QueryAsync(ExtendedEvents.CountersQuery).ConfigureAwait(true));
        if (_counters is { } before)
        {
            _samples.Add((now, ExtendedEvents.Rates(before, sample, now - _countersAt)));
            CountersTable = new TextTable([Loc.Instance["XEvents.Time"], .. ExtendedEvents.Counters],
                [.. _samples.Select(s => (string[])[Time(s.At), .. ExtendedEvents.Counters.Select(c => s.Rates.TryGetValue(c, out var v) ? v.ToString("#,0.##", CultureInfo.CurrentCulture) : string.Empty)])]);
        }

        (_counters, _countersAt) = (sample, now);
    }

    private static string Time(DateTimeOffset t) => t.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    // Columns: the fields the events have, ticked to show, and columns merged from two.

    public ObservableCollection<RoleChoice> Columns { get; } = [];

    /// <summary>Every column name, for filters, grouping and merging.</summary>
    public ObservableCollection<string> ColumnNames { get; } = [ExtendedEvents.NameColumn, ExtendedEvents.TimestampColumn];

    private void AddColumns(IEnumerable<XeEvent> events)
    {
        foreach (var field in events.SelectMany(e => e.Fields.Keys).Where(f => f != "event_sequence").Distinct().Where(f => !ColumnNames.Contains(f)).Order(StringComparer.Ordinal))
        {
            AddColumn(field, Usual.Contains(field));
        }
    }

    private void AddColumn(string name, bool shown)
    {
        var choice = new RoleChoice(name, shown);
        choice.PropertyChanged += (_, _) => Show();
        Columns.Add(choice);
        ColumnNames.Add(name);
    }

    [ObservableProperty]
    public partial string? MergeFirst { get; set; }

    [ObservableProperty]
    public partial string? MergeSecond { get; set; }

    [ObservableProperty]
    public partial string MergeName { get; set; } = string.Empty;

    /// <summary>A column showing two others together (as SSMS merges, for example, batch_text and statement).</summary>
    [RelayCommand]
    public void MergeColumns()
    {
        var name = MergeName.Trim();
        if (MergeFirst is { } first && MergeSecond is { } second && name.Length > 0 && !ColumnNames.Contains(name))
        {
            _merged[name] = [first, second];
            AddColumn(name, true);
            MergeName = string.Empty;
            Show();
        }
    }

    private string Value(XeEvent e, string column) =>
        _merged.TryGetValue(column, out var parts) ? string.Join(" ", parts.Select(p => e[p]).Where(v => v.Length > 0)) : e[column];

    // Filters.

    public static IReadOnlyList<Choice<XeOperator>> Operators { get; } = [.. Enum.GetValues<XeOperator>().Select(o => new Choice<XeOperator>(o, Loc.Instance["XEvents.Op." + o]))];

    public ObservableCollection<XeFilter> Filters { get; } = [];

    [ObservableProperty]
    public partial string? FilterColumn { get; set; }

    [ObservableProperty]
    public partial Choice<XeOperator> FilterOperator { get; set; } = Operators[0];

    [ObservableProperty]
    public partial string FilterValue { get; set; } = string.Empty;

    [RelayCommand]
    public void AddFilter()
    {
        if (FilterColumn is { } column)
        {
            Filters.Add(new XeFilter(column, FilterOperator.Value, FilterValue));
            Show();
        }
    }

    [RelayCommand]
    public void ClearFilters()
    {
        Filters.Clear();
        Show();
    }

    // Grouping and aggregation.

    public static IReadOnlyList<Choice<XeAggregate>> Aggregates { get; } = [.. Enum.GetValues<XeAggregate>().Select(a => new Choice<XeAggregate>(a, Loc.Instance["XEvents.Agg." + a]))];

    /// <summary>The column events are grouped by; null shows the events.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGrouped))]
    public partial string? GroupBy { get; set; }

    public bool IsGrouped => GroupBy is not null;

    [ObservableProperty]
    public partial Choice<XeAggregate> Aggregate { get; set; } = Aggregates[0];

    [ObservableProperty]
    public partial string? AggregateColumn { get; set; }

    partial void OnGroupByChanged(string? value) => Show();

    partial void OnAggregateChanged(Choice<XeAggregate> value) => Show();

    partial void OnAggregateColumnChanged(string? value) => Show();

    [RelayCommand]
    public void Ungroup() => GroupBy = null;

    // The table.

    [ObservableProperty]
    public partial TextTable Table { get; set; } = TextTable.Empty;

    [ObservableProperty]
    public partial int SelectedIndex { get; set; } = -1;

    /// <summary>The selected event (none while grouped).</summary>
    public XeEvent? SelectedEvent => !IsGrouped && SelectedIndex >= 0 && SelectedIndex < _shown.Count ? _shown[SelectedIndex] : null;

    public bool HasPlan => SelectedEvent?["showplan_xml"] is { Length: > 0 };

    [ObservableProperty]
    public partial TextTable Details { get; set; } = TextTable.Empty;

    [ObservableProperty]
    public partial TextTable CountersTable { get; set; } = TextTable.Empty;

    /// <summary>The counters sample nearest the selected event.</summary>
    [ObservableProperty]
    public partial int SelectedSample { get; set; } = -1;

    partial void OnSelectedIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SelectedEvent));
        OnPropertyChanged(nameof(HasPlan));
        Details = SelectedEvent is { } e
            ? new TextTable([Loc.Instance["XEvents.Field"], Loc.Instance["XEvents.FilterValue"]],
                [[ExtendedEvents.NameColumn, e.Name], [ExtendedEvents.TimestampColumn, e[ExtendedEvents.TimestampColumn]], .. e.Fields.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => (string[])[f.Key, f.Value])])
            : TextTable.Empty;
        SelectedSample = SelectedEvent is { } selected && _samples.Count > 0
            ? _samples.IndexOf(_samples.MinBy(s => Math.Abs((s.At - selected.Timestamp).TotalMilliseconds)))
            : -1;
    }

    private List<string> ShownColumns() => [ExtendedEvents.NameColumn, ExtendedEvents.TimestampColumn, .. Columns.Where(c => c.IsChecked).Select(c => c.Name)];

    private void Show()
    {
        var selected = SelectedEvent;
        _shown = [.. _events.Where(e => Filters.All(f => f.Matches(e)))];
        if (GroupBy is { } group)
        {
            Table = new TextTable([group, Loc.Instance["XEvents.Count"], $"{Aggregate.Label} {AggregateColumn}".Trim()],
                [.. _shown.GroupBy(e => Value(e, group)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => (string[])[g.Key, g.Count().ToString(CultureInfo.CurrentCulture), Summary(g)])]);
            SelectedIndex = -1;
            return;
        }

        var columns = ShownColumns();
        Table = new TextTable(["★", .. columns], [.. _shown.Select(e => (string[])[_bookmarks.Contains(e) ? "★" : string.Empty, .. columns.Select(c => Value(e, c))])]);
        SelectedIndex = selected is null ? -1 : _shown.IndexOf(selected);
    }

    private string Summary(IEnumerable<XeEvent> events)
    {
        var values = AggregateColumn is { } column
            ? events.Select(e => double.TryParse(Value(e, column), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : (double?)null).OfType<double>().ToList()
            : [];
        double? result = Aggregate.Value switch
        {
            XeAggregate.Count => events.Count(),
            _ when values.Count == 0 => null,
            XeAggregate.Sum => values.Sum(),
            XeAggregate.Average => values.Average(),
            XeAggregate.Min => values.Min(),
            _ => values.Max(),
        };
        return result?.ToString("#,0.##", CultureInfo.CurrentCulture) ?? string.Empty;
    }

    // Bookmarks and find.

    [RelayCommand]
    public void ToggleBookmark()
    {
        if (SelectedEvent is { } e)
        {
            if (!_bookmarks.Remove(e))
            {
                _bookmarks.Add(e);
            }

            Show();
        }
    }

    [RelayCommand]
    public void NextBookmark() => Go(1, _bookmarks.Contains);

    [RelayCommand]
    public void PreviousBookmark() => Go(-1, _bookmarks.Contains);

    [ObservableProperty]
    public partial string FindText { get; set; } = string.Empty;

    /// <summary>Selects the next event (after the selected one, round to the first) whose shown columns hold the text.</summary>
    [RelayCommand]
    public void FindNext()
    {
        var text = FindText.Trim();
        var columns = ShownColumns();
        if (text.Length > 0 && !Go(1, e => columns.Any(c => Value(e, c).Contains(text, StringComparison.OrdinalIgnoreCase))))
        {
            Status = Loc.Instance.Format("XEvents.NotFound", text);
        }
    }

    private bool Go(int step, Func<XeEvent, bool> wanted)
    {
        for (var i = 1; i <= _shown.Count; i++)
        {
            var index = (((SelectedIndex + (step * i)) % _shown.Count) + _shown.Count) % _shown.Count;
            if (wanted(_shown[index]))
            {
                SelectedIndex = index;
                return true;
            }
        }

        return false;
    }

    // Acting on the events.

    [RelayCommand]
    public void ShowPlan()
    {
        if (HasPlan)
        {
            var e = SelectedEvent!;
            _ = TryAsync(() =>
            {
                OpenDocument?.Invoke(new SqlPlanViewModel(Loc.Instance.Format("XEvents.PlanTitle", e.Name, e[ExtendedEvents.TimestampColumn]), e["showplan_xml"]));
                return Task.CompletedTask;
            });
        }
    }

    [RelayCommand]
    public void ClearEvents()
    {
        _events.Clear();
        _bookmarks.Clear();
        Show();
        Status = Loc.Instance.Format("XEvents.EventCount", 0);
    }

    private (List<string> Columns, List<string[]> Rows) Shown()
    {
        var columns = ShownColumns();
        return (columns, [.. _shown.Select(e => columns.Select(c => Value(e, c)).ToArray())]);
    }

    /// <summary>The events shown, as CSV.</summary>
    [RelayCommand]
    public async Task ExportCsv()
    {
        if (SaveFile is { } save && await save(Loc.Instance["XEvents.Export"], "events.csv").ConfigureAwait(true) is { } path)
        {
            var (columns, rows) = Shown();
            static string Cell(string v) => v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : v;
            static void Line(StringBuilder csv, IEnumerable<string> cells) => csv.AppendJoin(',', cells.Select(Cell)).Append('\n'); // one delegate site for header and rows
            var csv = new StringBuilder();
            Line(csv, columns);
            foreach (var row in rows)
            {
                Line(csv, row);
            }

            await TryAsync(() => File.WriteAllTextAsync(path, csv.ToString()), Loc.Instance.Format("XEvents.Exported", rows.Count, path)).ConfigureAwait(true);
        }
    }

    /// <summary>The events shown, saved to a new table.</summary>
    [RelayCommand]
    public async Task SaveToTable()
    {
        if (AskText is { } ask && await ask(Loc.Instance["XEvents.TablePrompt"], "tempdb.dbo.dude_trace").ConfigureAwait(true) is { Length: > 0 } table)
        {
            var (columns, rows) = Shown();
            await TryAsync(async () =>
            {
                foreach (var statement in ExtendedEvents.SaveToTable(table, columns, rows))
                {
                    await QueryAsync(statement).ConfigureAwait(true);
                }
            }, Loc.Instance.Format("XEvents.Saved", rows.Count, table)).ConfigureAwait(true);
        }
    }

    /// <summary>Runs the shown events' batches again, in order, in a database.</summary>
    [RelayCommand]
    public async Task Replay()
    {
        if (AskText is { } ask && await ask(Loc.Instance["XEvents.ReplayPrompt"], Source.Database ?? "master").ConfigureAwait(true) is { Length: > 0 } database)
        {
            var batches = ExtendedEvents.Replayable(_shown);
            var failed = 0;
            await TryAsync(async () =>
            {
                foreach (var batch in batches)
                {
                    try
                    {
                        await QueryAsync($"USE {TSql.Name(database)};\n{batch}").ConfigureAwait(true);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        failed++;
                    }
                }
            }).ConfigureAwait(true);
            Status = Loc.Instance.Format("XEvents.Replayed", batches.Count, failed);
            StatusIsError = false;
        }
    }

    /// <summary>Stops the session; a trace's session is dropped.</summary>
    [RelayCommand]
    public Task StopSession() => SessionName is not { } session ? Task.CompletedTask
        : TryAsync(async () =>
        {
            Watching = false;
            await QueryAsync(IsTrace ? ExtendedEvents.Drop(session) : ExtendedEvents.Stop(session)).ConfigureAwait(true);
        }, Loc.Instance.Format(IsTrace ? "XEvents.TraceStopped" : "XEvents.Stopped", session));
}
