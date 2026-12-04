using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.History;

namespace Dude.App.ViewModels;

/// <summary>One statement of the query log.</summary>
public sealed class QueryLogRow(HistoryEntry entry)
{
    public HistoryEntry Entry => entry;

    public string Date => entry.At.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture);

    public string Time => entry.At.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.CurrentCulture);

    public string Server => entry.DataSourceName ?? string.Empty;

    public string Database => entry.Database ?? string.Empty;

    public string Duration => $"{entry.Duration.TotalMilliseconds:0} ms";

    public string Rows => entry.Rows.ToString(System.Globalization.CultureInfo.CurrentCulture);

    public bool Failed => entry.Status != RunStatus.Succeeded;

    /// <summary>The statement on one line.</summary>
    public string Sql => string.Join(' ', entry.Sql.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public string Status => entry.Error ?? entry.Status.ToString();
}

/// <summary>
/// The log of every statement DUDE sent (a tab): newest first, failed ones only on demand, tracking can be paused,
/// and the date, time, data source, database, duration and row columns can be turned on and off.
/// </summary>
public sealed partial class QueryLogDocumentViewModel : DudeDocument
{
    public const string KindName = "queryLog";

    private readonly AppServices _services;

    public QueryLogDocumentViewModel(AppServices services, string id = KindName)
        : base(KindName, id, Loc.Instance["QueryLog.Title"], "QueryLog.Title")
    {
        _services = services;
        services.History.Added += (_, entry) => Avalonia.Threading.Dispatcher.UIThread.Post(() => OnAdded(entry));
        Refresh();
    }

    public ObservableCollection<QueryLogRow> Entries { get; } = [];

    /// <summary>Show only statements that failed (or were cancelled or blocked).</summary>
    [ObservableProperty]
    public partial bool ErrorsOnly { get; set; }

    /// <summary>New statements are not added while paused; "Refresh" catches up.</summary>
    [ObservableProperty]
    public partial bool Paused { get; set; }

    [ObservableProperty]
    public partial bool ShowDate { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowTime { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowServer { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowDatabase { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowDuration { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowRows { get; set; } = true;

    partial void OnErrorsOnlyChanged(bool value) => Refresh();

    partial void OnPausedChanged(bool value)
    {
        if (!value)
        {
            Refresh();
        }
    }

    private void OnAdded(HistoryEntry entry)
    {
        if (!Paused && (!ErrorsOnly || entry.Status != RunStatus.Succeeded))
        {
            Entries.Insert(0, new QueryLogRow(entry));
        }
    }

    /// <summary>Reads the log again.</summary>
    [RelayCommand]
    public void Refresh()
    {
        Entries.Clear();
        foreach (var entry in _services.History.Search(new HistoryQuery { Limit = 500 }).Where(e => !ErrorsOnly || e.Status != RunStatus.Succeeded))
        {
            Entries.Add(new QueryLogRow(entry));
        }
    }

    public override Dictionary<string, string> CaptureState() => new() { ["errorsOnly"] = ErrorsOnly ? "1" : "0" };

    public override void RestoreState(IReadOnlyDictionary<string, string> state) => ErrorsOnly = state.GetValueOrDefault("errorsOnly") == "1";
}
