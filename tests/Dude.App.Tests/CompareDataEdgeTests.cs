using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Editing;

namespace Dude.App.Tests;

/// <summary>
/// Comparing the data of two tables at the edges: a server that does not answer, a comparison asked for while one
/// runs, and keys typed, read from a table named without its schema, or from a table the server does not have.
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class CompareDataEdgeTests(PostgresUi pg)
{
    [AvaloniaFact]
    [Feature("GRID-0075")]
    public async Task Columns_are_mapped_with_the_key_typed_or_found_and_failures_are_reported()
    {
        using var h = new Harness();

        // A server that does not answer: the mapping says why; a second comparison waits for the first.
        var gone = h.Services.DataSources.Save(new DataSource { Name = "Gone", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });
        var lost = new CompareDataViewModel(h.Services, gone, new TableRef("s", "a"), new TableRef("s", "b"));
        await lost.MapColumnsCommand.ExecuteAsync(null);
        lost.SummaryIsError.ShouldBeTrue();
        var first = lost.CompareAsync();
        await lost.CompareAsync(); // busy: nothing more
        await first;

        var schema = $"cmp_{Guid.NewGuid():N}"[..12];
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.a (id int PRIMARY KEY, v text); CREATE TABLE {schema}.b (id int PRIMARY KEY, v text);");
        try
        {
            var source = pg.Add(h);

            // The key read from the first table's primary key; typed; none for a table named without its schema.
            var compare = new CompareDataViewModel(h.Services, source, new TableRef(schema, "a"), new TableRef(schema, "b"));
            await compare.MapColumnsCommand.ExecuteAsync(null);
            compare.SummaryIsError.ShouldBeFalse(compare.Summary);
            compare.Mappings.Single(m => m.Left == "id").IsKey.ShouldBeTrue();
            compare.KeyColumns = "v";
            await compare.MapColumnsCommand.ExecuteAsync(null);
            compare.Mappings.Single(m => m.Left == "v").IsKey.ShouldBeTrue();
            compare.KeyColumns = string.Empty;
            compare.Left = "pg_class";
            await compare.MapColumnsCommand.ExecuteAsync(null);
            compare.Mappings.ShouldNotContain(m => m.IsKey);
            compare.Left = $"{schema}.no_such_table";
            await compare.MapColumnsCommand.ExecuteAsync(null);
            compare.Mappings.ShouldNotContain(m => m.IsKey);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }
}
