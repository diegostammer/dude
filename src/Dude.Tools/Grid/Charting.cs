using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dude.Sdk.Sessions;

namespace Dude.Tools.Grid;

/// <summary>How a result is drawn as a chart.</summary>
public enum ChartKind
{
    /// <summary>Vertical bars, one group per category.</summary>
    Bar,

    /// <summary>Horizontal bars.</summary>
    HorizontalBar,

    /// <summary>A line per series.</summary>
    Line,

    /// <summary>A line per series with the area below it filled.</summary>
    Area,

    /// <summary>Points: the first series against the category values (numbers).</summary>
    Scatter,

    /// <summary>Slices of the first series.</summary>
    Pie,

    /// <summary>A pie with a hole.</summary>
    Doughnut,
}

/// <summary>Which way a result's values form series.</summary>
public enum ChartDirection
{
    /// <summary>Each chosen column is a series; rows are the categories.</summary>
    Vertical,

    /// <summary>Each row is a series; the chosen columns are the categories.</summary>
    Horizontal,
}

/// <summary>Where a chart's legend goes.</summary>
public enum ChartLegend
{
    Top,
    Bottom,
    Right,
    None,
}

/// <summary>One series of a chart: its name and a value per category (null where a cell is not a number).</summary>
public sealed record ChartSeries(string Name, IReadOnlyList<double?> Values);

/// <summary>The categories and series a chart draws.</summary>
public sealed record ChartData(IReadOnlyList<string> Categories, IReadOnlyList<ChartSeries> Series)
{
    public static readonly ChartData Empty = new([], []);
}

/// <summary>What a chart of a result shows and how.</summary>
public sealed record ChartSettings
{
    public ChartKind Kind { get; init; } = ChartKind.Bar;

    public ChartDirection Direction { get; init; } = ChartDirection.Vertical;

    /// <summary>The column whose values label the categories (or, horizontally, the series); null numbers them.</summary>
    public int? LabelColumn { get; init; }

    /// <summary>The columns whose values are drawn.</summary>
    public IReadOnlyList<int> ValueColumns { get; init; } = [];

    public string XAxisLabel { get; init; } = string.Empty;

    public string YAxisLabel { get; init; } = string.Empty;

    public ChartLegend Legend { get; init; } = ChartLegend.Top;
}

/// <summary>Turns result sets into chart data, picks a chart type from the data's shape, and describes a chart as an insight.</summary>
public static class Charting
{
    /// <summary>Most categories a pie shows well.</summary>
    private const int PieSlices = 8;

    /// <summary>More categories than this read better as a line.</summary>
    private const int ManyCategories = 20;

