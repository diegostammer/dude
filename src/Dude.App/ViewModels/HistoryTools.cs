using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.History;

namespace Dude.App.ViewModels;

/// <summary>A choice in a filter drop-down: a label and the value it stands for (null for "all").</summary>
public sealed record FilterChoice<T>(string Label, T? Value)
{
    public override string ToString() => Label;
}

/// <summary>One statement of the query history as the history tool window lists it.</summary>
public sealed record HistoryRow(HistoryEntry Entry)
{
    public string Sql => ConsoleLogRow.FirstLine(Entry.Sql);

    public string Info => string.Format(CultureInfo.CurrentCulture, "{0:yyyy-MM-dd HH:mm:ss} · {1} · {2} · {3:0} ms · {4}",
        Entry.At.ToLocalTime(), Entry.DataSourceName ?? "?", Entry.Status, Entry.Duration.TotalMilliseconds, Entry.Rows);

    public bool Failed => Entry.Status is RunStatus.Failed or RunStatus.Blocked;
}

/// <summary>
/// Query history (bottom tool window): every statement run, searchable by text, data source, status and date; an
/// entry can run again or open in a console.
/// </summary>
public sealed partial class HistoryToolViewModel : Tool
{
    private readonly AppServices _services;

    public HistoryToolViewModel(AppServices services)
    {
        _services = services;
        Id = "history";
        Title = Loc.Instance["History.Title"];
        CanClose = false;
        Statuses = [new(Loc.Instance["History.AnyStatus"], null), .. Enum.GetValues<RunStatus>().Select(s => new FilterChoice<RunStatus?>(s.ToString(), s))];
        Periods =
        [
            new(Loc.Instance["History.AnyTime"], null),
            new(Loc.Instance["History.Today"], 0),
            new(Loc.Instance["History.Week"], 7),
            new(Loc.Instance["History.Month"], 30),
        ];
        Status = Statuses[0];
        Period = Periods[0];
        RefreshSources();
        services.History.Added += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        services.DataSources.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshSources);
    }

    /// <summary>Opens a console on a data source with SQL, running it when asked (set by the window).</summary>
    public Action<DataSource, string, bool>? OpenConsole { get; set; }

    /// <summary>Asks the user to confirm (title, message); set by the window.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Opens the audit log (set by the window).</summary>
    public Action? ShowAudit { get; set; }

    /// <summary>The console the user works in (set by the window); its own entries can be listed and pasted back into it.</summary>
    public Func<QueryConsoleViewModel?> ActiveConsole { get; set; } = () => null;

    /// <summary>Lists only the entries of the active console.</summary>
    [ObservableProperty] public partial bool ThisConsoleOnly { get; set; }

    partial void OnThisConsoleOnlyChanged(bool value) => Refresh();

    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;

    public ObservableCollection<FilterChoice<Guid?>> Sources { get; } = [];

    [ObservableProperty] public partial FilterChoice<Guid?>? Source { get; set; }

    public IReadOnlyList<FilterChoice<RunStatus?>> Statuses { get; }

    [ObservableProperty] public partial FilterChoice<RunStatus?> Status { get; set; }

    /// <summary>Time windows: any, today, the last 7 or 30 days.</summary>
    public IReadOnlyList<FilterChoice<int?>> Periods { get; }

    [ObservableProperty] public partial FilterChoice<int?> Period { get; set; }

    public ObservableCollection<HistoryRow> Entries { get; } = [];

    [ObservableProperty] public partial HistoryRow? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    partial void OnSearchTextChanged(string value) => Refresh();

    partial void OnSourceChanged(FilterChoice<Guid?>? value) => Refresh();

    partial void OnStatusChanged(FilterChoice<RunStatus?> value) => Refresh();

    partial void OnPeriodChanged(FilterChoice<int?> value) => Refresh();

    partial void OnSelectedChanged(HistoryRow? value) => OnPropertyChanged(nameof(HasSelection));

    private void RefreshSources()
    {
        var selected = Source?.Value;
        Sources.Clear();
        Sources.Add(new(Loc.Instance["History.AllSources"], null));
        foreach (var source in _services.DataSources.All.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Sources.Add(new(source.Name, source.Id));
        }

        Source = Sources.FirstOrDefault(s => s.Value == selected) ?? Sources[0];
    }

    [RelayCommand]
    public void Refresh()
    {
        if (Status is null || Period is null)
        {
            return;
        }

        var from = Period.Value is { } days ? DateTimeOffset.Now.Date.AddDays(-days) : (DateTimeOffset?)null;
        var found = _services.History.Search(new HistoryQuery
        {
            Text = SearchText.Trim().Length == 0 ? null : SearchText.Trim(),
            DataSourceId = Source?.Value,
            Status = Status.Value,
            From = from,
            Origin = ThisConsoleOnly ? ActiveConsole()?.HistoryOrigin ?? string.Empty : null,
        });
        Entries.Clear();
        foreach (var entry in found)
        {
            Entries.Add(new HistoryRow(entry));
        }
    }

    private DataSource? SourceOf(HistoryRow row) => row.Entry.DataSourceId is { } id ? _services.DataSources.Find(id) : null;

    /// <summary>Runs the selected statement again, in a new console on its data source.</summary>
    [RelayCommand]
    public void Rerun() => Open(run: true);

    /// <summary>Opens the selected statement in a new console on its data source.</summary>
    [RelayCommand]
    public void OpenInConsole() => Open(run: false);

    private void Open(bool run)
    {
        if (Selected is { } row && SourceOf(row) is { } source)
        {
            OpenConsole?.Invoke(source, row.Entry.Sql, run);
        }
    }

    /// <summary>Double-clicking an entry opens it, or runs it when the settings say so.</summary>
    public void Activate() => Open(run: _services.Settings.Current.Execution.HistoryDoubleClick == Core.Settings.HistoryAction.Run);

    /// <summary>Puts the selected statement into the active console at its caret.</summary>
    [RelayCommand]
    public void InsertIntoConsole()
    {
        if (Selected is { } row && ActiveConsole() is { } console)
        {
            console.InsertText(row.Entry.Sql);
        }
    }

    /// <summary>Deletes the selected entry.</summary>
    [RelayCommand]
    public void DeleteEntry()
    {
        if (Selected is { } row)
        {
            _services.History.Delete(row.Entry.Id);
            Refresh();
        }
    }

    /// <summary>Deletes the history (after confirming). The audit log is kept.</summary>
    [RelayCommand]
    public async Task ClearAsync()
    {
        if (Confirm is null || await Confirm(Loc.Instance["History.Clear"], Loc.Instance["History.ClearConfirm"]).ConfigureAwait(true))
        {
            _services.History.Clear();
            Refresh();
        }
    }

    [RelayCommand]
    public void OpenAudit() => ShowAudit?.Invoke();
}

