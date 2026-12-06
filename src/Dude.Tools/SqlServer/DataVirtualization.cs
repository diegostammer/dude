using System.Globalization;
using System.Text;

namespace Dude.Tools.SqlServer;

/// <summary>A kind of source PolyBase reads: its LOCATION prefix, whether it holds files, and the oldest major version that has it.</summary>
public sealed record ExternalSourceKind(string Name, string Prefix, bool Files, int MinMajor, string Identity = "")
{
    public override string ToString() => Name;
}

/// <summary>
/// SQL Server data virtualization (PolyBase) as T-SQL: the 'polybase enabled' setting, the database master key and
/// scoped credential a source signs in with, external data sources over object storage (S3-compatible, Azure Storage)
/// and over other databases (SQL Server, Oracle, Teradata, MongoDB, ODBC), file formats, external tables and files
/// queried in place with OPENROWSET.
/// </summary>
public static class DataVirtualization
{
    public static IReadOnlyList<ExternalSourceKind> Kinds { get; } =
    [
        new("S3", "s3://", Files: true, MinMajor: 16, Identity: "S3 Access Key"),
        new("Azure Storage", "abs://", Files: true, MinMajor: 16, Identity: "Shared Access Signature"),
        new("SQL Server", "sqlserver://", Files: false, MinMajor: 15),
        new("Oracle", "oracle://", Files: false, MinMajor: 15),
        new("Teradata", "teradata://", Files: false, MinMajor: 15),
        new("MongoDB", "mongodb://", Files: false, MinMajor: 15),
        new("ODBC", "odbc://", Files: false, MinMajor: 15),
    ];

    /// <summary>The kinds a server of a major version offers.</summary>
    public static IReadOnlyList<ExternalSourceKind> KindsFor(int major) => [.. Kinds.Where(k => k.MinMajor <= major)];

    public static ExternalSourceKind Kind(string name) => Kinds.First(k => k.Name == name);

    /// <summary>The file formats DUDE writes.</summary>
    public static IReadOnlyList<string> FormatTypes { get; } = ["DELIMITEDTEXT", "PARQUET"];

    /// <summary>Whether PolyBase is installed (Yes or No) and enabled (1 or 0).</summary>
    public const string StateQuery = """
        SELECT CASE WHEN SERVERPROPERTY('IsPolyBaseInstalled') = 1 THEN 'Yes' ELSE 'No' END,
          ISNULL((SELECT CAST(value_in_use AS int) FROM sys.configurations WHERE name = N'polybase enabled'), 0)
        """;

    /// <summary>PolyBase on or off (the service needs a restart to see it).</summary>
    public static string Enable(bool on) => $"EXEC sp_configure N'polybase enabled', {(on ? 1 : 0)};\nRECONFIGURE;";

    /// <summary>A database master key, which credentials are encrypted with, made when the database has none.</summary>
    public static string MasterKey(string password) =>
        $"IF NOT EXISTS (SELECT 1 FROM sys.symmetric_keys WHERE name = N'##MS_DatabaseMasterKey##')\n  CREATE MASTER KEY ENCRYPTION BY PASSWORD = {TSql.Literal(password)};";

    /// <summary>A database scoped credential: who a source signs in as, and the secret.</summary>
    public static string Credential(string name, string identity, string secret) =>
        $"CREATE DATABASE SCOPED CREDENTIAL {TSql.Name(name)} WITH IDENTITY = {TSql.Literal(identity)}, SECRET = {TSql.Literal(secret)};";

