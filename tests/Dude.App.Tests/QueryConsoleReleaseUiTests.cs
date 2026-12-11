using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// A console lets go of the views it was shown in: a result follows its tab and grids only while they are on screen,
/// so a console kept to be reopened, or one behind another tab, does not keep old views and grids in memory.
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class QueryConsoleReleaseUiTests(PostgresUi pg)
{
    [AvaloniaFact]
    public async Task A_console_lets_the_views_it_left_go_even_while_it_is_kept_to_reopen()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h);
        var console = h.ViewModel.OpenConsole(source);
        u.Write(h, console, "SELECT 1 AS n");
        u.Press(PhysicalKey.Enter, RawInputModifiers.Control);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the result");
        var shown = Shown(h, console);

        // Another tab in front, then the console again: it is drawn in a view again.
        var other = h.ViewModel.OpenConsole(source);
        Harness.Pump();
        h.ViewModel.Factory.ActiveDocument.ShouldBe(other);
        h.ViewModel.Factory.Show(console);
        shown = [.. shown, .. Shown(h, console)];

        // Closed, the console is kept to be reopened, with its result; its views and grids go.
        u.Press(PhysicalKey.W, RawInputModifiers.Control);
        h.ViewModel.Factory.OpenDocuments.ShouldNotContain(console);
        h.ViewModel.Factory.ClosedTabs.ShouldContain(console);
        console.Results.Count.ShouldBe(1);
        h.ViewModel.Factory.Show(other); // its tab picked
        u.Write(h, other, "SELECT 2 AS n"); // the pointer and the keyboard in the other console
        await Released(h, console, shown);
    }

    /// <summary>A control shown for the console, weakly held, with what it was (no strong reference stays on this frame).</summary>
    private sealed record Seen(WeakReference Reference, string What);

    /// <summary>Weak references to the console's view and its result grid.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Seen[] Shown(Harness h, QueryConsoleViewModel console)
    {
        var view = h.ViewOf(console);
        var grid = view.GetVisualDescendants().OfType<DataGrid>().First(g => g.IsEffectivelyVisible);
        return [new(new WeakReference(view), Name(view)), new(new WeakReference(grid), Name(grid))];
    }

    private static string Name(object o) => $"{o.GetType().Name}#{RuntimeHelpers.GetHashCode(o)}";

    /// <summary>Lets Avalonia settle (layout, render, timers, finalizers), then expects every control gone.</summary>
    private static async Task Released(Harness h, QueryConsoleViewModel console, Seen[] seen)
    {
        for (var i = 0; i < 40 && seen.Any(s => s.Reference.IsAlive); i++)
        {
            h.Window.UpdateLayout();
            Harness.Pump(); // the last layout and render work, and timers that stop themselves
            for (var j = 0; j < 3; j++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            GC.Collect();
            await Task.Delay(50);
        }

        seen.Count(s => s.Reference.IsAlive).ShouldBe(0, Report(console, seen));
    }

    /// <summary>What is still alive, where it hangs, and who still listens to the closed console and its result.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Report(QueryConsoleViewModel console, Seen[] seen)
    {
        var lines = new List<string> { "views and grids of the closed console still in memory:" };
        foreach (var (reference, what) in seen)
        {
            if (reference.Target is not Control control)
            {
                lines.Add($"  {what}: collected");
                continue;
            }

            lines.Add($"  {what}: ALIVE, attached={control.IsAttachedToVisualTree()}, visual parent={Describe(control.GetVisualParent())}, "
                + $"logical parent={Describe(control.Parent)}, data context={Describe(control.DataContext)}");
        }

        lines.Add("  listeners of the console: " + Listeners(console, typeof(ObservableObject), "PropertyChanged"));
        lines.Add("  listeners of its results list: " + Listeners(console.Results, typeof(ObservableCollection<ResultTabViewModel>), "CollectionChanged"));
        foreach (var result in console.Results)
        {
            lines.Add("  listeners of the result: " + Listeners(result, typeof(ObservableObject), "PropertyChanged") + "; mask: " + Listeners(result, typeof(ResultTabViewModel), "MaskChanged"));
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string Describe(object? o) => o is null ? "none" : Name(o);

    /// <summary>The handlers on an event (by its backing field): the class and method of each.</summary>
    private static string Listeners(object source, Type declaring, string name)
    {
        var handlers = (declaring.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(source) as Delegate)?.GetInvocationList() ?? [];
        return handlers.Length == 0 ? "none" : string.Join(", ", handlers.Select(d => $"{d.Method.DeclaringType?.FullName}.{d.Method.Name} (target {d.Target?.GetType().FullName ?? "static"})"));
    }
}