/// <summary>The audit log (a tab): the tamper-evident record of connections and changes, with a chain check.</summary>
public sealed partial class AuditLogViewModel : DudeDocument
{
    public const string KindName = "audit";

    private readonly AppServices _services;

    public AuditLogViewModel(AppServices services, string id = KindName)
        : base(KindName, id, Loc.Instance["Audit.Title"], "Audit.Title")
    {
        _services = services;
        Refresh();
    }

    public ObservableCollection<AuditEntry> Entries { get; } = [];

    /// <summary>Result of the last check of the hash chain.</summary>
    [ObservableProperty] public partial string? Verdict { get; private set; }

    [ObservableProperty] public partial bool IsIntact { get; private set; }

    [RelayCommand]
    public void Refresh()
    {
        Entries.Clear();
        foreach (var entry in _services.History.AuditLog().Reverse())
        {
            Entries.Add(entry);
        }
    }

    /// <summary>Checks that no audit entry was changed, removed or inserted.</summary>
    [RelayCommand]
    public void Verify()
    {
        Refresh();
        var broken = _services.History.VerifyAuditLog();
        IsIntact = broken is null;
        Verdict = broken is { } id ? Loc.Instance.Format("Audit.Broken", id) : Loc.Instance.Format("Audit.Intact", Entries.Count);
    }
}
