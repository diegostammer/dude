using System.Text;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;
using Dude.Tools.Export;
using Dude.Tools.Import;

namespace Dude.Integration.Tests;

[Collection(NetworkCollection.Name)]
public class DataTransferTests(NetworkFixture net)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<IDbSession> OpenAsync() => PostgresDriver.Instance.OpenAsync(new ConnectionSettings
    {
        DriverId = "postgresql",
        Host = net.Db.Hostname,
        Port = net.Db.GetMappedPublicPort(5432),
        Database = "shop",
        User = "dude",
        Password = NetworkFixture.DbPassword,
        Tls = new TlsSettings { Mode = TlsMode.Disable },
    }, Ct);

    private static async Task<List<object?[]>> RowsAsync(IDbSession session, string sql)
    {
        var rows = new List<object?[]>();
        await foreach (var e in session.ExecuteAsync(sql, null, Ct))
        {
            if (e is RowsChunk chunk)
            {
                rows.AddRange(chunk.Rows);
            }
        }

        return rows;
    }

    [Fact]
    [Feature("IOEX-0006", "IOEX-0014", "IOEX-0044", "IOEX-0075", "EXEC-0080")]
    public async Task Imports_csv_into_typed_columns_and_exports_the_result()
    {
        await using var session = await OpenAsync();
        const string csv = "sku;title;price;stock;added\nA-1;\"Lamp; desk\";19.90;5;2026-11-01\nB-2;Chair;bad;3;2026-11-02\nC-3;Table;120;;2026-11-03\n";
        var data = TabularReaders.ReadCsv(csv);
        var types = TypeInference.Infer(data);
        types.ShouldBe([InferredType.Text, InferredType.Text, InferredType.Text, InferredType.Integer, InferredType.Date], "price has a bad value, so it reads as text");
        var table = new TableRef("public", "imported_items");
        var create = TypeInference.CreateTable(table, data.Columns, ["text PRIMARY KEY", "text", "numeric", "integer", "date"], PostgresDialect.Instance);
        await RowsAsync(session, "DROP TABLE IF EXISTS imported_items");
        var plan = new ImportPlan
        {
            Target = table,
            CreateTableSql = create,
            StopOnError = false,
            BatchSize = 2,
            Columns = [.. data.Columns.Select(c => new ColumnMapping(c, c))],
        };
        var result = await ImportRunner.RunAsync(session, PostgresDialect.Instance, data, plan, cancellationToken: Ct);
        (result.Imported, result.Failed).ShouldBe((2L, 1L));
        result.Errors.Single().Row.ShouldBe(2);
        result.Errors.Single().Message.ShouldContain("numeric");

        var rows = await RowsAsync(session, "SELECT sku, title, price, stock, added FROM imported_items ORDER BY sku");
        rows[0].ShouldBe(["A-1", "Lamp; desk", 19.90m, 5, new DateOnly(2026, 11, 1)]);
        rows[1][3].ShouldBeNull();

        var update = TabularReaders.ReadCsv("sku,price\nA-1,25\nD-4,7\n");
        var upsert = await ImportRunner.RunAsync(session, PostgresDialect.Instance, update, new ImportPlan
        {
            Target = table,
            Mode = ImportMode.Upsert,
            KeyColumns = ["sku"],
            Columns = [new("sku", "sku"), new("price", "price")],
        }.WithoutTriggers(PostgresDialect.Instance), cancellationToken: Ct);
        upsert.Imported.ShouldBe(2);
        (await RowsAsync(session, "SELECT price FROM imported_items WHERE sku = 'A-1'"))[0][0].ShouldBe(25m);
        (await RowsAsync(session, "SELECT count(*) FROM imported_items"))[0][0].ShouldBe(3L);

        IReadOnlyList<ColumnInfo> columns = [];
        var exported = new List<object?[]>();
        await foreach (var e in session.ExecuteAsync("SELECT sku, price, added FROM imported_items ORDER BY sku", null, Ct))
        {
            switch (e)
            {
                case ResultSetStarted started:
                    columns = started.Columns;
                    break;
                case RowsChunk chunk:
                    exported.AddRange(chunk.Rows);
                    break;
            }
        }

        (await RowExporter.ToTextAsync(columns, exported, new ExportOptions())).ShouldBe("sku,price,added\nA-1,25,2026-11-01\nC-3,120,2026-11-03\nD-4,7,\n");
        using var xlsx = new MemoryStream();
        await RowExporter.WriteAsync(xlsx, columns, exported.ToAsyncEnumerable(), new ExportOptions { Format = ExportFormat.Xlsx }, null, Ct);
        xlsx.Position = 0;
        TabularReaders.ReadXlsx(xlsx).Rows[0].ShouldBe(["A-1", 25L, new DateTime(2026, 11, 1)]);
        Encoding.UTF8.GetString(xlsx.ToArray()[..2]).ShouldBe("PK");
    }
}
