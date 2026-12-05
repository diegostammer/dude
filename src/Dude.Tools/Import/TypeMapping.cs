using System.Globalization;
using Dude.Sdk.Dialects;
using Dude.Sdk.Sessions;

namespace Dude.Tools.Import;

/// <summary>
/// The type a copied column gets in a table created on another engine: MySQL's types in PostgreSQL's names and the
/// other way round, keeping lengths, precision and scale. On the same engine the source's type is kept (on MySQL with the
/// length or precision its results leave out).
/// </summary>
public static class TypeMapping
{
    /// <summary>The type of <paramref name="column"/> (read with <paramref name="from"/>) for a table created with <paramref name="to"/>.</summary>
    public static string Translate(ColumnInfo column, SqlDialect from, SqlDialect to)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var type = column.TypeName.ToLowerInvariant().Trim();
        return from.Name != to.Name ? to.Name == "MySQL" ? ToMySql(column, type) : ToPostgres(column, type)
            : to.Name == "MySQL" ? MySqlSized(column, type)
            : column.TypeName;
    }

    /// <summary>A MySQL result type with the length or precision MySQL's CREATE TABLE needs (results name "varchar", not "varchar(20)").</summary>
    private static string MySqlSized(ColumnInfo column, string type) => type switch
    {
        "varchar" or "varbinary" => Sized(type, column.Length, type == "varchar" ? "longtext" : "longblob"),
        "char" or "binary" => Sized(type, column.Length is <= 255 ? column.Length : null, type == "char" ? "longtext" : "longblob"),
        "decimal" or "numeric" => Exact(column, "decimal", "decimal(38,10)"),
        _ => column.TypeName,
    };

    private static string Sized(string name, int? length, string otherwise) =>
        length is > 0 and <= 16383 ? string.Create(CultureInfo.InvariantCulture, $"{name}({length})") : otherwise;

    private static string Exact(ColumnInfo column, string name, string otherwise) =>
        column.Precision is > 0 and <= 65 and var precision && column.Scale is >= 0 and var scale && scale <= precision
            ? string.Create(CultureInfo.InvariantCulture, $"{name}({precision},{scale})")
            : otherwise;

    /// <summary>A PostgreSQL (or other standard) type for MySQL.</summary>
    private static string ToMySql(ColumnInfo column, string type) => type switch
    {
        _ when type.EndsWith("[]", StringComparison.Ordinal) => "json",
        "bool" or "boolean" => "boolean",
        "int2" or "smallint" => "smallint",
        "int4" or "integer" or "int" or "serial" => "int",
        "int8" or "bigint" or "bigserial" => "bigint",
        _ when type.StartsWith("numeric", StringComparison.Ordinal) || type.StartsWith("decimal", StringComparison.Ordinal) => Exact(column, "decimal", "decimal(38,10)"),
        "float4" or "real" => "float",
        "float8" or "double precision" => "double",
        _ when type.StartsWith("character varying", StringComparison.Ordinal) || type.StartsWith("varchar", StringComparison.Ordinal) => Sized("varchar", column.Length, "longtext"),
        _ when type.StartsWith("character", StringComparison.Ordinal) || type.StartsWith("bpchar", StringComparison.Ordinal) || type.StartsWith("char", StringComparison.Ordinal) => Sized("char", column.Length is <= 255 ? column.Length : null, "longtext"),
        "bytea" => "longblob",
        "date" => "date",
        _ when type.StartsWith("timestamp", StringComparison.Ordinal) => "datetime(6)",
        _ when type.StartsWith("time", StringComparison.Ordinal) => "time(6)",
        "uuid" => "char(36)",
        "json" or "jsonb" => "json",
        _ => "longtext",
    };

    /// <summary>A MySQL type for PostgreSQL.</summary>
    private static string ToPostgres(ColumnInfo column, string type)
    {
        var name = type.Split('(', ' ')[0];
        var unsigned = type.Contains("unsigned", StringComparison.Ordinal);
        return name switch
        {
            _ when column.ClrType == typeof(bool) => "boolean",
            "tinyint" => "smallint",
            "smallint" => unsigned ? "integer" : "smallint",
            "mediumint" => "integer",
            "int" or "integer" => unsigned ? "bigint" : "integer",
            "bigint" => unsigned ? "numeric(20)" : "bigint",
            "decimal" or "numeric" => Exact(column, "numeric", "numeric"),
            "float" => "real",
            "double" or "real" => "double precision",
            "char" => Sized("char", column.Length, "text"),
            "varchar" => Sized("varchar", column.Length, "text"),
            "binary" or "varbinary" or "tinyblob" or "blob" or "mediumblob" or "longblob" or "geometry" or "point" or "linestring" or "polygon"
                or "multipoint" or "multilinestring" or "multipolygon" or "geometrycollection" or "geomcollection" => "bytea",
            "date" => "date",
            "datetime" or "timestamp" => "timestamp",
            "time" => "interval",
            "year" => "smallint",
            "bit" => "bigint",
            "json" => "jsonb",
            _ => "text",
        };
    }
}
