using Dude.Sdk.Dialects;
using Dude.Sdk.Editing;
using Dude.Tools.Editing;

namespace Dude.Tools.Tests;

/// <summary>The data editor's SQL and criteria panes: the query shown, read back after editing, and built from criteria.</summary>
public class GridQueryTests
{
    private static readonly TSqlDialect D = TSqlDialect.Instance;
    private static readonly TableRef Words = new("dbo", "words");

    [Fact]
    [Feature("DATA-0080")]
    public void The_query_is_shown_and_read_back_after_editing()
    {
        GridQuery.Text(Words, new GridFilter("id > 1", "name DESC"), D).ShouldBe("SELECT * FROM dbo.words WHERE id > 1 ORDER BY name DESC");
        GridQuery.Text(Words, new GridFilter(string.Empty, string.Empty), D).ShouldBe("SELECT * FROM dbo.words");

        GridQuery.Parse("select * from [dbo].[words] where id in (select 1 order by 1) and name like 'a%' order by name desc, id;", Words, D)
            .ShouldBe(new GridFilter("id in (select 1 order by 1) and name like 'a%'", "name desc, id"));
        GridQuery.Parse("SELECT * FROM words", Words, D).ShouldBe(new GridFilter(string.Empty, string.Empty));
        GridQuery.Parse("SELECT * FROM words ORDER BY id", Words, D).ShouldBe(new GridFilter(string.Empty, "id"));
        GridQuery.Parse("SELECT * FROM words WHERE a = 1 ORDER", Words, D).ShouldBe(new GridFilter("a = 1 ORDER", string.Empty), "ORDER without BY belongs to the condition");

        // Statements the data editor cannot edit.
        GridQuery.Parse("SELECT id FROM dbo.words", Words, D).ShouldBeNull();
        GridQuery.Parse("UPDATE dbo.words SET id = 1", Words, D).ShouldBeNull();
        GridQuery.Parse("SELECT * WHERE 1 = 1", Words, D).ShouldBeNull();
        GridQuery.Parse("SELECT * FROM", Words, D).ShouldBeNull();
        GridQuery.Parse("SELECT * FROM dbo.other", Words, D).ShouldBeNull();
        GridQuery.Parse("SELECT * FROM sales.words", Words, D).ShouldBeNull();
        GridQuery.Parse("SELECT * FROM words", new TableRef(null, "words"), D).ShouldNotBeNull();
        GridQuery.Parse("SELECT * FROM dbo.words", new TableRef(null, "words"), D).ShouldBeNull();
        GridQuery.Parse("SELECT * FROM dbo.words w JOIN x ON 1 = 1", Words, D).ShouldBeNull();
        GridQuery.Parse("SELECT * FROM dbo.words WHERE ORDER BY id", Words, D).ShouldBeNull();
        GridQuery.Parse("SELECT * FROM dbo.words ORDER BY", Words, D).ShouldBeNull();
        GridQuery.Parse("SELECT * FROM dbo.words; SELECT 1", Words, D).ShouldBeNull();
        GridQuery.Parse("", Words, D).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => GridQuery.Parse(null!, Words, D));
        Should.Throw<ArgumentNullException>(() => GridQuery.Parse("", null!, D));
        Should.Throw<ArgumentNullException>(() => GridQuery.Text(Words, null!, D));
    }

    [Fact]
    [Feature("DATA-0080")]
    public void Criteria_build_the_filter()
    {
        GridQuery.FromCriteria(
            [
                new GridCriterion("id", "> 1", CriterionSort.Descending, 2),
                new GridCriterion("name", "apple"),
                new GridCriterion("note", "like 'r%'", CriterionSort.Ascending, 1),
                new GridCriterion("qty", "4"),
                new GridCriterion("code", "N'x'"),
                new GridCriterion("tag", "  "),
                new GridCriterion("kind", "is null"),
            ],
            D).ShouldBe(new GridFilter("(id > 1) AND name = 'apple' AND (note like 'r%') AND qty = 4 AND code = N'x' AND (kind is null)", "note, id DESC"));
        GridQuery.FromCriteria([], D).ShouldBe(new GridFilter(string.Empty, string.Empty));
        Should.Throw<ArgumentNullException>(() => GridQuery.FromCriteria(null!, D));
        Should.Throw<ArgumentNullException>(() => GridQuery.FromCriteria([], null!));
    }
}
