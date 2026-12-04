using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class InsertValuesTests
{
    [Fact]
    [Feature("EDIT-0031")]
    public void Insert_values_are_read_as_a_table_and_written_back()
    {
        const string sql = "INSERT INTO sales.orders (id, \"Note\", total) VALUES (1, 'a, b', f(1, 2)), (2, NULL, 3.5) RETURNING id;";
        var parts = InsertValues.Parse(sql, Dialects.Pg)!;
        parts.Columns.ShouldBe(["id", "Note", "total"]);
        parts.Rows.Select(r => string.Join("|", r)).ShouldBe(["1|'a, b'|f(1, 2)", "2|NULL|3.5"]);
        parts.Write([["1", "'x'", "10"], ["3", "", "4"]]).ShouldBe("INSERT INTO sales.orders (id, \"Note\", total) VALUES\n    (1, 'x', 10),\n    (3, NULL, 4) RETURNING id;");

        // Without a column list, the columns are numbered.
        InsertValues.Parse("insert into t values (1, 2)", Dialects.Pg)!.Columns.ShouldBe(["column1", "column2"]);
        InsertValues.Parse("select 1", Dialects.Pg).ShouldBeNull();
        InsertValues.Parse("", Dialects.Pg).ShouldBeNull();
        InsertValues.Parse("insert into t select 1", Dialects.Pg).ShouldBeNull();
        InsertValues.Parse("insert into t values (1", Dialects.Pg).ShouldBeNull();
        InsertValues.Parse("insert into t values", Dialects.Pg).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => InsertValues.Parse(null!, Dialects.Pg));
        Should.Throw<ArgumentNullException>(() => parts.Write(null!));
    }
}
