using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;
using static Dude.App.Tests.SqlServerEditorUiTests;

namespace Dude.App.Tests;

/// <summary>
/// T-SQL files and editor tabs: a file's encoding kept through saving, reopening and running on SQL Server, T-SQL
/// formatted when saved, tab size and tabs or spaces, and consoles in tabs side by side.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerEditorFilesUiTests(SqlServerUi ms)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    private static string Display(string name) => Core.Text.TextEncodings.Available.Single(e => e.Name == name).DisplayName;

    [AvaloniaFact]
    [Feature("EDIT-0070", "EDIT-0236")]
    public async Task A_t_sql_file_keeps_its_encoding_is_formatted_when_saved_and_runs_on_sql_server()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        ms.Add(h, "Main", database: "master");
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(h.Root, "tsql")).FullName, "cafe.sql");

        // A new file in Windows-1252, attached to SQL Server, formatted on save.
        u.OpenSettingsPage(T("Settings.Page.Language"));
        u.Check(T("Settings.FormatSqlOnSave"));
        u.Press(PhysicalKey.N, Ctrl);
        var file = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        u.PickScrolling(T("File.Encoding"), Display("windows-1252"));
        u.Pick(T("File.DataSource"), "Main");
        u.Click(u.Find<TextBox>("FileText"));
        u.Type("select N'café' as drink");
        dialogs.SaveAs.Enqueue(path);
        u.Press(PhysicalKey.S, Ctrl);
        await Until(() => File.Exists(path) && File.ReadAllText(path, System.Text.Encoding.Latin1).Contains("SELECT", StringComparison.Ordinal), "the formatted file");
        var bytes = File.ReadAllBytes(path);
        bytes.ShouldContain((byte)0xE9, "é in one byte");
        bytes.ShouldNotContain((byte)0xC3, "not UTF-8");
        File.ReadAllText(path, System.Text.Encoding.Latin1).ShouldContain("AS drink");
        h.ViewModel.Factory.CloseDockable(file);

        // Read back in its encoding, it runs on the server with the é intact.
        h.ViewModel.OpenFiles([path]);
        Harness.Pump();
        file = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        file.EncodingName.ShouldBe("windows-1252");
        file.Text.ShouldContain("N'café'");
        u.Pick(T("File.DataSource"), "Main");
        u.Click(T("File.Run"));
        await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel { IsRunning: false, Results.Count: 1 }, "the file run in a console");
        var console = (QueryConsoleViewModel)h.ViewModel.Factory.ActiveDocument!;
        console.Results.Single().Rows.Single()[0].ShouldBe("café");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EDIT-0208", "EDIT-0206", "EDIT-0051")]
    public async Task Tabs_indent_as_set_and_t_sql_consoles_sit_in_tabs_side_by_side()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = ms.Add(h, database: "master");

        // Tab inserts two spaces, then a tab character.
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.Check(T("Settings.TabSpaces"), true);
        u.SetNumber(T("Settings.TabSize"), 2);
        var first = h.ViewModel.OpenConsole(source);
        u.Write(h, first, "SELECT 1 AS one;");
        u.Press(PhysicalKey.Home, Ctrl);
        u.Press(PhysicalKey.Tab);
        first.Text.ShouldBe("  SELECT 1 AS one;");
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.Check(T("Settings.TabSpaces"), false);
        u.SetNumber(T("Settings.TabSize"), 8);
        u.Click(u.TabHeader(h, first));
        h.EditorOf(first).Options.IndentationSize.ShouldBe(8);
        u.Click(h.EditorOf(first));
        u.Press(PhysicalKey.Home, Ctrl);
        u.Press(PhysicalKey.Tab);
        first.Text.ShouldBe("\t  SELECT 1 AS one;");
        await Run(u, h, first, "SELECT 1 AS one;");

        // A second console in its own tab; the two side by side, each running its own query.
        var second = h.ViewModel.OpenConsole(source);
        await Run(u, h, second, "SELECT 2 AS two;");
        var f = h.ViewModel.Factory;
        f.Documents.VisibleDockables!.ShouldContain(first);
        f.Documents.VisibleDockables!.ShouldContain(second);
        u.Menu("_Window", T("Cmd.SplitRight"));
        f.DocumentGroups.Count(g => g.VisibleDockables!.Count > 0).ShouldBe(2);
        h.Screenshot("mssql-consoles-side-by-side");
        u.Click(u.TabHeader(h, first));
        f.ActiveDocument.ShouldBe(first);
        await Run(u, h, first, "SELECT 3 AS three;");
        first.Results.Single().Rows.Single()[0]!.ToString().ShouldBe("3");
        second.Results.Single().Rows.Single()[0]!.ToString().ShouldBe("2");
        u.Menu("_Window", T("Cmd.TabsLeft"));
        f.Documents.TabsLayout.ShouldBe(Dock.Model.Core.DocumentTabLayout.Left);
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EDIT-0050")]
    public async Task Tabs_sort_by_name_with_pinned_ones_first_and_the_oldest_close_beyond_the_limit()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = ms.Add(h, database: "master");
        var f = h.ViewModel.Factory;
        QueryConsoleViewModel Named(string name)
        {
            var console = h.ViewModel.OpenConsole(source);
            u.Menu("_Window", T("Cmd.RenameTab"));
            u.SelectAllAndType(name);
            u.Press(PhysicalKey.Enter);
            console.Title.ShouldBe(name);
            return console;
        }

        QueryConsoleViewModel[] Order() => [.. f.Documents.VisibleDockables!.OfType<QueryConsoleViewModel>()];

        // Sorted by name, the pinned tab staying first.
        var gamma = Named("Gamma");
        var alpha = Named("Alpha");
        var beta = Named("Beta");
        u.Menu("_Window", T("Cmd.PinTab"));
        Order().ShouldBe([beta, gamma, alpha]);
        u.Menu("_Window", T("Cmd.SortTabs"));
        Order().ShouldBe([beta, alpha, gamma]);
        f.ActiveDocument.ShouldBe(beta);

        // Alpha holds a transaction, so it never closes on its own.
        u.Click(u.TabHeader(h, alpha));
        await Run(u, h, alpha, "BEGIN TRANSACTION; SELECT 1 AS one;");
        alpha.InTransaction.ShouldBeTrue();

        // Under the limit nothing closes; beyond it the least recently used tabs that may close do.
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.SetNumber(T("Settings.MaxOpenTabs"), 6);
        var delta = h.ViewModel.OpenConsole(source);
        f.OpenDocuments.Count.ShouldBe(6, "the welcome page, settings and four consoles");
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.SetNumber(T("Settings.MaxOpenTabs"), 4);
        var epsilon = h.ViewModel.OpenConsole(source);
        Harness.Pump();
        f.OpenDocuments.Count.ShouldBe(4);
        f.OpenDocuments.ShouldNotContain(f.Welcome, "never looked at, it counts as the oldest");
        f.OpenDocuments.ShouldNotContain(gamma);
        f.OpenDocuments.ShouldNotContain(delta);
        f.OpenDocuments.ShouldContain(alpha);
        f.OpenDocuments.ShouldContain(beta);
        f.OpenDocuments.ShouldContain(epsilon);
        await h.Services.Connections.DisconnectAllAsync();
    }
}
