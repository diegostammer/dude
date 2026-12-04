using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class VimTests
{
    private sealed class Session(string text, int caret = 0)
    {
        public VimEngine Vim { get; } = new();

        public string Text { get; private set; } = text;

        public int Caret { get; private set; } = caret;

        public VimResult Last { get; private set; } = new(text, caret, caret, 0, true);

        public Session Keys(params string[] keys)
        {
            foreach (var key in keys)
            {
                Last = Vim.Handle(key, Text, Caret);
                (Text, Caret) = (Last.Text, Last.Caret);
            }

            return this;
        }
    }

    [Fact]
    [Feature("EDIT-0018", "EDIT-0122")]
    public void Normal_mode_moves_deletes_yanks_and_pastes()
    {
        var s = new Session("select a\nfrom t\nwhere x");
        s.Keys("l", "l").Caret.ShouldBe(2);
        s.Keys("h").Caret.ShouldBe(1);
        s.Keys("0").Caret.ShouldBe(0);
        s.Keys("h").Caret.ShouldBe(0);
        s.Keys("$").Caret.ShouldBe(8);
        s.Keys("l").Caret.ShouldBe(8);
        s.Keys("j").Caret.ShouldBe(15);
        s.Keys("k").Caret.ShouldBe(6);
        s.Keys("G").Caret.ShouldBe(23);
        s.Keys("j").Caret.ShouldBe(23);
        s.Keys("g", "g").Caret.ShouldBe(0);
        s.Keys("j").Keys("k").Caret.ShouldBe(0);
        s.Keys("k").Caret.ShouldBe(0);
        s.Keys("g", "x").Caret.ShouldBe(0);
        s.Keys("w").Caret.ShouldBe(7);
        s.Keys("b").Caret.ShouldBe(0);
        s.Keys("w", "w", "l", "b").Caret.ShouldBe(9);
        s.Keys("b").Caret.ShouldBe(7);
        s.Keys("q").Last.Handled.ShouldBeTrue();
        s.Keys("Enter").Last.Handled.ShouldBeTrue();
        new Session("ab").Keys("v", "Enter").Last.SelectionLength.ShouldBe(1);
        new Session("abc").Keys("w").Caret.ShouldBe(3);
        new Session("ab  ").Keys("w").Caret.ShouldBe(4);
        new Session("  a", 1).Keys("b").Caret.ShouldBe(0);
        new Session("ab cd", 4).Keys("b").Caret.ShouldBe(3);
        new Session("ab  cd", 3).Keys("b").Caret.ShouldBe(0);
        new Session("ab\ncd", 4).Keys("v", "k", "j", "w", "b", "0", "$", "G", "l").Last.Handled.ShouldBeTrue();
        new Session("ab", 1).Keys("y", "w").Vim.Register.ShouldBe("b");
        new Session("ab\n", 0).Keys("y", "y").Vim.Register.ShouldBe("ab\n");

        // x, dw, dd, yy, p and P; u asks the editor to undo.
        s = new Session("abc def\nline two");
        s.Keys("x").Text.ShouldBe("bc def\nline two");
        s.Vim.Register.ShouldBe("a");
        s.Keys("$", "x").Text.ShouldBe("bc def\nline two");
        s.Keys("0", "d", "w").Text.ShouldBe("def\nline two");
        s.Keys("y", "y", "p").Text.ShouldBe("def\ndef\nline two");
        s.Caret.ShouldBe(4);
        s.Keys("d", "d").Text.ShouldBe("def\nline two");
        s.Keys("G", "P").Text.ShouldBe("def\ndef\nline two");
        s.Keys("G", "d", "d").Text.ShouldBe("def\ndef\n");
        s.Vim.Register.ShouldBe("line two\n");
        s = new Session("ab", 0);
        s.Keys("y", "y", "p").Text.ShouldBe("ab\nab");
        s = new Session("ab");
        s.Keys("x", "p").Text.ShouldBe("ba");
        s.Keys("0", "P").Text.ShouldBe("aba");
        s.Keys("d", "q").Text.ShouldBe("aba");
        s.Keys("u").Last.Undo.ShouldBeTrue();
        new Session(string.Empty).Keys("y", "y", "p").Text.ShouldBe("\n");
    }

    [Fact]
    [Feature("EDIT-0018", "EDIT-0122", "EDIT-0130")]
    public void Insert_and_visual_modes()
    {
        var s = new Session("  select a\nb");
        s.Keys("i").Vim.Mode.ShouldBe(VimMode.Insert);
        s.Keys("x").Last.Handled.ShouldBeFalse();
        s.Keys("Escape").Vim.Mode.ShouldBe(VimMode.Normal);
        s.Keys("$", "a").Caret.ShouldBe(10);
        s.Keys("Escape").Caret.ShouldBe(9);
        s.Keys("I").Caret.ShouldBe(2);
        s.Keys("Escape", "A").Caret.ShouldBe(10);
        s.Keys("Escape", "o").Text.ShouldBe("  select a\n\nb");
        s.Caret.ShouldBe(11);
        s.Keys("Escape").Caret.ShouldBe(11);
        s.Keys("O").Text.ShouldBe("  select a\n\n\nb");
        s.Keys("Escape", "Escape").Vim.Mode.ShouldBe(VimMode.Normal);
        new Session("x").Keys("i", "Escape").Caret.ShouldBe(0);

        s = new Session("abcdef");
        s.Keys("l", "v").Last.SelectionLength.ShouldBe(1);
        s.Keys("l", "l");
        (s.Last.SelectionStart, s.Last.SelectionLength).ShouldBe((1, 3));
        s.Keys("y").Vim.Register.ShouldBe("bcd");
        s.Vim.Mode.ShouldBe(VimMode.Normal);
        s.Keys("$", "v", "h", "h", "q").Last.SelectionLength.ShouldBe(2);
        s.Keys("d").Text.ShouldBe("abcd");
        s.Keys("0", "v", "c").Text.ShouldBe("bcd");
        s.Vim.Mode.ShouldBe(VimMode.Insert);
        s.Keys("Escape", "$", "v", "h", "x").Text.ShouldBe("bc");
        new Session(string.Empty).Keys("v").Last.SelectionLength.ShouldBe(0);
        s = new Session("abc", 2);
        s.Keys("v", "h", "h", "y").Vim.Register.ShouldBe("abc");
        Should.Throw<ArgumentNullException>(() => new VimEngine().Handle(null!, "x", 0));
        Should.Throw<ArgumentNullException>(() => new VimEngine().Handle("x", null!, 0));
    }
}
