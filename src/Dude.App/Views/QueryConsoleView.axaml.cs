using System.Collections.Specialized;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Dude.App.ViewModels;
using Dude.Sdk.Dialects;
using Dude.Sdk.Sessions;
using Dude.Sql.Completion;
using Dude.Sql.Lexing;

namespace Dude.App.Views;

public sealed partial class QueryConsoleView : UserControl
{
    private readonly TextEditor _editor;
    private readonly TabControl _tabs;
    private QueryConsoleViewModel? _console;
    private bool _syncing;
    private CompletionWindow? _completion;

    public QueryConsoleView()
    {
        AvaloniaXamlLoader.Load(this);
        _editor = this.FindControl<TextEditor>("Editor")!;
        _tabs = this.FindControl<TabControl>("ResultTabs")!;
        _tabs.SelectionChanged += (_, _) =>
        {
            if (_console is not null && _tabs.SelectedItem is TabItem { Tag: ResultTabViewModel result })
            {
                _console.SelectedResult = result;
            }
        };
        _editor.TextChanged += (_, _) =>
        {
            if (!_syncing && _console is not null)
            {
                _syncing = true;
                _console.Text = _editor.Text;
                _syncing = false;
            }
        };
        _editor.TextArea.Caret.PositionChanged += (_, _) => SyncCaret();
        _editor.TextArea.SelectionChanged += (_, _) => SyncCaret();
        _editor.TextArea.KeyDown += OnEditorKeyDown;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_console is not null)
        {
            _console.PropertyChanged -= OnConsoleChanged;
            _console.Results.CollectionChanged -= OnResultsChanged;
        }

        _console = DataContext as QueryConsoleViewModel;
        if (_console is null)
        {
            return;
        }

