using System.Globalization;
using System.Text;
using Dude.Sdk.Dialects;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;
using Dude.Tools.Editing;
using Dude.Tools.Export;
using Dude.Tools.Grid;

namespace Dude.Tools.Tests;

public class GridToolsTests
{
    private static readonly CultureInfo En = CultureInfo.InvariantCulture;

    private static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    [Fact]
    [Feature("GRID-0068", "GRID-0067", "GRID-0172", "GRID-0164")]
    public void Display_formats_apply_to_the_values_they_fit()
    {
        ValueDisplay.Format(null, DisplayFormat.Decimals2, En).ShouldBeNull();
        ValueDisplay.Format(1234.5m, DisplayFormat.Decimals2, En).ShouldBe("1,234.50");
        ValueDisplay.Format(1234567L, DisplayFormat.Thousands, En).ShouldBe("1,234,567");
        ValueDisplay.Format(0.255, DisplayFormat.Percent, En).ShouldBe("25.5 %");
        ValueDisplay.Format(1.5f, DisplayFormat.Decimals2, En).ShouldBe("1.50");
        ValueDisplay.Format(double.NaN, DisplayFormat.Decimals2, En).ShouldBeNull();
        ValueDisplay.Format(float.PositiveInfinity, DisplayFormat.Decimals2, En).ShouldBeNull();
        ValueDisplay.Format("text", DisplayFormat.Thousands, En).ShouldBeNull();
        ValueDisplay.Format("text", DisplayFormat.Percent, En).ShouldBeNull();
        ValueDisplay.Format("text", DisplayFormat.DateTime, En).ShouldBeNull();
        ValueDisplay.Format(new DateTime(2026, 3, 4, 5, 6, 7), DisplayFormat.Date, En).ShouldBe("03/04/2026");
        ValueDisplay.Format(new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero), DisplayFormat.DateTime, En).ShouldBe("03/04/2026 05:06:07");
        ValueDisplay.Format(new DateOnly(2026, 3, 4), DisplayFormat.Date, En).ShouldBe("03/04/2026");
        ValueDisplay.Format("x", DisplayFormat.Date, En).ShouldBeNull();
        ValueDisplay.Format(0, DisplayFormat.UnixTime, En).ShouldBe("1970-01-01 00:00:00 UTC");
        ValueDisplay.Format(1_700_000_000_000L, DisplayFormat.UnixTime, En).ShouldBe("2023-11-14 22:13:20 UTC");
        ValueDisplay.Format(long.MaxValue, DisplayFormat.UnixTime, En).ShouldBeNull();
        ValueDisplay.Format(1.5m, DisplayFormat.UnixTime, En).ShouldBeNull();
        ValueDisplay.Format(true, DisplayFormat.Check, En).ShouldBe("☑");
        ValueDisplay.Format(false, DisplayFormat.Check, En).ShouldBe("☐");
        ValueDisplay.Format(true, DisplayFormat.YesNo, En).ShouldBe("yes");
        ValueDisplay.Format(false, DisplayFormat.YesNo, En).ShouldBe("no");
        ValueDisplay.Format(1, DisplayFormat.Check, En).ShouldBeNull();
        ValueDisplay.Format(1, DisplayFormat.Default, En).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => ValueDisplay.Format(1, DisplayFormat.Default, null!));

        ValueDisplay.FormatsFor(typeof(bool?)).ShouldBe([DisplayFormat.Default, DisplayFormat.Check, DisplayFormat.YesNo]);
        ValueDisplay.FormatsFor(typeof(DateTime)).ShouldContain(DisplayFormat.Date);
        ValueDisplay.FormatsFor(typeof(DateTimeOffset)).ShouldContain(DisplayFormat.DateTime);
        ValueDisplay.FormatsFor(typeof(DateOnly)).ShouldContain(DisplayFormat.Date);
        ValueDisplay.FormatsFor(typeof(int)).ShouldContain(DisplayFormat.UnixTime);
        ValueDisplay.FormatsFor(typeof(long)).ShouldContain(DisplayFormat.UnixTime);
        foreach (var type in new[] { typeof(decimal), typeof(double), typeof(float), typeof(short) })
        {
            ValueDisplay.FormatsFor(type).ShouldBe([DisplayFormat.Default, DisplayFormat.Thousands, DisplayFormat.Decimals2, DisplayFormat.Percent]);
        }

        ValueDisplay.FormatsFor(typeof(string)).ShouldBe([DisplayFormat.Default]);
        ValueDisplay.FormatsFor(typeof(byte[]), "public.geometry").ShouldBe([DisplayFormat.Default, DisplayFormat.Wkt, DisplayFormat.Hex]);
        ValueDisplay.FormatsFor(typeof(string), "geography(Point,4326)").ShouldContain(DisplayFormat.Wkt);
        ValueDisplay.FormatsFor(typeof(int), "integer").ShouldContain(DisplayFormat.UnixTime);
        Should.Throw<ArgumentNullException>(() => ValueDisplay.FormatsFor(typeof(int), null!));
        ValueDisplay.Format("POINT(1 2)", DisplayFormat.Wkt, En).ShouldBe("POINT (1 2)");
        ValueDisplay.Format("text", DisplayFormat.Wkt, En).ShouldBeNull();
        ValueDisplay.Format(new byte[] { 1, 0xAB }, DisplayFormat.Hex, En).ShouldBe("0x01AB");
        ValueDisplay.Format("x", DisplayFormat.Hex, En).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => ValueDisplay.FormatsFor(null!));
    }

    [Fact]
    [Feature("GRID-0051", "GRID-0121", "GRID-0170", "GRID-0160")]
    public void Local_filters_match_any_cell_and_per_column_conditions()
    {
        object?[] row = ["Ada", 36, null];
        LocalFilter.Matches(row, Text, null).ShouldBeTrue();
        LocalFilter.Matches(row, Text, "ad").ShouldBeTrue();
        LocalFilter.Matches(row, Text, "zz").ShouldBeFalse();
        LocalFilter.Matches(row, Text, null, new Dictionary<int, string> { [1] = ">30", [2] = "NULL", [9] = "ignored" }).ShouldBeTrue();
        LocalFilter.Matches(row, Text, null, new Dictionary<int, string> { [1] = "<30" }).ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => LocalFilter.Matches(null!, Text, null));
        Should.Throw<ArgumentNullException>(() => LocalFilter.Matches(row, null!, null));

        LocalFilter.Condition("x", Text, " ").ShouldBeTrue();
        LocalFilter.Condition(null, Text, "null").ShouldBeTrue();
        LocalFilter.Condition("x", Text, "NULL").ShouldBeFalse();
        LocalFilter.Condition("x", Text, "!null").ShouldBeTrue();
        LocalFilter.Condition(null, Text, "!NULL").ShouldBeFalse();
        LocalFilter.Condition(null, Text, "x").ShouldBeFalse();
        LocalFilter.Condition(5, Text, ">=5").ShouldBeTrue();
        LocalFilter.Condition(5, Text, "<=4").ShouldBeFalse();
        LocalFilter.Condition(5, Text, ">4.5").ShouldBeTrue();
        LocalFilter.Condition(5, Text, "<5").ShouldBeFalse();
        LocalFilter.Condition(5, Text, "= 5").ShouldBeTrue();
        LocalFilter.Condition("b", Text, ">a").ShouldBeTrue();
        LocalFilter.Condition(5, Text, ">abc").ShouldBeFalse();
        LocalFilter.Condition("Grace", Text, "!race").ShouldBeFalse();
        LocalFilter.Condition("Grace", Text, "RAC").ShouldBeTrue();
        Should.Throw<ArgumentNullException>(() => LocalFilter.Condition(1, null!, "x"));
        Should.Throw<ArgumentNullException>(() => LocalFilter.Condition(1, Text, null!));
    }

    [Fact]
    [Feature("GRID-0147", "GRID-0245")]
    public void Find_moves_through_cells_and_wraps_around()
    {
        IReadOnlyList<IReadOnlyList<object?>> rows = [["a", "x"], [null, "ax"], ["b", "A"]];
        int[] columns = [0, 1];
        GridFind.Next(rows, columns, Text, "a", null).ShouldBe((0, 0));
        GridFind.Next(rows, columns, Text, "a", (0, 0)).ShouldBe((1, 1));
        GridFind.Next(rows, columns, Text, "a", (1, 1)).ShouldBe((2, 1));
        GridFind.Next(rows, columns, Text, "a", (2, 1)).ShouldBe((0, 0)); // wraps
        GridFind.Next(rows, columns, Text, "a", (1, 1), forward: false).ShouldBe((0, 0));
        GridFind.Next(rows, columns, Text, "a", null, forward: false).ShouldBe((2, 1));
        GridFind.Next(rows, [1], Text, "x", null).ShouldBe((0, 0)); // column index into the shown columns
        GridFind.Next(rows, columns, Text, "nothing", null).ShouldBeNull();
        GridFind.Next(rows, columns, Text, string.Empty, null).ShouldBeNull();
        GridFind.Next([], columns, Text, "a", null).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => GridFind.Next(null!, columns, Text, "a", null));
        Should.Throw<ArgumentNullException>(() => GridFind.Next(rows, null!, Text, "a", null));
        Should.Throw<ArgumentNullException>(() => GridFind.Next(rows, columns, null!, "a", null));
        Should.Throw<ArgumentNullException>(() => GridFind.Next(rows, columns, Text, null!, null));
    }

    [Fact]
    [Feature("GRID-0103", "GRID-0104")]
    public void Grouping_counts_and_sums_and_finds_duplicates()
    {
        IReadOnlyList<object?>[] rows = [["a", 1m], ["b", 2m], ["a", 3m], [null, 4m], [null, null], [new byte[] { 1 }, 1m], [new byte[] { 1 }, 2m]];
        var groups = Grouping.Of(rows, 0, 1);
        groups.Count.ShouldBe(4);
        groups[0].ShouldBe(new GroupRow(null, 2, 4m, 4m, 4m, 4m));
        var a = groups.Single(g => g.Key as string == "a");
        a.ShouldBe(new GroupRow("a", 2, 4m, 2m, 1m, 3m));
        groups.Single(g => g.Key is byte[]).Count.ShouldBe(2);
        Grouping.Of(rows, 0).Single(g => g.Key as string == "b").Count.ShouldBe(1);
        Grouping.Of(rows, 0, 1, duplicatesOnly: true).Select(g => g.Count).ShouldAllBe(c => c > 1);
        Grouping.Of(rows, 0, 1, duplicatesOnly: true).Count.ShouldBe(3);
        Should.Throw<ArgumentNullException>(() => Grouping.Of(null!, 0));
    }

    [Fact]
    [Feature("GRID-0059", "GRID-0090")]
    public void Heatmap_places_numbers_between_the_minimum_and_maximum()
    {
        var scale = Heatmap.Scale([10, 20m, 30.0, "x", null]);
        scale(10).ShouldBe(0);
        scale(20).ShouldBe(0.5);
        scale(30).ShouldBe(1);
        scale("x").ShouldBeNull();
        Heatmap.Scale([5, 5])(5).ShouldBe(0.5);
        Heatmap.Scale(["x"])(1).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => Heatmap.Scale(null!));
        Heatmap.Color(0).ShouldBe("#6658A6FF");
        Heatmap.Color(1).ShouldBe("#66F85149");
        Heatmap.Color(7).ShouldBe("#66F85149");
        Heatmap.Color(0.5).ShouldBe("#66A87CA4");
    }

    [Fact]
    [Feature("GRID-0075", "GRID-0145")]
    public void Compare_matches_rows_by_key_and_lists_the_differences()
    {
        string[] columns = ["id", "name", "price"];
        IReadOnlyList<object?>[] left = [[1, "a", 1m], [2, "b", 2m], [3, "c", null], [4, "d", 4m]];
        IReadOnlyList<object?>[] right = [[1L, "a", 1.0m], [2, "B", 2m], [3, "c", 0m], [5, "e", 5m]];
        var (differences, same) = DataCompare.Compare(columns, left, right, ["id"]);
        same.ShouldBe(1);
        differences.Count.ShouldBe(4);
        differences[0].ShouldBe(new DataDifference([2], DifferenceKind.Changed, ["name"]), new DifferenceComparer());
        differences[1].Columns.ShouldBe(["price"]);
        differences[2].Kind.ShouldBe(DifferenceKind.Removed);
        differences[2].Key.ShouldBe([4]);
        differences[3].Kind.ShouldBe(DifferenceKind.Added);
        differences[3].Key.ShouldBe([5]);
        Should.Throw<ArgumentException>(() => DataCompare.Compare(columns, left, right, []));
        Should.Throw<ArgumentException>(() => DataCompare.Compare(columns, left, right, ["nope"]));
        Should.Throw<ArgumentNullException>(() => DataCompare.Compare(null!, left, right, ["id"]));
        Should.Throw<ArgumentNullException>(() => DataCompare.Compare(columns, null!, right, ["id"]));
        Should.Throw<ArgumentNullException>(() => DataCompare.Compare(columns, left, null!, ["id"]));
        Should.Throw<ArgumentNullException>(() => DataCompare.Compare(columns, left, right, null!));
    }

    private sealed class DifferenceComparer : IEqualityComparer<DataDifference>
    {
        public bool Equals(DataDifference? x, DataDifference? y) =>
            x!.Kind == y!.Kind && x.Key.SequenceEqual(y.Key) && x.Columns.SequenceEqual(y.Columns);

        public int GetHashCode(DataDifference obj) => 0;
    }

    [Fact]
    [Feature("GRID-0097")]
    public void History_goes_back_and_forward()
    {
        var history = new NavigationHistory<string>();
        history.CanGoBack.ShouldBeFalse();
        history.TryBack("now", out _).ShouldBeFalse();
        history.Leave("a");
        history.Leave("b");
        history.TryBack("c", out var state).ShouldBeTrue();
        state.ShouldBe("b");
        history.CanGoForward.ShouldBeTrue();
        history.TryForward("b", out state).ShouldBeTrue();
        state.ShouldBe("c");
        history.TryForward("c", out _).ShouldBeFalse();
        history.TryBack("c", out _).ShouldBeTrue();
        history.Leave("x"); // somewhere new: forward is gone
        history.CanGoForward.ShouldBeFalse();
    }

    [Fact]
    [Feature("GRID-0156", "IOEX-0033")]
    public void Export_settings_are_saved_as_JSON_and_read_back()
    {
        var options = new ExportOptions
        {
            Format = ExportFormat.Dsv,
            Delimiter = ";",
            Quoting = QuoteMode.Always,
            Header = false,
            NullText = "NULL",
            LineEnding = "\r\n",
            ByteOrderMark = true,
            Encoding = ExportSettings.EncodingNamed("utf-16"),
            DateTimeFormat = "yyyy",
            Binary = BinaryFormat.Base64,
            Pretty = false,
            RowsPerInsert = 50,
        };
        var back = ExportSettings.FromJson(ExportSettings.ToJson(options)).ShouldNotBeNull();
        back.ShouldBe(options with { Encoding = back.Encoding });
        back.Encoding.WebName.ShouldBe("utf-16");
        ExportSettings.FromJson("{}").ShouldBe(new ExportOptions { Format = ExportFormat.Csv, Header = false, Pretty = false, Encoding = ExportSettings.EncodingNamed(null) } with { Encoding = ExportSettings.FromJson("{}")!.Encoding });
        ExportSettings.FromJson("null").ShouldBeNull();
        ExportSettings.FromJson("not json").ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => ExportSettings.FromJson(null!));
        Should.Throw<ArgumentNullException>(() => ExportSettings.ToJson(null!));

        ExportSettings.EncodingNamed("utf-16BE").WebName.ShouldBe("utf-16BE");
        ExportSettings.EncodingNamed("iso-8859-1").ShouldBe(Encoding.Latin1);
        ExportSettings.EncodingNamed("us-ascii").ShouldBe(Encoding.ASCII);
        ExportSettings.EncodingNamed("klingon").WebName.ShouldBe("utf-8");
        ExportSettings.Encodings.Select(e => ExportSettings.EncodingNamed(e).WebName.ToUpperInvariant()).ShouldBe(ExportSettings.Encodings.Select(e => e.ToUpperInvariant()));
        foreach (var format in Enum.GetValues<ExportFormat>())
        {
            ExportSettings.Extension(format).ShouldStartWith(".");
        }

        ExportSettings.Extension(ExportFormat.Xlsx).ShouldBe(".xlsx");
    }

    [Fact]
    [Feature("DATA-0062")]
    public async Task Submitted_statements_are_reported_for_the_history()
    {
        var session = new EditorSession { Respond = sql => sql.StartsWith("INSERT", StringComparison.Ordinal) ? (-1, "boom") : (1, null) };
        var runs = new List<StatementRun>();
        var table = new TableRef(null, "t");
        var pg = new SqlDialect { Name = "pg", IdentifierCase = IdentifierCase.Lower };
        RowChange[] changes = [new(ChangeKind.Update, table) { Key = [new("id", 1)], Values = [new CellAssignment("a", 2)] }, new(ChangeKind.Insert, table) { Values = [new CellAssignment("a", 3)] }];
        await ChangeSubmitter.SubmitAsync(session, new DmlBuilder(pg), changes, executed: runs.Add, cancellationToken: TestContext.Current.CancellationToken);
        runs.Select(r => (r.Sql, r.RowsAffected, r.Error)).ShouldBe([("UPDATE t SET a = 2 WHERE id = 1", 1L, (string?)null), ("INSERT INTO t (a) VALUES (3)", 0L, "boom")]);
        runs[0].Duration.ShouldBeGreaterThanOrEqualTo(TimeSpan.Zero);
    }

    [Fact]
    public async Task A_failing_session_restores_the_transaction_mode_and_passes_the_error_on()
    {
        var table = new TableRef(null, "t");
        var pg = new SqlDialect { Name = "pg", IdentifierCase = IdentifierCase.Lower };
        RowChange[] changes = [new(ChangeKind.Insert, table) { Values = [new CellAssignment("a", 3)] }];
        foreach (var mode in (TransactionMode[])[TransactionMode.Auto, TransactionMode.Manual])
        {
            foreach (var slow in (bool[])[false, true])
            {
                var session = new EditorSession { TransactionMode = mode, SlowModeChanges = slow, Respond = _ => throw new InvalidOperationException("connection lost") };
                await Should.ThrowAsync<InvalidOperationException>(() => ChangeSubmitter.SubmitAsync(session, new DmlBuilder(pg), changes, cancellationToken: TestContext.Current.CancellationToken));
                session.TransactionMode.ShouldBe(mode);
                session.Respond = _ => (1, null);
                (await ChangeSubmitter.SubmitAsync(session, new DmlBuilder(pg), changes, cancellationToken: TestContext.Current.CancellationToken)).Succeeded.ShouldBeTrue();
            }
        }
    }
}

public sealed class ExportVariableTests
{
    [Fact]
    public void Variables_in_file_names_are_replaced_and_unknown_ones_kept()
    {
        var values = new Dictionary<string, string> { ["table"] = "parts", ["date"] = "2026-12-04" };
        ExportSettings.ExpandVariables("/x/${table}-${DATE}-${nope}.csv", values).ShouldBe("/x/parts-2026-12-04-${nope}.csv");
        ExportSettings.ExpandVariables("plain", values).ShouldBe("plain");
        Should.Throw<ArgumentNullException>(() => ExportSettings.ExpandVariables(null!, values));
        Should.Throw<ArgumentNullException>(() => ExportSettings.ExpandVariables("x", null!));
    }
}
