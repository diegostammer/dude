using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Dude.App.Localization;
using Dude.App.ViewModels;

namespace Dude.App.Tests;

/// <summary>Helpers for the explorer and monitoring end-to-end tests: waiting, sub-menus, the clipboard.</summary>
internal static class ExplorerUserExtensions
{
    public static string T(string key) => Loc.Instance[key];

    /// <summary>Waits (pumping the UI) until the condition holds.</summary>
    public static async Task Until(Func<bool> done, string what, int seconds = 60)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > end)
            {
                throw new TimeoutException("Timed out waiting for " + what);
            }

            Harness.Pump();
            await Task.Delay(25);
        }

        Harness.Pump();
    }

    public static IEnumerable<ExplorerNode> Nodes(this Harness h) => h.ViewModel.Factory.Explorer.Roots.SelectMany(r => r.SelfAndDescendants());

    public static DataSourceNode SourceNode(this Harness h, string name) => h.Nodes().OfType<DataSourceNode>().Single(n => n.Label == name);

    /// <summary>Expands a data source by clicking its arrow and waits until it is connected and loaded.</summary>
    public static async Task<DataSourceNode> ExpandSource(this User u, Harness h, string name)
    {
        var node = h.SourceNode(name);
        if (!node.IsExpanded)
        {
            u.ToggleExpanded(name);
        }

        await Until(() => node is { IsConnected: true, IsLoading: false } || node.Error is not null, "the data source to load");
        node.Error.ShouldBeNull();
        return node;
    }

    /// <summary>Clicks the arrow of a tree row unless it is open already.</summary>
    public static void Open(this User u, string label)
    {
        var item = u.TreeRow(label).FindAncestorOfType<TreeViewItem>()!;
        if (!item.IsExpanded)
        {
            // Scroll (as a user would) so the row stands clear of the bottom edge, where the scroll bar would cover its arrow.
            if (item.FindAncestorOfType<ScrollViewer>() is { } viewer && item.TranslatePoint(default, viewer) is { } at && at.Y + 60 > viewer.Viewport.Height)
            {
                viewer.Offset = viewer.Offset.WithY(viewer.Offset.Y + at.Y - (viewer.Viewport.Height / 2));
                Harness.Pump();
            }

            u.ToggleExpanded(label);
        }
    }

    /// <summary>Right-clicks a control, opens a sub-menu (and the sub-menus below it) and clicks the last entry.</summary>
    public static void ChooseFromSubmenu(this User u, Control target, string menu, params string[] items)
    {
        // A sub-menu still closing can lie over the next one for a moment: close the menus and choose again.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Choose(u, target, menu, items);
                return;
            }
            catch (InvalidOperationException e) when (attempt < 3 && e.Message.Contains(" is covered by ", StringComparison.Ordinal))
            {
                for (var i = 0; i < 3; i++)
                {
                    u.Press(PhysicalKey.Escape);
                }
            }
        }
    }

    private static void Choose(User u, Control target, string menu, string[] items)
    {
        u.ChooseFromMenu(target, menu);
        var parent = menu;
        foreach (var item in items)
        {
            // A sub-menu may already have opened when the pointer passed over it, and the click closed it: open it again.
            Harness.Pump();
            if (u.TryFind<MenuItem>(item) is null)
            {
                u.Click(u.Find<MenuItem>(parent));
            }

            u.Click(u.Find<MenuItem>(item));
            parent = item;
        }
    }

    /// <summary>The text on the clipboard.</summary>
    public static async Task<string?> ClipboardText(this Harness h)
    {
        Harness.Pump();
        return await h.Window.Clipboard!.TryGetTextAsync();
    }

    public static Task SetClipboardText(this Harness h, string text) => h.Window.Clipboard!.SetTextAsync(text);

    /// <summary>Answers the open prompt by typing and pressing Enter.</summary>
    public static void Answer(this User u, string text)
    {
        u.SelectAllAndType(text);
        u.Press(PhysicalKey.Enter);
    }
}
