using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server results as a user sets them up: the toolbar above results shown or hidden, the shortcuts that send results
/// to the grid, to text or to a file, and the characters kept of long and XML values in the grid and in text.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerResultsRestUiTests(SqlServerUi ms)
{
    private static async Task Settled(QueryConsoleViewModel console, Func<bool> done, string what)
    {
        try
        {
            await Until(() => !console.IsRunning && done(), what);
        }
        catch (TimeoutException e)
        {
            throw new TimeoutException(e.Message + ": " + string.Join(" | ", console.Output), e);
        }
    }

    private static async Task Run(User u, Harness h, QueryConsoleViewModel console, string sql)
    {
        var before = console.Log.Count;
        u.Write(h, console, sql);
        u.Click(h.In<Button>(console, T("Console.Run")));
        await Settled(console, () => console.Log.Count > before, "the statement to run");
    }

    private static bool BarShown(Harness h, QueryConsoleViewModel console) =>
        h.ViewOf(console).GetVisualDescendants().OfType<ToggleButton>().Any(b => b.IsEffectivelyVisible && b.Content as string == T("Console.Pin"));

    private static void Options(User u, Harness h, QueryConsoleViewModel console) => u.Click(h.In<ToggleButton>(console, T("Console.Options")));

    [AvaloniaFact]
    [Feature("GRID-0012", "GRID-0225", "GRID-0232")]
    public async Task Results_go_to_grid_text_or_file_by_shortcut_with_their_toolbar_and_character_limits()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;

        // Settings: the limits of XML values and of text columns, and no toolbar above results.
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.SetNumber(T("Settings.MaxShownXmlLength"), 12);
        u.SetNumber(T("Settings.MaxTextColumnLength"), 5);
        u.Check(T("Settings.ShowResultBar"), false);
        var execution = h.Services.Settings.Current.Execution;
        (execution.MaxShownXmlLength, execution.MaxTextColumnLength, execution.ShowResultBar).ShouldBe((12, 5, false));

        var console = h.ViewModel.OpenConsole(ms.Add(h, database: "master"));
        console.ShowResultBar.ShouldBeFalse();
        await Run(u, h, console, "SELECT N'abcdefghij' AS word, CAST(N'<a>0123456789</a>' AS xml) AS doc");
        BarShown(h, console).ShouldBeFalse();
        var grid = h.ViewOf(console).GetVisualDescendants().OfType<DataGrid>().First(g => g.IsEffectivelyVisible && g.ItemsSource is not null);
        var cells = grid.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        cells.ShouldContain("abcdefghij");
        cells.ShouldContain(c => c != null && c.StartsWith("<a>012345678", StringComparison.Ordinal) && c.Length < 17);

        // The console's own switch brings the toolbar back.
        Options(u, h, console);
        u.Check(T("Console.ShowResultBar"));
        Options(u, h, console);
        BarShown(h, console).ShouldBeTrue();

        // Results to text: each value cut at the column limit.
        u.Click(h.EditorOf(console));
        u.Press(PhysicalKey.X, RawInputModifiers.Control | RawInputModifiers.Alt | RawInputModifiers.Shift);
        console.ResultsAsText.ShouldBeTrue();
        console.Output[^1].ShouldBe(string.Format(T("Console.DestinationSet"), T("Console.ResultsToText")));
        await Run(u, h, console, "SELECT N'abcdefghij' AS word");
        console.Output.ShouldContain(line => line.Contains("abcde", StringComparison.Ordinal) && !line.Contains("abcdef", StringComparison.Ordinal));

        // Results to a file: the run asks for the file and writes every row there.
        u.Click(h.EditorOf(console));
        u.Press(PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Alt | RawInputModifiers.Shift);
        (console.ResultsToFile, console.ResultsAsText).ShouldBe((true, false));
        var file = Path.Combine(h.Root, "words.csv");
        dialogs.SaveAs.Enqueue(file);
        u.Write(h, console, "SELECT N'one' AS word UNION ALL SELECT N'two'");
        u.Click(h.In<Button>(console, T("Console.Run")));
        await Settled(console, () => File.Exists(file) && File.ReadAllLines(file).Length == 3, "the file");

        // Back to the grid; the options panel shows the destination as a switch too.
        u.Click(h.EditorOf(console));
        u.Press(PhysicalKey.G, RawInputModifiers.Control | RawInputModifiers.Alt | RawInputModifiers.Shift);
        (console.ResultsToFile, console.ResultsAsText).ShouldBe((false, false));
        Options(u, h, console);
        u.Check(T("Console.ResultsToFile"));
        Options(u, h, console);
        console.ResultsToFile.ShouldBeTrue();
        await h.Services.Connections.DisconnectAllAsync();
    }
}
