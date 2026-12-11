using Avalonia.Headless.XUnit;
using Dude.App.Services;
using Dude.Core.Cli;
using Dude.Core.Connections;
using Dude.Core.Platform;
using Dude.Core.Settings;

namespace Dude.App.Tests;

/// <summary>
/// <c>dude run</c> in this process (the executable's own runs, in AdminSecurityDatabaseUiTests, are not measured): each
/// refusal before the script runs, the CSV and JSON writers, and every question the command line cannot answer.
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class AdminScriptRunTests(PostgresUi pg)
{
    /// <summary>A machine whose environment holds the given variables only.</summary>
    private sealed class Machine(Dictionary<string, string> variables) : IPlatform
    {
        public OsFamily Os => OsFamily.Linux;

        public string AppDirectory => AppContext.BaseDirectory;

        public string HomeDirectory => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        public string? GetEnvironmentVariable(string name) => variables.GetValueOrDefault(name);

        public bool FileExists(string path) => File.Exists(path);
    }

    private static AppServices Services(string root, Dictionary<string, string>? variables = null)
    {
        var platform = new Machine(variables ?? []);
        var services = new AppServices(AppPaths.Resolve(platform, root) with { SystemConfig = Path.Combine(root, "system") }, platform, "0.1.0-test");
        services.Vault.Protectors = TestKeychain.Protectors(services.Paths);
        return services;
    }

    private DataSource Shop(AppServices services, string name = "Shop", string password = PostgresUi.Password)
    {
        var source = services.DataSources.Save(new DataSource
        {
            Name = name,
            Host = pg.Host,
            Port = pg.Port,
            Database = "shop",
            User = "dude",
            PasswordSource = PasswordSource.Saved,
            Tls = new Dude.Sdk.Connections.TlsSettings { Mode = Dude.Sdk.Connections.TlsMode.Disable },
        });
        services.Secrets.Set(source.SecretKey, password);
        return source;
    }

    private static async Task<(int Code, string Output, string Error)> Run(AppServices services, RunRequest request, string input = "")
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await ScriptCommand.RunAsync(services, request, new StringReader(input), output, error, TestContext.Current.CancellationToken);
        return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }

    [AvaloniaFact]
    [Feature("ADMN-0039", "ADMN-0028")]
    public async Task A_script_is_refused_before_it_runs_when_it_cannot_or_may_not()
    {
        var root = Path.Combine(Path.GetTempPath(), "dude-ui-tests", Guid.NewGuid().ToString("N"));
        try
        {
            using (var services = Services(root))
            {
                Shop(services);
                Shop(services, "Wrong", "not the password");
                await Should.ThrowAsync<ArgumentNullException>(() => ScriptCommand.RunAsync(null!, new RunRequest("Shop", "-"), TextReader.Null, TextWriter.Null, TextWriter.Null));
                await Should.ThrowAsync<ArgumentNullException>(() => ScriptCommand.RunAsync(services, null!, TextReader.Null, TextWriter.Null, TextWriter.Null));
                await Should.ThrowAsync<ArgumentNullException>(() => ScriptCommand.RunAsync(services, new RunRequest("Shop", "-"), null!, TextWriter.Null, TextWriter.Null));
                await Should.ThrowAsync<ArgumentNullException>(() => ScriptCommand.RunAsync(services, new RunRequest("Shop", "-"), TextReader.Null, null!, TextWriter.Null));
                await Should.ThrowAsync<ArgumentNullException>(() => ScriptCommand.RunAsync(services, new RunRequest("Shop", "-"), TextReader.Null, TextWriter.Null, null!));

                // An unknown data source, a file that cannot be read, a write without --allow-writes, a refused login.
                (await Run(services, new RunRequest("Nope", "-"))).ShouldBe((ScriptCommand.Usage, string.Empty, "No data source named \"Nope\".\n"));
                var missing = Path.Combine(root, "missing.sql");
                var (code, _, error) = await Run(services, new RunRequest("Shop", missing));
                (code, error).ShouldBe((ScriptCommand.Usage, error));
                error.ShouldStartWith($"Cannot read {missing}: ");
                (code, _, error) = await Run(services, new RunRequest("Shop", "-"), "delete from sales.notes");
                (code, error).ShouldBe((ScriptCommand.Refused, "Refused: DELETE changes rows; run with --allow-writes to allow it.\n"));
                (code, _, error) = await Run(services, new RunRequest("Wrong", "-"), "select 1");
                code.ShouldBe(ScriptCommand.NoConnection);
                error.ShouldContain("password");

                // The data sources are then saved encrypted.
                services.DataSources.Protect("cli secret");
            }

            // Encrypted: no password in the environment, a wrong one, the right one.
            using (var services = Services(root))
            {
                services.DataSources.IsLocked.ShouldBeTrue();
                (await Run(services, new RunRequest("Shop", "-"), "select 1")).Code.ShouldBe(ScriptCommand.Usage);
            }

            using (var services = Services(root, new() { [RunRequest.PasswordVariable] = string.Empty }))
            {
                (await Run(services, new RunRequest("Shop", "-"), "select 1")).Error.ShouldBe($"The data sources are encrypted: set {RunRequest.PasswordVariable} to their password.\n");
            }

            using (var services = Services(root, new() { [RunRequest.PasswordVariable] = "wrong" }))
            {
                (await Run(services, new RunRequest("Shop", "-"), "select 1")).Code.ShouldBe(ScriptCommand.Usage);
            }

            using (var services = Services(root, new() { [RunRequest.PasswordVariable] = "cli secret" }))
            {
                (await Run(services, new RunRequest("Shop", "-"), "select 1 as one")).ShouldBe((ScriptCommand.Ok, "one\n1\n", string.Empty));
            }

            // The administrator's policy forbids scripts.
            using (var services = Services(root, new() { [RunRequest.PasswordVariable] = "cli secret" }))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(services.Paths.AdminPolicyFile!)!);
                File.WriteAllText(services.Paths.AdminPolicyFile!, """{ "restrictions": ["scriptExecution"] }""");
                services.Settings.Load();
                (await Run(services, new RunRequest("Shop", "-"), "select 1")).ShouldBe((ScriptCommand.Refused, string.Empty, "Your administrator's policy does not allow running scripts.\n"));
            }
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
    [Feature("ADMN-0039")]
    public async Task Results_print_as_CSV_or_JSON_and_questions_are_refused()
    {
        var root = Path.Combine(Path.GetTempPath(), "dude-ui-tests", Guid.NewGuid().ToString("N"));
        try
        {
            using var services = Services(root);
            Shop(services);
            var schema = "ed_cli_" + Guid.NewGuid().ToString("N")[..6];

            // A file next to the scripts it includes; two result sets, quoted values, NULLs; rows changed; a notice.
            var file = Path.Combine(root, "report.sql");
            File.WriteAllText(file, $"""
                select id, name from sales.customers where id < 3 order by id;
                select 'a,b' as "x,y", 'say "hi"' as quoted, null as nothing, true as flag, 2.5::numeric as n, now() as at, '\xab'::bytea as raw, 'line
                two' as multi;
                create schema {schema};
                create table {schema}.t (n int);
                insert into {schema}.t values (1), (2);
                do $$ begin raise notice 'hello'; end $$;
                @echo done
                """);
            var (code, output, error) = await Run(services, new RunRequest("Shop", file) { AllowDdl = true });
            code.ShouldBe(ScriptCommand.Ok, error);
            output.ShouldStartWith("id,name\n1,Ada\n2,Grace\n\n\"x,y\",quoted,nothing,flag,n,at,raw,multi\n\"a,b\",\"say \"\"hi\"\"\",,True,2.5,");
            output.ShouldContain(",\\xab,\"line\ntwo\"\n");
            error.ShouldContain("INSERT 0 2: 2 row(s)");
            error.ShouldContain("Notice: hello");
            error.ShouldContain("done");

            // JSON: numbers and booleans as such, NULLs, text; an empty array when nothing returns rows.
            (code, output, error) = await Run(services, new RunRequest("Shop", "-") { Output = RunRequest.Json },
                "select 1::int as i, 2::bigint as b, 1.5::float8 as f, false as no, null as z, 'x' as t, '2026-01-02'::date as d; select 1 where false");
            code.ShouldBe(ScriptCommand.Ok, error);
            output.Trim().ShouldBe("""[{"columns":["i","b","f","no","z","t","d"],"rows":[[1,2,1.5,false,null,"x","2026-01-02"]]},{"columns":["?column?"],"rows":[]}]""");
            (code, output, error) = await Run(services, new RunRequest("Shop", "-") { Output = RunRequest.Json, AllowWrites = true }, $"update {schema}.t set n = n where n > 0");
            (code, output.Trim()).ShouldBe((ScriptCommand.Ok, "[]"), error);

            // A failing statement stops the script; so do the questions a command line cannot answer.
            (code, _, error) = await Run(services, new RunRequest("Shop", "-"), "select * from no_such_table; select 1");
            code.ShouldBe(ScriptCommand.Failed);
            error.ShouldContain("no_such_table");
            (code, _, error) = await Run(services, new RunRequest("Shop", "-"), "select * from sales.customers where id = :id");
            code.ShouldBe(ScriptCommand.Failed);
            error.ShouldContain("The script needs parameters (id), which the command line cannot ask for.");
            (code, _, error) = await Run(services, new RunRequest("Shop", "-"), "@accept who 'Your name'\nselect 1");
            code.ShouldBe(ScriptCommand.Failed);
            error.ShouldContain("The script asks for who, which the command line cannot ask for.");
            (code, _, error) = await Run(services, new RunRequest("Shop", "-"), "@pause wait\nselect 1");
            code.ShouldBe(ScriptCommand.Ok, error);
            (code, _, error) = await Run(services, new RunRequest("Shop", "-"), "!! echo hi");
            code.ShouldBe(ScriptCommand.Failed);
            error.ShouldContain("The connection is read-only"); // a statement it does not know may change something

            // On a production connection, a change needs a confirmation nobody can give: it is blocked.
            services.DataSources.Save(services.DataSources.FindByName("Shop")! with { ConnectionType = ConnectionTypes.Production });
            (code, _, error) = await Run(services, new RunRequest("Shop", "-") { AllowWrites = true }, $"insert into {schema}.t values (3)");
            code.ShouldBe(ScriptCommand.Failed);
            error.ShouldContain("Refused (needs confirmation): This statement changes data or structure.");
            services.DataSources.Save(services.DataSources.FindByName("Shop")! with { ConnectionType = ConnectionTypes.Development });
            (code, _, error) = await Run(services, new RunRequest("Shop", "-") { AllowDdl = true }, $"drop schema {schema} cascade");
            code.ShouldBe(ScriptCommand.Ok, error);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
