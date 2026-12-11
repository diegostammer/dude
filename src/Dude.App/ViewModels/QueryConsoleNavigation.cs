using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sql.Editing;

namespace Dude.App.ViewModels;

/// <summary>A bookmark's name and folder (Bookmarks window).</summary>
public sealed record BookmarkLabel(string Name, string Folder);

/// <summary>Moving around the script: go to a line, the matching bracket, back and forward through edits; find in the selection; named bookmarks.</summary>
public sealed partial class QueryConsoleViewModel
{
    /// <summary>Places where the text was changed, oldest first (one per line, the last change on a line counts).</summary>
    private readonly List<int> _edits = [];

    /// <summary>The position in <see cref="_edits"/> Back and Forward have reached.</summary>
    private int _editIndex = -1;

    /// <summary>The bookmarks or their names changed (the Bookmarks window follows); the window's factory listens.</summary>
    public event EventHandler BookmarksChanged = (_, _) => { };

    /// <summary>Names and folders of bookmarked lines.</summary>
    public Dictionary<int, BookmarkLabel> BookmarkLabels { get; } = [];

    /// <summary>The name and folder of a bookmarked line (a default name until one is given).</summary>
    public BookmarkLabel LabelOf(int line) =>
        BookmarkLabels.TryGetValue(line, out var label) ? label : new BookmarkLabel(Loc.Instance.Format("Bookmarks.Line", line), string.Empty);

    /// <summary>Names a bookmark and puts it in a folder ("" for none).</summary>
    public void LabelBookmark(int line, string name, string folder)
    {
        BookmarkLabels[line] = new BookmarkLabel(name.Trim(), folder.Trim());
        BookmarksChanged(this, EventArgs.Empty);
    }

    /// <summary>Removes the bookmark of a line, with its name.</summary>
    public void RemoveBookmark(int line)
    {
        Bookmarks.Remove(line);
        BookmarkLabels.Remove(line);
        BookmarksChanged(this, EventArgs.Empty);
    }

    /// <summary>Moves the caret to "line" or "line:column" (1-based); false when the text is no position.</summary>
    public bool GoTo(string position)
    {
        ArgumentNullException.ThrowIfNull(position);
        var parts = position.Split(':', StringSplitOptions.TrimEntries);
        if (!int.TryParse(parts[0], out var line) || line < 1)
        {
            return false;
        }

        var lines = Text.Split('\n');
        line = Math.Min(line, lines.Length);
        var column = parts.Length > 1 && int.TryParse(parts[1], out var c) ? Math.Clamp(c, 1, lines[line - 1].Length + 1) : 1;
        var offset = lines.Take(line - 1).Sum(l => l.Length + 1) + column - 1;
        MoveCaret(offset);
        return true;
    }

    /// <summary>Asks the editor, when one shows the console, to put the caret at <paramref name="start"/> (selecting <paramref name="length"/> characters).</summary>
    private void MoveCaret(int start, int length = 0) => CaretRequested?.Invoke(this, (start, length));

    /// <summary>"line:column" of the caret, for the Go to Line prompt.</summary>
    public string CaretPosition
    {
        get
        {
            var start = Caret == 0 ? 0 : Text.LastIndexOf('\n', Caret - 1) + 1;
            return $"{LineOf(Caret)}:{Caret - start + 1}";
        }
    }

    /// <summary>Moves the caret to the other end of the bracket, quote or BEGIN … END pair at the caret.</summary>
    public void GoToMatchingBracket()
    {
        if (CodeInsight.PairAt(Text, Caret, Dialect) is { } pair)
        {
            var atOpen = Caret <= pair.OpenStart + pair.OpenLength; // the caret is in one of the two
            MoveCaret(atOpen ? pair.CloseStart + pair.CloseLength : pair.OpenStart);
        }
    }

