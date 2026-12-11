using System.Text.Json;
using Dude.Sdk.Sessions;
using Dude.Tools.Grid;

namespace Dude.Tools.Tests;

/// <summary>Result sets as chart data: the default settings and suggested type, series either way, axes and insights.</summary>
public class ChartingTests
{
    private sealed class Nameless
    {
        public override string? ToString() => null;
    }

    private static ColumnInfo Column(int ordinal, string name, Type type) => new() { Ordinal = ordinal, Name = name, TypeName = type.Name, ClrType = type };

    private static readonly ColumnInfo[] Columns = [Column(0, "region", typeof(string)), Column(1, "sales", typeof(decimal)), Column(2, "cost", typeof(int?))];

    private static readonly object?[][] Rows = [["North", 120.5m, 80], ["South", 98m, null], [null, 143m, 90]];

    [Fact]
    [Feature("GRID-0008", "GRID-0014")]
    public void Numbers_dates_and_labels_are_told_apart()
    {
        foreach (var type in new[] { typeof(int), typeof(long), typeof(short), typeof(byte), typeof(decimal), typeof(double), typeof(float), typeof(sbyte), typeof(ushort), typeof(uint), typeof(ulong), typeof(int?) })
        {
            Charting.IsNumeric(Column(0, "n", type)).ShouldBeTrue(type.Name);
        }

        Charting.IsNumeric(Column(0, "s", typeof(string))).ShouldBeFalse();
        foreach (var type in new[] { typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(DateTime?) })
        {
            Charting.IsTemporal(Column(0, "d", type)).ShouldBeTrue(type.Name);
        }

        Charting.IsTemporal(Column(0, "s", typeof(string))).ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => Charting.IsNumeric(null!));
        Should.Throw<ArgumentNullException>(() => Charting.IsTemporal(null!));

        Charting.Number(5).ShouldBe(5);
        Charting.Number(2.5m).ShouldBe(2.5);
        Charting.Number(null).ShouldBeNull();
        Charting.Number(true).ShouldBeNull();
        Charting.Number("7").ShouldBeNull();
        Charting.Number(DBNull.Value).ShouldBeNull();

