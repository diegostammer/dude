using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Rendering;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>
/// The XML editor's view: the text coloured as XML with the problems underlined (red for errors, amber for what no
/// schema declares), checked again a moment after each change; a problem in the list moves the caret to it.
/// </summary>
public sealed partial class XmlEditorView : UserControl
{
    private static readonly IPen ErrorPen = new Pen(new SolidColorBrush(Color.Parse("#E5484D")), 2);
    private static readonly IPen WarningPen = new Pen(new SolidColorBrush(Color.Parse("#E5A000")), 2);

    private readonly TextEditor _editor;
    private readonly DispatcherTimer _check;
    private XmlEditorViewModel? _xml;
    private IReadOnlyList<XmlIssueItem> _issues = [];
    private bool _syncing;

    public XmlEditorView()
    {
        AvaloniaXamlLoader.Load(this);
        _editor = this.FindControl<TextEditor>("XmlText")!;
        _editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinition("XML");
        _editor.TextArea.TextView.BackgroundRenderers.Add(new Underlines(this));
        _check = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) =>
        {
            _check!.Stop();
            _xml?.Validate();
        });
        _editor.TextChanged += (_, _) =>
        {
            if (!_syncing && _xml is not null)
            {
                _xml.Text = _editor.Text;
                _check.Stop();
                _check.Start();
            }
        };
        this.FindControl<ListBox>("XmlIssues")!.SelectionChanged += (sender, _) =>
        {
            if (((ListBox)sender!).SelectedItem is XmlIssueItem { Issue.Line: > 0 } item && item.Issue.Line <= _editor.Document.LineCount)
            {
                _editor.TextArea.Caret.Position = new TextViewPosition(item.Issue.Line, Math.Max(1, item.Issue.Column));
                _editor.TextArea.Caret.BringCaretToView();
                _editor.TextArea.Focus();
            }
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_xml is not null)
        {
            _xml.PropertyChanged -= OnXmlChanged;
        }

        _xml = DataContext as XmlEditorViewModel;
        if (_xml is not null)
        {
            _xml.PropertyChanged += OnXmlChanged;
            _issues = _xml.Issues;
            Show(_xml.Text);
        }
    }

    private void OnXmlChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(XmlEditorViewModel.Text) && _xml!.Text != _editor.Text)
        {
            Show(_xml.Text);
        }
        else if (e.PropertyName == nameof(XmlEditorViewModel.Issues))
        {
            _issues = _xml!.Issues;
            _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        }
    }

    private void Show(string text)
    {
        _syncing = true;
        _editor.Text = text;
        _syncing = false;
    }

    /// <summary>The problems underlined: from where the reader stopped to the end of the name or value there.</summary>
    private sealed class Underlines(XmlEditorView owner) : IBackgroundRenderer
    {
        /// <summary>Where a name or value underlined ends.</summary>
        private const string Separators = " \t<>/=\"";

        public KnownLayer Layer => KnownLayer.Selection;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            var document = owner._editor.Document;
            foreach (var item in owner._issues)
            {
                var issue = item.Issue;
                if (issue.Line < 1)
                {
                    continue; // a schema's problem: listed only
                }

                var line = document.GetLineByNumber(Math.Min(issue.Line, document.LineCount)); // the text may have changed since
                var start = Math.Min(line.Offset + Math.Max(0, issue.Column - 1), line.EndOffset);
                var end = start;
                while (end < line.EndOffset && Separators.IndexOf(document.GetCharAt(end), StringComparison.Ordinal) < 0)
                {
                    end++;
                }

                var segment = new AvaloniaEdit.Document.TextSegment { StartOffset = start, EndOffset = Math.Max(end, Math.Min(start + 1, line.EndOffset)) };
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                {
                    drawingContext.DrawLine(issue.IsWarning ? WarningPen : ErrorPen, rect.BottomLeft, rect.BottomRight);
                }
            }
        }
    }
}
