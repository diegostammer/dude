using Dude.Tools.SqlServer;
using Microsoft.Data.SqlClient;

namespace Dude.Tools.Tests;

/// <summary>The standard reports and custom report files on a live server: every section runs and finds what was done to show in it.</summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class ReportsTests(SqlServerTestServer server)
{
    /// <summary>A section's columns and rows (as text), as the app shows them.</summary>
    private async Task<(List<string> Columns, List<string[]> Rows)> RunAsync(string sql, string database = "master")
    {
        await using var connection = new SqlConnection(server.ConnectionString(database));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
        var rows = new List<string[]>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? string.Empty : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)!)]);
        }

        return (columns, rows);
    }

    private static StandardReport Report(string key) => SqlServerReports.Standard.Single(r => r.Key == key);

    private Task<(List<string> Columns, List<string[]> Rows)> SectionAsync(string report, string section, string? database = null)
    {
        var sql = Report(report).Sections.Single(s => s.Key == section).Sql;
        return RunAsync(database is null ? sql : SqlServerReports.InDatabase(database, sql));
    }

    private static string Cell((List<string> Columns, List<string[]> Rows) table, string[] row, string column) => row[table.Columns.IndexOf(column)];

    [Fact]
    [Feature("REPT-0044", "MONI-0110")]
    public async Task Every_standard_report_runs_and_shows_what_happened()
    {
        var db = await server.NewDatabaseAsync("rp", """
            CREATE TABLE dbo.orders (id int IDENTITY PRIMARY KEY, customer int NOT NULL, amount decimal(9, 2) NOT NULL, note nvarchar(200) NULL);
            CREATE INDEX ix_orders_amount ON dbo.orders (amount);
            INSERT dbo.orders (customer, amount) SELECT TOP (60000) ABS(CHECKSUM(NEWID())) % 500, ABS(CHECKSUM(NEWID())) % 1000 FROM sys.all_objects a CROSS JOIN sys.all_objects b;
            """);
        await using var holder = new SqlConnection(server.ConnectionString(db));
        try
        {
            // A query that wants an index (on a table big enough for one), a backup, and a transaction that holds a lock another session waits for.
            for (var i = 0; i < 5; i++)
            {
                await server.RowsAsync("SELECT id, amount FROM dbo.orders WHERE customer = 42 ORDER BY amount DESC", db);
            }

            await server.ExecuteAsync($"BACKUP DATABASE [{db}] TO DISK = N'/tmp/{db}.bak' WITH COPY_ONLY, INIT"); // in the server's container
            await holder.OpenAsync(TestContext.Current.CancellationToken);
            await using (var begin = new SqlCommand("BEGIN TRANSACTION; UPDATE dbo.orders SET note = N'held' WHERE id = 1;", holder))
            {
                await begin.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            var blocked = server.RowsAsync("SET LOCK_TIMEOUT 30000; SELECT note FROM dbo.orders WHERE id = 1", db);
            await Task.Delay(1500, TestContext.Current.CancellationToken);

            // Every section of every report runs: the server's in master, the database's in the database.
            foreach (var report in SqlServerReports.Standard)
            {
                foreach (var section in report.Sections)
                {
                    var (columns, _) = await RunAsync(report.Scope == ReportScope.Database ? SqlServerReports.InDatabase(db, section.Sql) : section.Sql);
                    columns.ShouldNotBeEmpty($"{report.Key}/{section.Key}");
                    columns.ShouldAllBe(c => c.Length > 0 && c == c.ToLowerInvariant(), $"{report.Key}/{section.Key}: columns are keys");
                }
            }

            var server1 = await SectionAsync("dashboard", "server");
            server1.Columns.ShouldBe(["version", "edition", "started", "cpus", "memory_mb"]);
            Cell(server1, server1.Rows.ShouldHaveSingleItem(), "version").ShouldStartWith($"{server.Major}.");
            var databases = await SectionAsync("dashboard", "databases");
            databases.Rows.ShouldContain(r => r[0] == db && r[1] == "ONLINE");
            (await SectionAsync("memory", "clerks")).Rows.ShouldNotBeEmpty();
            (await SectionAsync("logins", "logins")).Rows.ShouldContain(r => r[0] == "sa");

            var blocking = await SectionAsync("blocking", "blocking");
            Cell(blocking, blocking.Rows.ShouldHaveSingleItem(), "query").ShouldContain("[orders]");
            (await SectionAsync("performance", "blocking")).Rows.Count.ShouldBe(1);
            var transactions = await SectionAsync("transactions", "transactions", db);
            transactions.Rows.ShouldNotBeEmpty();
            (await SectionAsync("users", "sessions", db)).Rows.ShouldContain(r => r[0] == "sa");

            await using (var rollback = new SqlCommand("ROLLBACK", holder))
            {
                await rollback.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            (await blocked).ShouldHaveSingleItem()[0].ShouldBeNull();

            var top = await SectionAsync("top-cpu", "queries");
            top.Rows.ShouldContain(r => Cell(top, r, "query").Contains("orders") && Cell(top, r, "query").Contains("customer"));
            var io = await SectionAsync("top-io", "queries");
            io.Rows.ShouldContain(r => Cell(io, r, "query").Contains("orders") && Cell(io, r, "query").Contains("customer"));
            var missing = await SectionAsync("performance", "missing");
            missing.Rows.ShouldContain(r => Cell(missing, r, "table").Contains(db) && Cell(missing, r, "equality") == "[customer]");
            (await SectionAsync("performance", "waits")).Rows.ShouldNotBeEmpty();
            (await SectionAsync("performance", "io")).Rows.ShouldContain(r => r[0] == db);
            (await SectionAsync("performance", "cpu")).Columns.ShouldBe(["time", "sql_cpu", "other_cpu"]);
            var changes = await SectionAsync("schema-changes", "changes");
            for (var i = 0; i < 60 && !changes.Rows.Any(r => Cell(changes, r, "database") == db && Cell(changes, r, "object") == "orders"); i++)
            {
                await Task.Delay(1000, TestContext.Current.CancellationToken); // the server writes its default trace a little later
                changes = await SectionAsync("schema-changes", "changes");
            }

            changes.Rows.ShouldContain(r => Cell(changes, r, "database") == db && Cell(changes, r, "object") == "orders");

            (await SectionAsync("disk-usage", "files", db)).Rows.Select(r => r[1]).ShouldBe(["ROWS", "LOG"]);
            var tables = await SectionAsync("tables", "tables", db);
            var orders = tables.Rows.ShouldHaveSingleItem();
            (Cell(tables, orders, "table"), Cell(tables, orders, "rows")).ShouldBe(("orders", "60000"));
            var usage = await SectionAsync("index-usage", "indexes", db);
            usage.Rows.Select(r => Cell(usage, r, "index")).ShouldContain("ix_orders_amount");
            usage.Rows.ShouldContain(r => Cell(usage, r, "scans") != "0");
            (await SectionAsync("index-physical", "fragmentation", db)).Rows.Count.ShouldBe(2);
            var backups = await SectionAsync("backups", "backups", db);
            (Cell(backups, backups.Rows.ShouldHaveSingleItem(), "type"), backups.Rows[0][^1]).ShouldBe(("FULL", $"/tmp/{db}.bak"));
        }
        finally
        {
            await holder.DisposeAsync();
            await server.DropDatabaseAsync(db);
        }
    }

    private const string Rdl = """
        <?xml version="1.0" encoding="utf-8"?>
        <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
          <DataSources><DataSource Name="Server"><ConnectionProperties><DataProvider>SQL</DataProvider><ConnectString /></ConnectionProperties></DataSource></DataSources>
          <DataSets>
            <DataSet Name="Tables">
              <Query>
                <DataSourceName>Server</DataSourceName>
                <QueryParameters>
                  <QueryParameter Name="@ObjectName"><Value>=Parameters!ObjectName.Value</Value></QueryParameter>
                  <QueryParameter Name="MinRows"><Value>=Parameters!MinRows.Value</Value></QueryParameter>
                  <QueryParameter Name="@Big"><Value>=Parameters!Big.Value</Value></QueryParameter>
                  <QueryParameter Name="@Since"><Value>=Parameters!Since.Value</Value></QueryParameter>
                  <QueryParameter Name="@Fixed"><Value>orders</Value></QueryParameter>
                  <QueryParameter Name="@Other"><Value>=Globals!ReportName</Value></QueryParameter>
                </QueryParameters>
                <CommandText>SELECT t.name AS table_name, @Big AS big, @Fixed AS fixed, @Other AS other, DB_NAME() AS db
        FROM sys.tables t WHERE t.name = @ObjectName AND @MinRows >= 0 AND t.create_date &gt;= @Since</CommandText>
              </Query>
              <Fields><Field Name="table_name"><DataField>table_name</DataField></Field></Fields>
            </DataSet>
            <DataSet Name="Shared"><SharedDataSet><SharedDataSetReference>x</SharedDataSetReference></SharedDataSet></DataSet>
          </DataSets>
          <ReportParameters>
            <ReportParameter Name="ObjectName"><DataType>String</DataType><Prompt>Object</Prompt></ReportParameter>
            <ReportParameter Name="MinRows"><DataType>Integer</DataType><DefaultValue><Values><Value>0</Value></Values></DefaultValue><Prompt>Minimum rows</Prompt></ReportParameter>
            <ReportParameter Name="Big"><DataType>Boolean</DataType><DefaultValue><Values><Value>true</Value></Values></DefaultValue></ReportParameter>
            <ReportParameter Name="Since"><DataType>DateTime</DataType><DefaultValue><Values><Value>2000-01-01</Value></Values></DefaultValue></ReportParameter>
          </ReportParameters>
        </Report>
        """;

    [Fact]
    [Feature("REPT-0050")]
    public async Task A_custom_report_file_runs_its_datasets_with_its_parameters()
    {
        var report = RdlReport.Parse("Tables", Rdl);
        RdlReport.ContextParameters.ShouldBe(["ServerName", "DatabaseName", "ObjectName", "ObjectTypeName"]);
        report.Parameters.ShouldBe([
            new RdlParameter("ObjectName", "Object", "String", null),
            new RdlParameter("MinRows", "Minimum rows", "Integer", "0"),
            new RdlParameter("Big", "Big", "Boolean", "true"),
            new RdlParameter("Since", "Since", "DateTime", "2000-01-01"),
        ]);
        var dataSet = report.DataSets.ShouldHaveSingleItem(); // a shared dataset has no query here
        var db = await server.NewDatabaseAsync("rd", "CREATE TABLE dbo.orders (id int)");
        try
        {
            var values = report.Parameters.ToDictionary(p => p.Name, p => p.Default);
            values["ObjectName"] = "orders";
            var (columns, rows) = await RunAsync(SqlServerReports.InDatabase(db, report.Sql(dataSet, values)));
            columns.ShouldBe(["table_name", "big", "fixed", "other", "db"]);
            rows.ShouldHaveSingleItem().ShouldBe(["orders", "True", "orders", string.Empty, db]);

            values["MinRows"] = "-1";
            (await RunAsync(SqlServerReports.InDatabase(db, report.Sql(dataSet, values)))).Rows.ShouldBeEmpty();
        }
        finally
        {
            await server.DropDatabaseAsync(db);
        }
    }

    [Fact]
    public void Reports_are_written_as_HTML_and_CSV_and_odd_input_is_refused()
    {
        ReportTable[] tables =
        [
            new("Tables <1>", ["name", "rows"], [["a,b", "1"], ["say \"hi\"", "2"]]),
            new("Broken", [], [], "Invalid object name 'x'."),
        ];
        var html = SqlServerReports.Html("Report & co", "Server: ms", tables);
        html.ShouldStartWith("<!DOCTYPE html>");
        html.ShouldContain("<title>Report &amp; co</title>");
        html.ShouldContain("<h2>Tables &lt;1&gt;</h2>");
        html.ShouldContain("<tr><td>say &quot;hi&quot;</td><td>2</td></tr>");
        html.ShouldContain("<p class=\"error\">Invalid object name &#39;x&#39;.</p>");
        SqlServerReports.Csv(tables).ShouldBe("Tables <1>\nname,rows\n\"a,b\",1\n\"say \"\"hi\"\"\",2\n\nBroken\nInvalid object name 'x'.\n");
        Should.Throw<ArgumentNullException>(() => SqlServerReports.Html("t", "s", null!));
        Should.Throw<ArgumentNullException>(() => SqlServerReports.Csv(null!));

        Should.Throw<FormatException>(() => RdlReport.Parse("x", "<Html />"));
        var bare = RdlReport.Parse("x", """
            <Report><DataSets><DataSet Name="d"><Query><QueryParameters><QueryParameter Name="@n" /><QueryParameter Name="@i"><Value>=Parameters!I.Value</Value></QueryParameter>
            <QueryParameter Name="@f"><Value>=Parameters!F.Value</Value></QueryParameter><QueryParameter Name="@b"><Value>=Parameters!B.Value</Value></QueryParameter>
            <QueryParameter Name="@u"><Value>=Parameters!Unknown.Value</Value></QueryParameter></QueryParameters>
            <CommandText>SELECT 1</CommandText></Query></DataSet></DataSets>
            <ReportParameters><ReportParameter Name="I"><DataType>Integer</DataType></ReportParameter><ReportParameter Name="F"><DataType>Float</DataType></ReportParameter>
            <ReportParameter Name="B"><DataType>Boolean</DataType></ReportParameter></ReportParameters></Report>
            """);
        bare.Parameters[0].Prompt.ShouldBe("I");
        RdlReport.Parse("Untyped", """<Report><ReportParameters><ReportParameter Name="S" /></ReportParameters></Report>""").Parameters.ShouldHaveSingleItem().DataType.ShouldBe("String");
        var set = bare.DataSets.ShouldHaveSingleItem();
        bare.Sql(set, new Dictionary<string, string?> { ["I"] = "x", ["F"] = "1.5", ["B"] = "1" }).ShouldBe(
            "DECLARE @n nvarchar(4000) = N'';\nDECLARE @i bigint = NULL;\nDECLARE @f float = 1.5;\nDECLARE @b bit = 1;\nDECLARE @u nvarchar(4000) = NULL;\nSELECT 1");
        bare.Sql(set, new Dictionary<string, string?> { ["B"] = "no" }).ShouldContain("DECLARE @b bit = 0;");
        Should.Throw<ArgumentNullException>(() => bare.Sql(null!, new Dictionary<string, string?>()));
        Should.Throw<ArgumentNullException>(() => bare.Sql(set, null!));
    }
}
