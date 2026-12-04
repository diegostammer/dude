using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class BreadcrumbTests
{
    private static string[] Labels(string sql, int caret) => [.. Breadcrumbs.At(sql, caret, Dialects.Pg).Select(c => c.Label)];

    [Fact]
    [Feature("EDIT-0052")]
    public void The_path_names_the_verb_subqueries_ctes_and_clauses()
    {
        const string sql = "WITH recent AS (SELECT id FROM orders WHERE total > 1) SELECT * FROM recent r WHERE r.id IN (SELECT id FROM x) ORDER BY 1";
        Labels(sql, sql.IndexOf("total", StringComparison.Ordinal)).ShouldBe(["WITH", "recent", "WHERE"]);
        Labels(sql, sql.IndexOf("recent r", StringComparison.Ordinal)).ShouldBe(["WITH", "FROM"]);
        Labels(sql, sql.IndexOf("FROM x", StringComparison.Ordinal) + 5).ShouldBe(["WITH", "WHERE", "(SELECT …)", "FROM"]);
        Labels(sql, sql.Length).ShouldBe(["WITH", "ORDER BY"]);
        Labels("update t set a = (1 + 2)", 20).ShouldBe(["UPDATE", "SET", "( … )"]);
        Labels("select a from t group by a", 26).ShouldBe(["SELECT", "GROUP BY"]);
        Labels("vacuum t", 8).ShouldBeEmpty();
        Labels("(select 1 from t)", 16).ShouldBe(["(SELECT …)", "FROM"]);
        Labels("with \"Q\" as (select 1) select 2", 16).ShouldBe(["WITH", "\"Q\"", "SELECT"]);
        Labels("select cast(1 as (int))", 19).ShouldBe(["SELECT", "( … )", "( … )"]);
        Labels("  ", 1).ShouldBeEmpty();
        Labels("select (", 8).ShouldBe(["SELECT", "( … )"]);
        Labels("select 1) from t", 16).ShouldBe(["SELECT", "FROM"]);
        Breadcrumbs.At("select a from t", 15, Dialects.Pg)[1].Offset.ShouldBe(9);
        Should.Throw<ArgumentNullException>(() => Breadcrumbs.At(null!, 0, Dialects.Pg));
    }
}
