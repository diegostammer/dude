using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class MultiCaretTests
{
    [Fact]
    [Feature("EDIT-0005", "EDIT-0058", "EDIT-0241")]
    public void Types_and_deletes_at_every_caret()
    {
        MultiCaret.Normalize([new(5, 0), new(1, 2), new(2, 2), new(5, 0), new(9, 0), new(9, 1)]).ShouldBe([new(1, 3), new(5, 0), new(9, 1)]);
        var (typed, carets) = MultiCaret.Type("a\nb\nc", [new(0, 0), new(2, 0), new(4, 0)], "x");
        typed.ShouldBe("xa\nxb\nxc");
        carets.ShouldBe([new(1, 0), new(4, 0), new(7, 0)]);
        MultiCaret.Type("id, id", [new(0, 2), new(4, 2)], "key").Text.ShouldBe("key, key");
        var (back, after) = MultiCaret.Delete("xa\nxb", [new(1, 0), new(4, 0)], backward: true);
        back.ShouldBe("a\nb");
        after.ShouldBe([new(0, 0), new(2, 0)]);
        MultiCaret.Delete("ab", [new(0, 0)], backward: true).Text.ShouldBe("ab");
        MultiCaret.Delete("ab\ncd", [new(0, 0), new(3, 0)], backward: false).Text.ShouldBe("b\nd");
        MultiCaret.Delete("ab", [new(2, 0)], backward: false).Text.ShouldBe("ab");
        MultiCaret.Delete("abc", [new(0, 2)], backward: true).Text.ShouldBe("c");
        new CaretRange(3, 2).End.ShouldBe(5);
    }

    [Fact]
    [Feature("EDIT-0058")]
    public void Adds_carets_above_below_and_at_the_next_occurrence()
    {
        const string text = "select\nab\nlonger line";
        MultiCaret.Vertical(text, 4, 1).ShouldBe(new CaretRange(9, 0));
        MultiCaret.Vertical(text, 4, 2).ShouldBe(new CaretRange(14, 0));
        MultiCaret.Vertical(text, 14, -2).ShouldBe(new CaretRange(4, 0));
        MultiCaret.Vertical(text, 2, -1).ShouldBeNull();
        MultiCaret.Vertical(text, 14, 1).ShouldBeNull();
        MultiCaret.NextOccurrence("id + id + id", "id", 1, [new(0, 2)]).ShouldBe(new CaretRange(5, 2));
        MultiCaret.NextOccurrence("id + id + id", "id", 11, [new(0, 2), new(5, 2)]).ShouldBe(new CaretRange(10, 2));
        MultiCaret.NextOccurrence("id + id", "id", 6, [new(5, 2)]).ShouldBe(new CaretRange(0, 2));
        MultiCaret.NextOccurrence("id", "id", 0, [new(0, 2)]).ShouldBeNull();
    }
}
