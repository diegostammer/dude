using System.Globalization;
using System.Text;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Sessions;
using Dude.Tools.Export;
using Dude.Tools.Import;

namespace Dude.Tools.Tests;

internal static class Sample
{
    public static readonly ColumnInfo[] Columns =
    [
        new() { Ordinal = 0, Name = "id", TypeName = "int4", ClrType = typeof(int) },
        new() { Ordinal = 1, Name = "name", TypeName = "text", ClrType = typeof(string) },
        new() { Ordinal = 2, Name = "price", TypeName = "numeric", ClrType = typeof(decimal) },
        new() { Ordinal = 3, Name = "active", TypeName = "bool", ClrType = typeof(bool) },
        new() { Ordinal = 4, Name = "born", TypeName = "date", ClrType = typeof(DateTime) },
    ];

    public static readonly object?[][] Rows =
    [
        [1, "Ann", 9.5m, true, new DateTime(2026, 1, 2)],
        [2, "O'Brien, \"Bob\"", null, false, new DateTime(2026, 1, 2, 10, 30, 0)],
        [3, "line\nbreak|pipe", 1000m, null, null],
    ];

    public static Task<string> Export(ExportOptions options) => RowExporter.ToTextAsync(Columns, Rows, options, PostgresDialect.Instance);
}

public class ExportTests
{
    private sealed class Plain
    {
        public override string ToString() => "plain";
    }

    private sealed class Broken
    {
        public override string ToString() => throw new InvalidOperationException("unreadable");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Feature("IOEX-0009", "IOEX-0034", "IOEX-0010", "IOEX-0038", "IOEX-0076", "IOEX-0063")]
    public async Task Writes_delimited_text_with_rfc4180_quoting()
    {
        (await Sample.Export(new ExportOptions())).ShouldBe(
            "id,name,price,active,born\n1,Ann,9.5,true,2026-01-02\n2,\"O'Brien, \"\"Bob\"\"\",,false,2026-01-02T10:30:00\n3,\"line\nbreak|pipe\",1000,,\n");
        (await Sample.Export(ExportOptions.For(ExportFormat.Tsv) with { Header = false, NullText = "\\N", MaxRows = 1 })).ShouldBe("1\tAnn\t9.5\ttrue\t2026-01-02\n");
        (await Sample.Export(new ExportOptions { Format = ExportFormat.Dsv, Delimiter = "|", Quoting = QuoteMode.Strings, Columns = [0, 1], LineEnding = "\r\n" }))
            .ShouldBe("\"id\"|\"name\"\r\n1|\"Ann\"\r\n2|\"O'Brien, \"\"Bob\"\"\"\r\n3|\"line\nbreak|pipe\"\r\n");
        (await Sample.Export(new ExportOptions { Quoting = QuoteMode.Always, Columns = [0] })).ShouldBe("\"id\"\n\"1\"\n\"2\"\n\"3\"\n");
        (await Sample.Export(new ExportOptions { Quoting = QuoteMode.Never, Columns = [1], MaxRows = 2 })).ShouldBe("name\nAnn\nO'Brien, \"Bob\"\n");
        RowExporter.Field("", false, ",", new ExportOptions()).ShouldBe("\"\"", "an empty string differs from NULL when NULL is written as nothing");
        RowExporter.Field("", false, ",", new ExportOptions { NullText = "NULL" }).ShouldBe(string.Empty);

        using var withBom = new MemoryStream();
        await RowExporter.WriteAsync(withBom, Sample.Columns, Sample.Rows.ToAsyncEnumerable(), new ExportOptions { ByteOrderMark = true, Encoding = new UTF8Encoding(false) }, null, Ct);
        withBom.ToArray()[..3].ShouldBe(Encoding.UTF8.GetPreamble());
    }

