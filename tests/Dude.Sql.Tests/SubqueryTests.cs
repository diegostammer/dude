using Dude.Sql.Scripts;

namespace Dude.Sql.Tests;

public class SubqueryTests
{
    private static List<string> At(string textWithCaret)
    {
        var caret = textWithCaret.IndexOf('|', StringComparison.Ordinal);
        var text = textWithCaret.Remove(caret, 1);
        return [.. Subqueries.At(text, caret, MySqlDialects.Any).Select(s => text.Substring(s.Start, s.Length))];
    }

    [Fact]
    [Feature("EXEC-0013")]
    public void Subqueries_around_the_caret_are_found_innermost_first()
    {
        At("SELECT * FROM orders WHERE total > (SELECT AVG(total) FROM (SELECT total FR|OM orders) o)")
            .ShouldBe(["SELECT total FROM orders", "SELECT AVG(total) FROM (SELECT total FROM orders) o"]);
        At("SELECT * FROM orders WHERE id IN (SELECT id |FROM t) AND x IN (SELECT 2)").ShouldBe(["SELECT id FROM t"]);
        At("SELECT (WITH a AS (SELECT 1) TABLE |a), (VALUES ROW(1))").ShouldBe(["WITH a AS (SELECT 1) TABLE a"]);
        At("SELECT COUNT(*|) FROM t WHERE (a = 1)").ShouldBeEmpty();
        At("SELECT 1 FROM t|").ShouldBeEmpty();
        At("|SELECT (SELECT 1)").ShouldBeEmpty();
        At("SELECT (SELECT 1)|").ShouldBeEmpty();
        At("SELECT ()|)").ShouldBeEmpty();
        At("SELECT (|SELECT 1)").ShouldBe(["SELECT 1"]);
        Should.Throw<ArgumentNullException>(() => Subqueries.At(null!, 0, MySqlDialects.Any));
        Should.Throw<ArgumentNullException>(() => Subqueries.At("x", 0, null!));
    }
}
