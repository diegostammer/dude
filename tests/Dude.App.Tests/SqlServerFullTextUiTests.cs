using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Full-text search in the administration tab on the Linux test server, which keeps full-text catalogs but has no
/// full-text engine (the mssql-server-fts package is not in the image): catalogs are made, changed and dropped, and a
/// full-text index is asked for and refused by the server, as the form's hint warns. Indexes, populations and their
/// schedules run on SQL Server on Windows (WindowsFullTextUiTests); the statements of each choice are proven here.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerFullTextUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    [AvaloniaFact]
    [Feature("ADMN-0127")]
    public async Task Catalogs_are_made_changed_and_dropped_and_an_index_needs_the_full_text_engine()
    {
        var db = await Server.NewDatabaseAsync("ftl", "CREATE TABLE dbo.docs (id int NOT NULL CONSTRAINT pk_docs PRIMARY KEY, title nvarchar(100) NULL, body nvarchar(max) NULL, n int NULL); CREATE USER ft_owner WITHOUT LOGIN;");
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "fulltext-catalogs");
                await u.Database(admin, db);
                admin.Objects.ShouldBeEmpty();

                // A new catalog: accent-insensitive, the default, owned by dbo.
                await u.NewObject(admin);
                admin.Task!.Hint.ShouldBe(T("Ms.H.FullText"));
                u.Fill(T("DataSource.Name"), "docs_catalog");
                u.Pick("ACCENT_SENSITIVITY", "OFF");
                u.Check("AS DEFAULT");
                u.Pick("AUTHORIZATION", "dbo");
                admin.Task!.Script.ShouldBe("CREATE FULLTEXT CATALOG [docs_catalog] WITH ACCENT_SENSITIVITY = OFF AS DEFAULT AUTHORIZATION [dbo];");
                await u.RunForm(admin);
                var row = admin.Objects.ShouldHaveSingleItem();
                (row["is_default"], row["accent"], row["owner"], row["indexes"], row["schedule"]).ShouldBe(("DEFAULT", "ACCENT_SENSITIVITY = OFF", "dbo", "0", string.Empty));

                // A second catalog made the default from its actions; the first one's properties.
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "other_catalog");
                await u.RunForm(admin);
                u.Select(admin, "other_catalog");
                await u.Do(admin, "Ms.A.MakeDefault");
                admin.Objects.Single(o => o.Name == "other_catalog")["is_default"].ShouldBe("DEFAULT");
                u.Select(admin, "docs_catalog");
                await u.Act(admin, "Properties.Title");
                u.Pick("ACCENT_SENSITIVITY", "ON");
                u.Check("AS DEFAULT");
                u.Pick("AUTHORIZATION", string.Empty);
                admin.Task!.Statements.ShouldBe(["ALTER FULLTEXT CATALOG [docs_catalog] REBUILD WITH ACCENT_SENSITIVITY = ON;", "ALTER FULLTEXT CATALOG [docs_catalog] AS DEFAULT;"]);
                u.Pick("ACCENT_SENSITIVITY", "OFF");
                u.Pick("AUTHORIZATION", "ft_owner");
                admin.Task!.Statements.ShouldBe(["ALTER FULLTEXT CATALOG [docs_catalog] AS DEFAULT;", "ALTER AUTHORIZATION ON FULLTEXT CATALOG::[docs_catalog] TO [ft_owner];"]);
                u.Click(u.Find<Button>(T("Common.Cancel")));

                // An empty catalog is rebuilt without the engine; reorganizing it needs the engine's crawler.
                u.Select(admin, "docs_catalog");
                await u.Do(admin, "Design.Action.rebuild");
                u.Select(admin, "docs_catalog");
                await u.Do(admin, "Design.Action.reorganize", succeeds: false);
                admin.Status.ShouldNotBeNull().ShouldContain("crawl manager");

                // An index, from the indexes category and from a table: the server has no engine to build it.
                await u.Category(admin, "fulltext-indexes");
                admin.Objects.ShouldBeEmpty();
                await u.NewObject(admin);
                u.Pick(T("Import.Table"), "dbo.docs");
                u.Pick("KEY INDEX", "pk_docs");
                await u.Tick("body");
                await u.Tick("title");
                u.Fill("LANGUAGE", "1033");
                u.Pick("ON", "docs_catalog");
                u.Pick("CHANGE_TRACKING", "MANUAL");
                u.Pick("STOPLIST", "OFF");
                admin.Task!.Script.ShouldBe("CREATE FULLTEXT INDEX ON [dbo].[docs] ([title] LANGUAGE 1033, [body] LANGUAGE 1033) KEY INDEX [pk_docs] ON [docs_catalog] WITH (CHANGE_TRACKING = MANUAL, STOPLIST = OFF);");
                h.Screenshot("mssql-fulltext-index");
                await u.RunForm(admin, succeeds: false);
                admin.Status.ShouldNotBeNull().ShouldContain("Full-Text Search is not installed");
                u.Click(u.Find<Button>(T("Common.Cancel")));

                await u.Category(admin, "tables");
                u.Select(admin, "dbo.docs");
                await u.Act(admin, "Ms.A.FullTextIndex");
                admin.Task!.Field("table").Options.ShouldBe(["dbo.docs"]);
                admin.Task!.Field("key").Options.ShouldBe(["pk_docs"]);
                admin.Task!.Field("columns").Items.Select(i => i.Name).ShouldBe(["title", "body"], "the text columns, not the number");
                u.Click(u.Find<Button>(T("Common.Cancel")));

                // The catalogs dropped.
                await u.Category(admin, "fulltext-catalogs");
                foreach (var name in new[] { "docs_catalog", "other_catalog" })
                {
                    u.Select(admin, name);
                    await u.Do(admin, "Design.Action.drop");
                }

                admin.Objects.ShouldBeEmpty();
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.DropDatabaseAsync(db);
        }
    }

    private static MsRow Row(params (string Column, string Value)[] cells) => new([.. cells.Select(c => c.Column)], [.. cells.Select(c => c.Value)]);

    private static MsAction Action(string category, string label) => MsCategories.All.First(c => c.Key == category).Actions.First(a => a.Label == label);

    [AvaloniaFact]
    [Feature("ADMN-0127")]
    public async Task Index_actions_populations_and_schedules_make_their_statements()
    {
        using var h = new Harness();
        var vm = new MsAdminViewModel(h.Services, new DataSource { Name = "Ms", DriverId = "sqlserver" }, "docs");
        var index = Row(("name", "dbo.docs"), ("change_tracking", "AUTO"), ("state", "ENABLED"), ("schedule", "SCHEDULED"));
        var catalog = Row(("name", "cat"), ("is_default", string.Empty), ("indexes", "1"), ("schedule", "SCHEDULED"), ("accent", "ACCENT_SENSITIVITY = ON"), ("owner", "dbo"));
        Action("fulltext-indexes", "Ms.A.StopPopulation").Run!(vm, index).ShouldBe(["ALTER FULLTEXT INDEX ON [dbo].[docs] STOP POPULATION;"]);
        Action("fulltext-indexes", "Design.Action.enable").Run!(vm, index).ShouldBe(["ALTER FULLTEXT INDEX ON [dbo].[docs] ENABLE;"]);
        Action("fulltext-indexes", "Design.Action.disable").Run!(vm, index).ShouldBe(["ALTER FULLTEXT INDEX ON [dbo].[docs] DISABLE;"]);
        Action("fulltext-indexes", "Design.Action.drop").Run!(vm, index).ShouldBe(["DROP FULLTEXT INDEX ON [dbo].[docs];"]);
        Action("fulltext-indexes", "Ms.A.Unschedule").Run!(vm, index).ShouldBe(
            ["IF EXISTS (SELECT 1 FROM msdb.dbo.sysjobs WHERE name = N'Full-text population: docs.dbo.docs') EXEC msdb.dbo.sp_delete_job @job_name = N'Full-text population: docs.dbo.docs';"]);
        Action("fulltext-catalogs", "Ms.A.Unschedule").Run!(vm, catalog).ShouldHaveSingleItem().ShouldContain("N'Full-text population: docs.cat'");

        // Change tracking: only a change makes a statement.
        var tracking = await Action("fulltext-indexes", "Ms.A.ChangeTracking").Form!(vm, index);
        tracking.Statements.ShouldBeEmpty();
        tracking.Field("tracking").Choice = "MANUAL";
        tracking.Statements.ShouldBe(["ALTER FULLTEXT INDEX ON [dbo].[docs] SET CHANGE_TRACKING = MANUAL;"]);

        // A population now: an index, or every index of a catalog looked up when it runs.
        var now = await Action("fulltext-indexes", "Ms.A.Populate").Form!(vm, index);
        (now.Database, now.Statements[0]).ShouldBe(("docs", "ALTER FULLTEXT INDEX ON [dbo].[docs] START FULL POPULATION;"));
        now.Field("kind").Choice = "UPDATE";
        now.Statements.ShouldBe(["ALTER FULLTEXT INDEX ON [dbo].[docs] START UPDATE POPULATION;"]);
        var all = await Action("fulltext-catalogs", "Ms.A.Populate").Form!(vm, catalog);
        all.Field("kind").Choice = "INCREMENTAL";
        all.Statements.ShouldHaveSingleItem().ShouldContain("N' START INCREMENTAL POPULATION;'");
        all.Statements[0].ShouldContain("WHERE c.name = N'cat';");

        // On a schedule: an Agent job in msdb, made again each time.
        var scheduled = await Action("fulltext-indexes", "Ms.A.SchedulePopulation").Form!(vm, index);
        scheduled.Database.ShouldBe("msdb");
        scheduled.Field("schedule").Choice = "WEEKLY";
        scheduled.Field("at").Text = "23:30";
        scheduled.Statements[0].ShouldContain("sp_delete_job @job_name = N'Full-text population: docs.dbo.docs'");
        scheduled.Statements[1].ShouldContain("@job_name=N'Full-text population: docs.dbo.docs'");
        scheduled.Statements[1].ShouldContain("@category_name=N'Full-Text'");
        scheduled.Statements[1].ShouldContain("START FULL POPULATION;', @database_name=N'docs'");
        scheduled.Statements[1].ShouldContain("@freq_type=8");
        scheduled.Statements[1].ShouldContain("@active_start_time=233000");
        scheduled.Field("schedule").Choice = "ONCE";
        scheduled.Field("at").Text = "soon";
        scheduled.Statements[1].ShouldContain("@freq_type=1");
        scheduled.Statements[1].ShouldContain("@active_start_time=20000");
        scheduled.Field("schedule").Choice = "DAILY";
        scheduled.Statements[1].ShouldContain("@freq_type=4");
        var catalogJob = await Action("fulltext-catalogs", "Ms.A.SchedulePopulation").Form!(vm, catalog);
        catalogJob.Statements[1].ShouldContain("Full-text population: docs.cat");

        // A catalog's properties as they were make nothing; an index form without a key or columns neither.
        var properties = MsCategories.CatalogForm("docs", ["dbo"], catalog);
        properties.Statements.ShouldBeEmpty();
        properties.Field("default").IsChecked = true;
        properties.Statements.ShouldBe(["ALTER FULLTEXT CATALOG [cat] AS DEFAULT;"]);
        MsCategories.CatalogForm("docs", [], null).Statements.ShouldBeEmpty("no name yet");
        var columns = new TextTable(["table", "column"], [["dbo.docs", "body"]]);
        var keys = new TextTable(["table", "index"], [["dbo.docs", "pk"]]);
        var form = MsCategories.FullTextIndexForm("docs", ["dbo.docs", "dbo.empty"], keys, columns, [], ["words"]);
        form.Statements.ShouldBeEmpty("no column ticked");
        form.Field("columns").Items.Single().IsChecked = true;
        form.Field("language").Text = "Brazilian";
        form.Field("stoplist").Choice = "words";
        form.Statements.ShouldBe(["CREATE FULLTEXT INDEX ON [dbo].[docs] ([body] LANGUAGE N'Brazilian') KEY INDEX [pk] WITH (CHANGE_TRACKING = AUTO, STOPLIST = [words]);"]);
        form.Field("table").Choice = "dbo.empty";
        (form.Field("key").Options.Count, form.Field("columns").Items.Count, form.Statements.Count).ShouldBe((0, 0, 0));
    }
}
