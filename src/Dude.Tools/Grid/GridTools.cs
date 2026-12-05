using System.Globalization;
using Dude.Sdk.Dialects;
using Dude.Tools.Editing;
using Dude.Tools.Values;

namespace Dude.Tools.Grid;

/// <summary>How a column's values are shown in the grid (the stored value never changes).</summary>
public enum DisplayFormat
{
    Default,

    /// <summary>Numbers with two decimals.</summary>
    Decimals2,

    /// <summary>Numbers with thousands separators.</summary>
    Thousands,

    /// <summary>Numbers as a percentage (0.25 shows as 25 %).</summary>
    Percent,

    /// <summary>Dates without the time.</summary>
    Date,

    /// <summary>Date and time to the second.</summary>
    DateTime,

    /// <summary>Whole numbers read as UNIX timestamps (seconds or milliseconds).</summary>
    UnixTime,

    /// <summary>Booleans as ☑ and ☐.</summary>
    Check,

    /// <summary>Booleans as yes and no.</summary>
    YesNo,

    /// <summary>Spatial values (WKB, hex EWKB, GeoJSON) as WKT.</summary>
    Wkt,

    /// <summary>Binary values as all their hex digits.</summary>
    Hex,
}

/// <summary>Formats cell values for display.</summary>
public static class ValueDisplay
{
    /// <summary>The text for a value in a format, or null when the format does not apply to it (the default text is used).</summary>
    public static string? Format(object? value, DisplayFormat format, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return (format, value) switch
        {
            (_, null) => null,
            (DisplayFormat.Decimals2, _) when Number(value) is { } n => n.ToString("N2", culture),
            (DisplayFormat.Thousands, _) when Number(value) is { } n => n.ToString("#,0.##########", culture),
            (DisplayFormat.Percent, _) when Number(value) is { } n => (n * 100).ToString("0.##", culture) + " %",
            (DisplayFormat.Date, _) when Moment(value) is { } d => d.ToString("d", culture),
            (DisplayFormat.DateTime, _) when Moment(value) is { } d => d.ToString("G", culture),
            (DisplayFormat.UnixTime, long or int) when CellValues.FromUnixTime(Convert.ToInt64(value, CultureInfo.InvariantCulture)) is { } t =>
                t.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC",
            (DisplayFormat.Check, bool b) => b ? "☑" : "☐",
            (DisplayFormat.YesNo, bool b) => b ? "yes" : "no",
            (DisplayFormat.Wkt, _) => Values.Geometry.ToWkt(value),
            (DisplayFormat.Hex, byte[] bytes) => "0x" + Convert.ToHexString(bytes),
            _ => null,
        };
    }

    /// <summary>The formats for a column of a .NET type and a server type: spatial columns add WKT and hex.</summary>
    public static IReadOnlyList<DisplayFormat> FormatsFor(Type type, string typeName)
    {
        ArgumentNullException.ThrowIfNull(typeName);
        return typeName.Contains("geometry", StringComparison.OrdinalIgnoreCase) || typeName.Contains("geography", StringComparison.OrdinalIgnoreCase)
            ? [DisplayFormat.Default, DisplayFormat.Wkt, DisplayFormat.Hex]
            : FormatsFor(type);
    }

    /// <summary>The formats that make sense for a column of this .NET type.</summary>
    public static IReadOnlyList<DisplayFormat> FormatsFor(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(bool))
        {
            return [DisplayFormat.Default, DisplayFormat.Check, DisplayFormat.YesNo];
        }

        if (type == typeof(System.DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly))
        {
            return [DisplayFormat.Default, DisplayFormat.Date, DisplayFormat.DateTime];
        }

        if (type == typeof(int) || type == typeof(long))
        {
            return [DisplayFormat.Default, DisplayFormat.Thousands, DisplayFormat.Decimals2, DisplayFormat.Percent, DisplayFormat.UnixTime];
        }