    [Fact]
    [Feature("IOEX-0037", "GRID-0027", "IOEX-0012")]
    public async Task Writes_json_markdown_html_xml_and_text()
    {
        var json = await Sample.Export(new ExportOptions { Format = ExportFormat.Json, Pretty = false });
        json.ShouldBe("[{\"id\":1,\"name\":\"Ann\",\"price\":9.5,\"active\":true,\"born\":\"2026-01-02\"},{\"id\":2,\"name\":\"O'Brien, \\\"Bob\\\"\",\"price\":null,\"active\":false,\"born\":\"2026-01-02T10:30:00\"},{\"id\":3,\"name\":\"line\\nbreak|pipe\",\"price\":1000,\"active\":null,\"born\":null}]\n");
        var pretty = await Sample.Export(new ExportOptions { Format = ExportFormat.Json, Columns = [0], MaxRows = 2 });
        pretty.ShouldBe("[\n  {\n    \"id\": 1\n  },\n  {\n    \"id\": 2\n  }\n]\n");
        (await RowExporter.ToTextAsync(Sample.Columns, [], new ExportOptions { Format = ExportFormat.Json })).ShouldBe("[]\n");
        (await Sample.Export(new ExportOptions { Format = ExportFormat.JsonLines, Columns = [0, 3] })).ShouldBe("{\"id\":1,\"active\":true}\n{\"id\":2,\"active\":false}\n{\"id\":3,\"active\":null}\n");

        (await Sample.Export(new ExportOptions { Format = ExportFormat.Markdown, NullText = "∅" })).ShouldBe(
            "| id | name | price | active | born |\n|---:|---|---:|---|---|\n| 1 | Ann | 9.5 | true | 2026-01-02 |\n| 2 | O'Brien, \"Bob\" | ∅ | false | 2026-01-02T10:30:00 |\n| 3 | line<br>break\\|pipe | 1000 | ∅ | ∅ |\n");

        var html = await Sample.Export(new ExportOptions { Format = ExportFormat.Html, TableName = "Q&A" });
        html.ShouldContain("<title>Q&amp;A</title>");
        html.ShouldContain("<th>name</th>");
        html.ShouldContain("<td class=\"n\">9.5</td>");
        html.ShouldContain("<td>O&#39;Brien, &quot;Bob&quot;</td>");
        html.ShouldContain("<td class=\"null\"></td>");

        var xml = await Sample.Export(new ExportOptions { Format = ExportFormat.Xml, TableName = "my rows", Columns = [0, 2], MaxRows = 2 });
        xml.ShouldContain("<my_x0020_rows>");
        xml.ShouldContain("<price>9.5</price>");
        xml.ShouldContain("<price xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />");

        (await Sample.Export(new ExportOptions { Format = ExportFormat.Text, Columns = [0, 1, 3], NullText = "NULL" })).ShouldBe(
            "id | name            | active\n---+-----------------+-------\n 1 | Ann             | true\n 2 | O'Brien, \"Bob\"  | false\n 3 | line break|pipe | NULL\n");
        (await RowExporter.ToTextAsync(Sample.Columns, [], new ExportOptions { Format = ExportFormat.Text, Header = false, Columns = [0] })).ShouldBe(string.Empty);
    }

