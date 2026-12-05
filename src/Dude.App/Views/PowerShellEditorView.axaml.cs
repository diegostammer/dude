using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Scripting;

namespace Dude.App.Views;

/// <summary>
/// The PowerShell editor of a file tab: DUDE's own highlighting, folding, bracket matching and comment toggling;
/// completion, hover help and underlined problems from PowerShell Editor Services; breakpoints in the gutter and the
/// paused line while debugging. Keys: Ctrl+Space completes, Ctrl+/ comments, F5 debugs or continues, Shift+F5 stops,
/// F8 runs the selection, F9 sets a breakpoint, F10 steps over, Shift+F11 steps out.
/// </summary>
public sealed partial class PowerShellEditorView : UserControl
{
    private readonly TextEditor _editor;
    private readonly FoldingManager _folding;
    private readonly BreakpointMargin _margin;
    private PowerShellScriptViewModel? _script;
    private bool _syncing;
    private ITextSourceVersion? _lexedVersion;
    private IReadOnlyList<PsToken> _tokens = [];
    private CompletionWindow? _completion;

    public PowerShellEditorView()
    {
        AvaloniaXamlLoader.Load(this);
        _editor = this.FindControl<TextEditor>("ScriptEditor")!;
        var area = _editor.TextArea;
        area.TextView.LineTransformers.Add(new Colorizer(this));
        area.TextView.BackgroundRenderers.Add(new Decorations(this));
        _margin = new BreakpointMargin(this);
        AutomationProperties.SetName(_margin, Loc.Instance["PowerShell.Breakpoints"]);
        area.LeftMargins.Insert(0, _margin);
        _folding = FoldingManager.Install(area);
        _editor.TextChanged += (_, _) => OnEditorTextChanged();
        area.Caret.PositionChanged += (_, _) => SyncCaret();
        area.SelectionChanged += (_, _) => SyncCaret();
        area.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        area.TextEntered += OnTextEntered;
        _editor.PointerHover += (_, e) => _ = ShowHoverAsync(e.GetPosition(area.TextView));
        this.FindControl<Button>("ToggleCommentButton")!.Click += (_, _) =>
        {
            ToggleComment();
            area.Focus();
        };
        DataContextChanged += (_, _) => Attach(DataContext as PowerShellScriptViewModel);
    }

    internal TextEditor Editor => _editor;

    internal FoldingManager Folding => _folding;

    /// <summary>The open completion list, if any.</summary>
    internal CompletionWindow? Completion => _completion;

    /// <summary>The script's tokens, lexed again only when the text changed.</summary>
    internal IReadOnlyList<PsToken> Tokens
    {
        get
        {
            var document = _editor.Document;
            if (_lexedVersion is null || !document.Version.Equals(_lexedVersion))
            {
                _tokens = PowerShellLexer.Tokenize(document.Text);
                _lexedVersion = document.Version;
            }

            return _tokens;
        }
    }

    private void Attach(PowerShellScriptViewModel? script)
    {
        if (_script is { } old)
        {
            old.File.PropertyChanged -= OnFileChanged;
            old.PropertyChanged -= OnScriptChanged;
            old.Breakpoints.CollectionChanged -= OnBreakpointsChanged;
            old.ProblemsChanged -= OnProblemsChanged;
        }

        _script = script;
        if (script is null)
        {
            return;
        }

        script.File.PropertyChanged += OnFileChanged;
        script.PropertyChanged += OnScriptChanged;
        script.Breakpoints.CollectionChanged += OnBreakpointsChanged;
        script.ProblemsChanged += OnProblemsChanged;
        _syncing = true;
        _editor.Text = script.File.Text;
        _syncing = false;
        UpdateFoldings();
        Redraw();
        _ = script.OpenAsync();
    }

    private void OnBreakpointsChanged(object? sender, EventArgs e) => Redraw();

    private void OnProblemsChanged(object? sender, EventArgs e) => Redraw();

    private void Redraw()
    {
        _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        _margin.InvalidateVisual();
    }

