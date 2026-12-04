namespace Dude.Sql.Editing;

public enum VimMode
{
    Normal,
    Insert,
    Visual,
}

/// <summary>The editor after a Vim key: its text, caret and selection, and whether the key was used.</summary>
public sealed record VimResult(string Text, int Caret, int SelectionStart, int SelectionLength, bool Handled)
{
    /// <summary>The editor should undo its last change ("u").</summary>
    public bool Undo { get; init; }
}

/// <summary>
/// A basic Vim emulation for the SQL editor. Normal mode: h j k l, w b, 0 $, gg G, x, dd dw, yy, p P, u, i a I A o O,
/// v; visual mode: the same motions extend the selection, d x y c act on it; Esc returns to normal mode. Keys are
/// single characters ("h", "$", "G") or "Escape".
/// </summary>
public sealed class VimEngine
{
    public VimMode Mode { get; private set; } = VimMode.Normal;

    /// <summary>The last deleted or yanked text; a trailing line break makes it a whole line.</summary>
    public string Register { get; private set; } = string.Empty;

    private char? _pending;
    private int _anchor;

    public void Reset()
    {
        Mode = VimMode.Normal;
        _pending = null;
    }

    public VimResult Handle(string key, string text, int caret)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(text);
        caret = Math.Clamp(caret, 0, text.Length);
        if (key == "Escape")
        {
            var back = Mode == VimMode.Insert && caret > 0 && text[caret - 1] != '\n' ? caret - 1 : caret;
            Reset();
            return new VimResult(text, back, back, 0, true);
        }

        return Mode switch
        {
            VimMode.Insert => new VimResult(text, caret, caret, 0, false),
            VimMode.Visual => Visual(key, text, caret),
            _ => Normal(key, text, caret),
        };
    }

    private static int LineStart(string text, int at) => at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;

    private static int LineEnd(string text, int at) => text.IndexOf('\n', at) is var end and >= 0 ? end : text.Length;

    /// <summary>Where a motion key takes the caret, or null when the key is no motion.</summary>
    private int? Motion(string key, string text, int caret) => key.Length != 1 ? null : key[0] switch
    {
        'h' => Math.Max(LineStart(text, caret), caret - 1),
        'l' => Math.Min(LineEnd(text, caret), caret + 1),
        'j' => MultiCaret.Vertical(text, caret, 1)?.Start ?? caret,
        'k' => MultiCaret.Vertical(text, caret, -1)?.Start ?? caret,
        'w' => NextWord(text, caret),
        'b' => SqlEditing.WordAt(text, caret) is { } word && word.Start < caret ? word.Start : PreviousWord(text, caret),
        '0' => LineStart(text, caret),
        '$' => LineEnd(text, caret),
        'G' => text.Length,
        _ => null,
    };

    private static int NextWord(string text, int caret)
    {
        var i = caret;
        while (i < text.Length && !char.IsWhiteSpace(text[i]))
        {
            i++;
        }

        while (i < text.Length && char.IsWhiteSpace(text[i]))
        {
            i++;
        }

        return i;
    }

    private static int PreviousWord(string text, int caret)
    {
        var i = caret;
        while (i > 0 && char.IsWhiteSpace(text[i - 1]))
        {
            i--;
        }

        while (i > 0 && !char.IsWhiteSpace(text[i - 1]))
        {
            i--;
        }

        return i;
    }

    private VimResult Normal(string key, string text, int caret)
    {
        if (_pending is { } op)
        {
            _pending = null;
            return Operator(op, key, text, caret);
        }

        if (Motion(key, text, caret) is { } to)
        {
            return Moved(text, to);
        }

        switch (key)
        {
            case "g" or "d" or "y":
                _pending = key[0];
                return Moved(text, caret);
            case "x" when caret < text.Length && text[caret] != '\n':
                Register = text[caret].ToString();
                return Moved(text.Remove(caret, 1), caret);
            case "p" or "P":
                return Paste(text, caret, after: key == "p");
            case "u":
                return new VimResult(text, caret, caret, 0, true) { Undo = true };
            case "i":
                return Insert(text, caret);
            case "a":
                return Insert(text, Math.Min(LineEnd(text, caret), caret + 1));
            case "I":
                var first = LineStart(text, caret);
                while (first < text.Length && text[first] is ' ' or '\t')
                {
                    first++;
                }

                return Insert(text, first);
            case "A":
                return Insert(text, LineEnd(text, caret));
            case "o":
                var end = LineEnd(text, caret);
                return Insert(text.Insert(end, "\n"), end + 1);
            case "O":
                var start = LineStart(text, caret);
                return Insert(text.Insert(start, "\n"), start);
            case "v":
                Mode = VimMode.Visual;
                _anchor = caret;
                return new VimResult(text, caret, caret, Math.Min(1, text.Length - caret), true);
            default:
                return Moved(text, caret); // keys without a meaning do nothing (and type nothing)
        }
    }

    /// <summary>The second key of gg, dd, dw and yy.</summary>
    private VimResult Operator(char op, string key, string text, int caret)
    {
        if (op == 'g')
        {
            return Moved(text, key == "g" ? 0 : caret);
        }

        var whole = key is "d" or "y";
        var (start, end) = whole ? (LineStart(text, caret), Math.Min(text.Length, LineEnd(text, caret) + 1))
            : key == "w" ? (caret, NextWord(text, caret))
            : (caret, caret);
        Register = text[start..end] + (whole && end == text.Length && !text.EndsWith('\n') ? "\n" : string.Empty);
        return op == 'y' ? Moved(text, caret) : Moved(text.Remove(start, end - start), Math.Min(start, text.Length - (end - start)));
    }

    private VimResult Paste(string text, int caret, bool after)
    {
        if (Register.EndsWith('\n'))
        {
            var at = after ? Math.Min(text.Length, LineEnd(text, caret) + 1) : LineStart(text, caret);
            var insert = after && at == text.Length && !text.EndsWith('\n') && text.Length > 0 ? "\n" + Register.TrimEnd('\n') : Register;
            return Moved(text.Insert(at, insert), at + (insert[0] == '\n' ? 1 : 0));
        }

        var position = after ? Math.Min(text.Length, caret + 1) : caret;
        return Moved(text.Insert(position, Register), position + Math.Max(0, Register.Length - 1));
    }

    private VimResult Visual(string key, string text, int caret)
    {
        if (Motion(key, text, caret) is { } to)
        {
            var (start, end) = to >= _anchor ? (_anchor, Math.Min(text.Length, to + 1)) : (to, Math.Min(text.Length, _anchor + 1));
            return new VimResult(text, to, start, end - start, true);
        }

        var (from, until) = caret >= _anchor ? (_anchor, Math.Min(text.Length, caret + 1)) : (caret, Math.Min(text.Length, _anchor + 1));
        switch (key)
        {
            case "d" or "x" or "c":
                Register = text[from..until];
                Mode = key == "c" ? VimMode.Insert : VimMode.Normal;
                return Moved(text.Remove(from, until - from), from);
            case "y":
                Register = text[from..until];
                Mode = VimMode.Normal;
                return Moved(text, from);
            default:
                return new VimResult(text, caret, from, until - from, true);
        }
    }

    private static VimResult Moved(string text, int caret) => new(text, caret, caret, 0, true);

    private VimResult Insert(string text, int caret)
    {
        Mode = VimMode.Insert;
        return Moved(text, caret);
    }
}
