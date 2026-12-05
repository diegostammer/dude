using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>A SQL bookmark run in its own database and schema, and a data source's own watermark over its type's, against PostgreSQL.</summary>
[Collection(PostgresUiCollection.Name)]
public class BookmarksAndWatermarkDatabaseUiTests(PostgresUi pg)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;

    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private static async Task<QueryConsoleViewModel> NewConsole(User u, Harness h, string source)
    {
        u.Click(u.TreeRow(source));
        u.Press(PhysicalKey.Q, Ctrl | Shift);
        await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel, "the console");
        return (QueryConsoleViewModel)h.ViewModel.Factory.ActiveDocument!;
    }

    [AvaloniaFact]
    [Feature("EDIT-0126")]
    public async Task A_sql_bookmark_keeps_its_database_and_schema_and_runs_there()
    {
        var database = Unique("archive");
        await ExplorerUiTests.Sql(pg, $"CREATE DATABASE {database}");
        await ExplorerUiTests.Sql(pg, "CREATE SCHEMA ledger; CREATE TABLE ledger.entries (amount int); INSERT INTO ledger.entries VALUES (5), (7);", database);
        using var h = new Harness();
        var u = new User(h);
        var shop = pg.Add(h, "Shop");
        h.ViewModel.Factory.Explorer.Rebuild();

        // A console moved to the other database and schema; its SQL kept as a bookmark.
        var console = await NewConsole(u, h, "Shop");
        u.Write(h, console, "SELECT 1");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Databases.Contains(database), "the server's databases");
        u.Pick(h.In<ComboBox>(console, T("Console.Database")), database);
        await Until(() => console.Source.Database == database && !console.IsBusy && console.Schemas.Contains("ledger"), "the other database");
        u.PickSchema(h, console, "led", "ledger");
        await Until(() => console.CurrentSchema == "ledger", "the schema");
        u.Write(h, console, "SELECT current_database() AS db, current_schema() AS s, sum(amount) AS total FROM entries");
        u.RunFromPalette(T("Cmd.BookmarkSql"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the bookmark name");
        u.Answer("Ledger total");
        var bookmark = Path.Combine(h.Services.SqlBookmarksFolder, "Ledger total.sql");
        await Until(() => File.Exists(bookmark), "the bookmark");
        var header = Dude.Core.Files.FrontMatter.Parse(File.ReadAllText(bookmark));
        (header.DataSource, header.Database, header.Schema).ShouldBe(("Shop", database, "ledger"));
        h.ViewModel.Factory.CloseDockable(console);

        // Reopened from the Files tool window (which says where it runs) and run: in its database, with its schema first.
        u.Click(u.Find<ToggleButton>(T("Files.Title")));
        u.Open(T("Files.SqlBookmarks"));
        h.ViewModel.Factory.Files.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<FileNode>().Single(n => n.Label == "Ledger total.sql").Detail
            .ShouldBe($"Shop · {database} · ledger");
        bool Opened() => h.ViewModel.Factory.ActiveDocument is FileDocumentViewModel { Path: { } opened } && opened == bookmark;
        for (var attempt = 0; attempt < 3 && !Opened(); attempt++)
        {
            u.DoubleClick(u.TreeRow("Ledger total.sql"));
            await Task.Delay(200, TestContext.Current.CancellationToken);
            Harness.Pump();
        }

        var file = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        file.Target.Selected!.Value.ShouldBe(shop.Id);
        u.Click(u.Find<Button>(T("File.Run")));
        await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel, "the bookmark's console");
        var run = (QueryConsoleViewModel)h.ViewModel.Factory.ActiveDocument!;
        await Until(() => run is { IsRunning: false, Results.Count: 1 }, "the bookmark's run");
        run.Source.Database.ShouldBe(database);
        run.Results[0].Rows[0].ShouldBe([database, "ledger", 12L]);
        h.Screenshot("shell-bookmark-run");
        h.ViewModel.Factory.CloseDockable(run);
        h.Services.DataSources.Find(shop.Id)!.Database.ShouldBe("shop");
    }

    [AvaloniaFact]
    [Feature("ADMN-0043")]
    public async Task A_data_source_watermark_wins_over_its_type_in_consoles_grids_and_table_editors()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = h.Services.DataSources.Save(pg.Add(h, "Crm") with { ConnectionType = ConnectionTypes.Production });
        h.ViewModel.Factory.Explorer.Rebuild();
        var console = await NewConsole(u, h, "Crm");
        TextBlock Mark(string name) => h.In<TextBlock>(console, name);
        Mark("EditorWatermark").Text.ShouldBe(ConnectionTypes.Production);

        // Its own watermark, set in the data source editor (a bad colour is refused).
        u.ChooseFromMenu(u.TreeRow("Crm"), T("Explorer.Edit"));
        var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
        u.Click(u.Find<TabItem>(T("DataSource.TabOptions")));
        u.Find<TextBox>(T("DataSource.WatermarkText")).IsEffectivelyEnabled.ShouldBeFalse();
        u.Pick(T("DataSource.Watermark"), T("DataSource.WatermarkShow"));
        u.FillField(T("DataSource.WatermarkText"), "CRM LIVE");
        u.FillField(T("DataSource.WatermarkSize"), "64");
        u.FillField(T("DataSource.WatermarkColor"), "green");
        u.Click(u.Find<Button>(T("DataSource.Save")));
        editor.Status.ShouldBe(T("DataSource.WatermarkColorBad"));
        u.FillField(T("DataSource.WatermarkSize"), "8");
        u.FillField(T("DataSource.WatermarkColor"), "#00aa55");
        u.Click(u.Find<Button>(T("DataSource.Save")));
        editor.StatusIsError.ShouldBeTrue();
        u.FillField(T("DataSource.WatermarkSize"), "64");
        h.Screenshot("shell-data-source-watermark");
        u.Click(u.Find<Button>(T("DataSource.Save")));
        editor.Status.ShouldBe(T("DataSource.Saved"));
        h.Services.DataSources.Find(source.Id)!.Watermark.ShouldBe(new WatermarkOverride { Text = "CRM LIVE", Size = 64, Color = "#00AA55" });

        // The console's editor and results show it.
        u.Click(u.TabHeader(h, console));
        Mark("EditorWatermark").Text.ShouldBe("CRM LIVE");
        Mark("EditorWatermark").FontSize.ShouldBe(64);
        ((ISolidColorBrush)Mark("EditorWatermark").Foreground!).Color.ShouldBe(Color.Parse("#00AA55"));
        Mark("ResultsWatermark").Text.ShouldBe("CRM LIVE");
        Mark("ResultsWatermark").IsEffectivelyVisible.ShouldBeTrue();
        h.Screenshot("shell-console-own-watermark");

        // And the table editor's grid.
        var table = await u.OpenTable(h, "sales", "customers", "Crm");
        var tableMark = h.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "TableWatermark" && t.DataContext == table);
        tableMark.Text.ShouldBe("CRM LIVE");
        tableMark.FontSize.ShouldBe(64);

        // The type's watermark changes: the data source's own still wins.
        u.Click(u.TabHeader(h, editor));
        u.Click(u.Find<TabItem>(T("DataSource.TabGeneral")));
        u.Click(u.Find<Button>(T("DataSource.ManageTypes")));
        var types = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ConnectionTypesViewModel>();
        u.Click(u.Find<ListBox>(T("Types.Title")).GetVisualDescendants().OfType<ListBoxItem>().First(i => i.DataContext is ConnectionTypeItem { Name: ConnectionTypes.Production }));
        types.Selected!.Name.ShouldBe(ConnectionTypes.Production);
        u.FillField(T("Types.WatermarkText"), "PRODUCTION!");
        u.Click(u.Find<Button>(T("Types.Save")));
        ConnectionTypes.Find(ConnectionTypes.Production, h.Services.DataSources.ConnectionTypes).WatermarkText.ShouldBe("PRODUCTION!");
        u.Click(u.TabHeader(h, console));
        Mark("EditorWatermark").Text.ShouldBe("CRM LIVE");

        // Taken back to the type's: the type's watermark returns; hidden: none at all.
        u.Click(u.TabHeader(h, editor));
        u.Click(u.Find<TabItem>(T("DataSource.TabOptions")));
        u.Pick(T("DataSource.Watermark"), T("DataSource.WatermarkInherit"));
        u.Click(u.Find<Button>(T("DataSource.Save")));
        h.Services.DataSources.Find(source.Id)!.Watermark.ShouldBeNull();
        u.Click(u.TabHeader(h, console));
        Mark("EditorWatermark").Text.ShouldBe("PRODUCTION!");
        Mark("EditorWatermark").FontSize.ShouldBe(44);
        u.Click(u.TabHeader(h, table));
        tableMark = h.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "TableWatermark" && t.DataContext == table);
        tableMark.Text.ShouldBe("PRODUCTION!");
        u.Click(u.TabHeader(h, editor));
        u.Pick(T("DataSource.Watermark"), T("DataSource.WatermarkHide"));
        u.Click(u.Find<Button>(T("DataSource.Save")));
        h.Services.DataSources.Find(source.Id)!.Watermark.ShouldBe(new WatermarkOverride { Show = false, Text = "CRM LIVE", Size = 64, Color = "#00AA55" });
        u.Click(u.TabHeader(h, console));
        h.ViewOf(console).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "EditorWatermark").IsVisible.ShouldBeFalse();

        // Reopened, the editor shows the saved choice and fields.
        h.ViewModel.Factory.CloseDockable(editor);
        u.ChooseFromMenu(u.TreeRow("Crm"), T("Explorer.Edit"));
        u.Click(u.Find<TabItem>(T("DataSource.TabOptions")));
        u.Find<ComboBox>(T("DataSource.Watermark")).SelectedItem.ShouldBe(h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>().WatermarkModes[2]);
        u.Find<TextBox>(T("DataSource.WatermarkText")).Text.ShouldBe("CRM LIVE");
    }
}
