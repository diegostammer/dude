using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Services;
using Dude.Core.Settings;
using Dude.Tools.Values;

namespace Dude.App.ViewModels;

/// <summary>A row on a map: its shapes and its values as "column: value" lines for the popup.</summary>
public sealed record GeoFeature(IReadOnlyList<Shape> Shapes, IReadOnlyList<string> Lines);

/// <summary>A tile of a layer where the map shows it (in the map's pixels).</summary>
public sealed record MapTile(TileLayer Layer, int Z, int X, int Y, Rect Bounds);

/// <summary>
/// A map tab of rows (a snapshot of the rows chosen when it opened; it is not reopened with the session): their
/// spatial values or latitude/longitude points; pointing at or clicking a shape shows that row's values. Longitudes
/// and latitudes show on a Web Mercator map the user zooms and moves, over DUDE's offline vector map and the user's
/// tile layers; other coordinates (a projected plan) are fitted to the tab with nothing under them.
/// </summary>
public sealed partial class GeoMapViewModel : DudeDocument
{
    public const string KindName = "geomap";

    /// <summary>The closest a map zooms in.</summary>
    public const int MaxZoom = 19;

    /// <summary>The closest a map zooms in to fit its shapes (a single point is not shown at street level).</summary>
    public const int FitMaxZoom = 14;

    /// <summary>The feature of each shape, by the shape's index in <see cref="Shapes"/>.</summary>
    private readonly List<GeoFeature> _owners;

    private readonly AppServices _services;

    /// <summary>Every point of the shapes, in world units (for fitting the view).</summary>
    private readonly List<(double X, double Y)> _world;

    /// <summary>The world point at the middle of the map.</summary>
    private (double X, double Y) _center = (0.5, 0.5);

    private Size _size;
    private bool _fitted;

