using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;

namespace Dude.App.Tests;

/// <summary>
/// Drives the real window the way a person does, for end-to-end tests: clicks on what is shown, right-click menus,
/// typing, keys, combo boxes and drag and drop. Controls are found by what a user sees or a screen reader announces
/// (their text or accessible name), never by calling view-model methods. Everything operated is recorded for the
/// end-to-end coverage check (<see cref="UiCoverage"/>).
/// </summary>
public sealed class User
{
    private readonly Harness h;
    private int _operating;

    public User(Harness harness)
    {
        h = harness;

        // Commands count as covered only when user input ran them (a shortcut, a menu, the palette).
        h.Services.Commands.Executed += (_, command) =>
        {
            if (_operating > 0)
            {
                UiCoverage.Record("command:" + command.Id);
            }
        };
    }

    private Window Window => h.Window;

    /// <summary>Runs one user action, recording the settings it changed.</summary>
    private void Operate(Action action)
    {
        var before = _operating == 0 ? UiCoverage.Snapshot(h.Services.Settings.Current) : null;
        _operating++;
        try
        {
            action();
        }
        finally
        {
            _operating--;
            if (before is not null)
            {
                Harness.Pump();
                UiCoverage.RecordSettingChanges(before, UiCoverage.Snapshot(h.Services.Settings.Current));
            }
        }
    }

    private Control? Focused => TopLevel.GetTopLevel(Window)?.FocusManager?.GetFocusedElement() as Control;

    /// <summary>Everything on screen: open menus and drop-downs first, then the window.</summary>
    private IEnumerable<Visual> Everything()
    {
        var popups = Window.GetVisualDescendants().OfType<Popup>().Where(p => p.IsOpen).Select(p => p.Child).OfType<Visual>();
        var menus = Window.GetVisualDescendants().OfType<Control>().Select(c => c.ContextMenu).OfType<ContextMenu>().Where(m => m.IsOpen).Distinct();
        return popups.Concat(menus).Append(Window).SelectMany(r => r.GetSelfAndVisualDescendants());
    }

    private static string Describe(Visual visual) =>
        visual.GetType().Name + (visual is Control { Name: { } name } ? $" '{name}'" : string.Empty)
            + (visual is Control c && AutomationProperties.GetName(c) is { Length: > 0 } label ? $" \"{label}\"" : string.Empty);

    private static bool Shown(Visual visual) =>
        visual.IsEffectivelyVisible && visual.GetSelfAndVisualAncestors().OfType<InputElement>().All(e => e.IsEffectivelyEnabled || e is not Control);

    /// <summary>A visible control whose accessible name, or text, is <paramref name="name"/>.</summary>
    public T Find<T>(string name)
        where T : Control
    {
        Harness.Pump();
        return TryFind<T>(name) ?? throw new InvalidOperationException($"No visible {typeof(T).Name} named \"{name}\" on screen.");
    }

    public T? TryFind<T>(string name)
        where T : Control =>
        Everything().OfType<T>()
            .FirstOrDefault(c => c.IsEffectivelyVisible && Matches(c, name));

    private static bool Matches(Control control, string name) =>
        AutomationProperties.GetName(control) == name || control.Name == name || control switch
        {
            TextBlock t => t.Text == name,
            MenuItem m => m.Header as string == name,
            ContentControl { Content: string text } => text == name,
            _ => false,
        };

    /// <summary>Moves the mouse onto the control's centre and clicks (left by default).</summary>
    public void Click(Control control, MouseButton button = MouseButton.Left, RawInputModifiers modifiers = RawInputModifiers.None) => Operate(() =>
    {
        Harness.Pump();
        var (surface, point) = Centre(control);
        UiCoverage.RecordControl(control);
        surface.MouseMove(point, modifiers);
        surface.MouseDown(point, button, modifiers);
        surface.MouseUp(point, button, modifiers);
        Harness.Pump();
    });

    /// <summary>
    /// Clicks <paramref name="control"/> at <paramref name="at"/> (in the control's own coordinates), such as a line of a
    /// gutter, with keys held down; <paramref name="clicks"/> 2 is a double click.
    /// </summary>
    public void ClickAt(Control control, Point at, MouseButton button = MouseButton.Left, RawInputModifiers modifiers = RawInputModifiers.None, int clicks = 1) => Operate(() =>
    {
        Harness.Pump();
        var surface = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("The control is not on screen.");
        Shown(control).ShouldBeTrue($"{control.GetType().Name} is not visible or not enabled");
        var point = control.TranslatePoint(at, surface) ?? throw new InvalidOperationException("The control has no position on screen.");
        UiCoverage.RecordControl(control);
        surface.MouseMove(point, modifiers);
        AtOneInstant(surface, () =>
        {
            for (var i = 0; i < clicks; i++)
            {
                surface.MouseDown(point, button, modifiers);
                surface.MouseUp(point, button, modifiers);
            }
        });

        Harness.Pump();
    });

