using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Drivers.MySql;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Servers;
using static Dude.App.Tests.ExplorerUserExtensions;
using GeneratedStatement = Dude.App.ViewModels.GeneratedStatement;

namespace Dude.App.Tests;

/// <summary>
/// Both sides of the view models' small decisions in one place: a listener set or not, a value given or blank, every
/// choice of a switch. The user-level tests reach one side of each from different screens.
/// </summary>
public class ViewModelEdgeTests
{
    private static DataSource Unreachable(Harness h, string name = "Edge", string driver = "postgresql") =>
        h.Services.DataSources.Save(new DataSource { Name = name, DriverId = driver, Host = "127.0.0.1", Port = 1, Database = "db", User = "u", PasswordSource = PasswordSource.None });

    [AvaloniaFact]
    public void Tool_windows_follow_a_console_or_show_nothing_and_call_the_window_when_it_listens()
    {
        using var h = new Harness();
        var source = Unreachable(h);

        // Database output: nothing followed, then a console.
        var output = new DatabaseOutputToolViewModel();
        output.Messages.ShouldBeEmpty();
        output.Log.ShouldBeEmpty();
        output.Results.ShouldBeEmpty();
        output.Clear();
        var console = new QueryConsoleViewModel(h.Services, source);
        output.Follow(console);
        output.Messages.ShouldBeSameAs(console.ServerOutput);
        output.Log.ShouldBeSameAs(console.Log);
        output.Results.ShouldBeSameAs(console.Results);
        output.Clear();
        output.Messages.ShouldBeEmpty();

        // TODO list: no tabs to read, then a tab with a TODO comment.
        var todo = new TodoToolViewModel(h.Services);
        todo.Refresh();
        todo.Rows.ShouldBeEmpty();
        todo.Tabs = () => [(console, "Console", "-- TODO: index the table\nSELECT 1;")];
        todo.Refresh();
        todo.Rows.ShouldHaveSingleItem();

        // History: the window opens consoles and the audit log when it listens.
        h.Services.History.Add(new Core.History.HistoryEntry { DataSourceId = source.Id, Sql = "SELECT 42", Status = Core.History.RunStatus.Succeeded });
        var history = new HistoryToolViewModel(h.Services);
        history.Refresh();
        history.Selected = history.Entries.First(e => e.Entry.Sql == "SELECT 42");
        history.OpenInConsole();
        var opened = new List<(string Sql, bool Run)>();
        history.OpenConsole = (_, sql, run) => opened.Add((sql, run));
        history.Rerun();
        opened.ShouldBe([("SELECT 42", true)]);
        history.OpenAudit();
        var audits = 0;
        history.ShowAudit = () => audits++;
        history.OpenAudit();
        audits.ShouldBe(1);
    }

    [AvaloniaFact]
    [Feature("EXEC-0004", "EXEC-0094")]
    public void History_filters_by_text_source_and_console_and_keeps_its_source_while_the_list_changes()
    {
        using var h = new Harness();
        var first = Unreachable(h, "First");
        var second = Unreachable(h, "Second");
        var console = new QueryConsoleViewModel(h.Services, first);
        h.Services.History.Add(new Core.History.HistoryEntry { DataSourceId = first.Id, Sql = "SELECT 1", Status = Core.History.RunStatus.Succeeded, Origin = console.HistoryOrigin });
        h.Services.History.Add(new Core.History.HistoryEntry { DataSourceId = second.Id, Sql = "SELECT 2", Status = Core.History.RunStatus.Succeeded });
        var history = new HistoryToolViewModel(h.Services);
        history.Source.ShouldBe(history.Sources[0]);
        history.Entries.Count.ShouldBe(2);

        // A data source chosen stays chosen when the list changes; once deleted, all sources are listed.
        history.Source = history.Sources.Single(s => s.Value == second.Id);
        history.Entries.ShouldHaveSingleItem().Entry.Sql.ShouldBe("SELECT 2");
        Unreachable(h, "Third");
        Harness.Pump();
        history.Source!.Value.ShouldBe(second.Id);
        h.Services.DataSources.Remove(second.Id);
        Harness.Pump();
        history.Source.ShouldBe(history.Sources[0]);
        history.Source = null;
        history.Entries.Count.ShouldBe(2);

        // Text, then this console only: without a console nothing is its own.
        history.SearchText = " 1 ";
        history.Entries.ShouldHaveSingleItem().Entry.Sql.ShouldBe("SELECT 1");
        history.SearchText = string.Empty;
        history.ThisConsoleOnly = true;
        history.Entries.ShouldBeEmpty();
        history.ActiveConsole = () => console;
        history.Refresh();
        history.Entries.ShouldHaveSingleItem().Entry.Sql.ShouldBe("SELECT 1");
    }

