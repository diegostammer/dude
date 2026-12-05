using System.Globalization;
using Dude.Sdk.Dialects;
using Dude.Sdk.Sessions;

namespace Dude.Tools.Import;

/// <summary>
/// The type a copied column gets in a table created on another engine: MySQL's, PostgreSQL's and SQL Server's types in
/// each other's names, keeping lengths, precision and scale. On the same engine the source's type is kept (on MySQL and
/// SQL Server with the length or precision their results leave out).
/// </summary>
public static class TypeMapping
{
    private const string MySqlName = "MySQL";

    private const string SqlServerName = TSqlDialect.DialectName;

    /// <summary>The type of <paramref name="column"/> (read with <paramref name="from"/>) for a table created with <paramref name="to"/>.</summary>
    public static string Translate(ColumnInfo column, SqlDialect from, SqlDialect to)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var type = column.TypeName.ToLowerInvariant().Trim();
        if (from.Name == to.Name)
        {
            return to.Name switch
            {
                MySqlName => MySqlSized(column, type),
                SqlServerName => SqlServerSized(column, type),
                _ => column.TypeName,
            };
        }

        if (from.Name == SqlServerName)
        {
            return to.Name == MySqlName ? SqlServerToMySql(column, type) : SqlServerToPostgres(column, type);
        }

        return to.Name == SqlServerName ? ToSqlServer(column, type, from.Name == MySqlName)
            : to.Name == MySqlName ? ToMySql(column, type) : ToPostgres(column, type);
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

    private static string Exact(ColumnInfo column, string name, string otherwise, int maxPrecision = 65) =>
        column.Precision is > 0 and var precision && precision <= maxPrecision && column.Scale is >= 0 and var scale && scale <= precision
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

    // ---- SQL Server ----------------------------------------------------------------------------

    /// <summary>SQL Server's sized types: the longest length written out, and the type for longer values.</summary>
    private static readonly Dictionary<string, (int Most, string Max)> SqlServerLengths = new(StringComparer.Ordinal)
    {
        ["varchar"] = (8000, "varchar(max)"),
        ["varbinary"] = (8000, "varbinary(max)"),
        ["char"] = (8000, "varchar(max)"),
        ["binary"] = (8000, "varbinary(max)"),
        ["nvarchar"] = (4000, "nvarchar(max)"),
        ["nchar"] = (4000, "nvarchar(max)"),
    };

    private static readonly HashSet<string> SqlServerFractions = new(StringComparer.Ordinal) { "datetime2", "datetimeoffset", "time" };

    /// <summary>A SQL Server result type with the length, precision or fractional seconds CREATE TABLE needs (results name "nvarchar", not "nvarchar(20)").</summary>
    private static string SqlServerSized(ColumnInfo column, string type) =>
        SqlServerLengths.TryGetValue(type, out var sized) ? column.Length is > 0 and var length && length <= sized.Most ? SizedOrMax(type, length, sized.Most) : sized.Max
        : type is "decimal" or "numeric" ? Exact(column, type, "decimal(38,10)", 38)
        : SqlServerFractions.Contains(type) ? Fraction(type, column.Scale)

        // A row version is the server's to set: the copy keeps its bytes.
        : type is "timestamp" or "rowversion" ? "binary(8)"
        : column.TypeName;

    private static string SizedOrMax(string name, int? length, int most) =>
        length is > 0 and var size && size <= most ? string.Create(CultureInfo.InvariantCulture, $"{name}({size})") : name + "(max)";

    private static string Fraction(string name, int? scale) =>
        scale is >= 0 and <= 7 ? string.Create(CultureInfo.InvariantCulture, $"{name}({scale})") : name;

    /// <summary>MySQL and PostgreSQL types SQL Server has one type for, whatever their size.</summary>
    private static readonly Dictionary<string, string> SqlServerNames = new(StringComparer.Ordinal)
    {
        ["bool"] = "bit",
        ["boolean"] = "bit",
        ["int2"] = "smallint",
        ["smallint"] = "smallint",
        ["int4"] = "int",
        ["integer"] = "int",
        ["serial"] = "int",
        ["int8"] = "bigint",
        ["bigint"] = "bigint",
        ["bigserial"] = "bigint",
        ["float4"] = "real",
        ["real"] = "real",
        ["float8"] = "float",
        ["double precision"] = "float",
        ["double"] = "float",
        ["money"] = "money",
        ["date"] = "date",
        ["datetime"] = "datetime2",
        ["timestamp"] = "datetime2",
        ["timestamp without time zone"] = "datetime2",
        ["timestamptz"] = "datetimeoffset",
        ["timestamp with time zone"] = "datetimeoffset",
        ["time"] = "time",
        ["time without time zone"] = "time",
        ["year"] = "smallint",
        ["bit"] = "bigint",
        ["uuid"] = "uniqueidentifier",
        ["xml"] = "xml",
        ["bytea"] = "varbinary(max)",
        ["tinyblob"] = "varbinary(max)",
        ["blob"] = "varbinary(max)",
        ["mediumblob"] = "varbinary(max)",
        ["longblob"] = "varbinary(max)",
        ["geometry"] = "varbinary(max)",
        ["point"] = "varbinary(max)",
        ["linestring"] = "varbinary(max)",
        ["polygon"] = "varbinary(max)",
        ["multipoint"] = "varbinary(max)",
        ["multilinestring"] = "varbinary(max)",
        ["multipolygon"] = "varbinary(max)",
        ["geometrycollection"] = "varbinary(max)",
        ["geomcollection"] = "varbinary(max)",
    };

