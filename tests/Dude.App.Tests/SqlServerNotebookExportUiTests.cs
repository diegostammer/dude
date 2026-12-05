using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>A SQL Server console saved as a notebook from the editor's menu and the palette: a code cell per batch, its comments as text.</summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerNotebookExportUiTests(SqlServerUi ms)
{
    [AvaloniaFact]
    [Feature("EDIT-0011")]
    public async Task The_console_is_exported_as_a_notebook()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var console = h.ViewModel.OpenConsole(ms.Add(h, database: "master"));
        u.Write(h, console, "-- Databases\nSELECT name FROM sys.databases;\nGO\nSELECT @@VERSION;\n");

        var file = Path.Combine(h.Root, "console.ipynb");
        dialogs.SaveAs.Enqueue(file);
        u.ChooseFromMenu(h.EditorOf(console), T("Console.ExportNotebook"));
        await Until(() => File.Exists(file), "the notebook");
        var cells = JsonNode.Parse(await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken))!["cells"]!.AsArray();
        cells.Select(c => c!["cell_type"]!.GetValue<string>()).ShouldBe(["markdown", "code", "code"]);
        string.Concat(cells[1]!["source"]!.AsArray().Select(l => l!.GetValue<string>())).ShouldBe("SELECT name FROM sys.databases;");
        console.Output.ShouldContain(string.Format(T("Console.SavedAs"), file));

        // From the palette; cancelling the file dialog writes nothing.
        File.Delete(file);
        u.RunFromPalette(T("Console.ExportNotebook"));
        File.Exists(file).ShouldBeFalse();
        await h.Services.Connections.DisconnectAllAsync();
    }
}
