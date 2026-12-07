using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Tasks;
using static Dude.App.Tests.BackupUserExtensions;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Backup and restore end to end, as a user drives them from the explorer: pg_dump/pg_restore/psql/pg_dumpall (the
/// test container's own tools behind a local folder, or run inside the container), the built-in dump and restore, the
/// options with their command-line flags, the editable and copyable command, saved tasks, progress, cancel and the log.
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class BackupUiTests(PostgresUi pg)
{
    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private static async Task<BackupToolDocument> Finish(Harness h, BackupToolDocument document, int seconds = 120)
    {
        await Until(() => !document.IsRunning && document.Status.Length > 0 && document.Status != T("Backup.Running"), "the run to finish", seconds);
        return document;
    }

    private static async Task Run(User u, Harness h, BackupToolDocument document)
    {
        u.Click(u.Find<Button>(document.RunLabel));
        await Finish(h, document);
        document.StatusIsError.ShouldBeFalse(document.Status + "\n" + document.Log);
    }

    private async Task<string> Schema()
    {
        var schema = Unique("bk");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.parts (id serial PRIMARY KEY, name text NOT NULL);
            CREATE TABLE {schema}.stock (part_id int REFERENCES {schema}.parts, qty int);
            INSERT INTO {schema}.parts (name) VALUES ('bolt'), ('nut'), ('gear');
            INSERT INTO {schema}.stock VALUES (1, 10), (2, 20);
            """);
        return schema;
    }

    [AvaloniaFact]
    [Feature("BKUP-0010", "BKUP-0020", "BKUP-0007", "BKUP-0017", "BKUP-0008", "BKUP-0018", "BKUP-0023", "BKUP-0012", "BKUP-0022")]
    public async Task A_schema_backs_up_with_pg_dump_and_restores_with_pg_restore_into_another_database()
    {
        var schema = await Schema();
        var target = await NewDatabase(pg, "restored");
        var tools = ToolsFolder(pg);
        var dumps = DumpFolder();
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromMenu(u.TreeRow(schema), T("Explorer.BackUp"));
            var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<BackupDocumentViewModel>();
            u.Find<CheckBox>(schema).IsChecked.ShouldBe(true, "the schema chosen in the explorer comes checked");

            // Where the tools are; the status says it found pg_dump there.
            u.Fill(T("Backup.ToolsFolder"), tools);
            backup.ToolStatus.ShouldBe(T("Backup.ToolFound").Replace("{0}", Path.Combine(tools, "pg_dump"), StringComparison.Ordinal));

            // The file: picked with the file chooser, then typed.
            dialogs.SaveAs.Enqueue(Path.Combine(dumps, "picked.dump"));
            u.Click(T("Backup.Browse"));
            backup.FilePath.ShouldBe(Path.Combine(dumps, "picked.dump"));
            var file = Path.Combine(dumps, "{database}-" + schema + ".dump");
            u.Fill(T("Backup.File"), file);

            // Options become flags on the command line; resting on an option shows its flag.
            u.Pick(T("Backup.Format"), T("Backup.Format.Custom"));
            u.Number(T("Backup.Compression"), 6);
            u.Number(T("Backup.Jobs"), 2);
            u.Fill(T("Backup.Encoding"), "UTF8");
            foreach (var option in new[] { "Backup.Clean", "Backup.IfExists", "Backup.NoOwner", "Backup.NoPrivileges", "Backup.Inserts", "Backup.ColumnInserts", "Backup.CreateDatabase" })
            {
                u.Check(T(option));
            }

            u.Check(T("Backup.CreateDatabase"), false);
            u.Check(T("Backup.Inserts"), false);
            u.Check(T("Backup.ColumnInserts"), false);
            u.Fill(T("Backup.Exclude"), $"{schema}.nothing");
            u.Pick(T("Backup.Content"), T("Backup.Content.Schema"));
            backup.Arguments.ShouldContain("--schema-only");
            u.Pick(T("Backup.Content"), T("Backup.Content.All"));
            (await u.Hover(h, u.Find<CheckBox>(T("Backup.NoOwner")))).ShouldBe("--no-owner");
            (await u.Hover(h, u.Find<NumericUpDown>(T("Backup.Compression")))).ShouldBe("--compress");
            backup.Arguments.ShouldBe($"--verbose --no-password --format=custom '--file={file}' --compress=6 --encoding=UTF8 --schema={schema} --exclude-table={schema}.nothing --clean --if-exists --no-owner --no-privileges");
            h.Screenshot("backup-native");

            // The command for a terminal: connection in environment variables, never the password.
            u.Click(T("Backup.CopyCommand"));
            var copied = await h.ClipboardText();
            copied.ShouldStartWith($"PGHOST={pg.Host} PGPORT={pg.Port} PGUSER=dude PGDATABASE=shop");
            copied.ShouldContain("pg_dump --verbose");
            copied.ShouldNotContain(PostgresUi.Password);

            // The arguments can be edited (and reset to the generated ones).
            u.Fill(T("Backup.Arguments"), backup.Arguments + " --no-comments");
            backup.ArgumentsEdited.ShouldBeTrue();
            backup.CommandText.ShouldEndWith("--no-comments");
            u.Click(T("Backup.ResetArguments"));
            backup.ArgumentsEdited.ShouldBeFalse();
            u.Fill(T("Backup.Arguments"), backup.Arguments + " --no-comments");

            // Saved as a task to run again later.
            u.Click(T("Backup.SaveTask"));
            u.Answer("nightly " + schema);
            h.Services.SavedTasks.For("backup").ShouldContain(t => t.Name == "nightly " + schema);

            // It runs as a background task, with a live log.
            await Run(u, h, backup);
            var written = Path.Combine(dumps, $"shop-{schema}.dump");
            File.Exists(written).ShouldBeTrue(backup.Log);
            backup.Status.ShouldBe(T("Backup.Done").Replace("{0}", written, StringComparison.Ordinal));
            backup.Log.ShouldContain("dumping contents of table");
            var log = u.Find<TextBox>(T("Backup.Log"));
            log.Text.ShouldNotBeNull().ShouldContain("--no-comments");
            u.Click(log); // the user clicks into the log to read or copy it
            log.IsReadOnly.ShouldBeTrue();
            h.Services.Tasks.Tasks.ShouldContain(t => t.Title == backup.Title && t.State == BackgroundTaskState.Completed);

            // The saved task brings its options back; it can be deleted.
            u.Check(T("Backup.NoOwner"), false);
            u.Pick(T("Backup.SavedTasks"), "nightly " + schema);
            backup.NoOwner.ShouldBeTrue();
            u.Click(T("Backup.DeleteTask"));
            h.Services.SavedTasks.For("backup").ShouldNotContain(t => t.Name == "nightly " + schema);

            // Restore into another database with pg_restore: the format is recognised from the file.
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.Restore"));
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<RestoreDocumentViewModel>();
            restore.ToolsFolder.ShouldBe(tools, "the tools folder is remembered");
            dialogs.Files.Enqueue([written]);
            u.Click(T("Backup.Browse"));
            restore.FilePath.ShouldBe(written);
            restore.Format.Value.ShouldBe(Sdk.Backup.DumpFormat.Custom);
            u.Fill(T("DataSource.Database"), target);
            u.Check(T("Backup.CreateDatabase"));
            restore.Arguments.ShouldContain("--dbname=postgres");
            restore.Arguments.ShouldContain("--create");
            u.Check(T("Backup.CreateDatabase"), false);
            u.Check(T("Backup.Clean"));
            u.Check(T("Backup.IfExists"));
            u.Check(T("Backup.NoOwner"));
            u.Check(T("Backup.NoPrivileges"));
            u.Check(T("Restore.SingleTransaction"));
            u.Check(T("Restore.ExitOnError"), false);
            u.Check(T("Restore.ExitOnError"));
            u.Number(T("Backup.Jobs"), 1);
            u.Fill(T("Restore.Schemas"), schema);
            u.Fill(T("Restore.Tables"), "parts, stock");
            restore.Arguments.ShouldContain($"--schema={schema} --table=parts --table=stock");
            u.Fill(T("Restore.Schemas"), string.Empty); // a schema filter restores what is in the schema, not the schema itself
            u.Fill(T("Restore.Tables"), string.Empty);
            u.Pick(T("Backup.Content"), T("Backup.Content.All"));
            restore.Arguments.ShouldBe($"--verbose --no-password --format=custom --dbname={target} --clean --if-exists --no-owner --no-privileges --single-transaction --exit-on-error {written}");
            (await u.Hover(h, u.Find<CheckBox>(T("Restore.SingleTransaction")))).ShouldBe("--single-transaction");
            h.Screenshot("restore-native");
            await Run(u, h, restore);
            (await Scalar(pg, $"SELECT count(*) FROM {schema}.parts", target)).ShouldBe(3L);
            (await Scalar(pg, $"SELECT sum(qty) FROM {schema}.stock", target)).ShouldBe(30L);
        }
        finally
        {
            await DropDatabase(pg, target);
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("BKUP-0015", "BKUP-0013", "BKUP-0023")]
    public async Task Tools_run_inside_the_Docker_container_and_plain_dumps_restore_with_psql()
    {
        var schema = await Schema();
        var target = await NewDatabase(pg, "psqlrestore");
        var dumps = DumpFolder();
        var container = ContainerName(pg);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("parts"), T("Explorer.BackUp"));
            var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<BackupDocumentViewModel>();
            u.Find<CheckBox>($"{schema}.parts").IsChecked.ShouldBe(true);
            u.Check($"{schema}.stock");
            backup.Arguments.ShouldContain($"--table={schema}.parts --table={schema}.stock");
            u.Check(schema); // the whole schema, so the restore creates it too
            u.Pick(T("Backup.RunIn"), T("Backup.Host.Docker"));
            u.Fill(T("Backup.File"), $"/tmp/{schema}.sql");
            u.Click(u.Find<Button>(T("Backup.Run")));
            backup.Status.ShouldBe(T("Backup.NoContainer"));
            u.Fill(T("Backup.Container"), container);
            u.Fill(T("Backup.ToolHost"), "localhost");
            u.Fill(T("DataSource.Port"), "5432");
            u.Pick(T("Backup.Format"), T("Backup.Format.Plain"));
            u.Fill(T("Backup.File"), $"/tmp/{schema}.sql");
            var local = Path.Combine(dumps, schema + ".sql");
            u.Fill(T("Backup.CopyOut"), local);
            backup.CommandText.ShouldStartWith($"docker exec -i -e PGHOST=localhost -e PGPORT=5432");
            backup.CommandText.ShouldContain($" -e PGPASSWORD {container} pg_dump ");
            h.Screenshot("backup-docker");
            await Run(u, h, backup);
            File.ReadAllText(local).ShouldContain($"CREATE TABLE {schema}.parts");

            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.Restore"));
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<RestoreDocumentViewModel>();
            u.Pick(T("Backup.RunIn"), T("Backup.Host.Docker"));
            u.Fill(T("Backup.Container"), container);
            u.Fill(T("Backup.ToolHost"), "localhost");
            u.Fill(T("DataSource.Port"), "5432");
            u.Fill(T("Restore.CopyIn"), local);
            u.Fill(T("Restore.File"), $"/tmp/in-{schema}.sql");
            restore.Format.Value.ShouldBe(Sdk.Backup.DumpFormat.Plain, "the format comes from the local copy");
            u.Fill(T("DataSource.Database"), target);
            restore.CommandText.ShouldContain($"psql --no-password --echo-errors --file=/tmp/in-{schema}.sql --set ON_ERROR_STOP=1");
            await Run(u, h, restore);
            (await Scalar(pg, $"SELECT count(*) FROM {schema}.parts", target)).ShouldBe(3L);
        }
        finally
        {
            await DropDatabase(pg, target);
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("BKUP-0024", "BKUP-0037", "BKUP-0013")]
    public async Task The_built_in_dump_and_restore_need_no_tools()
    {
        var schema = await Schema();
        var target = await NewDatabase(pg, "builtin");
        var dumps = DumpFolder();
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.BackUp"));
            var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<BackupDocumentViewModel>();
            backup.ServerProduct.ShouldNotBeNull("the connected server says what it is");
            u.Pick(T("Backup.Method"), T("Backup.BuiltIn"));
            u.Check(schema);
            u.Pick(T("Backup.Consistency"), T("Backup.Consistency.Lock"));
            u.Fill(T("Backup.Comment"), "before the upgrade");
            u.Check(T("Backup.Clean"));
            u.Check(T("Backup.IfExists"));
            var file = Path.Combine(dumps, "builtin.sql");
            u.Fill(T("Backup.File"), file);
            h.Screenshot("backup-builtin");
            await Run(u, h, backup);
            File.Exists(file).ShouldBeTrue(backup.Status + "\n" + backup.Log);
            var script = File.ReadAllText(file);
            script.ShouldContain("-- before the upgrade");
            script.ShouldContain($"INSERT INTO {schema}.parts (id, name) VALUES ('1', 'bolt');");
            backup.Log.ShouldContain($"table data {schema}.parts");

            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.Restore"));
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<RestoreDocumentViewModel>();
            u.Pick(T("Backup.Method"), T("Backup.BuiltIn"));
            u.Fill(T("Restore.File"), file);
            restore.Format.Value.ShouldBe(Sdk.Backup.DumpFormat.Plain);
            u.Fill(T("DataSource.Database"), target);
            await Run(u, h, restore);
            (await Scalar(pg, $"SELECT count(*) FROM {schema}.parts", target)).ShouldBe(3L);

            // The built-in restore reads plain SQL only.
            u.Pick(T("Backup.Format"), T("Backup.Format.Custom"));
            u.Click(u.Find<Button>(T("Restore.Run")));
            restore.Status.ShouldBe(T("Restore.BuiltInPlainOnly"));
            restore.StatusIsError.ShouldBeTrue();

            // A data source not connected yet, or not in the explorer at all, has no server to tell.
            var idle = h.Services.DataSources.Save(new DataSource { Name = "Idle", Host = "127.0.0.1", Port = 1 });
            h.ViewModel.Factory.Explorer.Rebuild();
            h.ViewModel.Factory.CloseTab(backup); // one backup tab at a time
            foreach (var other in new[] { idle, new DataSource { Name = "Elsewhere" } })
            {
                var unknown = h.ViewModel.OpenTool(new ToolRequest(ExplorerToolViewModel.BackupTool, other, null, null)).ShouldBeOfType<BackupDocumentViewModel>();
                unknown.ServerProduct.ShouldBeNull(other.Name);
                h.ViewModel.Factory.CloseTab(unknown);
            }
        }
        finally
        {
            await DropDatabase(pg, target);
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("BKUP-0021", "BKUP-0007")]
    public async Task Roles_dump_with_pg_dumpall_and_a_slow_run_can_be_cancelled()
    {
        var dumps = DumpFolder();
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h);
        await u.ExpandSource(h, "Shop");
        u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.BackUp"));
        var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<BackupDocumentViewModel>();
        u.Fill(T("Backup.ToolsFolder"), ToolsFolder(pg));
        u.Pick(T("Backup.What"), T("Backup.Scope.Roles"));
        u.Check(T("Backup.NoRolePasswords"));
        (await u.Hover(h, u.Find<CheckBox>(T("Backup.NoRolePasswords")))).ShouldBe("--no-role-passwords");
        var file = Path.Combine(dumps, "roles.sql");
        u.Fill(T("Backup.File"), file);
        backup.Arguments.ShouldStartWith("--verbose --no-password --roles-only");
        await Run(u, h, backup);
        File.ReadAllText(file).ShouldContain("CREATE ROLE dude");
        u.Pick(T("Backup.What"), T("Backup.Scope.Tablespaces"));
        backup.Arguments.ShouldContain("--tablespaces-only");
        u.Pick(T("Backup.What"), T("Backup.Scope.Globals"));
        backup.Arguments.ShouldContain("--globals-only");

        // Roles need the native tools.
        u.Pick(T("Backup.Method"), T("Backup.BuiltIn"));
        u.Click(u.Find<Button>(T("Backup.Run")));
        backup.Status.ShouldBe(T("Backup.GlobalsNeedTools"));
        u.Pick(T("Backup.Method"), T("Backup.Native"));

        // A slow run is cancelled from the tab; the tool is stopped.
        u.Fill(T("Backup.ToolsFolder"), ToolsFolder(pg, delay: 30));
        u.Click(u.Find<Button>(T("Backup.Run")));
        await Until(() => backup.IsRunning, "the run to start");
        u.Click(u.Find<Button>(T("Common.Cancel")));
        await Finish(h, backup, 20);
        backup.Status.ShouldBe(T("Backup.Cancelled"));
        h.Services.Tasks.Tasks.ShouldContain(t => t.State == BackgroundTaskState.Cancelled);

        // No file name: nothing runs.
        u.Fill(T("Backup.File"), string.Empty);
        u.Click(u.Find<Button>(T("Backup.Run")));
        backup.Status.ShouldBe(T("Backup.NoFile"));
    }

    [AvaloniaFact]
    [Feature("BKUP-0016", "BKUP-0018")]
    public async Task Tools_in_WSL_are_referenced_by_their_WSL_path_and_missing_tools_are_reported()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h);
        await u.ExpandSource(h, "Shop");
        u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.BackUp"));
        var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<BackupDocumentViewModel>();
        u.Fill(T("Backup.ToolsFolder"), "/nowhere");
        backup.ToolStatus.ShouldBe(T("Backup.ToolMissing").Replace("{0}", "pg_dump", StringComparison.Ordinal));

        u.Fill(T("Backup.ToolsFolder"), @"\\wsl$\Ubuntu\usr\lib\postgresql\18\bin");
        backup.ToolsFolder.ShouldBe(@"\\wsl$\Ubuntu\usr\lib\postgresql\18\bin");
        backup.CommandText.ShouldStartWith("wsl.exe -d Ubuntu --exec env PGHOST=");
        backup.CommandText.ShouldContain("/usr/lib/postgresql/18/bin/pg_dump --verbose");
        backup.ToolStatus.ShouldBeEmpty();

        u.Fill(T("Backup.ToolsFolder"), "/usr/bin");
        u.Pick(T("Backup.RunIn"), T("Backup.Host.Wsl"));
        u.Fill(T("Backup.Distribution"), "Debian");
        backup.CommandText.ShouldStartWith("wsl.exe -d Debian --exec env PGHOST=");
        backup.CommandText.ShouldContain("/usr/bin/pg_dump --verbose");
        h.Screenshot("backup-wsl");

        u.Pick(T("Backup.RunIn"), T("Backup.Host.Local"));
        backup.CommandText.ShouldContain("/usr/bin/pg_dump --verbose");

        // Run in WSL: a stand-in wsl.exe on the PATH runs the command it is given, as WSL would; the dump is written.
        var bin = Path.Combine(Harness.RepoRoot, "artifacts", "e2e-tools", "wsl-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(bin);
        var wsl = Path.Combine(bin, "wsl.exe");
        await File.WriteAllTextAsync(wsl, "#!/bin/bash\nwhile [ \"$1\" != \"--exec\" ]; do shift; done\nshift\nexec \"$@\"\n", TestContext.Current.CancellationToken);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(wsl, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var path = Environment.GetEnvironmentVariable("PATH");
        var dump = Path.Combine(DumpFolder(), "wsl.sql");
        try
        {
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + path);
            u.Fill(T("Backup.ToolsFolder"), ToolsFolder(pg));
            u.Pick(T("Backup.RunIn"), T("Backup.Host.Wsl"));
            u.Pick(T("Backup.Format"), T("Backup.Format.Plain"));
            u.Fill(T("Backup.File"), dump);
            await Run(u, h, backup);
            File.ReadAllText(dump).ShouldContain("PostgreSQL database dump");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
        }
    }

    [AvaloniaFact]
    [Feature("BKUP-0016")]
    public async Task Each_data_source_gets_its_own_backup_tab()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h);
        pg.Add(h, "Shop copy");
        await u.ExpandSource(h, "Shop");
        u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.BackUp"));
        var first = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<BackupDocumentViewModel>();
        first.Source.Name.ShouldBe("Shop");

        await u.ExpandSource(h, "Shop copy");
        u.ChooseFromMenu(u.TreeRow("Shop copy"), T("Explorer.BackUp"));
        var second = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<BackupDocumentViewModel>();
        second.ShouldNotBeSameAs(first);
        second.Source.Name.ShouldBe("Shop copy");

        // Backing up the first data source again goes back to its tab.
        u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.BackUp"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeSameAs(first);
        h.ViewModel.Factory.OpenDocuments.OfType<BackupDocumentViewModel>().Count().ShouldBe(2);
    }

    [AvaloniaFact]
    [Feature("BKUP-0016")]
    public async Task A_finished_backup_refreshes_the_explorer_only_where_its_source_is_open()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        var folder = DumpFolder();
        async Task Run(BackupDocumentViewModel backup, string name)
        {
            backup.Method = backup.Methods.Single(m => m.Value == BackupMethod.BuiltIn);
            backup.FilePath = Path.Combine(folder, name);
            await backup.Run();
            backup.StatusIsError.ShouldBeFalse(backup.Status + "\n" + backup.Log);
            File.Exists(backup.FilePath).ShouldBeTrue();
        }

        // A tab of its own: nobody listens when it finishes.
        await Run(new BackupDocumentViewModel(h.Services, source), "alone.sql");

        // The window's tab: the data source is in the explorer but not expanded, then no longer there at all.
        var id = $"{BackupDocumentViewModel.KindName}:{source.Id:N}:{Guid.NewGuid():N}";
        var wired = h.ViewModel.Factory.DocumentCreator!(BackupDocumentViewModel.KindName, id).ShouldBeOfType<BackupDocumentViewModel>();
        await Run(wired, "collapsed.sql");
        h.Services.DataSources.Remove(source.Id);
        await Run(wired, "removed.sql");
    }
}
