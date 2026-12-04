using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Cli;
using Dude.Core.Connections;
using Dude.Core.Tasks;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Backup;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;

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
}
