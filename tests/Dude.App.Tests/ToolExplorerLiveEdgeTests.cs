using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The explorer's tool entries at their edges: routines and triggers whose source the tree did not load, a driver with no
/// designer, actions declined or not offered, a database dropped from its data source, and requests nobody listens to.
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class ToolExplorerLiveEdgeTests(PostgresUi pg)
{
    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private static string T(string key) => Loc.Instance[key];

    [AvaloniaFact]
    [Feature("DBUG-0012", "DSGN-0038", "DSGN-0064")]
    public async Task Routines_and_triggers_without_a_loaded_source_read_it_before_debugging_or_editing()
    {
        var schema = Unique("tool");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.t (id int);
            CREATE FUNCTION {schema}.f() RETURNS int LANGUAGE plpgsql AS $$ BEGIN RETURN 1; END $$;
            CREATE FUNCTION {schema}.tf() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
            CREATE TRIGGER tr BEFORE INSERT ON {schema}.t FOR EACH ROW EXECUTE FUNCTION {schema}.tf();
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(schema);
            u.Open(T("Explorer.Functions"));
            u.Open(T("Explorer.Tables"));
            u.Open("t");
            await Until(() => h.Nodes().OfType<ObjectNode>().Any(n => n.Model.Kind == ObjectKind.Trigger), "the trigger");
            var explorer = h.ViewModel.Factory.Explorer;
            var function = h.Nodes().OfType<ObjectNode>().Single(n => n.Model.Kind == ObjectKind.Function && n.Model.Name == "f");
            var trigger = h.Nodes().OfType<ObjectNode>().Single(n => n.Model.Kind == ObjectKind.Trigger);

            // Debugging a function whose source the tree has not: read first; with nobody listening nothing opens.
            var debugged = new List<string?>();
            explorer.DebugRequested += (_, request) => debugged.Add(request.Routine.Source);
            function.Model.Source = null;
            explorer.Selected = function;
            await explorer.DebugRoutineCommand.ExecuteAsync(null);
            debugged.ShouldHaveSingleItem().ShouldNotBeNull().ShouldContain("RETURN 1");

            // A trigger and a function edited without their source: read first (a trigger with its table).
            var designs = new List<string>();
            explorer.DesignRequested += (_, request) => designs.Add(request.Form.Kind);
            trigger.Model.Source = null;
            explorer.Selected = trigger;
            await explorer.EditObjectCommand.ExecuteAsync(null);
            trigger.Model.Source.ShouldNotBeNull();
            function.Model.Source = null;
            explorer.Selected = function;
            await explorer.EditObjectCommand.ExecuteAsync(null);
            function.Model.Source.ShouldNotBeNull();
            designs.Count.ShouldBe(2);

            // A trigger whose table is gone, and a routine the server no longer has, are opened without a source.
            var lost = new DbObject(ObjectKind.Table, "lost");
            new DbObject(ObjectKind.Schema, schema).Add(lost);
            var lostTrigger = lost.Add(new DbObject(ObjectKind.Trigger, "tr"));
            explorer.Selected = new ObjectNode(trigger.Source, null, lostTrigger);
            await explorer.EditObjectCommand.ExecuteAsync(null);
            lostTrigger.Source.ShouldBeNull();
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0161", "EXPL-0099")]
    public async Task Object_actions_are_declined_not_offered_or_run_where_the_object_lives()
    {
        var schema = Unique("act");
        var database = Unique("actdb");
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.t (id int); CREATE MATERIALIZED VIEW {schema}.mv AS SELECT 1 AS one;");
        await ExplorerUiTests.Sql(pg, $"CREATE DATABASE {database}");
        try
        {
            using var h = new Harness();
            var explorer = new ExplorerToolViewModel(h.Services);
            var source = new DataSourceNode(explorer, pg.Add(h));
            var db = new DbObject(ObjectKind.Database, "shop");
            var s = db.Add(new DbObject(ObjectKind.Schema, schema));
            source.Adopt(db);
            var schemaNode = new ObjectNode(source, null, s);
            var other = new DatabaseNode(source, new DbObject(ObjectKind.Database, database));
            source.Children.Add(schemaNode);
            source.Children.Add(other);

            // Nothing selected, an action the object does not have, and an object shown under no data source: nothing runs.
            explorer.Selected = null;
            await explorer.RunObjectActionCommand.ExecuteAsync("drop");
            explorer.Selected = schemaNode;
            await explorer.RunObjectActionCommand.ExecuteAsync("no-such-action");
            explorer.Selected = new ObjectNode(source, null, s);
            await explorer.RunObjectActionCommand.ExecuteAsync("drop");

            // An action that destroys nothing is not asked about.
            var mv = new ObjectNode(source, null, s.Add(new DbObject(ObjectKind.MaterializedView, "mv")));
            source.Children.Add(mv);
            explorer.Selected = mv;
            explorer.Confirm = (_, _) => throw new InvalidOperationException("not asked");
            await explorer.RunObjectActionCommand.ExecuteAsync("refresh");
            h.Services.Notifications.History.ShouldHaveSingleItem().Message.ShouldBe(Loc.Instance.Format("Design.ActionDone", "mv"));
            h.Services.Notifications.Clear();

            // Declined; refused by the server (the schema is not empty); dropped with what it holds (the server notes it).
            explorer.Selected = schemaNode;
            explorer.Confirm = (_, _) => Task.FromResult(false);
            await explorer.RunObjectActionCommand.ExecuteAsync("drop");
            h.Services.Notifications.History.ShouldBeEmpty();
            explorer.Confirm = null;
            await explorer.RunObjectActionCommand.ExecuteAsync("drop");
            h.Services.Notifications.History.ShouldHaveSingleItem().Severity.ShouldBe(Dude.Core.Notifications.NotificationSeverity.Error);
            await explorer.RunObjectActionCommand.ExecuteAsync("drop-cascade");
            h.Services.Notifications.History.ShouldContain(n => n.Message == Loc.Instance.Format("Design.ActionDone", schema));

            // A database is dropped from the data source's own database.
            explorer.Selected = other;
            await explorer.RunObjectActionCommand.ExecuteAsync("drop");
            h.Services.Notifications.History.ShouldContain(n => n.Message == Loc.Instance.Format("Design.ActionDone", database));
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA IF EXISTS {schema} CASCADE");
            await ExplorerUiTests.Sql(pg, $"DROP DATABASE IF EXISTS {database}");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0099", "DSGN-0064", "BKUP-0001")]
    public void The_tool_entries_follow_the_selection_and_templates_name_their_keys()
    {
        using var h = new Harness(s => s.Drivers.Register(new FakeDriver()));
        var explorer = new ExplorerToolViewModel(h.Services);
        DataSourceNode Node(string name, string driver) =>
            new(explorer, h.Services.DataSources.Save(new DataSource { Name = name, DriverId = driver, Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None }));
        var pgNode = Node("Pg", "postgresql");
        var msNode = Node("Ms", "sqlserver");
        var fake = Node("Fake", "fakedb");
        var db = new DbObject(ObjectKind.Database, "db");
        var schema = db.Add(new DbObject(ObjectKind.Schema, "s"));
        var table = schema.Add(new DbObject(ObjectKind.Table, "t"));
        var view = schema.Add(new DbObject(ObjectKind.View, "v"));
        var procedure = schema.Add(new DbObject(ObjectKind.Procedure, "p"));
        var function = schema.Add(new DbObject(ObjectKind.Function, "f") { Id = "1", Routine = new RoutineDetails(string.Empty, "int") { Language = "plpgsql" } });
        var column = table.Add(new DbObject(ObjectKind.Column, "c") { Column = new ColumnDetails("int", true, 1) });
        pgNode.Adopt(db);
        var selections = new ExplorerNode?[]
        {
            null, pgNode, fake, new DatabaseNode(pgNode, new DbObject(ObjectKind.Database, "other")), new DatabaseNode(pgNode, db, db, isCurrent: true),
            new ObjectNode(pgNode, null, schema), new ObjectNode(pgNode, "other", table), new ObjectNode(pgNode, null, view), new ObjectNode(pgNode, null, function),
            new ObjectNode(pgNode, null, column), new ObjectNode(pgNode, null, procedure), new ObjectNode(msNode, null, view), new ObjectNode(msNode, null, procedure),
            new ObjectNode(msNode, null, table), new ObjectNode(fake, null, table), new MessageNode("note", "Info"),
        };
        var seen = new List<string>();
        foreach (var selected in selections)
        {
            explorer.Selected = selected;
            seen.Add(string.Join(',', explorer.CanBackUp, explorer.CanRestore, explorer.CanCopyRows, explorer.CanDebug, explorer.CanCreateObject, explorer.CanEditObject,
                explorer.HasObjectActions, explorer.HasTemplates));
            explorer.CopyRows();
            explorer.Restore();
            explorer.Diagnose();
        }

        seen.Distinct().Count().ShouldBeGreaterThan(4, "the entries differ by selection");

        // Templates name keys and indexes after the code style, for a table or in its schema; unknown ones open nothing.
        var templates = new List<string>();
        explorer.Selected = new ObjectNode(pgNode, null, table);
        explorer.InsertTemplate("primary-key"); // nobody listening
        explorer.TemplateRequested += (_, request) => templates.Add(request.Sql);
        var choices = explorer.TemplateChoices;
        foreach (var choice in choices)
        {
            choice.Command.Execute(choice.Parameter);
        }

        explorer.InsertTemplate("no-such-template");
        explorer.Selected = pgNode;
        explorer.InsertTemplate("index");
        explorer.Selected = null;
        explorer.InsertTemplate("index");
        templates.Count.ShouldBe(choices.Count + 1);
        templates.ShouldContain(t => t.Contains("ON s.t", StringComparison.Ordinal) && !t.Contains("index_name", StringComparison.Ordinal));
        templates.ShouldAllBe(t => !t.Contains("primary_key_name", StringComparison.Ordinal) && !t.Contains("foreign_key_name", StringComparison.Ordinal) && !t.Contains("unique_name", StringComparison.Ordinal));

        // New objects and actions offered as menu choices.
        explorer.Selected = new ObjectNode(pgNode, null, schema);
        explorer.NewObjectChoices.ShouldNotBeEmpty();
        explorer.ObjectActionChoices.ShouldContain(c => c.Parameter == "drop");

        // Docker: nobody listening, then the tool is asked for.
        var tools = new List<string>();
        explorer.RunInDocker();
        explorer.ToolRequested += (_, request) => tools.Add(request.Tool);
        explorer.RunInDocker();
        tools.ShouldBe([ExplorerToolViewModel.DockerTool]);
    }

    [AvaloniaFact]
    [Feature("DSGN-0064", "DBUG-0012", "BKUP-0001")]
    public async Task A_driver_without_a_designer_or_a_server_out_of_reach_opens_no_form_and_tools_go_to_whoever_listens()
    {
        using var h = new Harness(s => s.Drivers.Register(new FakeDriver()));
        var explorer = new ExplorerToolViewModel(h.Services);
        var fake = new DataSourceNode(explorer, h.Services.DataSources.Save(new DataSource { Name = "Fake", DriverId = "fakedb", Host = "x" }));
        var table = new DbObject(ObjectKind.Table, "t");
        new DbObject(ObjectKind.Schema, "s").Add(table);
        var designs = 0;
        explorer.DesignRequested += (_, _) => designs++;
        explorer.Selected = new ObjectNode(fake, null, table);
        await explorer.EditObjectCommand.ExecuteAsync(null);
        await explorer.RunObjectActionCommand.ExecuteAsync("drop");
        await explorer.DebugRoutineCommand.ExecuteAsync(null);
        explorer.Selected = null;
        await explorer.EditObjectCommand.ExecuteAsync(null);
        await explorer.DebugRoutineCommand.ExecuteAsync(null);

        // A server that cannot be reached: the routine's source cannot be read for debugging or editing.
        var unreachable = new DataSourceNode(explorer, h.Services.DataSources.Save(new DataSource { Name = "Gone", DriverId = "postgresql", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None }));
        var routine = new DbObject(ObjectKind.Function, "f") { Id = "1", Routine = new RoutineDetails(string.Empty, "int") { Language = "plpgsql" } };
        new DbObject(ObjectKind.Schema, "s").Add(routine);
        explorer.Selected = new ObjectNode(unreachable, null, routine);
        await explorer.DebugRoutineCommand.ExecuteAsync(null);
        await explorer.EditObjectCommand.ExecuteAsync(null);
        h.Services.Notifications.History.Count(n => n.Severity == Dude.Core.Notifications.NotificationSeverity.Error).ShouldBe(2);

        // A routine with its source is debugged at once (nobody listening) and its form opens; a column has no form.
        routine.Source = "CREATE FUNCTION s.f() RETURNS int LANGUAGE plpgsql AS $$ BEGIN RETURN 1; END $$";
        await explorer.DebugRoutineCommand.ExecuteAsync(null);
        await explorer.EditObjectCommand.ExecuteAsync(null);
        await new ExplorerToolViewModel(h.Services) { Selected = new ObjectNode(unreachable, null, routine) }.EditObjectCommand.ExecuteAsync(null); // nobody listening
        var column = new DbObject(ObjectKind.Column, "c") { Column = new ColumnDetails("int", true, 1) };
        table.Add(column);
        explorer.Selected = new ObjectNode(unreachable, null, column);
        await explorer.EditObjectCommand.ExecuteAsync(null);
        designs.ShouldBe(1);

        // Tools: nothing selected opens nothing; a selection goes to the listener, or nowhere.
        var tools = new List<string>();
        explorer.Selected = null;
        explorer.BackUp();
        explorer.Selected = unreachable;
        explorer.BackUp();
        explorer.ToolRequested += (_, request) => tools.Add(request.Tool);
        explorer.BackUp();
        explorer.Selected = null;
        explorer.BackUp();
        tools.ShouldBe([ExplorerToolViewModel.BackupTool]);
    }
}
