using Avalonia.Headless.XUnit;

namespace Dude.App.Tests;

/// <summary>The "contains" filter on SQL Server, the server filtering a table larger than one fetch.</summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class TableContainsFilterSqlServerUiTests(SqlServerUi ms)
{
    [AvaloniaFact]
    [Feature("GRID-0024")]
    public async Task Contains_finds_rows_past_the_first_fetch_with_any_characters_and_long_values_on_sql_server()
    {
        var db = await ms.NewDatabaseAsync("contains", $"""
            CREATE TABLE dbo.words (id int PRIMARY KEY, word nvarchar(max) NULL);
            {TableContainsFilter.Fill("dbo.words", n => $"N'w' + CAST({n} AS nvarchar(10))", "REPLICATE(CAST(N'x' AS nvarchar(max)), 4500) + N'needle'", $"N'{TableContainsFilter.NonLatin}'")}
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await TableContainsFilter.WalkAsync(h, u, "dbo");
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
