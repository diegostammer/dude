using System.Text;
using Dude.Sdk.Dialects;
using Dude.Sdk.Sessions;

namespace Dude.Sdk.Editing;

public enum ChangeKind
{
    Insert,
    Update,
    Delete,
}

/// <summary>A table, optionally schema-qualified, as stored (unquoted).</summary>
public sealed record TableRef(string? Schema, string Name)
{
    public string ToSql(SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        return dialect.Qualify(Schema, Name);
    }
}

/// <summary>A new column value: a constant, the column default, or a SQL expression typed by the user.</summary>
public sealed record CellAssignment(string Column, object? Value)
{
    /// <summary>Use the column's DEFAULT.</summary>
    public bool IsDefault { get; init; }

    /// <summary>Raw SQL expression (e.g. now(), gen_random_uuid()) instead of a value.</summary>
    public string? Expression { get; init; }

    /// <summary>The column's type as the result named it, for drivers that convert a typed text to it (MySQL's BIT).</summary>
    public string? TypeName { get; init; }

    public static CellAssignment Default(string column) => new(column, null) { IsDefault = true };

    public static CellAssignment Sql(string column, string expression) => new(column, null) { Expression = expression };
}

/// <summary>
/// One pending change of a grid row. <see cref="Key"/> holds the original values that identify the row: the
/// primary key when there is one, otherwise every original column value.
/// </summary>
public sealed record RowChange(ChangeKind Kind, TableRef Table)
{
    public IReadOnlyList<KeyValuePair<string, object?>> Key { get; init; } = [];

    public IReadOnlyList<CellAssignment> Values { get; init; } = [];

    /// <summary>The key is unique (primary or unique key); otherwise the row is matched by all its values.</summary>
    public bool KeyIsUnique { get; init; } = true;
}

/// <summary>SQL with bind parameters, plus a readable version with the values inlined.</summary>
public sealed record GeneratedStatement(string Sql, IReadOnlyList<QueryParameter> Parameters, string Preview);

/// <summary>Builds DML for row changes. Drivers may override it to use engine features (RETURNING, row ids).</summary>
public class DmlBuilder(SqlDialect dialect)
{
    public SqlDialect Dialect { get; } = dialect ?? throw new ArgumentNullException(nameof(dialect));

    /// <summary>Placeholder for the parameter at <paramref name="index"/> (1-based). Default: @p1, @p2, …</summary>
    public virtual string ParameterMarker(int index) => "@p" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The bound parameter for a value; drivers may type it (e.g. send typed text for the server to convert).</summary>
    protected virtual QueryParameter CreateParameter(object? value, int index) => new(null, value);

    public virtual GeneratedStatement Build(RowChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var context = new Context(this);
        var table = change.Table.ToSql(Dialect);
        switch (change.Kind)
        {
            case ChangeKind.Insert:
                if (change.Values.Count == 0)
                {
                    context.Append($"INSERT INTO {table} DEFAULT VALUES");
                    break;
                }

                context.Append($"INSERT INTO {table} ({Dialect.ColumnList(change.Values.Select(v => v.Column))}) VALUES (");
                for (var i = 0; i < change.Values.Count; i++)
                {
                    context.Append(i == 0 ? string.Empty : ", ");
                    context.Value(change.Values[i]);
                }

                context.Append(")");
                break;
            case ChangeKind.Update:
                RequireKey(change);
                if (change.Values.Count == 0)
                {
                    throw new InvalidOperationException("An update needs at least one changed column.");
                }

                context.Append($"UPDATE {table} SET ");
                for (var i = 0; i < change.Values.Count; i++)
                {
                    context.Append((i == 0 ? string.Empty : ", ") + Dialect.QuoteIfNeeded(change.Values[i].Column) + " = ");
                    context.Value(change.Values[i]);
                }

                Where(context, change);
                break;
            default:
                RequireKey(change);
                context.Append($"DELETE FROM {table}");
                Where(context, change);
                break;
        }

        return context.Result();
    }

    /// <summary>Restricts a change matched by non-unique values to one row; the default adds nothing.</summary>
    protected virtual string SingleRowSuffix(RowChange change) => string.Empty;

    private void Where(Context context, RowChange change)
    {
        context.Append(" WHERE ");
        for (var i = 0; i < change.Key.Count; i++)
        {
            var (column, value) = change.Key[i];
            context.Append((i == 0 ? string.Empty : " AND ") + Dialect.QuoteIfNeeded(column));
            if (value is null or DBNull)
            {
                context.Append(" IS NULL");
            }
            else
            {
                context.Append(" = ");
                context.Parameter(value);
            }
        }

        if (!change.KeyIsUnique)
        {
            context.Append(SingleRowSuffix(change));
        }
    }

    private static void RequireKey(RowChange change)
    {
        if (change.Key.Count == 0)
        {
            throw new InvalidOperationException($"Cannot {change.Kind.ToString().ToLowerInvariant()} a row of {change.Table.Name} without values to identify it.");
        }
    }

    private sealed class Context(DmlBuilder builder)
    {
        private readonly StringBuilder _sql = new();
        private readonly StringBuilder _preview = new();
        private readonly List<QueryParameter> _parameters = [];

        public void Append(string text)
        {
            _sql.Append(text);
            _preview.Append(text);
        }

        public void Value(CellAssignment value)
        {
            if (value.IsDefault)
            {
                Append("DEFAULT");
            }
            else if (value.Expression is not null)
            {
                Append(value.Expression);
            }
            else
            {
                Parameter(value.Value);
            }
        }

        public void Parameter(object? value)
        {
            _parameters.Add(builder.CreateParameter(value, _parameters.Count + 1));
            _sql.Append(builder.ParameterMarker(_parameters.Count));
            _preview.Append(builder.Dialect.Literal(value));
        }

        public GeneratedStatement Result() => new(_sql.ToString(), _parameters, _preview.ToString());
    }
}
