using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Core.Platform;
using Dude.Sdk.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Edge cases of the MySQL clients, inspectors, comparisons, maintenance and shapefile tabs that the end-to-end tests
/// on a server do not reach: nobody listening, damaged files, other operating systems.
/// </summary>
public class MySqlToolsUnitTests
{
    private static string Scratch(string name) =>
        Path.Combine(Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "unit", Guid.NewGuid().ToString("N"))).FullName, name);

    private static DataSource MySql(string name = "M") => new() { Name = name, DriverId = "mysql" };

    private sealed class WindowsPlatform : IPlatform
    {
        public OsFamily Os => OsFamily.Windows;

        public string AppDirectory => AppContext.BaseDirectory;

        public string HomeDirectory => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        public string? GetEnvironmentVariable(string name) => null;

        public bool FileExists(string path) => File.Exists(path);
    }

    [AvaloniaFact]
    [Feature("UIUX-0079", "EXTN-0057")]
    public void The_mysql_client_and_mysql_shell_get_their_own_options_programs_and_terminal()
    {
        using var h = new Harness();
        Core.Settings.DatabaseToolSettings tools() => h.Services.Settings.Current.DatabaseTools; // saving replaces the settings read
        var psql = new CliConsoleViewModel(h.Services, new DataSource { Name = "P" });
        psql.Title.ShouldBe("psql: P");
        (psql.ProgramLabel, psql.OutputLabel).ShouldBe((T("Cli.Program"), T("Cli.Output")));
        psql.ProgramPath = "/opt/psql";
        (psql.ProgramPath, h.Services.Settings.Current.Explorer.PsqlPath).ShouldBe(("/opt/psql", "/opt/psql"));

        var source = MySql() with { Transport = Transport.Socket, SocketPath = "/run/mysqld.sock", User = "me", Database = "shop" };
        var client = new CliConsoleViewModel(h.Services, source, program: CliProgram.MySql);
        client.ProgramLabel.ShouldBe(Loc.Instance.Format("Cli.ClientProgram", "mysql"));
        client.OutputLabel.ShouldBe(Loc.Instance.Format("Cli.ClientOutput", "mysql"));
        tools().MySqlClient = "  ";
        client.ProgramPath.ShouldBe(tools().MySqlProgram("mysql"), "nothing set: the one in the tools folder (or on the PATH)");
        client.ProgramPath = "/opt/mysql";
        (client.ProgramPath, tools().MySqlClient).ShouldBe(("/opt/mysql", "/opt/mysql"));
        var info = client.StartInfo();
        info.ArgumentList.ShouldBe(["--table", "--unbuffered", "--socket=/run/mysqld.sock", "--user=me", "--database=shop"]);
        info.Environment.ContainsKey("MYSQL_PWD").ShouldBeFalse("no password known");
        h.Services.SessionSecrets.Set(source.SecretKey, "pw");
        client.StartInfo().Environment["MYSQL_PWD"].ShouldBe("pw");

        var shell = new CliConsoleViewModel(h.Services, MySql() with { Transport = Transport.Socket, SocketPath = string.Empty, Port = 3307 }, program: CliProgram.MySqlShell);
        tools().MySqlShell = string.Empty;
        shell.ProgramPath.ShouldBe(tools().MySqlProgram("mysqlsh"));
        shell.ProgramPath = "/opt/mysqlsh";
        tools().MySqlShell.ShouldBe("/opt/mysqlsh");
        shell.ProgramPath.ShouldBe("/opt/mysqlsh");
        shell.StartInfo().ArgumentList.ShouldBe(["--sql", "--passwords-from-stdin", "--interactive", "--host=localhost", "--port=3307"], "a socket without a path: the host");
        new CliConsoleViewModel(h.Services, MySql() with { Transport = Transport.Socket, SocketPath = null }, program: CliProgram.MySql).StartInfo()
            .ArgumentList.ShouldContain("--host=localhost");
        foreach (var (mode, option) in new[] { (TlsMode.Disable, "--ssl-mode=DISABLED"), (TlsMode.Require, "--ssl-mode=REQUIRED") })
        {
            var tls = new CliConsoleViewModel(h.Services, MySql() with { Tls = new TlsSettings { Mode = mode }, Database = "d" }, program: CliProgram.MySqlShell).StartInfo();
            tls.ArgumentList.ShouldContain(option);
            tls.ArgumentList.ShouldContain("--schema=d");
            tls.Environment.ContainsKey("MYSQL_PWD").ShouldBeFalse("MySQL Shell reads it from its input");
        }

        new CliConsoleViewModel(h.Services, MySql() with { Tls = new TlsSettings { Mode = TlsMode.VerifyFull } }, program: CliProgram.MySqlShell).StartInfo()
            .ArgumentList.ShouldNotContain(a => a.StartsWith("--ssl-mode", StringComparison.Ordinal));

        // The system's terminal: the desktop's terminal here, a console window on Windows; it may fail to start.
        var linux = client.TerminalStartInfo();
        linux.FileName.ShouldBe("x-terminal-emulator");
        linux.ArgumentList.ShouldBe(["-e", "/opt/mysql", "--table", "--unbuffered", "--socket=/run/mysqld.sock", "--user=me", "--database=shop"]);
        linux.Environment["MYSQL_PWD"].ShouldBe("pw");
        var started = new List<ProcessStartInfo>();
        client.StartExternal = i => { started.Add(i); return started.Count == 1; };
        client.OpenInTerminal();
        client.OpenInTerminal();
        client.Output.ShouldBe(Loc.Instance.Format("Cli.TerminalOpened", "x-terminal-emulator") + "\n" + Loc.Instance.Format("Cli.TerminalFailed", "x-terminal-emulator") + "\n");

        using var windows = new AppServices(h.Services.Paths, new WindowsPlatform(), "0.1.0-test");
        windows.Settings.Current.DatabaseTools.MySqlShell = "mysqlsh.exe";
        var onWindows = new CliConsoleViewModel(windows, MySql(), program: CliProgram.MySqlShell).TerminalStartInfo();
        onWindows.FileName.ShouldBe("cmd.exe");
        onWindows.ArgumentList.ShouldBe(["/c", "start", "DUDE mysqlsh", "cmd", "/k", "mysqlsh.exe", "--sql", "--host=localhost", "--port=3306"]);
    }

    [AvaloniaFact]
    [Feature("UIUX-0079")]
    public async Task Mysql_shell_gets_the_password_or_an_empty_line_as_its_first_input()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "the stand-in program is a shell script");
        using var h = new Harness();
        var echo = Scratch("first-line.sh");
        await File.WriteAllTextAsync(echo, "#!/bin/sh\nread line\necho \"got:$line\"\n", TestContext.Current.CancellationToken);