    [Fact]
    [Feature("IOEX-0035", "GRID-0197", "IOEX-0062")]
    public async Task Writes_insert_statements_in_batches()
    {
        (await Sample.Export(new ExportOptions { Format = ExportFormat.SqlInsert, TableName = "sales.Orders", Columns = [0, 1], MaxRows = 2 })).ShouldBe(
            "INSERT INTO sales.\"Orders\" (id, name) VALUES (1, 'Ann');\nINSERT INTO sales.\"Orders\" (id, name) VALUES (2, 'O''Brien, \"Bob\"');\n");
        (await Sample.Export(new ExportOptions { Format = ExportFormat.SqlInsert, TableName = "t", RowsPerInsert = 2 })).ShouldBe(
            "INSERT INTO t (id, name, price, active, born) VALUES\n    (1, 'Ann', 9.5, TRUE, '2026-01-02'),\n    (2, 'O''Brien, \"Bob\"', NULL, FALSE, '2026-01-02 10:30:00');\nINSERT INTO t (id, name, price, active, born) VALUES (3, 'line\nbreak|pipe', 1000, NULL, NULL);\n");
        var odd = new[] { new ColumnInfo { Ordinal = 0, Name = "v", TypeName = "text" } };
        (await RowExporter.ToTextAsync(odd, [[new TruncatedValue("abc", 10)], [new UnreadableValue("x", "(1,2)", "?")]], new ExportOptions { Format = ExportFormat.SqlInsert }, PostgresDialect.Instance))
            .ShouldBe("INSERT INTO data (v) VALUES ('abc');\nINSERT INTO data (v) VALUES ('(1,2)');\n");
        await Should.ThrowAsync<ArgumentNullException>(() => RowExporter.ToTextAsync(odd, [], new ExportOptions { Format = ExportFormat.SqlInsert }));
    }

