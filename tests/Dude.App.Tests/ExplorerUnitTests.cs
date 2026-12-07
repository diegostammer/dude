using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.Controls;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using Dude.Sdk.Monitoring;
using Dude.Sdk.Servers;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Unit tests of the explorer, properties and monitoring logic that end-to-end tests cannot reach cheaply.</summary>
public class ExplorerUnitTests
{
    [AvaloniaFact]
    [Feature("EXPL-0053")]
    public async Task A_query_file_is_made_only_for_a_data_source_and_a_name_and_a_table_is_located_only_in_a_loaded_one()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource { Name = "Shop", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var explorer = new ExplorerToolViewModel(h.Services);
        explorer.Rebuild();
        var node = explorer.Roots.OfType<DataSourceNode>().Single();

        // No files tool, nothing selected, nobody to ask, a blank name: no file.
        await explorer.NewQueryFile();
        var files = new FilesToolViewModel(h.Services);
        explorer.Files = files;
        await explorer.NewQueryFile();
        explorer.Selected = node;
        await explorer.NewQueryFile();
        explorer.AskText = (_, _, _) => Task.FromResult<string?>(string.Empty);
        await explorer.NewQueryFile();
        Directory.Exists(files.QueryFolderOf(source)).ShouldBeFalse();

        // A name: the file, opened.
        string? opened = null;
        files.OpenFileRequested += (_, path) => opened = path;
        explorer.AskText = (_, _, _) => Task.FromResult<string?>("report.sql");
        await explorer.NewQueryFile();
        opened.ShouldBe(Path.Combine(files.QueryFolderOf(source), "report.sql"));
        File.Exists(opened).ShouldBeTrue();

        // A table is not located in another data source nor in one not loaded.
        explorer.LocateTable(Guid.NewGuid(), "public", "t").ShouldBeFalse();
        explorer.LocateTable(source.Id, "public", "t").ShouldBeFalse();
    }

    [Fact]
    public async Task A_query_for_the_explorer_keeps_the_first_result_and_turns_an_error_into_an_exception()
    {
        var driver = new ScriptedDriver
        {
            Results = sql => sql == "two"
                ? [new Dude.Sdk.Sessions.ResultSetStarted(0, []), new Dude.Sdk.Sessions.RowsChunk(0, [[1]]), new Dude.Sdk.Sessions.ResultSetStarted(1, []), new Dude.Sdk.Sessions.RowsChunk(1, [[2]])]
                : [new Dude.Sdk.Sessions.RequestCompleted(TimeSpan.Zero, new Dude.Sdk.Sessions.ServerMessage(Dude.Sdk.Sessions.MessageSeverity.Error, "boom"), false)],
        };
        await using var session = await driver.OpenAsync(new Dude.Sdk.Connections.ConnectionSettings { DriverId = "scripted" }, TestContext.Current.CancellationToken);
        (await ObjectSql.QueryAsync(session, "two", TestContext.Current.CancellationToken)).ShouldHaveSingleItem().ShouldBe([1]);
        (await Should.ThrowAsync<InvalidOperationException>(() => ObjectSql.QueryAsync(session, "bad", TestContext.Current.CancellationToken))).Message.ShouldBe("boom");
    }

    [Fact]
    public void Sessions_are_arranged_under_the_sessions_they_wait_for()
    {
        var sessions = new[]
        {
            new ServerSession("3") { BlockedBy = ["2"] },
            new ServerSession("1"),
            new ServerSession("2") { BlockedBy = ["1"] },
            new ServerSession("4") { BlockedBy = ["99"] }, // waits for a session not in the list
            new ServerSession("5") { BlockedBy = ["6"] },  // a cycle
            new ServerSession("6") { BlockedBy = ["5"] },
            new ServerSession("1"),                        // listed twice
        };
        var rows = SessionsDocumentViewModel.Arrange(sessions);
        rows.Select(r => (r.Id, r.Level)).ShouldBe([("1", 0), ("2", 1), ("3", 2), ("4", 0), ("5", 0), ("6", 1)]);
        rows[2].Chain.ShouldBe("3 → 2 → 1");
        rows[3].Chain.ShouldBe("4 → 99");
        rows[4].Chain.ShouldBe("5 → 6");
        rows[0].IsBlocking.ShouldBeTrue();
        rows[0].Chain.ShouldBeEmpty();
        rows[2].Indent.ShouldBe(new Thickness(28, 0, 0, 0));
    }

