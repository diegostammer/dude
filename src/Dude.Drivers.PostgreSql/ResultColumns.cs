using Dude.Sdk.Sessions;
using Npgsql;

namespace Dude.Drivers.PostgreSql;

/// <summary>Builds result column descriptions, including the source table of each column (needed to edit results).</summary>
internal static class ResultColumns
{
    public static async Task<IReadOnlyList<ColumnInfo>> ReadAsync(NpgsqlDataReader reader, PostgresSession session, CancellationToken cancellationToken)
    {
        System.Collections.ObjectModel.ReadOnlyCollection<System.Data.Common.DbColumn> schema;
        try
        {
            schema = await reader.GetColumnSchemaAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidCastException or NotSupportedException)
        {
            // A type created after the connection opened (another session's CREATE TYPE): describe the columns from
            // the row header alone, and have the session reload its type list once this request ends.
            session.TypesStale = true;
            return [.. Enumerable.Range(0, reader.FieldCount).Select(i => new ColumnInfo { Ordinal = i, Name = reader.GetName(i), TypeName = TypeName(reader, i) })];
        }

        if (schema.Any(c => c is Npgsql.Schema.NpgsqlDbColumn { PostgresType: Npgsql.PostgresTypes.UnknownBackendType }))
        {
            session.TypesStale = true; // a type Npgsql has not loaded yet: its values read as unknown until the reload
        }

        var columns = new List<ColumnInfo>(schema.Count);
        for (var i = 0; i < schema.Count; i++)
        {
            var column = schema[i];
            columns.Add(new ColumnInfo
            {
                Ordinal = i,
                Name = column.ColumnName ?? string.Empty,
                TypeName = column.DataTypeName ?? "unknown",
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

    private static string TypeName(NpgsqlDataReader reader, int ordinal)
    {
        try
        {
            return reader.GetDataTypeName(ordinal);
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidCastException or NotSupportedException)
        {
            return "unknown";
        }
    }
}

/// <summary>Reads row values, keeping the grid alive when a value cannot be converted or is very large.</summary>
internal static class ValueReader
{
    public static object?[] ReadRow(NpgsqlDataReader reader, IReadOnlyList<ColumnInfo> columns, int maxValueLength)
    {
        var row = new object?[columns.Count];
        for (var i = 0; i < row.Length; i++)
        {
            row[i] = Read(reader, i, columns[i].TypeName, maxValueLength);
        }

        return row;
    }

    internal static object? Read(NpgsqlDataReader reader, int ordinal, string typeName, int maxValueLength)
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
        catch (Exception e) when (e is InvalidCastException or OverflowException or NotSupportedException or ArgumentException)
        {
            return new UnreadableValue(typeName, TryText(reader, ordinal), e.Message);
        }

        return Truncate(value, maxValueLength);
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

    private static string TryText(NpgsqlDataReader reader, int ordinal)
    {
        try
        {
            return reader.GetFieldValue<string>(ordinal);
        }
        catch (Exception e) when (e is InvalidCastException or NotSupportedException or OverflowException)
        {
            return string.Empty;
        }
    }
}
