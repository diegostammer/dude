using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.Core.Connections;
using Dude.Core.Settings;

namespace Dude.App.ViewModels;

/// <summary>A recent connection on the welcome page: the tile and when it was used.</summary>
public sealed record RecentTile(ConnectionTile Tile, DateTimeOffset At)
{
    public string When => At.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture);
}

/// <summary>
/// The welcome page's connections in the modern layout (Settings → Startup): pinned connections (the starred data
/// sources), the recent ones sorted by date or name, every data source, and servers found on the network; the one used
/// last can be selected when the page opens, so Enter connects. The classic layout shows the tiles only.
/// </summary>
public sealed partial class WelcomeDocumentViewModel
{
    public static IReadOnlyList<RecentSort> RecentSorts { get; } = Enum.GetValues<RecentSort>();

    public bool IsModern => _services.Settings.Current.Startup.ConnectionsLayout == ConnectionsLayout.Modern;

    public bool IsClassic => !IsModern;

    /// <summary>The starred data sources, as tiles.</summary>
    public IReadOnlyList<ConnectionTile> Pinned => [.. Tiles(_services.DataSources.All.Where(s => s.Starred))];

    public bool HasPinned => Pinned.Count > 0;

    /// <summary>The data sources connected to lately (at most 60), in the order chosen.</summary>
    public IReadOnlyList<RecentTile> Recent =>
        [.. RecentConnections.Of(_services.Settings.Current.RecentConnections, _services.DataSources.All, RecentSort)
            .Select(r => (Tile: Tiles([r.Source]).FirstOrDefault(), r.At)).Where(r => r.Tile is not null).Select(r => new RecentTile(r.Tile!, r.At))];

    public bool HasRecent => Recent.Count > 0;

    public RecentSort RecentSort
    {
        get => _services.Settings.Current.Startup.RecentSort;
        set
        {
            _services.Settings.Current.Startup.RecentSort = value;
            _services.Settings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(Recent));
        }
    }

    /// <summary>The recent connection Enter (or the Connect button) opens.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectSelectedCommand))]
    public partial RecentTile? SelectedRecent { get; set; }

    public bool HasSelectedRecent => SelectedRecent is not null;

    private IEnumerable<ConnectionTile> Tiles(IEnumerable<DataSource> sources) => ConnectionTiles.Groups(sources, ConnectionFilter, _services.Drivers).SelectMany(g => g.Tiles);

    /// <summary>Shows the page's connections again (a connection made, the layout or a data source changed).</summary>
    public void RefreshConnections()
    {
        OnPropertyChanged(nameof(IsModern));
        OnPropertyChanged(nameof(IsClassic));
        OnPropertyChanged(nameof(Pinned));
        OnPropertyChanged(nameof(HasPinned));
        OnPropertyChanged(nameof(Recent));
        OnPropertyChanged(nameof(HasRecent));
        if (SelectedRecent is null && _services.Settings.Current.Startup.SelectLastConnection)
        {
            SelectedRecent = RecentConnections.Of(_services.Settings.Current.RecentConnections, _services.DataSources.All, RecentSort.Date) is [var last, ..]
                ? Recent.FirstOrDefault(r => r.Tile.Source.Id == last.Source.Id)
                : null;
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedRecent))]
    private void ConnectSelected() => OpenTile(SelectedRecent!.Tile);

    /// <summary>Pins a data source (stars it) or takes the pin off.</summary>
    [RelayCommand]
    private void TogglePin(ConnectionTile tile) => _services.DataSources.Save(tile.Source with { Starred = !tile.Source.Starred });

    [RelayCommand]
    private void BrowseNetwork() => _services.Commands.TryExecute(Services.ConnectionCommands.FindServersId);

    /// <summary>Lists the servers registered in a Central Management Server, to pick from.</summary>
    [RelayCommand]
    private void BrowseCentralServers() => _services.Commands.TryExecute(Services.ConnectionCommands.CentralServersId);
}
