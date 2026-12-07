using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Dude.Sql.Completion;

namespace Dude.App.Controls;

/// <summary>Something that completes SQL typed in its text boxes: an object editor or a model, with the names it knows.</summary>
public interface ISqlCompletionHost
{
    /// <summary>The suggestions for <paramref name="text"/> at <paramref name="caret"/>.</summary>
    CompletionResult CompleteSql(string text, int caret);
}

/// <summary>
/// SQL completion in a plain text box (<c>c:SqlCompletion.IsEnabled="True"</c>): Ctrl+Space lists keywords, tables, columns
/// and functions from the nearest <see cref="ISqlCompletionHost"/> data context; arrows pick, Enter or Tab inserts, Escape closes.
/// </summary>
public static class SqlCompletion
{
    public static readonly AttachedProperty<bool> IsEnabledProperty = AvaloniaProperty.RegisterAttached<TextBox, bool>("IsEnabled", typeof(SqlCompletion));

    /// <summary>The list shown for a text box, while it is open.</summary>
    private static readonly AttachedProperty<Flyout?> ListProperty = AvaloniaProperty.RegisterAttached<TextBox, Flyout?>("List", typeof(SqlCompletion));

    static SqlCompletion() => IsEnabledProperty.Changed.AddClassHandler<TextBox>((box, _) =>
    {
        box.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        box.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        box.RemoveHandler(InputElement.TextInputEvent, OnTextInput);
        box.AddHandler(InputElement.TextInputEvent, OnTextInput, RoutingStrategies.Tunnel);
    });

    /// <summary>Typing on closes the list; the text goes into the box.</summary>
    private static void OnTextInput(object? sender, TextInputEventArgs e) => Close((TextBox)sender!);

    public static bool GetIsEnabled(TextBox box) => box.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(TextBox box, bool value) => box.SetValue(IsEnabledProperty, value);

    /// <summary>The list of suggestions open for a text box, or null.</summary>
    public static ListBox? OpenList(TextBox box) => box.GetValue(ListProperty) is { IsOpen: true } flyout ? flyout.Content as ListBox : null;

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        var box = (TextBox)sender!;
        if (OpenList(box) is { } list)
        {
            e.Handled = true;
            switch (e.Key)
            {
                case Key.Down:
                    list.SelectedIndex = Math.Min(list.ItemCount - 1, list.SelectedIndex + 1);
                    break;
                case Key.Up:
                    list.SelectedIndex = Math.Max(0, list.SelectedIndex - 1);
                    break;
                case Key.Enter or Key.Tab:
                    Insert(box, list);
                    break;
                case Key.Escape:
                    Close(box);
                    break;
                default:
                    e.Handled = false; // other keys (and typing) go on in the text box
                    break;
            }

            return;
        }

        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control && GetIsEnabled(box) && Host(box) is { } host)
        {
            e.Handled = true;
            Show(box, host.CompleteSql(box.Text ?? string.Empty, box.CaretIndex));
        }
    }

    /// <summary>The nearest data context, up from the text box, that completes SQL.</summary>
    private static ISqlCompletionHost? Host(TextBox box) =>
        box.GetSelfAndLogicalAncestors().OfType<StyledElement>().Select(e => e.DataContext).OfType<ISqlCompletionHost>().FirstOrDefault();

    private static void Show(TextBox box, CompletionResult result)
    {
        if (result.Items.Count == 0)
        {
            return;
        }

        var list = new ListBox
        {
            ItemsSource = result.Items.Take(200).ToList(),
            SelectedIndex = 0,
            MaxHeight = 240,
            MinWidth = 220,
            Focusable = false,
            Tag = result,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<CompletionItem>((item, _) => new DockPanel
            {
                Children =
                {
                    new TextBlock { Text = item.Detail, Classes = { "muted" }, Margin = new Thickness(12, 0, 0, 0), [DockPanel.DockProperty] = Avalonia.Controls.Dock.Right },
                    new TextBlock { Text = item.Label }, // a typed template is built only for an item of its type
                },
            }),
        };
        Avalonia.Automation.AutomationProperties.SetName(list, Localization.Loc.Instance["Completion.List"]);
        list.Tapped += (_, _) => Insert(box, list);
        var flyout = new Flyout { Content = list, Placement = PlacementMode.BottomEdgeAlignedLeft, ShowMode = FlyoutShowMode.Transient };
        box.SetValue(ListProperty, flyout);
        flyout.ShowAt(box);
    }

    /// <summary>Puts the chosen suggestion in place of the word being completed.</summary>
    private static void Insert(TextBox box, ListBox list)
    {
        if (list.SelectedItem is CompletionItem item && list.Tag is CompletionResult result)
        {
            var text = box.Text ?? string.Empty;
            var insert = item.InsertText.Length > 0 ? item.InsertText : item.Label;
            box.Text = text[..result.ReplaceStart] + insert + text[(result.ReplaceStart + result.ReplaceLength)..];
            box.CaretIndex = result.ReplaceStart + insert.Length;
        }

        Close(box);
    }

    private static void Close(TextBox box)
    {
        box.GetValue(ListProperty)?.Hide();
        box.SetValue(ListProperty, null);
    }
}
