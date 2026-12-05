using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Sdk.Modeling;
using Dude.Tools.Modeling;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The database diagram of a live SQL Server database as a user draws it: a table chosen in the explorer comes onto the
/// diagram, its related tables are added around it, the diagram is arranged, annotated and shown with less detail, copied
/// as an image, and a relationship drawn between two tables, a new table and a new column are saved to the database.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerDiagramUiTests(SqlServerUi ms)
{
    private const string Setup = """
        CREATE TABLE dbo.customers (id int NOT NULL PRIMARY KEY, name nvarchar(50) NOT NULL);
        CREATE TABLE dbo.products (id int NOT NULL PRIMARY KEY, title nvarchar(80) NOT NULL);
        CREATE TABLE dbo.orders (id int NOT NULL PRIMARY KEY, customer_id int NOT NULL CONSTRAINT fk_orders_customers REFERENCES dbo.customers (id));
        CREATE TABLE dbo.order_lines (order_id int NOT NULL REFERENCES dbo.orders (id), product_id int NOT NULL REFERENCES dbo.products (id), qty int NOT NULL, PRIMARY KEY (order_id, product_id));
        CREATE TABLE dbo.reviews (id int NOT NULL PRIMARY KEY, product_id int NOT NULL, stars tinyint NOT NULL);
        CREATE TABLE dbo.unrelated (id int NOT NULL PRIMARY KEY);
        INSERT dbo.products VALUES (1, N'Lamp');
        INSERT dbo.reviews VALUES (1, 1, 5);
        """;

    private static (double X, double Y) Inside(DiagramFigure figure) => (figure.X + 30, figure.Y + 10);

    private static string[] Shown(ModelDocumentViewModel model) =>
        [.. model.Diagram!.Diagram.Figures.Where(f => f.Kind == FigureKind.Table).Select(f => ((ModelTable)model.Model.Find(f.ObjectId!)!).Name).Order()];

    [AvaloniaFact]
    [Feature("DSGN-0122", "DSGN-0123", "DSGN-0124", "DSGN-0125", "DSGN-0126")]
    public async Task A_live_database_diagram_adds_related_tables_is_laid_out_copied_and_saves_drawn_relationships()
    {
        var db = await ms.NewDatabaseAsync("diag", Setup);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.Open("dbo");
            u.Open(T("Explorer.Tables"));
            u.Click(u.TreeRow("orders"));
            u.ChooseFromSubmenu(u.TreeRow("orders"), T("Explorer.AdminMenu"), T("MsDiagram.Open"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is ModelDocumentViewModel { Diagram.Diagram.Figures.Count: > 0 } or ModelDocumentViewModel { StatusIsError: true }, "the diagram");
            var model = (ModelDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
            model.StatusIsError.ShouldBeFalse(model.Status);
            (model.IsLive, model.Model.Engine, model.Path.StartsWith(Path.Combine(h.Services.Paths.Data, "diagrams"), StringComparison.Ordinal)).ShouldBe((true, "sqlserver", true));
            Shown(model).ShouldBe(["orders"]);
            model.Status.ShouldBe(Loc.Instance.Format("MsDiagram.Added", 1));

            // Related tables: all around what is shown, then around the selected table only.
            u.ModelMenu("Model.Menu.Diagram", T("MsDiagram.AddRelated"));
            await Until(() => Shown(model).Length == 3, "the related tables");
            Shown(model).ShouldBe(["customers", "order_lines", "orders"]);
            DiagramScene.Lines(model.Model, model.Diagram!.Diagram).Count.ShouldBe(2);
            var lines = model.Diagram.Diagram.Figures.Single(f => model.Model.Find(f.ObjectId!) is ModelTable { Name: "order_lines" });
            u.ClickCanvas(model.Diagram, Inside(lines).X, Inside(lines).Y);
            u.ModelMenu("Model.Menu.Diagram", T("MsDiagram.AddRelated"));
            await Until(() => Shown(model).Length == 4, "the products");
            Shown(model).ShouldNotContain("unrelated");
            DiagramScene.Lines(model.Model, model.Diagram.Diagram).Count.ShouldBe(3);

            // Layout: arranged by the keys without overlaps, annotated, with less detail; figures fit their columns.
            u.ModelMenu("Model.Menu.Diagram", T("Model.AutoArrange"));
            var figures = model.Diagram.Diagram.Figures.ToList();
            figures.ShouldAllBe(a => !figures.Any(b => b != a && a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height));
            u.HeaderTab(h, T("Model.Navigator"));
            u.Tap(T("Model.ZoomOut"));
            u.Tap(T("Model.ZoomOut"));
            u.HeaderTab(h, T("Model.Catalog"));
            var right = figures.Max(f => f.X + f.Width) + 40;
            var note = u.Place(model.Diagram, "Model.Figure.Note", right, 40);
            note.Kind.ShouldBe(FigureKind.Note);
            var orderLines = (ModelTable)model.Model.Find(lines.ObjectId!)!;
            lines.Height.ShouldBeGreaterThan(orderLines.Columns.Count * 10);
            var tall = lines.Height;
            var page = model.Diagram;
            u.Page(h, model.Pages[0]);
            u.Expand(h, T("Model.Options"));
            u.SetNumber(T("Model.MaxColumns"), 1);
            u.Page(h, page);
            lines.Height.ShouldBeLessThan(tall, "with one column shown the tables are shorter");
            h.Screenshot("mssql-database-diagram");

            // Copied as an image.
            u.ModelMenu("Model.Menu.Diagram", T("MsDiagram.CopyImage"));
            Harness.Pump();
            using (var image = await h.Window.Clipboard!.TryGetBitmapAsync())
            {
                image.ShouldNotBeNull().PixelSize.Width.ShouldBeGreaterThan(200);
            }

            // A relationship drawn from reviews to products on existing columns, a new column and a new table, saved.
            u.Click(u.TreeRow("reviews"));
            u.ChooseFromSubmenu(u.TreeRow("reviews"), T("Explorer.AdminMenu"), T("MsDiagram.Open"));
            await Until(() => Shown(model).Length == 5, "the reviews");
            var reviews = model.Diagram.Diagram.Figures.Single(f => model.Model.Find(f.ObjectId!) is ModelTable { Name: "reviews" });
            var products = model.Diagram.Diagram.Figures.Single(f => model.Model.Find(f.ObjectId!) is ModelTable { Name: "products" });
            u.Tool("Model.Tool.ExistingColumns");
            u.ClickCanvas(model.Diagram, Inside(reviews).X, Inside(reviews).Y);
            u.ClickCanvas(model.Diagram, Inside(products).X, Inside(products).Y);
            await u.Reply(h, "product_id");
            ((ModelTable)model.Model.Find(reviews.ObjectId!)!).ForeignKeys.ShouldHaveSingleItem().ReferencedTable.ShouldBe("products");
            model.Change("column", () => ((ModelTable)model.Model.Find(reviews.ObjectId!)!).Columns.Add(new ModelColumn { Name = "comment", Type = "NVARCHAR(200)" }));
            var added = u.Place(model.Diagram, "Model.Figure.Table", right, 300);
            var table = (ModelTable)model.Model.Find(added.ObjectId!)!;
            u.Click(u.Find<Button>(T("MsDiagram.SaveToDatabase")));
            await Until(() => model.Status.Length > 0 && model.Status != T("Model.Copied") && (model.StatusIsError || model.Status.StartsWith(Loc.Instance.Format("MsDiagram.Saved", 2, "Shop")[..3], StringComparison.Ordinal)), "the save");
            model.StatusIsError.ShouldBeFalse(model.Status + "\n" + model.LastSaveScript);
            model.Status.ShouldBe(Loc.Instance.Format("MsDiagram.Saved", 2, "Shop"));
            (await ms.ScalarAsync($"""
                SELECT CONCAT((SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.reviews') AND referenced_object_id = OBJECT_ID('dbo.products')),
                '|', COL_LENGTH('dbo.reviews', 'comment'), '|', (SELECT COUNT(*) FROM dbo.reviews), '|', OBJECT_ID('dbo.{table.Name}') - OBJECT_ID('dbo.{table.Name}'))
                """, db)).ShouldBe("1|400|1|0");

            // Nothing left to save.
            u.Click(u.Find<Button>(T("MsDiagram.SaveToDatabase")));
            await Until(() => model.Status == T("Admin.NoChanges"), "nothing to save: " + model.Status + "\n" + model.LastSaveScript);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("DSGN-0122")]
    public async Task The_diagram_of_a_database_shows_all_its_tables_and_relationships()
    {
        var db = await ms.NewDatabaseAsync("diaga", Setup);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow(db), T("Explorer.AdminMenu"), T("MsDiagram.Open"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is ModelDocumentViewModel { Diagram.Diagram.Figures.Count: > 0 } or ModelDocumentViewModel { StatusIsError: true }, "the diagram");
            var model = (ModelDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
            model.StatusIsError.ShouldBeFalse(model.Status);
            Shown(model).ShouldBe(["customers", "order_lines", "orders", "products", "reviews", "unrelated"]);
            DiagramScene.Lines(model.Model, model.Diagram!.Diagram).Count.ShouldBe(3);
            u.Click(u.Find<Button>(T("MsDiagram.SaveToDatabase")));
            await Until(() => model.Status == T("Admin.NoChanges"), "nothing to save: " + model.Status);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
