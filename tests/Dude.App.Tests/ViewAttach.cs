using Avalonia.Controls;

namespace Dude.App.Tests;

/// <summary>Shows a view in the harness window and takes it away again, once per data context given.</summary>
public static class ViewAttach
{
    /// <summary>
    /// Attaches and detaches a new <paramref name="view"/> for each context: views start or stop only a document of
    /// their own, so an unrelated context ("not a document") must pass quietly.
    /// </summary>
    public static void Cycle(Harness h, Func<Control> view, params object?[] contexts)
    {
        ArgumentNullException.ThrowIfNull(h);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(contexts);
        var main = h.Window.Content;
        foreach (var context in contexts)
        {
            var shown = view();
            shown.DataContext = context;
            h.Window.Content = shown;
            Harness.Pump();
            TopLevel.GetTopLevel(shown).ShouldBe(h.Window, shown.GetType().Name);
            h.Window.Content = main;
            Harness.Pump();
        }
    }
}
