using Avalonia.Headless.XUnit;

namespace Dude.App.Tests;

/// <summary>The "contains" filter on PostgreSQL, the server filtering a table larger than one fetch.</summary>
[Collection(PostgresUiCollection.Name)]
public sealed class TableContainsFilterUiTests(PostgresUi pg) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => GridUserExtensions.DropTestSchemas(pg);

    [AvaloniaFact]
    [Feature("GRID-0024")]
    public async Task Contains_finds_rows_past_the_first_fetch_with_any_characters_and_long_values_on_postgresql()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h);
        await h.RunSql(source, $"""
            DROP SCHEMA IF EXISTS ed_contains CASCADE;
            CREATE SCHEMA ed_contains;
            CREATE TABLE ed_contains.words (id int PRIMARY KEY, word text);
            {TableContainsFilter.Fill("ed_contains.words", n => $"'w' || ({n})", "repeat('x', 4500) || 'needle'", $"'{TableContainsFilter.NonLatin}'")}
            """);
        await TableContainsFilter.WalkAsync(h, u, "ed_contains");
    }
}