        return type == typeof(decimal) || type == typeof(double) || type == typeof(float) || type == typeof(short)
            ? [DisplayFormat.Default, DisplayFormat.Thousands, DisplayFormat.Decimals2, DisplayFormat.Percent]
            : [DisplayFormat.Default];
    }

    /// <summary>A value as a decimal when it is a number (finite and in range), else null.</summary>
    public static decimal? Number(object? value) => value switch
    {
        byte or sbyte or short or ushort or int or uint or long or ulong or decimal => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
        double d when double.IsFinite(d) && Math.Abs(d) < 7.9e28 => (decimal)d,
        float f when float.IsFinite(f) => (decimal)f,
        _ => null,
    };

    private static System.DateTime? Moment(object? value) => value switch
    {
        System.DateTime d => d,
        DateTimeOffset d => d.DateTime,
        DateOnly d => d.ToDateTime(TimeOnly.MinValue),
        _ => null,
    };
}

/// <summary>
/// Filters on the rows already loaded (no query): a text that any cell contains, and per-column conditions. A
/// condition is text the cell contains, or "=x" (equals), "!x" (does not contain), "&gt;x", "&lt;x", "&gt;=x", "&lt;=x"
/// (compared as numbers when both are numbers, else as text), "NULL" or "!NULL".
/// </summary>
public static class LocalFilter
{
    public static bool Matches(IReadOnlyList<object?> values, Func<object?, string> text, string? any, IReadOnlyDictionary<int, string>? columns = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(text);
        if (!string.IsNullOrEmpty(any) && !values.Any(v => v is not null && text(v).Contains(any, StringComparison.CurrentCultureIgnoreCase)))
        {
            return false;
        }

        return columns is null || columns.All(c => c.Key >= values.Count || Condition(values[c.Key], text, c.Value));
    }

    /// <summary>True when the value meets one condition (see the class summary for the syntax).</summary>
    public static bool Condition(object? value, Func<object?, string> text, string condition)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(condition);
        var c = condition.Trim();
        if (c.Length == 0)
        {
            return true;
        }

        if (c.Equals("NULL", StringComparison.OrdinalIgnoreCase) || c.Equals("!NULL", StringComparison.OrdinalIgnoreCase))
        {
            return (value is null) == (c[0] != '!');
        }

        if (value is null)
        {
            return false;
        }

        var shown = text(value);
        foreach (var op in (string[])[">=", "<=", ">", "<", "="])
        {
            if (c.StartsWith(op, StringComparison.Ordinal))
            {
                var operand = c[op.Length..].Trim();
                var order = ValueDisplay.Number(value) is { } n && decimal.TryParse(operand, NumberStyles.Any, CultureInfo.InvariantCulture, out var m)
                    ? n.CompareTo(m)
                    : string.Compare(shown, operand, StringComparison.CurrentCultureIgnoreCase);
                return op switch
                {
                    ">=" => order >= 0,
                    "<=" => order <= 0,
                    ">" => order > 0,
                    "<" => order < 0,
                    _ => order == 0,
                };
            }
        }

        return c[0] == '!'
            ? !shown.Contains(c[1..], StringComparison.CurrentCultureIgnoreCase)
            : shown.Contains(c, StringComparison.CurrentCultureIgnoreCase);
    }
}

/// <summary>How a find in the grid compares: case, whole words, a regular expression.</summary>
public sealed record GridFindOptions(bool MatchCase = false, bool WholeWord = false, bool Regex = false);

