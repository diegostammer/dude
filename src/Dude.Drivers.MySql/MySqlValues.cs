using System.Globalization;
using Dude.Sdk.Sessions;
using MySqlConnector;

namespace Dude.Drivers.MySql;

/// <summary>Result columns (with the source table of each, which editable results need) and row values.</summary>
internal static class MySqlValues
{
    public static async Task<IReadOnlyList<ColumnInfo>> ColumnsAsync(MySqlDataReader reader, CancellationToken cancellationToken)
    {
        var schema = await reader.GetColumnSchemaAsync(cancellationToken).ConfigureAwait(false);
        var columns = new List<ColumnInfo>(schema.Count);
        for (var i = 0; i < schema.Count; i++)
        {
            var column = schema[i];
            columns.Add(new ColumnInfo
            {
                Ordinal = i,
                Name = column.ColumnName,
                TypeName = TypeName((column as MySqlDbColumn)?.ProviderType, column.DataTypeName),
                ClrType = column.DataType == typeof(MySqlDateTime) ? typeof(DateTime) : column.DataType ?? typeof(object),
                IsNullable = column.AllowDBNull,
                Source = string.IsNullOrEmpty(column.BaseTableName) || string.IsNullOrEmpty(column.BaseColumnName)
                    ? null
                    : new ColumnSource(column.BaseSchemaName, column.BaseTableName, column.BaseColumnName),
                IsKey = column.IsKey == true,
                Length = column.ColumnSize is > 0 and < int.MaxValue ? column.ColumnSize : null,
                Precision = column.NumericPrecision,
                Scale = column.NumericScale,
            });
        }

        return columns;
    }

    /// <summary>The column's type as MySQL writes it: unsigned integers and binary strings are told apart from their signed and blob kin.</summary>
    internal static string TypeName(MySqlDbType? providerType, string? dataTypeName) => providerType switch
    {
        MySqlDbType.UByte => "tinyint unsigned",
        MySqlDbType.UInt16 => "smallint unsigned",
        MySqlDbType.UInt24 => "mediumint unsigned",
        MySqlDbType.UInt32 => "int unsigned",
        MySqlDbType.UInt64 => "bigint unsigned",
        MySqlDbType.Binary => "binary",
        MySqlDbType.VarBinary => "varbinary",
        _ => (dataTypeName ?? "unknown").ToLowerInvariant(),
    };

    public static object?[] ReadRow(MySqlDataReader reader, IReadOnlyList<ColumnInfo> columns, int maxValueLength)
    {
        var row = new object?[columns.Count];
        for (var i = 0; i < row.Length; i++)
        {
            row[i] = Read(reader, i, columns[i].TypeName, maxValueLength);
        }

        return row;
    }

    internal static object? Read(MySqlDataReader reader, int ordinal, string typeName, int maxValueLength)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        object value;
        try
        {
            value = reader.GetValue(ordinal);
        }
        catch (Exception e) when (e is InvalidCastException or OverflowException or FormatException or NotSupportedException)
        {
            return Fallback(reader, ordinal, typeName, e);
        }

        // Zero and partial dates ('0000-00-00', '2024-00-00') have no DateTime: they are shown as MySQL writes them.
        if (value is MySqlDateTime date)
        {
            return date.IsValidDateTime ? date.GetDateTime() : DateText(date, time: typeName != "date");
        }

        return Truncate(value, maxValueLength);
    }

    /// <summary>Values .NET cannot hold: decimals beyond System.Decimal become their exact digits; anything else is shown unreadable with the reason.</summary>
    private static object Fallback(MySqlDataReader reader, int ordinal, string typeName, Exception e)
    {
        try
        {
            return reader.GetMySqlDecimal(ordinal).ToString();
        }
        catch (Exception again) when (again is InvalidCastException or FormatException or OverflowException)
        {
            return new UnreadableValue(typeName, string.Empty, e.Message);
        }
    }

    internal static string DateText(MySqlDateTime value, bool time) =>
        time
            ? string.Create(CultureInfo.InvariantCulture, $"{value.Year:0000}-{value.Month:00}-{value.Day:00} {value.Hour:00}:{value.Minute:00}:{value.Second:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{value.Year:0000}-{value.Month:00}-{value.Day:00}");

    internal static object Truncate(object value, int maxValueLength) => maxValueLength switch
    {
        <= 0 => value,
        _ => value switch
        {
            string s when s.Length > maxValueLength => new TruncatedValue(s[..maxValueLength], s.Length),
            byte[] b when b.Length > maxValueLength => new TruncatedValue(b[..maxValueLength], b.Length),
            _ => value,
        },
    };
}
