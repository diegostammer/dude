using System.Data.Common;
using Dude.Sdk.Sessions;
using Microsoft.Data.SqlClient;

namespace Dude.Drivers.SqlServer;

/// <summary>A result's visible columns and where each one is in the reader (key information adds hidden key columns).</summary>
internal sealed record ResultShape(IReadOnlyList<ColumnInfo> Columns, IReadOnlyList<int> Ordinals);

/// <summary>Result columns (with the source table of each, which editable results need) and row values.</summary>
internal static class SqlServerValues
{
    public static ResultShape Shape(IReadOnlyList<DbColumn> schema)
    {
        var columns = new List<ColumnInfo>(schema.Count);
        var ordinals = new List<int>(schema.Count);
        for (var i = 0; i < schema.Count; i++)
        {
            var column = schema[i];
            if (column.IsHidden == true)
            {
                continue;
            }

            ordinals.Add(i);
            columns.Add(Column(column, columns.Count));
        }

        return new ResultShape(columns, ordinals);
    }

    internal static ColumnInfo Column(DbColumn column, int ordinal) => new()
    {
        Ordinal = ordinal,
        Name = column.ColumnName,
        TypeName = TypeName(column.DataTypeName),
        ClrType = column.DataType ?? typeof(object),
        IsNullable = column.AllowDBNull,
        Source = string.IsNullOrEmpty(column.BaseTableName) || string.IsNullOrEmpty(column.BaseColumnName)
            ? null
            : new ColumnSource(column.BaseSchemaName, column.BaseTableName, column.BaseColumnName),
        IsKey = column.IsKey == true,

        // Identity, rowversion and computed columns are read-only: edits leave them to the server.
        IsGenerated = column.IsReadOnly == true && !string.IsNullOrEmpty(column.BaseTableName),
        IsAutoIncrement = column.IsAutoIncrement == true || column.IsIdentity == true,
        Length = column.ColumnSize is > 0 and < int.MaxValue ? column.ColumnSize : null,
        Precision = column.NumericPrecision is > 0 and < 255 ? column.NumericPrecision : null,
        Scale = column.NumericScale is >= 0 and < 255 && column.NumericPrecision is > 0 and < 255 ? column.NumericScale : null,
    };

    /// <summary>The type as T-SQL writes it: user-defined CLR types (geography, hierarchyid) come as "db.sys.geography".</summary>
    internal static string TypeName(string? dataTypeName)
    {
        var name = (dataTypeName ?? "unknown").ToLowerInvariant();
        var dot = name.LastIndexOf('.');
        return dot < 0 ? name : name[(dot + 1)..];
    }

    public static object?[] ReadRow(SqlDataReader reader, ResultShape shape, int maxValueLength)
    {
        var row = new object?[shape.Columns.Count];
        for (var i = 0; i < row.Length; i++)
        {
            row[i] = Read(reader, shape.Ordinals[i], shape.Columns[i].TypeName, maxValueLength);
        }

        return row;
    }

    internal static object? Read(SqlDataReader reader, int ordinal, string typeName, int maxValueLength)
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
        catch (Exception e) when (e is InvalidCastException or OverflowException or FileNotFoundException or InvalidOperationException or NotSupportedException)
        {
            return Fallback(reader, ordinal, typeName, e);
        }

        return Truncate(value, maxValueLength);
    }

    /// <summary>
    /// Values .NET cannot hold: decimals beyond System.Decimal become their exact digits; CLR types (geography, geometry,
    /// hierarchyid), whose classes are not part of the client, become their serialized bytes.
    /// </summary>
    internal static object Fallback(SqlDataReader reader, int ordinal, string typeName, Exception e) => typeName switch
    {
        "decimal" or "numeric" => reader.GetSqlDecimal(ordinal).ToString(),
        _ => Bytes(reader, ordinal) ?? (object)new UnreadableValue(typeName, string.Empty, e.Message),
    };

    private static byte[]? Bytes(SqlDataReader reader, int ordinal)
    {
        try
        {
            return reader.GetSqlBytes(ordinal).Value;
        }
        catch (Exception e) when (e is InvalidCastException or InvalidOperationException)
        {
            return null;
        }
    }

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
