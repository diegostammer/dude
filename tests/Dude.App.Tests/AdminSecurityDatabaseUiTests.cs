using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.Core.Cli;
using Dude.Core.Connections;
using Dude.Core.Platform;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Restrictions, export folders, secret managers and the command-line runner against a real PostgreSQL server.</summary>
[Collection(PostgresUiCollection.Name)]
public class AdminSecurityDatabaseUiTests(PostgresUi pg) : IAsyncDisposable
{
    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return GridUserExtensions.DropTestSchemas(pg);
    }

    private static string Folder(string name)
    {
        var folder = Path.Combine(Harness.RepoRoot, "artifacts", "e2e-files", name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static string Blocked(string restriction) => Loc.Instance.Format("Policy.Blocked", T("Policy.Restriction." + restriction));

    [AvaloniaFact]
    [Feature("ADMN-0028", "ADMN-0033")]
    public async Task Restricted_rows_are_not_copied_edited_or_imported_and_exports_stay_in_the_allowed_folder()
    {
        var allowed = Folder("admin-exports");
        var outside = Folder("admin-outside");
        var policy = $$"""{ "restrictions": ["copy", "dataEditing", "import"], "exportDirectories": [{{System.Text.Json.JsonSerializer.Serialize(allowed)}}] }""";
        using var h = AdminSecurityUiTests.WithPolicy(policy);
        var u = new User(h);
        var source = pg.Add(h);
        await h.RunSql(source, """
            DROP SCHEMA IF EXISTS ed_admin CASCADE;
            CREATE SCHEMA ed_admin;
            CREATE TABLE ed_admin.items (id int PRIMARY KEY, name text);
            INSERT INTO ed_admin.items VALUES (1, 'one'), (2, 'two');
            """);
        var editor = await u.OpenTable(h, "ed_admin", "items");
        editor.CanEdit.ShouldBeFalse();
        var grid = h.Grid();

        // Copy and edits are refused with the reason.
        u.ChooseFromCellMenu(grid, 0, "name", T("Table.Copy"));
        await Until(() => h.Services.Notifications.History.Any(n => n.Message == Blocked("Copy")), "the refused copy");
        u.Find<Avalonia.Controls.Button>(T("Table.Duplicate")).IsEnabled.ShouldBeFalse();
        u.ChooseFromCellMenu(grid, 0, "name", T("Table.Duplicate"));
        editor.Status.ShouldBe(Blocked("DataEditing"));
        editor.HasChanges.ShouldBeFalse();

        // Exports start in the allowed folder and may not leave it, nor write through a link.
        u.Button(T("Table.Export"));
        var export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
        export.FilePath.ShouldStartWith(allowed);
        u.TypeInto(u.Find<Avalonia.Controls.TextBox>(T("Export.File")), Path.Combine(outside, "rows.csv"));
        u.Button(T("Export.Start"));
        export.Status.ShouldBe(Loc.Instance.Format("Export.Refused.OutsideAllowedFolders", allowed));
        File.WriteAllText(Path.Combine(outside, "target.csv"), "x");
        File.CreateSymbolicLink(Path.Combine(allowed, "link.csv"), Path.Combine(outside, "target.csv"));
        u.TypeInto(u.Find<Avalonia.Controls.TextBox>(T("Export.File")), Path.Combine(allowed, "link.csv"));
        u.Button(T("Export.Start"));
        export.Status.ShouldBe(T("Export.Refused.Link"));
        h.Screenshot("94-export-refused");
        u.TypeInto(u.Find<Avalonia.Controls.TextBox>(T("Export.File")), Path.Combine(allowed, "rows.csv"));
        u.Button(T("Export.Start"));
        await Until(() => !export.IsRunning && File.Exists(Path.Combine(allowed, "rows.csv")), "the export");
        export.StatusIsError.ShouldBeFalse(export.Status);
        File.ReadAllText(Path.Combine(outside, "target.csv")).ShouldBe("x");

        // Imports are refused before reading anything.
        await u.ExpandSource(h, "Shop");
        u.ChooseFromMenu(u.TreeRow("ed_admin"), T("Explorer.ImportData"));
        var import = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ImportViewModel>();
        u.Button(T("Import.Start"));
        import.Status.ShouldBe(Blocked("Import"));
    }

    [AvaloniaFact]
    [Feature("ADMN-0028")]
    public async Task A_data_source_that_forbids_edits_and_imports_keeps_its_rows_read_only()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h);
        await h.RunSql(source, """
            DROP SCHEMA IF EXISTS ed_locked CASCADE;
            CREATE SCHEMA ed_locked;
            CREATE TABLE ed_locked.items (id int PRIMARY KEY, name text);
            INSERT INTO ed_locked.items VALUES (1, 'one');
            """);
        h.Services.DataSources.Save(source with { Restrictions = new ConnectionRestrictions { NoDataEdits = true, NoImport = true } });
        var editor = await u.OpenTable(h, "ed_locked", "items");
        editor.CanEdit.ShouldBeFalse();
        u.Find<Avalonia.Controls.Button>(T("Table.Duplicate")).IsEnabled.ShouldBeFalse();
        u.ChooseFromCellMenu(h.Grid(), 0, "name", T("Table.Duplicate"));
        var refusal = Loc.Instance.Format("Policy.SourceBlocked", "Shop", T("Policy.Restriction.DataEditing"));
        editor.Status.ShouldBe(refusal);

        u.ChooseFromMenu(u.TreeRow("ed_locked"), T("Explorer.ImportData"));
        var import = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ImportViewModel>();
        u.Button(T("Import.Start"));
        import.Status.ShouldBe(Loc.Instance.Format("Policy.SourceBlocked", "Shop", T("Policy.Restriction.Import")));
    }

    [AvaloniaFact]
    [Feature("EXEC-0110", "EXEC-0111")]
    public async Task Permission_modes_run_ask_or_refuse_statements_and_code_objects_ask_first()
    {
        var schema = "ed_perm_" + Guid.NewGuid().ToString("N")[..6];
        using var h = new Harness();
        var u = new User(h);
        var development = pg.Add(h);
        await h.RunSql(development, $"create schema {schema}; create table {schema}.t (n int); insert into {schema}.t values (1);");
        h.Services.DataSources.Save(development with { ConnectionType = ConnectionTypes.Production });

        // Production: data changes ask first, structure changes are refused.
        u.OpenSettingsPage(T("Settings.Page.Permissions"));
        u.Pick(T("Settings.PermissionType"), ConnectionTypes.Production);
        u.Pick(T("Settings.PermissionDataChange"), T("Permission.Confirm"));
        u.Pick(T("Settings.PermissionStructure"), T("Permission.Deny"));
        u.Pick(T("Settings.PermissionOther"), T("Permission.Allow"));
        u.Pick(T("Settings.PermissionQuery"), T("Permission.Allow"));
        h.Screenshot("106-permissions");
        h.Services.Settings.Current.Permissions.Rules.Single().ShouldSatisfyAllConditions(
            r => r.ConnectionType.ShouldBe(ConnectionTypes.Production),
            r => r.DataChange.ShouldBe(Dude.Core.Execution.PermissionAction.Confirm),
            r => r.Structure.ShouldBe(Dude.Core.Execution.PermissionAction.Deny));

        await u.ExpandSource(h, "Shop");
        u.Click(u.TreeRow("Shop"));
        u.Press(Avalonia.Input.PhysicalKey.Q, Avalonia.Input.RawInputModifiers.Control | Avalonia.Input.RawInputModifiers.Shift);
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        u.Click(h.Window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Single(e => e.IsEffectivelyVisible && e.DataContext == console));
        u.SelectAllAndType($"drop table {schema}.t");
        u.Press(Avalonia.Input.PhysicalKey.Enter, Avalonia.Input.RawInputModifiers.Control);
        await Until(() => !console.IsRunning && console.Output.Any(o => o.Contains("do not allow DROP", StringComparison.Ordinal)), "the refused statement");
        u.SelectAllAndType($"update {schema}.t set n = 2 where n = 1");
        u.Press(Avalonia.Input.PhysicalKey.Enter, Avalonia.Input.RawInputModifiers.Control);
        await Until(() => console.Question is not null, "the question before the data change");
        console.Question!.Detail!.ShouldContain("ask before UPDATE");
        u.Click(h.In<Avalonia.Controls.Button>(console, T("Console.Stop")));
        await Until(() => !console.IsRunning, "the declined statement");
        console.Log[^1].Status.ShouldBe(Dude.Core.History.RunStatus.Blocked);

        // Code objects ask before they are saved.
        u.OpenSettingsPage(T("Settings.Page.Permissions"));
        u.Check(T("Settings.ConfirmCodeObjects"));
        await u.ExpandSource(h, "Shop");
        u.ChooseFromSubmenu(u.TreeRow(schema), T("Explorer.NewObject"), T("Design.Kind.function"));
        var form = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DesignDocumentViewModel>();
        u.Fill(T("Design.Field.name"), "answer");
        u.Fill(T("Design.Field.returns"), "int");
        u.Pick(T("Design.Field.language"), "sql");
        u.TypeInto(u.Find<Avalonia.Controls.TextBox>(T("Design.Field.body")), "SELECT 42");
        u.Click(u.Find<Avalonia.Controls.Button>(T("Design.Run")));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the code object question");
        h.ViewModel.Confirm.Title.ShouldBe(T("Permissions.CodeObjectTitle"));
        u.Click(u.Find<Avalonia.Controls.Button>(T("Common.No")));
        form.IsRunning.ShouldBeFalse();
        form.Status.ShouldBeEmpty();
        await h.RunSql(h.Services.DataSources.Save(development), $"drop schema {schema} cascade");
    }

    [AvaloniaFact]
    [Feature("ADMN-0024")]
    public async Task A_password_is_read_from_a_cloud_secret_manager()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A shell script stands in for the AWS command-line tool.");

        // A stand-in for the AWS command-line tool: it prints the secret only for the expected request.
        var bin = Folder("fake-cli");
        var aws = Path.Combine(bin, "aws");
        File.WriteAllText(aws, $$"""
            #!/bin/sh
            [ "$*" = "secretsmanager get-secret-value --secret-id shop/db --query SecretString --output text --region eu-west-1" ] || { echo "unexpected: $*" >&2; exit 3; }
            echo '{"username":"dude","password":"{{PostgresUi.Password}}"}'
            """.Replace("\r", string.Empty, StringComparison.Ordinal));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(aws, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + path);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var editor = u.NewDataSource(h);
            u.FillField(T("DataSource.Name"), "From AWS");
            u.FillField(T("DataSource.Host"), pg.Host);
            u.FillField(T("DataSource.Port"), pg.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            u.FillField(T("DataSource.Database"), "shop");
            u.FillField(T("DataSource.User"), "dude");
            u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.SecretManager"));
            u.Pick(T("PasswordSource.SecretManager"), T("SecretProvider.AwsSecretsManager"));
            u.FillField(T("DataSource.SecretName"), "shop/db");
            u.FillField(T("DataSource.SecretField"), "password");
            u.FillField(T("DataSource.SecretLocation"), "eu-west-1");
            h.Screenshot("95-secret-manager");
            u.Click(T("DataSource.Save"));
            var saved = h.Services.DataSources.FindByName("From AWS").ShouldNotBeNull();
            saved.Secret.ShouldBe(new SecretReference { Provider = SecretProvider.AwsSecretsManager, Name = "shop/db", Field = "password", Location = "eu-west-1" });

            u.Click(T("DataSource.Test"));
            await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the connection test");
            editor.StatusIsError.ShouldBeFalse(editor.Status);

            // A wrong name reaches the tool, which refuses; the message says so.
            u.FillField(T("DataSource.SecretName"), "shop/other");
            u.Click(T("DataSource.Test"));
            await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the failing test");
            editor.StatusIsError.ShouldBeTrue();
            editor.Status.ShouldNotBeNull().ShouldContain("unexpected");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
        }
    }

    /// <summary>Runs the real "dude" executable; returns its exit code, standard output and standard error.</summary>
    private static (int Code, string Output, string Error) RunDude(string input, IReadOnlyDictionary<string, string> environment, params string[] args)
    {
        var configuration = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)).Parent!.Name;
        var dll = Path.Combine(Harness.RepoRoot, "src", "Dude.Desktop", "bin", configuration, "net10.0", "dude.dll");
        var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };

        // A clean environment: the test host's code-coverage profiler must not follow into the child process.
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("COR_", StringComparison.OrdinalIgnoreCase) || k.Contains("Coverage", StringComparison.OrdinalIgnoreCase)
            || k.Contains("Instrumentation", StringComparison.OrdinalIgnoreCase) || k.StartsWith("DOTNET_STARTUP_HOOKS", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }

        // The test host ships its own ICU for SqlClient; the app's command line runs invariant, as the machine may have no ICU.
        start.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
        }

        start.ArgumentList.Add(dll);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = System.Diagnostics.Process.Start(start)!;
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.GetAwaiter().GetResult());
    }

    [AvaloniaFact]
    [Feature("ADMN-0039")]
    public async Task Dude_run_prints_results_and_refuses_writes_unless_they_are_allowed()
    {
        var root = Path.Combine(Path.GetTempPath(), "dude-ui-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var variable = "DUDE_RUN_PW_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            var store = new DataSourceStore(Path.Combine(AppPaths.Resolve(new HostPlatform(), root).Config, "data-sources.json"));
            store.Save(new DataSource
            {
                Name = "Shop",
                Host = pg.Host,
                Port = pg.Port,
                Database = "shop",
                User = "dude",
                PasswordSource = PasswordSource.Environment,
                PasswordCommand = variable,
                Tls = new Dude.Sdk.Connections.TlsSettings { Mode = Dude.Sdk.Connections.TlsMode.Disable },
            });
            var env = new Dictionary<string, string> { [variable] = PostgresUi.Password };
            var table = "ed_run_" + Guid.NewGuid().ToString("N")[..6];
            var script = Path.Combine(root, "report.sql");
            File.WriteAllText(script, "select id, name from sales.customers order by id; select 'a,b' as text, null as nothing, true as flag;");

            var (code, output, error) = RunDude(string.Empty, env, "run", "--datasource", "Shop", "--file", script, "--config-dir", root);
            code.ShouldBe(ScriptCommand.Ok, error);
            output.ShouldBe("id,name\n1,Ada\n2,Grace\n3,Linus\n\ntext,nothing,flag\n\"a,b\",,True\n".ReplaceLineEndings());
            (code, output, _) = RunDude("select id from sales.customers where id = 1", env, "run", "--datasource", "Shop", "--file", "-", "--output", "json", "--config-dir", root);
            code.ShouldBe(ScriptCommand.Ok);
            output.Trim().ShouldBe("""[{"columns":["id"],"rows":[[1]]}]""");

            // Writes and structure changes are refused before anything runs, unless allowed.
            (code, _, error) = RunDude($"create schema {table}", env, "run", "--datasource", "Shop", "--file", "-", "--config-dir", root);
            code.ShouldBe(ScriptCommand.Refused);
            error.ShouldContain("--allow-ddl");
            (code, _, error) = RunDude($"create schema {table}", env, "run", "--datasource", "Shop", "--file", "-", "--allow-writes", "--config-dir", root);
            code.ShouldBe(ScriptCommand.Refused);
            (code, _, error) = RunDude($"create schema {table}; create table {table}.t (n int)", env, "run", "--datasource", "Shop", "--file", "-", "--allow-ddl", "--config-dir", root);
            code.ShouldBe(ScriptCommand.Ok, error);
            (code, _, error) = RunDude($"insert into {table}.t values (1)", env, "run", "--datasource", "Shop", "--file", "-", "--config-dir", root);
            code.ShouldBe(ScriptCommand.Refused);
            error.ShouldContain("--allow-writes");
            (code, _, error) = RunDude($"insert into {table}.t values (1), (2)", env, "run", "--datasource", "Shop", "--file", "-", "--allow-writes", "--config-dir", root);
            code.ShouldBe(ScriptCommand.Ok, error);
            error.ShouldContain("2 row(s)");

            // Mistakes: an unknown data source, a missing file, a bad option, a failing statement.
            RunDude(string.Empty, env, "run", "--datasource", "Nope", "--file", script, "--config-dir", root).Code.ShouldBe(ScriptCommand.Usage);
            RunDude(string.Empty, env, "run", "--datasource", "Shop", "--file", Path.Combine(root, "missing.sql"), "--config-dir", root).Code.ShouldBe(ScriptCommand.Usage);
            RunDude(string.Empty, env, "run", "--datasource", "Shop", "--config-dir", root).Code.ShouldBe(2);
            (code, _, error) = RunDude("select * from no_such_table", env, "run", "--datasource", "Shop", "--file", "-", "--config-dir", root);
            code.ShouldBe(ScriptCommand.Failed);
            error.ShouldContain("no_such_table");
            RunDude("select 1", new Dictionary<string, string>(), "run", "--datasource", "Shop", "--file", "-", "--config-dir", root).Code.ShouldBe(ScriptCommand.NoConnection);

            // Encrypted data sources open with the password from the environment.
            store.Protect("cli secret");
            RunDude("select 1", env, "run", "--datasource", "Shop", "--file", "-", "--config-dir", root).Code.ShouldBe(ScriptCommand.Usage);
            var both = new Dictionary<string, string>(env) { [RunRequest.PasswordVariable] = "cli secret" };
            RunDude("select 1", both, "run", "--datasource", "Shop", "--file", "-", "--config-dir", root).Code.ShouldBe(ScriptCommand.Ok);
            RunDude(string.Empty, both, "datasources", "list", "--config-dir", root).Output.ShouldContain("\"name\": \"Shop\"");
            RunDude(string.Empty, env, "datasources", "list", "--config-dir", root).Code.ShouldBe(2);

            using var h = new Harness();
            await h.RunSql(pg.Add(h), $"drop schema {table} cascade");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0039", "ADMN-0028")]
    public async Task The_runner_answers_no_question_and_respects_the_policy()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        var table = "ed_cli_" + Guid.NewGuid().ToString("N")[..6];
        await h.RunSql(source, $"create schema {table}; create table {table}.t (n int, b bytea, d timestamptz); insert into {table}.t values (1, '\\x0102', '2026-01-02T03:04:05Z');");
        async Task<(int Code, string Output, string Error)> Run(string sql, bool writes = false, string output = RunRequest.Csv)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = await ScriptCommand.RunAsync(h.Services, new RunRequest("Shop", "-") { AllowWrites = writes, Output = output }, new StringReader(sql), stdout, stderr, TestContext.Current.CancellationToken);
            return (code, stdout.ToString(), stderr.ToString());
        }

        var (code, text, error) = await Run($"select n, b, d from {table}.t");
        code.ShouldBe(ScriptCommand.Ok, error);
        (await Run("select 1 as a; select 'x,\"y' as b")).Output.ShouldBe("a\n1\n\nb\n\"x,\"\"y\"\n".ReplaceLineEndings());
        text.ShouldContain("1,\\x0102,2026-01-02T03:04:05");
        (code, text, _) = await Run($"select n, b, 1.5::numeric as x, null as z, false as f, 'q\"' as s from {table}.t", output: RunRequest.Json);
        text.ShouldContain("[1,\"\\\\x0102\",1.5,null,false,\"q\\u0022\"]");
        (await Run("do $$ begin raise notice 'hello'; end $$", writes: true)).Error.ShouldContain("hello");

        // Questions are refused: an UPDATE without WHERE, parameters, @accept; @pause just goes on.
        (code, _, error) = await Run($"update {table}.t set n = 2", writes: true);
        code.ShouldBe(ScriptCommand.Failed);
        error.ShouldContain("needs confirmation");
        (code, _, error) = await Run("select :value");
        code.ShouldBe(ScriptCommand.Failed);
        error.ShouldContain("parameters");
        (await Run("@accept who Who?\nselect 1")).Error.ShouldContain("who");
        (await Run("@pause\nselect 1")).Code.ShouldBe(ScriptCommand.Ok);
        (await Run("@echo hi")).Error.ShouldContain("hi");
        (await Run("select 1/0")).Code.ShouldBe(ScriptCommand.Failed);
        await h.RunSql(source, $"drop schema {table} cascade");

        using var restricted = AdminSecurityUiTests.WithPolicy("""{ "restrictions": ["scriptExecution"] }""");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        (await ScriptCommand.RunAsync(restricted.Services, new RunRequest("Shop", "-"), new StringReader("select 1"), stdout, stderr, TestContext.Current.CancellationToken)).ShouldBe(ScriptCommand.Refused);
        await Should.ThrowAsync<ArgumentNullException>(() => ScriptCommand.RunAsync(null!, new RunRequest("a", "b"), new StringReader(string.Empty), stdout, stderr));
    }
}