    [AvaloniaFact]
    public void Documents_hand_their_text_to_the_window_only_when_it_listens()
    {
        using var h = new Harness();
        var source = Unreachable(h);

        var definition = new DefinitionDocumentViewModel(h.Services, source, "t", "CREATE TABLE t ();");
        definition.Copy();
        definition.OpenInConsole();
        var sent = new List<string>();
        definition.CopyRequested += (_, text) => sent.Add("copy:" + text);
        definition.ConsoleRequested += (_, text) => sent.Add("console:" + text);
        definition.Copy();
        definition.OpenInConsole();
        sent.ShouldBe(["copy:CREATE TABLE t ();", "console:CREATE TABLE t ();"]);

        var designer = PostgresDesigner.Instance;
        var design = new DesignDocumentViewModel(h.Services, source, designer, designer.NewForm(PostgresDesigner.Schema, null));
        design.Fields.Single(f => f.Id == "name").Value = "crm";
        design.OpenInConsole();
        design.ConsoleRequested += (_, text) => sent.Add("design:" + text);
        design.OpenInConsole();
        sent[^1].ShouldStartWith("design:CREATE SCHEMA");

        var compare = new CompareDataViewModel(h.Services, source, new TableRef(null, "a"), new TableRef(null, "b"));
        compare.CopySyncScript();
        compare.OpenSyncScript();
        compare.Copy = text => sent.Add("sync-copy:" + text);
        compare.OpenConsole = (_, text) => sent.Add("sync-open:" + text);
        compare.CopySyncScript();
        compare.OpenSyncScript();
        sent[^2..].ShouldBe(["sync-copy:", "sync-open:"]);

        var schemas = new SchemaCompareViewModel(h.Services, Unreachable(h, "Edge", "mysql"), "public");
        schemas.CopyReport();
        schemas.CopyScript();
        schemas.OpenScript();
        schemas.Copy = text => sent.Add("schema-copy:" + text);
        schemas.OpenConsole = (target, text) => sent.Add("schema-open:" + target.Database);
        schemas.CopyReport();
        schemas.CopyScript();
        schemas.Right.Schema = " other ";
        schemas.OpenScript();
        sent[^3..].ShouldBe(["schema-copy:", "schema-copy:", "schema-open:other"]);
        schemas.Left.Describe("public").ShouldBe("Edge: public");
        schemas.Left.Source = null;
        schemas.Left.Describe("public").ShouldBe(": public");
        schemas.Left.Kind = schemas.Left.Kinds[1];
        schemas.Left.File = Path.Combine(h.Root, "model.sql");
        schemas.Left.Describe("public").ShouldBe("model.sql: public");

        var explorer = new ExplorerToolViewModel(h.Services);
        explorer.RunInDocker();
        ToolRequest? request = null;
        explorer.ToolRequested += (_, r) => request = r;
        explorer.RunInDocker();
        request.ShouldNotBeNull();
    }

