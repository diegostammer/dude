using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;

namespace Dude.App.Tests;

/// <summary>
/// The explorer's object actions at their edges, on an explorer no window listens to: nothing or the wrong kind
/// selected, questions cancelled or unchanged, servers that cannot be reached, and each dialect's own statement.
/// </summary>
public class ExplorerActionsEdgeTests
{
    private static DataSource Unreachable(Harness h, string name, string driver = "postgresql") =>
        h.Services.DataSources.Save(new DataSource { Name = name, DriverId = driver, Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });

    private static (DataSourceNode Source, DbObject Schema, DbObject Table) Tree(ExplorerToolViewModel explorer, DataSource source)
    {
        var node = new DataSourceNode(explorer, source);
        var db = new DbObject(ObjectKind.Database, "db");
        var schema = db.Add(new DbObject(ObjectKind.Schema, "s"));
        var table = schema.Add(new DbObject(ObjectKind.Table, "t"));
        table.Add(new DbObject(ObjectKind.Column, "c") { Column = new ColumnDetails("int", true, 1) });
        node.Adopt(db);
        return (node, schema, table);
    }

    [AvaloniaFact]
    public async Task Nothing_or_the_wrong_kind_selected_does_nothing()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var (source, schema, _) = Tree(explorer, Unreachable(h, "Pg"));
        foreach (var selected in new ExplorerNode?[] { null, new ObjectNode(source, null, schema) })
        {
            explorer.Selected = selected;
            await explorer.RunRoutineCommand.ExecuteAsync(null);
            await explorer.DeleteAllRowsCommand.ExecuteAsync(null);
            await explorer.CountRowsCommand.ExecuteAsync(null);
            await explorer.DuplicateTableCommand.ExecuteAsync(null);
            await explorer.AddColumnCommand.ExecuteAsync(null);
            await explorer.RenameObjectCommand.ExecuteAsync(null);
            await explorer.DropObjectCommand.ExecuteAsync(null);
            await explorer.EditCommentCommand.ExecuteAsync(null);
            await explorer.ChangePasswordCommand.ExecuteAsync(null);
            await explorer.MaintainCommand.ExecuteAsync("VACUUM");
        }