    [Fact]
    [Feature("IOEX-0036")]
    public async Task Writes_xlsx_that_reads_back_with_types()
    {
        using var file = new MemoryStream();
        var count = await RowExporter.WriteAsync(file, Sample.Columns, Sample.Rows.ToAsyncEnumerable(), new ExportOptions { Format = ExportFormat.Xlsx, TableName = "Sales/2026" }, null, Ct);
        count.ShouldBe(3);
        file.Position = 0;
        TabularReaders.XlsxSheets(file).ShouldBe(["Sales2026"]);
        file.Position = 0;
        var back = TabularReaders.ReadXlsx(file);
        back.Columns.ShouldBe(["id", "name", "price", "active", "born"]);
        back.Rows[0].ShouldBe([1L, "Ann", 9.5m, true, new DateTime(2026, 1, 2)]);
        back.Rows[1][2].ShouldBeNull();
        back.Rows[2][1].ShouldBe("line\nbreak|pipe");

        // Not seekable: buffered.
        using var pipe = new NonSeekable();
        var wide = new[] { new ColumnInfo { Ordinal = 0, Name = "v", TypeName = "x" } };
        object?[][] values = [[DateTimeOffset.UnixEpoch], [new DateOnly(2026, 3, 4)], [double.NaN], [float.PositiveInfinity], [12.5f], [new byte[] { 1 }], [7L]];
        await RowExporter.WriteAsync(pipe, wide, values.ToAsyncEnumerable(), new ExportOptions { Format = ExportFormat.Xlsx, TableName = "???", Header = false }, null, Ct);
        var read = TabularReaders.ReadXlsx(new MemoryStream(pipe.Written.ToArray()), header: false);
        read.Rows.Select(r => r[0]).ShouldBe([new DateTime(1970, 1, 1), new DateTime(2026, 3, 4), "NaN", "Infinity", 12.5m, "\\x01", 7L]);
        await Should.ThrowAsync<ArgumentNullException>(() => RowExporter.WriteAsync(null!, wide, values.ToAsyncEnumerable(), new ExportOptions(), null, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => RowExporter.WriteAsync(pipe, null!, values.ToAsyncEnumerable(), new ExportOptions(), null, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => RowExporter.WriteAsync(pipe, wide, null!, new ExportOptions(), null, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => RowExporter.WriteAsync(pipe, wide, values.ToAsyncEnumerable(), null!, null, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => RowExporter.ToTextAsync(wide, null!, new ExportOptions()));
        await Should.ThrowAsync<ArgumentNullException>(() => RowExporter.ToTextAsync(wide, [], null!));
    }

    [Fact]
    [Feature("IOEX-0009")]
    public async Task An_export_that_fails_midway_stops_reading_and_an_unknown_format_writes_text()
    {
        var one = new[] { new ColumnInfo { Ordinal = 0, Name = "v", TypeName = "text" } };
        var read = 0;
        IEnumerable<object?[]> Rows()
        {
            foreach (var value in new object[] { new Broken(), 1 })
            {
                read++;
                yield return [value];
            }
        }

        (await Should.ThrowAsync<InvalidOperationException>(() => RowExporter.ToTextAsync(one, Rows(), new ExportOptions { Format = ExportFormat.Csv }))).Message.ShouldBe("unreadable");
        read.ShouldBe(1);
        (await RowExporter.ToTextAsync(one, [[1]], new ExportOptions { Format = (ExportFormat)99 })).ShouldBe(await RowExporter.ToTextAsync(one, [[1]], new ExportOptions { Format = ExportFormat.Text }));
    }

    [Fact]
    [Feature("IOEX-0009")]
    public async Task Rows_that_arrive_one_at_a_time_from_the_server_are_written_as_they_come()
    {
        static async IAsyncEnumerable<object?[]> Arriving()
        {
            foreach (var row in Sample.Rows)
            {
                await Task.Yield();
                yield return row;
            }
        }

        using var output = new MemoryStream();
        (await RowExporter.WriteAsync(output, Sample.Columns, Arriving(), new ExportOptions { Format = ExportFormat.Csv }, null, Ct)).ShouldBe(3);
        Encoding.UTF8.GetString(output.ToArray()).ShouldBe(await Sample.Export(new ExportOptions { Format = ExportFormat.Csv }));
    }

    private sealed class NonSeekable : Stream
    {
        public MemoryStream Written { get; } = new();

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => Written.Write(buffer, offset, count);
    }

    [Fact]
    [Feature("GRID-0028", "GRID-0069")]
    public void Formats_values_consistently()
    {
        var options = new ExportOptions();
        ValueText.Format(null, options).ShouldBeNull();
        ValueText.Format(DBNull.Value, options).ShouldBeNull();
        ValueText.Format(new byte[] { 0xAB }, options).ShouldBe("\\xAB");
        ValueText.Format(new byte[] { 0xAB }, options with { Binary = BinaryFormat.Base64 }).ShouldBe("qw==");
        ValueText.Format(new DateTime(2026, 5, 6, 7, 8, 9), options with { DateTimeFormat = "dd/MM/yyyy HH:mm" }).ShouldBe("06/05/2026 07:08");
        ValueText.Format(new DateTimeOffset(2026, 5, 6, 7, 8, 9, TimeSpan.FromHours(2)), options).ShouldBe("2026-05-06T07:08:09+02:00");
        ValueText.Format(new DateTimeOffset(2026, 5, 6, 7, 8, 9, TimeSpan.Zero), options with { DateTimeFormat = "yyyy" }).ShouldBe("2026");
        ValueText.Format(new DateOnly(2026, 5, 6), options).ShouldBe("2026-05-06");
        ValueText.Format(new TimeOnly(7, 8, 9), options).ShouldBe("07:08:09");
        var comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        comma.NumberFormat.NumberDecimalSeparator = ",";
        ValueText.Format(1234.5m, options with { Culture = comma }).ShouldBe("1234,5");
        ValueText.Format(new[] { 1, 2 }, options).ShouldBe("{1,2}");
        ValueText.Format(new object?[] { "a", null }, options).ShouldBe("{a,NULL}");
        ValueText.Format(new TruncatedValue("abc", 9), options).ShouldBe("abc");
        ValueText.Format(new Uri("https://x.dev"), options).ShouldBe("https://x.dev/");
        ValueText.Format(Guid.Empty, options).ShouldBe("00000000-0000-0000-0000-000000000000");
        ValueText.IsNumber(1.5f).ShouldBeTrue();
        ValueText.Format(new Plain(), options).ShouldBe("plain");
        ValueText.IsNumber("1").ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => ValueText.Format(1, null!));
        ExportOptions.For(ExportFormat.Json).Format.ShouldBe(ExportFormat.Json);
    }

    [Fact]
    public async Task Json_keeps_number_kinds_and_writes_odd_values_as_text()
    {
        var column = new[] { new ColumnInfo { Ordinal = 0, Name = "v", TypeName = "x" } };
        object?[][] rows = [[1.25], [double.NaN], [2.5f], [float.NaN], [(byte)3], [ulong.MaxValue], [new byte[] { 1 }]];
        (await RowExporter.ToTextAsync(column, rows, new ExportOptions { Format = ExportFormat.JsonLines })).ShouldBe(
            "{\"v\":1.25}\n{\"v\":\"NaN\"}\n{\"v\":2.5}\n{\"v\":\"NaN\"}\n{\"v\":3}\n{\"v\":18446744073709551615}\n{\"v\":\"\\\\x01\"}\n");
    }
}

public class ReaderTests
{
    [Fact]
    [Feature("IOEX-0040", "IOEX-0020", "IOEX-0064", "DATA-0029")]
    public void Reads_csv_with_quotes_line_breaks_and_detected_delimiters()
    {
        var data = TabularReaders.ReadCsv("﻿id;name;note\r\n1;\"Smith; John\";\"says \"\"hi\"\"\nthen leaves\"\r\n2;Ann;\\N\r\n3;;x;extra\n");
        data.Columns.ShouldBe(["id", "name", "note", "column4"]);
        data.Rows.Count.ShouldBe(3);
        data.Rows[0].ShouldBe(["1", "Smith; John", "says \"hi\"\nthen leaves", null]);
        data.Rows[1][2].ShouldBeNull();
        data.Rows[2].ShouldBe(["3", null, "x", "extra"]);

        TabularReaders.DetectDelimiter("a\tb\tc\n1\t2\t3").ShouldBe('\t');
        TabularReaders.DetectDelimiter("a|b\n1|2").ShouldBe('|');
        TabularReaders.DetectDelimiter("single column\nvalue").ShouldBe(',');
        TabularReaders.DetectDelimiter(" \n").ShouldBe(',', "nothing to count");
        Should.Throw<ArgumentNullException>(() => TabularReaders.DetectDelimiter(null!));
    }

    [Fact]
    [Feature("IOEX-0027", "IOEX-0021")]
    public void Honours_reader_options()
    {
        var options = new CsvReadOptions { Delimiter = ',', Header = false, SkipLines = 2, TrimFields = true, NullValues = ["NULL"], Escape = '\\' };
        var data = TabularReaders.ReadCsv("# export of 2026\n# by DUDE\n a , \"b\\\"c\" ,NULL\n d ,, \n", options);
        data.Columns.ShouldBe(["column1", "column2", "column3"]);
        data.Rows[0].ShouldBe(["a", "b\"c", null]);
        data.Rows[1].ShouldBe(["d", "", ""]);
        TabularReaders.ReadCsv("", options).Columns.ShouldBeEmpty();
        TabularReaders.ReadCsv("h1,,h3\nx", new CsvReadOptions()).Columns.ShouldBe(["h1", "column2", "h3"]);
        TabularReaders.ReadCsv("a,b\n\"\"", new CsvReadOptions()).Rows.Single()[0].ShouldBeNull("an empty quoted field reads as the empty-string null value");
        TabularReaders.ReadCsv("a\n\"x\" y", new CsvReadOptions { Delimiter = ',' }).Rows.Single()[0].ShouldBe("x y");
        TabularReaders.ReadCsv(new MemoryStream(Encoding.Latin1.GetBytes("n\nJosé")), new CsvReadOptions { Encoding = Encoding.Latin1 }).Rows.Single()[0].ShouldBe("José");
        TabularReaders.ReadCsv(new MemoryStream("x\n1"u8.ToArray())).Rows.Single()[0].ShouldBe("1");
        Should.Throw<ArgumentNullException>(() => TabularReaders.ReadCsv((string)null!));
        Should.Throw<ArgumentNullException>(() => TabularReaders.ReadCsv((Stream)null!));
    }

    [Fact]
    [Feature("IOEX-0003", "IOEX-0088")]
    public void Reads_json_arrays_and_json_lines()
    {
        var array = TabularReaders.ReadJson("""[{"id": 1, "name": "Ann", "tags": ["a"], "ok": true}, {"id": 2.5, "extra": null, "ok": false}, 7]""");
        array.Columns.ShouldBe(["id", "name", "tags", "ok", "extra"]);
        array.Rows[0].ShouldBe([1L, "Ann", "[\"a\"]", true, null]);
        array.Rows[1].ShouldBe([2.5m, null, null, false, null]);
        var lines = TabularReaders.ReadJson("{\"a\": 1}\n\n{\"b\": \"x\"}\n");
        lines.Columns.ShouldBe(["a", "b"]);
        lines.Rows[1].ShouldBe([null, "x"]);
        Should.Throw<ArgumentNullException>(() => TabularReaders.ReadJson(null!));
    }

    [Fact]
    [Feature("IOEX-0041")]
    public void Reads_xlsx_sheets_shared_strings_and_dates()
    {
        using var file = XlsxFixture.Build();
        TabularReaders.XlsxSheets(file).ShouldBe(["First", "Second"]);
        file.Position = 0;
        var first = TabularReaders.ReadXlsx(file);
        first.Columns.ShouldBe(["name", "when", "column3"]);
        first.Rows[0].ShouldBe(["shared text", new DateTime(2026, 1, 2), null]);
        first.Rows[1].ShouldBe(["inline", 1.5m, "#N/A"]);
        first.Rows[2].ShouldBe([false, null, null], "a gap between cells reads as NULL");
        first.Rows[3].ShouldBe([true, DateTime.FromOADate(0.5), 12L]);
        first.Rows[4].ShouldBe([true, 3L, null]);
        TabularReaders.ReadXlsx(XlsxFixture.Unstyled(), header: false).Rows.Single().ShouldBe([5L]);
        file.Position = 0;
        TabularReaders.ReadXlsx(file, "second", header: false).Rows.Single().ShouldBe(["formula text", new DateTime(2026, 1, 2, 12, 0, 0), null]);
        file.Position = 0;
        Should.Throw<FormatException>(() => TabularReaders.ReadXlsx(file, "missing")).Message.ShouldContain("missing");
        TabularReaders.ColumnIndex("AB12").ShouldBe(27);
        TabularReaders.ColumnIndex(null).ShouldBeNull();
        TabularReaders.ReadXlsx(XlsxFixture.Empty()).Columns.ShouldBeEmpty();
        Should.Throw<FormatException>(() => TabularReaders.ReadXlsx(XlsxFixture.NoSheets())).Message.ShouldContain("no sheets");
        Should.Throw<FormatException>(() => TabularReaders.ReadXlsx(XlsxFixture.NoWorkbook())).Message.ShouldContain("no workbook");
        TabularReaders.XlsxSheets(XlsxFixture.NoWorkbook()).ShouldBeEmpty();
        TabularReaders.XlsxSheets(XlsxFixture.NoSheets()).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => TabularReaders.ReadXlsx(null!));
        Should.Throw<ArgumentNullException>(() => TabularReaders.XlsxSheets(null!));
    }

    [Fact]
    [Feature("IOEX-0004", "IOEX-0073")]
    public void Infers_types_and_writes_create_table()
    {
        TypeInference.Infer(["1", "2", null]).ShouldBe(InferredType.Integer);
        TypeInference.Infer(["1", "9999999999"]).ShouldBe(InferredType.BigInt);
        TypeInference.Infer(["1", "2.5", "1e3"]).ShouldBe(InferredType.Decimal);
        TypeInference.Infer(["007"]).ShouldBe(InferredType.Text, "leading zeros are codes, not numbers");
        TypeInference.Infer(["0", "-0"]).ShouldBe(InferredType.Integer);
        TypeInference.Infer(["TRUE", "false"]).ShouldBe(InferredType.Boolean);
        TypeInference.Infer(["2026-01-02", "31/12/2026"]).ShouldBe(InferredType.Date);
        TypeInference.Infer(["2026-01-02", "2026-01-02 10:00:00"]).ShouldBe(InferredType.Timestamp);
        TypeInference.Infer(["2026-01-02 10:00"]).ShouldBe(InferredType.Timestamp);
        TypeInference.Infer([Guid.NewGuid().ToString()]).ShouldBe(InferredType.Uuid);
        TypeInference.Infer(["01234567-89ab-cdef-0123-456789abcdef"]).ShouldBe(InferredType.Uuid); // leading zero, still a UUID
        TypeInference.Infer(["0123x"]).ShouldBe(InferredType.Text);
        TypeInference.Infer(["{\"a\":1}", "[1]"]).ShouldBe(InferredType.Json);
        TypeInference.Infer(["1", "x"]).ShouldBe(InferredType.Text);
        TypeInference.Infer(["1.5", "1"]).ShouldBe(InferredType.Decimal);
        TypeInference.Infer(["2026-01-02 10:00:00", "2026-01-02"]).ShouldBe(InferredType.Timestamp);
        TypeInference.Infer(["2026-01-02", "true"]).ShouldBe(InferredType.Text);
        TypeInference.Infer(["true", "1"]).ShouldBe(InferredType.Text);
        TypeInference.Infer(["", "1"]).ShouldBe(InferredType.Text);
        TypeInference.Infer([null, null]).ShouldBe(InferredType.Text);
        TypeInference.Infer([(object?)true, true]).ShouldBe(InferredType.Boolean);
        TypeInference.Infer([(object?)(short)1, (byte)2, 3]).ShouldBe(InferredType.Integer);
        TypeInference.Infer([(object?)3m, 1.5f]).ShouldBe(InferredType.Decimal);
        TypeInference.Infer([(object?)1, 2L]).ShouldBe(InferredType.BigInt);
        TypeInference.Infer([(object?)2L, 1.5]).ShouldBe(InferredType.Decimal);
        TypeInference.Infer([(object?)new DateTime(2026, 1, 1), new DateTime(2026, 1, 1, 5, 0, 0)]).ShouldBe(InferredType.Timestamp);
        TypeInference.Infer([(object?)new object()]).ShouldBe(InferredType.Text);
        TypeInference.Infer([(object?)"x", "y"]).ShouldBe(InferredType.Text);
        Should.Throw<ArgumentNullException>(() => TypeInference.Infer((IEnumerable<object?>)null!));

        var data = TabularReaders.ReadCsv("id,name,price,seen\n1,Ann,9.5,2026-01-02\n");
        var types = TypeInference.Infer(data);
        types.ShouldBe([InferredType.Integer, InferredType.Text, InferredType.Decimal, InferredType.Date]);
        var sql = TypeInference.CreateTable(new Sdk.Editing.TableRef("public", "Imported"), data.Columns, [.. types.Select(TypeInference.PostgresName)], PostgresDialect.Instance);
        sql.ShouldBe("CREATE TABLE public.\"Imported\" (\n    id integer,\n    name text,\n    price numeric,\n    seen date\n)");
        Enum.GetValues<InferredType>().Select(TypeInference.PostgresName).ShouldBe(["boolean", "integer", "bigint", "numeric", "date", "timestamp", "uuid", "jsonb", "text"]);
        Should.Throw<ArgumentNullException>(() => TypeInference.Infer((TabularData)null!));
        Should.Throw<ArgumentNullException>(() => TypeInference.CreateTable(null!, [], [], PostgresDialect.Instance));
        Should.Throw<ArgumentNullException>(() => TypeInference.CreateTable(new("a", "b"), null!, [], PostgresDialect.Instance));
        Should.Throw<ArgumentNullException>(() => TypeInference.CreateTable(new("a", "b"), [], null!, PostgresDialect.Instance));
        Should.Throw<ArgumentNullException>(() => TypeInference.CreateTable(new("a", "b"), [], [], null!));
    }
}