    [AvaloniaFact]
    public void Designers_and_models_complete_SQL_with_and_without_metadata_and_templates()
    {
        using var h = new Harness();
        var source = Unreachable(h, "Shop", "mysql");

        var model = new ModelDocumentViewModel(h.Services, Path.Combine(h.Root, "m" + Dude.Tools.Modeling.ModelFile.Extension));
        model.CompleteSql("SELECT ", 7).ShouldNotBeNull();
        model.Change("drop schemas", () => model.Model.Schemas.Clear());
        model.CompleteSql("SELECT ", 7).ShouldNotBeNull();
        new ForwardEngineerViewModel(model, toServer: true).Title.ShouldBe(T("Model.ForwardToServer"));
        new ForwardEngineerViewModel(model, toServer: false).Title.ShouldBe(T("Model.ForwardToScript"));

        var table = new TableDesignDocumentViewModel(h.Services, source, "shop", null);
        table.CompleteSql("SELECT ", 7).ShouldNotBeNull();
        var database = new DbObject(ObjectKind.Database, "shop");
        table.Metadata = () => (database, null);
        table.CompleteSql("SELECT ", 7).ShouldNotBeNull();
        table.Metadata = () => (database, new ServerProfile { Product = "MySQL", Version = new Version(8, 4) });
        table.CompleteSql("SELECT ", 7).ShouldNotBeNull();

        table.Template = null;
        table.Template = "no such template";
        table.Template = "audit";
        table.Script = "CREATE TABLE t (id int);";
        table.OpenInConsole();
        string? script = null;
        table.ConsoleRequested += (_, text) => script = text;
        table.OpenInConsole();
        script.ShouldBe("CREATE TABLE t (id int);");
    }

    [Fact]
    public void Routine_bodies_ids_drops_and_generated_statements_cover_every_kind()
    {
        DebuggerDocumentViewModel.BodyOf(null).ShouldBeEmpty();
        DebuggerDocumentViewModel.BodyOf("CREATE FUNCTION f() RETURNS int LANGUAGE sql RETURN 1").ShouldStartWith("CREATE FUNCTION");
        DebuggerDocumentViewModel.BodyOf("CREATE FUNCTION f() RETURNS int AS $body$ BEGIN RETURN 1; END $body$ LANGUAGE plpgsql").ShouldBe(" BEGIN RETURN 1; END ");
        DebuggerDocumentViewModel.RoutineIdOf("debugger:source:unique:42").ShouldBe("42");
        DebuggerDocumentViewModel.RoutineIdOf("debugger:short").ShouldBeNull();

        var pg = PostgresDialect.Instance;
        var my = MySqlDialect.Instance;
        var schema = new DbObject(ObjectKind.Schema, "s");
        var table = schema.Add(new DbObject(ObjectKind.Table, "t"));
        var column = table.Add(new DbObject(ObjectKind.Column, "c"));
        var publication = new DbObject(ObjectKind.Publication, "p");
        ObjectSql.CanDrop(table, pg).ShouldBeTrue();
        ObjectSql.CanDrop(column, pg).ShouldBeFalse();
        ObjectSql.CanDrop(publication, pg).ShouldBeFalse();
        ObjectSql.CanDrop(table, my).ShouldBeTrue();
        ObjectSql.CanDrop(column, my).ShouldBeFalse();
        ObjectSql.CanDrop(publication, my).ShouldBeFalse();
        var routine = new DbObject(ObjectKind.Function, "lonely");
        ObjectSql.Call(routine, "1", pg).ShouldBe("SELECT * FROM lonely(1);");

        foreach (var kind in Enum.GetValues<GeneratedStatement>().Where(k => k is not (GeneratedStatement.Ddl or GeneratedStatement.Alter or GeneratedStatement.DropAndCreate)))
        {
            SqlGenerator.Statement(kind, table, pg).ShouldNotBeNull();
        }

        Should.Throw<ArgumentOutOfRangeException>(() => SqlGenerator.Statement(GeneratedStatement.Ddl, table, pg));
        // ALTER and DROP and CREATE are made of the server's DDL too (SQL Server), so they are not written here either.
        Should.Throw<ArgumentOutOfRangeException>(() => SqlGenerator.Statement(GeneratedStatement.Alter, table, pg));
        Should.Throw<ArgumentOutOfRangeException>(() => SqlGenerator.Statement(GeneratedStatement.DropAndCreate, table, pg));
    }

