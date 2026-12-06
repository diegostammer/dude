using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaloniaEdit;
using Dude.App.Controls;
using Dude.Core.History;

namespace Dude.App.Views;

/// <summary>The editor's text dragged to another place (or another console), and the scrollbar drawn as a map of the script.</summary>
public sealed partial class QueryConsoleView
{
    /// <summary>
    /// Text dragged out of a console's editor: "{console id}\n{start}\n{length}"; the text itself goes along as plain
    /// text. Dropped without Ctrl it moves (leaves its place), with Ctrl it is copied.
    /// </summary>
    internal static readonly DataFormat<string> TextDragFormat = DataFormat.CreateStringApplicationFormat("dude-editor-text");

    /// <summary>The editors of the open consoles by console id, for moves between them (UI thread only).</summary>
    private static readonly Dictionary<string, TextEditor> Editors = [];

    private (PointerPressedEventArgs Press, int Offset)? _textDrag;
    private ScrollMapBar? _map;
    private string _mapBaseline = string.Empty;
    private DispatcherTimer? _mapTimer;

    private void InstallTextTools()
    {
        _editor.Options.EnableTextDragDrop = false; // DUDE's own: moves between consoles too
        _editor.TextArea.AddHandler(PointerMovedEvent, OnTextDragMoved, RoutingStrategies.Tunnel);
        _editor.TextArea.AddHandler(PointerReleasedEvent, OnTextDragReleased, RoutingStrategies.Tunnel);
        _map = this.FindControl<ScrollMapBar>("ScrollMap")!;
        _map.ScrollTo = fraction => _editor.ScrollToLine(Math.Clamp((int)Math.Round(fraction * _editor.Document.LineCount), 1, _editor.Document.LineCount));
        _editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => UpdateMapViewport();
        _editor.TextChanged += (_, _) => ScheduleMap();
    }

    /// <summary>The console's editor takes part in moves between consoles; its text now is what the map compares with.</summary>
    private void RegisterTextTools(string consoleId)
    {
        Editors[consoleId] = _editor;
        _mapBaseline = _editor.Text;
    }

    /// <summary>The console's editor no longer takes part (its view shows another console or none).</summary>
    private static void UnregisterTextTools(string consoleId) => Editors.Remove(consoleId);

    // ---- Dragging text --------------------------------------------------------------------------

    /// <summary>A press on the selected text may start dragging it: the selection stays until the pointer moves or lets go.</summary>
    private bool StartTextDrag(PointerPressedEventArgs e)
    {
        if (_editor.TextArea.Selection.IsEmpty || e.ClickCount > 1 || (e.KeyModifiers & (KeyModifiers.Alt | KeyModifiers.Shift)) != 0)
        {
            return false;
        }

        var offset = OffsetAt(e.GetPosition);
        if (offset < _editor.SelectionStart || offset >= _editor.SelectionStart + _editor.SelectionLength)
        {
            return false;
        }

        _textDrag = (e, offset);
        e.Handled = true;
        return true;
    }

    private async void OnTextDragMoved(object? sender, PointerEventArgs e)
    {
        if (_textDrag is not { } drag || _console is null || Point.Distance(e.GetPosition(_editor.TextArea), drag.Press.GetPosition(_editor.TextArea)) < 6)
        {
            return;
        }

        _textDrag = null;
        var item = new DataTransferItem();
        item.Set(TextDragFormat, $"{_console.Id}\n{_editor.SelectionStart}\n{_editor.SelectionLength}");
        item.Set(DataFormat.Text, _editor.SelectedText);
        var data = new DataTransfer();
        data.Add(item);
        await DragDrop.DoDragDropAsync(drag.Press, data, DragDropEffects.Move | DragDropEffects.Copy).ConfigureAwait(true);
    }

