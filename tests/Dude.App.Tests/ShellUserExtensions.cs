using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.Services;

namespace Dude.App.Tests;

/// <summary>
/// The operating system's file pickers, answered by the test the way a user would answer them: the next file(s) or
/// folder to choose, or nothing (cancelled). Every question asked is remembered.
/// </summary>
public sealed class FakeFileDialogs : IFileDialogs
{
    public Queue<IReadOnlyList<string>> Files { get; } = new();

    public Queue<string?> Folders { get; } = new();

    public Queue<string?> SaveAs { get; } = new();

    public List<string> Asked { get; } = [];

    public Task<IReadOnlyList<string>> OpenFilesAsync(string title, bool multiple)
    {
        Asked.Add(title);
        return Task.FromResult(Files.Count > 0 ? Files.Dequeue() : []);
    }

    public Task<string?> OpenFolderAsync(string title)
    {
        Asked.Add(title);
        return Task.FromResult(Folders.Count > 0 ? Folders.Dequeue() : null);
    }

    public Task<string?> SaveFileAsync(string title, string suggestedName)
    {
        Asked.Add(title + ": " + suggestedName);
        return Task.FromResult(SaveAs.Count > 0 ? SaveAs.Dequeue() : null);
    }
}

/// <summary>User steps shared by the shell, keyboard and settings end-to-end tests.</summary>
public static class ShellUserExtensions
{
    /// <summary>Opens the palette with its shortcut, types <paramref name="text"/> and presses Enter on the first result.</summary>
    public static void RunFromPalette(this User u, string text)
    {
        u.Press(PhysicalKey.P, RawInputModifiers.Control | RawInputModifiers.Shift);
        u.Type(text);
        u.Press(PhysicalKey.Enter);
    }

    /// <summary>Types a number into a number box and confirms it with Enter.</summary>
    public static void SetNumber(this User u, string name, double value)
    {
        // Click into the number's text, not onto its spin buttons.
        var box = u.Find<NumericUpDown>(name).GetVisualDescendants().OfType<TextBox>().First();
        u.TypeInto(box, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        u.Press(PhysicalKey.Enter);
    }

    /// <summary>
    /// Opens a long drop-down, scrolls it with the mouse wheel until the entry showing <paramref name="text"/> appears,
    /// and clicks it.
    /// </summary>
    public static void PickScrolling(this User u, string comboName, string text)
    {
        var combo = u.Find<ComboBox>(comboName);
        u.Click(combo);
        for (var i = 0; i < 60; i++)
        {
            var item = combo.GetRealizedContainers().OfType<ComboBoxItem>()
                .FirstOrDefault(c => c.IsEffectivelyVisible && c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text)
                    && c.Bounds.Height > 0 && c.TranslatePoint(new Avalonia.Point(0, c.Bounds.Height / 2), c.GetVisualAncestors().OfType<ScrollViewer>().First()) is { Y: >= 0 } p
                    && p.Y <= c.GetVisualAncestors().OfType<ScrollViewer>().First().Bounds.Height);
            if (item is not null)
            {
                u.Click(item);
                return;
            }

            var list = combo.GetRealizedContainers().OfType<ComboBoxItem>().First().GetVisualAncestors().OfType<ScrollViewer>().First();
            var surface = TopLevel.GetTopLevel(list)!;
            var centre = list.TranslatePoint(new Avalonia.Point(list.Bounds.Width / 2, list.Bounds.Height / 2), surface)!.Value;
            Avalonia.Headless.HeadlessWindowExtensions.MouseWheel(surface, centre, new Avalonia.Vector(0, -1));
            Harness.Pump();
        }

        throw new InvalidOperationException($"The drop-down {comboName} has no entry \"{text}\".");
    }

