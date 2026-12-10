using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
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
        await Released(shown);
    }

    /// <summary>Weak references to the console's view and its result grid (no strong one stays behind on this frame).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] Shown(Harness h, QueryConsoleViewModel console)
    {
        var view = h.ViewOf(console);
        var grid = view.GetVisualDescendants().OfType<DataGrid>().First(g => g.IsEffectivelyVisible);
        return [new WeakReference(view), new WeakReference(grid)];
    }

    private static async Task Released(WeakReference[] references)
    {
        for (var i = 0; i < 40 && references.Any(r => r.IsAlive); i++)
        {
            Harness.Pump(); // the last layout and render work, and timers that stop themselves
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(50);
        }

        references.Count(r => r.IsAlive).ShouldBe(0, "views and grids of the closed console still in memory");
    }
}
