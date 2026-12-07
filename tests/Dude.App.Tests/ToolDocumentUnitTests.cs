using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Cli;
using Dude.Core.Connections;
using Dude.Core.Tasks;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Backup;
using Dude.Sdk.Connections;
using Dude.Sdk.Debugging;
using Dude.Sdk.Drivers;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Routines;
using Dude.Sdk.Sessions;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>The tool tabs' edge cases: session restore, saved state, empty selections and malformed input.</summary>
public class ToolDocumentUnitTests
{
    private static DataSource Source(Harness h, string? database = "shop") =>
        h.Services.DataSources.Save(new DataSource { Name = "Local", Host = "localhost", Port = 5432, Database = database, User = "dude" });

    [AvaloniaFact]
    public void Backup_tabs_keep_their_options_through_the_session_and_saved_tasks()
    {
        using var h = new Harness();
        var source = Source(h);
        h.Services.SavedTasks.Save(new SavedTask { Kind = BackupDocumentViewModel.KindName, Name = "kept" });
        var database = new DbObject(ObjectKind.Database, "shop");
        var sales = database.Add(new DbObject(ObjectKind.Schema, "sales"));
        sales.Add(new DbObject(ObjectKind.Table, "orders"));
        database.Add(new DbObject(ObjectKind.Schema, "pg_toast") { IsSystem = true });
        var backup = new BackupDocumentViewModel(h.Services, source, () => database, new DumpObject("sales"));
        backup.SavedTasks.ShouldHaveSingleItem().Name.ShouldBe("kept");
        backup.Objects.Select(o => o.Label).ShouldBe(["sales", "sales.orders"]);
        backup.IsLocal.ShouldBeTrue();
        backup.Objects[1].IsChecked = true;
        backup.SelectedObjects.ShouldBe([new DumpObject("sales")]);
        backup.Compression = 3;
        backup.Format = backup.Formats[2];
        backup.Arguments = "--file='unclosed";
        backup.CommandText.ShouldBeEmpty("a command line that cannot be read is not shown");
        backup.CopyCommand();
        backup.DeleteTask();
        backup.Cancel();

        var state = backup.CaptureState();
        state["arguments"].ShouldBe("--file='unclosed");
        var again = (BackupDocumentViewModel)h.ViewModel.CreateDocument(BackupDocumentViewModel.KindName, backup.Id!)!;
        again.RestoreState(state);
        (again.Compression, again.Format.Value, again.ArgumentsEdited).ShouldBe((3m, DumpFormat.Directory, true));
        again.RestoreState(new Dictionary<string, string> { ["compression"] = "none", ["jobs"] = "x", ["format"] = "Unknown" });
        (again.Compression, again.Jobs, again.Format.Value).ShouldBe(((decimal?)null, 1m, DumpFormat.Directory));
        Should.Throw<ArgumentNullException>(() => again.RestoreState(null!));
        new BackupDocumentViewModel(h.Services, source).Objects.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public void Restore_tabs_take_the_format_from_existing_files_only()
    {
        using var h = new Harness();
        var source = Source(h, database: null);
        var restore = (RestoreDocumentViewModel)h.ViewModel.CreateDocument(RestoreDocumentViewModel.KindName, $"restore:{source.Id:N}:x")!;
        restore.TargetDatabase.ShouldBeEmpty();
        restore.FilePath = Path.Combine(h.Root, "missing.dump");
        restore.Format.Value.ShouldBe(DumpFormat.Custom);
        restore.FilePath = "  ";
        restore.RestoreState(new Dictionary<string, string> { ["jobs"] = "many" });
        restore.Jobs.ShouldBe(1);
        restore.CaptureState()["database"].ShouldBeEmpty();
    }

    [AvaloniaFact]
    public void Design_tabs_come_back_from_their_id()
    {
        using var h = new Harness();
        var source = Source(h);
        var designer = PostgresDesigner.Instance;
        var table = new DbObject(ObjectKind.Database, "shop").Add(new DbObject(ObjectKind.Schema, "sales")).Add(new DbObject(ObjectKind.Table, "events") { Subtype = "partitioned" });
        table.Properties["partition_key"] = "LIST (kind)";
        var form = designer.NewForm(PostgresDesigner.Partition, table);
        var id = DesignDocumentViewModel.IdFor(source, form);
        var restored = DesignDocumentViewModel.FormFromId(designer, id).ShouldNotBeNull();
        (restored.Kind, restored.Context!.Name, restored.Context.Subtype, restored.Context.Properties["partition_key"]).ShouldBe((PostgresDesigner.Partition, "events", "partitioned", "LIST (kind)"));
        restored.Context.Ancestor(ObjectKind.Schema)!.Name.ShouldBe("sales");
        var document = (DesignDocumentViewModel)h.ViewModel.CreateDocument(DesignDocumentViewModel.KindName, id)!;
        document.ObjectKey.ShouldBe(id);
        document.Fields.Single(f => f.Id == "name").Value = "events_a";
        var state = document.CaptureState();
        document.Fields.Single(f => f.Id == "name").Value = string.Empty;
        document.RestoreState(state);
        document.Values()["name"].ShouldBe("events_a");
        document.OpenInConsole();
        Should.Throw<ArgumentNullException>(() => document.RestoreState(null!));

        var schemaId = DesignDocumentViewModel.IdFor(source, designer.NewForm(PostgresDesigner.Schema, null));
        DesignDocumentViewModel.FormFromId(designer, schemaId)!.Context.ShouldBeNull();
        DesignDocumentViewModel.FormFromId(designer, $"design:{source.Id:N}:x").ShouldBeNull();
        DesignDocumentViewModel.FormFromId(designer, $"design:{source.Id:N}:x:%%%").ShouldBeNull();
        DesignDocumentViewModel.FormFromId(designer, $"design:{source.Id:N}:x:{Convert.ToBase64String("[1]"u8.ToArray())}").ShouldBeNull();
        DesignDocumentViewModel.FormFromId(designer, $"design:{source.Id:N}:x:{Convert.ToBase64String("{}"u8.ToArray())}").ShouldBeNull();
        var edit = designer.EditForm(new DbObject(ObjectKind.Function, "f") { Routine = new RoutineDetails(string.Empty, "int") })!;
        DesignDocumentViewModel.IdFor(source, edit).Split(':').Length.ShouldBe(3);
        Should.Throw<ArgumentNullException>(() => DesignDocumentViewModel.IdFor(null!, edit));
        Should.Throw<ArgumentNullException>(() => DesignDocumentViewModel.IdFor(source, null!));
        Should.Throw<ArgumentNullException>(() => DesignDocumentViewModel.FormFromId(null!, id));
        Should.Throw<ArgumentNullException>(() => DesignDocumentViewModel.FormFromId(designer, null!));
        var field = new DesignFieldViewModel(new Sdk.Design.DesignField("default", Sdk.Design.DesignFieldType.Check, "false")) { IsChecked = true };
        field.Value.ShouldBe("true");
    }

    [AvaloniaFact]
    public void Transfer_and_other_tool_tabs_come_back_with_the_session()
    {
        using var h = new Harness();
        var source = Source(h);
        TransferDocumentViewModel.TableOf("transfer:a:b:sales.orders").ShouldBe(new TableRef("sales", "orders"));
        TransferDocumentViewModel.TableOf("transfer:a:b").ShouldBeNull();
        TransferDocumentViewModel.TableOf("transfer:a:b:orders").ShouldBeNull();
        var table = new DbObject(ObjectKind.Table, "orders");
        table.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) });
        table.Add(new DbObject(ObjectKind.Column, "total") { Column = new ColumnDetails("int", true, 2) { GeneratedExpression = "1" } });
        var shape = TransferDocumentViewModel.Shape(table);
        shape.Columns.ShouldBe(["id"], "generated columns are not copied");
        shape.Keys.ShouldBeEmpty("no primary key, no keys");
        Should.Throw<ArgumentNullException>(() => TransferDocumentViewModel.Shape(null!));

        var transfer = new TransferDocumentViewModel(h.Services, source, new TableRef("sales", "orders"), ["id", "name"], ["id"]);
        transfer.Columns[1].Include = false;
        transfer.Columns[1].Source = "upper(name)";
        transfer.CommitEachBatch = true;
        transfer.Mode = transfer.Modes[2];
        var state = transfer.CaptureState();
        var again = (TransferDocumentViewModel)h.ViewModel.CreateDocument(TransferDocumentViewModel.KindName, transfer.Id!)!;
        again.RestoreState(state);
        again.Columns.Select(c => (c.Column, c.Include, c.Source)).ShouldBe([("id", true, "id"), ("name", false, "upper(name)")]);
        (again.Mode.Value, again.CommitEachBatch, again.TargetSource!.Id).ShouldBe((Tools.Import.ImportMode.Upsert, true, source.Id));
        again.RestoreState(new Dictionary<string, string> { ["batch"] = "x", ["mode"] = "Other", ["target"] = "nobody", ["columns"] = "broken" });
        again.BatchSize.ShouldBe(500);
        Should.Throw<ArgumentNullException>(() => again.RestoreState(null!));

        h.ViewModel.CreateDocument(ConnectionDiagnosticsViewModel.KindName, $"diagnostics:{source.Id:N}").ShouldBeOfType<ConnectionDiagnosticsViewModel>();
        h.ViewModel.CreateDocument(DockerDatabaseViewModel.KindName, DockerDatabaseViewModel.KindName).ShouldBeOfType<DockerDatabaseViewModel>();
        h.ViewModel.CreateDocument(BackupDocumentViewModel.KindName, $"backup:{Guid.NewGuid():N}:x").ShouldBeNull();
        h.ViewModel.CreateDocument("unknown-tool", "x").ShouldBeNull();
        h.ViewModel.OpenTool(new ToolRequest(ExplorerToolViewModel.TransferTool, source, null, null)).ShouldBeNull("a transfer needs a table");
        h.ViewModel.OpenTool(new ToolRequest("nothing", source, null, null)).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => h.ViewModel.OpenTool(null!));
        new ConnectionDiagnosticsView().ShouldNotBeNull();
    }

    [AvaloniaFact]
    public async Task Explorer_tool_commands_do_nothing_without_a_selection()
    {
        using var h = new Harness();
        var explorer = h.ViewModel.Factory.Explorer;
        explorer.Selected = null;
        (explorer.CanBackUp, explorer.CanRestore, explorer.CanCopyRows, explorer.CanCreateObject, explorer.CanEditObject, explorer.HasObjectActions, explorer.HasTemplates)
            .ShouldBe((false, false, false, false, false, false, false));
        explorer.BackUp();
        explorer.NewObject("schema");
        explorer.NewObject(null);
        explorer.InsertTemplate("table");
        await explorer.EditObject();
        await explorer.RunObjectAction("drop");
        h.ViewModel.Factory.OpenDocuments.OfType<BackupDocumentViewModel>().ShouldBeEmpty();
        await h.ViewModel.HandleCommandLineAsync(new CommandLineOptions());
        Should.Throw<ArgumentNullException>(() => h.ViewModel.HandleCommandLineAsync(null!));
        h.ViewModel.AttachCommandLine(null, null);
    }

    [AvaloniaFact]
    [Feature("BKUP-0010", "DSGN-0020", "XFER-0053", "PLAT-0018")]
    public async Task Tool_tabs_work_without_listeners_ports_databases_or_driver_tools()
    {
        using var h = new Harness();
        h.Services.Drivers.Register(new PlainDriver());
        var source = h.Services.DataSources.Save(new DataSource { Name = "Portless", Host = "localhost", User = "dude" });
        var backup = new BackupDocumentViewModel(h.Services, source) { FilePath = "{database}-{source}.dump" };
        backup.CommandText.ShouldContain("PGPORT=5432");
        var dialogs = new FakeFileDialogs();
        backup.FileDialogs = dialogs;
        await backup.Browse();
        dialogs.Asked.ShouldHaveSingleItem().ShouldEndWith(": -Portless.dump", Case.Sensitive, "no database to name the file after");
        backup.CopyCommand();
        var restore = new RestoreDocumentViewModel(h.Services, source);
        restore.RestoreState(new Dictionary<string, string> { ["jobs"] = "3" });
        restore.Jobs.ShouldBe(3);
        var plain = h.Services.DataSources.Save(new DataSource { Name = "Plain", DriverId = "plain", Host = "localhost", Port = 1 });
        var restorePlain = new RestoreDocumentViewModel(h.Services, plain) { FilePath = Path.Combine(h.Root, "any.dump") };
        restorePlain.Format.Value.ShouldBe(DumpFormat.Custom, "a driver without tools reads no file formats");
        new ConnectionDiagnosticsViewModel(h.Services, source).CopyReport();
        var designer = PostgresDesigner.Instance;
        var design = new DesignDocumentViewModel(h.Services, source, designer, designer.NewForm(PostgresDesigner.Schema, null));
        design.Fields.Single(f => f.Id == "name").Value = "crm";
        design.OpenInConsole();
        var window = new Avalonia.Controls.Window { Content = new ConnectionDiagnosticsView() };
        window.Show();
        window.Close();

        var transfer = new TransferDocumentViewModel(h.Services, source, new TableRef("sales", "orders"), ["id"], ["id"]) { TargetSource = null, CommitEachBatch = false };
        var state = transfer.CaptureState();
        (state["target"], state["commitEach"]).ShouldBe((string.Empty, "false"));
        var empty = new TransferDocumentViewModel(h.Services, source, new TableRef("sales", "orders"), [], []);
        empty.RestoreState(new Dictionary<string, string>());
        empty.RestoreState(new Dictionary<string, string> { ["columns"] = string.Empty });
        empty.RestoreState(new Dictionary<string, string> { ["columns"] = "broken\u001ea\u001f1\u001fa\u001fa" });
        empty.Columns.ShouldHaveSingleItem().Column.ShouldBe("a");
        var table = new DbObject(ObjectKind.Table, "orders");
        table.Add(new DbObject(ObjectKind.Column, "bare"));
        table.Add(new DbObject(ObjectKind.PrimaryKey, "orders_pkey"));
        var shape = TransferDocumentViewModel.Shape(table);
        (shape.Columns.Single(), shape.Keys.Count).ShouldBe(("bare", 0));
        var keyed = new DbObject(ObjectKind.Table, "keyed");
        keyed.Add(new DbObject(ObjectKind.PrimaryKey, "keyed_pkey") { Key = new KeyDetails(["id"]) });
        TransferDocumentViewModel.Shape(keyed).Keys.ShouldBe(["id"]);

        // Design tabs of a table context, with or without a partition key.
        string DesignId(string json) => $"design:{source.Id:N}:x:{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json))}";
        DesignDocumentViewModel.FormFromId(designer, DesignId("""{"kind":"trigger","context":"shop\u001fsales\u001fevents","contextKind":"Table"}"""))!
            .Context!.Properties.ContainsKey("partition_key").ShouldBeFalse();
        DesignDocumentViewModel.FormFromId(designer, DesignId("""{"kind":"trigger","context":"shop\u001fsales\u001fevents","contextKind":"Table","partitionKey":""}"""))!
            .Context!.Properties.ContainsKey("partition_key").ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("BKUP-0010", "DSGN-0020", "XFER-0053", "DBUG-0012")]
    public void Tools_open_for_databases_and_loose_objects_and_saved_tabs_need_their_source()
    {
        using var h = new Harness();
        h.Services.Drivers.Register(new PlainDriver());
        var source = Source(h);
        h.ViewModel.OpenTool(new ToolRequest(ExplorerToolViewModel.BackupTool, source, "other", null)).ShouldBeOfType<BackupDocumentViewModel>();
        foreach (var model in new DbObject?[] { new DbObject(ObjectKind.Table, "loose"), new DbObject(ObjectKind.Column, "c"), null })
        {
            h.ViewModel.OpenTool(new ToolRequest(ExplorerToolViewModel.BackupTool, source, null, model)).ShouldBeOfType<BackupDocumentViewModel>();
        }

        h.ViewModel.OpenTool(new ToolRequest(ExplorerToolViewModel.TransferTool, source, null, new DbObject(ObjectKind.Table, "loose"))).ShouldBeOfType<TransferDocumentViewModel>();

        var gone = Guid.NewGuid().ToString("N");
        foreach (var kind in new[] { RestoreDocumentViewModel.KindName, ConnectionDiagnosticsViewModel.KindName, DebuggerDocumentViewModel.KindName, TransferDocumentViewModel.KindName, DesignDocumentViewModel.KindName })
        {
            h.ViewModel.CreateDocument(kind, $"{kind}:{gone}:x:1").ShouldBeNull($"{kind} without its data source");
        }

        h.ViewModel.CreateDocument(DebuggerDocumentViewModel.KindName, $"debugger:{source.Id:N}:x:1").ShouldBeNull("the tree is not loaded");
        h.ViewModel.CreateDocument(TransferDocumentViewModel.KindName, $"transfer:{source.Id:N}:x").ShouldBeNull();
        h.ViewModel.CreateDocument(DesignDocumentViewModel.KindName, $"design:{source.Id:N}:x").ShouldBeNull();
        var plain = h.Services.DataSources.Save(new DataSource { Name = "Plain", DriverId = "plain", Host = "localhost", Port = 1 });
        h.ViewModel.CreateDocument(DebuggerDocumentViewModel.KindName, $"debugger:{plain.Id:N}:x:1").ShouldBeNull("the driver debugs nothing");
        h.ViewModel.CreateDocument(DesignDocumentViewModel.KindName, DesignDocumentViewModel.IdFor(plain, PostgresDesigner.Instance.NewForm(PostgresDesigner.Schema, null)))
            .ShouldBeNull("the driver designs nothing");
        h.ViewModel.Factory.Explorer.ShowOnlyFavourites = true;
        h.ViewModel.CreateDocument(DebuggerDocumentViewModel.KindName, $"debugger:{source.Id:N}:x:1").ShouldBeNull("the data source is not in the tree");
    }

    [AvaloniaFact]
    [Feature("PLAT-0025", "DSGN-0020", "DBUG-0012")]
    public async Task Explorer_tool_requests_without_listeners_and_command_lines_for_hidden_sources()
    {
        using var h = new Harness();
        h.Services.Drivers.Register(new PlainDriver());
        var source = Source(h);
        var explorer = new ExplorerToolViewModel(h.Services);
        var sourceNode = new DataSourceNode(explorer, source);
        explorer.Selected = sourceNode;
        explorer.BackUp();
        explorer.Restore();
        explorer.Diagnose();
        explorer.RunInDocker();
        explorer.NewObject(PostgresDesigner.Schema);
        explorer.InsertTemplate("table");
        await explorer.RunObjectAction("drop");
        explorer.Selected = new DatabaseNode(sourceNode, new DbObject(ObjectKind.Database, "shop"));
        explorer.NewObject(PostgresDesigner.Schema);
        var listened = new ExplorerToolViewModel(h.Services);
        var tools = new List<ToolRequest>();
        listened.ToolRequested += (_, request) => tools.Add(request);
        listened.Selected = new DataSourceNode(listened, source);
        listened.Diagnose();
        tools.Single().Source.ShouldBe(source);
        DbObject? context = null;
        listened.DesignRequested += (_, request) => context = request.Form.Context;
        var loaded = new DbObject(ObjectKind.Database, "shop");
        listened.Selected = new DatabaseNode(new DataSourceNode(listened, source), new DbObject(ObjectKind.Database, "shop"), loaded);
        listened.NewObject(PostgresDesigner.Schema);
        context.ShouldBeSameAs(loaded, "a loaded database is the context");
        var info = new DbObject(ObjectKind.Database, "other");
        listened.Selected = new DatabaseNode(new DataSourceNode(listened, source), info);
        listened.NewObject(PostgresDesigner.Schema);
        context.ShouldBeSameAs(info, "an unloaded database is the context as the server lists it");
        explorer.Selected = new ObjectNode(sourceNode, "shop", new DbObject(ObjectKind.Function, "f") { Id = "1", Routine = new RoutineDetails(string.Empty, "int") { Language = "plpgsql" } });
        explorer.CanDebug.ShouldBeTrue();
        var plain = new DataSourceNode(explorer, new DataSource { Name = "Plain", DriverId = "plain" });
        explorer.Selected = new ObjectNode(plain, null, new DbObject(ObjectKind.Function, "f") { Id = "1" });
        explorer.CanDebug.ShouldBeFalse("the driver has no debugger");
        var sales = new DbObject(ObjectKind.Schema, "sales");
        foreach (var model in new[] { sales.Add(new DbObject(ObjectKind.View, "v")), new DbObject(ObjectKind.Table, "loose"), sales.Add(new DbObject(ObjectKind.Sequence, "seq")) })
        {
            var wired = h.ViewModel.Factory.Explorer;
            wired.Selected = new ObjectNode(new DataSourceNode(wired, source), "shop", model);
            wired.InsertTemplate("table"); // key names follow the selected table or view, and its schema
        }

        h.ViewModel.Factory.Explorer.Selected = new DataSourceNode(h.ViewModel.Factory.Explorer, source);
        h.ViewModel.Factory.Explorer.InsertTemplate("table"); // nothing loaded: placeholder names

        explorer.Selected = new FolderNode("folder", null, null);
        await explorer.RunObjectAction("drop");

        // A second window forgets nothing more; a saved command-line source keeps its password; a hidden one is not selected.
        _ = new MainWindowViewModel(h.Services);
        h.Services.DataSources.Save(new DataSource { Name = "Starred", Host = "localhost", Starred = true });
        h.ViewModel.Factory.Explorer.ShowOnlyFavourites = true;
        await h.ViewModel.HandleCommandLineAsync(CommandLineParser.Parse(["--connect", "host=127.0.0.1|port=1|database=x|user=u|password=secret|name=Kept|save=true"]).Options);
        var kept = h.Services.DataSources.All.Single(s => s.Name == "Kept");
        h.Services.Secrets.Get(kept.SecretKey).ShouldBe("secret");
        h.ViewModel.Factory.Explorer.Selected.ShouldBeNull();
        h.ViewModel.Factory.Explorer.ShowOnlyFavourites = false;
        await h.ViewModel.HandleCommandLineAsync(CommandLineParser.Parse(["--connect", "host=127.0.0.1|port=1|database=x|user=u|name=Shown"]).Options);
        h.ViewModel.Factory.Explorer.Selected.ShouldBeOfType<DataSourceNode>().Source.Name.ShouldBe("Shown");
    }

    [AvaloniaFact]
    [Feature("DBUG-0012")]
    public async Task The_debugger_tab_handles_unnamed_and_missing_arguments_saved_values_and_a_lost_session()
    {
        using var h = new Harness();
        var source = Source(h);
        h.Services.Secrets.Set(source.SecretKey, "unused");
        var fake = new FakeDebugger();
        var routine = new DbObject(ObjectKind.Function, "f");
        DebuggerDocumentViewModel.BodyOf("no body").ShouldBe("no body");
        var debugger = new DebuggerDocumentViewModel(h.Services, source, fake, routine, [new RoutineArgument(null)]);
        debugger.Id!.ShouldEndWith(":", Case.Sensitive, "a routine without an id");
        debugger.Lines.ShouldHaveSingleItem().Text.ShouldBeEmpty();
        var (named, unnamed, defaulted) = (debugger.Arguments.Rows[0], debugger.Arguments.Rows[1], debugger.Arguments.Rows[2]);
        (named.Name, named.Type, named.Label, named.IsNull, named.HasDefault).ShouldBe(("n", "integer", "n (integer)", true, false));
        (unnamed.Label, unnamed.Value, unnamed.IsNull, unnamed.CanType).ShouldBe(("text", string.Empty, false, true));
        unnamed.ValueLabel.ShouldContain("text");
        unnamed.NullLabel.ShouldContain("text");
        (defaulted.UseDefault, defaulted.CanType).ShouldBe((true, false), "a parameter with a default uses it at first");
        defaulted.DefaultText.ShouldContain("1");
        defaulted.DefaultLabel.ShouldContain("d");
        debugger.CallSql.ShouldBe("NULL,,DEFAULT");

        // Nothing runs before a session starts.
        await debugger.StepInto();
        await debugger.SetVariable(null);
        fake.Calls.ShouldBeEmpty();

        // Saved values: NULL markers and fewer values than arguments.
        unnamed.Value = "x";
        var state = debugger.CaptureState();
        var again = new DebuggerDocumentViewModel(h.Services, source, fake, routine, id: debugger.Id);
        again.RestoreState(state);
        (again.Arguments.Rows[0].IsNull, again.Arguments.Rows[1].Value, again.Arguments.Rows[2].UseDefault).ShouldBe((true, "x", true));
        again.RestoreState(new Dictionary<string, string> { ["values"] = "7" });
        (again.Arguments.Rows[0].IsNull, again.Arguments.Rows[0].Value, again.Arguments.Rows[1].Value).ShouldBe((false, "7", "x"));
        again.RestoreState(new Dictionary<string, string>());
        again.RunWithoutDebugging();
        Should.Throw<ArgumentNullException>(() => again.RestoreState(null!));
        DebuggerDocumentViewModel.RoutineIdOf("debugger:x").ShouldBeNull();

        string? ran = null;
        debugger.RunRequested += (_, sql) => ran = sql;
        debugger.RunWithoutDebugging();
        ran.ShouldBe("NULL,x,DEFAULT;");
        new DebuggerDocumentViewModel(h.Services, source, fake, routine).CallSql.ShouldBe("NULL,x,DEFAULT", "the last values come back");
        await debugger.Start();
        debugger.IsPaused.ShouldBeTrue(debugger.Status);
        debugger.Stack.Select(f => f.ToString()).ShouldBe([debugger.Stack[0].Label, debugger.Stack[1].Label]);
        debugger.Stack[0].Label.ShouldBe("f()  " + Dude.App.Localization.Loc.Instance.Format("Debugger.Line", 1));
        debugger.Stack[1].Label.ShouldContain("(n=1)");
        debugger.Variables.Single().Variable.Name.ShouldBe("v");
        debugger.Variables.Single().Value.ShouldBe("NULL");
        await debugger.SetVariable(debugger.Variables.Single());
        await debugger.ToggleBreakpoint(debugger.Lines[0]);
        await debugger.ToggleBreakpoint(debugger.Lines[0]);
        debugger.SelectedFrame = debugger.Stack[1];
        await Until(() => !debugger.IsRunning, "the frame to load");
        fake.Calls.ShouldBe(["set v", "break 9:1", "clear 9:1", "frame 1"]);

        // The session is lost while paused: the commands do nothing.
        await debugger.CloseSessionAsync();
        await debugger.CloseSessionAsync();
        await debugger.StepOver();
        fake.Calls.Count.ShouldBe(4);
    }

    [AvaloniaFact]
    [Feature("EXEC-0029")]
    public async Task Routine_runs_need_a_caller_skip_the_form_without_arguments_and_report_console_failures()
    {
        using var h = new Harness();
        var u = new User(h);
        h.Services.Drivers.Register(new PlainDriver());
        var source = Source(h);
        var plain = h.Services.DataSources.Save(new DataSource { Name = "Plain", DriverId = "plain", Host = "localhost", Port = 1 });
        var closed = h.Services.DataSources.Save(new DataSource { Name = "Closed", Host = "127.0.0.1", Port = 1, Database = "x", User = "u" });
        h.Services.Secrets.Set(closed.SecretKey, "x");
        var ran = new List<string>();
        var routine = new DbObject(ObjectKind.Function, "f") { Routine = new RoutineDetails("a integer", "int") };
        (await h.ViewModel.RunRoutineAsync(plain, routine, null, ran.Add)).ShouldBeFalse("the driver builds no calls");
        (await h.ViewModel.RunRoutineAsync(source, new DbObject(ObjectKind.Function, "now") { Routine = new RoutineDetails(string.Empty, "int") }, null, ran.Add)).ShouldBeTrue();
        ran.ShouldBe(["SELECT * FROM now();"], "no arguments, no form");
        await Should.ThrowAsync<ArgumentNullException>(() => h.ViewModel.RunRoutineAsync(null!, routine, null, ran.Add));
        await Should.ThrowAsync<ArgumentNullException>(() => h.ViewModel.RunRoutineAsync(source, null!, null, ran.Add));
        await Should.ThrowAsync<ArgumentNullException>(() => h.ViewModel.RunRoutineAsync(source, routine, null, null!));

        // A second question replaces the first, which then runs nothing.
        var first = h.ViewModel.RunRoutineAsync(source, routine, null, ran.Add);
        var dialog = h.ViewModel.RoutineCall;
        var second = dialog.AskAsync(new RoutineArgumentsViewModel(PostgresRoutineCaller.Instance, routine));
        (await first).ShouldBeTrue();
        dialog.Cancel();
        (await second).ShouldBeNull();
        ran.Count.ShouldBe(1);
        Should.Throw<ArgumentNullException>(() => dialog.AskAsync(null!));
        new RoutineCallDialogViewModel().Run(); // nothing asked, nothing to answer

        // Remembered values: NULL, the default and text; fewer values leave the other rows.
        var schema = new DbObject(ObjectKind.Schema, "s");
        var withDefaults = schema.Add(new DbObject(ObjectKind.Function, "g") { Routine = new RoutineDetails("a integer, b text, c integer", "int") });
        withDefaults.Properties["arguments"] = "a integer, b text DEFAULT 'x'::text, c integer";
        h.Services.SavedTasks.Save(new Core.Tasks.SavedTask
        {
            Kind = RoutineArgumentsViewModel.TaskKind,
            Name = RoutineArgumentsViewModel.KeyOf(source, withDefaults),
            State = { ["0"] = "null", ["1"] = "default", ["2"] = "=3" },
        });
        var remembered = RoutineArgumentsViewModel.Remembered(h.Services.SavedTasks, source, withDefaults).ShouldNotBeNull();
        var form = new RoutineArgumentsViewModel(PostgresRoutineCaller.Instance, withDefaults, remembered);
        form.CallSql.ShouldBe("SELECT * FROM s.g(NULL, c => 3)");
        form.Fill([new RoutineArgument("1"), new RoutineArgument(null, UseDefault: true)]);
        form.CallSql.ShouldBe("SELECT * FROM s.g(1, c => 3)");
        form.Rows[1].UseDefault = false;
        form.Rows[1].IsNull = true;
        form.Rows[1].UseDefault.ShouldBeFalse();
        form.Rows[0].UseDefault = true;
        form.Rows[0].UseDefault.ShouldBeTrue();
        form.CallSql.ShouldBe("SELECT * FROM s.g(1, NULL, 3)", "a parameter without a default keeps its value");
        RoutineArgumentsViewModel.Remembered(h.Services.SavedTasks, plain, withDefaults).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => form.Fill(null!));
        Should.Throw<ArgumentNullException>(() => form.Remember(null!, source));
        Should.Throw<ArgumentNullException>(() => RoutineArgumentsViewModel.Remembered(null!, source, routine));
        Should.Throw<ArgumentNullException>(() => RoutineArgumentsViewModel.KeyOf(null!, routine));
        Should.Throw<ArgumentNullException>(() => RoutineArgumentsViewModel.KeyOf(source, null!));
        Should.Throw<ArgumentNullException>(() => new RoutineArgumentsViewModel(null!, routine));
        Should.Throw<ArgumentNullException>(() => new RoutineArgumentsViewModel(PostgresRoutineCaller.Instance, null!));

        // Drivers without calls fall back to asking for the argument list; without a prompt nothing runs.
        var explorer = h.ViewModel.Factory.Explorer;
        explorer.Selected = new ObjectNode(new DataSourceNode(explorer, plain), null, routine);
        var asking = explorer.RunRoutine();
        h.ViewModel.Prompt.IsOpen.ShouldBeTrue();
        h.ViewModel.Prompt.Text = "1";
        h.ViewModel.Prompt.Accept();
        await asking;
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe("SELECT * FROM f(1);");
        var unwired = new ExplorerToolViewModel(h.Services);
        unwired.Selected = new ObjectNode(new DataSourceNode(unwired, source), null, routine);
        await unwired.RunRoutine();

        // The console command: nothing without a console, a statement or a caller; connection errors are reported.
        h.ViewModel.Factory.Show(h.ViewModel.OpenDataSourceEditor(source));
        await h.ViewModel.RunRoutineFromConsoleAsync();
        var plainConsole = h.ViewModel.OpenConsole(plain);
        u.Write(h, plainConsole, "SELECT f(1);");
        await h.ViewModel.RunRoutineFromConsoleAsync();
        var empty = h.ViewModel.OpenConsole(closed);
        await h.ViewModel.RunRoutineFromConsoleAsync();
        h.Services.Notifications.History.Count(n => n.Message == T("Debugger.NoCall")).ShouldBe(2);
        u.Write(h, empty, "SELECT f(1);");
        await h.ViewModel.RunRoutineFromConsoleAsync();
        h.Services.Notifications.History.ShouldContain(n => n.Group == "routines" && n.Severity == Core.Notifications.NotificationSeverity.Error);
    }

    [AvaloniaFact]
    [Feature("IOEX-0030")]
    public async Task Sql_files_outside_a_data_source_ask_which_one_to_import_into()
    {
        using var h = new Harness();
        var file = Path.Combine(h.Root, "loose.sql");
        await File.WriteAllTextAsync(file, "SELECT 1;", TestContext.Current.CancellationToken);
        var prompt = h.ViewModel.Prompt;
        var asking = h.ViewModel.ImportDumpAsync(file, null);
        (prompt.IsOpen, prompt.Text).ShouldBe((true, string.Empty), "no data sources to offer");
        prompt.Cancel();
        (await asking).ShouldBeNull();

        var source = Source(h);
        h.ViewModel.Factory.Explorer.Selected = null;
        asking = h.ViewModel.ImportDumpAsync(file, null);
        (prompt.Title, prompt.Text).ShouldBe((T("Restore.ImportInto"), "Local"));
        prompt.Text = "loc";
        prompt.Suggestions.ShouldBe(["Local"]);
        prompt.Text = " local ";
        prompt.Accept();
        var restore = (await asking).ShouldNotBeNull();
        (restore.Source.Id, restore.FilePath).ShouldBe((source.Id, file));
        h.ViewModel.Factory.ActiveDocument.ShouldBe(restore);

        asking = h.ViewModel.ImportDumpAsync(file, null);
        prompt.Text = "nowhere";
        prompt.Accept();
        (await asking).ShouldBeNull();
        h.Services.Notifications.History.ShouldContain(n => n.Message == T("Restore.NoDataSource").Replace("{0}", "nowhere", StringComparison.Ordinal));
        await Should.ThrowAsync<ArgumentNullException>(() => h.ViewModel.ImportDumpAsync(null!, source));

        // The explorer's selected data source is used without asking; the Files tool runs .sql files only.
        var explorer = h.ViewModel.Factory.Explorer;
        explorer.Selected = explorer.Roots.OfType<DataSourceNode>().Single();
        var files = h.ViewModel.Factory.Files;
        files.Selected = null;
        files.ImportDump();
        files.Selected = new FileNode(files, Path.Combine(h.Root, "notes.txt"), false, h.Root);
        files.IsSqlFileSelected.ShouldBeFalse();
        files.ImportDump();
        files.Selected = new FileNode(files, h.Root, true, h.Root);
        files.IsSqlFileSelected.ShouldBeFalse();
        restore.FilePath = "other.sql";
        files.Selected = new FileNode(files, file, false, h.Root);
        files.IsSqlFileSelected.ShouldBeTrue();
        files.ImportDump();
        await Until(() => restore.FilePath == file, "the open restore tab to take the file");
        prompt.IsOpen.ShouldBeFalse();
        h.ViewModel.Factory.ActiveDocument.ShouldBe(restore);
        var unwired = new FilesToolViewModel(h.Services) { Selected = new FileNode(files, file, false, h.Root) };
        unwired.ImportDump();
    }

    /// <summary>PostgreSQL's dialect under another id, with no backup tools, designer or debugger.</summary>
    private sealed class PlainDriver : IDriver
    {
        public DriverInfo Info { get; } = PostgresDriver.Instance.Info with { Id = "plain", Name = "Plain" };

        public Sdk.Dialects.SqlDialect Dialect => PostgresDriver.Instance.Dialect;

        public ConnectionSettings ParseUrl(string url) => throw new NotSupportedException();

        public string BuildUrl(ConnectionSettings settings) => "plain://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>A debugger whose session pauses in a two-frame stack and records what it is asked.</summary>
    private sealed class FakeDebugger : IRoutineDebugger, IRoutineCaller, IDebugSession
    {
        private static readonly DebugState Paused = new()
        {
            Stack = [new DebugFrame(0, "f()", "9", 1, string.Empty), new DebugFrame(1, "g(n integer)", "8", 2, "n=1")],
            Variables = [new DebugVariable("v", false, "integer", null, 1)],
            Source = "BEGIN\nEND",
        };

        public List<string> Calls { get; } = [];

        public DebugState State => Paused;

        public bool CanDebug(DbObject routine) => true;

        public IRoutineCaller Caller => this;

        public IReadOnlyList<RoutineParameter> Parameters(DbObject routine) =>
            [new("n", "integer"), new(string.Empty, "text"), new("total", "integer", ParameterMode.Out), new("d", "integer", Default: "1")];

        public string CallSql(DbObject routine, IReadOnlyList<RoutineArgument> arguments) =>
            string.Join(',', arguments.Select(a => a.UseDefault ? "DEFAULT" : a.Value ?? "NULL"));

        public Task<IDebugSession> StartAsync(ConnectionSettings settings, DbObject routine, IReadOnlyList<RoutineArgument> arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult<IDebugSession>(this);

        private Task<DebugState> Record(string call)
        {
            Calls.Add(call);
            return Task.FromResult(Paused);
        }

        public Task<DebugState> StepIntoAsync(CancellationToken cancellationToken = default) => Record("into");

        public Task<DebugState> StepOverAsync(CancellationToken cancellationToken = default) => Record("over");

        public Task<DebugState> StepOutAsync(CancellationToken cancellationToken = default) => Record("out");

        public Task<DebugState> ContinueAsync(CancellationToken cancellationToken = default) => Record("continue");

        public Task<DebugState> SelectFrameAsync(int level, CancellationToken cancellationToken = default) => Record($"frame {level}");

        public Task<bool> SetBreakpointAsync(string routineId, int line, CancellationToken cancellationToken = default)
        {
            Calls.Add($"break {routineId}:{line}");
            return Task.FromResult(true);
        }

        public Task<bool> ClearBreakpointAsync(string routineId, int line, CancellationToken cancellationToken = default)
        {
            Calls.Add($"clear {routineId}:{line}");
            return Task.FromResult(true);
        }

        public Task<DebugState> SetVariableAsync(string name, string value, CancellationToken cancellationToken = default) => Record($"set {name}");

        public Task<DebugState> StopAsync(CancellationToken cancellationToken = default) => Record("stop");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