        Charting.Label(null).ShouldBe(string.Empty);
        Charting.Label(DBNull.Value).ShouldBe(string.Empty);
        Charting.Label(new DateTime(2026, 3, 4)).ShouldBe("2026-03-04");
        Charting.Label(new DateTime(2026, 3, 4, 5, 6, 0)).ShouldBe("2026-03-04 05:06");
        Charting.Label(1.5).ShouldBe("1.5");
        Charting.Label("x").ShouldBe("x");
        Charting.Label(new object()).ShouldBe("System.Object");
        Charting.Label(new Nameless()).ShouldBe(string.Empty);
    }

    [Fact]
    [Feature("GRID-0014")]
    public void The_chart_type_follows_the_shape_of_the_data()
    {
        var settings = Charting.Default(Columns, Rows);
        (settings.LabelColumn, settings.Kind).ShouldBe((0, ChartKind.Bar));
        settings.ValueColumns.ShouldBe([1, 2]);

        // One series of a few non-negative parts: a pie; with a negative part, bars.
        Charting.Suggest(Columns, Rows, settings with { ValueColumns = [1] }).ShouldBe(ChartKind.Pie);
        Charting.Suggest(Columns, [["a", -1m, 1]], settings with { ValueColumns = [1] }).ShouldBe(ChartKind.Bar);
        Charting.Suggest(Columns, [["a", null, 1], ["b", 2m, 1]], settings with { ValueColumns = [1] }).ShouldBe(ChartKind.Pie, "an empty part is not negative");
        Charting.Suggest(Columns, [], settings with { ValueColumns = [1] }).ShouldBe(ChartKind.Bar);
        Charting.Suggest(Columns, [.. Enumerable.Range(0, 9).Select(i => new object?[] { "r", (decimal)i, i })], settings with { ValueColumns = [1] }).ShouldBe(ChartKind.Bar);

        // Many categories: a line; dates: a line; numbers against numbers: points.
        Charting.Suggest(Columns, [.. Enumerable.Range(0, 21).Select(i => new object?[] { "r", (decimal)i, i })], settings).ShouldBe(ChartKind.Line);
        ColumnInfo[] dated = [Column(0, "day", typeof(DateTime)), Column(1, "n", typeof(int))];
        Charting.Default(dated, [[DateTime.Today, 1]]).Kind.ShouldBe(ChartKind.Line);
        ColumnInfo[] numbers = [Column(0, "x", typeof(int)), Column(1, "y", typeof(int))];
        Charting.Suggest(numbers, [[1, 2]], new ChartSettings { LabelColumn = 0, ValueColumns = [1] }).ShouldBe(ChartKind.Scatter);
        Charting.Suggest(numbers, [[1, 2]], new ChartSettings { LabelColumn = 0, ValueColumns = [0, 1] }).ShouldBe(ChartKind.Bar);

        // Only numbers: no label column, every column a series.
        Charting.Default(numbers, [[1, 2]]).LabelColumn.ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => Charting.Default(null!, Rows));
        Should.Throw<ArgumentNullException>(() => Charting.Default(Columns, null!));
        Should.Throw<ArgumentNullException>(() => Charting.Suggest(null!, Rows, settings));
        Should.Throw<ArgumentNullException>(() => Charting.Suggest(Columns, null!, settings));
        Should.Throw<ArgumentNullException>(() => Charting.Suggest(Columns, Rows, null!));
    }

    [Fact]
    [Feature("GRID-0008", "GRID-0010")]
    public void Series_come_from_columns_or_from_rows()
    {
        var settings = new ChartSettings { LabelColumn = 0, ValueColumns = [1, 2] };
        var vertical = Charting.Build(Columns, Rows, settings);
        vertical.Categories.ShouldBe(["North", "South", string.Empty]);
        vertical.Series.Select(s => s.Name).ShouldBe(["sales", "cost"]);
        vertical.Series[1].Values.ShouldBe([80d, null, 90d]);

        var horizontal = Charting.Build(Columns, Rows, settings with { Direction = ChartDirection.Horizontal, LabelColumn = null });
        horizontal.Categories.ShouldBe(["sales", "cost"]);
        horizontal.Series.Select(s => s.Name).ShouldBe(["1", "2", "3"]);
        horizontal.Series[0].Values.ShouldBe([120.5, 80d]);

        Charting.Build(Columns, Rows, settings with { ValueColumns = [] }).ShouldBeSameAs(ChartData.Empty);
        Charting.Build(Columns, [], settings).ShouldBeSameAs(ChartData.Empty);
        Should.Throw<ArgumentNullException>(() => Charting.Build(null!, Rows, settings));
        Should.Throw<ArgumentNullException>(() => Charting.Build(Columns, null!, settings));
        Should.Throw<ArgumentNullException>(() => Charting.Build(Columns, Rows, null!));
    }

    [Fact]
    [Feature("GRID-0008")]
    public void Axes_take_round_steps_from_zero()
    {
        Charting.Axis(0, 143).ShouldBe((0, 150, 50));
        Charting.Axis(-12, 30).ShouldBe((-20, 30, 10));
        Charting.Axis(5, 5).ShouldBe((0, 5, 1));
        Charting.Axis(0, 0).ShouldBe((0, 1, 0.2));
        Charting.Axis(0, 9).ShouldBe((0, 10, 2));
        Charting.Axis(0, 12).ShouldBe((0, 12.5, 2.5));
        Charting.Axis(0, 50).ShouldBe((0, 50, 10));
    }

    [Fact]
    [Feature("GRID-0009")]
    public void An_insight_keeps_the_query_and_the_chart_by_column_names()
    {
        var settings = new ChartSettings { Kind = ChartKind.HorizontalBar, LabelColumn = 0, ValueColumns = [2], XAxisLabel = "x", YAxisLabel = "y", Legend = ChartLegend.None };
        using var json = JsonDocument.Parse(Charting.Insight("Sales", "SELECT 1", Columns, settings));
        var root = json.RootElement;
        root.GetProperty("kind").GetString().ShouldBe("dude.insight");
        root.GetProperty("query").GetString().ShouldBe("SELECT 1");
        var chart = root.GetProperty("chart");
        chart.GetProperty("type").GetString().ShouldBe("horizontalBar");
        chart.GetProperty("labelColumn").GetString().ShouldBe("region");
        chart.GetProperty("valueColumns")[0].GetString().ShouldBe("cost");
        chart.GetProperty("legend").GetString().ShouldBe("none");
        using var unlabelled = JsonDocument.Parse(Charting.Insight("n", "q", Columns, settings with { LabelColumn = null }));
        unlabelled.RootElement.GetProperty("chart").GetProperty("labelColumn").ValueKind.ShouldBe(JsonValueKind.Null);
        Should.Throw<ArgumentNullException>(() => Charting.Insight(null!, "q", Columns, settings));
        Should.Throw<ArgumentNullException>(() => Charting.Insight("n", null!, Columns, settings));
        Should.Throw<ArgumentNullException>(() => Charting.Insight("n", "q", null!, settings));
        Should.Throw<ArgumentNullException>(() => Charting.Insight("n", "q", Columns, null!));
    }
}
