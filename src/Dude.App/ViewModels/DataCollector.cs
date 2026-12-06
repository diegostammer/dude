using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>
/// Data collection on a SQL Server data source: the management data warehouse made (from the server's instmdw.sql)
/// and chosen with the collector's cache, the collector enabled or disabled, the collection sets started, stopped,
/// collected now and uploaded with their mode and retention, each set's recent runs, and the warehouse's reports
/// (server activity, disk usage, query statistics) over a chosen window. Everything goes through msdb's
/// sp_syscollector_* procedures, shown before they run.
/// </summary>
public sealed partial class DataCollectorViewModel : SqlServerToolDocument
{
    public const string KindName = "data-collector";

    private bool _loading;

    public DataCollectorViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", "Collector.Title")
    {
    }

    public override string? TabIcon => "Activity";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    public partial CollectorConfig Config { get; private set; } = new(false, null, null, null, 1);

    /// <summary>Enabled or disabled, and the warehouse it uploads to.</summary>
    public string StateText => Config.HasWarehouse
        ? Loc.Instance.Format(Config.Enabled ? "Collector.EnabledTo" : "Collector.DisabledTo", Config.WarehouseServer!, Config.WarehouseDatabase!)
        : Loc.Instance["Collector.NoWarehouse"];

    // ---- warehouse -------------------------------------------------------------------------------------------------

