using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class SpellingTests
{
    [Fact]
    [Feature("EDIT-0072", "EDIT-0095")]
    public void Comments_and_strings_are_checked_with_the_english_dictionary()
    {
        var english = SpellChecker.English;
        english.Count.ShouldBeGreaterThan(50_000);
        english.Knows("table").ShouldBeTrue();
        english.Knows("Customer's").ShouldBeTrue();
        english.Knows("tabel").ShouldBeFalse();
        english.Knows("dude", new HashSet<string> { "dude" }).ShouldBeTrue();

        const string sql = """
            -- Retrun the custmers (see https://exmple.org/docs, ask ops@exmple.org)
            SELECT custmer_id, 'Helo wrld' AS greeting /* DBA notes: idx_custmer, fooBar, v2x, an */
            FROM custmers WHERE note = 'it''s fine' AND path = '/var/lib/custmer';
            """;
        english.Check(sql, Dialects.Pg).Select(m => m.Word).ShouldBe(["Retrun", "custmers", "Helo", "wrld"]);
        var first = english.Check(sql, Dialects.Pg)[0];
        sql.Substring(first.Start, first.Length).ShouldBe("Retrun");
        english.Check(sql, Dialects.Pg, new HashSet<string> { "helo", "wrld", "retrun", "custmers" }).ShouldBeEmpty();
        english.Check("SELECT 'xyzzyq'", Dialects.Pg).Single().Word.ShouldBe("xyzzyq");
        english.Check("SELECT 'it''z'", Dialects.Pg).Single().ShouldBe(new Misspelling(8, 5, "it'z"));
    }

    [Fact]
    [Feature("EDIT-0095")]
    public void Suggestions_are_words_one_or_two_edits_away()
    {
        var english = SpellChecker.English;
        english.Suggest("tabel").ShouldContain("table");
        english.Suggest("Retrun").ShouldContain("Return");
        english.Suggest("custmers").ShouldContain("customers");
        english.Suggest("qxqxqxqxq").ShouldBeEmpty();
        english.Suggest("tabel", 1).Count.ShouldBe(1);
        new SpellChecker(["Table"]).Suggest("tbale").ShouldBe(["table"]);
        new SpellChecker(["ab"]).Suggest("abcd").ShouldBe(["ab"]);
        new SpellChecker([]).Suggest(string.Empty).ShouldBeEmpty();
        SpellChecker.Ignored("ab").ShouldBeTrue();
        SpellChecker.Ignored("SQL").ShouldBeTrue();
        SpellChecker.Ignored("camelCase").ShouldBeTrue();
        SpellChecker.Ignored("Word").ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => new SpellChecker(null!));
        Should.Throw<ArgumentNullException>(() => english.Knows(null!));
        Should.Throw<ArgumentNullException>(() => english.Suggest(null!));
    }
}
