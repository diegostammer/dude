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
                TypeName = (column.DataTypeName ?? "unknown").ToLowerInvariant(),
                ClrType = column.DataType ?? typeof(object),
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

        return Truncate(value, maxValueLength);
    }

    /// <summary>
    /// Values .NET cannot hold: zero dates ('0000-00-00') and partial dates become their MySQL text, decimals beyond
    /// System.Decimal their exact digits; anything else is shown unreadable with the reason.
    /// </summary>
    private static object Fallback(MySqlDataReader reader, int ordinal, string typeName, Exception e)
    {
        try
        {
            return typeName switch
            {
                "date" => DateText(reader.GetMySqlDateTime(ordinal), time: false),
                "datetime" or "timestamp" => DateText(reader.GetMySqlDateTime(ordinal), time: true),
                _ => reader.GetMySqlDecimal(ordinal).ToString(),
            };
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
