using Dude.Sdk.Editing;

namespace Dude.Drivers.MySql;

/// <summary>
/// DML for edited rows: positional ? markers, <c>INSERT … () VALUES ()</c> for a row of defaults, and LIMIT 1 on changes
/// to tables without a unique key (MySQL has no row identifier, so a row is matched by all its values and only the
/// first match changes).
/// </summary>
public sealed class MySqlDmlBuilder() : DmlBuilder(MySqlDialect.Instance)
{
    public override string ParameterMarker(int index) => "?";

    public override GeneratedStatement Build(RowChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Kind == ChangeKind.Insert && change.Values.Count == 0)
        {
            var sql = $"INSERT INTO {change.Table.ToSql(Dialect)} () VALUES ()";
            return new GeneratedStatement(sql, [], sql);
        }

        return base.Build(change with { Values = [.. change.Values.Select(Typed)] });
    }

    /// <summary>
    /// A text typed into a BIT column becomes the number it writes (decimal, or binary as <c>b'101'</c>): MySQL would
    /// otherwise store the text's character codes.
    /// </summary>
    internal static CellAssignment Typed(CellAssignment value) =>
        value is { Value: string text, TypeName: { } type } && type.StartsWith("bit", StringComparison.OrdinalIgnoreCase) && Bits(text.Trim()) is { } number
            ? value with { Value = number }
            : value;

    private static ulong? Bits(string text) =>
        text.StartsWith("b'", StringComparison.OrdinalIgnoreCase) && text.EndsWith('\'') && text.Length > 3
            ? Binary(text[2..^1])
            : ulong.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;

    private static ulong? Binary(string digits)
    {
        ulong value = 0;
        foreach (var digit in digits)
        {
            if (digit is not ('0' or '1') || value > (ulong.MaxValue >> 1))
            {
                return null;
            }

            value = (value << 1) | (digit == '1' ? 1UL : 0UL);
        }

        return value;
    }

    protected override string SingleRowSuffix(RowChange change) => " LIMIT 1";
}