#pragma warning disable CA1416 // skipped on Windows above
        File.SetUnixFileMode(echo, UnixFileMode.UserRead | UnixFileMode.UserExecute);
#pragma warning restore CA1416
        h.Services.Settings.Current.DatabaseTools.MySqlShell = echo;
        var source = MySql();
        foreach (var expected in new[] { "got:", "got:secret" })
        {
            using var shell = new CliConsoleViewModel(h.Services, source, program: CliProgram.MySqlShell);
            shell.Start();
            await Until(() => shell.Output.Contains(expected + "\n", StringComparison.Ordinal) && shell.IsStopped, "the first line " + expected);
            h.Services.SessionSecrets.Set(source.SecretKey, "secret");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0164", "EXPL-0165", "AUTO-0014", "EXPL-0169", "CMPR-0065")]
    public void Inspectors_reopen_from_their_ids_and_work_without_listeners()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(MySql("Shop"));
        MySqlInspectorViewModel.TargetOf($"{MySqlInspectorViewModel.KindName}:{source.Id:N}:shop/items").ShouldBe(("shop", "items"));
        MySqlInspectorViewModel.TargetOf($"{MySqlInspectorViewModel.KindName}:{source.Id:N}:shop/").ShouldBe(("shop", null));
        MySqlInspectorViewModel.TargetOf($"{MySqlInspectorViewModel.KindName}:{source.Id:N}:/items").ShouldBeNull();
        MySqlInspectorViewModel.TargetOf($"{MySqlInspectorViewModel.KindName}:{source.Id:N}").ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => MySqlInspectorViewModel.TargetOf(null!));

        var creators = h.ViewModel.Creators;
        var reopened = creators[MySqlInspectorViewModel.KindName](MySqlInspectorViewModel.IdOf(source, "shop", "items")).ShouldBeOfType<MySqlInspectorViewModel>();
        (reopened.Schema, reopened.TableName).ShouldBe(("shop", "items"));
        creators[MySqlInspectorViewModel.KindName]($"{MySqlInspectorViewModel.KindName}:{source.Id:N}:nothing").ShouldBeNull();
        creators[MySqlInspectorViewModel.KindName]($"{MySqlInspectorViewModel.KindName}:{Guid.NewGuid():N}:shop/").ShouldBeNull();
        creators[MySqlMaintenanceViewModel.KindName]($"{MySqlMaintenanceViewModel.KindName}:{source.Id:N}").ShouldBeOfType<MySqlMaintenanceViewModel>();
        creators[MySqlMaintenanceViewModel.KindName]($"{MySqlMaintenanceViewModel.KindName}:{Guid.NewGuid():N}").ShouldBeNull();
        creators[ShapefileImportViewModel.KindName]("any").ShouldBeNull();
        creators[SchemaCompareViewModel.KindName]("any").ShouldBeNull();

        // The index designer and the table inspector are asked for; nobody listens.
        var schemaNode = new DbObject(ObjectKind.Schema, "shop");
        schemaNode.Add(new DbObject(ObjectKind.Table, "items"));
        var table = new MySqlInspectorViewModel(h.Services, source, "shop", "items") { FindTable = (s, t) => schemaNode.Children.Single(c => c.Name == t) };
        table.CreateIndex();
        table.StatusIsError.ShouldBeFalse();
        var schema = new MySqlInspectorViewModel(h.Services, source, "shop", null);
        var asked = new List<string>();
        schema.InspectTable(); // no page
        schema.Status.ShouldBe(T("Inspector.ChooseTable"));
        schema.SelectedTab = new InspectorTab("Info", TextTable.Empty);
        schema.SelectedRows.Add(["items"]);
        schema.InspectTable();
        schema.SelectedTab = new InspectorTab("Tables", TextTable.Empty);
        schema.InspectTable(); // no row
        schema.SelectedRows.Add([]);
        schema.InspectTable(); // a row without cells
        schema.SelectedRows.Clear();
        schema.SelectedRows.Add(["items"]);
        schema.InspectTable(); // nobody listens
        schema.TableRequested += (_, t) => asked.Add(t);
        schema.InspectTable();
        asked.ShouldBe(["items"]);
    }

    [AvaloniaFact]
    [Feature("EXPL-0168", "AUTO-0014")]
    public void Damaged_files_of_open_nodes_and_turned_off_triggers_are_forgotten()
    {
        var expanded = Scratch("explorer-expanded.json");
        File.WriteAllText(expanded, "{ not json");
        var source = Guid.NewGuid();
        new ExpandedNodesStore(expanded).Paths(source).ShouldBeEmpty();
        File.WriteAllText(expanded, "null");
        new ExpandedNodesStore(expanded).Paths(source).ShouldBeEmpty();

        var triggers = Scratch("disabled-triggers.json");
        File.WriteAllText(triggers, "[1, 2");
        var store = new DisabledTriggerStore(triggers);
        store.Names(source, "shop").ShouldBeEmpty();
        File.WriteAllText(triggers, "null");
        new DisabledTriggerStore(triggers).Get(source, "shop", "t").ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("AUTO-0014")]
    public void A_saved_maintenance_task_deleted_elsewhere_is_not_deleted_twice()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(MySql("Shop"));
        var maintenance = new MySqlMaintenanceViewModel(h.Services, source, "shop");
        maintenance.DeleteTask(); // nothing chosen
        maintenance.SelectedTask = new Core.Tasks.SavedTask { Kind = MySqlMaintenanceViewModel.TaskKind, Name = "gone", DataSourceId = source.Id };
        maintenance.DeleteTask();
        maintenance.SelectedTask.ShouldNotBeNull("nothing was deleted");
    }

    [AvaloniaFact]
    [Feature("CMPR-0060", "CMPR-0063", "CMPR-0064", "CMPR-0065")]
    public void Comparisons_without_a_clipboard_or_console_and_sides_without_a_known_source()
    {
        using var h = new Harness();
        Should.Throw<ArgumentException>(() => new SchemaCompareViewModel(h.Services, new DataSource { Name = "P" }, "public"));
        var unsaved = MySql("Unsaved");
        var compare = new SchemaCompareViewModel(h.Services, unsaved, "shop");
        compare.Left.Source.ShouldBeNull("no MySQL data source is saved");
        var saved = h.Services.DataSources.Save(MySql("Saved"));
        new SchemaSide("Source", [saved], null, "s").Source.ShouldBe(saved, "the first one when none is given");
        compare.Left.Kind = compare.Left.Kinds[1];
        compare.Left.File = Path.Combine("folder", "shop.sql");
        compare.Left.Describe("shop").ShouldBe("shop.sql: shop");
        compare.Right.Describe("x").ShouldBe(": x");
        compare.CopyReport();
        compare.CopyScript();
        compare.OpenScript();
        compare.Status.ShouldBe(T("SchemaCompare.TargetNotLive"), "a live target that is not saved cannot be opened");
        var known = new SchemaCompareViewModel(h.Services, saved, "shop");
        known.OpenScript(); // nobody opens consoles
        known.StatusIsError.ShouldBeFalse();

        var data = new CompareDataViewModel(h.Services, saved, new TableRef("shop", "a"), new TableRef("shop", "b"));
        data.DeleteExtra = true; // nothing compared: no script
        data.SyncScript.ShouldBeEmpty();
        data.CopySyncScript();
        data.OpenSyncScript();
    }

    [AvaloniaFact]
    [Feature("EXPL-0156", "EXPL-0159", "EXPL-0168", "EXPL-0169", "CMPR-0065", "UIUX-0079")]
    public void Explorer_commands_nobody_listens_to_and_tabs_shown_without_a_document()
    {
        using var h = new Harness();
        h.Services.DataSources.Save(MySql("quiet"));
        var explorer = new ExplorerToolViewModel(h.Services);
        var node = explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().Single();
        explorer.Selected = node;
        explorer.OpenMySqlCli("shell");
        explorer.InsertSelectedName().ShouldBeFalse("a data source has no name to insert");
        var schema = new ObjectNode(node, null, new DbObject(ObjectKind.Schema, "shop"));
        node.Children.Add(schema);
        explorer.Selected = schema;
        explorer.InsertSelectedName().ShouldBeFalse("a schema is not inserted");
        var table = new ObjectNode(node, null, schema.Model.Add(new DbObject(ObjectKind.Table, "items")));
        schema.Children.Add(table);
        explorer.Selected = table;
        explorer.InsertSelectedName().ShouldBeTrue("nobody listens, but the name is there");
        explorer.Selected = schema;
        explorer.CompareSchemas();
        explorer.ImportShapefile();
        node.MarkDisconnected();
        node.IsConnected.ShouldBeFalse();

        foreach (var view in new Control[] { new ShapefileImportView(), new MySqlInspectorView() })
        {
            var window = new Window { Content = view };
            window.Show();
            window.Close();
        }
    }
}