    /// <summary>Scrolls a list with the mouse wheel until the row showing <paramref name="text"/> is on screen, and clicks it.</summary>
    public static void ClickRow(this User u, ListBox list, string text)
    {
        // Scrolls until the row shows up or the list stops moving (its end): long lists grow as commands are added.
        var still = 0;
        for (var i = 0; i < 2000; i++)
        {
            Harness.Pump();
            var viewer = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            var row = list.GetRealizedContainers().OfType<ListBoxItem>().FirstOrDefault(c =>
                c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text)
                && c.TranslatePoint(new Point(0, c.Bounds.Height / 2), viewer) is { } p && p.Y >= 0 && p.Y <= viewer.Bounds.Height);
            if (row is not null)
            {
                u.Click(row);
                return;
            }

            var surface = TopLevel.GetTopLevel(list)!;
            var centre = viewer.TranslatePoint(new Point(viewer.Bounds.Width / 2, viewer.Bounds.Height / 2), surface)!.Value;
            var before = viewer.Offset;
            Avalonia.Headless.HeadlessWindowExtensions.MouseWheel(surface, centre, new Vector(0, -1));
            Harness.Pump();
            still = viewer.Offset == before ? still + 1 : 0;
            if (still == 3)
            {
                break;
            }
        }

        throw new InvalidOperationException($"The list has no row \"{text}\".");
    }

    /// <summary>
    /// Double-clicks where the control is now, as a hand does: both clicks land on the same spot even when the first
    /// one changes the layout (an activated tab grows its close button).
    /// </summary>
    public static void DoubleClickInPlace(this User u, Control control)
    {
        Harness.Pump();
        var surface = TopLevel.GetTopLevel(control)!;
        var spot = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), surface)!.Value;
        u.Click(control);
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(surface, spot, Avalonia.Input.MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(surface, spot, Avalonia.Input.MouseButton.Left);
        Harness.Pump();
    }

    /// <summary>Opens a menu of the menu bar and clicks one of its items.</summary>
    public static void Menu(this User u, string menu, string item)
    {
        if (u.TryFind<MenuItem>(menu) is null)
        {
            u.Click(u.Find<Button>(Localization.Loc.Instance["Cmd.ShowMenu"])); // the ⋯ button shows the menu bar
            u.Press(PhysicalKey.Escape); // and opens its first menu
        }

        var top = u.Find<MenuItem>(menu);
        if (!top.IsSubMenuOpen)
        {
            u.Click(top);
        }

        u.Click(u.Find<MenuItem>(item));
    }

    /// <summary>The header of the document tab showing <paramref name="document"/>.</summary>
    public static Control TabHeader(this User u, Harness h, ViewModels.DudeDocument document)
    {
        Harness.Pump();
        return h.Window.GetVisualDescendants().OfType<Dock.Avalonia.Controls.DocumentTabStripItem>().FirstOrDefault(t => t.DataContext == document)
            ?? throw new InvalidOperationException($"No tab for {document.Title}; tabs: "
                + string.Join(", ", h.Window.GetVisualDescendants().OfType<Dock.Avalonia.Controls.DocumentTabStripItem>().Select(t => $"{(t.DataContext as ViewModels.DudeDocument)?.Title} vis={t.IsEffectivelyVisible}"))
                + "; open: " + string.Join(", ", h.ViewModel.Factory.OpenDocuments.Select(d => d.Title + "@" + d.Owner?.Id)));
    }

    /// <summary>Closes every pop-up notification with its ✕ button.</summary>
    public static void DismissToasts(this User u)
    {
        while (u.TryFind<Button>(Localization.Loc.Instance["Common.Dismiss"]) is { } dismiss)
        {
            u.Click(dismiss);
        }
    }

    /// <summary>Types into a text box and moves on with Tab, as a user leaves a field.</summary>
    public static void Fill(this User u, string name, string text)
    {
        u.TypeInto(u.Find<TextBox>(name), text);
        u.Press(PhysicalKey.Tab);
    }

    /// <summary>Opens the settings tab with its shortcut and clicks the page called <paramref name="page"/>.</summary>
    public static void OpenSettingsPage(this User u, string page)
    {
        u.Press(PhysicalKey.Comma, RawInputModifiers.Control);
        var list = u.Find<ListBox>(Localization.Loc.Instance["Settings.Tab"]);
        var index = list.Items.Cast<ViewModels.SettingsPage>().ToList().FindIndex(p => p.Title == page);
        if (index >= 0)
        {
            list.ScrollIntoView(index); // a user scrolls the page list to a page further down
            Harness.Pump();
        }

        u.Click(list.ContainerFromIndex(index) ?? throw new InvalidOperationException($"No settings page \"{page}\"."));
    }
}
