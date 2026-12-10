using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class HelpTopicTests
{
    private static IReadOnlyList<string> At(string textWithCaret)
    {
        var caret = textWithCaret.IndexOf('|', StringComparison.Ordinal);
        return HelpTopics.At(textWithCaret.Remove(caret, 1), caret, MySqlDialects.Any);
    }

    [Fact]
    [Feature("EDIT-0150")]
    public void The_word_at_the_caret_becomes_help_searches()
    {
        At("CRE|ATE TABLE t (a int)").ShouldBe(["CREATE TABLE", "CREATE"]);
        At("CREATE TAB|LE t (a int)").ShouldBe(["CREATE TABLE", "TABLE"]);
        At("SHOW FULL PROC|ESSLIST").ShouldBe(["FULL PROCESSLIST", "PROCESSLIST"]);
        At("SELECT conc|at(a, b) FROM t").ShouldBe(["CONCAT"]);
        At("SELECT my_func|(a) FROM t").ShouldBe(["MY_FUNC"]);
        At("SELECT a FROM t WHERE x = upp|er (b)").ShouldBe(["UPPER"], "a known function, even with a space");
        At("CREATE TABLE t (a varch|ar(3))").ShouldBe(["VARCHAR"]);
        At("SELECT a FROM ord|ers").ShouldBeEmpty("a table name");
        At("SELECT 'SEL|ECT'").ShouldBeEmpty("a string");
        At("SELECT 1 |").ShouldBeEmpty();
        At("SELECT 4|2").ShouldBeEmpty("a number");
        At("| SELECT").ShouldBeEmpty("before the first word");
        At("|").ShouldBeEmpty();
        At("SEL|ECT").ShouldBe(["SELECT"]);
        Should.Throw<ArgumentNullException>(() => HelpTopics.At(null!, 0, MySqlDialects.Any));
        Should.Throw<ArgumentNullException>(() => HelpTopics.At("x", 0, null!));
    }
}