    [Fact]
    public void Session_and_lock_rows_show_empty_text_for_missing_values_and_queries_on_one_line()
    {
        var row = new SessionRow(new ServerSession("7") { Query = "SELECT 1\r\n\tFROM t", QueryStart = DateTimeOffset.UnixEpoch }, 0, string.Empty, false);
        row.Query.ShouldBe("SELECT 1 FROM t");
        row.Started.ShouldNotBeEmpty();
        string.Concat(row.User, row.Database, row.Application, row.Client, row.State, row.Wait, row.BlockedBy).ShouldBeEmpty();
        row.IsBlocked.ShouldBeFalse();
        new SessionRow(new ServerSession("8"), 0, string.Empty, false).Started.ShouldBeEmpty();
        var item = new LockRow(new ServerLock("7", "relation", "ShareLock", true));
        (item.Relation + item.Database + item.Query).ShouldBeEmpty();
        item.Granted.ShouldBe(T("Common.Yes"));
        new LockRow(new ServerLock("7", "relation", "ShareLock", false) { Query = "a\nb" }).Query.ShouldBe("a b");
    }

    [Fact]
    public void Metrics_are_written_in_their_units()
    {
        ServerDashboardViewModel.Format(new ServerMetric("x", 98.5, "%")).ShouldBe($"{98.5.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture)} %");
        ServerDashboardViewModel.Format(new ServerMetric("x", 1536, "B")).ShouldEndWith(" KB");
        ServerDashboardViewModel.Format(new ServerMetric("x", 512, "B")).ShouldEndWith(" B");
        ServerDashboardViewModel.Format(new ServerMetric("x", 3723, "s")).ShouldContain("1:02:03");
        ServerDashboardViewModel.Format(new ServerMetric("x", 2.25, "s")).ShouldEndWith(" s");
        ServerDashboardViewModel.Format(new ServerMetric("x", 1234)).ShouldBe(1234.ToString("N0", System.Globalization.CultureInfo.CurrentCulture));
        ServerDashboardViewModel.Format(new ServerMetric("x", 3, "ms")).ShouldBe("3 ms");
        PropertiesToolViewModel.FormatBytes(5L * 1024 * 1024 * 1024 * 1024 * 1024).ShouldEndWith(" TB");
    }