    /// <summary>Let go without dragging: a click in the selection puts the caret there.</summary>
    private void OnTextDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_textDrag is { } drag)
        {
            _textDrag = null;
            _editor.TextArea.ClearSelection();
            _editor.CaretOffset = drag.Offset;
        }
    }

    private static bool IsTextDrag(DragEventArgs e) => e.DataTransfer.Contains(DataFormat.Text);

    /// <summary>The offset of the text at a pointer or drag position (given relative to a visual); below the last line, the end of the text.</summary>
    private int OffsetAt(Func<Visual, Point> position)
    {
        var view = _editor.TextArea.TextView;
        return view.GetPosition(position(view) + view.ScrollOffset) is { } at ? _editor.Document.GetOffset(at.Location) : _editor.Document.TextLength;
    }

    /// <summary>
    /// Text dropped on the editor goes where it was dropped. Text dragged from a console's editor leaves its place unless
    /// Ctrl is held (then it is copied); a drop inside the dragged text changes nothing.
    /// </summary>
    private bool DropText(DragEventArgs e)
    {
        if (!IsTextDrag(e))
        {
            return false;
        }

        e.Handled = true;
        var text = e.DataTransfer.TryGetText()!;
        var document = _editor.Document;
        var offset = OffsetAt(e.GetPosition);
        var copy = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (e.DataTransfer.TryGetValue(TextDragFormat)?.Split('\n') is [var id, var startText, var lengthText]
            && Editors.GetValueOrDefault(id) is { } source && int.TryParse(startText, out var start) && int.TryParse(lengthText, out var length)
            && start + length <= source.Document.TextLength && source.Document.GetText(start, length) == text)
        {
            if (source == _editor && offset >= start && offset <= start + length)
            {
                return true; // dropped on itself
            }

            if (!copy)
            {
                document.BeginUpdate();
                source.Document.Remove(start, length);
                offset -= source == _editor && offset > start ? length : 0;
            }
            else
            {
                document.BeginUpdate();
            }
        }
        else
        {
            document.BeginUpdate();
        }

        document.Insert(offset, text);
        document.EndUpdate();
        _editor.Select(offset, text.Length);
        _editor.TextArea.Focus();
        return true;
    }

    // ---- The scrollbar as a map -----------------------------------------------------------------

    /// <summary>The map replaces the vertical scrollbar when Settings turns it on.</summary>
    private void ApplyScrollMap()
    {
        var on = EditorOptions.ScrollbarMap;
        _map!.IsVisible = on;
        _editor.VerticalScrollBarVisibility = on ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        _editor.Margin = new Thickness(0, 0, on ? _map.Width : 0, 0);
        UpdateMap();
    }

    private void ScheduleMap()
    {
        if (!_map!.IsVisible)
        {
            return;
        }

        _mapTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
        {
            _mapTimer!.Stop();
            UpdateMap();
        });
        _mapTimer.Stop();
        _mapTimer.Start();
    }

    /// <summary>The lines' lengths, the lines changed since the console opened, the problem lines and the part on screen.</summary>
    internal void UpdateMap()
    {
        if (!_map!.IsVisible)
        {
            return; // hidden: also when the view has no console (the map is then off)
        }

        _map.LineLengths = [.. _editor.Document.Lines.Select(l => l.Length)];
        _map.ChangedLines = LocalHistory.ChangedLines(_mapBaseline, _editor.Text);
        _map.ProblemLines = _console!.Problems.Where(p => p.IsMarked).Select(p => p.Line - 1).ToHashSet();
        UpdateMapViewport();
    }

    private void UpdateMapViewport()
    {
        if (!_map!.IsVisible)
        {
            return;
        }

        var view = _editor.TextArea.TextView;
        var height = Math.Max(1, view.DocumentHeight); // not yet laid out: no lines
        var from = view.ScrollOffset.Y / height;
        _map.Viewport = (Math.Clamp(from, 0, 1), Math.Clamp(from + (view.Bounds.Height / height), 0, 1));
    }
}
