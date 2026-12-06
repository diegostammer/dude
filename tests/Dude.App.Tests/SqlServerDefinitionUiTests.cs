using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The definition of what a script names, on SQL Server as on every engine: in a tab of its own (go to definition) or
/// inline under the script (peek definition); and a stopped SQL Server's error log files opened from its log folder.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerDefinitionUiTests(SqlServerUi ms)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    private static void NoDefinition(QueryConsoleViewModel console, string because) => console.Output[^1].ShouldBe(T("Console.NoDefinition"), because);

    [AvaloniaFact]
    [Feature("EXPL-0011")]
    public async Task The_definition_of_a_name_in_the_script_opens_in_a_tab_or_inline()
    {
        var db = await ms.NewDatabaseAsync("defs", """
            CREATE TABLE dbo.orders (id int PRIMARY KEY, total decimal(9,2));
            GO
            CREATE PROCEDURE dbo.p_total AS SELECT SUM(total) FROM dbo.orders;
            GO
            CREATE VIEW dbo.v_gone AS SELECT id FROM dbo.orders;
            GO
            CREATE ROLE reporting;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = ms.Add(h, database: db);
            var console = h.ViewModel.OpenConsole(source);

            // Before the explorer has loaded the database it knows no definitions.
            u.Write(h, console, "SELECT * FROM orders");
            u.Press(PhysicalKey.F12, Ctrl);
            await Until(() => console.Output.Count > 0, "the answer");
            NoDefinition(console, "the explorer has not loaded the database");

            // Go to definition: the table's DDL in a tab of its own.
            await u.ExpandSource(h, "Shop");
            h.ViewModel.Factory.Show(console);
            u.Write(h, console, "SELECT * FROM orders");
            u.ChooseFromMenu(h.EditorOf(console), T("Console.GoToDefinition"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is DefinitionDocumentViewModel, "the definition tab");
            ((DefinitionDocumentViewModel)h.ViewModel.Factory.ActiveDocument!).Text.ShouldContain("CREATE TABLE");
            h.Screenshot("mssql-go-to-definition");

            // Peek definition: the procedure's source under the script, closed again.
            h.ViewModel.Factory.Show(console);
            u.Write(h, console, "EXEC dbo.p_total");
            u.ChooseFromMenu(h.EditorOf(console), T("Console.PeekDefinition"));
            await Until(() => console.PeekText is not null, "the peeked definition");
            console.PeekText!.ShouldContain("p_total");
            u.Find<SelectableTextBlock>(T("Console.PeekTitle")).Text.ShouldBe(console.PeekText);
            h.ViewModel.Factory.ActiveDocument.ShouldBe(console);
            h.Screenshot("mssql-peek-definition");
            u.Click(u.Find<Button>(T("Console.ClosePeek")));
            console.PeekText.ShouldBeNull();

            // What has no definition: another schema's name, a role, nothing at the caret, an object dropped since.
            var before = console.Output.Count;
            u.Write(h, console, "SELECT * FROM sales.orders");
            u.Press(PhysicalKey.F12, Ctrl);
            await Until(() => console.Output.Count > before, "the answer");
            NoDefinition(console, "no such table in that schema");
            before = console.Output.Count;
            u.Write(h, console, "SELECT * FROM x.reporting");
            u.Press(PhysicalKey.F12, Ctrl);
            await Until(() => console.Output.Count > before, "the answer");
            NoDefinition(console, "a role is in no schema");
            before = console.Output.Count;
            u.Write(h, console, "  ");
            u.Press(PhysicalKey.F12, Ctrl | RawInputModifiers.Alt);
            await Until(() => console.Output.Count > before, "the answer");
            NoDefinition(console, "no name at the caret");
            await ms.SqlAsync("DROP VIEW dbo.v_gone;", db);
            before = console.Output.Count;
            u.Write(h, console, "SELECT * FROM v_gone");
            u.Press(PhysicalKey.F12, Ctrl);
            await Until(() => console.Output.Count > before, "the answer");
            NoDefinition(console, "the server no longer has the view");

            // A data source the explorer hides knows no definitions either.
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.Organise"), T("Explorer.Hide"));
            h.ViewModel.Factory.Show(console);
            before = console.Output.Count;
            u.Write(h, console, "SELECT * FROM orders");
            u.Press(PhysicalKey.F12, Ctrl);
            await Until(() => console.Output.Count > before, "the answer");
            NoDefinition(console, "the data source is hidden in the explorer");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0217")]
    public async Task A_stopped_servers_error_logs_open_from_its_log_folder()
    {
        using var h = new Harness();
        var u = new User(h);
        h.Services.DataSources.Save(ms.Add(h, "Stopped", "master") with { Port = 1 });
        var folder = Directory.CreateDirectory(Path.Combine(h.Root, "mssql-log")).FullName;
        File.WriteAllText(Path.Combine(folder, "errorlog"), "2026-12-01 09:00:00.12 Server      SQL Server is starting at normal priority base (=7).\n", Encoding.Unicode);
        File.WriteAllText(Path.Combine(folder, "errorlog.1"), "2026-11-30 09:00:00.12 Server      The previous start.\n", Encoding.Unicode);
        File.WriteAllText(Path.Combine(folder, "other.txt"), "not a log");
        void Open() => u.ChooseFromSubmenu(u.TreeRow("Stopped"), T("Explorer.AdminMenu"), T("MsLog.OpenOffline"));

        // Asked for the folder: dropped, left empty, or one without logs changes nothing.
        Open();
        await Until(() => h.ViewModel.Prompt.IsOpen, "the folder question");
        h.ViewModel.Prompt.Text.ShouldBe(ExplorerToolViewModel.SqlServerLogFolder);
        u.Press(PhysicalKey.Escape);
        Open();
        await Until(() => h.ViewModel.Prompt.IsOpen, "the folder question");
        u.AnswerPrompt(string.Empty);
        Open();
        await Until(() => h.ViewModel.Prompt.IsOpen, "the folder question");
        u.AnswerPrompt(Path.Combine(h.Root, "nowhere"));
        await Until(() => h.Services.Notifications.History.Any(n => n.Message == string.Format(System.Globalization.CultureInfo.CurrentCulture, T("MsLog.NoLogFiles"), Path.Combine(h.Root, "nowhere"))), "no logs there");
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().ShouldBeEmpty();

        // The log folder: the current log and its archive open as text, without the server.
        Open();
        await Until(() => h.ViewModel.Prompt.IsOpen, "the folder question");
        u.AnswerPrompt(folder);
        await Until(() => h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Count() == 2, "the logs");
        var logs = h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().ToList();
        logs.Select(l => Path.GetFileName(l.Path)).ShouldBe(["errorlog", "errorlog.1"]);
        logs[0].Text.ShouldContain("SQL Server is starting");
        h.Services.Connections.IsConnected(h.Services.DataSources.FindByName("Stopped")!.Id).ShouldBeFalse();
        h.Screenshot("mssql-offline-log");
    }
}
