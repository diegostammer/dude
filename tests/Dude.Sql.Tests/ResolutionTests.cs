using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class ResolutionTests
{
    [Fact]
    [Feature("EDIT-0029")]
    public void Set_search_path_changes_the_schema_of_later_statements()
    {
        const string sql = "select 1;\nset search_path to sales, public;\nselect * from orders;\nSET LOCAL search_path = \"Archive\";\nselect 2;\nset schema 'hr';\nselect 3;";
        Resolution.SchemaAt(sql, 5, Dialects.Pg).ShouldBeNull();
        Resolution.SchemaAt(sql, sql.IndexOf("orders", StringComparison.Ordinal), Dialects.Pg).ShouldBe("sales");
        Resolution.SchemaAt(sql, sql.IndexOf("select 2", StringComparison.Ordinal), Dialects.Pg).ShouldBe("Archive");
        Resolution.SchemaAt(sql, sql.Length, Dialects.Pg).ShouldBe("hr");
        Resolution.SchemaAt("set work_mem = '1MB'; set search_path; set x; select 1", 50, Dialects.Pg).ShouldBeNull();
        Resolution.SchemaAt("set session search_path to a; select 1", 40, Dialects.Pg).ShouldBe("a");
        Should.Throw<ArgumentNullException>(() => Resolution.SchemaAt(null!, 0, Dialects.Pg));
    }
}
