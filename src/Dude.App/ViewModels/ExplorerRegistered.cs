using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Notifications;

namespace Dude.App.ViewModels;

/// <summary>Whether a data source's server answered the last status check.</summary>
public enum ServerState
{
    /// <summary>Not checked (or being checked).</summary>
    Unknown,

    /// <summary>A connection test succeeded.</summary>
    Running,

    /// <summary>The connection test failed.</summary>
    Unreachable,
}

/// <summary>The status a data source's server had at the last check.</summary>
public sealed partial class DataSourceNode
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsUnreachable))]
    public partial ServerState State { get; set; }

    /// <summary>What the last status check said (shown over the status mark).</summary>
    [ObservableProperty]
    public partial string? StateText { get; set; }

    public bool IsRunning => State == ServerState.Running;

    public bool IsUnreachable => State == ServerState.Unreachable;
}

/// <summary>
/// The explorer as the registered servers of every engine: data sources in folders (groups), shown one engine at a time
/// if wanted, a whole group connected or checked at once; SQL Server's Central Management Servers read and written.
/// </summary>
public sealed partial class ExplorerToolViewModel
{
    /// <summary>Raised to list data sources found somewhere (a title of where, and what was found) to add.</summary>
    public event EventHandler<(string Where, IReadOnlyList<FoundDatabase> Found)>? FoundRequested;

    /// <summary>A folder (group) is selected, or data sources are.</summary>
    public bool IsGroupOrSourceSelected => Selected is FolderNode || IsDataSourceNodeSelected;

    /// <summary>The data sources in the selected folder and its subfolders, or the selected data sources.</summary>
    private IReadOnlyList<DataSourceNode> GroupSources => Selected is FolderNode folder ? [.. folder.SelfAndDescendants().OfType<DataSourceNode>()] : TargetSources;

    /// <summary>"All engines" and each engine that has data sources, the one shown checked.</summary>
    public IReadOnlyList<ToggleChoice> EngineChoices
    {
        get
        {
            var engines = Services.DataSources.All.Select(s => s.DriverId).Distinct(StringComparer.Ordinal)
                .Select(id => Services.Drivers.All.FirstOrDefault(d => d.Info.Id == id)?.Info).OfType<Sdk.Drivers.DriverInfo>()
                .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (_engineChoices is null || !_engineChoices.Skip(1).Select(c => c.Parameter).SequenceEqual(engines.Select(e => e.Id)))
            {
                _engineChoices = [new ToggleChoice("Explorer.AllEngines", UseEngineCommand, string.Empty), .. engines.Select(e => new ToggleChoice(e.Name, UseEngineCommand, e.Id, translate: false))];
            }

            foreach (var choice in _engineChoices)
            {
                choice.IsChecked = choice.Parameter == (Options.EngineFilter ?? string.Empty);
            }

            return _engineChoices;
        }
    }

    private List<ToggleChoice>? _engineChoices;

    /// <summary>Shows only the data sources of one engine ("" for all).</summary>
    [RelayCommand]
    public void UseEngine(string? driverId) => SetOption(o => o.EngineFilter = string.IsNullOrEmpty(driverId) ? null : driverId);

    /// <summary>Connects every data source of the selected folder (and its subfolders), showing their objects.</summary>
    [RelayCommand]
    public async Task ConnectGroup()
    {
        foreach (var node in GroupSources.Where(n => !n.IsConnected))
        {
            node.IsExpanded = true;
            await node.LoadAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Tests the connection of every data source in the selected folder (or of the selected ones) and marks whether its server answers.</summary>
    [RelayCommand]
    public async Task CheckStatus()
    {
        await Task.WhenAll(GroupSources.Select(async node =>
        {
            node.State = ServerState.Unknown;
            var result = await Services.Connections.TestAsync(node.Source, Services.DataSources).ConfigureAwait(true);
            node.StateText = result.Summary;
            node.State = result.Succeeded ? ServerState.Running : ServerState.Unreachable;
        })).ConfigureAwait(true);
    }

    /// <summary>Raised to open files in the editor (a server's log files read from disk).</summary>
    public event EventHandler<IReadOnlyList<string>> OpenFilesRequested = delegate { };

    /// <summary>Where SQL Server on Linux and in containers writes its error logs: the folder first suggested.</summary>
    public const string SqlServerLogFolder = "/var/opt/mssql/log";

    /// <summary>
    /// Opens the selected SQL Server's error log files from a folder this machine reaches (its log directory, a share
    /// or a mounted volume) without connecting: they open while the instance is stopped too.
    /// </summary>
    [RelayCommand]
    public async Task OpenOfflineLogs()
    {
        var title = Loc.Instance["MsLog.OpenOffline"];
        if (await AskText!(title, SqlServerLogFolder, null).ConfigureAwait(true) is not { Length: > 0 } folder)
        {
            return;
        }

        var files = Directory.Exists(folder)
            ? Directory.GetFiles(folder, "errorlog*", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        if (files.Count == 0)
        {
            Notify(title, Loc.Instance.Format("MsLog.NoLogFiles", folder), NotificationSeverity.Warning);
            return;
        }

        OpenFilesRequested(this, files);
    }

    /// <summary>Lists the servers registered in the selected SQL Server as a Central Management Server, to add as data sources.</summary>
    [RelayCommand]
    public async Task ShowCentralServers()
    {
        var central = SelectedSource!.Source;
        try
        {
            var (_, servers) = await CentralServers.ReadAsync(Services, central).ConfigureAwait(true);
            FoundRequested?.Invoke(this, (Loc.Instance.Format("Cms.Where", central.Name), servers));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Notify(Loc.Instance["Cms.Show"], e.Message, NotificationSeverity.Error);
        }
    }

    /// <summary>Registers the selected data sources in a group of a Central Management Server the user picks.</summary>
    [RelayCommand]
    public async Task RegisterInCentralServer()
    {
        var sources = TargetSources.Select(n => n.Source).ToList();
        var title = Loc.Instance["Cms.Register"];
        var centrals = Services.DataSources.All.Where(s => s.DriverId == SqlServerTools.DriverId).ToList();
        var pick = await Choose!(title, Loc.Instance["Cms.PickServer"], [.. centrals.Select(c => c.Name), Loc.Instance["Common.Cancel"]]).ConfigureAwait(true);
        if (pick >= centrals.Count)
        {
            return;
        }

        try
        {
            var (groups, _) = await CentralServers.ReadAsync(Services, centrals[pick]).ConfigureAwait(true);
            var group = await Choose(title, Loc.Instance["Cms.PickGroup"], [.. groups.Select(g => g.Path.Length == 0 ? Loc.Instance["Cms.TopGroup"] : g.Path), Loc.Instance["Common.Cancel"]]).ConfigureAwait(true);
            if (group >= groups.Count)
            {
                return;
            }

            await CentralServers.RegisterAsync(Services, centrals[pick], groups[group].Id, sources).ConfigureAwait(true);
            Notify(title, Loc.Instance.Format("Cms.Registered", sources.Count, centrals[pick].Name), NotificationSeverity.Info);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Notify(title, e.Message, NotificationSeverity.Error);
        }
    }
}