    /// <summary>Presses the left button on <paramref name="control"/> at <paramref name="from"/>, moves to <paramref name="to"/> (both in the control's own coordinates) and lets go, as a slider or thumb is dragged.</summary>
    public void Slide(Control control, Point from, Point to) => Operate(() =>
    {
        Harness.Pump();
        var surface = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("The control is not on screen.");
        var start = control.TranslatePoint(from, surface) ?? throw new InvalidOperationException("The control has no position on screen.");
        var end = control.TranslatePoint(to, surface)!.Value;
        UiCoverage.RecordControl(control);
        surface.MouseMove(start);
        surface.MouseDown(start, MouseButton.Left);
        surface.MouseMove(end, RawInputModifiers.LeftMouseButton);
        surface.MouseUp(end, MouseButton.Left);
        Harness.Pump();
    });

    /// <summary>Turns the mouse wheel over the control's centre (positive Y scrolls up), with keys held down.</summary>
    public void Wheel(Control control, Vector delta, RawInputModifiers modifiers = RawInputModifiers.None) => Operate(() =>
    {
        Harness.Pump();
        var (surface, point) = Centre(control);
        UiCoverage.RecordControl(control);
        surface.MouseMove(point, modifiers);
        surface.MouseWheel(point, delta, modifiers);
        Harness.Pump();
    });

    /// <summary>Moves the mouse onto <paramref name="control"/> at <paramref name="at"/> and leaves it there (hover help appears).</summary>
    public void Hover(Control control, Point at) => Operate(() =>
    {
        Harness.Pump();
        var surface = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("The control is not on screen.");
        var point = control.TranslatePoint(at, surface) ?? throw new InvalidOperationException("The control has no position on screen.");
        UiCoverage.RecordControl(control);
        surface.MouseMove(point);
        Harness.Pump();
    });

    /// <summary>Clicks the visible control named <paramref name="name"/> (button, menu item, text…).</summary>
    public void Click(string name) => Click(Find<Control>(name));

    /// <summary>
    /// Double-clicks where <paramref name="control"/> is: both clicks go to the same point on screen, as a mouse does,
    /// even when the first click makes the view rebuild the control under it.
    /// </summary>
    public void DoubleClick(Control control) => Operate(() =>
    {
        Harness.Pump();
        var (surface, point) = Centre(control);
        UiCoverage.RecordControl(control);
        surface.MouseMove(point);
        AtOneInstant(surface, () =>
        {
            for (var i = 0; i < 2; i++)
            {
                surface.MouseDown(point, MouseButton.Left);
                surface.MouseUp(point, MouseButton.Left);
                Harness.Pump();
            }
        });
    });

    /// <summary>
    /// Runs the clicks of a double click at one instant of the window's input clock, as a user's quick double click. The
    /// headless window stamps input with the real time, and the layout and rendering run between the clicks can outlast
    /// the half second a double click allows on a loaded machine: the second click would count as a single one.
    /// </summary>
    private static void AtOneInstant(TopLevel surface, Action clicks)
    {
        var clock = surface.PlatformImpl?.GetType().GetField("_st", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(surface.PlatformImpl)
            as System.Diagnostics.Stopwatch ?? throw new InvalidOperationException("The headless window's input clock was not found (did Avalonia change it?).");
        clock.Stop();
        try
        {
            clicks();
        }
        finally
        {
            clock.Start();
        }
    }

    /// <summary>Right-clicks <paramref name="target"/> and chooses <paramref name="item"/> in its context menu.</summary>
    public void ChooseFromMenu(Control target, string item)
    {
        Click(target, MouseButton.Right);
        var menuItem = Everything().OfType<MenuItem>()
            .FirstOrDefault(m => m.IsEffectivelyVisible && m.Header as string == item)
            ?? throw new InvalidOperationException($"The context menu has no visible item \"{item}\".");
        menuItem.IsEffectivelyEnabled.ShouldBeTrue($"menu item \"{item}\" is disabled");
        menuItem.BringIntoView(); // a menu taller than the window scrolls, as a user would scroll it
        Harness.Pump();
        Click(menuItem);
    }

    /// <summary>The tree row showing <paramref name="label"/>.</summary>
    public Control TreeRow(string label)
    {
        Harness.Pump();
        return Window.GetVisualDescendants().OfType<TreeViewItem>()
            .Select(i => i.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == label && t.IsEffectivelyVisible && t.FindAncestorOfType<TreeViewItem>() == i))
            .FirstOrDefault(t => t is not null)
            ?? throw new InvalidOperationException($"No tree row \"{label}\" is shown.");
    }

    /// <summary>Clicks the expand/collapse arrow of the tree row showing <paramref name="label"/>.</summary>
    public void ToggleExpanded(string label)
    {
        var item = TreeRow(label).FindAncestorOfType<TreeViewItem>()!;
        var arrow = item.GetVisualDescendants().OfType<ToggleButton>().First(t => t.FindAncestorOfType<TreeViewItem>() == item);
        Click(arrow);
    }

    /// <summary>Clicks into the text box, selects all it holds and types <paramref name="text"/> over it.</summary>
    public void TypeInto(Control box, string text)
    {
        Click(box);
        SelectAllAndType(text);
    }

