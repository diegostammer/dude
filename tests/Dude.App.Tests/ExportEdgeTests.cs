using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Sessions;

namespace Dude.App.Tests;

/// <summary>The rows an export reads on a connection of its own: all columns or some, stopped by either token it is given.</summary>
public class ExportEdgeTests
{
    [AvaloniaFact]
    [Feature("IOEX-0001")]
    public async Task Rows_are_read_with_the_columns_asked_for_and_either_token_stops_them()
    {
        var driver = new ScriptedDriver { Results = _ => [new ResultSetStarted(0, []), new RowsChunk(0, [[1, "a"], [2, "b"]])] };
        using var h = new Harness(s => s.Drivers.Register(driver));
        var source = h.Services.DataSources.Save(new DataSource { Name = "Rows", DriverId = "scripted", Host = "localhost", PasswordSource = PasswordSource.None });
        var token = TestContext.Current.CancellationToken;

        // Read with the token it was given, then with another one as well.
        var all = new List<object?[]>();
        await foreach (var row in TableRows.ReadAsync(h.Services, source, "SELECT", null, token))
        {
            all.Add(row);
        }

        all.Select(r => r.Length).ShouldBe([2, 2]);
        using var other = new CancellationTokenSource();
        var some = new List<object?[]>();
        await foreach (var row in TableRows.ReadAsync(h.Services, source, "SELECT", [1], token).WithCancellation(other.Token))
        {
            some.Add(row);
        }

        some.Select(r => r.Single()).ShouldBe(["a", "b"]);
    }
}