    /// <summary>MySQL integers in SQL Server: (signed, unsigned). MySQL's TINYINT is signed (SQL Server's is not); unsigned values need the next bigger type.</summary>
    private static readonly Dictionary<string, (string Signed, string Unsigned)> SqlServerIntegers = new(StringComparer.Ordinal)
    {
        ["tinyint"] = ("smallint", "tinyint"),
        ["smallint"] = ("smallint", "int"),
        ["mediumint"] = ("int", "int"),
        ["int"] = ("int", "bigint"),
        ["integer"] = ("int", "bigint"),
        ["bigint"] = ("bigint", "decimal(20,0)"),
    };

    /// <summary>A MySQL or PostgreSQL type for SQL Server: text in Unicode types, JSON and arrays as text, unsigned integers one size up.</summary>
    private static string ToSqlServer(ColumnInfo column, string type, bool fromMySql)
    {
        var name = type.Split('(', ' ')[0];
        var unsigned = type.Contains("unsigned", StringComparison.Ordinal);
        if (column.ClrType == typeof(bool))
        {
            return "bit";
        }

        if (fromMySql && SqlServerIntegers.TryGetValue(name, out var integer))
        {
            return unsigned ? integer.Unsigned : integer.Signed;
        }

        if (fromMySql && name is "float" or "real")
        {
            return name == "float" ? "real" : "float"; // MySQL's REAL is a double
        }

        if (fromMySql && name == "time")
        {
            return "time"; // values past a day do not fit, as in PostgreSQL's interval they would
        }

        if (fromMySql && name is "binary" or "varbinary")
        {
            return SizedOrMax("varbinary", column.Length, 8000);
        }

        return SqlServerNames.TryGetValue(type, out var fixedName) || SqlServerNames.TryGetValue(name, out fixedName) ? fixedName
            : type.EndsWith("[]", StringComparison.Ordinal) ? "nvarchar(max)"
            : name is "numeric" or "decimal" ? Exact(column, "decimal", "decimal(38,10)", 38)
            : name is "character" or "bpchar" or "char" && !type.StartsWith("character varying", StringComparison.Ordinal)
                ? column.Length is > 0 and <= 4000 ? SizedOrMax("nchar", column.Length, 4000) : "nvarchar(max)"
            : name is "varchar" or "character" ? SizedOrMax("nvarchar", column.Length, 4000)
            : "nvarchar(max)";
    }

    /// <summary>SQL Server types PostgreSQL has one type for, whatever their size.</summary>
    private static readonly Dictionary<string, string> PostgresFromSqlServer = new(StringComparer.Ordinal)
    {
        ["bit"] = "boolean",
        ["tinyint"] = "smallint",
        ["smallint"] = "smallint",
        ["int"] = "integer",
        ["bigint"] = "bigint",
        ["real"] = "real",
        ["float"] = "double precision",
        ["money"] = "numeric(19,4)",
        ["smallmoney"] = "numeric(10,4)",
        ["date"] = "date",
        ["datetime"] = "timestamp",
        ["datetime2"] = "timestamp",
        ["smalldatetime"] = "timestamp",
        ["datetimeoffset"] = "timestamp with time zone",
        ["time"] = "time",
        ["uniqueidentifier"] = "uuid",
        ["xml"] = "xml",
        ["binary"] = "bytea",
        ["varbinary"] = "bytea",
        ["image"] = "bytea",
        ["timestamp"] = "bytea",
        ["rowversion"] = "bytea",
    };

    /// <summary>A SQL Server type for PostgreSQL: geography, geometry and hierarchyid come as their text.</summary>
    private static string SqlServerToPostgres(ColumnInfo column, string type) =>
        PostgresFromSqlServer.TryGetValue(type, out var name) ? name
        : type is "decimal" or "numeric" ? Exact(column, "numeric", "numeric", 38)
        : type is "char" or "nchar" ? Sized("char", column.Length is <= 4000 ? column.Length : null, "text")
        : type is "varchar" or "nvarchar" ? Sized("varchar", column.Length, "text")
        : "text";

    /// <summary>SQL Server types MySQL has one type for, whatever their size.</summary>
    private static readonly Dictionary<string, string> MySqlFromSqlServer = new(StringComparer.Ordinal)
    {
        ["bit"] = "boolean",
        ["tinyint"] = "tinyint unsigned",
        ["smallint"] = "smallint",
        ["int"] = "int",
        ["bigint"] = "bigint",
        ["real"] = "float",
        ["float"] = "double",
        ["money"] = "decimal(19,4)",
        ["smallmoney"] = "decimal(10,4)",
        ["date"] = "date",
        ["datetime"] = "datetime(6)",
        ["datetime2"] = "datetime(6)",
        ["smalldatetime"] = "datetime(6)",
        ["datetimeoffset"] = "datetime(6)",
        ["time"] = "time(6)",
        ["uniqueidentifier"] = "char(36)",
        ["image"] = "longblob",
        ["timestamp"] = "binary(8)",
        ["rowversion"] = "binary(8)",
    };

    /// <summary>A SQL Server type for MySQL: Unicode text in MySQL's text types, geography, geometry and hierarchyid as their text.</summary>
    private static string SqlServerToMySql(ColumnInfo column, string type) =>
        MySqlFromSqlServer.TryGetValue(type, out var name) ? name
        : type is "decimal" or "numeric" ? Exact(column, "decimal", "decimal(38,10)")
        : type is "char" or "nchar" ? Sized("char", column.Length is <= 255 ? column.Length : null, "longtext")
        : type is "varchar" or "nvarchar" ? Sized("varchar", column.Length, "longtext")
        : type is "binary" or "varbinary" ? Sized("varbinary", column.Length, "longblob")
        : "longtext";
}
