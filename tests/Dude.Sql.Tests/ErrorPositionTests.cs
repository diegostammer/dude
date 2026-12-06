using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class ErrorPositionTests
{
    private static string At(string statement, string message, int? position = null)
    {
        var (start, length) = ErrorPositions.Locate(statement, message, position);
        return statement.Substring(start, length);
    }

    [Fact]
    [Feature("CODE-0137")]
    public void Server_errors_point_at_the_offending_text()
    {
        const string Syntax = "You have an error in your SQL syntax; check the manual that corresponds to your MySQL server version for the right syntax to use near ";
        At("SELECT * FORM orders", Syntax + "'FORM orders' at line 1").ShouldBe("FORM");
        At("SELECT a,\n  b FORM orders\nWHERE x", Syntax + "'FORM orders\nWHERE x' at line 2").ShouldBe("FORM");
        At("SELECT 1 FROM t WHERE (a = 1", Syntax + "'' at line 1").ShouldBe("1");
        At("SELECT 1 FROM t WHERE (a = (", Syntax + "'' at line 1").ShouldBe("(");
        At("SELECT", Syntax + "'' at line 1").ShouldBe("SELECT");
        At("SELECT * FROM", Syntax + "'' at line 1").ShouldBe("FROM", "the last word, read back to its start");
        At("SELECT FORM, FORM\nx FORM y", Syntax + "'FORM y' at line 2").ShouldBe("FORM");
        At("SELECT x FORM y", Syntax + "'FORM y' at line 9").ShouldBe("FORM", "a line past the end: searched from the start");
        At("SELECT 1\nFROM nowhere", Syntax + "'gone' at line 1").ShouldBe("SELECT 1");
        At("SELECT 1 FROM nowhere", "Table 'shop.nowhere' doesn't exist").ShouldBe("SELECT 1 FROM nowhere");
        At("SELECT nope FROM t", "column \"nope\" does not exist", position: 8).ShouldBe("nope");
        At("SELECT (1", "syntax error", position: 8).ShouldBe("(");
        At("SELECT 1", "x", position: 99).ShouldBe("SELECT 1");
        At("SELECT 1", "x", position: 0).ShouldBe("SELECT 1");
        At("SELECT a_$@`\"'.9, 1", "x", position: 8).ShouldBe("a_$@`\"'.9", "letters, digits, _ $ @ ` \" ' and . make up a word");
        At("SELECT 1 FROM 9.'\"`@$_a", Syntax + "'' at line 1").ShouldBe("9.'\"`@$_a", "read back over every word character");
        foreach (var symbol in " !#%&()*+,-/:;<=>?[\\]^{|}~")
        {
            At($"a{symbol}b", "x", position: 1).ShouldBe("a", $"'{symbol}' ends a word");
        }
        ErrorPositions.Locate(string.Empty, "x", null).ShouldBe((0, 0));
        Should.Throw<ArgumentNullException>(() => ErrorPositions.Locate(null!, "x", null));
        Should.Throw<ArgumentNullException>(() => ErrorPositions.Locate("x", null!, null));
    }
}
