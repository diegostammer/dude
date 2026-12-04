using Dude.Tools.Debugging;

namespace Dude.Tools.Tests;

public class RoutineCallTests
{
    [Fact]
    [Feature("DBUG-0012")]
    public void Finds_the_routine_and_its_literal_arguments_in_a_statement()
    {
        RoutineCall.Parse("SELECT sales.add_up(3);").ShouldBe(new RoutineCall("sales", "add_up", ["3"]), new RoutineCallComparer());
        var call = RoutineCall.Parse("select * from \"Sales\".\"Add\"('it''s', NULL, '7'::numeric(10,2), f(1, 2)) as r").ShouldNotBeNull();
        (call.Schema, call.Name).ShouldBe(("Sales", "Add"));
        call.Arguments.ShouldBe(["it's", null, "7", "f(1, 2)"]);
        var procedure = RoutineCall.Parse("  CALL Tidy()").ShouldNotBeNull();
        (procedure.Schema, procedure.Name, procedure.Arguments.Count).ShouldBe(((string?)null, "tidy", 0));
        RoutineCall.Parse("UPDATE t SET a = 1").ShouldBeNull();
        RoutineCall.Parse("SELECT 1").ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => RoutineCall.Parse(null!));
    }

    private sealed class RoutineCallComparer : IEqualityComparer<RoutineCall>
    {
        public bool Equals(RoutineCall? x, RoutineCall? y) => x!.Schema == y!.Schema && x.Name == y.Name && x.Arguments.SequenceEqual(y.Arguments);

        public int GetHashCode(RoutineCall obj) => obj.Name.GetHashCode(StringComparison.Ordinal);
    }
}
