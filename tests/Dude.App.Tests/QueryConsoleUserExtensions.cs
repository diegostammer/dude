using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Dude.App.ViewModels;
using Dude.App.Views;

namespace Dude.App.Tests;

/// <summary>User steps of the query console end-to-end tests.</summary>
internal static class QueryConsoleUserExtensions
{
    /// <summary>The SQL editor of a console.</summary>
    public static TextEditor EditorOf(this Harness h, QueryConsoleViewModel console)
    {
        Harness.Pump();
        return h.Window.GetVisualDescendants().OfType<TextEditor>().Single(e => e.IsEffectivelyVisible && e.DataContext == console);
    }

    public static QueryConsoleView ViewOf(this Harness h, QueryConsoleViewModel console) =>
        h.Window.GetVisualDescendants().OfType<QueryConsoleView>().Single(v => v.DataContext == console);

    /// <summary>Clicks into the console's SQL editor and replaces its text by typing (the caret ends after the text).</summary>
    public static void Write(this User u, Harness h, QueryConsoleViewModel console, string sql)
    {
        u.Click(h.EditorOf(console));
        u.SelectAllAndType(sql);
    }

    /// <summary>Moves the caret to the start of the text and then right by <paramref name="steps"/> characters, as a user does with the keys.</summary>
    public static void CaretTo(this User u, int steps)
    {
        u.Press(PhysicalKey.Home, RawInputModifiers.Control);
        for (var i = 0; i < steps; i++)
        {
            u.Press(PhysicalKey.ArrowRight);
        }
    }

    /// <summary>Selects the whole text of the focused editor.</summary>
    public static void SelectAll(this User u) => u.Press(PhysicalKey.A, RawInputModifiers.Control);

    /// <summary>Clicks a tab of the console's result area by its header.</summary>
    public static void ResultTab(this User u, Harness h, QueryConsoleViewModel console, string header)
    {
        var tab = h.ViewOf(console).GetVisualDescendants().OfType<TabItem>().First(t => t.IsEffectivelyVisible && (t.Header as string)?.EndsWith(header, StringComparison.Ordinal) == true);
        u.Click(tab);
    }

    /// <summary>A control of the console's view by accessible name or text.</summary>
    public static T In<T>(this Harness h, QueryConsoleViewModel console, string name)
        where T : Control
    {
        Harness.Pump();
        return h.ViewOf(console).GetVisualDescendants().OfType<T>()
            .First(c => c.IsEffectivelyVisible && (Avalonia.Automation.AutomationProperties.GetName(c) == name || c.Name == name || (c is HeaderedContentControl { Header: string header } && header == name) || (c is ContentControl { Content: string text } && text == name)));
    }
}
