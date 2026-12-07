using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>A row of the services window: a data source with its open sessions, or one of its tabs (clients).</summary>
public sealed record ServiceRow(DataSource Source, string Label, string Detail, bool IsConnected, IDataSourceDocument? Client)
{
    public bool IsClient => Client is not null;

    public double Indent => IsClient ? 22 : 0;
}

/// <summary>
/// Services (bottom tool window): every data source with open sessions or open tabs, the tabs working on it with
/// their connected state; close all sessions of a data source, give a console a new session, or move it to another
/// data source.
/// </summary>
public sealed partial class ServicesToolViewModel : Tool
{
    private readonly AppServices _services;

    public ServicesToolViewModel(AppServices services)
    {
        _services = services;
        Id = "services";
        Title = Loc.Instance["Services.Title"];
        CanClose = false;
        services.Connections.OpenChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
    }

    /// <summary>The open tabs that work on a data source (set by the window).</summary>
    public Func<IEnumerable<IDataSourceDocument>>? Clients { get; set; }

    public ObservableCollection<ServiceRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConsoleSelected), nameof(IsSourceSelected))]
    public partial ServiceRow? Selected { get; set; }

    public bool IsConsoleSelected => Selected?.Client is QueryConsoleViewModel;

    public bool IsSourceSelected => Selected is { IsClient: false };

    public IReadOnlyList<DataSource> DataSources => _services.DataSources.All;

    /// <summary>The data source to move the selected console to.</summary>
    [ObservableProperty] public partial DataSource? Target { get; set; }

    [RelayCommand]
    public void Refresh()
    {
        var clients = Clients?.Invoke().ToList() ?? [];
        var open = _services.Connections.Open;
        var keep = Selected;
        Rows.Clear();
        foreach (var source in _services.DataSources.All.Where(s => open.Any(c => c.Source.Id == s.Id) || clients.Any(c => c.Source.Id == s.Id)))
        {
            var sessions = open.Count(c => c.Source.Id == source.Id);
            Rows.Add(new ServiceRow(source, source.Name, Loc.Instance.Format("Services.Sessions", sessions), sessions > 0, null));
            foreach (var client in clients.Where(c => c.Source.Id == source.Id))
            {
                var connected = client is QueryConsoleViewModel { IsConnected: true } || (client is not QueryConsoleViewModel && sessions > 0);
                Rows.Add(new ServiceRow(source, ((Dock.Model.Core.IDockable)client).Title ?? source.Name,
                    Loc.Instance[connected ? "Services.Connected" : "Services.NotConnected"], connected, client));
            }
        }

        Selected = keep is null ? null : Rows.FirstOrDefault(r => r.Source.Id == keep.Source.Id && r.Client == keep.Client);
        OnPropertyChanged(nameof(DataSources));
    }

    /// <summary>Closes every open session of the selected data source.</summary>
    [RelayCommand]
    public async Task DisconnectAllAsync()
    {
        if (Selected is { } row)
        {
            await _services.Connections.DisconnectAsync(row.Source.Id).ConfigureAwait(true);
            Refresh();
        }
    }

    /// <summary>Gives the selected console a new session of its own.</summary>
    [RelayCommand]
    public async Task NewSessionAsync()
    {
        if (Selected?.Client is QueryConsoleViewModel console)
        {
            await console.NewSessionAsync().ConfigureAwait(true);
            Refresh();
        }
    }

    /// <summary>Moves the selected console to another data source (its text stays).</summary>
    [RelayCommand]
    public async Task AttachAsync()
    {
        if (Selected?.Client is QueryConsoleViewModel console && Target is { } target)
        {
            await console.SwitchSourceAsync(target).ConfigureAwait(true);
            Refresh();
        }
    }
}

/// <summary>Indents client rows under their data source.</summary>
public static class ServiceIndent
{
    public static readonly Avalonia.Data.Converters.FuncValueConverter<double, Avalonia.Thickness> Left = new(indent => new Avalonia.Thickness(indent, 2, 0, 2));
}