    [Fact]
    public void Tiles_keep_a_limited_history()
    {
        var tile = new MetricTile("m", "M");
        for (var i = 0; i < MetricTile.HistoryLength + 5; i++)
        {
            tile.Add(i, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        tile.History.Count.ShouldBe(MetricTile.HistoryLength);
        tile.History[^1].ShouldBe(MetricTile.HistoryLength + 4);
        tile.Value.ShouldBe((MetricTile.HistoryLength + 4).ToString(System.Globalization.CultureInfo.InvariantCulture));
        tile.Metric.ShouldBe("m");
        new RefreshInterval(5).ToString().ShouldBe(string.Format(System.Globalization.CultureInfo.InvariantCulture, T("Monitor.Seconds"), 5));
    }

    [Fact]
    public void Sparkline_scales_values_to_its_box()
    {
        Sparkline.Layout([], new Size(100, 20)).ShouldBeEmpty();
        Sparkline.Layout([5], new Size(100, 20)).ShouldBe([new Point(0, 10)]);
        Sparkline.Layout([1, 1], new Size(100, 20)).ShouldBe([new Point(0, 10), new Point(100, 10)]);
        Sparkline.Layout([0, 10], new Size(100, 20)).ShouldBe([new Point(0, 20), new Point(100, 0)]);
    }

    [AvaloniaFact]
    public void Sparkline_draws_one_point_and_lines()
    {
        using var h = new Harness();
        foreach (var values in new IReadOnlyList<double>?[] { null, [3], [1, 4, 2] })
        {
            var line = new Sparkline { Values = values, Width = 60, Height = 20, Stroke = Avalonia.Media.Brushes.Red };
            line.Stroke.ShouldBe(Avalonia.Media.Brushes.Red);
            h.Window.Content = line;
            Harness.Pump();
            line.Bounds.Width.ShouldBe(60);
        }
    }

    [AvaloniaFact]
    public void Properties_panel_shows_every_detail_an_object_or_server_has()
    {
        using var h = new Harness();
        var properties = new PropertiesToolViewModel();
        var table = new DbObject(ObjectKind.Table, "t") { Subtype = "partitioned", SizeBytes = 2048, RowEstimate = -1, RefreshedAt = DateTimeOffset.UnixEpoch };
        table.Add(new DbObject(ObjectKind.Column, "c") { Column = new ColumnDetails("int", false, 1) { IsIdentity = true, GeneratedExpression = "1", Collation = "C" } });
        properties.ShowNode(null);
        properties.Rows.ShouldBeEmpty();
        var source = new DataSourceNode(h.ViewModel.Factory.Explorer, new DataSource { Name = "n", Port = 5433, Starred = true, ReadOnly = true });
        properties.ShowNode(new ObjectNode(source, null, table), "s.t");
        properties.Rows.ShouldContain(new PropertyRow(T("Properties.Kind"), "Table (partitioned)"));
        properties.Rows.ShouldContain(new PropertyRow(T("Properties.Size"), PropertiesToolViewModel.FormatBytes(2048)));
        properties.Rows.Any(r => r.Name == T("Properties.Rows")).ShouldBeFalse();
        properties.ShowNode(new ObjectNode(source, null, table.Children[0]));
        properties.Rows.ShouldContain(new PropertyRow(T("Properties.Identity"), T("Common.Yes")));
        properties.Rows.ShouldContain(new PropertyRow(T("Properties.Generated"), "1"));
        properties.Rows.ShouldContain(new PropertyRow(T("Properties.Collation"), "C"));

        var key = new DbObject(ObjectKind.ForeignKey, "fk") { Key = new KeyDetails(["a"]) { ReferencedTable = "p", ReferencedColumns = ["id"], OnDelete = "CASCADE", OnUpdate = "SET NULL", Expression = "x" } };
        properties.ShowNode(new ObjectNode(source, null, key));
        properties.Rows.ShouldContain(new PropertyRow(T("Properties.References"), "p (id)"));
        properties.Rows.ShouldContain(new PropertyRow(T("Properties.OnUpdate"), "SET NULL"));
        var schemaKey = new DbObject(ObjectKind.ForeignKey, "fk2") { Key = new KeyDetails(["a"]) { ReferencedSchema = "s", ReferencedTable = "p" } };
        properties.ShowNode(new ObjectNode(source, null, schemaKey));
        properties.Rows.ShouldContain(new PropertyRow(T("Properties.References"), "s.p ()"));
        var index = new DbObject(ObjectKind.Index, "i") { Index = new IndexDetails(["a", "b"], true) { Method = "btree", Predicate = "a > 0" } };
        properties.ShowNode(new ObjectNode(source, null, index));
        properties.Rows.ShouldContain(new PropertyRow(T("Properties.Predicate"), "a > 0"));
        var routine = new DbObject(ObjectKind.Function, "f") { Routine = new RoutineDetails("x int", "int") { Language = "sql", Volatility = "immutable" } };
        properties.ShowNode(new ObjectNode(source, null, routine));
        properties.Rows.ShouldContain(new PropertyRow(T("Properties.Volatility"), "immutable"));

        properties.ShowNode(source);
        properties.Rows.ShouldContain(new PropertyRow(T("DataSource.Port"), "5433"));
        properties.Rows.ShouldContain(new PropertyRow(T("Properties.Starred"), T("Common.Yes")));
        properties.Rows.ShouldNotContain(r => r.IsHeader, "no server before connecting");
        properties.ShowNode(new GroupNode("g", "Shapes", []));
        properties.Rows.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public void Explorer_object_nodes_have_icons_and_details_for_every_kind()
    {
        using var h = new Harness();
        var source = new DataSourceNode(h.ViewModel.Factory.Explorer, new DataSource { Name = "n" });
        foreach (var kind in Enum.GetValues<ObjectKind>())
        {
            new ObjectNode(source, null, new DbObject(kind, "x")).Icon.ShouldNotBeNullOrEmpty();
        }

        var column = new DbObject(ObjectKind.Column, "id");
        column.Properties["identity"] = "always";
        new ObjectNode(source, null, column).Icon.ShouldBe("KeyRound");
        new ObjectNode(source, null, new DbObject(ObjectKind.Job, "e") { Subtype = "event" }).Icon.ShouldBe("Timer");
        new ObjectNode(source, null, new DbObject(ObjectKind.Job, "j")).Icon.ShouldNotBe("Timer");
        new ObjectNode(source, null, new DbObject(ObjectKind.Function, "f") { Routine = new RoutineDetails("a int", null) }).Detail.ShouldBe("a int");
        new ObjectNode(source, null, new DbObject(ObjectKind.Schema, "s") { Comment = "note" }).Detail.ShouldBe("note");
        var node = new ObjectNode(source, "other", new DbObject(ObjectKind.Table, "t"));
        node.EffectiveSource.Database.ShouldBe("other");
        node.EffectiveSource.Id.ShouldBe(source.Source.Id);
        new DatabaseNode(source, new DbObject(ObjectKind.Database, "db") { Comment = "c" }).Detail.ShouldBe("c");
    }

    [AvaloniaFact]
    public async Task Explorer_actions_without_a_fitting_selection_do_nothing()
    {
        using var h = new Harness();
        var explorer = h.ViewModel.Factory.Explorer;
        var copied = new List<string>();
        explorer.CopyRequested += (_, text) => copied.Add(text);
        var monitors = 0;
        explorer.MonitorRequested += (_, _) => monitors++;
        explorer.Selected = null;
        await explorer.ShowDefinitionCommand.ExecuteAsync(null);
        await explorer.CopyDefinitionCommand.ExecuteAsync(null);
        await explorer.RefreshObjectCommand.ExecuteAsync(null);
        explorer.CopyReference();
        explorer.CopyName();
        explorer.ToggleStar();
        explorer.ForgetPassword();
        explorer.SetConnectionType(null);
        explorer.SetReadOnly("maybe");
        explorer.ExportToClipboard();
        explorer.OpenSessions();
        explorer.OpenDashboard();
        await explorer.DeleteCommand.ExecuteAsync(null);
        copied.ShouldBeEmpty();
        monitors.ShouldBe(0);
        explorer.SelectedSourceNodes.ShouldBeEmpty();
        explorer.CanStar.ShouldBeFalse();

        // Without a file chooser or a password prompt, export and import ask nothing and do nothing.
        explorer.PickFile = null;
        await explorer.ExportToFileCommand.ExecuteAsync(null);
        await explorer.ImportFromFileCommand.ExecuteAsync(null);
        explorer.PickFile = _ => Task.FromResult<string?>(Path.Combine(h.Root, "none.zip"));
        explorer.AskSecret = null;
        await explorer.ExportToFileCommand.ExecuteAsync(null);
        File.Exists(Path.Combine(h.Root, "none.zip")).ShouldBeFalse();
        await explorer.ImportFromFileCommand.ExecuteAsync(null);
        h.Services.Notifications.History.ShouldContain(n => n.Severity == Core.Notifications.NotificationSeverity.Error, "a missing file is reported");
        explorer.ReadClipboard = null;
        await explorer.ImportFromClipboardCommand.ExecuteAsync(null);
        h.Services.Notifications.History.ShouldContain(n => n.Message == T("Explorer.ClipboardEmpty"));

        // A file that cannot be written is reported.
        var store = h.Services.DataSources;
        store.Save(new DataSource { Name = "a" });
        explorer.PickFile = _ => Task.FromResult<string?>(Path.Combine(h.Root, "missing-folder", "x.zip"));
        explorer.AskSecret = _ => Task.FromResult<string?>(string.Empty);
        var errors = h.Services.Notifications.History.Count;
        await explorer.ExportToFileCommand.ExecuteAsync(null);
        h.Services.Notifications.History.Count.ShouldBe(errors + 1);

        // A data source dropped on itself stays where it is.
        var only = store.All.Single();
        explorer.MoveDataSourceBefore(only.Id, only);
        store.All.Single().ShouldBe(only);
    }

    [AvaloniaFact]
    public async Task Tree_helpers_load_nothing_by_default_keep_folders_first_and_drop_into_the_owning_data_sources_folder()
    {
        using var h = new Harness();
        var message = new MessageNode("x", "Loader");
        await message.LoadAsync();
        message.Children.ShouldBeEmpty();

        var store = h.Services.DataSources;
        var top = store.Save(new DataSource { Name = "alpha top" });
        store.Save(new DataSource { Name = "alpha nested", Folder = "Zone" });
        var explorer = h.ViewModel.Factory.Explorer;
        explorer.Filter = "alpha";
        explorer.Roots.Select(r => r.Label).ShouldBe(["Zone", "alpha top"], "folders come first while filtering too");

        explorer.Filter = string.Empty;
        var nested = h.Nodes().OfType<DataSourceNode>().Single(n => n.Label == "alpha nested");
        var group = new GroupNode("g", "Shapes", []);
        nested.Children.Add(group);
        Views.ExplorerToolView.Drop(explorer, "source:" + top.Id.ToString("N"), group);
        store.Find(top.Id)!.Folder.ShouldBe("Zone");
        Views.ExplorerToolView.Drop(explorer, "source:" + top.Id.ToString("N"), null);
        store.Find(top.Id)!.Folder.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public void DDL_tabs_colour_strings_numbers_comments_and_parameters()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource { Name = "s" });
        var text = "-- note\nSELECT 'text', 42, \"Quoted\", $1 /* block */;\n";
        var document = new DefinitionDocumentViewModel(h.Services, source, "thing", text);
        h.ViewModel.Factory.OpenDocument(document);
        h.Screenshot("explorer-ddl-colours");
        var editor = h.Window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Single(e => e.IsEffectivelyVisible && e.Name == "Editor");
        editor.Text.ShouldBe(text);
        document.TabColor.ShouldBe(document.Color);
        document.TabIcon.ShouldBe("Database");
        h.Services.DataSources.Save(source with { Name = "renamed", Icon = "Rocket" });
        document.TabIcon.ShouldBe("Rocket");
        document.Title.ShouldBe(string.Format(System.Globalization.CultureInfo.InvariantCulture, T("Ddl.Title"), "thing"), "a DDL tab keeps its object's name");
        document.RestoreState(new Dictionary<string, string>());
        document.Text.ShouldBe(text);
    }

    [AvaloniaFact]
    public async Task An_explorer_nobody_listens_to_still_runs_its_commands()
    {
        using var h = new Harness();
        var store = h.Services.DataSources;
        var source = store.Save(new DataSource { Name = "quiet", Folder = "F" });
        var explorer = new ExplorerToolViewModel(h.Services);
        var node = explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().Single();
        explorer.Selected = node;
        explorer.NewDataSource();
        explorer.Edit();
        explorer.OpenConsole();
        explorer.ManageConnectionTypes();
        explorer.CopyName();
        explorer.ExportToClipboard();
        explorer.OpenSessions();
        explorer.OpenDashboard();
        await explorer.NewFolderCommand.ExecuteAsync(null); // no prompt: nothing asked, nothing made
        store.Folders.ShouldBe(["F"]);
        explorer.ShowSystemObjects = true; // nothing is connected: nothing reloads
        node.IsLoading.ShouldBeFalse();

        var table = new ObjectNode(node, null, new DbObject(ObjectKind.Table, "t"));
        node.Children.Add(table);
        explorer.Selected = table;
        explorer.Open();
        explorer.QueryInConsole();
        explorer.CopyReference();
        table.PathBelow(new MessageNode("elsewhere", "Loader")).ShouldBe("F/quiet/t", "a node that is not above gives the whole path");

        // A loaded database is the data source's own; a document nobody listens to copies nothing.
        new DatabaseNode(node, new DbObject(ObjectKind.Database, "db"), new DbObject(ObjectKind.Database, "db"), isCurrent: true).Database.ShouldBeNull();
        var document = new DefinitionDocumentViewModel(h.Services, source, "t", "x");
        document.Copy();
        document.OpenInConsole();

        // Monitors save their auto refresh; an unknown interval is ignored when restoring.
        var dashboard = new ServerDashboardViewModel(h.Services, source) { AutoRefresh = true };
        dashboard.CaptureState()["autoRefresh"].ShouldBe("true");
        dashboard.RestoreState(new Dictionary<string, string> { ["interval"] = "7" });
        dashboard.Interval.Seconds.ShouldBe(5);
        dashboard.AutoRefresh.ShouldBeFalse();
        new SessionRow(new ServerSession("8"), 0, string.Empty, false).Query.ShouldBeEmpty();

        // The properties of a tab without a title or id, and of a server that reports no version text.
        var properties = new PropertiesToolViewModel();
        properties.Show(new Dock.Model.Mvvm.Controls.Tool());
        properties.Rows.Select(r => r.Value).ShouldBe([string.Empty, string.Empty]);
        properties.ShowNode(node);
        typeof(DataSourceNode).GetProperty(nameof(DataSourceNode.Server))!.SetValue(node, new ServerProfile { Product = "P", Version = new Version(1, 2) });
        properties.ShowNode(node);
        properties.Rows.ShouldContain(new PropertyRow(T("Properties.Version"), "1.2"));
    }

    [Fact]
    public void Object_statements_name_every_kind_the_explorer_changes()
    {
        var d = Dude.Drivers.PostgreSql.PostgresDialect.Instance;
        var db = new DbObject(ObjectKind.Database, "db");
        var schema = db.Add(new DbObject(ObjectKind.Schema, "s"));
        var table = schema.Add(new DbObject(ObjectKind.Table, "t"));
        var column = table.Add(new DbObject(ObjectKind.Column, "c"));
        var trigger = table.Add(new DbObject(ObjectKind.Trigger, "tr"));
        var key = table.Add(new DbObject(ObjectKind.ForeignKey, "fk"));
        var function = schema.Add(new DbObject(ObjectKind.Function, "f") { Routine = new RoutineDetails("a int", "int") });
        var procedure = schema.Add(new DbObject(ObjectKind.Procedure, "p"));
        foreach (var kind in Enum.GetValues<ObjectKind>())
        {
            var keyword = ObjectSql.Keyword(kind);
            var target = new DbObject(kind, "x");
            (ObjectSql.CanRename(target), ObjectSql.CanDrop(target), ObjectSql.CanComment(target)).ShouldBe(
                (keyword is not null && kind != ObjectKind.Extension, keyword is not null && kind != ObjectKind.Column, keyword is not null));
        }

        ObjectSql.Name(new DbObject(ObjectKind.Role, "Big Role"), d).ShouldBe("\"Big Role\"");
        ObjectSql.Name(function, d).ShouldBe("s.f(a int)");
        ObjectSql.Rename(column, "d", d).ShouldBe("ALTER TABLE s.t RENAME COLUMN c TO d;");
        ObjectSql.Rename(trigger, "u", d).ShouldBe("ALTER TRIGGER tr ON s.t RENAME TO u;");
        ObjectSql.Rename(key, "k", d).ShouldBe("ALTER TABLE s.t RENAME CONSTRAINT fk TO k;");
        ObjectSql.Rename(table, "u", d).ShouldBe("ALTER TABLE s.t RENAME TO u;");
        ObjectSql.Drop(trigger, d).ShouldBe("DROP TRIGGER tr ON s.t;");
        ObjectSql.Drop(key, d).ShouldBe("ALTER TABLE s.t DROP CONSTRAINT fk;");
        ObjectSql.Drop(schema, d).ShouldBe("DROP SCHEMA s;");
        ObjectSql.Comment(column, "it's", d).ShouldBe("COMMENT ON COLUMN s.t.c IS 'it''s';");
        ObjectSql.Comment(trigger, null, d).ShouldBe("COMMENT ON TRIGGER tr ON s.t IS NULL;");
        ObjectSql.Comment(key, string.Empty, d).ShouldBe("COMMENT ON CONSTRAINT fk ON s.t IS NULL;");
        ObjectSql.Comment(new DbObject(ObjectKind.MaterializedView, "m"), "x", d).ShouldBe("COMMENT ON MATERIALIZED VIEW m IS 'x';");
        ObjectSql.Empty(table, truncate: false, d).ShouldBe("DELETE FROM s.t;");
        ObjectSql.Call(procedure, "1", d).ShouldBe("CALL s.p(1);");
        ObjectSql.Call(function, string.Empty, d).ShouldBe("SELECT * FROM s.f();");
        Should.Throw<ArgumentNullException>(() => ObjectSql.Name(null!, d));
        Should.Throw<ArgumentNullException>(() => ObjectSql.Name(table, null!));
        Should.Throw<ArgumentNullException>(() => ObjectSql.Rename(null!, "x", d));
        Should.Throw<ArgumentNullException>(() => ObjectSql.Drop(null!, d));
        Should.Throw<ArgumentNullException>(() => ObjectSql.Comment(null!, null, d));
        Should.Throw<ArgumentNullException>(() => ObjectSql.Call(null!, string.Empty, d));
        Should.ThrowAsync<ArgumentNullException>(() => ObjectSql.QueryAsync(null!, "x", TestContext.Current.CancellationToken));

        // MySQL and MariaDB have statements of their own.
        var my = Dude.Drivers.MySql.MySqlDialect.Instance;
        ObjectSql.CanRename(table, my).ShouldBeTrue();
        ObjectSql.Rename(table, "u", my).ShouldBe("RENAME TABLE s.t TO s.u;");
        ObjectSql.Drop(table, my).ShouldBe("DROP TABLE s.t;");
        ObjectSql.Comment(table, "x", my).ShouldBe("ALTER TABLE s.t COMMENT = 'x';");
        ObjectSql.Call(function, "1", my).ShouldBe("SELECT s.f(1);");
        ObjectSql.Call(procedure, string.Empty, my).ShouldBe("CALL s.p();");
    }

    [Fact]
    public void Schema_patterns_names_and_matching_modes()
    {
        SchemaScope.IsPlain(["a", "b"]).ShouldBeTrue();
        SchemaScope.IsPlain(["a*"]).ShouldBeFalse();
        SchemaScope.IsPlain(["/x/"]).ShouldBeFalse();
        SchemaScope.IsPlain(["/"]).ShouldBeTrue();
        SchemaScope.Matches([], "any").ShouldBeTrue();
        SchemaScope.Matches(["sales_*"], "sales_eu").ShouldBeTrue();
        SchemaScope.Matches(["tmp?"], "tmp12").ShouldBeFalse();
        SchemaScope.Matches(["/^app_/"], "app_x").ShouldBeTrue();
        SchemaScope.Matches(["/(/"], "app_x").ShouldBeFalse("a broken expression matches nothing");

        NaturalComparer.Instance.Compare("t2", "t10").ShouldBeLessThan(0);
        NaturalComparer.Instance.Compare("t010", "t10").ShouldBeLessThan(0, "same number, the shorter text first");
        NaturalComparer.Instance.Compare("a", "B").ShouldBeLessThan(0);
        NaturalComparer.Instance.Compare(null, "a").ShouldBeLessThan(0);
        NaturalComparer.Instance.Compare("ab", null).ShouldBeGreaterThan(0);
        NaturalComparer.Instance.Compare("A", "a").ShouldNotBe(0);
        NaturalComparer.Instance.Compare("x1", "x1").ShouldBe(0);

        FindObjectsViewModel.Matcher("Ord", MatchMode.Contains, caseSensitive: false)("order").ShouldBe(1);
        FindObjectsViewModel.Matcher("ord", MatchMode.Contains, caseSensitive: false)("ORD").ShouldBe(2);
        FindObjectsViewModel.Matcher("Ord", MatchMode.Contains, caseSensitive: true)("order").ShouldBeNull();
        FindObjectsViewModel.Matcher("^o", MatchMode.Regex, caseSensitive: true)("Order").ShouldBeNull();
        FindObjectsViewModel.Matcher("ordr", MatchMode.Fuzzy, caseSensitive: false)("order").ShouldNotBeNull();
        Should.Throw<ArgumentException>(() => FindObjectsViewModel.Matcher("(", MatchMode.Regex, caseSensitive: false));
    }

    [AvaloniaFact]
    public void Explorer_jumps_locates_and_lays_out_only_what_is_loaded()
    {
        using var h = new Harness();
        h.Services.DataSources.Save(new DataSource { Name = "alpha" });
        var explorer = h.ViewModel.Factory.Explorer;
        var node = h.Nodes().OfType<DataSourceNode>().Single();
        node.Regroup(); // nothing loaded: nothing to lay out
        node.Children.ShouldHaveSingleItem().ShouldBeOfType<MessageNode>();
        explorer.JumpTo("zzz").ShouldBeFalse();
        explorer.JumpTo("al").ShouldBeTrue();
        explorer.Locate(node, null, ["db", "nothing"]).ShouldBeFalse();
        explorer.LocateTable(node.Source.Id, "s", "t").ShouldBeFalse();
        explorer.ToggleHidden(); // a data source is selected
        explorer.Options.HiddenDataSources.ShouldContain(node.Source.Id);
        explorer.Selected = null;
        explorer.ToggleHidden(); // nothing selected: nothing changes
        explorer.Options.HiddenDataSources.Count.ShouldBe(1);
        explorer.HasObjectFilters.ShouldBeFalse();
        explorer.CanFindInData.ShouldBeFalse();

        var source = h.Services.DataSources.All.Single();
        var find = new FindInDataViewModel(h.Services, source, () => null);
        find.Columns().ShouldBeEmpty();
        find.Preview.ShouldBeEmpty();
        find.RestoreState(new Dictionary<string, string> { ["schema"] = "s", ["table"] = "t", ["text"] = "x" });
        (find.Schema, find.Table, find.Target, find.Text).ShouldBe(("s", "t", "s.t", "x"));
        find.CaptureState()["table"].ShouldBe("t");
        find.RestoreState(new Dictionary<string, string>());
        (find.Schema, find.Table, find.Target).ShouldBe((null, null, "alpha"));
        var grants = new PrivilegesViewModel(h.Services, source, "Table", ["db", "s", "t"]);
        grants.RestoreState(new Dictionary<string, string> { ["kind"] = "Schema", ["path"] = "db\u001fs" });
        (grants.ObjectKind, grants.Target).ShouldBe(("Schema", "Schema db.s"));
        grants.CaptureState()["kind"].ShouldBe("Schema");
        grants.RestoreState(new Dictionary<string, string>());
        grants.Path.ShouldBe(["db", "s"]);
        new PrivilegesViewModel(h.Services, source, "Sequence", []).Title.ShouldBe(string.Format(System.Globalization.CultureInfo.InvariantCulture, T("Grants.Title"), string.Empty));
    }
}
