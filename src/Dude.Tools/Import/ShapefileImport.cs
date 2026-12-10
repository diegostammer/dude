using System.Globalization;
using Dude.Sdk.Dialects;

namespace Dude.Tools.Import;

/// <summary>
/// Where and how a shapefile is loaded: the table (created or existing), its geometry column, the SRID, a spatial
/// index on a created table, whether the server takes an SRID on the column (MySQL 8) and wants longitude-latitude
/// axis order said (MySQL 8 with a geographic SRID), and the rows per INSERT.
/// </summary>
public sealed record ShapefileImportOptions(
    string Schema,
    string Table,
    string GeometryColumn = "shape",
    int Srid = 0,
    bool SpatialIndex = true,
    bool ColumnSrid = false,
    bool LongLatAxis = false,
    int BatchSize = 200);

/// <summary>The SQL that loads a shapefile into a table: CREATE TABLE for a new one, then batched INSERTs with ST_GeomFromText.</summary>
public static class ShapefileImport
{
    /// <summary>The name a new table's key column gets (unless an attribute already has it).</summary>
    public const string KeyColumn = "id";

    /// <summary>
    /// A CREATE TABLE for the shapefile: an auto-increment key, one column per attribute and the geometry column (NOT
    /// NULL with a spatial index, which needs it; with the SRID when the server takes one).
    /// </summary>
    public static string CreateTable(Shapefile file, SqlDialect dialect, ShapefileImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(options);
        var lines = new List<string>();
        if (!file.Fields.Any(f => string.Equals(f.Name, KeyColumn, StringComparison.OrdinalIgnoreCase)))
        {
            lines.Add($"{dialect.Quote(KeyColumn)} INT AUTO_INCREMENT PRIMARY KEY");
        }

        lines.AddRange(file.Fields.Select(f => $"{dialect.Quote(f.Name)} {f.SqlType}"));
        var srid = options.ColumnSrid ? string.Create(CultureInfo.InvariantCulture, $" SRID {options.Srid}") : string.Empty;
        lines.Add($"{dialect.Quote(options.GeometryColumn)} GEOMETRY{(options.SpatialIndex ? " NOT NULL" : string.Empty)}{srid}");
        if (options.SpatialIndex)
        {
            lines.Add($"SPATIAL INDEX ({dialect.Quote(options.GeometryColumn)})");
        }

        return $"CREATE TABLE {dialect.Qualify(options.Schema, options.Table)} (\n  {string.Join(",\n  ", lines)}\n)";
    }

    /// <summary>
    /// INSERT statements for the records, <see cref="ShapefileImportOptions.BatchSize"/> rows each. <paramref name="columns"/>
    /// names, per attribute, the table column it goes to (null: left out). Records without a shape are left out when
    /// <paramref name="skipEmpty"/> (a NOT NULL geometry column); otherwise their geometry is NULL.
    /// </summary>
    public static IReadOnlyList<string> Inserts(Shapefile file, SqlDialect dialect, ShapefileImportOptions options, IReadOnlyList<string?> columns, bool skipEmpty)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(columns);
        var used = columns.Select((c, i) => (Column: c, Index: i)).Where(x => x.Column is not null).ToList();
        var names = string.Join(", ", used.Select(x => dialect.Quote(x.Column!)).Append(dialect.Quote(options.GeometryColumn)));
        var axis = options.LongLatAxis ? ", 'axis-order=long-lat'" : string.Empty;
        string Shape(string? wkt) => wkt is null ? "NULL" : string.Create(CultureInfo.InvariantCulture, $"ST_GeomFromText({dialect.Literal(wkt)}, {options.Srid}{axis})");
        var rows = file.Records.Where(r => !skipEmpty || r.Wkt is not null)
            .Select(r => "(" + string.Join(", ", used.Select(x => dialect.Literal(r.Values[x.Index])).Append(Shape(r.Wkt))) + ")")
            .ToList();
        return [.. rows.Chunk(Math.Max(1, options.BatchSize)).Select(batch => $"INSERT INTO {dialect.Qualify(options.Schema, options.Table)} ({names}) VALUES\n{string.Join(",\n", batch)}")];
    }

    /// <summary>For each attribute, the column of an existing table with its name (case aside), or null when the table has none.</summary>
    public static IReadOnlyList<string?> MatchColumns(Shapefile file, IReadOnlyList<string> tableColumns, string geometryColumn)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(tableColumns);
        return [.. file.Fields.Select(f => tableColumns.FirstOrDefault(c => string.Equals(c, f.Name, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(c, geometryColumn, StringComparison.OrdinalIgnoreCase)))];
    }
}
