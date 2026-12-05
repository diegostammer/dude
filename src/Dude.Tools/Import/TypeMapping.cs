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

    /// <summary>PostgreSQL (and standard) names MySQL has a type for as they are.</summary>
    private static readonly Dictionary<string, string> MySqlNames = new(StringComparer.Ordinal)
    {
        ["bool"] = "boolean",
        ["boolean"] = "boolean",
        ["int2"] = "smallint",
        ["smallint"] = "smallint",
        ["int4"] = "int",
        ["integer"] = "int",
        ["int"] = "int",
        ["serial"] = "int",
        ["int8"] = "bigint",
        ["bigint"] = "bigint",
        ["bigserial"] = "bigint",
        ["float4"] = "float",
        ["real"] = "float",
        ["float8"] = "double",
        ["double precision"] = "double",
        ["bytea"] = "longblob",
        ["date"] = "date",
        ["uuid"] = "char(36)",
        ["json"] = "json",
        ["jsonb"] = "json",
    };

    /// <summary>MySQL types PostgreSQL has one type for, whatever their size.</summary>
    private static readonly Dictionary<string, string> PostgresNames = new(StringComparer.Ordinal)
    {
        ["tinyint"] = "smallint",
        ["mediumint"] = "integer",
        ["float"] = "real",
        ["double"] = "double precision",
        ["real"] = "double precision",
        ["date"] = "date",
        ["datetime"] = "timestamp",
        ["timestamp"] = "timestamp",
        ["time"] = "interval",
        ["year"] = "smallint",
        ["bit"] = "bigint",
        ["json"] = "jsonb",
        ["binary"] = "bytea",
        ["varbinary"] = "bytea",
        ["tinyblob"] = "bytea",
        ["blob"] = "bytea",
        ["mediumblob"] = "bytea",
        ["longblob"] = "bytea",
        ["geometry"] = "bytea",
        ["point"] = "bytea",
        ["linestring"] = "bytea",
        ["polygon"] = "bytea",
        ["multipoint"] = "bytea",
        ["multilinestring"] = "bytea",
        ["multipolygon"] = "bytea",
        ["geometrycollection"] = "bytea",
        ["geomcollection"] = "bytea",
    };

    /// <summary>MySQL integers whose unsigned range needs the next bigger PostgreSQL type: (signed, unsigned).</summary>
    private static readonly Dictionary<string, (string Signed, string Unsigned)> PostgresIntegers = new(StringComparer.Ordinal)
    {
        ["smallint"] = ("smallint", "integer"),
        ["int"] = ("integer", "bigint"),
        ["integer"] = ("integer", "bigint"),
        ["bigint"] = ("bigint", "numeric(20)"),
    };

    private static bool StartsWithAny(string type, params string[] prefixes) => prefixes.Any(p => type.StartsWith(p, StringComparison.Ordinal));

    /// <summary>A PostgreSQL (or other standard) type for MySQL.</summary>
    private static string ToMySql(ColumnInfo column, string type)
    {
        if (type.EndsWith("[]", StringComparison.Ordinal))
        {
            return "json";
        }

        if (MySqlNames.TryGetValue(type, out var name))
        {
            return name;
        }

        return StartsWithAny(type, "numeric", "decimal") ? Exact(column, "decimal", "decimal(38,10)")
            : StartsWithAny(type, "character varying", "varchar") ? Sized("varchar", column.Length, "longtext")
            : StartsWithAny(type, "character", "bpchar", "char") ? Sized("char", column.Length is <= 255 ? column.Length : null, "longtext")
            : type.StartsWith("timestamp", StringComparison.Ordinal) ? "datetime(6)"
            : type.StartsWith("time", StringComparison.Ordinal) ? "time(6)"
            : "longtext";
    }

    /// <summary>A MySQL type for PostgreSQL.</summary>
    private static string ToPostgres(ColumnInfo column, string type)
    {
        var name = type.Split('(', ' ')[0];
        if (column.ClrType == typeof(bool))
        {
            return "boolean";
        }

        if (PostgresIntegers.TryGetValue(name, out var integer))
        {
            return type.Contains("unsigned", StringComparison.Ordinal) ? integer.Unsigned : integer.Signed;
        }

        return PostgresNames.TryGetValue(name, out var fixedName) ? fixedName
            : name is "decimal" or "numeric" ? Exact(column, "numeric", "numeric")
            : name is "char" or "varchar" ? Sized(name, column.Length, "text")
            : "text";
    }
}
