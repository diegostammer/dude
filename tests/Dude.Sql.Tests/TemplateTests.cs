using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class TemplateTests
{
    private static readonly TemplateContext Context = new(new DateTimeOffset(2026, 12, 4, 9, 30, 0, TimeSpan.Zero), "ann", "sales");

    [Fact]
    [Feature("EDIT-0090", "EDIT-0132")]
    public void Bodies_parse_into_text_fields_and_variables()
    {
        SqlTemplates.Parse("SELECT $col$ FROM $t$ WHERE $col$ > 1$END$; -- $USER$ $DATE$ $TIME$ $SCHEMA$ $$x $SELECTION$", Context).ShouldBe(
        [
            new(TemplatePartKind.Text, "SELECT "),
            new(TemplatePartKind.Field, "col"),
            new(TemplatePartKind.Text, " FROM "),
            new(TemplatePartKind.Field, "t"),
            new(TemplatePartKind.Text, " WHERE "),
            new(TemplatePartKind.Field, "col"),
            new(TemplatePartKind.Text, " > 1"),
            new(TemplatePartKind.End, string.Empty),
            new(TemplatePartKind.Text, "; -- ann 2026-12-04 09:30 sales $x "),
            new(TemplatePartKind.Selection, string.Empty),
        ]);
        SqlTemplates.Parse("cost $5", Context).ShouldBe([new(TemplatePartKind.Text, "cost $5")]);
        SqlTemplates.Parse("$SCHEMA$", Context with { Schema = null }).Single().Text.ShouldBe("public");
        var parts = SqlTemplates.Parse("WITH $n$ AS ($SELECTION$)$END$", Context);
        SqlTemplates.Preview(parts, "SELECT 1").ShouldBe("WITH n AS (SELECT 1)");
        SqlTemplates.Preview(parts).ShouldBe("WITH n AS ()");
    }

    [Fact]
    [Feature("EDIT-0132", "EDIT-0159")]
    public void User_templates_replace_built_ins_follow_the_dialect_and_round_trip_as_json()
    {
        var mine = new SqlTemplate("sel", "mine", "SELECT 1") { Dialect = "postgresql" };
        var other = new SqlTemplate("x", "other dialect", "X") { Dialect = "mysql" };
        var all = SqlTemplates.All([mine, other], "postgresql");
        all[0].ShouldBe(mine);
        all.Count(t => t.Name == "sel").ShouldBe(1);
        all.ShouldContain(t => t.Name == "do");
        all.ShouldNotContain(other);
        SqlTemplates.All([], "mysql").ShouldNotContain(t => t.Name == "do");
        Should.Throw<ArgumentNullException>(() => SqlTemplates.All(null!, "x"));

        SqlTemplates.AtCaret("SELECT 1;\nsel", 13, all)!.Value.ShouldBe((mine, 10));
        SqlTemplates.AtCaret("sel ", 4, all).ShouldBeNull();
        SqlTemplates.AtCaret("selx", 2, all).ShouldBeNull();
        SqlTemplates.AtCaret("nothing", 7, all).ShouldBeNull();

        var json = SqlTemplates.Export([mine]);
        json.ShouldContain("\"dialect\": \"postgresql\"");
        SqlTemplates.Import(json).ShouldBe([mine]);
        SqlTemplates.Import("[{\"name\": \" \", \"description\": \"\", \"body\": \"x\"}, {\"name\": \"a\", \"description\": \"d\"}]").ShouldBeEmpty();
        SqlTemplates.Import("null").ShouldBeEmpty();
        new SqlTemplate("a", "b", "c").AppliesTo("anything").ShouldBeTrue();
    }
}
