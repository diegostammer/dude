using Dude.Sql.Editing;
using Dude.Sql.Formatting;

namespace Dude.Sql.Tests;

public class EditingTests
{
    [Fact]
    [Feature("EDIT-0076", "EDIT-0085", "EDIT-0061")]
    public void Finds_words_and_their_occurrences()
    {
        SqlEditing.WordAt("select order_id from t", 9).ShouldBe((7, 8));
        SqlEditing.WordAt("select order_id from t", 7).ShouldBe((7, 8));
        SqlEditing.WordAt("select order_id from t", 15).ShouldBe((7, 8));
        SqlEditing.WordAt("a + b", 2).ShouldBeNull();
        SqlEditing.WordAt("abc", 99).ShouldBe((0, 3));
        SqlEditing.WordAt("", -1).ShouldBeNull();

        SqlEditing.Occurrences("id, ID, ids, x.id, _id", "id").ShouldBe([0, 4, 15]);
        SqlEditing.Occurrences("a = 1 AND a = 1", "a = 1").ShouldBe([0, 10]);
        SqlEditing.Occurrences("abc", "").ShouldBeEmpty();
        SqlEditing.NextOccurrence("id id id", "id", 0, forward: true).ShouldBe(3);
        SqlEditing.NextOccurrence("id id id", "id", 6, forward: true).ShouldBe(0);
        SqlEditing.NextOccurrence("id id id", "id", 3, forward: false).ShouldBe(0);
        SqlEditing.NextOccurrence("id id id", "id", 0, forward: false).ShouldBe(6);
        SqlEditing.NextOccurrence("abc", "id", 0, forward: true).ShouldBeNull();
    }

