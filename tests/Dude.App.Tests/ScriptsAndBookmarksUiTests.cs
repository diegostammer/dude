using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Files;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Scripts exported to a folder (from the Files tool window and the file tab) and SQL bookmarks that say where they run.</summary>
public class ScriptsAndBookmarksUiTests
{
    private static string Exported(string folder, string name) => Path.Combine(folder, name);

    /// <summary>The detail text shown beside a tree row (a file's size and time, a bookmark's data source…).</summary>
    private static string? DetailOf(User u, string label) =>
        u.TreeRow(label).FindAncestorOfType<TreeViewItem>()!.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.DataContext is FileNode node && t.Text == node.Detail && t.Text is not null)
            .Select(t => t.Text).FirstOrDefault();

    [AvaloniaFact]
    [Feature("EDIT-0096")]
    public async Task Scripts_are_exported_to_a_folder_from_the_files_tool_and_from_their_tab()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var shop = h.Services.DataSources.Save(new DataSource { Name = "Shop", Database = "shop" });
        var scripts = Directory.CreateDirectory(h.Services.FilesFolderOf(shop)).FullName;
        File.WriteAllText(Path.Combine(scripts, "orders.sql"), "select * from orders;");
        File.WriteAllText(Path.Combine(scripts, "totals.sql"), "select sum(total) from orders;");
        var target = Directory.CreateDirectory(Path.Combine(h.Root, "exported")).FullName;

        // Two scripts picked with Ctrl+click in the Files tool window, exported from the context menu.
        u.Click(u.Find<ToggleButton>(T("Files.Title")));
        u.Open(T("Files.QueryFiles"));
        u.Open("Shop");
        u.Click(u.TreeRow("orders.sql"));
        u.Click(u.TreeRow("totals.sql"), modifiers: RawInputModifiers.Control);
        h.ViewModel.Factory.Files.SelectedFiles.Count.ShouldBe(2);
        dialogs.Folders.Enqueue(target);
        u.ChooseFromMenu(u.TreeRow("totals.sql"), T("Files.ExportToFolder"));
        await Until(() => File.Exists(Exported(target, "orders.sql")) && File.Exists(Exported(target, "totals.sql")), "the exported scripts");
        dialogs.Asked[^1].ShouldBe(T("Files.ExportToFolder"));
        File.ReadAllText(Exported(target, "totals.sql")).ShouldBe("select sum(total) from orders;");
        await Until(() => h.Services.Notifications.History[0].Message == Loc.Instance.Format("Files.Exported", 2, 2, target), "the report");

        // Exported again: each name already taken asks; one is overwritten, the other kept beside it.
        File.WriteAllText(Path.Combine(scripts, "orders.sql"), "select 2;");
        File.WriteAllText(Path.Combine(scripts, "totals.sql"), "select 3;");
        dialogs.Folders.Enqueue(target);
        u.ChooseFromMenu(u.TreeRow("totals.sql"), T("Files.ExportToFolder"));
        await Until(() => h.ViewModel.Choice.IsOpen, "the question about orders.sql");
        h.ViewModel.Choice.Message.ShouldBe(Loc.Instance.Format("Files.ExportClash", "orders.sql"));
        h.Screenshot("shell-export-name-taken");
        u.Answer(h, T("Files.Overwrite"));
        await Until(() => h.ViewModel.Choice is { IsOpen: true } choice && choice.Message.Contains("totals.sql", StringComparison.Ordinal), "the question about totals.sql");
        u.Answer(h, T("Files.KeepBoth"));
        await Until(() => File.Exists(Exported(target, "totals (2).sql")), "the second copy");
        File.ReadAllText(Exported(target, "orders.sql")).ShouldBe("select 2;");
        File.ReadAllText(Exported(target, "totals.sql")).ShouldBe("select sum(total) from orders;");
        File.ReadAllText(Exported(target, "totals (2).sql")).ShouldBe("select 3;");

        // One script, skipped when its name is taken.
        u.Click(u.TreeRow("orders.sql"));
        h.ViewModel.Factory.Files.SelectedFiles.ShouldBe([Path.Combine(scripts, "orders.sql")]);
        dialogs.Folders.Enqueue(target);
        u.ChooseFromMenu(u.TreeRow("orders.sql"), T("Files.ExportToFolder"));
        await Until(() => h.ViewModel.Choice.IsOpen, "the question about orders.sql again");
        u.Answer(h, T("Files.Skip"));
        await Until(() => h.Services.Notifications.History[0].Message == Loc.Instance.Format("Files.Exported", 0, 1, target), "the skipped export");

        // From the open file's tab: what the tab shows (not saved yet) is exported.
        u.DoubleClick(u.TreeRow("orders.sql"));
        await Until(() => h.ViewModel.Factory.ActiveDocument is FileDocumentViewModel { Path: { } p } && p.EndsWith("orders.sql", StringComparison.Ordinal), "the file tab");
        var file = (FileDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
        u.Click(u.Find<TextBox>(file.Title!));
        u.Press(PhysicalKey.End, RawInputModifiers.Control);
        u.Type(" -- not saved");
        file.IsModified.ShouldBeTrue();
        dialogs.Folders.Enqueue(target);
        u.Click(u.Find<Button>(T("File.ExportToFolder")));
        await Until(() => h.ViewModel.Choice.IsOpen, "the question from the tab");
        u.Answer(h, T("Files.KeepBoth"));
        await Until(() => File.Exists(Exported(target, "orders (2).sql")), "the tab's copy");
        File.ReadAllText(Exported(target, "orders (2).sql")).ShouldBe("select 2; -- not saved");
        File.ReadAllText(Path.Combine(scripts, "orders.sql")).ShouldBe("select 2;");
        file.IsModified.ShouldBeTrue();

        // Choosing no folder exports nothing.
        var reports = h.Services.Notifications.History.Count;
        dialogs.Folders.Enqueue(null);
        u.Click(u.Find<Button>(T("File.ExportToFolder")));
        Harness.Pump();
        h.Services.Notifications.History.Count.ShouldBe(reports);
    }

    [AvaloniaFact]
    [Feature("EDIT-0126")]
    public void Sql_bookmarks_show_their_connection_database_and_schema_in_the_files_tool_and_quick_load()
    {
        using var h = new Harness();
        var u = new User(h);
        var bookmarks = Directory.CreateDirectory(h.Services.SqlBookmarksFolder).FullName;
        File.WriteAllText(Path.Combine(bookmarks, "Ledger total.sql"),
            FrontMatter.Write([new("title", "Ledger total"), new("datasource", "Shop"), new("database", "archive"), new("schema", "ledger")]) + "select sum(amount) from entries;");
        File.WriteAllText(Path.Combine(bookmarks, "Plain.sql"), "select 1;");

        // The Files tool window lists each bookmark with where it runs.
        u.Click(u.Find<ToggleButton>(T("Files.Title")));
        u.Click(u.Find<Button>(T("Files.Refresh")));
        u.Open(T("Files.SqlBookmarks"));
        DetailOf(u, "Ledger total.sql").ShouldBe("Shop · archive · ledger");
        DetailOf(u, "Plain.sql").ShouldBeNull();
        h.Screenshot("shell-bookmark-location");

        // With file details shown, the place comes first.
        u.Click(u.Find<MenuItem>(T("Files.Options")));
        Harness.Pump();
        u.Click(u.Find<MenuItem>(T("Files.ShowDetails")));
        Harness.Pump();
        DetailOf(u, "Ledger total.sql")!.ShouldStartWith("Shop · archive · ledger · ");
        DetailOf(u, "Plain.sql")!.ShouldNotStartWith("Shop");

        // Quick Load says the same.
        u.Press(PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Alt);
        h.ViewModel.Palette.IsOpen.ShouldBeTrue();
        u.Type("Ledger");
        u.Find<TextBlock>(Loc.Instance.Format("QuickLoad.BookmarkOn", "Shop · archive · ledger")).IsEffectivelyVisible.ShouldBeTrue();
        h.Screenshot("shell-quick-load-bookmark");
        u.Press(PhysicalKey.Escape);
        u.Press(PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Alt);
        u.Type("Plain");
        u.Find<TextBlock>(T("QuickLoad.Bookmark")).IsEffectivelyVisible.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);
    }
}