    /// <summary>Notes a change at <paramref name="offset"/> for Back and Forward.</summary>
    internal void RememberEdit(int offset)
    {
        var line = LineOf(offset);
        if (_edits.Count > 0 && LineOf(_edits[^1]) == line)
        {
            _edits[^1] = offset;
        }
        else
        {
            _edits.Add(offset);
        }

        _editIndex = _edits.Count - 1;
    }

    /// <summary>Back to the place of the change before (Navigate Backward).</summary>
    public void NavigateBack() => NavigateEdits(-1);

    /// <summary>Forward again (Navigate Forward).</summary>
    public void NavigateForward() => NavigateEdits(+1);

    private void NavigateEdits(int step)
    {
        var index = _editIndex + step;
        if (index < 0 || index >= _edits.Count)
        {
            return;
        }

        _editIndex = index;
        MoveCaret(Math.Min(_edits[index], Text.Length));
    }

    // ---- Find and replace in the selection ------------------------------------------------------

    /// <summary>The find and replace panel for the selection is open.</summary>
    [ObservableProperty] public partial bool ShowSelectionFind { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionMatches))]
    public partial string SelectionFindText { get; set; } = string.Empty;

    [ObservableProperty] public partial string SelectionReplaceText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionMatches))]
    public partial bool SelectionFindRegex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionMatches))]
    public partial bool SelectionFindCase { get; set; }

    /// <summary>The part of the text searched: the selection when the panel opened.</summary>
    public (int Start, int Length) SelectionScope { get; private set; }

    /// <summary>"3 matches in the selection" (or the pattern's error).</summary>
    public string SelectionMatches => Matches() is { } found ? Loc.Instance.Format("Console.SelectionMatches", found.Count) : Loc.Instance["Console.BadPattern"];

    /// <summary>Opens the panel on the selection (the whole text without one).</summary>
    public void FindInSelection()
    {
        SelectionScope = SelectionLength > 0 ? (SelectionStart, SelectionLength) : (0, Text.Length);
        ShowSelectionFind = true;
        OnPropertyChanged(nameof(SelectionMatches));
    }

    private List<Match>? Matches()
    {
        if (SelectionFindText.Length == 0)
        {
            return [];
        }

        try
        {
            var pattern = SelectionFindRegex ? SelectionFindText : Regex.Escape(SelectionFindText);
            var regex = new Regex(pattern, (SelectionFindCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            var (start, length) = SelectionScope;
            var end = Math.Min(start + length, Text.Length);
            return [.. regex.Matches(Text[..end], Math.Min(start, end)).Where(m => m.Length > 0)];
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Selects the next match in the selection after the caret, wrapping around.</summary>
    [RelayCommand]
    public void FindNextInSelection()
    {
        if (Matches() is { Count: > 0 } found)
        {
            var next = found.FirstOrDefault(m => m.Index >= SelectionStart + Math.Max(SelectionLength, 1)) ?? found[0];
            MoveCaret(next.Index, next.Length);
        }
    }

    /// <summary>Replaces every match in the selection (regular expression replacements may use $1 …).</summary>
    [RelayCommand]
    public void ReplaceAllInSelection()
    {
        if (Matches() is not { Count: > 0 } found)
        {
            return;
        }

        var (start, length) = SelectionScope;
        var replaced = new System.Text.StringBuilder();
        var at = start;
        foreach (var match in found)
        {
            replaced.Append(Text, at, match.Index - at).Append(SelectionFindRegex ? match.Result(SelectionReplaceText) : SelectionReplaceText);
            at = match.Index + match.Length;
        }

        replaced.Append(Text, at, start + length - at);
        Edit(start, length, replaced.ToString(), start, replaced.Length);
        SelectionScope = (start, replaced.Length);
        Output.Add(Loc.Instance.Format("Console.Replaced", found.Count));
        OnPropertyChanged(nameof(SelectionMatches));
    }

    [RelayCommand]
    public void CloseSelectionFind() => ShowSelectionFind = false;
}
