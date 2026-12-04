using System.Text.Json;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>
/// Metadata of PostgreSQL's system catalogs (pg_catalog, information_schema) shipped with DUDE, so that completion and
/// the explorer know them without reading them from the server.
/// </summary>
public static class BundledCatalogs
{
    /// <summary>Property marking a schema built from the bundled metadata (its value: the PostgreSQL major version).</summary>
    public const string Marker = "dude.bundled";

    private const string Asset = "avares://Dude.App/Assets/Catalogs/postgresql.json";

    private static readonly Lazy<JsonDocument> Document = new(() =>
    {
        using var stream = Avalonia.Platform.AssetLoader.Open(new Uri(Asset));
        return JsonDocument.Parse(stream);
    });

    /// <summary>The PostgreSQL major version the metadata was taken from.</summary>
    public static int Version => Document.Value.RootElement.GetProperty("version").GetInt32();

    /// <summary>The catalogs the metadata holds.</summary>
    public static IReadOnlyList<string> Names { get; } = ["information_schema", "pg_catalog"];

    /// <summary>A new schema object holding a catalog's tables, views and routines; null for an unknown catalog.</summary>
    public static DbObject? Schema(string name)
    {
        foreach (var schema in Document.Value.RootElement.GetProperty("schemas").EnumerateArray().Where(s => s.GetProperty("name").GetString() == name))
        {
            var result = new DbObject(ObjectKind.Schema, name) { IsSystem = true, Level = IntrospectionLevel.NoSources, Comment = null };
            result.Properties[Marker] = Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var relation in schema.GetProperty("relations").EnumerateArray())
            {
                var node = result.Add(new DbObject(Enum.Parse<ObjectKind>(relation.GetProperty("k").GetString()!), relation.GetProperty("n").GetString()!) { IsSystem = true });
                var position = 0;
                foreach (var column in relation.GetProperty("c").EnumerateArray())
                {
                    node.Add(new DbObject(ObjectKind.Column, column[0].GetString()!) { Column = new ColumnDetails(column[1].GetString()!, column[2].GetBoolean(), ++position) });
                }
            }

            foreach (var routine in schema.GetProperty("routines").EnumerateArray())
            {
                var kind = routine[3].GetString() switch
                {
                    "p" => ObjectKind.Procedure,
                    "a" => ObjectKind.Aggregate,
                    _ => ObjectKind.Function,
                };
                result.Add(new DbObject(kind, routine[0].GetString()!) { IsSystem = true, Routine = new RoutineDetails(routine[1].GetString()!, routine[2].GetString()) });
            }

            return result;
        }

        return null;
    }
}
