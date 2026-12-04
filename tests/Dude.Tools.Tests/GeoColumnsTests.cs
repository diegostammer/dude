using Dude.Sdk.Sessions;
using Dude.Tools.Values;
using Shouldly;

namespace Dude.Tools.Tests;

public sealed class GeoColumnsTests
{
    private static ColumnInfo Col(int ordinal, string name, Type type, string typeName = "numeric") => new() { Ordinal = ordinal, Name = name, TypeName = typeName, ClrType = type };

    [Fact]
    public void Latitude_and_longitude_columns_are_found_by_name_and_type()
    {
        GeoColumns.LatitudeLongitude([Col(0, "id", typeof(int)), Col(1, "Lat", typeof(double)), Col(2, "lng", typeof(decimal))]).ShouldBe((1, 2));
        GeoColumns.LatitudeLongitude([Col(0, "home_latitude", typeof(float)), Col(1, "home_lon", typeof(double))]).ShouldBe((0, 1));
        GeoColumns.LatitudeLongitude([Col(0, "latitude", typeof(string), "text"), Col(1, "longitude", typeof(double))]).ShouldBeNull();
        GeoColumns.LatitudeLongitude([Col(0, "lat", typeof(double))]).ShouldBeNull();
        GeoColumns.LatitudeLongitude([Col(0, "x", typeof(double)), Col(1, "lon", typeof(double))]).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => GeoColumns.LatitudeLongitude(null!));
    }

    [Fact]
    public void Spatial_types_and_points_from_coordinates()
    {
        GeoColumns.IsSpatial(Col(0, "g", typeof(byte[]), "geometry(Point,4326)")).ShouldBeTrue();
        GeoColumns.IsSpatial(Col(0, "g", typeof(string), "GEOGRAPHY")).ShouldBeTrue();
        GeoColumns.IsSpatial(Col(0, "g", typeof(string), "text")).ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => GeoColumns.IsSpatial(null!));
        GeoColumns.Point(48.85, 2.35m)!.Parts[0][0].ShouldBe((2.35, 48.85));
        GeoColumns.Point(null, 2).ShouldBeNull();
        GeoColumns.Point(1, "east").ShouldBeNull();
        GeoColumns.Point(91, 0).ShouldBeNull();
        GeoColumns.Point(0, -181).ShouldBeNull();
    }
}