    [Fact]
    [Feature("EDIT-0141")]
    public void Invisible_characters_are_found_and_removed()
    {
        const string text = "a\u00A0b\u200Bc\u0007d\te\r\nf\u2003g\uFEFF";
        SqlEditing.InvisibleCharacters(text).ShouldBe([1, 3, 5, 12, 14]);
        SqlEditing.RemoveInvisible(text).ShouldBe("a bcd\te\r\nf g");
        SqlEditing.IsInvisible('x').ShouldBeFalse();
        SqlEditing.IsInvisible('\u00AD').ShouldBeTrue();
        SqlEditing.IsInvisible('\u2060').ShouldBeTrue();
        SqlEditing.IsInvisible('\u200C').ShouldBeTrue();
        SqlEditing.IsInvisible('\u200D').ShouldBeTrue();
        SqlEditing.IsInvisible('\u202F').ShouldBeTrue();
        SqlEditing.IsInvisible('\u205F').ShouldBeTrue();
        SqlEditing.IsInvisible('\u3000').ShouldBeTrue();
        SqlEditing.IsInvisible('\u2000').ShouldBeTrue();
        SqlEditing.IsInvisible('\u200A').ShouldBeTrue();
        SqlEditing.IsInvisible('\u1FFF').ShouldBeFalse();
        SqlEditing.IsInvisible('\n').ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => SqlEditing.InvisibleCharacters(null!).ToList());
        Should.Throw<ArgumentNullException>(() => SqlEditing.RemoveInvisible(null!));
    }

    [Fact]
    [Feature("EDIT-0157")]
    public void Matches_brackets_outside_strings_and_comments()
    {
        const string sql = "SELECT f(a, (b)) /* ( */ , ')' , [x]";
        SqlEditing.MatchingBracket(sql, 8, Dialects.Pg).ShouldBe((8, 15));
        SqlEditing.MatchingBracket(sql, 16, Dialects.Pg).ShouldBe((8, 15));
        SqlEditing.MatchingBracket(sql, 12, Dialects.Pg).ShouldBe((12, 14));
        SqlEditing.MatchingBracket(sql, 15, Dialects.Pg).ShouldBe((8, 15));
        SqlEditing.MatchingBracket(sql, 3, Dialects.Pg).ShouldBeNull();
        SqlEditing.MatchingBracket("(a", 0, Dialects.Pg).ShouldBeNull();
        SqlEditing.MatchingBracket("([)]", 0, Dialects.Pg).ShouldBe((0, 2));
        SqlEditing.MatchingBracket("a)", 2, Dialects.Pg).ShouldBeNull();
    }

    [Fact]
    [Feature("EDIT-0155", "EDIT-0094")]
    public void Toggles_comments_and_trims_lines()
    {
        SqlEditing.ToggleLineComments("  SELECT 1\n\n    FROM t").ShouldBe("  -- SELECT 1\n\n  --   FROM t");
        SqlEditing.ToggleLineComments("  -- SELECT 1\n\n  --   FROM t").ShouldBe("  SELECT 1\n\n    FROM t");
        SqlEditing.ToggleLineComments("--a\n-- b").ShouldBe("a\nb");
        SqlEditing.ToggleLineComments("-- a\nb").ShouldBe("-- -- a\n-- b");
        SqlEditing.ToggleLineComments(" \n").ShouldBe(" \n");
        SqlEditing.ToggleBlockComment("a + b").ShouldBe("/* a + b */");
        SqlEditing.ToggleBlockComment("/* a + b */").ShouldBe("a + b");
        SqlEditing.ToggleBlockComment(" /*x*/ ").ShouldBe(" x");
        SqlEditing.TrimLines("  a  \n\tb\t\r\n c").ShouldBe("a\nb\nc");
    }

    [Fact]
    [Feature("EDIT-0244")]
    public void Builds_in_lists_and_strips_comments()
    {
        SqlEditing.ToInList("1\n2.5\nAda\n'Bob'\n\"O'Neil\"\n\n", Dialects.Pg).ShouldBe("(1, 2.5, 'Ada', 'Bob', 'O''Neil')");
        SqlEditing.ToInList("a, b\tc", Dialects.Pg).ShouldBe("('a', 'b', 'c')");
        SqlEditing.ToInList("aba", Dialects.Pg).ShouldBe("('aba')", "only quotes around a value are removed");
        SqlEditing.StripComments("-- head\nSELECT 1 /* one */ -- end\n\nFROM t", Dialects.Pg).ShouldBe("SELECT 1\n\nFROM t");
    }

    [Fact]
    [Feature("EDIT-0158", "EDIT-0089")]
    public void Quotes_sql_for_program_code_and_strips_it_again()
    {
        const string sql = "SELECT \"Name\"\n\tFROM t\\x";
        var java = SqlEditing.QuoteFor(sql, CodeLanguage.Java);
        java.ShouldBe("\"SELECT \\\"Name\\\"\\n\" +\n\"\\tFROM t\\\\x\";");
        SqlEditing.QuoteFor(sql, CodeLanguage.CSharp).ShouldBe(java);
        SqlEditing.QuoteFor(sql, CodeLanguage.JavaScript).ShouldBe(java);
        SqlEditing.QuoteFor("a\r\nb", CodeLanguage.Python).ShouldBe("(\"a\\n\"\n \"b\")");
        SqlEditing.StripCode(java).ShouldBe(sql);
        SqlEditing.StripCode(SqlEditing.QuoteFor(sql, CodeLanguage.Python)).ShouldBe(sql);
        SqlEditing.StripCode("@\"SELECT \"\"a\"\"\r\nFROM t\"").ShouldBe("SELECT \"a\"\nFROM t");
        SqlEditing.StripCode("\"a\" & \"b\" . \"c\" \\\n \"d\"").ShouldBe("abcd");
        SqlEditing.StripCode("\"x\\ry\"").ShouldBe("x\ry");
        SqlEditing.StripCode("SELECT 1").ShouldBe("SELECT 1");
        SqlEditing.StripCode("\"a\" + b").ShouldBe("\"a\" + b");
        SqlEditing.StripCode("\"open").ShouldBe("\"open");
        SqlEditing.StripCode("\"a\"; x").ShouldBe("\"a\"; x");
        SqlEditing.StripCode("@x").ShouldBe("@x");
        SqlEditing.StripCode("\"a\\").ShouldBe("\"a\\");
    }

    [Fact]
    [Feature("EDIT-0048", "EDIT-0088", "EDIT-0047")]
    public void Completes_blocks_recases_keywords_and_splits_strings()
    {
        SqlEditing.BlockEnd("DO $$ BEGIN").ShouldBe("END;");
        SqlEditing.BlockEnd("  LOOP").ShouldBe("END LOOP;");
        SqlEditing.BlockEnd("SELECT CASE").ShouldBe("END");
        SqlEditing.BlockEnd("IF x > 1 THEN").ShouldBe("END IF;");
        SqlEditing.BlockEnd("WHEN 1 THEN").ShouldBeNull();
        SqlEditing.BlockEnd("SELECT 1").ShouldBeNull();
        SqlEditing.BlockEnd("   ").ShouldBeNull();
        SqlEditing.BlockEnd("  begin -- start").ShouldBe("END;");

        SqlEditing.Recase("select id from t where 'select' = x", Dialects.Pg, WordCase.Upper).ShouldBe("SELECT id FROM t WHERE 'select' = x");
        SqlEditing.Recase("SELECT a FROM t", Dialects.Pg, WordCase.Lower).ShouldBe("select a from t");
        SqlEditing.Recase("Select a", Dialects.Pg, WordCase.AsIs).ShouldBe("Select a");

        const string text = "SELECT 'hello world', E'x'";
        SqlEditing.SplitString(text, 13, Dialects.Pg, "  ").ShouldBe("' ||\n  '");
        SqlEditing.SplitString(text, 7, Dialects.Pg).ShouldBeNull();
        SqlEditing.SplitString(text, 20, Dialects.Pg).ShouldBeNull();
        SqlEditing.SplitString(text, 24, Dialects.Pg).ShouldBeNull();
        SqlEditing.SplitString("SELECT 'open", 10, Dialects.Pg).ShouldBeNull();
    }

    [Fact]
    [Feature("EDIT-0086")]
    public void Moves_by_identifier_parts()
    {
        const string text = "order_line.unitPrice  +x";
        SqlEditing.WordPartBoundary(text, 0, forward: true).ShouldBe(6);
        SqlEditing.WordPartBoundary(text, 6, forward: true).ShouldBe(10);
        SqlEditing.WordPartBoundary(text, 10, forward: true).ShouldBe(11);
        SqlEditing.WordPartBoundary(text, 11, forward: true).ShouldBe(15);
        SqlEditing.WordPartBoundary(text, 15, forward: true).ShouldBe(20);
        SqlEditing.WordPartBoundary(text, 20, forward: true).ShouldBe(23);
        SqlEditing.WordPartBoundary(text, text.Length, forward: true).ShouldBe(text.Length);
        SqlEditing.WordPartBoundary("a__b", 0, forward: true).ShouldBe(3);
        SqlEditing.WordPartBoundary("__b", 0, forward: true).ShouldBe(3);
        SqlEditing.WordPartBoundary("a +", 1, forward: true).ShouldBe(3);
        SqlEditing.WordPartBoundary("a_", 0, forward: true).ShouldBe(2);

        SqlEditing.WordPartBoundary(text, 20, forward: false).ShouldBe(15);
        SqlEditing.WordPartBoundary(text, 15, forward: false).ShouldBe(11);
        SqlEditing.WordPartBoundary(text, 11, forward: false).ShouldBe(6);
        SqlEditing.WordPartBoundary(text, 6, forward: false).ShouldBe(0);
        SqlEditing.WordPartBoundary(text, 0, forward: false).ShouldBe(0);
        SqlEditing.WordPartBoundary("__", 2, forward: false).ShouldBe(0);
        SqlEditing.WordPartBoundary("  ", 2, forward: false).ShouldBe(0);
    }

    [Fact]
    [Feature("EXEC-0115")]
    public void Previews_the_rows_a_change_would_touch()
    {
        SqlEditing.DmlPreview("UPDATE sales.orders SET total = (SELECT 1 FROM x) WHERE id = 1 RETURNING *;", Dialects.Pg)
            .ShouldBe("SELECT * FROM sales.orders WHERE id = 1");
        SqlEditing.DmlPreview("delete from only t o where o.a in (1, 2);", Dialects.Pg).ShouldBe("SELECT * FROM t o where o.a in (1, 2)");
        SqlEditing.DmlPreview("DELETE FROM t", Dialects.Pg).ShouldBe("SELECT * FROM t");
        SqlEditing.DmlPreview("UPDATE t SET a = 1", Dialects.Pg).ShouldBe("SELECT * FROM t");
        SqlEditing.DmlPreview("UPDATE t SET a = 1 FROM u WHERE u.id = t.id", Dialects.Pg).ShouldBeNull();
        SqlEditing.DmlPreview("DELETE FROM t USING u", Dialects.Pg).ShouldBeNull();
        SqlEditing.DmlPreview("DELETE FROM t WHERE CURRENT OF c", Dialects.Pg).ShouldBeNull();
        SqlEditing.DmlPreview("SELECT 1, 2", Dialects.Pg).ShouldBeNull();
        SqlEditing.DmlPreview("DELETE x", Dialects.Pg).ShouldBeNull();
        SqlEditing.DmlPreview("UPDATE", Dialects.Pg).ShouldBeNull();
        SqlEditing.DmlPreview("UPDATE SET", Dialects.Pg).ShouldBeNull();
        SqlEditing.DmlPreview("DELETE FROM ;", Dialects.Pg).ShouldBeNull();
        SqlEditing.DmlPreview("DELETE FROM", Dialects.Pg).ShouldBeNull();
    }
}
