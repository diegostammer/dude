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

    /// <summary>The server's Windows service is not running (WMI said so).</summary>
    Stopped,
}

/// <summary>The status a data source's server had at the last check.</summary>
public sealed partial class DataSourceNode
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsUnreachable), nameof(IsStopped))]
    public partial ServerState State { get; set; }

    /// <summary>What the last status check said (shown over the status mark).</summary>
    [ObservableProperty]
    public partial string? StateText { get; set; }

    public bool IsRunning => State == ServerState.Running;

    public bool IsUnreachable => State == ServerState.Unreachable;

    public bool IsStopped => State == ServerState.Stopped;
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

    /// <summary>
    /// Checks every data source in the selected folder (or the selected ones) and marks whether its server runs: a SQL
    /// Server's Windows service through WMI where DUDE runs on Windows (running, stopped), else (and when WMI cannot
    /// tell) a connection test.
    /// </summary>
    [RelayCommand]
    public async Task CheckStatus()
    {
        await Task.WhenAll(GroupSources.Select(async node =>
        {
            node.State = ServerState.Unknown;
            if (await ServiceStateAsync(node).ConfigureAwait(true))
            {
                return;
            }

            var result = await Services.Connections.TestAsync(node.Source, Services.DataSources).ConfigureAwait(true);
            node.StateText = result.Summary;
            node.State = result.Succeeded ? ServerState.Running : ServerState.Unreachable;
        })).ConfigureAwait(true);
    }

    /// <summary>
    /// Marks a SQL Server data source by the state of its instance's Windows service, read through WMI on the computer
    /// it names (aliases applied); false when there is no WMI here, the source is another engine or WMI cannot tell.
    /// </summary>
    private async Task<bool> ServiceStateAsync(DataSourceNode node)
    {
        if (!node.IsSqlServer || Services.ServiceStatusReader is not { } wmi)
        {
            return false;
        }

        var source = ServerAliases.Apply(node.Source, Services.Connections.Aliases());
        var (computer, instance) = source.Transport == Sdk.Connections.Transport.Socket
            ? SqlServerServices.FromPipe(source.SocketPath ?? @"\\.\pipe\sql\query")
            : SqlServerServices.FromHost(source.Host, source.Properties.GetValueOrDefault("instance"));
        var service = SqlServerServices.ServiceName(instance);
        try
        {
            if (await wmi.ReadAsync(computer, service).ConfigureAwait(true) is not { } status)
            {
                return false;
            }

            node.StateText = Loc.Instance.Format("Explorer.ServiceState", status.Name, status.State, status.StartMode);
            node.State = status.State.Equals("Running", StringComparison.OrdinalIgnoreCase) ? ServerState.Running : ServerState.Stopped;
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false; // no access to WMI there (firewall, rights): the connection test tells
        }
    }

    /// <summary>Raised to open files in the editor (a server's log files read from disk).</summary>
    public event EventHandler<IReadOnlyList<string>> OpenFilesRequested = delegate { };

    /// <summary>Where SQL Server on Linux and in containers writes its error logs: the folder first suggested.</summary>
    public const string SqlServerLogFolder = "/var/opt/mssql/log";

    /// <summary>
    /// Opens the selected SQL Server's error log files from a folder this machine reaches (its log directory, a share
    /// named \\server\share on Windows, or a mounted volume) without connecting: they open while the instance is
    /// stopped too. The folder first suggested is the one the server gave while it was connected in this session (its
    /// administrative share when it is another Windows computer), else the Linux one.
    /// </summary>
    [RelayCommand]
    public async Task OpenOfflineLogs()
    {
        var title = Loc.Instance["MsLog.OpenOffline"];
        var suggested = await LogFolderAsync(SelectedSource!).ConfigureAwait(true);
        if (await AskText!(title, suggested, null).ConfigureAwait(true) is not { Length: > 0 } folder)
        {
            return;
        }

        if (Core.Platform.SharePaths.IsUnc(folder) && Services.Platform.Os != Core.Platform.OsFamily.Windows)
        {
            Notify(title, Loc.Instance.Format("MsLog.UncNeedsWindows", folder), NotificationSeverity.Warning);
            return;
        }

        var files = Services.FileSystem.Files(folder, "errorlog*");
        if (files.Count == 0)
        {
            Notify(title, Loc.Instance.Format("MsLog.NoLogFiles", folder), NotificationSeverity.Warning);
            return;
        }

        OpenFilesRequested(this, files);
    }

    /// <summary>
    /// Where a server keeps its error logs, as this machine reaches them: while it is connected, the folder of its
    /// current log (through the administrative share of another Windows computer); else the Linux log folder.
    /// </summary>
    private async Task<string> LogFolderAsync(DataSourceNode node)
    {
        if (!node.IsConnected)
        {
            return SqlServerLogFolder;
        }

        var connection = await MetadataConnectionAsync(node.Source).ConfigureAwait(true);
        var rows = await ObjectSql.QueryAsync(connection.Session, "SELECT CAST(SERVERPROPERTY('ErrorLogFileName') AS nvarchar(4000))").ConfigureAwait(true);
        return Core.Platform.SharePaths.FolderOn(ServerAliases.Apply(node.Source, Services.Connections.Aliases()).Host.Split('\\')[0], $"{rows[0][0]}");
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
