using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Sdk.Metadata;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// What a user does to explorer rows with the mouse and keyboard on PostgreSQL: the data source row's inline actions,
/// renaming in place (F2, then Enter, Escape or a click elsewhere), double-clicks set to open the designer or insert the
/// name, and dragging folders and objects about the tree.
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class ExplorerRowUiTests(PostgresUi pg)
{
    private static void ViewOption(User u, params string[] path)
    {
        u.Click(u.Find<MenuItem>(T("Explorer.ViewOptions")));
        foreach (var item in path)
        {
            u.Click(u.Find<MenuItem>(item));
        }

        Harness.Pump();
    }

    private static DataTransfer Carrying(string key)
    {
        var item = new DataTransferItem();
        item.Set(ExplorerToolView.NodeFormat, key);
        var data = new DataTransfer();
        data.Add(item);
        return data;
    }

    [AvaloniaFact]
    [Feature("EXPL-0006", "EXPL-0204", "EXPL-0014", "EXPL-0156")]
    public async Task Rows_act_inline_rename_in_place_and_answer_double_clicks_as_set()
    {
        var schema = $"rows_{Guid.NewGuid():N}"[..13];
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.items (id int PRIMARY KEY); CREATE FUNCTION {schema}.answer() RETURNS int LANGUAGE sql AS 'SELECT 42'; CREATE TABLE {schema}.events (id int, at date) PARTITION BY RANGE (at); CREATE TABLE {schema}.events_2026 PARTITION OF {schema}.events FOR VALUES FROM ('2026-01-01') TO ('2027-01-01');");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            var source = await u.ExpandSource(h, "Shop");
            var explorer = h.ViewModel.Factory.Explorer;
            ObjectNode Node(string label) => h.Nodes().OfType<ObjectNode>().Single(n => n.Label == label && n.Model.Ancestor(ObjectKind.Schema)?.Name == schema);

            // The data source row's inline actions: refresh, edit, delete (declined).
            var row = u.TreeRow("Shop");
            u.Hover(row, new Point(row.Bounds.Width / 2, row.Bounds.Height / 2));
            u.Click(u.Find<Button>(T("Explorer.RowRefresh")));
            await Until(() => source is { IsLoading: false, Model: not null }, "the refresh");
            u.Click(u.Find<Button>(T("Explorer.RowEdit")));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
            u.Click(u.Find<Button>(T("Explorer.RowDelete")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the delete confirmation");
            u.Click("ConfirmNo");
            h.Services.DataSources.FindByName("Shop").ShouldNotBeNull();

            // F2 on a data source and other keys on a table rename nothing.
            u.Click(u.TreeRow("Shop"));
            u.Press(PhysicalKey.F2);
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.Click(u.TreeRow("items"));
            u.Press(PhysicalKey.F2, RawInputModifiers.Control);
            u.Press(PhysicalKey.F3);
            h.Nodes().OfType<ObjectNode>().ShouldAllBe(n => !n.IsRenaming);

            // F2 types a new name in the row: other keys edit it, Escape keeps the old name, a click elsewhere too.
            u.Press(PhysicalKey.F2);
            Harness.Pump();
            var box = u.Find<TextBox>(T("Explorer.RenameInline"));
            box.IsFocused.ShouldBeTrue();
            u.Press(PhysicalKey.End);
            u.Press(PhysicalKey.Escape);
            Node("items").IsRenaming.ShouldBeFalse();
            u.Press(PhysicalKey.F2);
            Harness.Pump();
            u.Click(u.TreeRow("Shop"));
            Harness.Pump();
            Node("items").IsRenaming.ShouldBeFalse();

            // Enter renames the table on the server.
            u.Click(u.TreeRow("items"));
            u.Press(PhysicalKey.F2);
            Harness.Pump();
            u.SelectAllAndType("goods");
            u.Press(PhysicalKey.Enter);
            await Until(() => h.Nodes().OfType<ObjectNode>().Any(n => n.Label == "goods" && n.Model.Ancestor(ObjectKind.Schema)?.Name == schema), "the renamed row");

            // Double-click set to open the designer: a partition (whose row also expands, undone) and a function open theirs.
            ViewOption(u, T("Explorer.DoubleClick"), T("Explorer.DoubleClickDesigner"));
            explorer.Options.DoubleClick.ShouldBe(Core.Settings.ExplorerDoubleClick.OpenDesigner);
            var before = h.ViewModel.Factory.ActiveDocument;
            u.DoubleClick(u.TreeRow("events_2026"));
            await Until(() => h.ViewModel.Factory.ActiveDocument != before, "the partition's designer");
            Node("events_2026").IsExpanded.ShouldBeFalse();
            before = h.ViewModel.Factory.ActiveDocument;
            u.Open(T("Explorer.Functions"));
            u.DoubleClick(u.TreeRow("answer"));
            await Until(() => h.ViewModel.Factory.ActiveDocument != before, "the function's designer");

            // Set to insert the name: the names go to whoever listens; a folder row just opens or closes.
            var names = new List<string>();
            explorer.InsertNameRequested += (_, request) => names.Add(request.Name);
            ViewOption(u, T("Explorer.DoubleClick"), T("Explorer.DoubleClickInsert"));
            u.DoubleClick(u.TreeRow("goods"));
            u.DoubleClick(u.TreeRow("answer"));
            names.ShouldBe([$"{schema}.goods", $"{schema}.answer"]);
            Node("goods").IsExpanded.ShouldBeFalse();
            u.DoubleClick(u.TreeRow(T("Explorer.Functions")));
            ViewOption(u, T("Explorer.DoubleClick"), T("Explorer.DoubleClickOpen"));
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0002", "EXPL-0005", "EXPL-0060")]
    public async Task Folders_and_objects_drag_about_the_tree()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h);
        var elsewhere = h.Services.DataSources.Save(new Core.Connections.DataSource { Name = "Elsewhere", Folder = "Archive" });
        var third = h.Services.DataSources.Save(new Core.Connections.DataSource { Name = "Third", Folder = "Reporting" });
        await u.ExpandSource(h, "Shop");
        Harness.Pump();

        // A folder dropped on another folder moves into it; on an object, into that object's data source's folder (the top).
        u.Drag(u.TreeRow("Archive"), Carrying("folder:Archive"), u.TreeRow("Reporting"));
        await Until(() => h.Services.DataSources.Find(elsewhere.Id)!.Folder == "Reporting/Archive", "the folder moved");
        u.Open("Reporting");
        Harness.Pump();
        u.Drag(u.TreeRow("Archive"), Carrying("folder:Reporting/Archive"), u.TreeRow("public"));
        await Until(() => h.Services.DataSources.Find(elsewhere.Id)!.Folder == "Archive", "the folder back at the top");

        // An object dragged in the tree moves nothing; a data source dropped on empty space goes to the top level.
        u.Drag(u.TreeRow("public"), Carrying("object:x:public"), u.TreeRow("Reporting"));
        h.Services.DataSources.Find(third.Id)!.Folder.ShouldBe("Reporting");
        var tree = u.TreeRow("Shop").FindAncestorOfType<TreeView>()!;
        var empty = tree.TranslatePoint(new Point(10, tree.Bounds.Height - 5), h.Window)!.Value;
        u.Drag(u.TreeRow("Third"), Carrying("source:" + third.Id.ToString("N")), at: empty);
        await Until(() => h.Services.DataSources.Find(third.Id)!.Folder.Length == 0, "the data source at the top");
        await h.Services.Connections.DisconnectAllAsync();
    }
}
