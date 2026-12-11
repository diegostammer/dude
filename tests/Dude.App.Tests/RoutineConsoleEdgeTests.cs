using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using Dude.Sdk.Routines;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Which routine a console statement calls: the one of the schema it names, else of the session's schema with as many
/// arguments, else the first of that name (also one in no schema); none, and the user is told.
/// </summary>
public class RoutineConsoleEdgeTests
{
    /// <summary>Calls routines whose input count is written in their comment.</summary>
    private sealed class Caller : IRoutineCaller
    {
        public IReadOnlyList<RoutineParameter> Parameters(DbObject routine) =>
            [.. Enumerable.Range(0, int.Parse(routine.Comment!, System.Globalization.CultureInfo.InvariantCulture)).Select(i => new RoutineParameter("p" + i, "int"))];

        public string CallSql(DbObject routine, IReadOnlyList<RoutineArgument> arguments) =>
            $"SELECT {routine.Ancestor(ObjectKind.Schema)?.Name ?? "-"}.{routine.Name}({arguments.Count})";
    }

    private static DbObject Routine(string name, int inputs) => new(ObjectKind.Function, name) { Comment = inputs.ToString(System.Globalization.CultureInfo.InvariantCulture) };

    [AvaloniaFact]
    [Feature("EXEC-0029")]
    public async Task A_console_call_finds_its_routine_by_schema_and_argument_count()
    {
        var driver = new CatalogDriver { RoutineCaller = new Caller() };
        driver.Catalog = () =>
        {
            var database = new DbObject(ObjectKind.Database, "shop");
            var other = database.Add(new DbObject(ObjectKind.Schema, "other"));
            other.Add(Routine("f", 0));
            var shop = database.Add(new DbObject(ObjectKind.Schema, "shop"));
            shop.Add(Routine("f", 1));
            database.Add(Routine("g", 0));
            return database;
        };
        using var h = new Harness(s => s.Drivers.Register(driver));
        var source = h.Services.DataSources.Save(new DataSource { Name = "Cat", DriverId = "catalog", Host = "localhost", PasswordSource = PasswordSource.None });
        var vm = h.ViewModel;

        async Task<string> Call(string sql)
        {
            var console = vm.OpenConsole(source, sql);
            console.CurrentStatement = new Sql.Scripts.ScriptStatement(sql, 0, sql.Length);
            vm.Factory.Show(console);
            var running = vm.RunRoutineFromConsoleAsync();
            await Until(() => vm.RoutineCall.IsOpen || running.IsCompleted, "the arguments or the call");
            var asked = vm.RoutineCall.IsOpen ? vm.RoutineCall.Arguments : null;
            if (vm.RoutineCall.IsOpen)
            {
                vm.RoutineCall.Cancel();
            }

            await running;
            return asked is null ? console.Text : $"{asked.Routine.Parent?.Name ?? "-"}.{asked.Routine.Name}";
        }

        // In the session's schema with as many arguments; in the schema named; in no schema; none with as many arguments.
        (await Call("SELECT f(1)")).ShouldBe("shop.f");
        (await Call("SELECT other.f()")).ShouldStartWith("SELECT other.f(0)");
        (await Call("SELECT g()")).ShouldStartWith("SELECT -.g(0)");
        (await Call("SELECT f(1, 2)")).ShouldStartWith("SELECT other.f(0)");
        (await Call("SELECT nothing()")).ShouldBe("SELECT nothing()");
        h.Services.Notifications.History.ShouldContain(n => n.Message == T("Routine.NotFound").Replace("{0}", "nothing", StringComparison.Ordinal));
    }
}
