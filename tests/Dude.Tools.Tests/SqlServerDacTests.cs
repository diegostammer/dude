using Dude.Tools.SqlServer;
using Microsoft.Data.SqlClient;

namespace Dude.Tools.Tests;

[CollectionDefinition(Name)]
public sealed class SqlServerToolsCollection : ICollectionFixture<SqlServerTestServer>
{
    public const string Name = "SQL Server tools";
}

/// <summary>
/// DacFx against a real SQL Server: publishing projects with variables and deployment scripts, data-loss previews,
/// extracting dacpacs and projects, registering data-tier applications, BACPAC export and import, copying databases
/// with their logins, schema comparison and the upgrade assessment.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerDacTests(SqlServerTestServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Server => server.ConnectionString();

    private static void Write(SqlProject project, string relative, string text)
    {
        var path = project.PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static async Task<string> BuildAsync(SqlProject project, TempFolder temp)
    {
        var result = await SqlProjectBuilder.BuildAsync(project, new DacFxLibrary(temp["vendor"]), Ct);
        result.Succeeded.ShouldBeTrue(string.Join("\n", result.Problems));
        return result.Dacpac!;
    }

    [Fact]
    [Feature("COLB-0003", "CMPR-0006", "CMPR-0083", "CMPR-0084", "CMPR-0085")]
    public async Task A_project_is_previewed_and_published_with_variables_and_data_loss_is_blocked_unless_allowed()
    {
        using var temp = new TempFolder();
        var database = $"pub_{Guid.NewGuid():N}"[..12];
        try
        {
            var project = SqlProject.Create(temp["Shop"], "Shop", SqlPlatform.ForMajorVersion(server.Major));
            project.Variables.Add(new SqlCmdVariable("Env", "dev"));
            project.PostDeploy = "Scripts/Post.sql";
            project.Save();
            Write(project, "dbo/Tables/Orders.sql", "CREATE TABLE dbo.Orders (Id INT NOT NULL PRIMARY KEY, Note NVARCHAR(100) NULL);");
            Write(project, "Scripts/Post.sql", "IF NOT EXISTS (SELECT 1 FROM dbo.Orders) INSERT INTO dbo.Orders VALUES (1, N'$(Env)');");
            var dacpac = await BuildAsync(project, temp);

            // A new database: the preview creates it, publishing runs the post-deployment script with the variable.
            var options = new SqlDeployOptions();
            options.Variables["Env"] = "prod";
            var preview = await DacTasks.PreviewAsync(dacpac, Server, database, options, Ct);
            preview.Script.ShouldContain("CREATE TABLE [dbo].[Orders]");
            preview.Operations.ShouldContain(o => o.StartsWith("Create", StringComparison.Ordinal) && o.Contains("[dbo].[Orders]", StringComparison.Ordinal));
            var messages = new List<string>();
            await DacTasks.DeployAsync(dacpac, Server, database, options, new SyncProgress(messages.Add), Ct);
            messages.ShouldNotBeEmpty();
            (await server.ScalarAsync("SELECT Note FROM dbo.Orders", database)).ShouldBe("prod");

            // Dropping a column with rows: the preview warns, publishing stops unless data loss is allowed.
            Write(project, "dbo/Tables/Orders.sql", "CREATE TABLE dbo.Orders (Id INT NOT NULL PRIMARY KEY);");
            dacpac = await BuildAsync(project, temp);
            var loss = await DacTasks.PreviewAsync(dacpac, Server, database, options, Ct);
            loss.Alerts.ShouldContain(a => a.IsDataLoss);
            loss.Alerts.ShouldContain(a => a.Text.Contains("Note", StringComparison.Ordinal));
            await Should.ThrowAsync<Exception>(() => DacTasks.DeployAsync(dacpac, Server, database, options, cancellationToken: Ct));
            (await server.ScalarAsync("SELECT COL_LENGTH('dbo.Orders', 'Note')", database)).ShouldNotBeNull();
            options.Set("BlockOnPossibleDataLoss", false);
            await DacTasks.DeployAsync(dacpac, Server, database, options, cancellationToken: Ct);
            (await server.ScalarAsync("SELECT COL_LENGTH('dbo.Orders', 'Note')", database)).ShouldBeNull();
        }
        finally
        {
            await server.DropDatabaseAsync(database);
        }
    }

    [Fact]
    [Feature("CMPR-0082", "COLB-0002", "CMPR-0005")]
    public async Task Databases_are_extracted_into_dacpacs_and_projects_and_registered_as_data_tier_applications()
    {
        using var temp = new TempFolder();
        var database = await server.NewDatabaseAsync("ext", """
            CREATE TABLE dbo.Customers (Id INT NOT NULL PRIMARY KEY, Name NVARCHAR(40) NOT NULL);
            INSERT INTO dbo.Customers VALUES (1, N'Ada');
            GO
            CREATE VIEW dbo.Names AS SELECT Name FROM dbo.Customers;
            GO
            CREATE SCHEMA sales;
            GO
            CREATE PROCEDURE sales.Touch AS SELECT 1;
            """);
        var copy = database + "_c";
        try
        {
            await DacTasks.ExtractAsync(Server, database, temp["schema.dacpac"], "Ext", new Version(1, 2), cancellationToken: Ct);
            DacTasks.Inspect(temp["schema.dacpac"]).Version.ShouldBe("1.2");
            await DacTasks.ExtractAsync(Server, database, temp["data.dacpac"], "Ext", new Version(1, 0), withData: true, cancellationToken: Ct);
            await DacTasks.DeployAsync(temp["data.dacpac"], Server, copy, new SqlDeployOptions(), cancellationToken: Ct);
            (await server.ScalarAsync("SELECT Name FROM dbo.Customers", copy)).ShouldBe("Ada");

            var project = await DacTasks.ExtractProjectAsync(Server, database, temp["Ext"], "Ext", SqlPlatform.Default, cancellationToken: Ct);
            project.SqlFiles().ShouldContain("dbo/Tables/Customers.sql");
            project.SqlFiles().ShouldContain("dbo/Views/Names.sql");
            project.SqlFiles().ShouldContain("sales/StoredProcedures/Touch.sql");
            await BuildAsync(project, temp);
            await Should.ThrowAsync<IOException>(() => DacTasks.ExtractProjectAsync(Server, database, temp["Ext"], "Ext", SqlPlatform.Default, cancellationToken: Ct));

            // Registering the database as a data-tier application, and removing the registration.
            await DacTasks.RegisterAsync(Server, database, database + "_app", new Version(2, 0), "test", Ct);
            var registered = await DacTasks.RegisteredAsync(Server, Ct);
            var app = registered.Single(r => r.Name == database + "_app");
            (app.Database, app.Version, app.Description).ShouldBe((database, "2.0", "test"));
            await DacTasks.UnregisterAsync(Server, database, Ct);
            (await DacTasks.RegisteredAsync(Server, Ct)).ShouldNotContain(r => r.Name == database + "_app");
            await DacTasks.RegisterAsync(Server, database, database + "_bare", new Version(1, 0), null, Ct);
            (await DacTasks.RegisteredAsync(Server, Ct)).Single(r => r.Name == database + "_bare").Description.ShouldBeNull();
            await DacTasks.UnregisterAsync(Server, database, Ct);
        }
        finally
        {
            await server.DropDatabaseAsync(database);
            await server.DropDatabaseAsync(copy);
        }
    }

    [Fact]
    [Feature("CMPR-0085", "XFER-0048")]
    public async Task Bacpacs_carry_data_into_new_databases_and_copies_bring_their_logins()
    {
        using var temp = new TempFolder();
        var login = $"dude_{Guid.NewGuid():N}"[..13];
        var database = await server.NewDatabaseAsync("bac", $"""
            CREATE TABLE dbo.Items (Id INT NOT NULL PRIMARY KEY, Name NVARCHAR(40) NOT NULL);
            INSERT INTO dbo.Items VALUES (1, N'pen'), (2, N'ink');
            GO
            CREATE LOGIN [{login}] WITH PASSWORD = 'Login-pass-2026', CHECK_POLICY = OFF;
            GO
            CREATE USER [{login}] FOR LOGIN [{login}];
            """);
        var imported = database + "_i";
        var copied = database + "_c";
        try
        {
            await DacTasks.ExportBacpacAsync(Server, database, temp["db.bacpac"], cancellationToken: Ct);
            await DacTasks.ImportBacpacAsync(temp["db.bacpac"], Server, imported, cancellationToken: Ct);
            (await server.ScalarAsync("SELECT COUNT(*) FROM dbo.Items", imported)).ShouldBe(2);

            // A copy on the same server: the login is already there.
            (await DacTasks.CopyDatabaseAsync(Server, database, Server, copied, temp["work"], logins: true, cancellationToken: Ct)).ShouldBeEmpty();
            (await server.ScalarAsync("SELECT STRING_AGG(Name, ',') WITHIN GROUP (ORDER BY Id) FROM dbo.Items", copied)).ShouldBe("pen,ink");
            Directory.GetFiles(temp["work"]).ShouldBeEmpty();
            await server.DropDatabaseAsync(copied);
            (await DacTasks.CopyDatabaseAsync(Server, database, Server, copied, temp["work"], logins: false, cancellationToken: Ct)).ShouldBeEmpty();

            // A server without the login gets it with the same SID and password, so the copied user maps to it.
            var logins = await DacTasks.ReadLoginsAsync(Server, database, Ct);
            logins.Select(l => l.Name).ShouldBe([login]);
            await server.ExecuteAsync($"DROP USER [{login}]", imported);
            await server.ExecuteAsync($"DROP USER [{login}]", copied);
            await server.ExecuteAsync($"DROP USER [{login}]", database);
            await DropLoginAsync(login);
            (await DacTasks.CreateLoginsAsync(Server, logins, Ct)).ShouldBe([login]);
            await using var connection = new SqlConnection(new SqlConnectionStringBuilder(Server) { UserID = login, Password = "Login-pass-2026" }.ConnectionString);
            await connection.OpenAsync(Ct);
        }
        finally
        {
            await server.DropDatabaseAsync(database);
            await server.DropDatabaseAsync(imported);
            await server.DropDatabaseAsync(copied);
            await DropLoginAsync(login);
        }
    }

    [Fact]
    [Feature("CMPR-0001", "CMPR-0002", "CMPR-0003", "CMPR-0004", "CMPR-0086", "CMPR-0087", "CMPR-0006")]
    public async Task Schemas_are_compared_excluded_scripted_applied_and_saved_as_scmp()
    {
        using var temp = new TempFolder();
        var source = await server.NewDatabaseAsync("src", """
            CREATE TABLE dbo.Customers (Id INT NOT NULL PRIMARY KEY, Name NVARCHAR(40) NOT NULL, Email NVARCHAR(80) NULL);
            GO
            CREATE VIEW dbo.Names AS SELECT Name FROM dbo.Customers;
            GO
            CREATE ROLE Auditors;
            """);
        var target = await server.NewDatabaseAsync("tgt", """
            CREATE TABLE dbo.Customers (Id INT NOT NULL PRIMARY KEY, Name NVARCHAR(20) NULL);
            CREATE TABLE dbo.Legacy (Id INT NOT NULL);
            INSERT INTO dbo.Legacy VALUES (1);
            """);
        try
        {
            var comparison = new SqlSchemaComparison(new SqlEndpoint(SqlEndpointKind.Database, server.ConnectionString(source)), new SqlEndpoint(SqlEndpointKind.Database, server.ConnectionString(target)));
            comparison.Source.Display.ShouldBe($"{server.Host},{server.Port}/{source}");
            comparison.Source.Database.ShouldBe(source);
            await Should.ThrowAsync<InvalidOperationException>(() => comparison.ScriptAsync(target, Ct));
            Should.Throw<InvalidOperationException>(() => comparison.Include(new SqlDifference(0, "x", "Table", "dbo", SqlChange.Add, string.Empty, string.Empty), true));
            await comparison.CompareAsync(Ct);
            comparison.Errors.ShouldBeEmpty();
            comparison.Warnings.ShouldContain(w => w.Contains("[dbo].[Legacy]", StringComparison.Ordinal));
            comparison.Differences.Select(d => $"{d.Type} {d.Name} {d.Change}").ShouldBe(
                ["Table [dbo].[Customers] Change", "Table [dbo].[Legacy] Delete", "View [dbo].[Names] Add", "Role [Auditors] Add"], ignoreOrder: true);
            comparison.Differences.Single(d => d.Type == "Role").Schema.ShouldBeEmpty();
            var legacy = comparison.Differences.Single(d => d.Name == "[dbo].[Legacy]");
            legacy.Schema.ShouldBe("dbo");
            legacy.TargetScript.ShouldContain("CREATE TABLE [dbo].[Legacy]");
            legacy.SourceScript.ShouldBeEmpty();

            // The drop of a table with rows is a data-loss warning; excluded, it leaves the script.
            var script = await comparison.ScriptAsync(target, Ct);
            script.Script.ShouldContain("DROP TABLE [dbo].[Legacy]");
            script.Alerts.ShouldContain(a => a.IsDataLoss && a.Text.Contains("Legacy", StringComparison.Ordinal));
            comparison.Include(legacy, false).ShouldBeTrue();
            legacy.Included.ShouldBeFalse();
            (await comparison.ScriptAsync(target, Ct)).Script.ShouldNotContain("[dbo].[Legacy]");

            // Saved and read back: sides, options and the exclusions, without the password.
            comparison.Include(comparison.Differences.Single(d => d.Type == "Role"), false).ShouldBeTrue();
            comparison.Options.Set("IgnoreColumnOrder", true);
            var scmp = temp["compare" + SqlSchemaComparison.Extension];
            comparison.Save(scmp);
            File.ReadAllText(scmp).ShouldNotContain(SqlServerTestServer.SaPassword);
            var loaded = SqlSchemaComparison.Load(scmp);
            loaded.Source.Kind.ShouldBe(SqlEndpointKind.Database);
            loaded.Source.Database.ShouldBe(source);
            loaded.Options.Get("IgnoreColumnOrder").ShouldBeTrue();
            loaded.Source = new SqlEndpoint(SqlEndpointKind.Database, server.ConnectionString(source));
            loaded.Target = new SqlEndpoint(SqlEndpointKind.Database, server.ConnectionString(target));
            await loaded.CompareAsync(Ct);
            loaded.Differences.Single(d => d.Name == "[dbo].[Legacy]").Included.ShouldBeFalse();
            loaded.Differences.Single(d => d.Type == "Role").Included.ShouldBeFalse();
            loaded.Include(loaded.Differences.Single(d => d.Name == "[dbo].[Legacy]"), true).ShouldBeTrue();
            await loaded.CompareAsync(Ct);
            loaded.Differences.Single(d => d.Name == "[dbo].[Legacy]").Included.ShouldBeTrue("the file's exclusion applies to the first comparison only");

            // Dropping the table that has rows is refused, and nothing changes.
            (await loaded.ApplyAsync(Ct)).ShouldContain(e => e.Contains("Rows were detected", StringComparison.Ordinal));

            // Applied to the target: only the excluded table still differs.
            (await comparison.ApplyAsync(Ct)).ShouldBeEmpty();
            await comparison.CompareAsync(Ct);
            comparison.Differences.Select(d => d.Name).ShouldBe(["[Auditors]", "[dbo].[Legacy]"], ignoreOrder: true);
            comparison.Differences.ShouldAllBe(d => !d.Included, "excluded differences stay excluded when comparing again");

            // Leaving out tables hides their differences.
            comparison.Options.ExcludedTypes.Add("Tables");
            await comparison.CompareAsync(Ct);
            comparison.Differences.Select(d => d.Type).ShouldBe(["Role"]);
        }
        finally
        {
            await server.DropDatabaseAsync(source);
            await server.DropDatabaseAsync(target);
        }
    }

    [Fact]
    [Feature("CMPR-0001", "CMPR-0003", "COLB-0070")]
    public async Task Projects_and_dacpacs_compare_with_databases_and_changes_update_the_project_files()
    {
        using var temp = new TempFolder();
        var database = await server.NewDatabaseAsync("prj", """
            CREATE TABLE dbo.Customers (Id INT NOT NULL PRIMARY KEY, Name NVARCHAR(40) NOT NULL, Phone VARCHAR(20) NULL);
            GO
            CREATE PROCEDURE dbo.Touch AS SELECT 1;
            """);
        try
        {
            var project = SqlProject.Create(temp["App"], "App", SqlPlatform.Default);
            Write(project, "dbo/Tables/Customers.sql", "CREATE TABLE dbo.Customers (Id INT NOT NULL PRIMARY KEY, Name NVARCHAR(40) NOT NULL);");
            var dacpac = await BuildAsync(project, temp);

            // The dacpac against the database.
            var fromDacpac = new SqlSchemaComparison(new SqlEndpoint(SqlEndpointKind.Dacpac, dacpac), new SqlEndpoint(SqlEndpointKind.Database, server.ConnectionString(database)));
            fromDacpac.Source.Display.ShouldBe("App.dacpac");
            fromDacpac.Source.Database.ShouldBeNull();
            await fromDacpac.CompareAsync(Ct);
            fromDacpac.Differences.Select(d => $"{d.Name} {d.Change}").ShouldBe(["[dbo].[Customers] Change", "[dbo].[Touch] Delete"], ignoreOrder: true);
            Should.Throw<InvalidOperationException>(() => new SqlSchemaComparison(new SqlEndpoint(SqlEndpointKind.Database, server.ConnectionString(database)), new SqlEndpoint(SqlEndpointKind.Dacpac, dacpac)).ApplyAsync(Ct));

            // The database into the project: the files follow the database.
            var intoProject = new SqlSchemaComparison(new SqlEndpoint(SqlEndpointKind.Database, server.ConnectionString(database)), new SqlEndpoint(SqlEndpointKind.Project, project.FilePath));
            await intoProject.CompareAsync(Ct);
            intoProject.Differences.Count.ShouldBe(2);
            (await intoProject.ApplyAsync(Ct)).ShouldBeEmpty();
            File.ReadAllText(project.PathOf("dbo/Tables/Customers.sql")).ShouldContain("Phone");
            project.SqlFiles().ShouldContain(f => f.EndsWith("Touch.sql", StringComparison.Ordinal));
            await intoProject.CompareAsync(Ct);
            intoProject.Differences.ShouldBeEmpty();

            // A project that does not build cannot be scripted, and one DUDE may not write to says why.
            var broken = SqlProject.Create(temp["Broken"], "Broken", SqlPlatform.Default);
            Write(broken, "dbo/X.sql", "CREATE TABLE dbo.X (Id INT NOT NULL, CONSTRAINT FK FOREIGN KEY (Id) REFERENCES dbo.Missing (Id));");
            Write(broken, "dbo/V.sql", "CREATE VIEW dbo.V AS SELECT Nope FROM dbo.Missing;");
            Write(broken, "dbo/Bad.sql", "CREATE TABLE (;");
            var fromBroken = new SqlSchemaComparison(new SqlEndpoint(SqlEndpointKind.Project, broken.FilePath), new SqlEndpoint(SqlEndpointKind.Database, server.ConnectionString(database)));
            await fromBroken.CompareAsync(Ct);
            (await Should.ThrowAsync<InvalidOperationException>(() => fromBroken.ScriptAsync(database, Ct))).Message.ShouldContain("not possible");
            if (!OperatingSystem.IsWindows())
            {
                var locked = SqlProject.Create(temp["Locked"], "Locked", SqlPlatform.Default);
                var intoLocked = new SqlSchemaComparison(new SqlEndpoint(SqlEndpointKind.Database, server.ConnectionString(database)), new SqlEndpoint(SqlEndpointKind.Project, locked.FilePath));
                await intoLocked.CompareAsync(Ct);
                File.SetUnixFileMode(locked.Folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                try
                {
                    (await intoLocked.ApplyAsync(Ct)).ShouldHaveSingleItem().ShouldContain("denied");
                }
                finally
                {
                    File.SetUnixFileMode(locked.Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }

            // A dacpac cannot be changed.
            var intoDacpac = new SqlSchemaComparison(new SqlEndpoint(SqlEndpointKind.Database, server.ConnectionString(database)), new SqlEndpoint(SqlEndpointKind.Dacpac, dacpac));
            await intoDacpac.CompareAsync(Ct);
            (await intoDacpac.ApplyAsync(Ct)).ShouldNotBeEmpty();

            // A saved comparison of a project and a dacpac reads back as such.
            var scmp = temp["p.scmp"];
            intoDacpac.Source = new SqlEndpoint(SqlEndpointKind.Project, project.FilePath);
            intoDacpac.Save(scmp);
            var loaded = SqlSchemaComparison.Load(scmp);
            (loaded.Source.Kind, loaded.Target.Kind).ShouldBe((SqlEndpointKind.Project, SqlEndpointKind.Dacpac));
            loaded.Target.Location.ShouldBe(dacpac);
            File.WriteAllText(scmp, "<SchemaComparison><Version>10</Version></SchemaComparison>");
            Should.Throw<InvalidDataException>(() => SqlSchemaComparison.Load(scmp));
            File.WriteAllText(scmp, "<SchemaComparison><SourceModelProvider><Other /></SourceModelProvider></SchemaComparison>");
            Should.Throw<InvalidDataException>(() => SqlSchemaComparison.Load(scmp));
        }
        finally
        {
            await server.DropDatabaseAsync(database);
        }
    }

    [Fact]
    [Feature("XFER-0050")]
    public async Task Upgrades_are_assessed_for_incompatible_objects_deprecated_code_types_and_the_level()
    {
        var database = await server.NewDatabaseAsync("asm", """
            ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = 130;
            GO
            CREATE TABLE dbo.Notes (Id INT NOT NULL PRIMARY KEY, Body TEXT NULL, Memo NTEXT NULL, Picture IMAGE NULL);
            GO
            CREATE TABLE dbo.People (Id INT NOT NULL PRIMARY KEY) AS NODE;
            GO
            CREATE PROCEDURE dbo.Old AS BEGIN SET ROWCOUNT 10; SELECT 'x' = Id FROM dbo.Notes; SET ROWCOUNT 0; END;
            """);
        try
        {
            var issues = await UpgradeAssessment.AssessAsync(Server, database, SqlPlatform.Default, Ct);
            issues.ShouldContain(i => i.Kind == AssessmentKind.Deprecated && i.Code == "TYPE-TEXT" && i.Object == "[dbo].[Notes].[Body]" && i.Message.Contains("varchar(max)", StringComparison.Ordinal));
            issues.ShouldContain(i => i.Code == "TYPE-NTEXT" && i.Message.Contains("nvarchar(max)", StringComparison.Ordinal));
            issues.ShouldContain(i => i.Code == "TYPE-IMAGE" && i.Message.Contains("varbinary(max)", StringComparison.Ordinal));
            issues.ShouldContain(i => i.Code == "ROWCOUNT" && i.Object == "[dbo].[Old]");
            issues.ShouldContain(i => i.Code == "ALIAS");
            issues.ShouldContain(i => i.Kind == AssessmentKind.Setting && i.Message.Contains("130", StringComparison.Ordinal));

            // Graph tables do not exist before SQL Server 2017.
            var older = await UpgradeAssessment.AssessAsync(Server, database, SqlPlatform.All[0], Ct);
            older.ShouldContain(i => i.Kind == AssessmentKind.Incompatible, string.Join("\n", older));
            UpgradeAssessment.Incompatible("[dbo].[t]", "SQL", 71501, "m").ShouldBe(new AssessmentIssue(AssessmentKind.Incompatible, "[dbo].[t]", "SQL71501", "m"));
            UpgradeAssessment.Incompatible(null, "SQL", 1, "m").Object.ShouldBeEmpty("an error without a source");
        }
        finally
        {
            await server.DropDatabaseAsync(database);
        }
    }

    [Fact]
    [Feature("XFER-0050")]
    public void Deprecated_syntax_types_and_levels_are_found()
    {
        string Codes(string sql) => string.Join(",", UpgradeAssessment.Deprecated("m", sql).Select(i => i.Code));
        Codes("CREATE PROCEDURE p AS BEGIN EXEC sp_adduser 'x'; EXEC dbo.sp_mine; EXEC ('x'); DECLARE @p sysname = 'x'; EXEC @p; END").ShouldBe("PROC");
        Codes("CREATE PROCEDURE p AS BEGIN DBCC DBREINDEX ('t'); DBCC CHECKDB; END").ShouldBe("DBCC");
        Codes("CREATE PROCEDURE p AS BEGIN DECLARE @p VARBINARY(16); READTEXT t.c @p 0 1; WRITETEXT t.c @p 'x'; UPDATETEXT t.c @p 0 NULL 'x'; SELECT TEXTPTR(c), LEN(c) FROM t; END")
            .ShouldBe("TEXT,TEXT,TEXT,TEXT");
        Codes("CREATE VIEW v AS SELECT c FROM t WITH (NOLOCK) GROUP BY ALL c").ShouldBe("GROUPBYALL");
        Codes("CREATE VIEW v AS SELECT c FROM t GROUP BY c").ShouldBeEmpty();
        Codes("CREATE VIEW v AS SELECT c FROM t WITH (FASTFIRSTROW)").ShouldBe("PARSE", "removed syntax does not parse for the newest versions");
        Codes("CREATE VIEW v AS SELECT c AS [x], y = c FROM t").ShouldBeEmpty();
        UpgradeAssessment.Deprecated("m", "CREATE VIEW v AS SELECT FROM").Single().Code.ShouldBe("PARSE");
        UpgradeAssessment.Level("db", 90, SqlPlatform.All[0]).Single().Message.ShouldContain("100");
        UpgradeAssessment.Level("db", 130, SqlPlatform.All[0]).ShouldBeEmpty();
        UpgradeAssessment.Level("db", 130, SqlPlatform.All[1]).Single().Message.ShouldContain("140");
        UpgradeAssessment.Level("db", 140, SqlPlatform.All[2]).Single().Message.ShouldContain("150");
        UpgradeAssessment.Level("db", 150, SqlPlatform.All[3]).Single().Message.ShouldContain("160");
        UpgradeAssessment.Level("db", 160, SqlPlatform.All[5]).Single().Message.ShouldContain("170");
        DacTasks.Preview("SELECT 1", null).Alerts.ShouldBeEmpty();
        DacTasks.Preview("/* The column x is being dropped, data loss could occur. */ /* The column x is being dropped, data loss could occur. */", string.Empty)
            .Alerts.Single().Kind.ShouldBe("DataLoss");
        var report = DacTasks.Preview("SELECT 1", "<DeploymentReport xmlns=\"urn:x\"><Alerts><Alert><Issue /></Alert><Alert Name=\"DataIssue\"><Issue Value=\"rows\" /></Alert></Alerts><Operations><Operation><Item /></Operation></Operations></DeploymentReport>");
        report.Alerts.ShouldBe([new DeployAlert("Alert", string.Empty), new DeployAlert("DataIssue", "rows")]);
        report.Operations.ShouldBe([" "]);
        new DeployAlert("Other", "x").IsDataLoss.ShouldBeFalse();
        new DeployAlert("DataIssue", "x").IsDataLoss.ShouldBeTrue();
        DacTasks.Quote("a]b").ShouldBe("[a]]b]");
        DacTasks.WithDatabase("Data Source=x", "db").ShouldContain("Initial Catalog=db");
    }

    /// <summary>Drops a login, ending its sessions first.</summary>
    private Task DropLoginAsync(string login)
    {
        SqlConnection.ClearAllPools();
        return server.ExecuteAsync($"""
            DECLARE @kill nvarchar(max) = N'';
            SELECT @kill += N'KILL ' + CONVERT(nvarchar(10), session_id) + N';' FROM sys.dm_exec_sessions WHERE login_name = N'{login}';
            EXEC (@kill);
            IF SUSER_ID(N'{login}') IS NOT NULL DROP LOGIN [{login}];
            """);
    }

    /// <summary>Reports straight away (Progress would post to the thread pool).</summary>
    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}
