using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Preview tabs as a user turns them on: a click on a SQL Server table opens it in a preview tab (title in italics), the
/// next click reuses that tab, a double click keeps it, and changing what a preview tab shows keeps it too.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerPreviewTabUiTests(SqlServerUi ms)
{
    private static TableEditorViewModel[] Editors(Harness h) => [.. h.ViewModel.Factory.OpenDocuments.OfType<TableEditorViewModel>()];

    private static FontStyle TabStyle(Harness h, DudeDocument document)
    {
        Harness.Pump();
        return h.Window.GetVisualDescendants().OfType<Dock.Avalonia.Controls.DocumentTabStripItem>().First(t => t.DataContext == document).FontStyle;
    }

    [AvaloniaFact]
    [Feature("EDIT-0050")]
    public async Task A_click_previews_a_table_in_one_tab_that_a_double_click_keeps()
    {
        var db = await ms.NewDatabaseAsync("preview", "CREATE TABLE dbo.a (id int IDENTITY PRIMARY KEY, v int NULL); CREATE TABLE dbo.b (id int PRIMARY KEY); CREATE TABLE dbo.c (id int PRIMARY KEY);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            u.OpenSettingsPage(T("Settings.Page.Tabs"));
            u.Check(T("Settings.PreviewTabs"));
            h.Services.Settings.Current.Tabs.PreviewTabs.ShouldBeTrue();
            ms.Add(h, database: db);

            // The table list: without a click nothing opens.
            await u.OpenTable(h, "dbo", "a");
            h.ViewModel.Factory.CloseAllTabs();
            Editors(h).ShouldBeEmpty();

            u.Click(u.TreeRow("b"));
            var b = Editors(h).ShouldHaveSingleItem();
            (b.Table.Name, b.IsPreview).ShouldBe(("b", true));
            TabStyle(h, b).ShouldBe(FontStyle.Italic);

            // The next click reuses the preview tab.
            u.Click(u.TreeRow("c"));
            var c = Editors(h).ShouldHaveSingleItem();
            (c.Table.Name, c.IsPreview).ShouldBe(("c", true));

            // A double click keeps it: the next preview opens beside it.
            u.DoubleClick(u.TreeRow("c"));
            c.IsPreview.ShouldBeFalse();
            TabStyle(h, c).ShouldBe(FontStyle.Normal);
            u.Click(u.TreeRow("a"));
            Editors(h).Select(e => e.Table.Name).ShouldBe(["c", "a"], ignoreOrder: true);
            var a = Editors(h).Single(e => e.Table.Name == "a");
            a.IsPreview.ShouldBeTrue();

            // Clicking a kept table brings its tab forward; a changed preview tab stays.
            u.Click(u.TreeRow("c"));
            h.ViewModel.Factory.ActiveDocument.ShouldBeSameAs(c);
            u.Click(u.TreeRow("a"));
            u.Button(T("Table.AddRow"));
            a.IsPreview.ShouldBeFalse();
            u.Click(u.TreeRow("b"));
            Editors(h).Select(e => e.Table.Name).ShouldBe(["c", "a", "b"], ignoreOrder: true);

            // Off again: a click only selects.
            u.OpenSettingsPage(T("Settings.Page.Tabs"));
            u.Check(T("Settings.PreviewTabs"), false);
            h.ViewModel.Factory.CloseAllTabs();
            u.Click(u.TreeRow("c"));
            Editors(h).ShouldBeEmpty();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
