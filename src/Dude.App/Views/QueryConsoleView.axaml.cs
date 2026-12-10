using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using Dude.App.Controls;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Settings;
using Dude.Sdk.Dialects;
using Dude.Sql.Completion;
using Dude.Sql.Editing;
using Dude.Sql.Lexing;
using Dude.Tools.Export;

namespace Dude.App.Views;

public sealed partial class QueryConsoleView : UserControl
{
    private readonly TextEditor _editor;
    private readonly TabControl _tabs;
    private readonly List<TabItem> _fixedTabs;
    private readonly StatementMargin _margin;
    private readonly ConsoleDecorations _decorations;
    private readonly SearchPanel _search;
    private QueryConsoleViewModel? _console;
    private FoldingManager? _folding;
    private bool _syncing;
    private CompletionWindow? _completion;

    public QueryConsoleView()
    {
        AvaloniaXamlLoader.Load(this);
        _editor = this.FindControl<TextEditor>("Editor")!;
        _tabs = this.FindControl<TabControl>("ResultTabs")!;
        _fixedTabs = [.. _tabs.Items.OfType<TabItem>()];
        _search = SearchPanel.Install(_editor);
        _margin = new StatementMargin(this);
        _editor.TextArea.LeftMargins.Insert(0, _margin);
        _decorations = new ConsoleDecorations(this);
        _editor.TextArea.TextView.BackgroundRenderers.Add(_decorations);
        InstallEditorExtras();
        InstallTextTools();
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
                UpdateFoldings();
            }
        };
        _editor.TextArea.Caret.PositionChanged += (_, _) => SyncCaret();
        _editor.TextArea.SelectionChanged += (_, _) => SyncCaret();
        _editor.TextArea.GotFocus += (_, _) => SetFocused(true);
        _editor.TextArea.LostFocus += (_, _) => SetFocused(false);
        _editor.TextArea.TextEntering += OnTextEntering;
        _editor.TextArea.TextEntered += OnTextEntered;
        _editor.PointerHover += (_, e) => ShowQuickInfo(e.GetPosition(_editor.TextArea.TextView));
        _editor.PointerHoverStopped += (_, _) => CloseQuickInfo();
        _editor.TextArea.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        _editor.TextArea.AddHandler(PointerPressedEvent, OnEditorPointerPressed, RoutingStrategies.Tunnel);
        _editor.AddHandler(PointerWheelChangedEvent, OnEditorWheel, RoutingStrategies.Tunnel);
        _editor.Document.Changed += (_, e) => _console?.RememberEdit(e.Offset + e.InsertionLength);
        DragDrop.SetAllowDrop(_editor.TextArea, true);
        _editor.TextArea.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        _editor.TextArea.AddHandler(DragDrop.DropEvent, OnDrop);
        var log = this.FindControl<ListBox>("LogList")!;
        log.SelectionChanged += (_, _) =>
        {
            if (log.SelectedItem is ConsoleLogRow row)
            {
                _console?.GoToLog(row);
            }
        };
        var output = this.FindControl<ListBox>("OutputList")!;
        output.DoubleTapped += (_, _) => _console!.GoToOutput(output.SelectedItem as string);
        this.FindControl<ContextMenu>("EditorMenu")!.Opening += OnEditorMenuOpening;
        this.FindControl<ComboBox>("CompareWith")!.DropDownOpened += (_, _) => _console?.RefreshCompareChoices();
        var schemas = this.FindControl<ListBox>("SchemaList")!;
        schemas.SelectionChanged += (_, _) =>
        {
            if (schemas.SelectedItem is ConsoleSchemaChoice choice)
            {
                _console?.PickSchema(choice);
                this.FindControl<Button>("SchemaButton")!.Flyout!.Hide(); // the button's flyout holds the list
            }
        };
        // The line command buttons of the toolbar act on the editor's selected lines, as its menu does.
        foreach (var button in new[] { "CommentLinesButton", "UncommentLinesButton", "IndentLinesButton", "OutdentLinesButton" }.Select(n => this.FindControl<Button>(n)!))
        {
            button.Click += (_, _) =>
            {
                if (_console is { } console)
                {
                    console.IsEditorFocused = true;
                    console.Services.Commands.TryExecute((string)button.Tag!);
                    _editor.TextArea.Focus();
                }
            };
        }

        foreach (var item in this.FindControl<ContextMenu>("EditorMenu")!.Items.OfType<MenuItem>().SelectMany(m => m.Items.OfType<MenuItem>().Prepend(m)).Where(m => m.Tag is string))
        {
            item.Click += (_, _) =>
            {
                // The menu took the focus from the editor it belongs to: its editor commands still apply there.
                if (_console is { } console)
                {
                    console.IsEditorFocused = true;
                    console.Services.Commands.TryExecute((string)item.Tag!);
                    _editor.TextArea.Focus();
                }
            };
        }
    }

    /// <summary>Where the editor was right-clicked (null off the text).</summary>
    private int? _menuOffset;

    /// <summary>Puts spelling fixes for the word under the pointer (or the caret) at the top of the editor's menu.</summary>
    private void OnEditorMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var menu = (ContextMenu)sender!;
        foreach (var old in menu.Items.OfType<Control>().Where(c => c.Classes.Contains("spelling")).ToList())
        {
            menu.Items.Remove(old);
        }

        if (_console is not { } console || (console.MisspellingAt(_menuOffset) ?? console.MisspellingAt()) is not { } word)
        {
            return;
        }

        var items = new List<Control>();
        foreach (var suggestion in QueryConsoleViewModel.SpellingSuggestions(word))
        {
            items.Add(SpellingItem(suggestion, () => console.FixSpelling(word, suggestion)));
        }

        if (items.Count == 0)
        {
            items.Add(new MenuItem { Header = Loc.Instance["Console.NoSuggestions"], IsEnabled = false, Classes = { "spelling" } });
        }

        items.Add(SpellingItem(Loc.Instance.Format("Console.AddToDictionary", word.Word), () => console.AddToDictionary(word)));
        items.Add(SpellingItem(Loc.Instance.Format("Console.IgnoreWord", word.Word), () => console.IgnoreSpelling(word)));
        items.Add(new Separator { Classes = { "spelling" } });
        for (var i = 0; i < items.Count; i++)
        {
            menu.Items.Insert(i, items[i]);
        }

        _menuOffset = null;
    }

    private MenuItem SpellingItem(string header, Action act)
    {
        var item = new MenuItem { Header = header, Classes = { "spelling" } };
        item.Click += (_, _) =>
        {
            act();
            _editor.TextArea.Focus();
        };
        return item;
    }

    internal QueryConsoleViewModel? Console => _console;

    private EditorSettings EditorOptions => _console?.Services.Settings.Current.Editor ?? new EditorSettings();

    /// <summary>Shown again (another tab was in front): paint with the syntax colours in use now.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _editor.TextArea.TextView.Redraw();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_console is not null)
        {
            _console.PropertyChanged -= OnConsoleChanged;
            _console.Results.CollectionChanged -= OnResultsChanged;
            _console.CaretRequested -= OnCaretRequested;
            _console.CopyRequested -= OnCopyRequested;
            _console.OutputRequested -= OnOutputRequested;
            _console.EditRequested -= OnEditRequested;
            _console.EditorActionRequested -= OnEditorAction;
            _console.Bookmarks.CollectionChanged -= OnBookmarksChanged;
            _console.ExtraCarets.CollectionChanged -= OnCaretsChanged;
            _console.Services.Settings.Changed -= OnSettingsChanged;
            _console.DetachRequested -= OnDetachRequested;
            _console.FocusResultsRequested -= OnFocusResults;
            _console.SnippetInsertRequested -= OnSnippetInsert;
            _console.ProblemsRequested -= OnProblemsRequested;
            _console.QuickInfoRequested -= OnQuickInfoRequested;
            UnregisterTextTools(_console.Id);
            Unwatch(_watched.Keys.ToList()); // a result of the console that left does not draw on this view any more
        }

        _console = DataContext as QueryConsoleViewModel;
        if (_console is null)
        {
            return;
        }

        _syncing = true;
        _editor.Text = _console.Text;
        _syncing = false;
        RegisterTextTools(_console.Id);
        _editor.TextArea.TextView.LineTransformers.Clear();
        _editor.TextArea.TextView.LineTransformers.Add(new SqlColorizer(_console.Dialect));
        _console.PropertyChanged += OnConsoleChanged;
        _console.Results.CollectionChanged += OnResultsChanged;
        _console.CaretRequested += OnCaretRequested;
        _console.CopyRequested += OnCopyRequested;
        _console.OutputRequested += OnOutputRequested;
        _console.EditRequested += OnEditRequested;
        _console.EditorActionRequested += OnEditorAction;
        _console.Bookmarks.CollectionChanged += OnBookmarksChanged;
        _console.ExtraCarets.CollectionChanged += OnCaretsChanged;
        _console.Services.Settings.Changed += OnSettingsChanged;
        _console.DetachRequested += OnDetachRequested;
        _console.FocusResultsRequested += OnFocusResults;
        _console.SnippetInsertRequested += OnSnippetInsert;
        _console.ProblemsRequested += OnProblemsRequested;
        _console.QuickInfoRequested += OnQuickInfoRequested;
        ApplyEditorSettings();
        ApplyEditorView();
        ApplyLayout();
        RebuildResultTabs();
        UpdateFoldings();
    }

    /// <summary>Word wrap and zoom of this console's editor: its font size follows Settings times its own zoom.</summary>
    private void ApplyEditorView()
    {
        var console = _console!;
        _editor.WordWrap = console.WordWrap;
        var zoom = console.EditorZoom;
        _editor.Bind(TextEditor.FontSizeProperty, _editor.GetResourceObservable("DudeEditorFontSize", size => size is double points ? points * zoom : 13 * zoom));
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        ApplyEditorSettings();
        _console?.RefreshLook();
        _editor.TextArea.TextView.Redraw(); // the syntax colours may have changed
    });

    /// <summary>Alt with the wheel scrolls faster (Settings > Editor: fast scroll multiplier).</summary>
    private void OnEditorWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt) && EditorOptions.FastScrollMultiplier > 1)
        {
            var lines = e.Delta.Y * 3 * EditorOptions.FastScrollMultiplier;
            var scroller = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(_editor).OfType<ScrollViewer>().First();
            scroller.Offset = new Vector(scroller.Offset.X, Math.Max(0, scroller.Offset.Y - (lines * _editor.TextArea.TextView.DefaultLineHeight)));
            e.Handled = true;
        }
    }

    /// <summary>Whitespace, column guide and tab options from Settings > Editor.</summary>
    private void ApplyEditorSettings()
    {
        var settings = EditorOptions;
        var options = _editor.Options;
        options.ShowSpaces = options.ShowTabs = options.ShowEndOfLine = settings.ShowWhitespace;
        options.ShowColumnRulers = settings.ColumnGuide > 0;
        options.ColumnRulerPositions = settings.ColumnGuide > 0 ? [settings.ColumnGuide] : [80];
        options.ConvertTabsToSpaces = settings.TabInsertsSpaces;
        options.IndentationSize = Math.Clamp(settings.TabSize, 1, 16);
        options.HighlightCurrentLine = false;
        options.EnableVirtualSpace = settings.VirtualSpace;
        if (_editor.ShowLineNumbers != settings.ShowLineNumbers)
        {
            _editor.ShowLineNumbers = settings.ShowLineNumbers;
        }

        _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        ApplyScrollMap();
    }

    private void OnConsoleChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(QueryConsoleViewModel.Text) when !_syncing && _console!.Text != _editor.Text:
                _syncing = true;
                _editor.Text = _console.Text;
                _syncing = false;
                UpdateFoldings();
                break;
            case nameof(QueryConsoleViewModel.Dangers) or nameof(QueryConsoleViewModel.Misspellings) or nameof(QueryConsoleViewModel.Timings) or nameof(QueryConsoleViewModel.CurrentStatement)
                or nameof(QueryConsoleViewModel.Problems):
                _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
                _margin.InvalidateVisual();
                UpdateMap();
                break;
            case nameof(QueryConsoleViewModel.Signature):
                ShowSignature();
                break;
            case nameof(QueryConsoleViewModel.WordWrap) or nameof(QueryConsoleViewModel.EditorZoom):
                ApplyEditorView();
                break;
            case nameof(QueryConsoleViewModel.Dialect):
                // Connected (or disconnected): the server's version and sql_mode change how the text reads.
                _editor.TextArea.TextView.LineTransformers.Clear();
                _editor.TextArea.TextView.LineTransformers.Add(new SqlColorizer(_console!.Dialect));
                _editor.TextArea.TextView.Redraw();
                UpdateFoldings();
                break;
            case nameof(QueryConsoleViewModel.ShowInsertEditor) when _console!.ShowInsertEditor:
                this.FindControl<ContentControl>("InsertGridHost")!.Content = InsertGrid(_console);
                break;
            case nameof(QueryConsoleViewModel.ResultsVisible) or nameof(QueryConsoleViewModel.ResultsMaximized) or nameof(QueryConsoleViewModel.ResultsBeside):
                ApplyLayout();
                break;
            case nameof(QueryConsoleViewModel.InlineResults):
                UpdateInlineResults(_console!);
                break;
            case nameof(QueryConsoleViewModel.RunningLine):
                _margin.InvalidateVisual();
                break;
            case nameof(QueryConsoleViewModel.ResultLayout):
                RebuildResultTabs();
                break;
            case nameof(QueryConsoleViewModel.SelectedResult) when _console!.SelectedResult is { } result:
                if (_tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Tag == result) is { } tab)
                {
                    _tabs.SelectedItem = tab;
                }

                break;
        }
    }

    private void OnBookmarksChanged(object? sender, NotifyCollectionChangedEventArgs e) => _margin.InvalidateVisual();

    private void OnCaretsChanged(object? sender, NotifyCollectionChangedEventArgs e) => _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);

    private void SetFocused(bool focused)
    {
        if (_console is not null)
        {
            _console.IsEditorFocused = focused || _editor.TextArea.IsKeyboardFocusWithin;
        }
    }

    private void SyncCaret()
    {
        if (_console is null)
        {
            return;
        }

        _console.SelectionStart = _editor.SelectionStart;
        _console.SelectionLength = _editor.SelectionLength;
        _console.Caret = _editor.CaretOffset;
        _console.FollowParameterInfo();
        CloseQuickInfo();
        _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    // ---- Code insight: quick info and parameter info ----------------------------------------------

    /// <summary>Quick info about the name at a point of the text (hovered).</summary>
    internal void ShowQuickInfo(Point point)
    {
        var textView = _editor.TextArea.TextView;
        if (textView.GetPositionFloor(point + textView.ScrollOffset) is { } position)
        {
            ShowQuickInfoAt(_editor.Document.GetOffset(position.Location), point);
        }
    }

    /// <summary>Quick info goes away when the pointer moves on, a key is pressed or the caret moves.</summary>
    private void CloseQuickInfo() => this.FindControl<Popup>("QuickInfoPopup")!.IsOpen = false;

    private void OnQuickInfoRequested(object? sender, int offset)
    {
        var textView = _editor.TextArea.TextView;
        var location = _editor.Document.GetLocation(offset);
        var at = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineBottom) - textView.ScrollOffset;
        ShowQuickInfoAt(offset, at);
    }

    private void ShowQuickInfoAt(int offset, Point at)
    {
        var popup = this.FindControl<Popup>("QuickInfoPopup")!;
        if (_console!.QuickInfoText(offset) is not { } text)
        {
            popup.IsOpen = false;
            return;
        }

        this.FindControl<SelectableTextBlock>("QuickInfoText")!.Text = text;
        popup.Placement = PlacementMode.AnchorAndGravity;
        popup.PlacementAnchor = PopupAnchor.TopLeft;
        popup.PlacementGravity = PopupGravity.BottomRight;
        popup.PlacementRect = new Rect(at + new Vector(_editor.TextArea.LeftMargins.Sum(m => m.Bounds.Width), 0), new Size(1, 1));
        popup.IsOpen = true;
    }

    /// <summary>Shows (or hides) the parameter info of the console: the signatures, the current parameter in bold, under the caret.</summary>
    private void ShowSignature()
    {
        var popup = this.FindControl<Popup>("SignaturePopup")!;
        if (_console!.Signature is not { } help)
        {
            popup.IsOpen = false;
            return;
        }

        var block = this.FindControl<SelectableTextBlock>("SignatureText")!;
        block.Inlines = [];
        foreach (var (signature, n) in help.Signatures.Select((s, n) => (s, n)))
        {
            if (n > 0)
            {
                block.Inlines.Add(new LineBreak());
            }

            block.Inlines.Add(new Run(signature.Head));
            for (var i = 0; i < signature.Parameters.Count; i++)
            {
                block.Inlines.Add(new Run((i > 0 ? ", " : string.Empty)));
                block.Inlines.Add(new Run(signature.Parameters[i]) { FontWeight = i == help.Parameter ? FontWeight.Bold : FontWeight.Normal });
            }

            block.Inlines.Add(new Run(signature.Tail));
        }

        var textView = _editor.TextArea.TextView;
        var at = textView.GetVisualPosition(new TextViewPosition(_editor.Document.GetLocation(_editor.CaretOffset)), VisualYPosition.LineBottom) - textView.ScrollOffset;
        popup.Placement = PlacementMode.AnchorAndGravity;
        popup.PlacementAnchor = PopupAnchor.TopLeft;
        popup.PlacementGravity = PopupGravity.BottomRight;
        popup.PlacementRect = new Rect(at + new Vector(_editor.TextArea.LeftMargins.Sum(m => m.Bounds.Width), 0), new Size(1, 1));
        popup.IsOpen = true;
    }

    private void OnCaretRequested(object? sender, (int Start, int Length) target)
    {
        var start = Math.Clamp(target.Start, 0, _editor.Document.TextLength);
        var length = Math.Clamp(target.Length, 0, _editor.Document.TextLength - start);
        _editor.Select(start, length);
        _editor.CaretOffset = start + length;
        _editor.TextArea.Caret.BringCaretToView();
        _editor.TextArea.Focus();
        SyncCaret();
    }

    private void OnEditRequested(object? sender, ConsoleEdit edit)
    {
        _editor.Document.Replace(edit.Start, edit.Length, edit.Text);
        OnCaretRequested(this, (edit.SelectionStart, edit.SelectionLength));
    }

    private async void OnCopyRequested(object? sender, string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text).ConfigureAwait(true);
        }
    }

    private void OnOutputRequested(object? sender, EventArgs e) => _tabs.SelectedItem = _fixedTabs[0];

    private void OnProblemsRequested(object? sender, EventArgs e) => _tabs.SelectedItem = this.FindControl<TabItem>("ProblemsTab");

    /// <summary>A snippet picked in the snippet panel: expanded in place of the selection, its fields ready for Tab.</summary>
    private void OnSnippetInsert(object? sender, SqlTemplate template)
    {
        _editor.TextArea.Focus();
        ExpandTemplate(template, _editor.SelectionStart, _editor.SelectionLength, _editor.SelectedText);
    }

    private void OnEditorAction(object? sender, EditorAction action)
    {
        if (action == EditorAction.Find)
        {
            _search.Open();
        }
        else if (action == EditorAction.Undo)
        {
            _editor.Undo();
        }
        else if (action == EditorAction.CompleteWord)
        {
            SyncCaret();
            if (!_console!.CompleteWord())
            {
                ShowCompletion();
            }
        }
        else
        {
            ShowCompletion(templatesOnly: action is EditorAction.Templates or EditorAction.Surround, surround: action == EditorAction.Surround);
        }
    }

    /// <summary>The Vim name of a key: a letter or digit (Shift for capitals), "$", or "Escape"; null for others (arrows still work).</summary>
    private static string? VimKeyOf(KeyEventArgs e)
    {
        var shift = e.KeyModifiers == KeyModifiers.Shift;
        if (e.KeyModifiers != KeyModifiers.None && !shift)
        {
            return null;
        }

        return e.Key switch
        {
            Key.Escape => "Escape",
            >= Key.A and <= Key.Z => shift ? e.Key.ToString() : e.Key.ToString().ToLowerInvariant(),
            Key.D4 when shift => "$",
            Key.D0 when !shift => "0",
            _ => null,
        };
    }

    private static bool Clear(QueryConsoleViewModel console)
    {
        console.ClearCarets();
        return true;
    }

    /// <summary>Alt+click adds a caret; a plain click leaves only the editor's own.</summary>
    private void OnEditorPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(_editor.TextArea).Properties.IsRightButtonPressed)
        {
            var view = _editor.TextArea.TextView;
            _menuOffset = view.GetPosition(e.GetPosition(view) + view.ScrollOffset) is { } at ? _editor.Document.GetOffset(at.Location) : null;
        }

        if (_console is null || !e.GetCurrentPoint(_editor.TextArea).Properties.IsLeftButtonPressed || StartTextDrag(e))
        {
            return;
        }

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            _console.ClearCarets();
            return;
        }

        var textView = _editor.TextArea.TextView;
        if (textView.GetPositionFloor(e.GetPosition(textView) + textView.ScrollOffset) is { } position)
        {
            _console.AddCaret(_editor.Document.GetOffset(position.Location));
            e.Handled = true;
        }
    }

    private static void OnDragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(ExplorerToolView.NodeFormat) is { } key && key.StartsWith("object:", StringComparison.Ordinal))
        {
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else if (IsTextDrag(e))
        {
            e.DragEffects = e.DataTransfer.Contains(TextDragFormat) && !e.KeyModifiers.HasFlag(KeyModifiers.Control) ? DragDropEffects.Move : DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    /// <summary>
    /// An explorer object dropped on the editor inserts its qualified name where it was dropped, or a SELECT of it
    /// when Ctrl is held. The explorer's drag key of an object is "object:{data source id}:{qualified name}".
    /// </summary>
    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (DropText(e))
        {
            return;
        }

        if (e.DataTransfer.TryGetValue(ExplorerToolView.NodeFormat) is not { } key || key.Split(':', 3) is not ["object", _, var name])
        {
            return;
        }

        var position = _editor.TextArea.TextView.GetPosition(e.GetPosition(_editor.TextArea.TextView) + _editor.TextArea.TextView.ScrollOffset);
        var offset = position is { } at ? _editor.Document.GetOffset(at.Location) : _editor.CaretOffset;
        var text = e.KeyModifiers.HasFlag(KeyModifiers.Control) ? $"SELECT * FROM {name};" : name;
        _editor.Document.Insert(offset, text);
        _editor.CaretOffset = offset + text.Length;
        e.Handled = true;
    }

    /// <summary>Keys of the editor that are not commands: Tab after a template's name, paste without program-code quoting.</summary>
    private async void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        // Copies and cuts go on the clipboard stack (Ctrl+Shift+V pastes from it).
        if (_console is not null && e.KeyModifiers == KeyModifiers.Control && e.Key is Key.C or Key.X or Key.Insert)
        {
            _console.RememberCopy(_editor.SelectedText);
        }

        CloseQuickInfo();
        if (_console is { Signature: not null } shown && e.Key == Key.Escape)
        {
            shown.HideParameterInfo();
            e.Handled = true;
            return;
        }

        if (_console is { VimEnabled: true } vim && VimKeyOf(e) is { } vimKey && (vim.Vim.Mode != VimMode.Insert || vimKey == "Escape") && vim.VimKey(vimKey))
        {
            e.Handled = true;
            return;
        }

        if (_console is { ExtraCarets.Count: > 0 } multi && e.KeyModifiers == KeyModifiers.None && e.Key is Key.Back or Key.Delete or Key.Escape)
        {
            e.Handled = e.Key == Key.Escape ? Clear(multi) : multi.DeleteAtCarets(backward: e.Key == Key.Back);
            return;
        }

        if (_console is not null && e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None && _editor.SelectionLength == 0
            && SqlTemplates.AtCaret(_editor.Text, _editor.CaretOffset, _console.Templates) is { } found)
        {
            ExpandTemplate(found.Template, found.Start, _editor.CaretOffset - found.Start, string.Empty);
            e.Handled = true;
            return;
        }

        if (_console is null || e.Key != Key.V || e.KeyModifiers != KeyModifiers.Control || !EditorOptions.StripCodeOnPaste
            || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        e.Handled = true;
        var text = await clipboard.TryGetTextAsync().ConfigureAwait(true) ?? string.Empty;
        var stripped = SqlEditing.StripCode(text);
        _editor.Document.Replace(_editor.SelectionStart, _editor.SelectionLength, stripped);
    }

    /// <summary>Typing over a closing bracket or quote steps over it; Enter inside a string splits it.</summary>
    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        // Vim's normal and visual modes type nothing.
        if (_console is { VimEnabled: true } vim && vim.Vim.Mode != VimMode.Insert)
        {
            e.Handled = true;
            return;
        }

        if (_console is not null && e.Text is { Length: > 0 } text && _console.TypeAtCarets(text))
        {
            e.Handled = true;
            return;
        }

        // AvalonEdit raises text input only for non-empty text.
        if (_console is null || e.Text!.Length != 1)
        {
            return;
        }

        var typed = e.Text;

        var document = _editor.Document;
        var caret = _editor.CaretOffset;
        if (EditorOptions.AutoCloseBrackets && typed[0] is ')' or ']' or '\'' or '"' && caret < document.TextLength && document.GetCharAt(caret) == typed[0] && _editor.SelectionLength == 0)
        {
            _editor.CaretOffset = caret + 1;
            e.Handled = true;
        }
        else if (typed == "\n" && EditorOptions.SplitStringsOnEnter
                 && SqlEditing.SplitString(document.Text, caret, _console.Dialect, Indent(document.GetLineByOffset(caret))) is { } split)
        {
            document.Insert(caret, split);
            e.Handled = true;
        }
    }

    /// <summary>Parameter info on ( and , in a call; completion while a name is typed (when the settings say so).</summary>
    private void FollowTyping(QueryConsoleViewModel console, string typed)
    {
        var options = EditorOptions;
        SyncCaret();
        if (typed is "(" or "," && options.ParameterInfoOnTyping)
        {
            console.ShowParameterInfo();
        }

        var opens = typed == "." || (char.IsLetter(typed[0]) && SqlEditing.WordAt(_editor.Text, _editor.CaretOffset).GetValueOrDefault().Length == 2);
        if (options.CompletionOnTyping && opens && _completion is not { IsOpen: true })
        {
            ShowCompletion();
        }
    }

    /// <summary>Closing brackets and quotes; on Enter, re-cased keywords and the END of an opened block.</summary>
    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        // AvalonEdit raises text input only for non-empty text.
        if (_console is null || e.Text!.Length != 1)
        {
            return;
        }

        var typed = e.Text;

        // After the closing bracket or quote below goes in.
        var console = _console;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => FollowTyping(console, typed));

        var document = _editor.Document;
        var caret = _editor.CaretOffset;
        var settings = EditorOptions;
        var closing = typed[0] switch { '(' => ")", '[' => "]", '\'' => "'", '"' => "\"", _ => null };
        if (closing is not null && settings.AutoCloseBrackets && (caret == document.TextLength || char.IsWhiteSpace(document.GetCharAt(caret)) || document.GetCharAt(caret) is ')' or ',' or ';'))
        {
            // A quote only opens a string at the start of a value, not inside a word (it's, don't).
            if (typed[0] is not ('\'' or '"') || caret < 2 || !char.IsLetterOrDigit(document.GetCharAt(caret - 2)))
            {
                document.Insert(caret, closing);
                _editor.CaretOffset = caret;
            }
        }
        else if (typed == "\n")
        {
            var previous = document.GetLineByOffset(caret).PreviousLine!; // Enter just made the line before

            if (settings.KeywordCaseOnEnter)
            {
                var text = document.GetText(previous);
                var recased = SqlEditing.Recase(text, _console.Dialect, (_console.Source.CodeStyle ?? _console.Services.Settings.Current.CodeStyle.ToFormatOptions()).KeywordCase);
                if (recased != text)
                {
                    document.Replace(previous.Offset, previous.Length, recased);
                }
            }

            if (settings.CloseBlocksOnEnter && SqlEditing.BlockEnd(document.GetText(previous)) is { } end)
            {
                var indent = Indent(previous);
                var at = _editor.CaretOffset;
                document.Insert(at, "\n" + indent + end);
                _editor.CaretOffset = at;
            }
        }
    }

    private string Indent(DocumentLine line)
    {
        var text = _editor.Document.GetText(line);
        return text[..(text.Length - text.TrimStart().Length)];
    }

    /// <summary>Folds every statement and block comment that spans several lines.</summary>
    private void UpdateFoldings()
    {
        var console = _console!; // only called while a console is shown
        _folding ??= FoldingManager.Install(_editor.TextArea);
        var text = _editor.Text;
        var folds = console.Outline
            .Where(o => o.End <= text.Length && text.AsSpan(o.Start, o.End - o.Start).Contains('\n'))
            .Select(o => new NewFolding(o.Start, o.End) { Name = o.Label.Length > 40 ? o.Label[..40] + "…" : o.Label })
            .Concat(SqlLexer.Tokenize(text, console.Dialect)
                .Where(t => t.Kind == TokenKind.BlockComment && t.Text.Contains('\n', StringComparison.Ordinal))
                .Select(t => new NewFolding(t.Start, t.End) { Name = "/* … */" }))
            .OrderBy(f => f.StartOffset)
            .ToList();
        _folding.UpdateFoldings(folds, -1);
    }

    /// <summary>
    /// Inserts a live template: its fields become placeholders the user steps through with Tab (repeated fields
    /// change together), and the caret ends at $END$.
    /// </summary>
    private void ExpandTemplate(SqlTemplate template, int start, int length, string selection)
    {
        var snippet = new AvaloniaEdit.Snippets.Snippet();
        var fields = new Dictionary<string, AvaloniaEdit.Snippets.SnippetReplaceableTextElement>(StringComparer.Ordinal);
        foreach (var part in SqlTemplates.Parse(template.Body, _console!.TemplateContext))
        {
            snippet.Elements.Add(part.Kind switch
            {
                TemplatePartKind.Field when fields.TryGetValue(part.Text, out var first) => new AvaloniaEdit.Snippets.SnippetBoundElement { TargetElement = first },
                TemplatePartKind.Field => fields[part.Text] = new AvaloniaEdit.Snippets.SnippetReplaceableTextElement { Text = part.Text },
                TemplatePartKind.End => new AvaloniaEdit.Snippets.SnippetCaretElement(),
                TemplatePartKind.Selection => new AvaloniaEdit.Snippets.SnippetTextElement { Text = selection },
                _ => new AvaloniaEdit.Snippets.SnippetTextElement { Text = part.Text },
            });
        }

        _editor.Document.Replace(start, length, string.Empty);
        _editor.Select(start, 0);
        _editor.CaretOffset = start;
        snippet.Insert(_editor.TextArea);
    }

    /// <summary>Opens the completion list at the caret (or only the live templates).</summary>
    public void ShowCompletion(bool templatesOnly = false, bool surround = false)
    {
        if (_console is null)
        {
            return;
        }

        SyncCaret();
        var result = templatesOnly ? new CompletionResult([], _editor.CaretOffset, 0) : _console.Complete();
        var prefixStart = SqlEditing.WordAt(_editor.Text, _editor.CaretOffset) is { } word && word.Start + word.Length == _editor.CaretOffset ? word.Start : _editor.CaretOffset;
        var selection = _editor.SelectedText;
        var templates = _console.Templates.Where(t => !surround || ScriptTemplates.Surrounds(t)).Select(t => new TemplateData(this, t, selection)).ToList();
        _completion = new CompletionWindow(_editor.TextArea)
        {
            // Surround With replaces the selection by the snippet wrapped around it.
            StartOffset = surround ? _editor.SelectionStart : templatesOnly ? prefixStart : result.ReplaceStart,
            EndOffset = surround ? _editor.SelectionStart + _editor.SelectionLength : templatesOnly ? _editor.CaretOffset : result.ReplaceStart + result.ReplaceLength,
        };
        foreach (var item in result.Items.Take(200))
        {
            _completion.CompletionList.CompletionData.Add(new CompletionData(item));
        }

        foreach (var template in templates)
        {
            _completion.CompletionList.CompletionData.Add(template);
        }

        _completion.Show();
        if (surround)
        {
            _completion.CompletionList.SelectedItem = templates.FirstOrDefault();
            return;
        }

        // Pre-select the best match of what is typed already, so Enter takes it.
        _completion.CompletionList.SelectItem(_editor.Document.GetText(result.ReplaceStart, Math.Max(0, _editor.CaretOffset - result.ReplaceStart)));
    }

    // ---- Result tabs ----------------------------------------------------------------------------

    private void OnResultsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildResultTabs();
        UpdateInlineResults(_console!);
    }

    /// <summary>The results this view follows, with its handlers on them (taken off when the result or the console goes).</summary>
    private readonly Dictionary<ResultTabViewModel, (PropertyChangedEventHandler Changed, EventHandler Masked)> _watched = [];

    private readonly List<Window> _detached = [];

    /// <summary>Windows of results the user detached from this console.</summary>
    internal IReadOnlyList<Window> DetachedWindows => _detached;

    /// <summary>
    /// One tab per result set (or plan), or one "Results" tab with all of them stacked or side by side, before the fixed
    /// tabs (Output, Log, Changes, Variables, Local history, Outline).
    /// </summary>
    private void RebuildResultTabs()
    {
        _tabs.Items.Clear();
        var results = _console?.Results.ToList() ?? [];
        Unwatch([.. _watched.Keys.Except(results)]);
        results.ForEach(Watch);
        if (_console is { ResultLayout: not ResultLayout.Tabs } console && results.Count > 0)
        {
            var all = new TabItem { Header = Loc.Instance["Console.AllResults"], Content = ResultPanel(results, console.ResultLayout == ResultLayout.SideBySide) };
            AutomationProperties.SetName(all, Loc.Instance["Console.AllResults"]);
            _tabs.Items.Add(all);
        }
        else
        {
            foreach (var result in results)
            {
                var tab = new TabItem { Header = Header(result), Tag = result, Content = ResultContent(result), ContextMenu = TabMenu(result) };
                AutomationProperties.SetName(tab, result.Title);
                ToolTip.SetTip(tab, result.Sql + "\n" + result.Summary); // what ran and how long it took
                _tabs.Items.Add(tab);
            }
        }

        foreach (var tab in _fixedTabs)
        {
            _tabs.Items.Add(tab);
        }

        // Result tabs (tagged) exist only while a console is shown.
        _tabs.SelectedItem = _tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Tag is not null && t.Tag == _console!.SelectedResult) ?? _tabs.Items[0];
    }

    private static string Header(ResultTabViewModel result) => (result.IsPinned ? "• " : string.Empty) + result.Title;

    /// <summary>The menu of a result's tab (or title): rename, pin, close it, the others or all unpinned ones, merge them all.</summary>
    private ContextMenu TabMenu(ResultTabViewModel result)
    {
        var console = _console!;
        MenuItem Item(string key, System.Windows.Input.ICommand command, object? parameter = null)
        {
            var item = new MenuItem { Header = Loc.Instance[key], Command = command, CommandParameter = parameter };
            AutomationProperties.SetName(item, Loc.Instance[key]);
            return item;
        }

        return new ContextMenu
        {
            Items =
            {
                Item("Console.RenameResult", console.RenameResultCommand, result),
                Item(result.IsPinned ? "Console.Unpin" : "Console.Pin", console.TogglePinCommand, result),
                Item("Console.Detach", console.DetachResultCommand, result),
                new Separator(),
                Item("Console.CloseResult", console.CloseResultCommand, result),
                Item("Console.CloseOtherResults", console.CloseOtherResultsCommand, result),
                Item("Console.CloseUnpinnedResults", console.CloseUnpinnedResultsCommand),
                new Separator(),
                Item("Console.MergeResults", console.MergeResultsCommand),
            },
        };
    }

    /// <summary>Follows a result's changes: a new edit buffer or revealed values rebuild it, pinning renames its tab.</summary>
    private void Watch(ResultTabViewModel result)
    {
        if (_watched.ContainsKey(result))
        {
            return;
        }

        PropertyChangedEventHandler changed = (_, e) =>
        {
            if (RedrawnBy.Contains(e.PropertyName))
            {
                Refresh(result, content: e.PropertyName is not (nameof(ResultTabViewModel.IsPinned) or nameof(ResultTabViewModel.Title)));
            }
        };
        EventHandler masked = (_, _) => Refresh(result, content: true);
        result.PropertyChanged += changed;
        result.MaskChanged += masked;
        _watched[result] = (changed, masked);
    }

    private void Unwatch(List<ResultTabViewModel> results)
    {
        foreach (var result in results)
        {
            var (changed, masked) = _watched[result];
            result.PropertyChanged -= changed;
            result.MaskChanged -= masked;
            _watched.Remove(result);
        }
    }

    /// <summary>The properties of a result that its tab shows: a change to one draws the tab again.</summary>
    private static readonly HashSet<string?> RedrawnBy =
    [
        nameof(ResultTabViewModel.Buffer), nameof(ResultTabViewModel.IsPinned), nameof(ResultTabViewModel.Title), nameof(ResultTabViewModel.ShowFieldTypes),
        nameof(ResultTabViewModel.ShowChart), nameof(ResultTabViewModel.WrapText), nameof(ResultTabViewModel.WrappedColumns),
    ];

    private void Refresh(ResultTabViewModel result, bool content)
    {
        if (_tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Tag == result) is not { } tab)
        {
            RebuildResultTabs();
            return;
        }

        tab.Header = Header(result);
        tab.ContextMenu = TabMenu(result);
        AutomationProperties.SetName(tab, result.Title);
        if (content)
        {
            tab.Content = ResultContent(result);
        }
    }

    /// <summary>All results in one grid: one above the other, or next to each other, with splitters between.</summary>
    private Grid ResultPanel(IReadOnlyList<ResultTabViewModel> results, bool sideBySide)
    {
        var grid = new Grid();
        for (var i = 0; i < results.Count; i++)
        {
            if (i > 0)
            {
                var splitter = new GridSplitter { Background = Brushes.Transparent, ResizeDirection = sideBySide ? GridResizeDirection.Columns : GridResizeDirection.Rows };
                Place(grid, splitter, (2 * i) - 1, sideBySide, GridLength.Auto, sideBySide ? 4 : double.NaN, sideBySide ? double.NaN : 4);
            }

            var title = new TextBlock { Text = Header(results[i]), FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 4, 8, 0), Background = Brushes.Transparent, ContextMenu = TabMenu(results[i]) };
            DockPanel.SetDock(title, Avalonia.Controls.Dock.Top);
            var cell = new DockPanel { ClipToBounds = true, Children = { title, ResultContent(results[i]) } };
            AutomationProperties.SetName(cell, results[i].Title);
            Place(grid, cell, 2 * i, sideBySide, new GridLength(1, GridUnitType.Star), double.NaN, double.NaN);
        }

        return grid;
    }

    private static void Place(Grid grid, Control control, int index, bool sideBySide, GridLength size, double width, double height)
    {
        if (sideBySide)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(size));
            Grid.SetColumn(control, index);
        }
        else
        {
            grid.RowDefinitions.Add(new RowDefinition(size));
            Grid.SetRow(control, index);
        }

        control.Width = width;
        control.Height = height;
        grid.Children.Add(control);
    }

    /// <summary>Moves the keyboard focus to the selected results tab.</summary>
    private void OnFocusResults(object? sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () => (_tabs.ContainerFromIndex(Math.Max(0, _tabs.SelectedIndex)) as InputElement)?.Focus(NavigationMethod.Tab),
            Avalonia.Threading.DispatcherPriority.Loaded);

    /// <summary>
    /// Places script and results: results below or beside the script, hidden, or filling the console. The question
    /// and query popups go with the results.
    /// </summary>
    private void ApplyLayout()
    {
        var console = _console!;
        var grid = this.FindControl<Grid>("ConsoleGrid")!;
        var editor = this.FindControl<Border>("EditorArea")!;
        var splitter = this.FindControl<GridSplitter>("ResultsSplitter")!;
        var results = this.FindControl<Panel>("ResultsPanel")!;
        var popups = grid.Children.Where(c => Grid.GetRow(c) is 2 or 3).ToList();
        var showResults = console.ResultsVisible;
        var showEditor = !(console.ResultsMaximized && showResults);
        var star = new GridLength(1, GridUnitType.Star);
        var none = new GridLength(0);
        if (console.ResultsBeside)
        {
            grid.RowDefinitions = [new RowDefinition(none), new RowDefinition(none), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(star)];
            grid.ColumnDefinitions = [new ColumnDefinition(showEditor ? star : none), new ColumnDefinition(showEditor && showResults ? new GridLength(4) : none), new ColumnDefinition(showResults ? star : none)];
            Grid.SetRowSpan(editor, 5);
            Grid.SetRow(splitter, 0);
            Grid.SetRowSpan(splitter, 5);
            Grid.SetColumn(splitter, 1);
            splitter.ResizeDirection = GridResizeDirection.Columns;
            Grid.SetColumn(results, 2);
            popups.ForEach(p => Grid.SetColumn(p, 2));
        }
        else
        {
            grid.RowDefinitions = [new RowDefinition(showEditor ? star : none), new RowDefinition(showEditor && showResults ? new GridLength(4) : none), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(showResults ? star : none)];
            grid.ColumnDefinitions = [new ColumnDefinition(star)];
            Grid.SetRowSpan(editor, 1);
            Grid.SetRow(splitter, 1);
            Grid.SetRowSpan(splitter, 1);
            Grid.SetColumn(splitter, 0);
            splitter.ResizeDirection = GridResizeDirection.Rows;
            Grid.SetColumn(results, 0);
            popups.ForEach(p => Grid.SetColumn(p, 0));
        }

        editor.IsVisible = showEditor;
        splitter.IsVisible = showEditor && showResults;
        results.IsVisible = showResults;
    }

    /// <summary>The editable grid of the INSERT values: one column per column of the statement.</summary>
    private static DataGrid InsertGrid(QueryConsoleViewModel console)
    {
        var grid = new DataGrid
        {
            ItemsSource = console.InsertRows,
            CanUserSortColumns = false,
            GridLinesVisibility = DataGridGridLinesVisibility.All,
            HeadersVisibility = DataGridHeadersVisibility.All,
            RowHeight = 24,
        };
        AutomationProperties.SetName(grid, Loc.Instance["Console.InsertValues"]);
        grid.Bind(DataGrid.SelectedItemProperty, new Binding(nameof(QueryConsoleViewModel.SelectedInsertRow)) { Source = console, Mode = BindingMode.TwoWay });
        for (var i = 0; i < console.InsertColumns.Count; i++)
        {
            grid.Columns.Add(new DataGridTextColumn { Header = console.InsertColumns[i], Binding = new Binding($"[{i}]") { Mode = BindingMode.TwoWay } });
        }

        return grid;
    }

    /// <summary>A detached result opens in a window of its own.</summary>
    private void OnDetachRequested(object? sender, ResultTabViewModel result)
    {
        var window = new Window { Width = 900, Height = 520, Content = ResultBody(result) };
        window.Bind(Window.TitleProperty, new Binding(nameof(ResultTabViewModel.Title)) { Source = result });
        window.Closed += (_, _) => _detached.Remove(window);
        _detached.Add(window);
        window.Show();
    }

    /// <summary>A result on its own (in its own tab or window): its plan, or its rows read-only.</summary>
    internal static Control ResultBody(ResultTabViewModel result) =>
        result.Plan is { } plan ? new PlanView { DataContext = plan } : ReadOnlyGrid(result);

    private Control ResultContent(ResultTabViewModel result)
    {
        Control body;
        if (result.Plan is { } plan)
        {
            var view = new PlanView { DataContext = plan };
            view.CopyRequested += (_, _) => _console?.CopyPlan(plan);
            view.SaveRequested += async (_, _) =>
            {
                if (_console?.SaveFile is { } ask && await ask(Loc.Instance["Plan.SavePng"], "plan.png").ConfigureAwait(true) is { Length: > 0 } file)
                {
                    PlanDiagram.SavePng(plan, file);
                    _console.Output.Add(Loc.Instance.Format("Plan.Saved", file));
                }
            };
            body = view;
        }
        else if (result.ShowFieldTypes)
        {
            body = FieldTypesGrid(result);
        }
        else if (result.ShowChart)
        {
            body = new ResultChartView { DataContext = _console!.ChartOf(result) };
        }
        else
        {
            body = result.Buffer is null ? BuildGrid(result) : BuildEditableGrid(result);
        }

        var bar = ResultBar(result);
        bar.Bind(IsVisibleProperty, new Binding(nameof(QueryConsoleViewModel.ShowResultBar)) { Source = _console });
        DockPanel.SetDock(bar, Avalonia.Controls.Dock.Top);
        return new DockPanel { Children = { bar, body } };
    }

    private static Button BarButton(string key, System.Windows.Input.ICommand command, object parameter)
    {
        var button = new Button { Content = Loc.Instance[key], Command = command, CommandParameter = parameter, Padding = new Thickness(8, 1), FontSize = 12 };
        AutomationProperties.SetName(button, Loc.Instance[key]);
        return button;
    }

    /// <summary>Pin, show the query, close: above every result.</summary>
    private WrapPanel ResultBar(ResultTabViewModel result)
    {
        var console = _console!;
        var pin = new ToggleButton { Content = Loc.Instance["Console.Pin"], Padding = new Thickness(8, 1), FontSize = 12 };
        pin.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(ResultTabViewModel.IsPinned)) { Source = result, Mode = BindingMode.TwoWay });
        AutomationProperties.SetName(pin, Loc.Instance["Console.Pin"]);
        var summary = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(6, 0), FontSize = 12, Classes = { "muted" } };
        summary.Bind(TextBlock.TextProperty, new Binding(nameof(ResultTabViewModel.Summary)) { Source = result });
        var bar = new WrapPanel
        {
            ItemSpacing = 6,
            LineSpacing = 3,
            Margin = new Thickness(6, 3),
            Children =
            {
                pin, BarButton("Console.ShowQuery", console.ShowQueryCommand, result), BarButton("Console.OpenInTab", console.OpenResultInTabCommand, result),
                BarButton("Console.Detach", console.DetachResultCommand, result), BarButton("Console.CloseResult", console.CloseResultCommand, result),
            },
        };
        if (result.Plan is null)
        {
            var filter = new TextBox { Width = 160, FontSize = 12, Padding = new Thickness(6, 1), PlaceholderText = Loc.Instance["Console.FilterRows"] };
            filter.Bind(TextBox.TextProperty, new Binding(nameof(ResultTabViewModel.Filter)) { Source = result, Mode = BindingMode.TwoWay });
            AutomationProperties.SetName(filter, Loc.Instance["Console.FilterRows"]);
            var types = new ToggleButton { Content = Loc.Instance["Console.FieldTypes"], Padding = new Thickness(8, 1), FontSize = 12 };
            types.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(ResultTabViewModel.ShowFieldTypes)) { Source = result, Mode = BindingMode.TwoWay });
            AutomationProperties.SetName(types, Loc.Instance["Console.FieldTypes"]);
            var wrap = new ToggleButton { Content = Loc.Instance["Console.WrapText"], Padding = new Thickness(8, 1), FontSize = 12 };
            wrap.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(ResultTabViewModel.WrapText)) { Source = result, Mode = BindingMode.TwoWay });
            AutomationProperties.SetName(wrap, Loc.Instance["Console.WrapText"]);
            var chart = new ToggleButton { Content = Loc.Instance["Console.Chart"], Padding = new Thickness(8, 1), FontSize = 12 };
            chart.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(ResultTabViewModel.ShowChart)) { Source = result, Mode = BindingMode.TwoWay });
            AutomationProperties.SetName(chart, Loc.Instance["Console.Chart"]);
            bar.Children.Insert(1, filter);
            bar.Children.Insert(2, chart);
            bar.Children.Insert(2, wrap);
            bar.Children.Insert(2, types);
            bar.Children.Insert(2, BarButton("Console.Export", console.ExportResultTabCommand, result));
            bar.Children.Insert(3, BarButton("Console.PrintResult", console.PrintResultCommand, result));
            bar.Children.Add(summary);
            bar.Children.Add(new TextBlock { Text = result.ColumnCount, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, FontSize = 12, Classes = { "muted" } });
        }

        return bar;
    }

    /// <summary>Copy menu of a result grid: the selected rows (or all) as TSV, CSV, JSON or INSERT statements.</summary>
    private ContextMenu CopyMenu(ResultTabViewModel result, DataGrid grid, Func<object, object?[]> row)
    {
        MenuItem Item(string key, ExportFormat format)
        {
            var item = new MenuItem { Header = Loc.Instance[key] };
            item.Click += (_, _) => _ = _console?.CopyRowsAsync(result, [.. grid.SelectedItems.OfType<object>().Select(row)], format);
            return item;
        }

        MenuItem Value(string key, bool quoted)
        {
            var item = new MenuItem { Header = Loc.Instance[key] };
            AutomationProperties.SetName(item, Loc.Instance[key]);
            item.Click += (_, _) =>
            {
                if (grid.SelectedItem is { } selected && grid.CurrentColumn is { } column && grid.Columns.IndexOf(column) is var index and >= 0)
                {
                    var values = row(selected);
                    var ordinal = result.Buffer is { } buffer ? buffer.Columns[index].Ordinal : index;
                    _console?.CopyValue(result.IsHidden(values, ordinal) ? Dude.Core.Connections.ColumnMasking.Mask : values[ordinal], quoted);
                }
            };
            return item;
        }

        var wrap = new MenuItem { Header = Loc.Instance["Console.WrapColumn"] };
        AutomationProperties.SetName(wrap, Loc.Instance["Console.WrapColumn"]);
        wrap.Click += (_, _) =>
        {
            if (grid.CurrentColumn is { } column && grid.Columns.IndexOf(column) is var index and >= 0)
            {
                result.ToggleWrap(result.Buffer is { } buffer ? buffer.Columns[index].Ordinal : index);
            }
        };

        return new ContextMenu
        {
            Items =
            {
                wrap,
                Value("Console.CopyValue", quoted: false),
                Value("Console.CopyValueQuoted", quoted: true),
                Item("Table.Copy", ExportFormat.Tsv),
                Item("Console.CopyCsv", ExportFormat.Csv),
                Item("Table.CopyJson", ExportFormat.Json),
                Item("Table.CopyInsert", ExportFormat.SqlInsert),
                Export(),
            },
        };

        MenuItem Export()
        {
            var item = new MenuItem { Header = Loc.Instance["Console.Export"] };
            item.Click += (_, _) => _console?.ExportResult(result, [.. grid.SelectedItems.OfType<object>().Select(row)]);
            return item;
        }
    }

    /// <summary>An editable result: the grid of the data editor, with Submit and Revert above it while edits are pending.</summary>
    private Control BuildEditableGrid(ResultTabViewModel result)
    {
        var buffer = result.Buffer!;
        var grid = new DataGrid
        {
            CanUserReorderColumns = true,
            CanUserResizeColumns = true,
            CanUserSortColumns = false,
            SelectionMode = DataGridSelectionMode.Extended,
            GridLinesVisibility = DataGridGridLinesVisibility.All,
            HeadersVisibility = DataGridHeadersVisibility.All,
            RowHeight = EditableGrid.RowHeight(result.WrapsAny),
        };
        ShowFiltered(grid, result, result.GridRows, r => ((GridRow)r).Row.Values);
        grid.Bind(TemplatedControl.FontFamilyProperty, grid.GetResourceObservable("DudeGridFontFamily"));
        grid.Bind(TemplatedControl.FontSizeProperty, grid.GetResourceObservable("DudeGridFontSize"));
        grid.Bind(AutomationProperties.NameProperty, new Binding(nameof(ResultTabViewModel.Title)) { Source = result });
        foreach (var column in buffer.Columns)
        {
            var gridColumn = EditableGrid.Column(column, buffer.IsReadOnly(column.Ordinal), result.Columns[column.Ordinal].Name, maxLength: _console!.MaxShownLength(result.Columns[column.Ordinal]),
                wrap: result.Wraps(column.Ordinal));
            if (result.Masked.Contains(column.Ordinal))
            {
                // A sensitive column shows a mask (editing still shows the real value).
                var ordinal = column.Ordinal;
                gridColumn.CellTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<GridRow>((_, _) =>
                {
                    var text = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(6, 0) };
                    text.Bind(TextBlock.TextProperty, new MultiBinding
                    {
                        Converter = new FuncMultiValueConverter<object?, string>(v =>
                        {
                            var values = v.ToList();
                            return values[1] is GridRow row && !result.IsHidden(row.Row.Values, ordinal) ? CellText.Text(values[0]) : Dude.Core.Connections.ColumnMasking.Mask;
                        }),
                        Bindings = { new Binding($"[{ordinal}]"), new Binding(".") },
                    });
                    return text;
                });
            }

            grid.Columns.Add(gridColumn);
        }

        grid.ContextMenu = CopyMenu(result, grid, r => ((GridRow)r).Row.Values);
        AddRevealItems(result, grid, r => ((GridRow)r).Row.Values, c => buffer.Columns[grid.Columns.IndexOf(c)].Ordinal);
        grid.LoadingRow += (_, e) => EditableGrid.StyleRow(e.Row);
        grid.KeyDown += (_, e) =>
        {
            var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
            if (e.Source is TextBox)
            {
                return;
            }

            if (e.Key == Key.Delete && buffer.CanAddRows) // rows of a joined result cannot be deleted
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

        var submit = new Button { Content = Loc.Instance["Table.Submit"], Classes = { "accent" }, Command = _console!.SubmitResultCommand, CommandParameter = result };
        var revert = new Button { Content = Loc.Instance["Table.RevertAll"], Command = _console.RevertResultCommand, CommandParameter = result };
        AutomationProperties.SetName(submit, Loc.Instance["Table.Submit"]);
        AutomationProperties.SetName(revert, Loc.Instance["Table.RevertAll"]);
        var bar = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 4), Children = { submit, revert } };
        bar.Bind(IsVisibleProperty, new Binding(nameof(ResultTabViewModel.HasChanges)) { Source = result });
        DockPanel.SetDock(bar, Avalonia.Controls.Dock.Top);
        return new DockPanel { Children = { bar, grid } };
    }

    private DataGrid BuildGrid(ResultTabViewModel result)
    {
        var console = _console!;
        var grid = ReadOnlyGrid(result, i => console.MaxShownLength(result.Columns[i]));
        grid.ContextMenu = CopyMenu(result, grid, r => (object?[])r);
        AddRevealItems(result, grid, r => (object?[])r, c => grid.Columns.IndexOf(c));
        return grid;
    }

    /// <summary>
    /// Shows the rows of a result that pass its filter, following the filter as it is typed. Without a filter the grid
    /// shows the rows themselves (editing works on them as it always has).
    /// </summary>
    private static void ShowFiltered(DataGrid grid, ResultTabViewModel result, System.Collections.IEnumerable rows, Func<object, object?[]> values)
    {
        string? shown = null;
        void Apply()
        {
            if (shown == result.Filter)
            {
                return; // shown again with the same filter: the grid keeps its rows, scroll and selection
            }

            shown = result.Filter;
            grid.ItemsSource = result.Filter.Length == 0 ? rows : new DataGridCollectionView(rows) { Filter = r => result.Matches(values(r)) };
        }

        Apply();
        FollowWhileShown(grid, result, nameof(ResultTabViewModel.Filter), Apply);
    }

    /// <summary>
    /// Calls <paramref name="update"/> when the result's <paramref name="property"/> changes, only while the control is on
    /// screen (and once when it comes back): a result never keeps a control, and through it the view it was in, alive.
    /// </summary>
    internal static void FollowWhileShown(Control control, ResultTabViewModel result, string property, Action update)
    {
        void Changed(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == property)
            {
                update();
            }
        }

        control.AttachedToVisualTree += (_, _) =>
        {
            result.PropertyChanged += Changed;
            update();
        };
        control.DetachedFromVisualTree += (_, _) => result.PropertyChanged -= Changed;
    }

    /// <summary>The field types view: one row per column of the result.</summary>
    private static DataGrid FieldTypesGrid(ResultTabViewModel result)
    {
        var grid = new DataGrid
        {
            ItemsSource = result.FieldTypes,
            IsReadOnly = true,
            CanUserSortColumns = false,
            GridLinesVisibility = DataGridGridLinesVisibility.All,
            HeadersVisibility = DataGridHeadersVisibility.Column,
        };
        AutomationProperties.SetName(grid, Loc.Instance["Console.FieldTypes"]);
        foreach (var (key, path) in new[]
        {
            ("Console.FieldName", nameof(FieldTypeRow.Name)), ("Console.FieldType", nameof(FieldTypeRow.Type)), ("Console.FieldSize", nameof(FieldTypeRow.Size)),
            ("Console.FieldNullable", nameof(FieldTypeRow.Nullable)), ("Console.FieldSource", nameof(FieldTypeRow.Source)),
        })
        {
            grid.Columns.Add(new DataGridTextColumn { Header = Loc.Instance[key], Binding = new Binding(path) { Mode = BindingMode.OneWay } });
        }

        return grid;
    }

    /// <summary>The rows of a result, read-only; masked columns show the mask unless revealed.</summary>
    private static DataGrid ReadOnlyGrid(ResultTabViewModel result, Func<int, int>? maxLength = null)
    {
        var grid = new DataGrid
        {
            IsReadOnly = true,
            CanUserReorderColumns = true,
            CanUserResizeColumns = true,
            CanUserSortColumns = false,
            SelectionMode = DataGridSelectionMode.Extended,
            GridLinesVisibility = DataGridGridLinesVisibility.All,
            HeadersVisibility = DataGridHeadersVisibility.All,
            RowHeight = EditableGrid.RowHeight(result.WrapsAny),
        };
        ShowFiltered(grid, result, result.Rows, r => (object?[])r);
        grid.Bind(TemplatedControl.FontFamilyProperty, grid.GetResourceObservable("DudeGridFontFamily"));
        grid.Bind(TemplatedControl.FontSizeProperty, grid.GetResourceObservable("DudeGridFontSize"));
        grid.Bind(AutomationProperties.NameProperty, new Binding(nameof(ResultTabViewModel.Title)) { Source = result });
        for (var i = 0; i < result.Columns.Count; i++)
        {
            var column = result.Columns[i];
            var ordinal = i;
            if (result.Magics[i] is { } magic && !result.Masked.Contains(i))
            {
                grid.Columns.Add(new DataGridTemplateColumn
                {
                    Header = magic.Column,
                    CellTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<object?[]>((_, _) => new ContentControl
                    {
                        [!ContentControl.ContentProperty] = new Binding(".") { Converter = new FuncValueConverter<object?[], Control?>(r => r is null ? null : MagicCell(result, magic, r[ordinal])) },
                    }),
                });
                continue;
            }

            var binding = result.Masked.Contains(i)
                ? new Binding(".") { Converter = new FuncValueConverter<object?[], string>(r => r is not null && !result.IsHidden(r, ordinal) ? CellText.Text(r[ordinal]) : Dude.Core.Connections.ColumnMasking.Mask), Mode = BindingMode.OneWay }
                : new Binding($"[{i}]") { Converter = maxLength?.Invoke(i) is > 0 and var max ? new CellText { MaxLength = max } : CellText.Instance, Mode = BindingMode.OneWay };
            if (result.Wraps(i))
            {
                // Wrapped text: the column stops growing at a readable width and the row grows instead.
                grid.Columns.Add(new DataGridTemplateColumn
                {
                    Header = column.Name,
                    MaxWidth = 400,
                    CellTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<object?[]>((_, _) => new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(6, 2),
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                        [!TextBlock.TextProperty] = binding,
                    }),
                });
                continue;
            }

            grid.Columns.Add(new DataGridTextColumn { Header = column.Name, Binding = binding });
        }

        return grid;
    }

    /// <summary>
    /// A value shown by its query magic: links, e-mail addresses and gotos as clickable text, a progress bar, an image,
    /// or formatted text (check marks, money, stars, Unix time, enum labels).
    /// </summary>
    internal static Control MagicCell(ResultTabViewModel result, Dude.Tools.Grid.QueryMagic magic, object? value)
    {
        var text = magic.Text(value, CultureInfo.CurrentCulture, result.Enums);
        TextBlock Plain(string? shown) => new() { Text = shown ?? "NULL", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(4, 0) };
        if (text is null)
        {
            return Plain(null);
        }

        switch (magic.Kind)
        {
            case Dude.Tools.Grid.MagicKind.Link or Dude.Tools.Grid.MagicKind.Email or Dude.Tools.Grid.MagicKind.Goto:
                var link = new Button
                {
                    Content = new TextBlock { Text = text, TextDecorations = TextDecorations.Underline, Foreground = Brushes.SteelBlue },
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(4, 0),
                    Cursor = new Cursor(StandardCursorType.Hand),
                };
                AutomationProperties.SetName(link, text);
                link.Click += (_, _) => result.Follow?.Invoke(magic, value);
                return link;
            case Dude.Tools.Grid.MagicKind.Progress when magic.Fraction(value) is { } fraction:
                var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = fraction, MinWidth = 60, Height = 14, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                AutomationProperties.SetName(bar, text);
                return new Grid { Margin = new Thickness(4, 0), Children = { bar, new TextBlock { Text = text, FontSize = 10, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center } } };
            case Dude.Tools.Grid.MagicKind.Image when Picture(value) is { } bitmap:
                var image = new Image
                {
                    Source = bitmap,
                    Width = magic.Arguments is [var w, ..] && double.TryParse(w, CultureInfo.InvariantCulture, out var width) ? width : double.NaN,
                    Height = magic.Arguments is [_, var h, ..] && double.TryParse(h, CultureInfo.InvariantCulture, out var height) ? height : 22,
                    Stretch = Stretch.Uniform,
                };
                AutomationProperties.SetName(image, magic.Column);
                return image;
            default:
                return Plain(text);
        }
    }

    /// <summary>The picture in a value: its bytes, or a file at its path; null when it is neither.</summary>
    private static Avalonia.Media.Imaging.Bitmap? Picture(object? value)
    {
        try
        {
            return value switch
            {
                byte[] bytes => new Avalonia.Media.Imaging.Bitmap(new MemoryStream(bytes)),
                string path when File.Exists(path) => new Avalonia.Media.Imaging.Bitmap(path),
                _ => null,
            };
        }
        catch (Exception e) when (e is ArgumentException or IOException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Sensitive columns show a mask until the user reveals the column or one value (the cell at the grid's current position).</summary>
    private void AddRevealItems(ResultTabViewModel result, DataGrid grid, Func<object, object?[]> values, Func<DataGridColumn, int> ordinalOf)
    {
        if (result.Masked.Count == 0)
        {
            return;
        }

        int Ordinal() => grid.CurrentColumn is { } column ? ordinalOf(column) : result.Masked.Min();
        var column = new MenuItem { Header = Loc.Instance["Console.RevealColumn"] };
        column.Click += (_, _) => result.RevealColumn(Ordinal());
        var cell = new MenuItem { Header = Loc.Instance["Console.RevealValue"] };
        cell.Click += (_, _) =>
        {
            if (grid.SelectedItem is { } row)
            {
                result.RevealCell(values(row), Ordinal());
            }
        };
        grid.ContextMenu!.Items.Add(column);
        grid.ContextMenu.Items.Add(cell);
    }

    /// <summary>NULL shows as "NULL"; everything else as its text.</summary>
    internal sealed class CellText : IValueConverter
    {
        public static readonly CellText Instance = new();

        /// <summary>Characters shown before the text is cut off with "…" (0 shows all).</summary>
        public int MaxLength { get; init; }

        public static string Text(object? value) => (string?)Instance.Convert(value, typeof(string), null, CultureInfo.CurrentCulture) ?? string.Empty;

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var text = value switch
            {
                null => "NULL",
                byte[] bytes => "0x" + System.Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 64))),
                IFormattable f => f.ToString(null, CultureInfo.CurrentCulture),
                _ => value.ToString(),
            };
            return MaxLength > 0 && text is { } shown && shown.Length > MaxLength ? string.Concat(shown.AsSpan(0, MaxLength), "…") : text;
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>A live template in the completion list: choosing it expands it in place of what was typed.</summary>
    private sealed class TemplateData(QueryConsoleView view, SqlTemplate template, string selection) : ICompletionData
    {
        public IImage? Image => null;

        public string Text => template.Name;

        public object Content => template.Name;

        public object? Description => template.Description + Environment.NewLine + template.Body;

        public double Priority => -1000;

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
            view.ExpandTemplate(template, completionSegment.Offset, completionSegment.Length, selection);
    }

    internal sealed class CompletionData(CompletionItem item) : ICompletionData
    {
        public IImage? Image => null;

        public string Text => item.Label;

        public object Content => item.Label;

        public object? Description => item.Detail ?? item.Kind.ToString();

        public double Priority => -item.Rank;

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
            textArea.Document.Replace(completionSegment, item.InsertText);
    }

    /// <summary>
    /// Draws behind the text: the statement at the caret, the other occurrences of the word at the caret, the matching
    /// bracket, dangerous statements (red underline) and the run time of each statement of the last run.
    /// </summary>
    private sealed class ConsoleDecorations(QueryConsoleView view) : IBackgroundRenderer
    {
        private static readonly IBrush Statement = new SolidColorBrush(Color.Parse("#0F7F7F7F"));
        private static readonly IBrush Occurrence = new SolidColorBrush(Color.Parse("#40E3B341"));
        private static readonly IPen Bracket = new Pen(new SolidColorBrush(Color.Parse("#B07F7F7F")), 1);
        private static readonly IPen Danger = new Pen(new SolidColorBrush(Color.Parse("#E5534B")), 1.5);
        private static readonly IPen Inspection = new Pen(new SolidColorBrush(Color.Parse("#D29922")), 1.5, new DashStyle([3, 2], 0));
        private static readonly IBrush Timing = new SolidColorBrush(Color.Parse("#8A8A8A"));
        private static readonly IPen Spelling = new Pen(new SolidColorBrush(Color.Parse("#2F81F7")), 1.2, new DashStyle([2, 2], 0));
        private static readonly IBrush Invisible = new SolidColorBrush(Color.Parse("#40E5534B"));
        private static readonly IPen CaretPen = new Pen(new SolidColorBrush(Color.Parse("#0969DA")), 1.5);

        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (view.Console is not { } console || !textView.VisualLinesValid)
            {
                return;
            }

            var text = textView.Document.Text;
            void Fill(IBrush? brush, IPen? pen, int start, int length)
            {
                var builder = new BackgroundGeometryBuilder { CornerRadius = 2 };
                builder.AddSegment(textView, new TextSegment { StartOffset = start, Length = Math.Max(0, Math.Min(length, text.Length - start)) });
                if (builder.CreateGeometry() is { } geometry)
                {
                    drawingContext.DrawGeometry(brush, pen, geometry);
                }
            }

            if (console.CurrentStatement is { } statement && statement.End <= text.Length && console.Outline.Count > 1)
            {
                Fill(Statement, null, statement.Start, statement.Text.Length);
            }

            if (view.EditorOptions.HighlightOccurrences)
            {
                foreach (var (start, length) in Occurrences(console, text))
                {
                    Fill(Occurrence, null, start, length);
                }
            }

            foreach (var offset in SqlEditing.InvisibleCharacters(text))
            {
                Fill(Invisible, Bracket, offset, 1);
            }

            if (console.Pair is { } pair && pair.CloseStart + pair.CloseLength <= text.Length)
            {
                Fill(null, Bracket, pair.OpenStart, pair.OpenLength);
                Fill(null, Bracket, pair.CloseStart, pair.CloseLength);
            }

            // The animated caret (the editor's own is hidden while it is on).
            if (view.AnimatedCaret is { } animated)
            {
                var at = animated - textView.ScrollOffset;
                drawingContext.DrawLine(CaretPen, at, at + new Vector(0, textView.DefaultLineHeight));
            }

            // The extra carets: their selections and a caret line each.
            foreach (var caret in console.ExtraCarets.Where(c => c.End <= text.Length))
            {
                if (caret.Length > 0)
                {
                    Fill(Occurrence, null, caret.Start, caret.Length);
                }

                if (textView.GetVisualLine(textView.Document.GetLineByOffset(caret.End).LineNumber) is { } visual)
                {
                    var at = visual.GetVisualPosition(visual.GetVisualColumn(caret.End - visual.FirstDocumentLine.Offset), VisualYPosition.LineTop) - textView.ScrollOffset;
                    drawingContext.DrawLine(CaretPen, at, at + new Vector(0, visual.Height));
                }
            }

            foreach (var mark in console.Dangers.Where(d => d.Start + d.Length <= text.Length))
            {
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = mark.Start, Length = mark.Length }))
                {
                    drawingContext.DrawLine(Danger, rect.BottomLeft, rect.BottomRight);
                }
            }

            foreach (var problem in console.Problems.Where(p => p.IsMarked && p.Start + p.Length <= text.Length && console.UnderlineErrors))
            {
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = problem.Start, Length = Math.Max(1, problem.Length) }))
                {
                    drawingContext.DrawLine(problem.Kind is ProblemKind.Server or ProblemKind.Syntax ? Danger : Inspection, rect.BottomLeft, rect.BottomRight);
                }
            }

            foreach (var word in console.Misspellings.Where(m => m.Start + m.Length <= text.Length))
            {
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = word.Start, Length = word.Length }))
                {
                    drawingContext.DrawLine(Spelling, rect.BottomLeft, rect.BottomRight);
                }
            }

            // Statements of included files (@run, @include) have no place in this text.
            foreach (var (offset, label) in console.Timings.Where(t => t.Key <= textView.Document.TextLength))
            {
                var line = textView.Document.GetLineByOffset(offset);
                if (textView.GetVisualLine(line.LineNumber) is not { } visual)
                {
                    continue;
                }

                var end = visual.GetVisualPosition(visual.VisualLength, VisualYPosition.TextTop) - textView.ScrollOffset;
                var formatted = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(view._editor.FontFamily), Math.Max(9, view._editor.FontSize - 2), Timing);
                drawingContext.DrawText(formatted, new Point(end.X + 18, end.Y));
            }
        }

        /// <summary>The selection's other occurrences, or the word at the caret's.</summary>
        private static IEnumerable<(int Start, int Length)> Occurrences(QueryConsoleViewModel console, string text)
        {
            string? word = null;
            if (console.SelectionLength > 1 && console.SelectionStart + console.SelectionLength <= text.Length)
            {
                word = text.Substring(console.SelectionStart, console.SelectionLength);
            }
            else if (console.SelectionLength == 0 && SqlEditing.WordAt(text, console.Caret) is { } at)
            {
                word = text.Substring(at.Start, at.Length);
            }

            if (word is null || word.Contains('\n', StringComparison.Ordinal))
            {
                return [];
            }

            var found = SqlEditing.Occurrences(text, word);
            return found.Count < 2 ? [] : found.Select(i => (i, word.Length));
        }
    }

    /// <summary>The gutter of statements: a run marker on each statement's first line (click to run it) and bookmarks.</summary>
    private sealed class StatementMargin(QueryConsoleView view) : AbstractMargin
    {
        private static readonly IBrush Run = new SolidColorBrush(Color.Parse("#3FB950"));
        private static readonly IBrush Mark = new SolidColorBrush(Color.Parse("#4F8FE8"));
        private static readonly IBrush Stop = new SolidColorBrush(Color.Parse("#E5534B"));
        private static readonly IBrush Warn = new SolidColorBrush(Color.Parse("#D29922"));
        private static readonly IPen Cross = new Pen(Brushes.White, 1.4);

        protected override Size MeasureOverride(Size availableSize) => new(14, 0);

        /// <summary>Hovering a problem's marker shows its messages.</summary>
        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var textView = TextView!;
            var line = textView.GetVisualLineFromVisualTop(e.GetPosition(textView).Y + textView.ScrollOffset.Y)?.FirstDocumentLine.LineNumber;
            var tip = line is { } number ? view.Console?.ProblemsOnLine(number) : null;
            ToolTip.SetTip(this, tip);
            ToolTip.SetIsOpen(this, tip is not null);
        }

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            // The margin sits in the text area, so it always has a text view.
            var textView = TextView!;
            if (!textView.VisualLinesValid || view.Console is not { } console)
            {
                return;
            }

            var starts = console.Outline.Select(o => o.Line).ToHashSet();
            foreach (var line in textView.VisualLines)
            {
                var number = line.FirstDocumentLine.LineNumber;
                var y = line.VisualTop - textView.ScrollOffset.Y + (line.Height / 2);
                if (console.IsRunning && console.RunningLine == number)
                {
                    context.FillRectangle(Stop, new Rect(3, y - 4, 8, 8));
                }
                else if (console.MarkOnLine(number) is { } problem)
                {
                    // A failed statement (red) or an inspection (amber): a cross in a circle.
                    context.DrawEllipse(problem is ProblemKind.Server or ProblemKind.Syntax ? Stop : Warn, null, new Point(7, y), 5, 5);
                    context.DrawLine(Cross, new Point(5, y - 2), new Point(9, y + 2));
                    context.DrawLine(Cross, new Point(9, y - 2), new Point(5, y + 2));
                }
                else if (console.Bookmarks.Contains(number))
                {
                    context.DrawEllipse(Mark, null, new Point(7, y), 4, 4);
                }
                else if (starts.Contains(number))
                {
                    var triangle = new StreamGeometry();
                    using (var g = triangle.Open())
                    {
                        g.BeginFigure(new Point(4, y - 4), true);
                        g.LineTo(new Point(10, y));
                        g.LineTo(new Point(4, y + 4));
                        g.EndFigure(true);
                    }

                    context.DrawGeometry(Run, null, triangle);
                }
            }
        }

        /// <summary>A click on a statement's marker runs that statement.</summary>
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var textView = TextView!;
            if (view.Console is not { } console)
            {
                return;
            }

            var y = e.GetPosition(textView).Y + textView.ScrollOffset.Y;
            if (console.IsRunning)
            {
                // The running statement's marker is a stop button.
                if (textView.GetVisualLineFromVisualTop(y)?.FirstDocumentLine.LineNumber == console.RunningLine)
                {
                    console.CancelCommand.Execute(null);
                    e.Handled = true;
                }

                return;
            }

            if (textView.GetVisualLineFromVisualTop(y) is { } line
                && console.Outline.FirstOrDefault(o => o.Line == line.FirstDocumentLine.LineNumber) is { } statement)
            {
                view._editor.Select(statement.Start, 0);
                view._editor.CaretOffset = statement.Start;
                view.SyncCaret();
                console.RunCommand.Execute(null);
                e.Handled = true;
            }
        }
    }
}
