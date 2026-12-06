using System.Data;
using System.Globalization;
using Dude.Sdk.Sessions;
using Microsoft.Data.SqlClient;
using Microsoft.Data.SqlTypes;

namespace Dude.Drivers.SqlServer;

/// <summary>A result's visible columns and where each one is in the reader (key information adds hidden key columns).</summary>
internal sealed record ResultShape(IReadOnlyList<ColumnInfo> Columns, IReadOnlyList<int> Ordinals);

/// <summary>Result columns (with the source table of each, which editable results need) and row values.</summary>
internal static class SqlServerValues
{
    /// <summary>
    /// The visible columns of a result from its schema table (GetSchemaTable, which names the base column where
    /// GetColumnSchema does not): key information adds hidden key columns, which are left out.
    /// </summary>
    public static ResultShape Shape(DataTable? schema)
    {
        var columns = new List<ColumnInfo>();
        var ordinals = new List<int>();
        var rows = schema?.Rows.Cast<DataRow>().ToList() ?? [];
        for (var i = 0; i < rows.Count; i++)
        {
            if (Get<bool>(rows[i], "IsHidden"))
            {
                continue;
            }

            ordinals.Add(i);
            columns.Add(Column(rows[i], columns.Count));
        }

        return new ResultShape(columns, ordinals);
    }

    internal static ColumnInfo Column(DataRow column, int ordinal)
    {
        var table = Get<string>(column, "BaseTableName");
        var baseColumn = Get<string>(column, "BaseColumnName");
        var size = Get<int>(column, "ColumnSize");
        var precision = Get<short>(column, "NumericPrecision");
        var typeName = TypeName(Get<string>(column, "DataTypeName"));
        var scale = Get<short>(column, "NumericScale");
        return new ColumnInfo
        {
            Ordinal = ordinal,
            Name = Get<string>(column, "ColumnName") ?? string.Empty,
            TypeName = typeName,

            // Vectors are shown and edited as the JSON array text the server converts to and from.
            ClrType = typeName == "vector" ? typeof(string) : Get<Type>(column, "DataType") ?? typeof(object),
            IsNullable = Get<bool>(column, "AllowDBNull"),
            Source = string.IsNullOrEmpty(table) || string.IsNullOrEmpty(baseColumn) ? null : new ColumnSource(Get<string>(column, "BaseSchemaName"), table, baseColumn),
            IsKey = Get<bool>(column, "IsKey"),

            // Identity, rowversion and computed columns of a table are read-only: edits leave them to the server.
            IsGenerated = Get<bool>(column, "IsReadOnly") && !string.IsNullOrEmpty(table),
            IsAutoIncrement = Get<bool>(column, "IsAutoIncrement") || Get<bool>(column, "IsIdentity"),
            Length = size is > 0 and < int.MaxValue ? size : null,
            Precision = precision is > 0 and < 255 ? precision : null,
            Scale = precision is > 0 and < 255 && scale is >= 0 and < 255 ? scale : null,
        };
    }

    /// <summary>A schema table value of type <typeparamref name="T"/>, or the default when the column is missing or null.</summary>
    internal static T? Get<T>(DataRow row, string name) => row.Table.Columns.Contains(name) && row[name] is T value ? value : default;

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

        return Truncate(Plain(value), maxValueLength);
    }

    /// <summary>
    /// A value as the grid shows and edits it: a vector becomes the JSON array of its numbers, which the server takes back.
    /// geography, geometry and hierarchyid read the same whether or not Microsoft.SqlServer.Types can be loaded (DacFx
    /// brings it): its objects are written back to the server's bytes and read like those, so a map, an export or a
    /// transfer to another engine always gets their text.
    /// </summary>
    internal static object Plain(object value) => value switch
    {
        SqlVector<float> vector => "[" + string.Join(",", vector.Memory.ToArray().Select(v => v.ToString("R", CultureInfo.InvariantCulture))) + "]",
        _ when ClrTypeName(value.GetType()) is { } typeName && Serialized(value) is { } bytes => SqlServerClrTypes.Text(typeName, bytes) ?? (object)bytes,
        _ => value,
    };

    /// <summary>The SQL Server type of a Microsoft.SqlServer.Types object, or null for any other value.</summary>
    internal static string? ClrTypeName(Type type) => type.Namespace == "Microsoft.SqlServer.Types" ? type.Name switch
    {
        "SqlGeography" => "geography",
        "SqlGeometry" => "geometry",
        "SqlHierarchyId" => "hierarchyid",
        _ => null,
    } : null;

    /// <summary>The bytes a CLR type object writes (its IBinarySerialize.Write), which are the bytes the server sends.</summary>
    private static byte[]? Serialized(object value)
    {
        if (value.GetType().GetMethod("Write", [typeof(BinaryWriter)]) is not { } write)
        {
            return null;
        }

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            write.Invoke(value, [writer]);
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Values .NET cannot hold: decimals beyond System.Decimal become their exact digits; CLR types (geography, geometry,
    /// hierarchyid), whose classes are not part of the client, become their text (WKT, the path) or else their serialized bytes.
    /// </summary>
    internal static object Fallback(SqlDataReader reader, int ordinal, string typeName, Exception e) => typeName switch
    {
        "decimal" or "numeric" => reader.GetSqlDecimal(ordinal).ToString(),
        _ => Bytes(reader, ordinal) is { } bytes ? SqlServerClrTypes.Text(typeName, bytes) ?? (object)bytes : new UnreadableValue(typeName, string.Empty, e.Message),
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
