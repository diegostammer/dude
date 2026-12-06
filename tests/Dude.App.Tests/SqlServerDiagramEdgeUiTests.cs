using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Sdk.Modeling;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The database diagram at its edges: a table asked for again on another diagram of the same database, a save the server
/// refuses, and a save after the table was dropped from the database (it is created again).
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerDiagramEdgeUiTests(SqlServerUi ms)
{
    [AvaloniaFact]
    [Feature("DSGN-0122", "DSGN-0126")]
    public async Task A_shown_table_comes_onto_another_diagram_and_a_refused_or_vanished_table_is_handled_on_save()
    {
        var db = await ms.NewDatabaseAsync("diage", "CREATE TABLE dbo.solo (id int NOT NULL PRIMARY KEY); INSERT dbo.solo VALUES (1);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.Open("dbo");
            u.Open(T("Explorer.Tables"));
            u.Click(u.TreeRow("solo"));
            u.ChooseFromSubmenu(u.TreeRow("solo"), T("Explorer.AdminMenu"), T("MsDiagram.Open"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is ModelDocumentViewModel { Diagram.Diagram.Figures.Count: > 0 } or ModelDocumentViewModel { StatusIsError: true }, "the diagram");
            var model = (ModelDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
            model.StatusIsError.ShouldBeFalse(model.Status);

            // A second diagram: the table already in the model comes onto it without being read again.
            u.Page(h, model.Pages[0]);
            u.Tap(T("Model.AddDiagram"));
            var second = model.Diagram.ShouldNotBeNull();
            second.Diagram.Figures.ShouldBeEmpty();
            u.ChooseFromSubmenu(u.TreeRow("solo"), T("Explorer.AdminMenu"), T("MsDiagram.Open"));
            await Until(() => second.Diagram.Figures.Count == 1, "the table on the second diagram");
            model.Status.ShouldBe(Loc.Instance.Format("MsDiagram.Added", 1));
            model.Model.AllTables().ShouldHaveSingleItem();

            // A column of a type the server does not have: the server's refusal is shown.
            var solo = model.Model.AllTables().Single().Table;
            model.Change("column", () => solo.Columns.Add(new ModelColumn { Name = "bad", Type = "NO_SUCH_TYPE" }));
            u.Click(u.Find<Button>(T("MsDiagram.SaveToDatabase")));
            await Until(() => model.StatusIsError, "the refusal");
            model.Status.ShouldContain("NO_SUCH_TYPE");

            // The table dropped from the database meanwhile: saving creates it again (the server's warning about the
            // primary key's length is no refusal).
            model.Undo();
            solo = model.Model.AllTables().Single().Table; // undo gives the model back as it was
            model.Change("key", () =>
            {
                solo.Columns.Add(new ModelColumn { Name = "code", Type = "NVARCHAR(1000)", NotNull = true });
                solo.Indexes.Single(i => i.Kind == IndexKind.Primary).Columns.Add(new() { Column = "code" });
            });
            await ms.SqlAsync("DROP TABLE dbo.solo", db);
            u.Click(u.Find<Button>(T("MsDiagram.SaveToDatabase")));
            await Until(() => !model.StatusIsError && model.Status == Loc.Instance.Format("MsDiagram.Saved", 1, "Shop"), "the save: " + model.Status);
            (await ms.ScalarAsync("SELECT CONCAT(OBJECT_ID('dbo.solo') - OBJECT_ID('dbo.solo'), '|', COL_LENGTH('dbo.solo', 'code'))", db)).ShouldBe("0|2000");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
