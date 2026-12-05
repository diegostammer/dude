using Avalonia;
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

    public static QueryConsoleView ViewOf(this Harness h, QueryConsoleViewModel console)
    {
        Harness.Pump();
        return h.Window.GetVisualDescendants().OfType<QueryConsoleView>().Single(v => v.DataContext == console);
    }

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

    /// <summary>Drops data on a control with modifier keys held (the user's own Drag has none), recorded like a drag.</summary>
    public static void DropOn(this Harness h, Control target, Avalonia.Input.IDataTransfer data, Avalonia.Input.RawInputModifiers modifiers)
    {
        UiCoverage.Record("drag:" + UiCoverage.ViewOf(target));
        var point = target.TranslatePoint(new Avalonia.Point(target.Bounds.Width / 2, 10), h.Window)!.Value;
        foreach (var step in new[] { Avalonia.Input.Raw.RawDragEventType.DragEnter, Avalonia.Input.Raw.RawDragEventType.DragOver, Avalonia.Input.Raw.RawDragEventType.Drop })
        {
            Avalonia.Headless.HeadlessWindowExtensions.DragDrop(h.Window, point, step, data, Avalonia.Input.DragDropEffects.Copy, modifiers);
            Harness.Pump();
        }
    }

    /// <summary>What the explorer puts on a drag of a database object.</summary>
    public static Avalonia.Input.DataTransfer ObjectDrag(Guid source, string qualifiedName)
    {
        var item = new Avalonia.Input.DataTransferItem();
        item.Set(ExplorerToolView.NodeFormat, $"object:{source:N}:{qualifiedName}");
        var data = new Avalonia.Input.DataTransfer();
        data.Add(item);
        return data;
    }

    /// <summary>Opens the schema selector, searches for <paramref name="search"/> and clicks <paramref name="label"/>.</summary>
    public static void PickSchema(this User u, Harness h, QueryConsoleViewModel console, string search, string label)
    {
        u.Click(h.In<Button>(console, "SchemaButton"));
        Harness.Pump();
        u.TypeInto(u.Find<TextBox>(Dude.App.Localization.Loc.Instance["Console.SchemaSearch"]), search);
        var list = u.Find<ListBox>(Dude.App.Localization.Loc.Instance["Console.SchemaList"]);
        u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.DataContext is ConsoleSchemaChoice c && c.Label == label));
    }
}