/// <summary>Finds and replaces text in the cells of loaded rows (not on the server).</summary>
public static class GridFind
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    /// <summary>The expression a find looks for, or null when <paramref name="find"/> is not a valid regular expression.</summary>
    public static System.Text.RegularExpressions.Regex? Pattern(string find, GridFindOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(find);
        options ??= new GridFindOptions();
        var pattern = options.Regex ? find : System.Text.RegularExpressions.Regex.Escape(find);
        pattern = options.WholeWord ? $@"\b(?:{pattern})\b" : pattern;
        var flags = System.Text.RegularExpressions.RegexOptions.CultureInvariant | (options.MatchCase ? 0 : System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        try
        {
            return new System.Text.RegularExpressions.Regex(pattern, flags, Timeout);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The text with every match replaced (a regular expression's $1 groups work in <paramref name="replacement"/>).</summary>
    public static string Replace(string text, System.Text.RegularExpressions.Regex pattern, string replacement, GridFindOptions options)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(options);
        return options.Regex ? pattern.Replace(text, replacement) : pattern.Replace(text, replacement.Replace("$", "$$", StringComparison.Ordinal));
    }

    /// <param name="rows">Row values.</param>
    /// <param name="columns">The ordinals searched, in the order shown.</param>
    /// <param name="text">The text a value shows.</param>
    /// <param name="find">What to look for.</param>
    /// <param name="from">The current cell (row index, index into <paramref name="columns"/>); the search starts after it.</param>
    /// <param name="forward">Towards the end (else the start), wrapping around.</param>
    /// <param name="options">Case, whole words, regular expression.</param>
    /// <param name="scope">The cells searched (row index, ordinal); null for all.</param>
    public static (int Row, int Column)? Next(IReadOnlyList<IReadOnlyList<object?>> rows, IReadOnlyList<int> columns, Func<object?, string> text, string find, (int Row, int Column)? from,
        bool forward = true, GridFindOptions? options = null, Func<int, int, bool>? scope = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(find);
        var cells = rows.Count * columns.Count;
        if (cells == 0 || find.Length == 0 || Pattern(find, options) is not { } pattern)
        {
            return null;
        }

        var start = from is { } f ? (f.Row * columns.Count) + f.Column : forward ? -1 : cells;
        for (var step = 1; step <= cells; step++)
        {
            var index = ((((forward ? start + step : start - step) % cells) + cells) % cells);
            var (row, column) = (index / columns.Count, index % columns.Count);
            if ((scope is null || scope(row, columns[column])) && rows[row][columns[column]] is { } value && pattern.IsMatch(text(value)))
            {
                return (row, column);
            }
        }

        return null;
    }
}

/// <summary>A group of rows sharing a value, with statistics of another column.</summary>
public sealed record GroupRow(object? Key, int Count, decimal? Sum, decimal? Average, object? Min, object? Max);

/// <summary>Groups loaded rows by a column (counts, sums, duplicates).</summary>
public static class Grouping
{
    /// <summary>Groups by <paramref name="key"/>, largest group first; statistics come from <paramref name="value"/> (or the key).</summary>
    public static IReadOnlyList<GroupRow> Of(IEnumerable<IReadOnlyList<object?>> rows, int key, int? value = null, bool duplicatesOnly = false)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return [.. rows.GroupBy(r => new Key(r[key]))
            .Select(g =>
            {
                var stats = CellStatistics.Of(g.Select(r => r[value ?? key]));
                return new GroupRow(g.Key.Value, g.Count(), stats.Sum, stats.Average, stats.Min, stats.Max);
            })
            .Where(g => !duplicatesOnly || g.Count > 1)
            .OrderByDescending(g => g.Count)
            .ThenBy(g => g.Key?.ToString(), StringComparer.CurrentCulture)];
    }

    /// <summary>A grouping key that treats NULLs as one group and byte arrays by content.</summary>
    private readonly record struct Key(object? Value)
    {
        public bool Equals(Key other) => Value is byte[] a && other.Value is byte[] b ? a.AsSpan().SequenceEqual(b) : Equals(Value, other.Value);

        public override int GetHashCode() => Value is byte[] bytes ? bytes.Length : Value?.GetHashCode() ?? 0;
    }
}

/// <summary>Heatmap colouring: where a value sits between the column's minimum and maximum.</summary>
public static class Heatmap
{
    /// <summary>A function giving 0–1 for numbers between the minimum and maximum of <paramref name="values"/> (null for others).</summary>
    public static Func<object?, double?> Scale(IEnumerable<object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var numbers = values.Select(ValueDisplay.Number).Where(n => n.HasValue).Select(n => n!.Value).ToList();
        if (numbers.Count == 0)
        {
            return _ => null;
        }

        var (min, max) = (numbers.Min(), numbers.Max());
        return value => ValueDisplay.Number(value) is { } n ? max == min ? 0.5 : (double)((n - min) / (max - min)) : null;
    }

    /// <summary>A colour from cool (0) to warm (1), as #AARRGGBB, translucent so text stays readable in both themes.</summary>
    public static string Color(double position)
    {
        var p = Math.Clamp(position, 0, 1);
        (double R, double G, double B) cold = (0x58, 0xA6, 0xFF), warm = (0xF8, 0x51, 0x49);
        int Mix(double a, double b) => (int)Math.Round(a + ((b - a) * p));
        return $"#66{Mix(cold.R, warm.R):X2}{Mix(cold.G, warm.G):X2}{Mix(cold.B, warm.B):X2}";
    }
}

/// <summary>How two sets of rows differ, matched by key columns.</summary>
public sealed record DataDifference(IReadOnlyList<object?> Key, DifferenceKind Kind, IReadOnlyList<string> Columns);

public enum DifferenceKind
{
    /// <summary>Only in the first set.</summary>
    Removed,

    /// <summary>Only in the second set.</summary>
    Added,

    /// <summary>In both, with different values in <see cref="DataDifference.Columns"/>.</summary>
    Changed,
}

/// <summary>Compares the rows of two tables or results.</summary>
public static class DataCompare
{
    /// <summary>
    /// Compares rows by the key columns (named in <paramref name="columns"/>); values are compared by their text, so
    /// 1 and 1.0 from different column types are equal. Returns the differences and the number of equal rows.
    /// </summary>
    public static (IReadOnlyList<DataDifference> Differences, int Same) Compare(IReadOnlyList<string> columns, IEnumerable<IReadOnlyList<object?>> left, IEnumerable<IReadOnlyList<object?>> right, IReadOnlyList<string> key)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        ArgumentNullException.ThrowIfNull(key);
        var keyOrdinals = key.Select(k => columns.ToList().IndexOf(k)).ToArray();
        if (keyOrdinals.Length == 0 || keyOrdinals.Any(i => i < 0))
        {
            throw new ArgumentException("Every key column must be one of the compared columns.", nameof(key));
        }

        string KeyText(IReadOnlyList<object?> row) => string.Join("\u001F", keyOrdinals.Select(i => Text(row[i])));
        var others = right.ToDictionary(KeyText);
        var differences = new List<DataDifference>();
        var same = 0;
        foreach (var row in left)
        {
            var k = KeyText(row);
            if (!others.Remove(k, out var match))
            {
                differences.Add(new DataDifference([.. keyOrdinals.Select(i => row[i])], DifferenceKind.Removed, []));
                continue;
            }

            var changed = columns.Where((_, i) => (row[i] is null) != (match[i] is null) || Text(row[i]) != Text(match[i])).ToList();
            if (changed.Count == 0)
            {
                same++;
            }
            else
            {
                differences.Add(new DataDifference([.. keyOrdinals.Select(i => row[i])], DifferenceKind.Changed, changed));
            }
        }

        differences.AddRange(others.Values.Select(row => new DataDifference([.. keyOrdinals.Select(i => row[i])], DifferenceKind.Added, [])));
        return (differences, same);
    }

    /// <summary>
    /// Pairs the columns of two tables: the same name, then the same name in another case, then the same name without
    /// underscores, dashes and spaces; a column with no partner maps to null (it is not compared).
    /// </summary>
    public static IReadOnlyList<(string Left, string? Right)> MapColumns(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        static string Loose(string name) => new([.. name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
        var free = right.ToList();
        string? Take(Func<string, bool> match)
        {
            var found = free.FirstOrDefault(match);
            if (found is not null)
            {
                free.Remove(found);
            }

            return found;
        }

        var exact = left.Select(l => Take(r => r == l)).ToList();
        var folded = left.Select((l, i) => exact[i] ?? Take(r => string.Equals(r, l, StringComparison.OrdinalIgnoreCase))).ToList();
        return [.. left.Select((l, i) => (l, folded[i] ?? Take(r => Loose(r) == Loose(l))))];
    }

    /// <summary>
    /// The statements that make the second set of rows (the table <paramref name="table"/>) like the first: rows only in
    /// the first inserted, changed rows updated, rows only in the second deleted when <paramref name="deleteExtra"/>.
    /// <paramref name="columns"/> are the compared names and <paramref name="targetColumns"/> the table's names of the same
    /// columns; <paramref name="sourceRows"/> are the first set's rows, in compared-column order.
    /// </summary>
    public static IReadOnlyList<string> SyncStatements(SqlDialect dialect, string table, IReadOnlyList<string> columns, IReadOnlyList<string> targetColumns,
        IReadOnlyList<string> key, IReadOnlyList<DataDifference> differences, IEnumerable<IReadOnlyList<object?>> sourceRows, bool deleteExtra)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(targetColumns);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(differences);
        ArgumentNullException.ThrowIfNull(sourceRows);
        var keyOrdinals = key.Select(k => columns.ToList().IndexOf(k)).ToArray();
        string KeyText(IEnumerable<object?> values) => string.Join("\u001F", values.Select(Text));
        var rows = sourceRows.GroupBy(r => KeyText(keyOrdinals.Select(i => r[i]))).ToDictionary(g => g.Key, g => g.First());
        string Name(string column) => dialect.QuoteIfNeeded(targetColumns[columns.ToList().IndexOf(column)]);
        string Where(IReadOnlyList<object?> values) =>
            " WHERE " + string.Join(" AND ", key.Select((k, i) => Name(k) + (values[i] is null ? " IS NULL" : " = " + dialect.Literal(values[i]))));
        var statements = new List<string>();
        foreach (var difference in differences)
        {
            switch (difference.Kind)
            {
                case DifferenceKind.Removed:
                    var row = rows[KeyText(difference.Key)];
                    statements.Add($"INSERT INTO {table} ({string.Join(", ", columns.Select(Name))}) VALUES ({string.Join(", ", row.Select(dialect.Literal))});");
                    break;
                case DifferenceKind.Changed:
                    var changed = rows[KeyText(difference.Key)];
                    statements.Add($"UPDATE {table} SET {string.Join(", ", difference.Columns.Select(c => Name(c) + " = " + dialect.Literal(changed[columns.ToList().IndexOf(c)])))}{Where(difference.Key)};");
                    break;
                case DifferenceKind.Added when deleteExtra:
                    statements.Add($"DELETE FROM {table}{Where(difference.Key)};");
                    break;
            }
        }

        return statements;
    }

    /// <summary>Comparable text: numbers without trailing zeros (1 = 1.0 = 1L), everything else as the value panel shows it.</summary>
    private static string Text(object? value) =>
        ValueDisplay.Number(value) is { } n ? n.ToString("0.############################", CultureInfo.InvariantCulture) : CellValues.FullText(value);
}

/// <summary>Back and forward through earlier states (filters, sorts, pages) of a data editor.</summary>
public sealed class NavigationHistory<T>
{
    private readonly Stack<T> _back = new();
    private readonly Stack<T> _forward = new();

    public bool CanGoBack => _back.Count > 0;

    public bool CanGoForward => _forward.Count > 0;

    /// <summary>Remembers the state being left; going somewhere new clears the forward list.</summary>
    public void Leave(T state)
    {
        _back.Push(state);
        _forward.Clear();
    }

    /// <summary>The previous state (null when there is none); <paramref name="current"/> becomes the next forward state.</summary>
    public bool TryBack(T current, out T state) => Move(_back, _forward, current, out state);

    public bool TryForward(T current, out T state) => Move(_forward, _back, current, out state);

    private static bool Move(Stack<T> from, Stack<T> to, T current, out T state)
    {
        if (from.TryPop(out state!))
        {
            to.Push(current);
            return true;
        }

        return false;
    }
}
