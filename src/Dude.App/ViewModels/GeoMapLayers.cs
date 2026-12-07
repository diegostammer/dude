using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Settings;

namespace Dude.App.ViewModels;

/// <summary>A tile layer in a map tab's list of layers.</summary>
public sealed partial class MapLayerRow : ObservableObject
{
    private readonly GeoMapViewModel _map;

    public MapLayerRow(GeoMapViewModel map, TileLayer layer)
    {
        _map = map;
        Layer = layer;
    }

    public TileLayer Layer { get; }

    public string Name => Layer.Name;

    public string Template => Layer.UrlTemplate;

    /// <summary>Whether the layer is drawn (hiding it keeps it in the list).</summary>
    public bool Visible
    {
        get => Layer.Visible;
        set
        {
            Layer.Visible = value;
            OnPropertyChanged();
            _map.LayersChanged();
        }
    }
}

/// <summary>The map tab's tile layers, kept in the settings (every map shows them) and its built-in vector map.</summary>
public sealed partial class GeoMapViewModel
{
    /// <summary>The user's tile layers, bottom first.</summary>
    public ObservableCollection<MapLayerRow> Layers { get; } = [];

    /// <summary>Whether the panel of layers is open.</summary>
    [ObservableProperty]
    public partial bool ShowLayers { get; set; }

    /// <summary>Whether DUDE's offline vector map is drawn (it also shows where a tile could not be loaded).</summary>
    public bool ShowVectorMap
    {
        get => Settings.ShowVectorMap;
        set
        {
            Settings.ShowVectorMap = value;
            OnPropertyChanged();
            LayersChanged();
        }
    }

    /// <summary>The credits of the visible layers, shown on the map.</summary>
    public string Attribution => string.Join(" · ", Settings.Layers.Where(l => l.Visible && l.Attribution.Length > 0).Select(l => l.Attribution));

    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    /// <summary>The new layer's tile address, with {z}, {x}, {y} and optionally {s}.</summary>
    [ObservableProperty]
    public partial string NewUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewSubdomains { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewAttribution { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int NewMinZoom { get; set; }

    [ObservableProperty]
    public partial int NewMaxZoom { get; set; } = MaxZoom;

    /// <summary>The new layer's opacity, in percent.</summary>
    [ObservableProperty]
    public partial int NewOpacity { get; set; } = 100;

    /// <summary>The header the new layer's API key goes in (none: no key is sent).</summary>
    [ObservableProperty]
    public partial string NewKeyHeader { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewKey { get; set; } = string.Empty;

    /// <summary>Why the new layer could not be added, or null.</summary>
    [ObservableProperty]
    public partial string? LayerError { get; private set; }

    /// <summary>Adds the layer described by the New… fields on top of the others.</summary>
    [RelayCommand]
    private void AddLayer()
    {
        var url = NewUrl.Trim();
        if (!Uri.TryCreate(url.Replace("{s}", "a", StringComparison.Ordinal), UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https")
            || !url.Contains("{z}", StringComparison.Ordinal) || !url.Contains("{x}", StringComparison.Ordinal) || !url.Contains("{y}", StringComparison.Ordinal))
        {
            LayerError = Loc.Instance["Map.BadTemplate"];
            return;
        }

        if (NewMinZoom > NewMaxZoom)
        {
            LayerError = Loc.Instance["Map.BadZoom"];
            return;
        }

        var layer = new TileLayer
        {
            Name = NewName.Trim() is { Length: > 0 } name ? name : address.Host,
            UrlTemplate = url,
            Subdomains = NewSubdomains.Trim(),
            Attribution = NewAttribution.Trim(),
            MinZoom = NewMinZoom,
            MaxZoom = NewMaxZoom,
            Opacity = NewOpacity / 100.0,
            ApiKeyHeader = NewKeyHeader.Trim() is { Length: > 0 } header ? header : null,
        };
        if (layer.ApiKeyHeader is not null)
        {
            _services.Secrets.Set(layer.SecretKey, NewKey);
        }

        Settings.Layers.Add(layer);
        (NewName, NewUrl, NewSubdomains, NewAttribution, NewKeyHeader, NewKey, LayerError) = (string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, null);
        (NewMinZoom, NewMaxZoom, NewOpacity) = (0, MaxZoom, 100);
        LoadLayers();
        LayersChanged();
    }

    /// <summary>Draws a layer one step lower (earlier in the list).</summary>
    [RelayCommand]
    private void MoveLayerDown(MapLayerRow row) => Move(row, -1);

    /// <summary>Draws a layer one step higher (later in the list).</summary>
    [RelayCommand]
    private void MoveLayerUp(MapLayerRow row) => Move(row, 1);

    [RelayCommand]
    private void RemoveLayer(MapLayerRow row)
    {
        Settings.Layers.Remove(row.Layer);
        _services.Secrets.Delete(row.Layer.SecretKey);
        LoadLayers();
        LayersChanged();
    }

    private void Move(MapLayerRow row, int step)
    {
        var layers = Settings.Layers;
        var index = layers.IndexOf(row.Layer);
        layers.RemoveAt(index);
        layers.Insert(Math.Clamp(index + step, 0, layers.Count), row.Layer);
        LoadLayers();
        LayersChanged();
    }

    /// <summary>Saves the layers and draws the map again.</summary>
    internal void LayersChanged()
    {
        _services.Settings.Save();
        OnPropertyChanged(nameof(Attribution));
        Redraw();
    }

    private void LoadLayers()
    {
        Layers.Clear();
        if (!IsGeographic)
        {
            return;
        }

        foreach (var layer in Settings.Layers)
        {
            Layers.Add(new MapLayerRow(this, layer));
        }
    }
}