        _syncing = true;
        _editor.Text = _console.Text;
        _syncing = false;
        _editor.TextArea.TextView.LineTransformers.Clear();
        _editor.TextArea.TextView.LineTransformers.Add(new SqlColorizer(_console.Dialect));
        _console.PropertyChanged += OnConsoleChanged;
        _console.Results.CollectionChanged += OnResultsChanged;
        RebuildResultTabs();
    }

    private void OnConsoleChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(QueryConsoleViewModel.Text) && !_syncing && _console!.Text != _editor.Text)
        {
            _syncing = true;
            _editor.Text = _console.Text;
            _syncing = false;
        }
    }

    private void SyncCaret()
    {
        if (_console is null)
        {
            return;
        }

        _console.Caret = _editor.CaretOffset;
        _console.SelectionStart = _editor.SelectionStart;
        _console.SelectionLength = _editor.SelectionLength;
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_console is null)
        {
            return;
        }

        if (e.Key == Key.Space && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            ShowCompletion();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            SyncCaret();
            _console.RunCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Opens the completion list at the caret.</summary>
    public void ShowCompletion()
    {
        if (_console is null)
        {
            return;
        }

        SyncCaret();
        var result = _console.Complete();
        if (result.Items.Count == 0)
        {
            return;
        }

        _completion = new CompletionWindow(_editor.TextArea)
        {
            StartOffset = result.ReplaceStart,
            EndOffset = result.ReplaceStart + result.ReplaceLength,
        };
        foreach (var item in result.Items.Take(200))
        {
            _completion.CompletionList.CompletionData.Add(new CompletionData(item));
        }

        _completion.Show();
    }

    private void OnResultsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildResultTabs();

    /// <summary>One tab per result set before the Output tab.</summary>
    private void RebuildResultTabs()
    {
        var output = _tabs.Items.OfType<TabItem>().Last();
        _tabs.Items.Clear();
        foreach (var result in _console?.Results ?? [])
        {
            var tab = new TabItem { Header = result.Title, Tag = result, Content = ResultContent(result) };
            result.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ResultTabViewModel.Buffer))
                {
                    tab.Content = ResultContent(result);
                }
            };
            _tabs.Items.Add(tab);
        }

        _tabs.Items.Add(output);
        _tabs.SelectedIndex = 0;
    }

    private Control ResultContent(ResultTabViewModel result) => result.Buffer is null ? BuildGrid(result) : BuildEditableGrid(result);

    /// <summary>An editable result: the grid of the data editor, with Submit and Revert above it while edits are pending.</summary>
    private Control BuildEditableGrid(ResultTabViewModel result)
    {
        var buffer = result.Buffer!;
        var grid = new DataGrid
        {
            ItemsSource = result.GridRows,
            CanUserReorderColumns = true,
            CanUserResizeColumns = true,
            CanUserSortColumns = false,
            SelectionMode = DataGridSelectionMode.Extended,
            GridLinesVisibility = DataGridGridLinesVisibility.All,
            HeadersVisibility = DataGridHeadersVisibility.All,
            RowHeight = 24,
            FontFamily = (FontFamily?)Application.Current?.FindResource("DudeEditorFontFamily") ?? FontFamily.Default,
        };
        AutomationProperties.SetName(grid, result.Title);
        foreach (var column in buffer.Columns)
        {
            grid.Columns.Add(EditableGrid.Column(column, buffer.IsReadOnly(column.Ordinal), result.Columns[column.Ordinal].Name));
        }

        grid.LoadingRow += (_, e) => EditableGrid.StyleRow(e.Row);
        grid.KeyDown += (_, e) =>
        {
            var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
            if (e.Source is TextBox)
            {
                return;
            }

            if (e.Key == Key.Delete)
            {
                buffer.Delete(grid.SelectedItems.OfType<GridRow>().Select(r => r.Row).ToList());
                e.Handled = true;
            }
            else if (e.Key == Key.Z && ctrl)
            {
                buffer.Undo();
                e.Handled = true;
            }
        };

        var submit = new Button { Content = Localization.Loc.Instance["Table.Submit"], Classes = { "accent" }, Command = _console!.SubmitResultCommand, CommandParameter = result };
        var revert = new Button { Content = Localization.Loc.Instance["Table.RevertAll"], Command = _console.RevertResultCommand, CommandParameter = result };
        AutomationProperties.SetName(submit, Localization.Loc.Instance["Table.Submit"]);
        AutomationProperties.SetName(revert, Localization.Loc.Instance["Table.RevertAll"]);
        var bar = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 4), Children = { submit, revert } };
        bar.Bind(IsVisibleProperty, new Binding(nameof(ResultTabViewModel.HasChanges)) { Source = result });
        DockPanel.SetDock(bar, Avalonia.Controls.Dock.Top);
        return new DockPanel { Children = { bar, grid } };
    }

    private static DataGrid BuildGrid(ResultTabViewModel result)
    {
        var grid = new DataGrid
        {
            ItemsSource = result.Rows,
            IsReadOnly = true,
            CanUserReorderColumns = true,
            CanUserResizeColumns = true,
            CanUserSortColumns = false,
            GridLinesVisibility = DataGridGridLinesVisibility.All,
            HeadersVisibility = DataGridHeadersVisibility.All,
            RowHeight = 24,
            FontFamily = (FontFamily?)Application.Current?.FindResource("DudeEditorFontFamily") ?? FontFamily.Default,
        };
        AutomationProperties.SetName(grid, result.Title);
        for (var i = 0; i < result.Columns.Count; i++)
        {
            var column = result.Columns[i];
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = column.Name,
                Binding = new Binding($"[{i}]") { Converter = CellText.Instance, Mode = BindingMode.OneWay },
            });
        }

        return grid;
    }

    /// <summary>NULL shows as "NULL"; everything else as its text.</summary>
    private sealed class CellText : IValueConverter
    {
        public static readonly CellText Instance = new();

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
        {
            null => "NULL",
            byte[] bytes => "0x" + System.Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 64))),
            IFormattable f => f.ToString(null, CultureInfo.CurrentCulture),
            _ => value.ToString(),
        };

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private sealed class CompletionData(CompletionItem item) : ICompletionData
    {
        public IImage? Image => null;

        public string Text => item.Label;

        public object Content => item.Label;

        public object? Description => item.Detail ?? item.Kind.ToString();

        public double Priority => -item.Rank;

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
            textArea.Document.Replace(completionSegment, item.InsertText);
    }

    /// <summary>Colours SQL with DUDE's own lexer, so highlighting follows the dialect exactly.</summary>
    private sealed class SqlColorizer(SqlDialect dialect) : DocumentColorizingTransformer
    {
        private static readonly IBrush Keyword = new SolidColorBrush(Color.Parse("#4F8FE8"));
        private static readonly IBrush Text = new SolidColorBrush(Color.Parse("#5FA35F"));
        private static readonly IBrush Number = new SolidColorBrush(Color.Parse("#C9853B"));
        private static readonly IBrush Comment = new SolidColorBrush(Color.Parse("#8A8A8A"));
        private static readonly IBrush Special = new SolidColorBrush(Color.Parse("#B26ADB"));
        private IReadOnlyList<Token> _tokens = [];
        private ITextSourceVersion? _version;

        protected override void ColorizeLine(DocumentLine line)
        {
            var document = CurrentContext.Document;
            if (_version is null || !document.Version.Equals(_version))
            {
                _tokens = SqlLexer.Tokenize(document.Text, dialect);
                _version = document.Version;
            }

            foreach (var token in _tokens)
            {
                if (token.End <= line.Offset || token.Start >= line.EndOffset)
                {
                    continue;
                }

                var brush = token.Kind switch
                {
                    TokenKind.Keyword => Keyword,
                    TokenKind.String => Text,
                    TokenKind.Number => Number,
                    TokenKind.LineComment or TokenKind.BlockComment => Comment,
                    TokenKind.Parameter or TokenKind.Variable or TokenKind.QuotedIdentifier => Special,
                    _ => null,
                };
                if (brush is null)
                {
                    continue;
                }

                var italic = token.Kind is TokenKind.LineComment or TokenKind.BlockComment;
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
}
