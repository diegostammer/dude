using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using DotNet.Testcontainers.Builders;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server schema comparison and data-tier tasks as a user does them: a project, a database or a .dacpac on each
/// side, differences grouped and left out, options and object types, the update script with its data-loss warnings,
/// the update applied to a database (asked first when rows could be lost) or to the project's files, comparisons saved
/// and reopened (.scmp); dacpacs extracted and deployed, databases registered as data-tier applications, BACPAC export
/// and import, a database copied with its logins, and the upgrade assessment.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerCompareUiTests(SqlServerTestServer server) : SqlServerUiTests(server)
{
    [AvaloniaFact]
    [Feature("CMPR-0001", "CONN-0068")]
    public async Task Databases_behind_an_ssh_bastion_are_compared_scripted_and_updated_through_the_tunnel()
    {
        // DacFx connects with the comparison's connection strings after the comparison opened them: the tunnel must stay.
        var ct = TestContext.Current.CancellationToken;
        var image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(Harness.RepoRoot, "tests", "Dude.Integration.Tests", "sshd"))
            .WithName("dude-test-sshd:2")
            .WithCleanUp(false)
            .Build();
        await image.CreateAsync(ct);
        await using var bastion = new ContainerBuilder(image)
            .WithName($"dude-test-ms-ssh-{Guid.NewGuid():N}"[..25])
            .WithPortBinding(22, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Server listening"))
            .Build();
        await bastion.StartAsync(ct);
        var left = await Server.NewDatabaseAsync("sshl", "CREATE TABLE dbo.Orders (Id INT NOT NULL PRIMARY KEY, Note NVARCHAR(40) NULL);");
        var right = await Server.NewDatabaseAsync("sshr", "CREATE TABLE dbo.Orders (Id INT NOT NULL PRIMARY KEY);");
        var (h, u, dialogs, direct) = Open();
        using var _ = h;
        try
        {
            h.Services.TrustHostKey = (_, _) => true;
            var source = h.Services.DataSources.Save(new DataSource
            {
                Name = "Behind",
                DriverId = "sqlserver",
                Host = Server.IpAddress,
                Port = 1433,
                User = "sa",
                PasswordSource = PasswordSource.Saved,
                Ssh = new SshSettings
                {
                    Enabled = true,
                    UseSshConfig = false,
                    Hops = [new SshHop { Host = bastion.Hostname, Port = bastion.GetMappedPublicPort(22), User = "tunnel", Auth = SshAuth.Password }],
                },
            });
            h.Services.Secrets.Set(source.SecretKey, SqlServerTestServer.SaPassword);
            h.Services.Secrets.Set(source.SshSecretKey(0), SshUi.SshPassword);

            var compare = h.ViewModel.OpenSqlCompare();
            foreach (var (side, database) in new[] { (T("SchemaCompare.Source"), left), (T("SchemaCompare.Target"), right) })
            {
                u.Pick(Format("SchemaCompare.SideKind", side), T("SchemaCompare.Live"));
                u.Pick(Format("SchemaCompare.SideSource", side), "Behind");
                u.TypeInto(Format("SchemaCompare.SideSchema", side), database);
            }

            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(compare);
            compare.StatusIsError.ShouldBeFalse(compare.Status);
            compare.SqlDifferences.Select(d => d.Name).ShouldBe(["[dbo].[Orders]"]);
            h.Services.Connections.SshTunnels.Count.ShouldBe(1, "the comparison keeps its tunnel");

            // The script and the update connect again, through the same tunnel.
            u.Click(u.Find<Button>(T("SqlPub.GenerateScript")));
            await Idle(compare);
            compare.Script.ShouldContain("[Note]");
            u.Click(u.Find<Button>(T("SqlCmp.Apply")));
            await Idle(compare);
            compare.Status.ShouldBe(T("SqlCmp.Applied"));
            (await Server.ScalarAsync("SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Orders') AND name = 'Note'", right)).ShouldBe(1);

            // Compared again: the new comparison's tunnel takes over; closing the tab closes it.
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(compare);
            compare.Status.ShouldBe(T("SchemaCompare.Same"));
            h.Services.Connections.SshTunnels.Count.ShouldBe(1);
            u.RunCommand("Cmd.Tunnels");
            var tunnels = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TunnelsViewModel>();
            u.Click(T("Tunnels.Refresh"));
            tunnels.Tunnels.ShouldHaveSingleItem().Target.ShouldBe($"{Server.IpAddress}:1433");
            h.ViewModel.Factory.CloseDockable(tunnels);

            // Saved, closed and opened again: the file names the tunnel's local port, the file beside it the data
            // source, which reconnects through a new tunnel.
            var scmp = Path.Combine(h.Root, "behind.scmp");
            dialogs.SaveAs.Enqueue(scmp);
            u.Click(u.Find<Button>(T("SqlCmp.Save")));
            await Idle(compare);
            File.ReadAllText(scmp).ShouldContain("127.0.0.1");
            h.ViewModel.Factory.CloseDockable(compare);
            await Until(() => h.Services.Connections.SshTunnels.Count == 0, "the comparison's tunnel to close");
            var reopened = await OpenScmp(h, u, scmp);
            reopened.Status.ShouldBe(Format("SqlCmp.Opened", scmp));
            (reopened.Left.Source?.Name, reopened.Left.Schema, reopened.Right.Source?.Name, reopened.Right.Schema).ShouldBe(("Behind", left, "Behind", right));
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(reopened);
            reopened.Status.ShouldBe(T("SchemaCompare.Same"));
            h.Services.Connections.SshTunnels.Count.ShouldBe(1, "compared through the tunnel again");
            h.ViewModel.Factory.CloseDockable(reopened);
            await Until(() => h.Services.Connections.SshTunnels.Count == 0, "the reopened comparison's tunnel to close");

            // A .scmp file from outside DUDE (no file beside it) gets the data source on the server it names.
            var plain = Path.Combine(h.Root, "plain.scmp");
            new SqlSchemaComparison(new SqlEndpoint(SqlEndpointKind.Database, Server.ConnectionString(left)), new SqlEndpoint(SqlEndpointKind.Database, Server.ConnectionString(right))).Save(plain);
            File.Exists(CompareSources(plain)).ShouldBeFalse();
            var outside = await OpenScmp(h, u, plain);
            outside.Status.ShouldBe(Format("SqlCmp.Opened", plain));
            (outside.Left.Source, outside.Left.Schema, outside.Right.Source, outside.Right.Schema).ShouldBe((direct, left, direct, right));
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(outside);
            outside.Status.ShouldBe(T("SchemaCompare.Same"));
            h.ViewModel.Factory.CloseDockable(outside);

            // The data source it was saved with is gone: each side says so and waits for the user's choice.
            h.Services.DataSources.Remove(source.Id, h.Services.Secrets);
            var orphan = await OpenScmp(h, u, scmp);
            orphan.StatusIsError.ShouldBeTrue();
            orphan.Status.ShouldBe(string.Join(Environment.NewLine, Format("SqlCmp.MissingSource", T("SchemaCompare.Source"), "Behind"), Format("SqlCmp.MissingSource", T("SchemaCompare.Target"), "Behind")));
            (orphan.Left.Source, orphan.Right.Source).ShouldBe((null, null));
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(orphan);
            orphan.Status.ShouldBe(T("SchemaCompare.NoSource"));

            // Saved again without data sources, the file beside it goes; chosen, the comparison runs.
            dialogs.SaveAs.Enqueue(scmp);
            u.Click(u.Find<Button>(T("SqlCmp.Save")));
            await Idle(orphan);
            File.Exists(CompareSources(scmp)).ShouldBeFalse(orphan.Status);
            foreach (var side in new[] { T("SchemaCompare.Source"), T("SchemaCompare.Target") })
            {
                u.Pick(Format("SchemaCompare.SideSource", side), "Ms");
            }

            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(orphan);
            orphan.Status.ShouldBe(T("SchemaCompare.Same"));
        }
        finally
        {
            await Server.DropDatabaseAsync(left);
            await Server.DropDatabaseAsync(right);
        }
    }

    private static string CompareSources(string scmp) => scmp + ".user";

    /// <summary>Opens a .scmp file as a user does (File, Open) and waits for its tab.</summary>
    private static async Task<SchemaCompareViewModel> OpenScmp(Harness h, User u, string scmp)
    {
        var before = h.ViewModel.Factory.ActiveDocument;
        u.RunCommand("Cmd.OpenFile");
        await u.AnswerPrompt(h, scmp);
        await Until(() => h.ViewModel.Factory.ActiveDocument is SchemaCompareViewModel open && open != before, "the comparison's tab");
        return (SchemaCompareViewModel)h.ViewModel.Factory.ActiveDocument!;
    }

    [AvaloniaFact]
    [Feature("CMPR-0001", "CMPR-0002", "CMPR-0003", "CMPR-0004", "CMPR-0005", "CMPR-0006", "CMPR-0086", "CMPR-0087", "CMPR-0088", "COLB-0004", "COLB-0070")]
    public async Task Projects_databases_and_dacpacs_are_compared_grouped_excluded_scripted_applied_and_saved()
    {
        var target = await Server.NewDatabaseAsync("cmp", """
            CREATE TABLE dbo.Orders (Id INT NOT NULL PRIMARY KEY, Note NVARCHAR(20) NULL);
            CREATE TABLE dbo.Legacy (Id INT NOT NULL);
            INSERT INTO dbo.Legacy VALUES (1);
            GO
            CREATE PROCEDURE dbo.Touch AS SELECT 1;
            """);
        var (h, u, dialogs, source) = Open();
        using var _ = h;
        try
        {
            var tool = ShowProjects(h, u);
            var project = SqlProject.Create(Path.Combine(h.Root, "Shop"), "Shop", SqlPlatform.ForMajorVersion(Server.Major));
            project.Connections.Add(new ProjectConnection(source.Id, target));
            project.Save();
            Directory.CreateDirectory(project.PathOf("Tables"));
            File.WriteAllText(project.PathOf("Tables/Orders.sql"), "CREATE TABLE dbo.Orders (Id INT NOT NULL PRIMARY KEY, Note NVARCHAR(100) NULL, Total INT NULL);");
            File.WriteAllText(project.PathOf("Tables/Items.sql"), "CREATE TABLE sales.Items (Id INT NOT NULL PRIMARY KEY);");
            File.WriteAllText(project.PathOf("Tables/Sales.sql"), "CREATE SCHEMA sales;");
            dialogs.Files.Enqueue([project.FilePath]);
            u.Click(u.Find<Button>(T("SqlProj.Open")));

            // The project against its connection's database.
            u.ChooseFromMenu(u.TreeRow("Shop"), T("SqlProj.Compare"));
            var compare = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SchemaCompareViewModel>();
            compare.IsSqlServer.ShouldBeTrue();
            compare.Left.Kind.Value.ShouldBe(SchemaSideKind.Project);
            compare.Right.Schema.ShouldBe(target);
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(compare);
            compare.StatusIsError.ShouldBeFalse(compare.Status);
            compare.SqlDifferences.Select(d => $"{d.Action} {d.Type} {d.Name}").ShouldBe(
            [
                $"{T("SqlCmp.Action.Delete")} Procedure [dbo].[Touch]", $"{T("SqlCmp.Action.Add")} Schema [sales]",
                $"{T("SqlCmp.Action.Change")} Table [dbo].[Orders]", $"{T("SqlCmp.Action.Delete")} Table [dbo].[Legacy]", $"{T("SqlCmp.Action.Add")} Table [sales].[Items]",
            ], ignoreOrder: true);
            compare.SqlDifferences.Single(d => d.Type == "Schema").Schema.ShouldBe(T("SqlCmp.NoSchema"));
            u.Pick(T("Table.GroupBy"), T("Design.Template.schema"));
            compare.SqlDifferenceView.GroupDescriptions.Count.ShouldBe(1);
            u.Pick(T("Table.GroupBy"), T("SchemaCompare.Kind"));
            u.Pick(T("Table.GroupBy"), T("SqlCmp.GroupNone"));
            compare.SqlDifferenceView.GroupDescriptions.ShouldBeEmpty();
            var grid = u.Find<DataGrid>(T("SqlCmp.Grid"));
            var legacy = compare.SqlDifferences.Single(d => d.Name == "[dbo].[Legacy]");
            var row = compare.SqlDifferences.IndexOf(legacy);
            u.ClickCell(grid, row, T("SchemaCompare.Name"));
            compare.TargetDefinition.ShouldContain("CREATE TABLE [dbo].[Legacy]");
            compare.SourceDefinition.ShouldBeEmpty();
            u.Click(u.Find<TextBox>(T("SqlCmp.TargetDefinition")));
            u.Click(u.Find<TextBox>(T("SqlCmp.SourceDefinition")));
            h.Screenshot("sqlserver-schema-compare");

            // The script drops the table with rows: a data-loss warning; left out, the table stays.
            u.Click(u.Find<Button>(T("SqlPub.GenerateScript")));
            await Idle(compare);
            compare.Script.ShouldContain("DROP TABLE [dbo].[Legacy]");
            compare.Status!.ShouldStartWith(T("SqlCmp.DataLoss"));
            u.Check(Format("SqlCmp.IncludeOne", "[dbo].[Legacy]"), false);
            legacy.Included.ShouldBeFalse();
            u.Click(u.Find<Button>(T("SqlPub.GenerateScript")));
            await Idle(compare);
            compare.Script.ShouldNotContain("[dbo].[Legacy]");
            compare.Status!.ShouldNotContain("[dbo].[Legacy]"); // the widened Orders.Note column still warns
            u.Click(u.Find<TabItem>(T("SchemaCompare.ReportTab")));
            compare.Report.ShouldContain("[sales].[Items]");

            // Narrowing the column is a data issue the user is asked about: no, then yes.
            u.Click(u.Find<TabItem>(T("SchemaCompare.Differences")));
            File.WriteAllText(project.PathOf("Tables/Orders.sql"), "CREATE TABLE dbo.Orders (Id INT NOT NULL PRIMARY KEY, Total INT NULL);");
            await Server.ExecuteAsync("INSERT INTO dbo.Orders VALUES (1, N'x')", target);
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(compare);
            u.Click(u.Find<Button>(T("SqlCmp.Apply")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the data-loss question");
            u.Click(u.Find<Button>(T("Common.No")));
            await Idle(compare);
            compare.Status.ShouldBe(T("SqlCmp.NotApplied"));
            u.Click(u.Find<Button>(T("SqlCmp.Apply")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the data-loss question");
            u.Click(u.Find<Button>(T("Common.Yes")));
            await Idle(compare);
            compare.Status.ShouldBe(T("SqlCmp.Applied"), compare.Status);
            (await Server.ScalarAsync("SELECT COL_LENGTH('dbo.Orders', 'Note')", target)).ShouldBeNull();
            (await Server.ScalarAsync("SELECT COUNT(*) FROM dbo.Legacy", target)).ShouldBe(1);

            // An update the server refuses (a unique index over duplicate rows) is reported as an error.
            await Server.ExecuteAsync("CREATE TABLE dbo.Dup (Id INT NOT NULL); INSERT INTO dbo.Dup VALUES (1), (1);", target);
            File.WriteAllText(project.PathOf("Tables/Dup.sql"), "CREATE TABLE dbo.Dup (Id INT NOT NULL);");
            File.WriteAllText(project.PathOf("Tables/DupIndex.sql"), "CREATE UNIQUE INDEX IX_Dup ON dbo.Dup (Id);");
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(compare);
            compare.SqlDifferences.Count.ShouldBeGreaterThan(1, "the index as well as the table left out");
            u.Check(Format("SqlCmp.IncludeOne", "[dbo].[Legacy]"), false); // its rows stay
            u.Click(u.Find<Button>(T("SqlCmp.Apply")));
            await Idle(compare);
            compare.StatusIsError.ShouldBeTrue(compare.Status);
            (await Server.ScalarAsync("SELECT COUNT(*) FROM sys.indexes WHERE name = 'IX_Dup'", target)).ShouldBe(0);
            File.Delete(project.PathOf("Tables/Dup.sql"));
            File.Delete(project.PathOf("Tables/DupIndex.sql"));
            await Server.ExecuteAsync("DROP TABLE dbo.Dup", target);

            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(compare);
            compare.SqlDifferences.Select(d => d.Name).ShouldBe(["[dbo].[Legacy]"]);

            // Options: a switch and an object type left out.
            u.Click(u.Find<TabItem>(T("DataSource.Options")));
            u.Find<ListBox>(T("SqlCmp.OptionsList")).ScrollIntoView(compare.OptionRows.First(o => o.Name == "IgnoreColumnOrder"));
            Harness.Pump();
            u.Check("IgnoreColumnOrder");
            var shortest = compare.OptionRows.MinBy(o => o.Name.Length)!;
            var was = shortest.Value;
            ClickRow(u, T("SqlCmp.OptionsList"), shortest);
            shortest.Value.ShouldBe(was);
            var type = compare.TypeRows.MinBy(t => t.Name.Length)!;
            var excluded = type.Excluded;
            ClickRow(u, T("SqlCmp.ExcludedTypes"), type);
            type.Excluded.ShouldBe(excluded);
            compare.DacOptions.Get("IgnoreColumnOrder").ShouldBeTrue();
            u.Find<ListBox>(T("SqlCmp.ExcludedTypes")).ScrollIntoView(compare.TypeRows.First(t => t.Name == "Tables"));
            Harness.Pump();
            u.Check("Tables");
            u.Click(u.Find<TabItem>(T("SchemaCompare.Differences")));
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(compare);
            compare.SqlDifferences.ShouldBeEmpty();
            compare.Status.ShouldBe(T("SchemaCompare.Same"));
            u.Click(u.Find<TabItem>(T("DataSource.Options")));
            u.Find<ListBox>(T("SqlCmp.ExcludedTypes")).ScrollIntoView(compare.TypeRows.First(t => t.Name == "Tables"));
            Harness.Pump();
            u.Check("Tables", false);
            u.Click(u.Find<TabItem>(T("SchemaCompare.Differences")));
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(compare);
            u.Check(Format("SqlCmp.IncludeOne", "[dbo].[Legacy]"), false);

            // Saved in the project folder: the tree shows it, a double click opens it again.
            var scmp = project.PathOf("Shop" + SqlSchemaComparison.Extension);
            dialogs.SaveAs.Enqueue(scmp);
            u.Click(u.Find<Button>(T("SqlCmp.Save")));
            File.ReadAllText(scmp).ShouldNotContain(SqlServerTestServer.SaPassword);
            dialogs.Files.Enqueue([project.FilePath]);
            ShowProjects(h, u);
            u.Click(u.Find<Button>(T("SqlProj.Open")));
            u.DoubleClick(u.TreeRow("Shop" + SqlSchemaComparison.Extension));
            var reopened = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SchemaCompareViewModel>();
            reopened.ShouldNotBe(compare);
            reopened.Left.Kind.Value.ShouldBe(SchemaSideKind.Project);
            reopened.Right.Source.ShouldBe(source);
            reopened.Right.Schema.ShouldBe(target);
            reopened.DacOptions.Get("IgnoreColumnOrder").ShouldBeTrue();
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(reopened);
            reopened.SqlDifferences.Single().Included.ShouldBeFalse("the left-out table stays left out");

            // The database into the project: its files follow, the tree too.
            u.Pick(Format("SchemaCompare.SideKind", T("SchemaCompare.Source")), T("SchemaCompare.Live"));
            u.Pick(Format("SchemaCompare.SideSource", T("SchemaCompare.Source")), "Ms");
            u.TypeInto(Format("SchemaCompare.SideSchema", T("SchemaCompare.Source")), target);
            u.Pick(Format("SchemaCompare.SideKind", T("SchemaCompare.Target")), T("SqlCmp.Project"));
            dialogs.Files.Enqueue([project.FilePath]);
            u.Click(u.Find<Button>(Format("SchemaCompare.SideBrowse", T("SchemaCompare.Target"))));
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(reopened);
            reopened.StatusIsError.ShouldBeFalse(reopened.Status);
            foreach (var difference in reopened.SqlDifferences.Where(d => !d.Included))
            {
                difference.Included = true;
            }

            u.Click(u.Find<Button>(T("SqlCmp.Apply")));
            await Idle(reopened);
            reopened.Status.ShouldBe(T("SqlCmp.Applied"), reopened.Status);
            File.Exists(project.PathOf("dbo/Tables/Legacy.sql")).ShouldBeTrue();
            ShowProjects(h, u);
            u.Open("dbo");
            u.TreeRow("Tables");

            // A dacpac target cannot be updated; a side without its file or database stops the comparison.
            var dacpac = Path.Combine(h.Root, "x.dacpac");
            await DacTasks.ExtractAsync(Server.ConnectionString(target), target, dacpac, "x", new Version(1, 0), cancellationToken: TestContext.Current.CancellationToken);
            u.Pick(Format("SchemaCompare.SideKind", T("SchemaCompare.Target")), T("Dac.DacpacFile"));
            u.TypeInto(Format("SchemaCompare.SideFile", T("SchemaCompare.Target")), dacpac);
            u.Click(u.Find<Button>(T("SqlCmp.Apply")));
            reopened.Status.ShouldBe(T("SqlCmp.CompareFirst"));
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(reopened);
            u.Click(u.Find<Button>(T("SqlCmp.Apply")));
            await Idle(reopened);
            reopened.StatusIsError.ShouldBeTrue();
            u.TypeInto(Format("SchemaCompare.SideFile", T("SchemaCompare.Target")), " ");
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Idle(reopened);
            reopened.Status.ShouldBe(T("SqlCmp.Incomplete"));

            // Comparisons open from a file too; a broken one is reported.
            dialogs.Files.Enqueue([scmp]);
            u.Click(u.Find<Button>(T("SqlCmp.Open")));
            reopened.Status.ShouldBe(Format("SqlCmp.Opened", scmp));
            File.WriteAllText(Path.Combine(h.Root, "broken.scmp"), "<SchemaComparison />");
            dialogs.Files.Enqueue([Path.Combine(h.Root, "broken.scmp")]);
            u.Click(u.Find<Button>(T("SqlCmp.Open")));
            reopened.StatusIsError.ShouldBeTrue();
            u.RunCommand("Cmd.OpenFile");
            await u.AnswerPrompt(h, scmp);
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SchemaCompareViewModel>().ShouldNotBe(reopened);

            // A comparison not yet run is saved from its sides.
            var fresh = h.ViewModel.OpenSqlCompare();
            fresh.Left.Kind = fresh.Left.Kinds[1];
            fresh.Left.File = dacpac;
            fresh.Right.Schema = target;
            dialogs.SaveAs.Enqueue(Path.Combine(h.Root, "fresh.scmp"));
            u.Click(u.Find<Button>(T("SqlCmp.Save")));
            await Idle(fresh);
            File.Exists(Path.Combine(h.Root, "fresh.scmp")).ShouldBeTrue(fresh.Status);
            u.Click(u.Find<Button>(T("SqlCmp.Save"))); // cancelled
            u.Click(u.Find<Button>(T("SqlCmp.Open"))); // cancelled
            u.Click(u.Find<Button>(Format("SchemaCompare.SideBrowse", T("SchemaCompare.Source")))); // cancelled
            fresh.Left.File.ShouldBe(dacpac);
            tool.Roots.Count.ShouldBe(1);
        }
        finally
        {
            await Server.DropDatabaseAsync(target);
        }
    }

    [AvaloniaFact]
    [Feature("CMPR-0082", "CMPR-0083", "CMPR-0084", "CMPR-0085", "XFER-0048", "XFER-0050", "XFER-0001", "IOEX-0085", "IOEX-0086")]
    public async Task Dacpacs_and_bacpacs_registrations_copies_and_upgrade_assessments_run_from_the_data_tier_tab()
    {
        var login = $"dude_{Guid.NewGuid():N}"[..13];
        var database = await Server.NewDatabaseAsync("dac", $"""
            ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = 130;
            GO
            CREATE TABLE dbo.Items (Id INT NOT NULL PRIMARY KEY, Body TEXT NULL);
            INSERT INTO dbo.Items VALUES (1, 'pen');
            GO
            CREATE PROCEDURE dbo.Old AS BEGIN SET ROWCOUNT 1; SELECT Id FROM dbo.Items; END;
            GO
            CREATE LOGIN [{login}] WITH PASSWORD = 'Login-pass-2026', CHECK_POLICY = OFF;
            GO
            CREATE USER [{login}] FOR LOGIN [{login}];
            """);
        var (deployed, imported, copied) = (database + "_d", database + "_i", database + "_c");
        var (h, u, dialogs, _) = Open();
        using var _h = h;
        try
        {
            ShowProjects(h, u);
            u.Click(u.Find<Button>(T("Dac.Title")));
            var dac = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlDacViewModel>();
            u.Pick(T("Console.DataSource"), "Ms");

            // Nothing to work on yet.
            u.Click(u.Find<Button>(T("Dac.Extract")));
            dac.Status.ShouldBe(T("SqlTools.NoTarget"));
            u.TypeInto(T("DataSource.Database"), database);
            u.Click(u.Find<Button>(T("Dac.Extract")));
            await Idle(dac);
            dac.Status.ShouldBe(T("Dac.NoFile"));

            // Extracted with its data, at a version.
            var dacpac = Path.Combine(h.Root, database + ".dacpac");
            dialogs.SaveAs.Enqueue(dacpac);
            u.Click(u.Find<Button>(T("Dac.SaveDacpacAs")));
            u.Click(u.Find<Button>(T("Dac.SaveDacpacAs"))); // cancelled: the file stays
            dac.DacpacFile.ShouldBe(dacpac);
            u.TypeInto(T("Dac.DacpacFile"), dacpac);
            u.TypeInto(T("Properties.Version"), "x");
            u.Click(u.Find<Button>(T("Dac.Extract")));
            await Idle(dac);
            dac.Status.ShouldBe(Format("Dac.BadVersion", "x"));
            u.TypeInto(T("Properties.Version"), "2.1.0");
            u.Check(T("Dac.WithData"));
            u.Click(u.Find<Button>(T("Dac.Extract")));
            await Idle(dac);
            dac.StatusIsError.ShouldBeFalse(dac.Status);
            DacTasks.Inspect(dacpac).Version.ShouldBe("2.1.0");

            // Deployed to a new database: previewed first.
            u.TypeInto(T("DataSource.Database"), deployed);
            dialogs.Files.Enqueue([dacpac]);
            u.Click(u.Find<Button>(T("Dac.OpenDacpac")));
            u.Click(u.Find<Button>(T("Dac.OpenDacpac"))); // cancelled
            u.Click(u.Find<Button>(T("SqlPub.GenerateScript")));
            await Idle(dac);
            dac.Output.ShouldContain("CREATE TABLE [dbo].[Items]");
            u.Click(u.Find<Button>(T("Dac.Deploy")));
            await Idle(dac);
            dac.StatusIsError.ShouldBeFalse(dac.Status);
            (await Server.ScalarAsync("SELECT COUNT(*) FROM dbo.Items", deployed)).ShouldBe(1);

            // A column only the database has would go with its values: the preview warns.
            await Server.ExecuteAsync("ALTER TABLE dbo.Items ADD Extra INT NULL", deployed);
            await Server.ExecuteAsync("UPDATE dbo.Items SET Extra = 1", deployed);
            u.Click(u.Find<Button>(T("SqlPub.GenerateScript")));
            await Idle(dac);
            dac.Alerts.ShouldNotBeEmpty();

            // Registered as a data-tier application, listed, unregistered.
            u.TypeInto(T("DataSource.Database"), database);
            u.Click(u.Find<TabItem>(T("Dac.RegisterTab")));
            u.TypeInto(T("Dac.ApplicationName"), database + "_app");
            u.TypeInto(T("Settings.TemplateDescription"), "billing");
            u.Click(u.Find<Button>(T("Dac.Register")));
            await Idle(dac);
            dac.StatusIsError.ShouldBeFalse(dac.Status);
            dac.Registered.ShouldContain(r => r.Name == database + "_app" && r.Description == "billing");
            h.Screenshot("sqlserver-data-tier");
            u.ClickCell(u.Find<DataGrid>(T("Dac.RegisteredGrid")), dac.Registered.ToList().FindIndex(r => r.Name == database + "_app"), T("Dac.ApplicationName"));
            u.Click(u.Find<Button>(T("Dac.Unregister")));
            await Idle(dac);
            dac.Registered.ShouldNotContain(r => r.Database == database);
            u.TypeInto(T("Dac.ApplicationName"), " ");
            u.TypeInto(T("Settings.TemplateDescription"), " ");
            u.Click(u.Find<Button>(T("Dac.Register")));
            await Idle(dac);
            dac.Registered.ShouldContain(r => r.Name == database && r.Description == null);
            dac.SelectedRegistered = null;
            u.Click(u.Find<Button>(T("Dac.Unregister")));
            await Idle(dac);
            u.Click(u.Find<Button>(T("Dac.Refresh")));
            await Idle(dac);
            dac.Registered.ShouldNotContain(r => r.Database == database);

            // A BACPAC exported and imported into a new database.
            u.Click(u.Find<TabItem>(T("Dac.BacpacTab")));
            var bacpac = Path.Combine(h.Root, database + ".bacpac");
            dialogs.SaveAs.Enqueue(bacpac);
            u.Click(u.Find<Button>(T("Dac.SaveBacpacAs")));
            u.TypeInto(T("Dac.BacpacFile"), bacpac);
            u.Click(u.Find<Button>(T("Dac.Export")));
            await Idle(dac);
            dac.StatusIsError.ShouldBeFalse(dac.Status);
            u.TypeInto(T("DataSource.Database"), imported);
            dialogs.Files.Enqueue([bacpac]);
            u.Click(u.Find<Button>(T("Dac.OpenBacpac")));
            u.Click(u.Find<Button>(T("Dac.OpenBacpac"))); // cancelled
            u.Click(u.Find<Button>(T("Dac.Import")));
            await Idle(dac);
            dac.StatusIsError.ShouldBeFalse(dac.Status);
            (await Server.ScalarAsync("SELECT COUNT(*) FROM dbo.Items", imported)).ShouldBe(1);

            // Copied to another database with its logins (here the same server: the login is there already).
            u.TypeInto(T("DataSource.Database"), database);
            u.Click(u.Find<Button>(T("Dac.Copy")));
            await Idle(dac);
            dac.Status.ShouldBe(T("SqlTools.NoTarget"));
            dac.TargetSource = null; // no server picked either
            u.Click(u.Find<Button>(T("Dac.Copy")));
            await Idle(dac);
            dac.Status.ShouldBe(T("SqlTools.NoTarget"));
            u.Pick(T("Dac.TargetSource"), "Ms");
            u.TypeInto(T("Dac.TargetDatabase"), copied);
            u.Check(T("Dac.CopyLogins"), false);
            u.Check(T("Dac.CopyLogins"));
            u.Click(u.Find<Button>(T("Dac.Copy")));
            await Idle(dac);
            dac.Status.ShouldBe(Format("Dac.Copied", copied, 0), dac.Status);
            (await Server.ScalarAsync("SELECT COUNT(*) FROM dbo.Items", copied)).ShouldBe(1);

            // The upgrade assessment: the text column, SET ROWCOUNT and the old compatibility level.
            u.Click(u.Find<TabItem>(T("Dac.AssessTab")));
            u.Pick(T("SqlProj.Platform"), SqlPlatform.All[5].Name);
            u.Click(u.Find<Button>(T("Dac.Assess")));
            await Idle(dac);
            dac.StatusIsError.ShouldBeFalse(dac.Status);
            dac.Issues.ShouldContain(i => i.Code == "TYPE-TEXT");
            dac.Issues.ShouldContain(i => i.Code == "ROWCOUNT");
            dac.Issues.ShouldContain(i => i.Code == "LEVEL");
            u.Click(u.Find<DataGrid>(T("Dac.IssuesGrid")));
            h.Screenshot("sqlserver-upgrade-assessment");

            // A server error is reported in the status line.
            u.TypeInto(T("DataSource.Database"), "no_such_database_here");
            u.Click(u.Find<Button>(T("Dac.Assess")));
            await Idle(dac);
            dac.StatusIsError.ShouldBeTrue();
            u.Click(u.Find<TabItem>(T("Dac.DacpacTab")));
            u.Click(u.Find<TextBox>(T("Console.Output")));
        }
        finally
        {
            foreach (var name in new[] { database, deployed, imported, copied })
            {
                await Server.DropDatabaseAsync(name);
            }

            SqlConnectionPools();
            await Server.ExecuteAsync($"IF SUSER_ID(N'{login}') IS NOT NULL DROP LOGIN [{login}]");
        }
    }

    private static void SqlConnectionPools() => Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
}
