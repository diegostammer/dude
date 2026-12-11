using System.IO.Compression;
using System.Text;
using Dude.Tools.SqlServer;
using Microsoft.Data.SqlClient;

namespace Dude.Tools.Tests;

/// <summary>tSQLt on a live server: the release downloaded from tsqlt.org, installed into a database, its tests run and their results read, then removed.</summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class TSqltTests(SqlServerTestServer server)
{
    private static readonly Lazy<Task<byte[]>> Release = new(DownloadAsync);

    private static async Task<byte[]> DownloadAsync()
    {
        using var http = new HttpClient();
        return await http.GetByteArrayAsync(TSqlt.DownloadUri);
    }

    /// <summary>Runs batches in order on one session, as the app does.</summary>
    private async Task RunAsync(IEnumerable<string> batches, string database)
    {
        await using var connection = new SqlConnection(server.ConnectionString(database));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        foreach (var batch in batches)
        {
            await using var command = new SqlCommand(batch, connection) { CommandTimeout = 300 };
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    [Feature("DBUG-0011")]
    public async Task tSQLt_is_installed_its_tests_run_and_it_is_removed()
    {
        var db = await server.NewDatabaseAsync("tsqlt", "CREATE TABLE dbo.price (id int PRIMARY KEY, amount decimal(9, 2))");
        try
        {
            (await server.ScalarAsync(TSqlt.VersionQuery, db)).ShouldBeNull();
            var package = TSqltPackage.Read(new MemoryStream(await Release.Value));
            await RunAsync(TSqlt.Install(package, db), "master");
            ((string)(await server.ScalarAsync(TSqlt.VersionQuery, db))!).ShouldStartWith("1.");

            // A class with a test that passes, one that fails and one that errs.
            await server.ExecuteAsync(TSqlt.NewTestClass("pricing"), db);
            await server.ExecuteAsync("""
                CREATE PROCEDURE pricing.[test the table starts empty] AS
                BEGIN
                  EXEC tSQLt.FakeTable @TableName = N'dbo.price';
                  DECLARE @n int = (SELECT COUNT(*) FROM dbo.price);
                  EXEC tSQLt.AssertEquals @Expected = 0, @Actual = @n;
                END
                GO
                CREATE PROCEDURE pricing.[test two is three] AS EXEC tSQLt.AssertEquals @Expected = 2, @Actual = 3;
                GO
                CREATE PROCEDURE pricing.[test divides by zero] AS SELECT 1 / 0;
                """, db);
            await server.ExecuteAsync(TSqlt.NewTestClass("other"), db);
            await server.ExecuteAsync(TSqlt.NewTest("other", "pending"), db);
            (await server.RowsAsync(TSqlt.ClassesQuery, db)).Select(r => (string)r[0]!).ShouldBe(["other", "pricing"]);
            (await server.RowsAsync(TSqlt.TestsQuery, db)).Select(TSqlt.Test).ShouldBe([
                new TSqltTest("other", "test pending"),
                new TSqltTest("pricing", "test divides by zero"),
                new TSqltTest("pricing", "test the table starts empty"),
                new TSqltTest("pricing", "test two is three"),
            ]);
            ((string)(await server.ScalarAsync(TSqlt.DefinitionQuery(new TSqltTest("pricing", "test two is three")), db))!).ShouldContain("@Actual = 3");

            // Every test; failures and errors are results, not errors of the run.
            await server.ExecuteAsync(TSqlt.Run(null, null), db);
            var results = (await server.RowsAsync(TSqlt.ResultsQuery, db)).Select(TSqlt.Result).ToList();
            results.Select(r => (r.Test, r.Result, r.Passed)).ShouldBe([
                ("test pending", "Failure", false),
                ("test divides by zero", "Error", false),
                ("test the table starts empty", "Success", true),
                ("test two is three", "Failure", false),
            ], ignoreOrder: true);
            results.Single(r => r.Test == "test two is three").Message.ShouldContain("Expected: <2> but was: <3>");
            results.Single(r => r.Test == "test pending").Message.ShouldContain("Not written yet");
            results.ShouldAllBe(r => r.DurationMs >= 0);

            // A class, then one test.
            await server.ExecuteAsync(TSqlt.Run("pricing", null), db);
            (await server.RowsAsync(TSqlt.ResultsQuery, db)).Count.ShouldBe(3);
            await server.ExecuteAsync(TSqlt.Run("pricing", "test the table starts empty"), db);
            (await server.RowsAsync(TSqlt.ResultsQuery, db)).Select(TSqlt.Result).ShouldHaveSingleItem().Passed.ShouldBeTrue();

            // A test that does not exist has no result; an error that is not a test's is an error of the run.
            await server.ExecuteAsync(TSqlt.Run("pricing", "test nothing"), db);
            (await server.RowsAsync(TSqlt.ResultsQuery, db)).ShouldBeEmpty();
            await Should.ThrowAsync<SqlException>(() => server.ExecuteAsync(TSqlt.Run("pricing", null).Replace("tSQLt.Run ", "tSQLt.NoSuchRun ", StringComparison.Ordinal), db));

            await server.ExecuteAsync(TSqlt.Uninstall, db);
            (await server.ScalarAsync(TSqlt.VersionQuery, db)).ShouldBeNull();
        }
        finally
        {
            await server.DropDatabaseAsync(db);
        }
    }

    private static MemoryStream Zip(params (string Name, string Text)[] entries)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(true));
                writer.Write(text);
            }
        }

        stream.Position = 0;
        return stream;
    }

    [Fact]
    public void Odd_input()
    {
        TSqltPackage.Read(Zip(("tSQLt/PrepareServer.sql", "SELECT 1"), ("tSQLt\\tSQLt.class.sql", "SELECT 2"))).ShouldBe(new TSqltPackage("SELECT 1", "SELECT 2"));
        Should.Throw<InvalidDataException>(() => TSqltPackage.Read(Zip(("PrepareServer.sql", "SELECT 1")))).Message.ShouldContain("tSQLt.class.sql");

        TSqlt.Batches("SELECT 1\nGO\n  go  \r\nSELECT 2\r\nGO\nSELECT 'GO'\nGO").ShouldBe(["SELECT 1\n", "SELECT 2\r\n", "SELECT 'GO'\n"]);
        TSqlt.Install(new TSqltPackage("A\nGO\nB", "C"), "my db").ShouldBe(["USE master", "A\n", "B", "USE [my db]", "C"]);
        TSqlt.Run("my class", "test it's").ShouldContain("@TestName = N'[my class].[test it''s]'");
        TSqlt.NewTest("c", "test x").ShouldStartWith("CREATE PROCEDURE [c].[test x]");
        TSqlt.NewTest("c", "x").ShouldStartWith("CREATE PROCEDURE [c].[test x]");
        TSqlt.Result(["c", "t", null, null, null]).ShouldBe(new TSqltResult("c", "t", string.Empty, string.Empty, null));
        Should.Throw<ArgumentNullException>(() => TSqlt.Batches(null!));
        Should.Throw<ArgumentNullException>(() => TSqlt.Install(null!, "db"));
        Should.Throw<ArgumentNullException>(() => TSqlt.Test(null!));
        Should.Throw<ArgumentNullException>(() => TSqlt.Result(null!));
        Should.Throw<ArgumentNullException>(() => TSqlt.NewTest("c", null!));
        Should.Throw<ArgumentNullException>(() => TSqlt.DefinitionQuery(null!));
    }
}