    public static bool IsNumeric(ColumnInfo column)
    {
        ArgumentNullException.ThrowIfNull(column);
        var type = Nullable.GetUnderlyingType(column.ClrType) ?? column.ClrType;
        return type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) || type == typeof(decimal) || type == typeof(double)
            || type == typeof(float) || type == typeof(sbyte) || type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong);
    }

    public static bool IsTemporal(ColumnInfo column)
    {
        ArgumentNullException.ThrowIfNull(column);
        var type = Nullable.GetUnderlyingType(column.ClrType) ?? column.ClrType;
        return type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly);
    }

    /// <summary>A number of a cell, or null.</summary>
    public static double? Number(object? value) => value switch
    {
        IConvertible convertible when convertible.GetTypeCode() is >= TypeCode.SByte and <= TypeCode.Decimal => convertible.ToDouble(CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>A label of a cell.</summary>
    public static string Label(object? value) => value switch
    {
        null or DBNull => string.Empty,
        DateTime d => d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>
    /// Settings that suit the data: the first text or date column labels the categories, the numeric columns are the
    /// series, and the type comes from <see cref="Suggest"/>.
    /// </summary>
    public static ChartSettings Default(IReadOnlyList<ColumnInfo> columns, IReadOnlyList<object?[]> rows)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        var label = columns.FirstOrDefault(c => !IsNumeric(c))?.Ordinal;
        var values = columns.Where(c => IsNumeric(c) && c.Ordinal != label).Select(c => c.Ordinal).ToList();
        var settings = new ChartSettings { LabelColumn = label, ValueColumns = values };
        return settings with { Kind = Suggest(columns, rows, settings) };
    }

    /// <summary>
    /// A chart type for the data's shape: a line over dates or many categories, a pie for one series of a few
    /// non-negative parts, points for numbers against numbers, bars otherwise.
    /// </summary>
    public static ChartKind Suggest(IReadOnlyList<ColumnInfo> columns, IReadOnlyList<object?[]> rows, ChartSettings settings)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(settings);
        var label = settings.LabelColumn is { } l ? columns[l] : null;
        if (label is not null && IsTemporal(label))
        {
            return ChartKind.Line;
        }

        if (label is not null && IsNumeric(label) && settings.ValueColumns.Count == 1)
        {
            return ChartKind.Scatter;
        }

        if (settings.ValueColumns.Count == 1 && rows.Count is > 0 and <= PieSlices
            && rows.All(r => Number(r[settings.ValueColumns[0]]) is not < 0))
        {
            return ChartKind.Pie;
        }

        return rows.Count > ManyCategories ? ChartKind.Line : ChartKind.Bar;
    }

    /// <summary>The categories and series of the rows as the settings choose them.</summary>
    public static ChartData Build(IReadOnlyList<ColumnInfo> columns, IReadOnlyList<object?[]> rows, ChartSettings settings)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.ValueColumns.Count == 0 || rows.Count == 0)
        {
            return ChartData.Empty;
        }

        string RowLabel(int index) => settings.LabelColumn is { } label ? Label(rows[index][label]) : (index + 1).ToString(CultureInfo.InvariantCulture);
        if (settings.Direction == ChartDirection.Vertical)
        {
            return new ChartData(
                [.. rows.Select((_, i) => RowLabel(i))],
                [.. settings.ValueColumns.Select(c => new ChartSeries(columns[c].Name, [.. rows.Select(r => Number(r[c]))]))]);
        }

        return new ChartData(
            [.. settings.ValueColumns.Select(c => columns[c].Name)],
            [.. rows.Select((r, i) => new ChartSeries(RowLabel(i), [.. settings.ValueColumns.Select(c => Number(r[c]))]))]);
    }

    /// <summary>A round step for an axis from 0 (or the smallest value) to the largest, about five ticks.</summary>
    public static (double Min, double Max, double Step) Axis(double min, double max)
    {
        min = Math.Min(0, min);
        max = Math.Max(0, max);
        if (max - min < double.Epsilon)
        {
            max = min + 1;
        }

        var raw = (max - min) / 5;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var step = new[] { 1, 2, 2.5, 5, 10 }.Select(f => f * magnitude).First(s => s >= raw);
        return (Math.Floor(min / step) * step, Math.Ceiling(max / step) * step, step);
    }

    /// <summary>
    /// The chart as an insight definition (JSON) a dashboard widget can run: its name, the query, the chart type and
    /// settings, with the column names instead of ordinals.
    /// </summary>
    public static string Insight(string name, string query, IReadOnlyList<ColumnInfo> columns, ChartSettings settings)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(settings);
        static string Camel(Enum value) => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
        var json = new JsonObject
        {
            ["kind"] = "dude.insight",
            ["version"] = 1,
            ["name"] = name,
            ["query"] = query,
            ["chart"] = new JsonObject
            {
                ["type"] = Camel(settings.Kind),
                ["dataDirection"] = Camel(settings.Direction),
                ["labelColumn"] = settings.LabelColumn is { } label ? columns[label].Name : null,
                ["valueColumns"] = new JsonArray([.. settings.ValueColumns.Select(c => (JsonNode)columns[c].Name)]),
                ["xAxisLabel"] = settings.XAxisLabel,
                ["yAxisLabel"] = settings.YAxisLabel,
                ["legend"] = Camel(settings.Legend),
            },
        };
        return json.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
