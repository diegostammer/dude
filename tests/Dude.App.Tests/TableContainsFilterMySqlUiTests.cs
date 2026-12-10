using Avalonia.Headless.XUnit;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class TableContainsFilterMySqlUiTests(MySqlServerUi my) : TableContainsFilterMySqlUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class TableContainsFilterMariaDbUiTests(MySqlServerUi my) : TableContainsFilterMySqlUiTestsBase(my, mariaDb: true);

/// <summary>The "contains" filter on MySQL and MariaDB, the server filtering a table larger than one fetch.</summary>
public abstract class TableContainsFilterMySqlUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    [AvaloniaFact]
    [Feature("GRID-0024")]
    public async Task Contains_finds_rows_past_the_first_fetch_with_any_characters_and_long_values_on_mysql()
    {
        var db = await My.NewDatabaseAsync("contains", $"""
            CREATE TABLE words (id INT PRIMARY KEY, word LONGTEXT CHARACTER SET utf8mb4);
            {TableContainsFilter.Fill("words", n => $"CONCAT('w', {n})", "CONCAT(REPEAT('x', 4500), 'needle')", $"'{TableContainsFilter.NonLatin}'")}
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await TableContainsFilter.WalkAsync(h, u, db);
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }
}