    /// <summary>
    /// An external data source: the kind's prefix and the address (host:port, or the container of Azure Storage), the
    /// credential, the connection options of a database source and pushdown switched off when asked.
    /// </summary>
    public static string DataSource(string name, ExternalSourceKind kind, string address, string credential, string options = "", bool pushdown = true)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(options);
        var location = address.Trim();
        var sql = new StringBuilder($"CREATE EXTERNAL DATA SOURCE {TSql.Name(name)} WITH (LOCATION = {TSql.Literal(location.Contains("://", StringComparison.Ordinal) ? location : kind.Prefix + location)}");
        if (credential.Length > 0)
        {
            sql.Append(CultureInfo.InvariantCulture, $", CREDENTIAL = {TSql.Name(credential)}");
        }

        if (!kind.Files && options.Trim().Length > 0)
        {
            sql.Append(CultureInfo.InvariantCulture, $", CONNECTION_OPTIONS = {TSql.Literal(options.Trim())}");
        }

        if (!kind.Files && !pushdown)
        {
            sql.Append(", PUSHDOWN = OFF");
        }

        return sql.Append(");").ToString();
    }

    /// <summary>A file format: delimited text (field terminator, string delimiter, first row, encoding) or Parquet.</summary>
    public static string FileFormat(string name, string type, string fieldTerminator = ",", string stringDelimiter = "", int firstRow = 1, string encoding = "UTF8")
    {
        ArgumentNullException.ThrowIfNull(fieldTerminator);
        ArgumentNullException.ThrowIfNull(stringDelimiter);
        if (type != "DELIMITEDTEXT")
        {
            return $"CREATE EXTERNAL FILE FORMAT {TSql.Name(name)} WITH (FORMAT_TYPE = {type});";
        }

        var options = new List<string> { $"FIELD_TERMINATOR = {Plain(fieldTerminator)}" };
        if (stringDelimiter.Length > 0)
        {
            options.Add($"STRING_DELIMITER = {Plain(stringDelimiter)}");
        }

        if (firstRow > 1)
        {
            options.Add($"FIRST_ROW = {firstRow.ToString(CultureInfo.InvariantCulture)}");
        }

        options.Add($"ENCODING = {Plain(encoding)}");
        return $"CREATE EXTERNAL FILE FORMAT {TSql.Name(name)} WITH (FORMAT_TYPE = DELIMITEDTEXT, FORMAT_OPTIONS ({string.Join(", ", options)}));";
    }

    /// <summary>
    /// An external table: its columns ("id int, name nvarchar(50)"), where its rows are in the source (a file or
    /// folder of object storage, or database.schema.table of a database) and, over files, their format.
    /// </summary>
    public static string Table(string qualifiedName, string columns, string location, string source, string? fileFormat = null)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var format = string.IsNullOrEmpty(fileFormat) ? string.Empty : $", FILE_FORMAT = {TSql.Name(fileFormat)}";
        return $"CREATE EXTERNAL TABLE {qualifiedName} ({columns.Trim()})\nWITH (LOCATION = {TSql.Literal(location)}, DATA_SOURCE = {TSql.Name(source)}{format});";
    }

    /// <summary>The first rows of an external table (read from its source).</summary>
    public static string Preview(string qualifiedName) => $"SELECT TOP (100) * FROM {qualifiedName};";

    /// <summary>
    /// Files of an object storage source read in place: CSV (from a row on, with the columns given) or Parquet (whose
    /// columns the file names; the columns given narrow them).
    /// </summary>
    public static string OpenRowset(string source, string path, string format, int firstRow, string columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var csv = format == "CSV";
        var first = csv && firstRow > 1 ? $", FIRSTROW = {firstRow.ToString(CultureInfo.InvariantCulture)}" : string.Empty;
        var with = columns.Trim().Length > 0 ? $" WITH ({columns.Trim()})" : string.Empty;
        return $"SELECT TOP (100) * FROM OPENROWSET(BULK {TSql.Literal(path)}, DATA_SOURCE = {TSql.Literal(source)}, FORMAT = '{format}'{first}){with} AS r;";
    }

    public static string DropTable(string qualifiedName) => $"DROP EXTERNAL TABLE {qualifiedName};";

    public static string DropDataSource(string name) => $"DROP EXTERNAL DATA SOURCE {TSql.Name(name)};";

    public static string DropFileFormat(string name) => $"DROP EXTERNAL FILE FORMAT {TSql.Name(name)};";

    public static string DropCredential(string name) => $"DROP DATABASE SCOPED CREDENTIAL {TSql.Name(name)};";

    private static string Plain(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";
}