        await explorer.MaintainCommand.ExecuteAsync(null);
        explorer.Selected = source;
        await explorer.ChangePasswordCommand.ExecuteAsync(null); // nobody to ask
        h.Services.Notifications.History.ShouldAllBe(n => n.Title == Dude.App.Localization.Loc.Instance["Explorer.Drop"], "only the schema could be dropped (and its server is not there)");
    }

    [AvaloniaFact]
    public async Task Requests_nobody_listens_to_go_nowhere()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var (source, schema, table) = Tree(explorer, Unreachable(h, "Pg"));
        explorer.FindObjects();
        foreach (var selected in new ExplorerNode[] { new ObjectNode(source, null, table), new ObjectNode(source, null, schema), source, new ObjectNode(source, null, new DbObject(ObjectKind.Table, "loose")) })
        {
            explorer.Selected = selected;
            explorer.FindInData();
            explorer.ChooseSchemas();
        }

        // A routine runs in a console nobody opens; one with arguments is not run when they are not given.
        var routine = schema.Add(new DbObject(ObjectKind.Function, "f") { Routine = new RoutineDetails(string.Empty, "int") });
        var withArguments = schema.Add(new DbObject(ObjectKind.Function, "g") { Routine = new RoutineDetails("a int", "int") });
        explorer.Selected = new ObjectNode(source, null, routine);
        await explorer.RunRoutineCommand.ExecuteAsync(null);
        var consoles = new List<string>();
        explorer.RunInConsoleRequested += (_, request) => consoles.Add(request.Sql);
        await explorer.RunRoutineCommand.ExecuteAsync(null);
        explorer.Selected = new ObjectNode(source, null, withArguments);
        await explorer.RunRoutineCommand.ExecuteAsync(null); // nobody to ask for the arguments
        consoles.ShouldHaveSingleItem();

        // The DDL generator for objects chosen elsewhere, twice.
        var scripts = new List<DdlGeneratorViewModel>();
        explorer.DdlGeneratorRequested += (_, generator) => scripts.Add(generator);
        explorer.ScriptObjects([new ObjectNode(source, null, table)]);
        explorer.ScriptObjects([new ObjectNode(source, null, table)]);
        scripts.Count.ShouldBe(2);
    }

    [AvaloniaFact]
    public async Task Questions_cancelled_or_unchanged_change_nothing()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var (source, _, table) = Tree(explorer, Unreachable(h, "Pg"));
        var answers = new Queue<string?>();
        explorer.AskText = (_, _, _) => Task.FromResult(answers.Dequeue());
        explorer.Selected = new ObjectNode(source, null, table);

        answers.Enqueue(null);
        await explorer.DuplicateTableCommand.ExecuteAsync(null);
        answers.Enqueue(null);
        await explorer.AddColumnCommand.ExecuteAsync(null);
        answers.Enqueue(null);
        await explorer.EditCommentCommand.ExecuteAsync(null);
        answers.Enqueue("t");
        await explorer.RenameObjectCommand.ExecuteAsync(null); // the same name
        answers.Enqueue("   ");
        await explorer.RenameObjectCommand.ExecuteAsync(null); // no name
        answers.ShouldBeEmpty();
        h.Services.Notifications.History.ShouldBeEmpty();

        // A password asked once and then cancelled.
        explorer.Selected = source;
        var secrets = new Queue<string?>(["new", null]);
        explorer.AskSecret = _ => Task.FromResult(secrets.Dequeue());
        await explorer.ChangePasswordCommand.ExecuteAsync(null);
        secrets.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task Unreachable_servers_report_each_dialects_statement_failing()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        explorer.AskText = (_, text, _) => Task.FromResult<string?>(text.Length == 0 ? "note text" : "copy");
        int Errors() => h.Services.Notifications.History.Count(n => n.Severity == Core.Notifications.NotificationSeverity.Error);

        // PostgreSQL: counting, copying (with its rows: nobody to ask), adding a column, maintenance of the table and the database.
        var (pg, _, pgTable) = Tree(explorer, Unreachable(h, "Pg"));
        explorer.Selected = new ObjectNode(pg, null, pgTable);
        await explorer.CountRowsCommand.ExecuteAsync(null);
        await explorer.DuplicateTableCommand.ExecuteAsync(null);
        await explorer.AddColumnCommand.ExecuteAsync(null);
        await explorer.MaintainCommand.ExecuteAsync("REINDEX");
        Errors().ShouldBe(4);
        explorer.Selected = pg;
        await explorer.MaintainCommand.ExecuteAsync("VACUUM");
        await explorer.MaintainCommand.ExecuteAsync("REINDEX");
        var bare = new DataSourceNode(explorer, Unreachable(h, "Bare") with { Database = null });
        explorer.Selected = bare;
        await explorer.MaintainCommand.ExecuteAsync("REINDEX");
        Errors().ShouldBe(7);

        // MySQL copies with LIKE; a table outside any schema is named alone.
        var (my, _, _) = Tree(explorer, Unreachable(h, "My", "mysql"));
        explorer.Selected = new ObjectNode(my, null, new DbObject(ObjectKind.Table, "loose"));
        await explorer.DuplicateTableCommand.ExecuteAsync(null);
        Errors().ShouldBe(8);

        // SQL Server reads the table to script its copy, and adds columns with ADD.
        var (ms, _, msTable) = Tree(explorer, Unreachable(h, "Ms", "sqlserver"));
        explorer.Selected = new ObjectNode(ms, null, msTable);
        await explorer.DuplicateTableCommand.ExecuteAsync(null);
        await explorer.AddColumnCommand.ExecuteAsync(null);
        Errors().ShouldBe(10);
    }

    [AvaloniaFact]
    public async Task All_data_sources_are_exported_when_none_is_selected()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        Unreachable(h, "One");
        Unreachable(h, "Two");
        var zip = Path.Combine(h.Root, "all.zip");
        explorer.PickFile = _ => Task.FromResult<string?>(zip);
        explorer.AskSecret = _ => Task.FromResult<string?>("zip password");
        explorer.Selected = null;
        await explorer.ExportToFileCommand.ExecuteAsync(null);
        File.Exists(zip).ShouldBeTrue();
        h.Services.Notifications.History.ShouldContain(n => n.Message.Contains(zip, StringComparison.Ordinal));
    }
}