    public void TypeInto(string name, string text) => TypeInto(Find<Control>(name), text);

    /// <summary>Replaces the focused text box's content by typing.</summary>
    public void SelectAllAndType(string text) => Operate(() =>
    {
        UiCoverage.RecordControl(Focused);
        Window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
        Window.KeyReleaseQwerty(PhysicalKey.A, RawInputModifiers.Control);
        Window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        Window.KeyReleaseQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        if (text.Length > 0)
        {
            Window.KeyTextInput(text);
        }

        Harness.Pump();
    });

    /// <summary>Types into whatever has the keyboard focus.</summary>
    public void Type(string text) => Operate(() =>
    {
        UiCoverage.RecordControl(Focused);
        Window.KeyTextInput(text);
        Harness.Pump();
    });

    /// <summary>Presses a key (with modifiers) on whatever has the keyboard focus, as a user's shortcut or keystroke.</summary>
    public void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None) => Operate(() =>
    {
        UiCoverage.RecordControl(Focused);
        UiCoverage.Record($"key:{(modifiers == RawInputModifiers.None ? string.Empty : modifiers + "+")}{key}");
        Window.KeyPressQwerty(key, modifiers);
        Window.KeyReleaseQwerty(key, modifiers);
        Harness.Pump();
    });

    /// <summary>
    /// Closes menus left open before choosing again. Escape closes the focused menu; when a swallowed click left a menu
    /// open with nothing focused, Escape goes nowhere and a user would click away, so the remaining menus are closed.
    /// </summary>
    public void CloseMenus()
    {
        for (var i = 0; i < 3; i++)
        {
            Press(PhysicalKey.Escape);
        }

        foreach (var menu in Window.GetVisualDescendants().OfType<ContextMenu>().Where(m => m.IsOpen).ToList())
        {
            menu.Close();
        }

        Harness.Pump();
    }

    /// <summary>Opens the combo box and clicks the entry showing <paramref name="text"/>.</summary>
    public void Pick(ComboBox combo, string text)
    {
        Click(combo);
        var item = Everything().OfType<ComboBoxItem>()
            .FirstOrDefault(i => i.IsEffectivelyVisible && (i.Content?.ToString() == text || i.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text)))
            ?? throw new InvalidOperationException($"The drop-down has no entry \"{text}\".");
        Click(item);
    }

    public void Pick(string comboName, string text) => Pick(Find<ComboBox>(comboName), text);

    /// <summary>Checks or clears a check box by clicking it when needed.</summary>
    public void Check(string name, bool value = true)
    {
        var box = Find<CheckBox>(name);
        if (box.IsChecked != value)
        {
            Click(box);
        }
    }

    /// <summary>
    /// Presses on <paramref name="from"/>, drags past the threshold, and drops <paramref name="data"/> on
    /// <paramref name="to"/> (or at <paramref name="at"/>, window coordinates), as the platform reports a drag and drop;
    /// <paramref name="modifiers"/> are the keys held at the drop (Ctrl to copy); <paramref name="grab"/> is where the
    /// press is (window coordinates) instead of the middle of <paramref name="from"/>.
    /// </summary>
    public void Drag(Control from, IDataTransfer data, Control? to = null, Point? at = null, RawInputModifiers modifiers = RawInputModifiers.None, Point? grab = null) => Operate(() =>
    {
        UiCoverage.Record("drag:" + UiCoverage.ViewOf(from));
        var (surface, start) = Centre(from);
        start = grab ?? start;
        surface.MouseMove(start);
        surface.MouseDown(start, MouseButton.Left);
        surface.MouseMove(start + new Point(12, 12));
        Harness.Pump();
        var target = to is null ? at ?? new Point(10, Window.Bounds.Height - 60) : Centre(to).Point;
        foreach (var step in new[] { RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop })
        {
            Window.DragDrop(target, step, data, DragDropEffects.Move | DragDropEffects.Copy, modifiers);
            Harness.Pump();
        }

        surface.MouseUp(target, MouseButton.Left);
        Harness.Pump();
    });

    private (TopLevel Surface, Point Point) Centre(Control control)
    {
        control.BringIntoView(); // a user scrolls to what they want to click
        Harness.Pump();
        var surface = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("The control is not on screen.");
        Shown(control).ShouldBeTrue($"{control.GetType().Name} is not visible or not enabled");

        // Hit testing uses the rendered scene, which can lag a scroll by a frame under load: a user clicks once the screen
        // shows the control, so wait (briefly) for it to be drawn there. A control that stays covered is a real overlap.
        for (var attempt = 0; ; attempt++)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), surface)
                ?? throw new InvalidOperationException("The control has no position on screen.");
            if (surface.InputHitTest(point) is not Visual hit || hit == control || hit.GetVisualAncestors().Contains(control) || control.GetVisualAncestors().Contains(hit))
            {
                return (surface, point);
            }

            if (attempt == 50)
            {
                throw new InvalidOperationException($"{Describe(control)} is covered by {Describe(hit)} at {point}.");
            }

            Thread.Sleep(10);
            Harness.Pump();
        }
    }
}
