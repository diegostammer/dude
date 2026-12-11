using Dude.Tools.Export;
using Dude.Tools.Grid;
using Dude.Tools.Import;

namespace Dude.Tools.Tests;

/// <summary>Find options and replacing in the grid; Excel's number format and limits.</summary>
public class GridFindAndExcelTests
{
    private static string Text(object? value) => value?.ToString() ?? string.Empty;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Feature("GRID-0001")]
    public void Find_options_compare_case_whole_words_and_patterns_within_a_scope()
    {
        IReadOnlyList<IReadOnlyList<object?>> rows = [["apple pie", "x"], ["Apple", "pineapple"]];
        int[] columns = [0, 1];
        GridFind.Next(rows, columns, Text, "Apple", null, options: new GridFindOptions(MatchCase: true)).ShouldBe((1, 0));
        GridFind.Next(rows, columns, Text, "apple", (0, 0), options: new GridFindOptions(WholeWord: true)).ShouldBe((1, 0));
        GridFind.Next(rows, columns, Text, "^pine", null, options: new GridFindOptions(Regex: true)).ShouldBe((1, 1));
        GridFind.Next(rows, columns, Text, "apple", null, scope: (row, column) => column == 1).ShouldBe((1, 1));
        GridFind.Next(rows, columns, Text, "(", null, options: new GridFindOptions(Regex: true)).ShouldBeNull();
        GridFind.Pattern("(", new GridFindOptions(Regex: true)).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => GridFind.Pattern(null!));

        var options = new GridFindOptions(Regex: true);
        GridFind.Replace("apple pie", GridFind.Pattern("(a)pple", options)!, "$1-", options).ShouldBe("a- pie");
        var plain = new GridFindOptions();
        GridFind.Replace("apple", GridFind.Pattern("apple", plain)!, "$1", plain).ShouldBe("$1");
        Should.Throw<ArgumentNullException>(() => GridFind.Replace("a", null!, "b", plain));
        Should.Throw<ArgumentNullException>(() => GridFind.Replace("a", GridFind.Pattern("a")!, "b", null!));
    }

    [Fact]
    [Feature("GRID-0004")]
    public async Task Excel_files_stop_at_the_sheet_limits_and_tell_which()
    {
        var told = new List<ExcelLimit>();
        var options = new ExportOptions
        {
            Format = ExportFormat.Xlsx,
            NumberFormat = "0.0",
            ExcelLimitReached = told.Add,
            ExcelMaxRows = 3,
            ExcelMaxColumns = 2,
            ExcelMaxCellText = 4,
        };
        using var file = new MemoryStream();
        var count = await RowExporter.WriteAsync(file, Sample.Columns, Sample.Rows.Concat(Sample.Rows).ToAsyncEnumerable(), options, null, Ct);
        count.ShouldBe(2);
        told.ShouldBe([ExcelLimit.Columns, ExcelLimit.CellText, ExcelLimit.Rows]);
        var back = TabularReaders.ReadXlsx(new MemoryStream(file.ToArray()));
        back.Columns.Count.ShouldBe(2);

        // Without a listener the limits still hold.
        using var quiet = new MemoryStream();
        (await RowExporter.WriteAsync(quiet, Sample.Columns, Sample.Rows.ToAsyncEnumerable(), options with { ExcelLimitReached = null }, null, Ct)).ShouldBe(2);
    }

    [Fact]
    [Feature("GRID-0004")]
    public void The_number_format_is_saved_with_the_export_settings()
    {
        var back = ExportSettings.FromJson(ExportSettings.ToJson(new ExportOptions { Format = ExportFormat.Xlsx, NumberFormat = "#,##0.00" }))!;
        back.NumberFormat.ShouldBe("#,##0.00");
        ExportSettings.FromJson(ExportSettings.ToJson(new ExportOptions()))!.NumberFormat.ShouldBeNull();
    }
}
