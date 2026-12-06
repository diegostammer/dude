using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The explorer's object actions against a live PostgreSQL server at their edges: the DDL of objects loaded without
/// their sources or with virtual keys, objects gone since they were loaded, refreshes of databases and of objects that
/// lost what was selected, and changes in a data source that opens in manual transactions or in another database.
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class ExplorerActionsLiveEdgeTests(PostgresUi pg)
{
    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    [AvaloniaFact]
    [Feature("EXPL-0062", "EXPL-0063", "EXPL-0074")]
    public async Task Ddl_of_sub_objects_without_sources_and_of_tables_with_virtual_keys_comes_from_the_server()
    {
        var schema = Unique("ddl");
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.t (id int PRIMARY KEY, c int); CREATE INDEX t_c ON {schema}.t (c);");
        try
        {
            using var h = new Harness();
            var explorer = new ExplorerToolViewModel(h.Services);
            var source = new DataSourceNode(explorer, pg.Add(h));
            var db = new DbObject(ObjectKind.Database, "shop");
            var s = db.Add(new DbObject(ObjectKind.Schema, schema));
            var t = s.Add(new DbObject(ObjectKind.Table, "t"));
            var index = t.Add(new DbObject(ObjectKind.Index, "t_c"));
            var ghost = t.Add(new DbObject(ObjectKind.Index, "ghost"));
            var sourced = t.Add(new DbObject(ObjectKind.Index, "sourced") { Source = "CREATE INDEX sourced ON t (c)" });
            var gone = s.Add(new DbObject(ObjectKind.Table, "gone"));
            var orphan = gone.Add(new DbObject(ObjectKind.Index, "orphan"));
            var server = db.Add(new DbObject(ObjectKind.ForeignServer, "fs"));
            var mapping = server.Add(new DbObject(ObjectKind.UserMapping, "dude"));
            var loose = new DbObject(ObjectKind.Index, "loose");
            source.Adopt(db);

            async Task<string?> Ddl(DbObject model)
            {
                string? copied = null;
                void Copy(object? sender, string text) => copied = text;
                explorer.CopyRequested += Copy;
                explorer.Selected = new ObjectNode(source, null, model);
                await explorer.CopyDefinitionCommand.ExecuteAsync(null);
                explorer.CopyRequested -= Copy;
                return copied;
            }

            // An index loaded without its source: its table is read in full for it; one the server does not have has none.
            (await Ddl(index)).ShouldNotBeNull().ShouldContain("CREATE INDEX t_c");
            await Ddl(ghost);
            (await Ddl(sourced)).ShouldNotBeNull();
            await Ddl(orphan); // its table is gone
            await Ddl(mapping);
            await Ddl(loose);

            // A table with a virtual column: the DDL is the server's table, without it.
            var virtualTable = s.Add(new DbObject(ObjectKind.Table, "t"));
            virtualTable.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) });
            var extra = virtualTable.Add(new DbObject(ObjectKind.Column, "made_up") { Column = new ColumnDetails("int", true, 2) });
            extra.Properties[VirtualObjects.Marker] = "column";
            (await Ddl(virtualTable)).ShouldNotBeNull().ShouldNotContain("made_up");
            var vanished = s.Add(new DbObject(ObjectKind.Table, "vanished"));
            vanished.Add(new DbObject(ObjectKind.Column, "x") { Properties = { [VirtualObjects.Marker] = "column" } });
            await Ddl(vanished);

            // Copied with nobody listening; shown in a tab that fetches it again.
            explorer.Selected = new ObjectNode(source, null, index);
            await explorer.CopyDefinitionCommand.ExecuteAsync(null);
            await explorer.ShowDefinitionCommand.ExecuteAsync(null);
            DefinitionRequest? shown = null;
            explorer.DefinitionRequested += (_, request) => shown = request;
            await explorer.ShowDefinitionCommand.ExecuteAsync(null);
            (await shown.ShouldNotBeNull().Fetch!()).ShouldNotBeNull().ShouldContain("t_c");
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0030", "EXPL-0099")]
    public async Task Refreshing_the_current_database_or_an_object_whose_selection_went_away_and_changing_in_other_databases()
    {
        var schema = Unique("ref");
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.t (id int, x int);");
        await ExplorerUiTests.Sql(pg, $"CREATE TABLE IF NOT EXISTS public.{schema} (id int)", "postgres");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var saved = pg.Add(h);
            h.Services.DataSources.Save(saved with { TransactionMode = Sdk.Sessions.TransactionMode.Manual });
            var queries = h.ViewModel.Factory.Files.QueryFolderOf(saved);
            Directory.CreateDirectory(queries);
            await File.WriteAllTextAsync(Path.Combine(queries, "report.sql"), "SELECT 1;", TestContext.Current.CancellationToken);
            var source = await u.ExpandSource(h, "Shop");

            // Double clicks on the query files folder and on a query file in it: the file opens.
            u.DoubleClick(u.TreeRow(T("Files.QueryFiles")));
            u.Open(T("Files.QueryFiles"));
            u.DoubleClick(u.TreeRow("report.sql"));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(Path.Combine(queries, "report.sql"));

            // The current database refreshed reloads the whole data source.
            var current = h.Nodes().OfType<DatabaseNode>().Single(d => d.IsCurrent);
            h.ViewModel.Factory.Explorer.Selected = current;
            await h.ViewModel.Factory.Explorer.RefreshObjectCommand.ExecuteAsync(null);
            await Until(() => source is { IsLoading: false, Model: not null }, "the reload");

            // A column dropped on the server: refreshing it selects its table.
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.Open("t");
            u.Open(T("Explorer.Columns"));
            await Until(() => h.Nodes().OfType<ObjectNode>().Any(n => n.Model.Kind == ObjectKind.Column && n.Label == "x"), "the columns");
            u.Drag(u.TreeRow("x"), new Avalonia.Input.DataTransfer(), at: new Avalonia.Point(5, 5)); // a column is not dragged anywhere
            u.Click(u.TreeRow("x"));
            await ExplorerUiTests.Sql(pg, $"ALTER TABLE {schema}.t DROP COLUMN x");
            u.ChooseFromMenu(u.TreeRow("x"), T("Explorer.RefreshObject"));
            await Until(() => h.ViewModel.Factory.Explorer.Selected is ObjectNode { Model.Kind: ObjectKind.Table, Label: "t" }, "the table selected");

            // A comment set in manual transaction mode is committed; one on a table of another database reloads that database.
            h.ViewModel.Factory.Explorer.AskText = (_, _, _) => Task.FromResult<string?>("noted");
            u.ChooseFromSubmenu(u.TreeRow("t"), T("Explorer.ChangeMenu"), T("Explorer.EditComment"));
            await Until(() => h.Services.Notifications.History.Any(n => n.Title == T("Explorer.EditComment")), "the comment");
            await Until(() => h.Nodes().OfType<DatabaseNode>().Any(d => d.Database == "postgres"), "the other databases listed"); // the source reloads after the commit
            var other = h.Nodes().OfType<DatabaseNode>().Single(d => d.Database == "postgres");
            await other.ReloadAsync();
            var table = new ObjectNode(source, "postgres", other.Model!.Find(ObjectKind.Schema, "public")!.Find(ObjectKind.Table, schema)!);
            h.ViewModel.Factory.Explorer.Selected = table;
            await h.ViewModel.Factory.Explorer.EditCommentCommand.ExecuteAsync(null);
            await Until(() => other is { IsLoading: false, Model: not null }, "the other database");
            h.Services.Notifications.History.Where(n => n.Title == T("Explorer.EditComment")).ShouldAllBe(n => n.Severity != Dude.Core.Notifications.NotificationSeverity.Error);
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
            await ExplorerUiTests.Sql(pg, $"DROP TABLE IF EXISTS public.{schema}", "postgres");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0069", "EXPL-0022", "EXPL-0010")]
    public void Searches_and_the_schema_chooser_go_to_whoever_listens()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var source = new DataSourceNode(explorer, pg.Add(h));
        var db = new DbObject(ObjectKind.Database, "shop");
        var schema = db.Add(new DbObject(ObjectKind.Schema, "sales"));
        var table = schema.Add(new DbObject(ObjectKind.Table, "orders"));
        source.Adopt(db);
        var heard = new List<string>();
        explorer.FindObjectsRequested += (_, _) => heard.Add("objects");
        explorer.FindInDataRequested += (_, request) => heard.Add($"{request.Schema}.{request.Table}");
        explorer.SchemaScopeRequested += (_, request) => heard.Add("scope " + request.Name);
        explorer.FindObjects();
        foreach (var selected in new ExplorerNode[] { new ObjectNode(source, null, table), new ObjectNode(source, null, new DbObject(ObjectKind.Table, "loose")), new ObjectNode(source, null, schema), source })
        {
            explorer.Selected = selected;
            explorer.FindInData();
            explorer.ChooseSchemas();
        }

        heard.ShouldBe(["objects", "sales.orders", ".loose", "sales.", ".", "scope Shop"]);
    }

    private static string T(string key) => Loc.Instance[key];
}