    [ObservableProperty]
    public partial string WarehouseServer { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string WarehouseDatabase { get; set; } = "MDW";

    [ObservableProperty]
    public partial string CacheDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CacheWindow { get; set; } = "1";

    // ---- collection sets -------------------------------------------------------------------------------------------

    public ObservableCollection<CollectionSet> Sets { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSet), nameof(CanUpload))]
    public partial CollectionSet? Set { get; set; }

    public bool HasSet => Set is not null;

    /// <summary>Only a running cached set has something to upload.</summary>
    public bool CanUpload => Set is { IsRunning: true, IsCached: true };

    public static IReadOnlyList<Choice<int>> Modes { get; } = [new(0, Loc.Instance["Collector.Cached"]), new(1, Loc.Instance["Collector.NonCached"])];

    [ObservableProperty]
    public partial int SetMode { get; set; }

    [ObservableProperty]
    public partial string RetentionDays { get; set; } = string.Empty;

    [ObservableProperty]
    public partial TextTable Log { get; private set; } = TextTable.Empty;

    partial void OnSetChanged(CollectionSet? value)
    {
        SetMode = value?.Mode ?? 0;
        RetentionDays = value?.RetentionDays.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        if (!_loading)
        {
            _ = TryAsync(LoadLogAsync);
        }
    }

    private async Task LoadLogAsync()
    {
        if (Set is not { } set)
        {
            Log = TextTable.Empty;
            return;
        }

        var log = await TableAsync(DataCollector.LogQuery(set.Id)).ConfigureAwait(true);
        Log = Localized(log with { Rows = [.. log.Rows.Select(r => (string[])[r[0], r[1], Loc.Instance["Collector.Run." + r[2]], r[3]])] });
    }

    // ---- reports ---------------------------------------------------------------------------------------------------

    public static IReadOnlyList<Choice<int>> Windows { get; } =
        [.. DataCollector.Windows.Select(h => new Choice<int>(h, Loc.Instance["Collector.Window." + h.ToString(CultureInfo.InvariantCulture)]))];

    [ObservableProperty]
    public partial int Window { get; set; } = 24;

    [ObservableProperty]
    public partial TextTable Waits { get; private set; } = TextTable.Empty;

    [ObservableProperty]
    public partial TextTable Counters { get; private set; } = TextTable.Empty;

    [ObservableProperty]
    public partial TextTable Disk { get; private set; } = TextTable.Empty;

    [ObservableProperty]
    public partial TextTable Queries { get; private set; } = TextTable.Empty;

    /// <summary>Why the reports are empty, when they are (no warehouse yet).</summary>
    [ObservableProperty]
    public partial string? ReportStatus { get; private set; }

    partial void OnWindowChanged(int value) => _ = TryAsync(LoadReportsAsync);

    private static TextTable Localized(TextTable table) => table with { Columns = [.. table.Columns.Select(ReportsViewModel.Header)] };

    protected override async Task LoadAsync()
    {
        Config = CollectorConfig.From(await QueryAsync(DataCollector.ConfigQuery).ConfigureAwait(true));
        WarehouseServer = Config.WarehouseServer ?? TSql.Text((await QueryAsync(DataCollector.ServerNameQuery).ConfigureAwait(true))[0][0]) ?? string.Empty;
        WarehouseDatabase = Config.WarehouseDatabase ?? WarehouseDatabase;
        CacheDirectory = Config.CacheDirectory ?? string.Empty;
        CacheWindow = Config.CacheWindow.ToString(CultureInfo.InvariantCulture);
        var sets = (await QueryAsync(DataCollector.SetsQuery).ConfigureAwait(true)).Select(DataCollector.Set).ToList();
        var chosen = Set?.Id;
        _loading = true;
        try
        {
            Sets.Clear();
            foreach (var set in sets)
            {
                Sets.Add(set);
            }

            Set = Sets.FirstOrDefault(s => s.Id == chosen);
        }
        finally
        {
            _loading = false;
        }

        await LoadLogAsync().ConfigureAwait(true);
        await LoadReportsAsync().ConfigureAwait(true);
        Status = StateText;
    }

    /// <summary>Reads the reports from the warehouse on this server (when it is one).</summary>
    private async Task LoadReportsAsync()
    {
        var database = Config.WarehouseDatabase;
        if (database is null || Convert.ToInt32((await QueryAsync(DataCollector.IsWarehouseQuery(database)).ConfigureAwait(true))[0][0], CultureInfo.InvariantCulture) == 0)
        {
            Waits = Counters = Disk = Queries = TextTable.Empty;
            ReportStatus = Loc.Instance["Collector.NoReports"];
            return;
        }

        Waits = Localized(await TableAsync(DataCollector.WaitsQuery(database, Window)).ConfigureAwait(true));
        Counters = Localized(await TableAsync(DataCollector.CountersQuery(database, Window)).ConfigureAwait(true));
        Disk = Localized(await TableAsync(DataCollector.DiskQuery(database, Window)).ConfigureAwait(true));
        Queries = Localized(await TableAsync(DataCollector.QueriesQuery(database, Window)).ConfigureAwait(true));
        ReportStatus = null;
    }

    private Task<bool> Run(string titleKey, params string[] statements) => RunAsync(statements, titleKey);

    /// <summary>
    /// Makes the database named a warehouse on this server: created when missing, the server's instmdw.sql run in it,
    /// then chosen as the collector's warehouse.
    /// </summary>
    [RelayCommand]
    public async Task CreateWarehouse()
    {
        var database = WarehouseDatabase.Trim();
        if (database.Length == 0)
        {
            Status = Loc.Instance["Ms.Incomplete"];
            StatusIsError = true;
            return;
        }

        if (Confirm is { } confirm && !await confirm(Loc.Instance["Collector.CreateWarehouse"], Loc.Instance.Format("Collector.CreateConfirm", database)).ConfigureAwait(true))
        {
            return;
        }

        Status = Loc.Instance["SqlTools.Working"];
        StatusIsError = false;
        if (await TryAsync(async () =>
            {
                await QueryAsync(DataCollector.CreateDatabase(database)).ConfigureAwait(true);
                var script = TSql.Text((await QueryAsync(DataCollector.ScriptQuery).ConfigureAwait(true)).FirstOrDefault()?[0]);
                if (string.IsNullOrEmpty(script))
                {
                    throw new InvalidOperationException(Loc.Instance["Collector.NoScript"]);
                }

                foreach (var batch in DataCollector.Install(database, script))
                {
                    await QueryAsync(batch).ConfigureAwait(true);
                }

                var server = TSql.Text((await QueryAsync(DataCollector.ServerNameQuery).ConfigureAwait(true))[0][0]) ?? string.Empty;
                foreach (var statement in DataCollector.Configure(server, database, Config.CacheDirectory, Config.CacheWindow))
                {
                    await QueryAsync(statement).ConfigureAwait(true);
                }
            }).ConfigureAwait(true))
        {
            await RefreshAsync().ConfigureAwait(true);
            Status = Loc.Instance.Format("Collector.Created", database);
        }
    }

    /// <summary>Chooses the warehouse (possibly on another server) and the collector's cache.</summary>
    [RelayCommand]
    public Task SaveWarehouse()
    {
        if (WarehouseServer.Trim().Length == 0 || WarehouseDatabase.Trim().Length == 0
            || !int.TryParse(CacheWindow, NumberStyles.Integer, CultureInfo.CurrentCulture, out var window) || window < -1)
        {
            Status = Loc.Instance["Ms.Incomplete"];
            StatusIsError = true;
            return Task.CompletedTask;
        }

        return Run("Collector.SaveWarehouse", [.. DataCollector.Configure(WarehouseServer.Trim(), WarehouseDatabase.Trim(), CacheDirectory.Trim(), window)]);
    }

    [RelayCommand]
    public Task EnableCollector() => Run("Collector.Enable", DataCollector.Enable);

    [RelayCommand]
    public Task DisableCollector() => Run("Collector.Disable", DataCollector.Disable);

    [RelayCommand]
    public Task StartSet() => Set is { } set ? Run("Collector.Start", DataCollector.Start(set.Id)) : Task.CompletedTask;

    [RelayCommand]
    public Task StopSet() => Set is { } set ? Run("Collector.Stop", DataCollector.Stop(set.Id)) : Task.CompletedTask;

    [RelayCommand]
    public Task CollectNow() => Set is { } set ? Run("Collector.CollectNow", DataCollector.Run(set.Id)) : Task.CompletedTask;

    [RelayCommand]
    public Task UploadNow() => Set is { } set ? Run("Collector.Upload", DataCollector.Upload(set.Id)) : Task.CompletedTask;

    /// <summary>Saves the chosen set's mode and retention.</summary>
    [RelayCommand]
    public Task SaveSet()
    {
        if (Set is not { } set)
        {
            return Task.CompletedTask;
        }

        if (!int.TryParse(RetentionDays, NumberStyles.Integer, CultureInfo.CurrentCulture, out var days) || days < 0)
        {
            Status = Loc.Instance["Ms.Incomplete"];
            StatusIsError = true;
            return Task.CompletedTask;
        }

        return Run("Collector.SaveSet", DataCollector.Update(set.Id, SetMode, days));
    }

    [RelayCommand]
    public Task RefreshReports() => TryAsync(LoadReportsAsync);
}
