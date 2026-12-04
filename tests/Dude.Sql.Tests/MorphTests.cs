using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class MorphTests
{
    [Fact]
    [Feature("EDIT-0119")]
    public void Lines_or_values_become_quoted_delimited_lists()
    {
        Morph.Items("a\r\nb\n\n c ").ShouldBe(["a", "b", "c"]);
        Morph.Items("a, b;c\td").ShouldBe(["a", "b", "c", "d"]);
        Morph.Apply("O'Brien\nSmith", new MorphOptions()).ShouldBe("'O''Brien', 'Smith'");
        Morph.Apply("a,b", new MorphOptions { Quote = "\"", Parentheses = true }).ShouldBe("(\"a\", \"b\")");
        Morph.Apply("a,b", new MorphOptions { Quote = string.Empty, Prefix = "t.", Suffix = " ASC", OnePerLine = true }).ShouldBe("t.a ASC,\nt.b ASC");
        Should.Throw<ArgumentNullException>(() => Morph.Items(null!));
        Should.Throw<ArgumentNullException>(() => Morph.Apply("a", null!));
    }
}
