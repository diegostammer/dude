using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The data virtualization wizard as a user runs it on SQL Server 2022 and 2025 for Linux with PolyBase: a source over
/// MinIO's S3 with a new credential, master key, file format and external table, the table previewed and the files
/// queried in place; a source over the other SQL Server with its connection options and pushdown off; more tables on
/// both sources; an Oracle source with an existing credential; the ODBC and Azure Storage scripts; everything dropped.
/// </summary>
[Collection(PolyBaseCollection.Name)]
public sealed class SqlServerVirtualizationUiTests(PolyBaseServers servers)
{
    private static (Harness H, User U) Open(PolyBaseServer server)
    {
        var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = "Ms",
            DriverId = "sqlserver",
            Host = server.Host,
            Port = server.Port,
            User = "sa",
            PasswordSource = PasswordSource.Saved,
        });
        h.Services.Secrets.Set(source.SecretKey, PolyBaseServers.Password);
        h.ViewModel.Factory.Explorer.Rebuild();
        return (h, new User(h));
    }

    /// <summary>Runs the selected table's preview and waits for its rows.</summary>
    private static async Task<List<string>> Preview(User u, MsAdminViewModel admin, string table)
    {
        await u.Category(admin, "external-tables");
        u.Select(admin, table);
        await u.Act(admin, "Ms.A.Preview");
        admin.StatusIsError.ShouldBeFalse(admin.Status);
        return [.. admin.Results.Rows.Select(r => r[1])];
    }

    [AvaloniaTheory]
    [InlineData("2022", "2025")]
    [InlineData("2025", "2022")]
    [Feature("XFER-0003")]
    public async Task The_wizard_virtualizes_s3_files_and_another_sql_server_and_the_tables_are_queried(string version, string otherVersion)
    {
        var server = servers.Servers[version];
        var other = servers.Servers[otherVersion];
        var db = "dv_" + Guid.NewGuid().ToString("N")[..8];
        await server.ExecuteAsync($"CREATE DATABASE [{db}]");
        try
        {
            var (h, u) = Open(server);
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "external-data-sources");
                await u.Database(admin, db);

                // PolyBase is on; switching it off is offered (not run: the other tests need it).
                await u.Act(admin, "Ms.A.PolyBase");
                admin.Task!.Hint.ShouldContain(T("Common.Yes"));
                admin.Task!.Statements.ShouldBeEmpty();
                u.Check(T("Ms.F.PolyBaseEnabled"), false);
                admin.Task!.Script.ShouldBe("EXEC sp_configure N'polybase enabled', 0;\nRECONFIGURE;");
                u.Click(u.Find<Button>(T("Common.Cancel")));

                // S3 on MinIO: a new credential (and the master key it needs), the source, a file format and a table.
                await u.NewObject(admin);
                u.Pick(T("Ms.F.SourceKind"), "S3");
                u.Fill(T("DataSource.Name"), "minio");
                admin.Task!.Statements.ShouldBeEmpty();
                u.Fill(T("Ms.F.Address"), $"{PolyBaseServers.MinioHost}:9000");
                admin.Task!.Field("identity").Text.ShouldBe("S3 Access Key");
                admin.Task!.Statements.ShouldBeEmpty();
                u.Fill("SECRET", $"{PolyBaseServers.MinioUser}:{PolyBaseServers.MinioSecret}");
                admin.Task!.Statements.ShouldBeEmpty();
                u.Fill(T("Ms.F.MasterKeyPassword"), "Dude-key-2026!");
                admin.Task!.Statements.Count.ShouldBe(3);
                u.Fill(T("Ms.F.ExternalTable"), "dbo.people");
                u.Fill(T("Ms.F.Columns"), "id int, name varchar(20)");
                admin.Task!.Statements.Count.ShouldBe(3);
                u.Fill(T("Ms.F.RemoteLocation"), "/dude/people/people.csv");
                u.Fill("FIRST_ROW", "2");
                admin.Task!.Statements.ShouldBe(
                [
                    "IF NOT EXISTS (SELECT 1 FROM sys.symmetric_keys WHERE name = N'##MS_DatabaseMasterKey##')\n  CREATE MASTER KEY ENCRYPTION BY PASSWORD = N'Dude-key-2026!';",
                    $"CREATE DATABASE SCOPED CREDENTIAL [minio_credential] WITH IDENTITY = N'S3 Access Key', SECRET = N'{PolyBaseServers.MinioUser}:{PolyBaseServers.MinioSecret}';",
                    $"CREATE EXTERNAL DATA SOURCE [minio] WITH (LOCATION = N's3://{PolyBaseServers.MinioHost}:9000', CREDENTIAL = [minio_credential]);",
                    "CREATE EXTERNAL FILE FORMAT [minio_format] WITH (FORMAT_TYPE = DELIMITEDTEXT, FORMAT_OPTIONS (FIELD_TERMINATOR = ',', FIRST_ROW = 2, ENCODING = 'UTF8'));",
                    "CREATE EXTERNAL TABLE [dbo].[people] (id int, name varchar(20))\nWITH (LOCATION = N'/dude/people/people.csv', DATA_SOURCE = [minio], FILE_FORMAT = [minio_format]);",
                ]);
                h.Screenshot($"mssql-virtualization-s3-{version}");
                await u.RunForm(admin);
                admin.Objects.ShouldHaveSingleItem().Detail.ShouldBe($"s3://{PolyBaseServers.MinioHost}:9000  ·  minio_credential");
                (await Preview(u, admin, "dbo.people")).ShouldBe(["ada", "linus"]);

                await u.Category(admin, "external-file-formats");
                admin.Objects.ShouldHaveSingleItem().Detail.ShouldBe("DELIMITEDTEXT  ·  ,  ·  FIRST_ROW 2");

                // The files queried in place, as CSV and (the script only) as Parquet.
                await u.Category(admin, "external-data-sources");
                await u.Act(admin, "Ms.A.QueryFiles");
                u.Pick("DATA_SOURCE", "minio");
                u.Fill("BULK", "/dude/people/people.csv");
                u.Fill("FIRSTROW", "2");
                u.Fill("WITH", "id int, name varchar(20)");
                admin.Task!.Script.ShouldBe("SELECT TOP (100) * FROM OPENROWSET(BULK N'/dude/people/people.csv', DATA_SOURCE = N'minio', FORMAT = 'CSV', FIRSTROW = 2) WITH (id int, name varchar(20)) AS r;");
                u.Click(u.Find<Button>(T("Design.Run")));
                await Until(() => !admin.IsBusy && admin.Results.Rows.Count == 2, "the files' rows");
                u.Pick("FORMAT", "PARQUET");
                u.Fill("WITH", string.Empty);
                admin.Task!.Script.ShouldBe("SELECT TOP (100) * FROM OPENROWSET(BULK N'/dude/people/people.csv', DATA_SOURCE = N'minio', FORMAT = 'PARQUET') AS r;");
                u.Click(u.Find<Button>(T("Common.Cancel")));

                // The other SQL Server, signed in to as sa, its certificate trusted, pushdown off.
                await u.NewObject(admin);
                u.Pick(T("Ms.F.SourceKind"), "SQL Server");
                u.Fill(T("DataSource.Name"), "other");
                u.Fill(T("Ms.F.Address"), $"{other.Alias}:1433");
                u.Fill("IDENTITY", "sa");
                u.Fill("SECRET", PolyBaseServers.Password);
                u.TryFind<TextBox>(T("Ms.F.MasterKeyPassword")).ShouldBeNull();
                u.Fill("CONNECTION_OPTIONS", "TrustServerCertificate=Yes");
                u.Check("PUSHDOWN", false);
                u.Fill(T("Ms.F.ExternalTable"), "dbo.cities");
                u.Fill(T("Ms.F.Columns"), "id int, name nvarchar(20)");
                u.Fill(T("Ms.F.RemoteLocation"), "dvsource.dbo.cities");
                admin.Task!.Statements.ShouldBe(
                [
                    $"CREATE DATABASE SCOPED CREDENTIAL [other_credential] WITH IDENTITY = N'sa', SECRET = N'{PolyBaseServers.Password}';",
                    $"CREATE EXTERNAL DATA SOURCE [other] WITH (LOCATION = N'sqlserver://{other.Alias}:1433', CREDENTIAL = [other_credential], CONNECTION_OPTIONS = N'TrustServerCertificate=Yes', PUSHDOWN = OFF);",
                    "CREATE EXTERNAL TABLE [dbo].[cities] (id int, name nvarchar(20))\nWITH (LOCATION = N'dvsource.dbo.cities', DATA_SOURCE = [other]);",
                ]);
                h.Screenshot($"mssql-virtualization-sqlserver-{version}");
                await u.RunForm(admin);
                (await Preview(u, admin, "dbo.cities")).ShouldBe(["Lisboa", "Porto"]);

                // More tables on both sources: one with the existing file format, one over the other server.
                await u.Category(admin, "external-data-sources");
                u.Select(admin, "minio");
                await u.Act(admin, "Ms.A.NewExternalTable");
                u.Fill(T("Ms.F.ExternalTable"), "dbo.people2");
                u.Fill(T("Ms.F.Columns"), "id int, name varchar(20)");
                u.Fill(T("Ms.F.RemoteLocation"), "/dude/people/people.csv");
                u.Pick("FILE_FORMAT", "minio_format");
                u.TryFind<TextBox>("FIELD_TERMINATOR").ShouldBeNull();
                admin.Task!.Statements.ShouldBe(["CREATE EXTERNAL TABLE [dbo].[people2] (id int, name varchar(20))\nWITH (LOCATION = N'/dude/people/people.csv', DATA_SOURCE = [minio], FILE_FORMAT = [minio_format]);"]);
                await u.RunForm(admin);
                (await Preview(u, admin, "dbo.people2")).ShouldBe(["ada", "linus"]);

                await u.Category(admin, "external-data-sources");
                u.Select(admin, "other");
                await u.Act(admin, "Ms.A.NewExternalTable");
                u.TryFind<ComboBox>("FILE_FORMAT").ShouldBeNull();
                u.Fill(T("Ms.F.ExternalTable"), "cities2");
                u.Fill(T("Ms.F.Columns"), "id int, name nvarchar(20)");
                u.Fill(T("Ms.F.RemoteLocation"), "dvsource.dbo.cities");
                await u.RunForm(admin);
                (await Preview(u, admin, "dbo.cities2")).ShouldBe(["Lisboa", "Porto"]);

                // Oracle with the credential already made; ODBC and Azure Storage as scripts.
                await u.Category(admin, "external-data-sources");
                await u.NewObject(admin);
                u.Pick(T("Ms.F.SourceKind"), "Oracle");
                u.Fill(T("DataSource.Name"), "ora");
                u.Fill(T("Ms.F.Address"), "oracle.example:1521");
                u.Pick("CREDENTIAL", "other_credential");
                u.TryFind<TextBox>("IDENTITY").ShouldBeNull();
                admin.Task!.Statements.ShouldBe(["CREATE EXTERNAL DATA SOURCE [ora] WITH (LOCATION = N'oracle://oracle.example:1521', CREDENTIAL = [other_credential]);"]);
                await u.RunForm(admin);
                admin.Objects.Select(o => o.Name).ShouldBe(["minio", "ora", "other"]);
                u.Select(admin, "ora");
                await u.Do(admin, "Design.Action.drop");

                await u.NewObject(admin);
                u.Pick(T("Ms.F.SourceKind"), "ODBC");
                u.Fill(T("DataSource.Name"), "odbc");
                u.Fill(T("Ms.F.Address"), "warehouse:1433");
                u.Pick("CREDENTIAL", "other_credential");
                u.Fill("CONNECTION_OPTIONS", "Driver={ODBC Driver 18 for SQL Server}");
                admin.Task!.Script.ShouldBe("CREATE EXTERNAL DATA SOURCE [odbc] WITH (LOCATION = N'odbc://warehouse:1433', CREDENTIAL = [other_credential], CONNECTION_OPTIONS = N'Driver={ODBC Driver 18 for SQL Server}');");
                u.Pick(T("Ms.F.SourceKind"), "Azure Storage");
                u.Pick("CREDENTIAL", string.Empty);
                u.Fill(T("Ms.F.Address"), "abs://data@dude.blob.core.windows.net");
                u.TryFind<TextBox>("CONNECTION_OPTIONS").ShouldBeNull();
                admin.Task!.Script.ShouldBe("CREATE EXTERNAL DATA SOURCE [odbc] WITH (LOCATION = N'abs://data@dude.blob.core.windows.net');");
                u.Fill(T("Ms.F.ExternalTable"), "dbo.blobs");
                u.Fill(T("Ms.F.RemoteLocation"), "/data/");
                u.Pick("FORMAT_TYPE", "PARQUET");
                admin.Task!.Statements[1].ShouldBe("CREATE EXTERNAL FILE FORMAT [odbc_format] WITH (FORMAT_TYPE = PARQUET);");
                u.Click(u.Find<Button>(T("Common.Cancel")));

                // A file format of its own.
                await u.Category(admin, "external-file-formats");
                await u.NewObject(admin);
                admin.Task!.Statements.ShouldBeEmpty();
                u.Fill(T("DataSource.Name"), "pipes");
                u.Fill("FIELD_TERMINATOR", "|");
                u.Fill("STRING_DELIMITER", "\"");
                admin.Task!.Script.ShouldBe("CREATE EXTERNAL FILE FORMAT [pipes] WITH (FORMAT_TYPE = DELIMITEDTEXT, FORMAT_OPTIONS (FIELD_TERMINATOR = '|', STRING_DELIMITER = '\"', ENCODING = 'UTF8'));");
                await u.RunForm(admin);
                admin.Objects.Select(o => o.Name).ShouldBe(["minio_format", "pipes"]);

                // Everything dropped: tables, sources, formats, credentials.
                await u.Category(admin, "external-tables");
                foreach (var table in new[] { "dbo.cities", "dbo.cities2", "dbo.people", "dbo.people2" })
                {
                    u.Select(admin, table);
                    await u.Do(admin, "Design.Action.drop");
                }

                admin.Objects.ShouldBeEmpty();
                await u.Category(admin, "external-data-sources");
                foreach (var source in new[] { "minio", "other" })
                {
                    u.Select(admin, source);
                    await u.Do(admin, "Design.Action.drop");
                }

                await u.Category(admin, "external-file-formats");
                foreach (var format in new[] { "minio_format", "pipes" })
                {
                    u.Select(admin, format);
                    await u.Do(admin, "Design.Action.drop");
                }

                await u.Category(admin, "database-credentials");
                admin.Objects.Select(o => o.Detail).ShouldBe(["S3 Access Key", "sa"]);
                foreach (var credential in new[] { "minio_credential", "other_credential" })
                {
                    u.Select(admin, credential);
                    await u.Do(admin, "Design.Action.drop");
                }

                admin.Objects.ShouldBeEmpty();
            }
        }
        finally
        {
            await server.ExecuteAsync($"IF DB_ID(N'{db}') IS NOT NULL BEGIN ALTER DATABASE [{db}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{db}]; END;");
        }
    }
}
