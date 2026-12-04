using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Dude.App.Localization;
using Dude.App.ViewModels;

namespace Dude.App.Tests;

/// <summary>What a user does with data sources, profiles and saved passwords, for the end-to-end tests.</summary>
internal static class ConnectionUserExtensions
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

    /// <summary>Clicks "New connection" in the explorer and returns the editor that opens.</summary>
    public static DataSourceEditorViewModel NewDataSource(this User u, Harness h)
    {
        u.Click(u.Find<Button>(T("Explorer.NewConnection")));
        return h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
    }

    /// <summary>Opens a tab of a tabbed page by its header.</summary>
    public static void Tab(this User u, string key) => u.Click(u.Find<TabItem>(T(key)));

    /// <summary>Types the answer into the open prompt and presses Enter.</summary>
    public static void AnswerPrompt(this User u, string text)
    {
        Harness.Pump();
        u.SelectAllAndType(text);
        u.Press(PhysicalKey.Enter);
    }

    /// <summary>Runs a command the way a user does: Find action (Ctrl+Shift+A), its title, Enter.</summary>
    public static void RunCommand(this User u, string titleKey)
    {
        u.Press(PhysicalKey.A, RawInputModifiers.Control | RawInputModifiers.Shift);
        u.Type(T(titleKey));
        u.Press(PhysicalKey.Enter);
    }

    /// <summary>Types into the text box (or auto-complete box) with this accessible name, replacing its text.</summary>
    public static void FillField(this User u, string name, string text)
    {
        Control box = (Control?)u.TryFind<TextBox>(name) ?? u.Find<AutoCompleteBox>(name);
        u.TypeInto(box, text);
    }

    /// <summary>Clicks an answer of the open multiple-choice question.</summary>
    public static void Answer(this User u, Harness h, string answer)
    {
        Harness.Pump();
        var overlay = h.Window.FindControl<Panel>("ChoiceOverlay") ?? throw new InvalidOperationException("No choice overlay.");
        u.Click(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(overlay).OfType<Button>().First(b => b.Content as string == answer));
    }

    /// <summary>Types SQL into the active console and runs it all; waits until it finished.</summary>
    public static async Task<QueryConsoleViewModel> RunInConsole(this User u, Harness h, string sql)
    {
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        var before = console.Output.Count;
        u.TypeInto(u.Find<Control>(T("Console.Editor")), sql);
        u.Click(u.Find<Button>(T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Output.Count > before, "the script to run");
        return console;
    }

    /// <summary>Every visible control with this accessible name, in the order they show (repeated forms).</summary>
    public static IReadOnlyList<TControl> All<TControl>(this User u, Harness h, string name)
        where TControl : Control
    {
        Harness.Pump();
        return [.. Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(h.Window).OfType<TControl>()
            .Where(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == name)];
    }

    /// <summary>The text of a visible text box, found by its accessible name.</summary>
    public static string? TextOf(this User u, string name) => u.Find<TextBox>(name).Text;
}
