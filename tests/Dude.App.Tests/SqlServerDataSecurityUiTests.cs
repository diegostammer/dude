using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Microsoft.Data.SqlClient;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Data protection inside a SQL Server database as a user sets it up: row-level security policies, dynamic data
/// masks with the UNMASK permission, sensitivity classifications with recommendations and the report, and ledger
/// tables (2022 and later) with their views, digests and verification.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerDataSecurityUiTests(SqlServerUi ms)
{
    private const string Setup = """
        CREATE SCHEMA sec;
        GO
        CREATE TABLE dbo.orders (id int PRIMARY KEY, owner sysname, email nvarchar(100), phone_number varchar(20), card_no varchar(20), birth_date date);
        INSERT dbo.orders VALUES (1, 'reader', 'ana@example.com', '555-0100', '4111111111111111', '1990-01-02'), (2, 'other', 'bob@example.com', '555-0101', '5500000000000004', '1985-03-04');
        CREATE USER reader WITHOUT LOGIN;
        GRANT SELECT, INSERT ON dbo.orders TO reader;
        GO
        CREATE FUNCTION sec.mine(@owner sysname) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok WHERE @owner = USER_NAME();
        """;

    private async Task<string> AsReader(string db, string sql)
    {
        await using var connection = new SqlConnection(ms.ConnectionString(db));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new SqlCommand($"EXECUTE AS USER = 'reader'; {sql}; REVERT;", connection);
        return Convert.ToString(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture)!;
    }

    [AvaloniaFact]
    [Feature("ADMN-0143")]
    public async Task Row_level_security_policies_and_dynamic_data_masks_are_made_shown_scripted_and_dropped()
    {
        var db = await ms.NewDatabaseAsync("rls", Setup);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms, db);

            // A filter predicate: the reader sees only its rows.
            await u.Category(admin, "security-policies");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "sec.own_rows");
            u.Pick(T("Design.Field.function"), "sec.mine");
            u.Fill(T("Design.Field.arguments"), "owner");
            u.Pick(T("Import.Table"), "dbo.orders");
            await u.RunForm(admin);
            (await AsReader(db, "SELECT COUNT(*) FROM dbo.orders")).ShouldBe("1");

            // A block predicate added by a second policy: the reader cannot insert rows for others.
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "sec.own_inserts");
            u.Pick(T("Properties.Kind"), "BLOCK");
            u.Pick(T("Ms.F.BlockOperation"), "AFTER INSERT");
            u.Pick(T("Design.Field.function"), "sec.mine");
            u.Fill(T("Design.Field.arguments"), "owner");
            u.Pick(T("Import.Table"), "dbo.orders");
            u.Check("STATE = ON", false);
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == "sec.own_inserts")["state"].ShouldBe("DISABLED");
            u.Select(admin, "sec.own_rows");
            await u.Do(admin, "Design.Action.disable"); // one enabled policy per table
            (await AsReader(db, "SELECT COUNT(*) FROM dbo.orders")).ShouldBe("2");
            u.Select(admin, "sec.own_inserts");
            await u.Do(admin, "Design.Action.enable");
            await Should.ThrowAsync<SqlException>(() => AsReader(db, "INSERT dbo.orders VALUES (3, 'other', '', '', '', NULL); SELECT 1"));

            // Scripted from the catalog into a console.
            u.Select(admin, "sec.own_inserts");
            await u.Act(admin, "SqlProj.Template.Script");
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            console.Text.ShouldContain("CREATE SECURITY POLICY [sec].[own_inserts]");
            console.Text.ShouldContain("ADD BLOCK PREDICATE [sec].[mine]([owner]) ON [dbo].[orders] AFTER INSERT");
            console.Text.ShouldContain("WITH (STATE = ON, SCHEMABINDING = ON);");
            u.Click(u.TabHeader(h, admin));
            foreach (var policy in new[] { "sec.own_inserts", "sec.own_rows" })
            {
                u.Select(admin, policy);
                await u.Do(admin, "Design.Action.drop");
            }

            // Masks: the reader sees masked values until UNMASK is granted.
            await u.Category(admin, "masked-columns");
            await u.NewObject(admin);
            u.Pick(T("Table.Column"), "dbo.orders.email");
            u.Pick("MASKED WITH (FUNCTION)", "email()");
            await u.RunForm(admin);
            await u.NewObject(admin);
            u.Pick(T("Table.Column"), "dbo.orders.card_no");
            u.Fill(T("Ms.F.CustomFunction"), "partial(0, \"XXXX-\", 4)");
            await u.RunForm(admin);
            (await AsReader(db, "SELECT email FROM dbo.orders WHERE id = 1")).ShouldBe("aXXX@XXXX.com");
            (await AsReader(db, "SELECT card_no FROM dbo.orders WHERE id = 1")).ShouldBe("XXXX-1111");
            admin.Objects.Select(o => $"{o.Name}={o["masking_function"]}").ShouldBe(["dbo.orders.card_no=partial(0, \"XXXX-\", 4)", "dbo.orders.email=email()"]);
            u.Select(admin, "dbo.orders.email");
            await u.Act(admin, "Ms.A.Unmask");
            u.Pick(T("DataSource.User"), "reader");
            await u.RunForm(admin);
            (await AsReader(db, "SELECT email FROM dbo.orders WHERE id = 1")).ShouldBe("ana@example.com");
            u.Select(admin, "dbo.orders.email");
            await u.Act(admin, "Ms.A.Unmask");
            u.Pick(T("DataSource.User"), "reader");
            u.Check("REVOKE");
            await u.RunForm(admin);
            u.Select(admin, "dbo.orders.card_no");
            await u.Act(admin, "SqlProj.Template.Script");
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text
                .ShouldContain("ALTER TABLE [dbo].[orders] ALTER COLUMN [card_no] ADD MASKED WITH (FUNCTION = 'partial(0, \"XXXX-\", 4)');");
            u.Click(u.TabHeader(h, admin));
            u.Select(admin, "dbo.orders.card_no");
            await u.Do(admin, "Design.Action.drop");
            (await AsReader(db, "SELECT email FROM dbo.orders WHERE id = 1")).ShouldBe("aXXX@XXXX.com");
            (await AsReader(db, "SELECT card_no FROM dbo.orders WHERE id = 1")).ShouldBe("4111111111111111");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0112", "ADMN-0113")]
    public async Task Columns_are_classified_from_recommendations_and_reported()
    {
        if (ms.Major < 15)
        {
            return; // sensitivity classification is T-SQL from SQL Server 2019
        }

        var db = await ms.NewDatabaseAsync("cls", Setup);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms, db);
            await u.Category(admin, "classifications");
            await u.Act(admin, "Ms.A.Recommend");
            admin.Results.Rows.Select(r => $"{r[0]}={r[1]}").ShouldBe(["dbo.orders.birth_date=Date Of Birth", "dbo.orders.card_no=Credit Card", "dbo.orders.email=Contact Info", "dbo.orders.phone_number=Contact Info"]);
            await u.NewObject(admin);
            u.Pick(T("Table.Column"), "dbo.orders.email");
            u.Pick("LABEL", "Confidential - GDPR");
            u.Pick("INFORMATION_TYPE", "Contact Info");
            u.Pick("RANK", "HIGH");
            await u.RunForm(admin);
            await u.NewObject(admin);
            u.Pick(T("Table.Column"), "dbo.orders.card_no");
            u.Pick("LABEL", "Highly Confidential");
            u.Pick("INFORMATION_TYPE", "Credit Card");
            await u.RunForm(admin);
            admin.Objects.Select(o => $"{o.Name}|{o["label"]}|{o["information_type"]}|{o["rank"]}")
                .ShouldBe(["dbo.orders.card_no|Highly Confidential|Credit Card|MEDIUM", "dbo.orders.email|Confidential - GDPR|Contact Info|HIGH"]);
            u.Select(admin, "dbo.orders.card_no");
            await u.Act(admin, "Properties.Title");
            u.Pick("RANK", "CRITICAL");
            await u.RunForm(admin);
            await u.Act(admin, "Ms.A.Recommend");
            admin.Results.Rows.Select(r => r[0]).ShouldBe(["dbo.orders.birth_date", "dbo.orders.phone_number"]);
            await u.Act(admin, "Reports.Report");
            admin.Results.Rows.Select(r => $"{r[0]}|{r[1]}|{r[2]}").ShouldBe(["Confidential - GDPR|Contact Info|1", "Highly Confidential|Credit Card|1"]);
            h.Screenshot("mssql-classification-report");
            u.Click(u.Find<Button>(T("Common.Close")));
            admin.HasResults.ShouldBeFalse();
            u.Select(admin, "dbo.orders.email");
            await u.Do(admin, "Design.Action.drop");
            (await ms.ScalarAsync("SELECT rank_desc FROM sys.sensitivity_classifications", db)).ShouldBe("CRITICAL");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0115")]
    public async Task Ledger_tables_are_created_listed_verified_and_their_history_shown()
    {
        if (ms.Major < 16)
        {
            return; // ledger tables came with SQL Server 2022
        }

        var db = await ms.NewDatabaseAsync("ldg");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms, db);
            await u.Category(admin, "ledger");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "dbo.balances");
            await u.RunForm(admin);
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "dbo.events");
            u.Pick("LEDGER", "APPEND_ONLY");
            u.Fill(T("Explorer.Columns"), "id int NOT NULL,\nwhat nvarchar(50) NOT NULL");
            await u.RunForm(admin);
            admin.Objects.Select(o => $"{o.Name}|{o["ledger_type"]}").ShouldBe(["dbo.balances|UPDATABLE_LEDGER_TABLE", "dbo.events|APPEND_ONLY_LEDGER_TABLE"]);
            await ms.SqlAsync("INSERT dbo.balances VALUES (1, N'first'); UPDATE dbo.balances SET note = N'second' WHERE id = 1;", db);
            u.Select(admin, "dbo.balances");
            await u.Act(admin, "Ms.A.LedgerView");
            admin.Results.Rows.Count.ShouldBe(3); // insert, then the update's delete and insert
            await u.Act(admin, "Ms.A.Digest");
            admin.StatusIsError.ShouldBeFalse(admin.Status);
            admin.Results.Rows.ShouldHaveSingleItem()[0].ShouldContain("\"block_id\"");
            await u.Act(admin, "Audit.Verify");
            u.Find<CheckBox>("ALLOW_SNAPSHOT_ISOLATION ON").IsChecked.ShouldBe(true);
            u.Click(u.Find<Button>(T("Design.Run")));
            await Until(() => !admin.IsBusy && (admin.StatusIsError || !admin.Results.Rows.Any(r => r.Length > 5)), "the verification");
            admin.StatusIsError.ShouldBeFalse(admin.Status);
            (await ms.ScalarAsync("SELECT snapshot_isolation_state FROM sys.databases WHERE database_id = DB_ID()", db)).ShouldBe((byte)1);
            u.Select(admin, "dbo.events");
            await u.Do(admin, "Design.Action.drop");
            admin.Objects.Select(o => o.Name).ShouldBe(["dbo.balances"]);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
