using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class TodoTests
{
    [Fact]
    [Feature("EDIT-0062")]
    public void Todo_and_fixme_comments_are_found_in_line_and_block_comments()
    {
        const string sql = "select 1; -- TODO: index this\n/* first line\n   fixme later */\nselect 'TODO in a string';\n-- NOTE: mine";
        var items = Todos.Find(sql, Dialects.Pg, ["TODO", "FIXME", " "]);
        items.Select(i => (i.Line, i.Text)).ShouldBe([(1, "TODO: index this"), (3, "fixme later")]);
        sql.Substring(items[1].Offset, 5).ShouldBe("fixme");
        Todos.Find(sql, Dialects.Pg, ["NOTE"]).Single().Text.ShouldBe("NOTE: mine");
        Todos.Find(sql, Dialects.Pg, []).ShouldBeEmpty();
        Todos.Find("-- todos and xTODO", Dialects.Pg, ["TODO"]).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => Todos.Find(null!, Dialects.Pg, []));
        Should.Throw<ArgumentNullException>(() => Todos.Find("x", Dialects.Pg, null!));
    }
}
