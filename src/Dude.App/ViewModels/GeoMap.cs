using CommunityToolkit.Mvvm.ComponentModel;
using Dude.Tools.Values;

namespace Dude.App.ViewModels;

/// <summary>A row on a map: its shapes and its values as "column: value" lines for the popup.</summary>
public sealed record GeoFeature(IReadOnlyList<Shape> Shapes, IReadOnlyList<string> Lines);

/// <summary>
/// A map tab of rows (a snapshot of the rows chosen when it opened; it is not reopened with the session): their
/// spatial values or latitude/longitude points; pointing at or clicking a shape shows that row's values.
/// </summary>
public sealed partial class GeoMapViewModel : DudeDocument
{
    public const string KindName = "geomap";

    /// <summary>The feature of each shape, by the shape's index in <see cref="Shapes"/>.</summary>
    private readonly List<GeoFeature> _owners;

    public GeoMapViewModel(string title, string description, IReadOnlyList<GeoFeature> features)
        : base(KindName, $"{KindName}:{Guid.NewGuid():N}", title)
    {
        ArgumentNullException.ThrowIfNull(features);
        Description = description;
        Features = features;
        _owners = [.. features.SelectMany(f => f.Shapes.Select(_ => f))];
        Shapes = Draw(null);
    }

    /// <summary>Every map is its own tab (opening another map does not bring an earlier one back).</summary>
    public override string ObjectKey => Id;

    public string Description { get; }

    public IReadOnlyList<GeoFeature> Features { get; }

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
    public partial Avalonia.Point PopupAt { get; set; }

    /// <summary>The row shown in the popup: the clicked one, else the one under the pointer.</summary>
    public GeoFeature? Popup => (SelectedIndex ?? HoveredIndex) is { } index ? _owners[index] : null;

    public bool HasPopup => Popup is not null;

    partial void OnSelectedIndexChanged(int? value) => Shapes = Draw(value is { } index ? _owners[index] : null);

    /// <summary>The shapes, the selected row's shapes standing out.</summary>
    private List<MapShape> Draw(GeoFeature? selected) => [.. Features.SelectMany(f => f.Shapes.Select(s => new MapShape(s, f == selected)))];
}