    [AvaloniaFact]
    public async Task Data_source_forms_store_secrets_watermarks_and_certificates_as_chosen()
    {
        using var h = new Harness();
        var source = Unreachable(h, "Secrets");
        var editor = new DataSourceEditorViewModel(h.Services, source);
        editor.UseCertificates(); // nothing generated yet
        var folder = Directory.CreateDirectory(Path.Combine(h.Root, "certs")).FullName;
        editor.Certificates = new Dude.Tools.Admin.GeneratedCertificates(folder);
        editor.UseCertificates();
        editor.RootCertificate.ShouldStartWith(folder);
        editor.Tls = TlsMode.Prefer;

        editor.PasswordSourceChoice = editor.PasswordSources.First(p => p.Value == PasswordSource.Saved);
        editor.Password = "for-now";
        editor.StorageChoice = editor.StorageOptions.First(o => o.Value == PasswordStorage.UntilRestart);
        editor.WatermarkMode = editor.WatermarkModes.First(m => m.Value == true);
        editor.WatermarkColor = string.Empty;
        editor.Save();
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        h.Services.SessionSecrets.Get(source.SecretKey).ShouldBe("for-now");
        await editor.TestAsync(); // the settings tested keep the password until the restart too
        h.Services.DataSources.Find(source.Id).ShouldNotBeNull().Watermark.ShouldNotBeNull().Color.ShouldBeNull();

        editor.Password = "kept";
        editor.StorageChoice = editor.StorageOptions.First(o => o.Value == PasswordStorage.Forever);
        editor.WatermarkColor = "#aabbcc";
        editor.WatermarkText = "PRODUCTION";
        editor.WatermarkSize = "20";
        editor.Save();
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        await editor.TestAsync();
        h.Services.Secrets.Get(source.SecretKey).ShouldBe("kept");
        h.Services.DataSources.Find(source.Id).ShouldNotBeNull().Watermark.ShouldNotBeNull().Color.ShouldBe("#AABBCC");
    }

    [AvaloniaFact]
    public void Psql_consoles_ask_for_every_TLS_mode()
    {
        using var h = new Harness();
        var expected = new Dictionary<TlsMode, string>
        {
            [TlsMode.Disable] = "disable",
            [TlsMode.Allow] = "allow",
            [TlsMode.Prefer] = "prefer",
            [TlsMode.Require] = "require",
            [TlsMode.VerifyCa] = "verify-ca",
            [TlsMode.VerifyFull] = "verify-full",
        };
        foreach (var (mode, text) in expected)
        {
            var source = h.Services.DataSources.Save(new DataSource { Name = "Tls " + mode, Host = "127.0.0.1", Port = 1, Database = "db", Tls = new TlsSettings { Mode = mode } });
            using var cli = new CliConsoleViewModel(h.Services, source);
            cli.StartInfo().Environment["PGSSLMODE"].ShouldBe(text);
        }

        // A mode this version does not know (a newer settings file) asks for the default.
        var future = h.Services.DataSources.Save(new DataSource { Name = "Tls future", Host = "127.0.0.1", Port = 1, Database = "db", Tls = new TlsSettings { Mode = (TlsMode)99 } });
        using var later = new CliConsoleViewModel(h.Services, future);
        later.StartInfo().Environment["PGSSLMODE"].ShouldBe("prefer");
    }

