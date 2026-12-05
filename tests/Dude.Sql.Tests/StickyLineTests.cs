using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class StickyLineTests
{
    [Fact]
    [Feature("EDIT-0057")]
    public void Headers_are_the_less_indented_lines_above_within_the_statement()
    {
        string[] lines =
        [
            "select 1;",
            "do $$",
            "begin",
            "    if x then",
            "        perform 1;",
            "",
            "        perform 2;",
            "    end if;",
            "end $$;",
        ];
        StickyLines.Headers(lines, 6, 1).ShouldBe([1, 2, 3]);
        StickyLines.Headers(lines, 5, 1).ShouldBe([1, 2, 3]);
        StickyLines.Headers(lines, 4, 1, max: 1).ShouldBe([3]);
        StickyLines.Headers(lines, 1, 1).ShouldBeEmpty();
        StickyLines.Headers(lines, 9, 1).ShouldBeEmpty();
        StickyLines.Headers(["a", "", ""], 1, 0).ShouldBe([0]);
        Should.Throw<ArgumentNullException>(() => StickyLines.Headers(null!, 0, 0));
    }
}