    public GeoMapViewModel(string title, string description, IReadOnlyList<GeoFeature> features, AppServices services)
        : base(KindName, $"{KindName}:{Guid.NewGuid():N}", title)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(services);
        Description = description;
        Features = features;
        _services = services;
        _owners = [.. features.SelectMany(f => f.Shapes.Select(_ => f))];
        Shapes = Draw(null);
        var shapes = features.SelectMany(f => f.Shapes).ToList();
        _world = [.. shapes.SelectMany(s => s.Parts).SelectMany(p => p).Select(p => WebMercator.Project(p.X, p.Y))];
        IsGeographic = _world.Count > 0 && WebMercator.IsGeographic(shapes);
        LoadLayers();
    }

    /// <summary>Every map is its own tab (opening another map does not bring an earlier one back).</summary>
    public override string ObjectKey => Id;

    public string Description { get; }

    public IReadOnlyList<GeoFeature> Features { get; }

    /// <summary>Whether the shapes are longitudes and latitudes, shown on the map.</summary>
    public bool IsGeographic { get; }

    /// <summary>The map the shapes are drawn on (this tab), or null when they are fitted to the tab with nothing under them.</summary>
    public GeoMapViewModel? View => IsGeographic ? this : null;

    [ObservableProperty]
    public partial IReadOnlyList<MapShape> Shapes { get; private set; }

    /// <summary>The clicked shape (the map sets it), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Popup), nameof(HasPopup))]
    public partial int? SelectedIndex { get; set; }

    /// <summary>The shape under the pointer (the map sets it), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Popup), nameof(HasPopup))]
    public partial int? HoveredIndex { get; set; }

    /// <summary>Where the popup shows: by the pointer.</summary>
    [ObservableProperty]
    public partial Point PopupAt { get; set; }

    /// <summary>The row shown in the popup: the clicked one, else the one under the pointer.</summary>
    public GeoFeature? Popup => (SelectedIndex ?? HoveredIndex) is { } index ? _owners[index] : null;

    public bool HasPopup => Popup is not null;

    /// <summary>Changes whenever the map must be drawn again (it moved, a tile arrived, a layer changed).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomLabel))]
    public partial int Revision { get; private set; }

    /// <summary>The zoom level: at zoom z the world is 2^z tiles of 256 pixels across.</summary>
    public int Zoom { get; private set; }

    public string ZoomLabel => Localization.Loc.Instance.Format("Map.ZoomLevel", Zoom);

    /// <summary>Pixels per world unit.</summary>
    private double Scale => WebMercator.TileSize * (double)(1 << Zoom);

    private MapSettings Settings => _services.Settings.Current.DataEditor.Map;

    /// <summary>Degrees between the meridians and parallels drawn (closer as the map zooms in).</summary>
    public double GraticuleStep => Zoom < 3 ? 30 : Zoom < 6 ? 10 : 1;

    partial void OnSelectedIndexChanged(int? value) => Shapes = Draw(value is { } index ? _owners[index] : null);

    /// <summary>The shapes, the selected row's shapes standing out.</summary>
    private List<MapShape> Draw(GeoFeature? selected) => [.. Features.SelectMany(f => f.Shapes.Select(s => new MapShape(s, f == selected)))];

    /// <summary>Where a longitude and latitude is on the map.</summary>
    public Point Project((double X, double Y) coordinate)
    {
        var (x, y) = WebMercator.Project(coordinate.X, coordinate.Y);
        return new Point(((x - _center.X) * Scale) + (_size.Width / 2), ((y - _center.Y) * Scale) + (_size.Height / 2));
    }

    /// <summary>The map's size changed (the first time, the view fits the shapes).</summary>
    public void Resize(Size size)
    {
        _size = size;
        if (!_fitted && size.Width > 0 && size.Height > 0)
        {
            Fit();
        }
    }

    /// <summary>Moves the view by a drag of <paramref name="delta"/> pixels.</summary>
    public void Pan(Vector delta)
    {
        _center = (Math.Clamp(_center.X - (delta.X / Scale), 0, 1), Math.Clamp(_center.Y - (delta.Y / Scale), 0, 1));
        Redraw();
    }

    /// <summary>Zooms one level in (<paramref name="delta"/> above 0) or out (below 0), keeping the point at <paramref name="at"/> where it is.</summary>
    public void ZoomAt(double delta, Point at)
    {
        var zoom = Math.Clamp(Zoom + Math.Sign(delta), 0, MaxZoom);
        if (zoom == Zoom)
        {
            return;
        }

        var offset = new Vector(at.X - (_size.Width / 2), at.Y - (_size.Height / 2));
        var under = (X: _center.X + (offset.X / Scale), Y: _center.Y + (offset.Y / Scale));
        Zoom = zoom;
        _center = (under.X - (offset.X / Scale), under.Y - (offset.Y / Scale));
        Redraw();
    }

    [RelayCommand]
    private void ZoomIn() => ZoomAt(1, new Point(_size.Width / 2, _size.Height / 2));

    [RelayCommand]
    private void ZoomOut() => ZoomAt(-1, new Point(_size.Width / 2, _size.Height / 2));

    /// <summary>Centres the shapes, as close as they fit.</summary>
    [RelayCommand]
    private void Fit()
    {
        _fitted = true;
        var (left, right) = (_world.Min(p => p.X), _world.Max(p => p.X));
        var (top, bottom) = (_world.Min(p => p.Y), _world.Max(p => p.Y));
        _center = ((left + right) / 2, (top + bottom) / 2);
        var zoom = 0;
        while (zoom < FitMaxZoom && (right - left) * WebMercator.TileSize * (2 << zoom) <= _size.Width * 0.9 && (bottom - top) * WebMercator.TileSize * (2 << zoom) <= _size.Height * 0.9)
        {
            zoom++;
        }

        Zoom = zoom;
        Redraw();
    }

    private void Redraw() => Revision++;

    /// <summary>The tiles of the visible layers that cover the map, bottom layer first (a layer past its closest zoom shows its closest tiles enlarged; before its farthest zoom, nothing).</summary>
    public IReadOnlyList<MapTile> Tiles()
    {
        var tiles = new List<MapTile>();
        var (halfWidth, halfHeight) = (_size.Width / 2 / Scale, _size.Height / 2 / Scale);
        foreach (var layer in Settings.Layers.Where(l => l.Visible && Zoom >= l.MinZoom))
        {
            var z = Math.Min(Zoom, layer.MaxZoom);
            var side = 1.0 / (1 << z);
            foreach (var (x, y) in WebMercator.Tiles(z, _center.X - halfWidth, _center.Y - halfHeight, _center.X + halfWidth, _center.Y + halfHeight))
            {
                var corner = new Point(((x * side) - _center.X) * Scale, ((y * side) - _center.Y) * Scale) + new Point(_size.Width / 2, _size.Height / 2);
                tiles.Add(new MapTile(layer, z, x, y, new Rect(corner, new Size(side * Scale, side * Scale))));
            }
        }

        return tiles;
    }

    /// <summary>The picture of a tile if it has arrived; otherwise it is fetched, and the map drawn again when it comes.</summary>
    public Bitmap? TileImage(MapTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        var cache = _services.Tiles;
        var image = cache.Get(tile.Layer, tile.Z, tile.X, tile.Y);
        if (image is null)
        {
            cache.Request(tile.Layer, tile.Z, tile.X, tile.Y, () => Dispatcher.UIThread.Post(Redraw));
        }

        return image;
    }
}