    /// <summary>The tab's text or caret changed elsewhere (reloaded, reverted, a problem chosen): the editor follows.</summary>
    private void OnFileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_syncing || _script is not { File: var file })
        {
            return; // or the editor has just let the script go
        }

        if (e.PropertyName == nameof(FileDocumentViewModel.Text) && _editor.Text != file.Text)
        {
            _syncing = true;
            _editor.Document.Text = file.Text;
            _syncing = false;
            UpdateFoldings();
        }
        else if (e.PropertyName == nameof(FileDocumentViewModel.CaretIndex) && _editor.CaretOffset != file.CaretIndex)
        {
            _editor.CaretOffset = Math.Clamp(file.CaretIndex, 0, _editor.Document.TextLength);
            _editor.ScrollTo(_editor.TextArea.Caret.Line, _editor.TextArea.Caret.Column);
        }
    }

    private void OnScriptChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PowerShellScriptViewModel.CurrentLine))
        {
            if (_script!.CurrentLine is { } line && line <= _editor.Document.LineCount)
            {
                _editor.ScrollTo(line, 1);
            }

            Redraw();
        }
        else if (e.PropertyName == nameof(PowerShellScriptViewModel.IsPaused) && _script!.IsPaused)
        {
            this.FindControl<TabItem>("DebugTab")!.IsSelected = true;
        }
    }

    private void OnEditorTextChanged()
    {
        if (_syncing || _script is null)
        {
            return;
        }

        _syncing = true;
        _script.File.Text = _editor.Text;
        _syncing = false;
        UpdateFoldings();
    }

    private void SyncCaret()
    {
        if (_script is not { } script || _syncing)
        {
            return;
        }

        _syncing = true;
        script.File.CaretIndex = _editor.CaretOffset;
        script.File.SelectionStart = _editor.SelectionStart;
        script.File.SelectionEnd = _editor.SelectionStart + _editor.SelectionLength;
        _syncing = false;
        Redraw(); // the matching bracket follows the caret
    }

    private void UpdateFoldings() =>
        _folding.UpdateFoldings(PowerShellEditing.Folds(_editor.Document.Text, Tokens).Select(f => new NewFolding(f.Start, f.End) { Name = f.Label }), -1);

    /// <summary>Comments or uncomments the selected lines (or the caret's line).</summary>
    internal void ToggleComment()
    {
        var edit = PowerShellEditing.ToggleComment(_editor.Document.Text, _editor.SelectionStart, _editor.SelectionStart + _editor.SelectionLength);
        _editor.Document.Replace(edit.Offset, edit.Length, edit.Text);
        _editor.Select(edit.Offset, edit.Text.Length);
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_script is not { } script)
        {
            return;
        }

        System.Windows.Input.ICommand? command = (e.Key, e.KeyModifiers) switch
        {
            (Key.F5, KeyModifiers.None) => script.StartDebuggingCommand,
            (Key.F5, KeyModifiers.Shift) => script.StopDebuggingCommand,
            (Key.F8, KeyModifiers.None) => script.RunSelectionCommand,
            (Key.F10, KeyModifiers.None) => script.StepOverCommand,
            (Key.F11, KeyModifiers.Shift) => script.StepOutCommand,
            _ => null,
        };
        if (command is not null)
        {
            command.Execute(null);
        }
        else if (e.Key == Key.F9 && e.KeyModifiers == KeyModifiers.None)
        {
            script.ToggleBreakpoint(_editor.TextArea.Caret.Line);
        }
        else if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control)
        {
            _ = ShowCompletionAsync();
        }
        else if (e.Key == Key.OemQuestion && e.KeyModifiers == KeyModifiers.Control)
        {
            ToggleComment();
        }
        else
        {
            return;
        }

        e.Handled = true;
    }

    /// <summary>Typing "-", "$", "." or ":" (outside comments and strings) opens the completion list.</summary>
    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        var caret = _editor.CaretOffset;
        var last = string.Concat(e.Text).LastOrDefault(); // '\0' when nothing was typed
        if (_completion is null && "-$.:".Contains(last, StringComparison.Ordinal)
            && !Tokens.Any(t => t.Kind is PsTokenKind.Comment or PsTokenKind.String && t.Start < caret && t.End >= caret))
        {
            _ = ShowCompletionAsync();
        }
    }

    /// <summary>Opens the completion list at the caret with what PowerShell Editor Services suggests.</summary>
    internal async Task ShowCompletionAsync()
    {
        var caret = _editor.CaretOffset;
        var items = await _script!.CompleteAsync(caret).ConfigureAwait(true);
        if (items.Count == 0 || _editor.CaretOffset != caret)
        {
            return;
        }

        var text = _editor.Text;
        var start = items[0].Range is { } range ? PowerShellScriptViewModel.Offset(text, range.Line, range.Column) : WordStart(text, caret);
        start = Math.Min(start, caret);
        _completion?.Close();
        var window = new CompletionWindow(_editor.TextArea) { StartOffset = start, EndOffset = caret };
        foreach (var item in items.Take(300))
        {
            window.CompletionList.CompletionData.Add(new ScriptCompletion(item));
        }

        window.Closed += (_, _) => _completion = null;
        _completion = window;
        window.Show();
        window.CompletionList.SelectItem(text[start..caret]);
    }

    /// <summary>Where the word before <paramref name="caret"/> starts (names, Verb-Noun, $variables, scopes).</summary>
    internal static int WordStart(string text, int caret)
    {
        var start = caret;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '_' or '-' or '$' or ':' or '.'))
        {
            start--;
        }

        return start;
    }

    /// <summary>Shows help about what is under the pointer: PowerShell Editor Services' hover text and the problems there.</summary>
    internal async Task ShowHoverAsync(Point point)
    {
        var textView = _editor.TextArea.TextView;
        if (_script is not { } script || textView.GetPositionFloor(point + textView.ScrollOffset) is not { } position)
        {
            return;
        }

        var offset = _editor.Document.GetOffset(position.Location);
        var help = await script.HoverAsync(offset).ConfigureAwait(true);
        var problems = script.Problems
            .Where(p => p.Line == position.Line && position.Column >= p.Column && position.Column <= Math.Max(p.EndColumn, p.Column + 1))
            .Select(p => p.Label);
        var shown = string.Join("\n\n", problems.Prepend(help).OfType<string>());
        if (shown.Length > 0)
        {
            this.FindControl<SelectableTextBlock>("HoverText")!.Text = shown;
            this.FindControl<Popup>("HoverPopup")!.IsOpen = true;
        }
    }

    /// <summary>A suggestion in the completion list.</summary>
    internal sealed class ScriptCompletion(CompletionEntry entry) : ICompletionData
    {
        public IImage? Image => null;

        public string Text => entry.Label;

        public object Content => entry.Label;

        public object? Description => entry.Detail is { } detail ? new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 } : null;

        public double Priority => 0;

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
            textArea.Document.Replace(completionSegment, entry.InsertText);
    }

    /// <summary>Colours the script with DUDE's own lexer.</summary>
    private sealed class Colorizer(PowerShellEditorView view) : DocumentColorizingTransformer
    {
        private static readonly Dictionary<PsTokenKind, IBrush> Brushes = new()
        {
            [PsTokenKind.Keyword] = new SolidColorBrush(Color.Parse("#4F8FE8")),
            [PsTokenKind.String] = new SolidColorBrush(Color.Parse("#5FA35F")),
            [PsTokenKind.Number] = new SolidColorBrush(Color.Parse("#C9853B")),
            [PsTokenKind.Comment] = new SolidColorBrush(Color.Parse("#8A8A8A")),
            [PsTokenKind.Variable] = new SolidColorBrush(Color.Parse("#B26ADB")),
            [PsTokenKind.Command] = new SolidColorBrush(Color.Parse("#D29922")),
            [PsTokenKind.Parameter] = new SolidColorBrush(Color.Parse("#3FA7A7")),
            [PsTokenKind.Operator] = new SolidColorBrush(Color.Parse("#E5534B")),
            [PsTokenKind.Type] = new SolidColorBrush(Color.Parse("#2F9E8F")),
        };

        protected override void ColorizeLine(DocumentLine line)
        {
            foreach (var token in view.Tokens.Where(t => t.End > line.Offset && t.Start < line.EndOffset))
            {
                if (!Brushes.TryGetValue(token.Kind, out var brush))
                {
                    continue; // brackets keep the text colour
                }

                var italic = token.Kind == PsTokenKind.Comment;
                ChangeLinePart(Math.Max(token.Start, line.Offset), Math.Min(token.End, line.EndOffset), element =>
                {
                    element.TextRunProperties.SetForegroundBrush(brush);
                    if (italic)
                    {
                        element.TextRunProperties.SetTypeface(new Typeface(element.TextRunProperties.Typeface.FontFamily, FontStyle.Italic));
                    }
                });
            }
        }
    }

    /// <summary>Draws behind the text: the paused line, the brackets matching at the caret and wavy lines under problems.</summary>
    private sealed class Decorations(PowerShellEditorView view) : IBackgroundRenderer
    {
        private static readonly IBrush Paused = new SolidColorBrush(Color.Parse("#40D29922"));
        private static readonly IPen Bracket = new Pen(new SolidColorBrush(Color.Parse("#B07F7F7F")), 1);
        private static readonly Dictionary<ScriptSeverity, IPen> Squiggles = new()
        {
            [ScriptSeverity.Error] = new Pen(new SolidColorBrush(Color.Parse("#E5534B")), 1.2),
            [ScriptSeverity.Warning] = new Pen(new SolidColorBrush(Color.Parse("#D29922")), 1.2),
            [ScriptSeverity.Information] = new Pen(new SolidColorBrush(Color.Parse("#2F81F7")), 1.2),
            [ScriptSeverity.Hint] = new Pen(new SolidColorBrush(Color.Parse("#8A8A8A")), 1.2),
        };

        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (view._script is not { } script || !textView.VisualLinesValid)
            {
                return;
            }

            var document = textView.Document;
            if (script.CurrentLine is { } current && current <= document.LineCount)
            {
                var line = document.GetLineByNumber(current);
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, line, extendToFullWidthAtLineEnd: true))
                {
                    drawingContext.FillRectangle(Paused, rect);
                }
            }

            if (PowerShellEditing.MatchingBracket(document.Text, view.Tokens, view._editor.CaretOffset) is { } pair)
            {
                foreach (var offset in new[] { pair.Open, pair.Close })
                {
                    foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = offset, Length = 1 }))
                    {
                        drawingContext.DrawRectangle(null, Bracket, rect);
                    }
                }
            }

            var text = document.Text;
            foreach (var problem in script.Problems)
            {
                var start = PowerShellScriptViewModel.Offset(text, problem.Line - 1, problem.Column - 1);
                var end = Math.Max(PowerShellScriptViewModel.Offset(text, problem.EndLine - 1, problem.EndColumn - 1), Math.Min(start + 1, text.Length));
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = start, EndOffset = end }))
                {
                    drawingContext.DrawGeometry(null, Squiggles[problem.Severity], Wave(rect));
                }
            }
        }

        private static StreamGeometry Wave(Rect rect)
        {
            var wave = new StreamGeometry();
            using var g = wave.Open();
            var y = rect.Bottom - 1;
            g.BeginFigure(new Point(rect.Left, y), false);
            for (var x = rect.Left; x < rect.Right; x += 2)
            {
                y += (int)((x - rect.Left) / 2) % 2 == 0 ? -2 : 2;
                g.LineTo(new Point(x + 2, y));
            }

            g.EndFigure(false);
            return wave;
        }
    }

    /// <summary>The gutter of breakpoints: a click sets or clears the one of its line; the paused line has an arrow.</summary>
    private sealed class BreakpointMargin(PowerShellEditorView view) : AbstractMargin
    {
        private static readonly IBrush Breakpoint = new SolidColorBrush(Color.Parse("#E5534B"));
        private static readonly IBrush Arrow = new SolidColorBrush(Color.Parse("#D29922"));

        protected override Size MeasureOverride(Size availableSize) => new(16, 0);

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            var textView = TextView!; // the margin sits in the text area, so it always has a text view
            if (view._script is not { } script || !textView.VisualLinesValid)
            {
                return;
            }

            foreach (var line in textView.VisualLines)
            {
                var number = line.FirstDocumentLine.LineNumber;
                var y = line.VisualTop - textView.ScrollOffset.Y + (line.Height / 2);
                if (script.Breakpoints.Contains(number))
                {
                    context.DrawEllipse(Breakpoint, null, new Point(8, y), 5, 5);
                }

                if (script.CurrentLine == number)
                {
                    var arrow = new StreamGeometry();
                    using (var g = arrow.Open())
                    {
                        g.BeginFigure(new Point(3, y - 4), true);
                        g.LineTo(new Point(12, y));
                        g.LineTo(new Point(3, y + 4));
                        g.EndFigure(true);
                    }

                    context.DrawGeometry(Arrow, null, arrow);
                }
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var textView = TextView!;
            if (view._script is { } script && textView.GetVisualLineFromVisualTop(e.GetPosition(textView).Y + textView.ScrollOffset.Y) is { } line)
            {
                script.ToggleBreakpoint(line.FirstDocumentLine.LineNumber);
                e.Handled = true;
            }
        }
    }
}
