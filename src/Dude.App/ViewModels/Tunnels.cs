using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>One open SSH tunnel: where it listens, what it forwards to, and the data sources using it.</summary>
public sealed record TunnelItem(string Description, string Local, string Target, string UsedBy, int Connections, bool IsAlive)
{
    public string State => Loc.Instance[IsAlive ? "Tunnels.Alive" : "Tunnels.Down"];

    public string ConnectionCount => Loc.Instance.Format("Tunnels.Connections", Connections);
}

/// <summary>
/// The tunnel explorer: every SSH tunnel DUDE holds open, its local port and forward, and the connections sharing it
/// (connections with identical SSH settings use one tunnel).
/// </summary>
public sealed partial class TunnelsViewModel : DudeDocument
{
    public const string KindName = "tunnels";

    private readonly AppServices _services;

    public TunnelsViewModel(AppServices services)
        : base(KindName, KindName, Loc.Instance["Tunnels.Title"], "Tunnels.Title")
    {
        _services = services;
        services.Connections.OpenChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    public override string? TabIcon => "Network";

    public ObservableCollection<TunnelItem> Tunnels { get; } = [];

    public bool NoTunnels => Tunnels.Count == 0;

    [RelayCommand]
    public void Refresh()
    {
        Tunnels.Clear();
        foreach (var use in _services.Connections.SshTunnels)
        {
            Tunnels.Add(new TunnelItem(use.Tunnel.Description, $"{use.Tunnel.Host}:{use.Tunnel.Port}", use.Target,
                string.Join(", ", use.Connections.Select(c => c.Source.DisplayName).Distinct(StringComparer.Ordinal)), use.Connections.Count, use.Tunnel.IsAlive));
        }

        OnPropertyChanged(nameof(NoTunnels));
    }
}