    [AvaloniaFact]
    public void Restored_tabs_take_what_they_understand_and_lists_tell_the_window()
    {
        using var h = new Harness();
        var source = Unreachable(h, "Restore");

        var grants = new PrivilegesViewModel(h.Services, source, "TABLE", []);
        grants.RestoreState(new Dictionary<string, string> { ["kind"] = "TABLE", ["path"] = string.Empty });
        grants.Title.ShouldBe(string.Format(T("Grants.Title"), string.Empty));
        grants.RestoreState(new Dictionary<string, string> { ["kind"] = "TABLE", ["path"] = "public\u001forders" });
        grants.Title.ShouldBe(string.Format(T("Grants.Title"), "orders"));

        var sessions = new SessionsDocumentViewModel(h.Services, source);
        var interval = sessions.Interval;
        sessions.RestoreState(new Dictionary<string, string>());
        sessions.RestoreState(new Dictionary<string, string> { ["interval"] = "12345" });
        sessions.Interval.ShouldBe(interval);
        var other = MonitorDocument.Intervals.First(i => i != interval);
        sessions.RestoreState(new Dictionary<string, string> { ["interval"] = other.Seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        sessions.Interval.ShouldBe(other);

        var target = new SqlFileTarget();
        target.Restore(new Dictionary<string, string>());
        target.Restore(new Dictionary<string, string> { ["dataSource"] = "not a guid" });
        target.Restore(new Dictionary<string, string> { ["dataSource"] = source.Id.ToString("N") });

        var runs = new RunConfigurationsViewModel(h.Services);
        runs.Add();
        var changed = 0;
        runs.Changed = () => changed++;
        runs.Add();
        changed.ShouldBe(1);

        var settings = new SettingsDocumentViewModel(h.Services, new MainWindowViewModel(h.Services));
        settings.SaveStartupTabs(); // no window manager
        new SettingsDocumentViewModel(h.Services, h.ViewModel).SaveStartupTabs();

        var welcome = new WelcomeDocumentViewModel(h.Services);
        var tile = new ConnectionTile(source, source.Name, string.Empty, "PostgreSQL");
        welcome.OpenTileCommand.Execute(tile);
        DataSource? connected = null;
        welcome.OpenConnection = s => connected = s;
        welcome.OpenTileCommand.Execute(tile);
        connected.ShouldBe(source);
    }
    [AvaloniaFact]
    public async Task Files_open_icons_folders_scopes_and_finds_take_every_kind_of_node()
    {
        using var h = new Harness();
        var files = h.ViewModel.Factory.Files;
        var root = Directory.CreateDirectory(Path.Combine(h.Root, "edge-files")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "pictures.png")).FullName; // a folder named like an image
        var sql = Path.Combine(root, "q.sql");
        File.WriteAllText(sql, "select 1;\n");
        var png = Path.Combine(root, "p.png");
        File.WriteAllBytes(png, [0x89, 0x50, 0x4E, 0x47]);
        var text = Path.Combine(root, "notes.txt");
        File.WriteAllText(text, "notes");

        // Icons of every root kind and of folders, pictures, SQL and other files.
        var source = Unreachable(h, "Queries");
        foreach (var kind in Enum.GetValues<FileRootKind>())
        {
            new FileNode(files, root, true, root, kind).Icon.ShouldNotBeNullOrEmpty();
        }

        new FileNode(files, root, true, root, FileRootKind.DataSourceQueries, source: source).Icon.ShouldNotBeNullOrEmpty();
        new FileNode(files, root, true, root, FileRootKind.DataSourceQueries).Icon.ShouldBe("Database");
        var folderNode = new FileNode(files, folder, true, root);
        folderNode.IsImage.ShouldBeFalse();
        folderNode.Icon.ShouldBe("Folder");
        new FileNode(files, png, false, root).Icon.ShouldBe("Camera");
        new FileNode(files, sql, false, root).Icon.ShouldBe("FileCode");
        new FileNode(files, text, false, root).Icon.ShouldBe("File");

        // New files go into the selected folder, or the folder of the selected file (not bookmarks or query files).
        files.AskText = null;
        var bookmarks = new FileNode(files, root, true, root, FileRootKind.Bookmarks);
        var queries = new FileNode(files, root, true, root, FileRootKind.QueryFiles);
        var plain = new FileNode(files, root, true, root);
        var inBookmarks = new FileNode(files, sql, false, root);
        bookmarks.Children.Add(inBookmarks);
        var inPlain = new FileNode(files, text, false, root);
        plain.Children.Add(inPlain);
        foreach (var node in new FileNode?[] { null, bookmarks, queries, plain, inBookmarks, inPlain, new FileNode(files, png, false, root) })
        {
            files.Selected = node;
            await files.NewFile(); // nothing asked: nothing made
        }

        // Opening: files go to the window (pictures in a viewer of their own), folders open and close.
        var opened = new List<object>();
        files.OpenFile(png);
        files.OpenFile(sql);
        files.DocumentRequested += (_, document) => opened.Add(document);
        files.OpenFileRequested += (_, path) => opened.Add(path);
        files.OpenFile(png);
        files.Selected = inPlain;
        files.Open();
        files.Selected = plain;
        var expanded = plain.IsExpanded;
        files.Open();
        plain.IsExpanded.ShouldBe(!expanded);
        opened[0].ShouldBeOfType<ImageDocumentViewModel>();
        opened[1].ShouldBe(text);

        // The options and commands that only the window carries out.
        files.QueryFilesInExplorer = !files.QueryFilesInExplorer;
        files.ManageScopes();
        opened[^1].ShouldBeOfType<FileScopesViewModel>();
        files.NewWindow();
        var windows = 0;
        files.NewWindowRequested += (_, _) => windows++;
        files.QueryFilesOptionChanged += (_, _) => windows += 10;
        files.NewWindow();
        files.QueryFilesInExplorer = !files.QueryFilesInExplorer;
        windows.ShouldBe(11);
        var lone = new FilesToolViewModel(h.Services);
        lone.ManageScopes();
        lone.NewWindow();
        lone.QueryFilesInExplorer = lone.QueryFilesInExplorer;
        lone.OpenFile(png);
        lone.OpenFile(sql);

        // Scopes need a name and a pattern.
        var scopes = new FileScopesViewModel(files) { Name = " ", Pattern = "*.sql" };
        scopes.AddScope();
        scopes.Name = "Mine";
        scopes.Pattern = " ";
        scopes.AddScope();
        scopes.Pattern = "*.sql";
        scopes.AddScope();
        scopes.Scopes.ShouldContain(s => s.Name == "Mine");

        // Find in files: replacing everything found, and saving an edited preview.
        var find = new FindInFilesViewModel(files) { Query = "select", Replacement = "SELECT" };
        await find.ReplaceAllAsync(); // nothing found yet
        find.Results.Add(new FileMatch(sql, 1, "select 1;"));
        find.Results.Add(new FileMatch(sql, 1, "select 1;"));
        await find.ReplaceAllAsync();
        File.ReadAllText(sql).ShouldContain("SELECT 1;");
        find.SavePreview(); // nothing shown
        find.SelectedMatch = new FileMatch(text, 1, "notes");
        find.SavePreview(); // not changed
        find.PreviewText = "edited notes";
        find.SavePreview();
        File.ReadAllText(text).ShouldBe("edited notes");
    }
    [AvaloniaFact]
    public async Task The_routine_dialog_runs_only_with_a_form_and_kept_triggers_survive_odd_files()
    {
        var dialog = new RoutineCallDialogViewModel();
        dialog.Run(); // no form
        var routine = new DbObject(ObjectKind.Schema, "s").Add(new DbObject(ObjectKind.Function, "f"));
        var answer = dialog.AskAsync(new RoutineArgumentsViewModel(PostgresRoutineCaller.Instance, routine));
        dialog.Run();
        (await answer).ShouldBe("SELECT * FROM s.f()");

        using var h = new Harness();
        var file = Path.Combine(h.Root, "triggers.json");
        var source = Guid.NewGuid();
        new DisabledTriggerStore(file).Names(source, "db").ShouldBeEmpty(); // no file
        File.WriteAllText(file, "null");
        new DisabledTriggerStore(file).Names(source, "db").ShouldBeEmpty();
        File.WriteAllText(file, "{ broken");
        new DisabledTriggerStore(file).Names(source, "db").ShouldBeEmpty();
        new DisabledTriggerStore(file).Set(source, "db", "t1", new DisabledTriggerStore.Kept("CREATE TRIGGER t1", "ANSI"));
        new DisabledTriggerStore(file).Names(source, "db").ShouldBe(["t1"]);
    }
}
