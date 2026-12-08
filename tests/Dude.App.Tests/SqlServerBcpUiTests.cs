using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;
using Microsoft.Data.SqlClient;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Table data exported and imported with the bcp utility from the administration tab, bcp running in the test server's
/// own container (the image ships mssql-tools18): a table exported in native format with a format file written
/// first and the data file copied to this computer; that file copied back in and imported into another table with the
/// format file, one row per batch, identity values and NULLs kept, a load hint, an error file and an error limit; a
/// query's rows exported as text with a field terminator; and runs that cannot start (no bcp on this computer) or that
/// bcp refuses, reported in the status line with bcp's own output.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerBcpUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private static void Field(User u, string label, string text) => u.Fill(label, text);

    /// <summary>Runs the form; a failure names bcp's output.</summary>
    private static async Task Run(User u, MsAdminViewModel admin, bool succeeds = true)
    {
        try
        {
            await u.RunForm(admin, succeeds);
        }
        catch (Shouldly.ShouldAssertException e)
        {
            throw new InvalidOperationException(e.Message + "\n" + string.Join("\n", admin.Results.Rows.Select(r => r[0])), e);
        }
    }

    /// <summary>Points the form at the server's container: bcp runs there and reaches the server as localhost.</summary>
    private void InContainer(User u)
    {
        u.Pick(T("Backup.RunIn"), T("Backup.Host.Docker"));
        Field(u, T("Backup.Container"), Server.ContainerName.ShouldNotBeNull());
        Field(u, T("Backup.ToolsFolder"), "/opt/mssql-tools18/bin");
        Field(u, T("Backup.ToolHost"), "localhost");
    }

    [AvaloniaFact]
    [Feature("BKUP-0014")]
    public async Task A_table_is_exported_and_imported_with_bcp_and_a_query_is_exported()
    {
        Assert.SkipWhen(Server.ContainerName is null, "bcp runs in the test server's container.");
        var db = await Server.NewDatabaseAsync("bcp", """
            CREATE TABLE dbo.src (id int IDENTITY(10, 5) PRIMARY KEY, name nvarchar(40) NOT NULL, note nvarchar(40) NULL CONSTRAINT df_src DEFAULT N'none');
            INSERT dbo.src (name, note) VALUES (N'pen', N'blue'), (N'ink', NULL), (N'pad', N'é ü');
            CREATE TABLE dbo.dst (id int IDENTITY(1, 1) PRIMARY KEY, name nvarchar(40) NOT NULL, note nvarchar(40) NULL CONSTRAINT df_dst DEFAULT N'none');
            """);
        var folder = Path.Combine(Path.GetTempPath(), "dude-bcp-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "tables");
                await u.Database(admin, db);

                // Export: native data, a format file written first, the data file copied to this computer.
                u.Select(admin, "dbo.src");
                await u.Act(admin, "Ms.A.BcpExport");
                admin.Task!.Hint.ShouldBe(T("Ms.H.Bcp"));
                InContainer(u);
                Field(u, T("Backup.File"), "/tmp/src.dat");
                Field(u, T("Backup.CopyOut"), Path.Combine(folder, "src.dat"));
                Field(u, "-f format_file", "/tmp/src.fmt");
                u.Check(T("Ms.F.BcpMakeFormat"));
                u.Check("-x");
                admin.Task!.Statements[0].ShouldContain(" -x ");
                u.Check("-x", false); // XML format files need bcp on Windows; bcp on Linux writes the text kind
                u.Pick(T("Ms.F.BcpFormat"), "-N");
                admin.Task!.Statements.Count.ShouldBe(3);
                admin.Task!.Statements[0].ShouldStartWith($"docker exec -i {Server.ContainerName} /opt/mssql-tools18/bin/bcp ");
                admin.Task!.Statements[0].ShouldEndWith("format /dev/null -f /tmp/src.fmt -N -S localhost -U sa -u");
                admin.Task!.Statements[1].ShouldEndWith("out /tmp/src.dat -f /tmp/src.fmt -S localhost -U sa -u");
                admin.Task!.Statements[2].ShouldBe($"docker cp {Server.ContainerName}:/tmp/src.dat {Path.Combine(folder, "src.dat")}");
                admin.Task!.Script.ShouldNotContain(SqlServerTestServer.SaPassword);
                h.Screenshot("mssql-bcp-export");
                await Run(u, admin);
                admin.Results.Rows.ShouldContain(r => r[0].Contains("3 rows copied", StringComparison.Ordinal));
                File.Exists(Path.Combine(folder, "src.dat")).ShouldBeTrue();

                // Import: the copied file put back into the container, read with the format file.
                u.Select(admin, "dbo.dst");
                await u.Act(admin, "Ms.A.BcpImport");
                InContainer(u);
                Field(u, T("Backup.File"), "/tmp/in.dat");
                Field(u, T("Restore.CopyIn"), Path.Combine(folder, "src.dat"));
                Field(u, "-f format_file", "/tmp/src.fmt");
                Field(u, "-b batch_size", "1");
                u.Check("-E");
                u.Check("-k");
                Field(u, "-h \"load hints\"", "TABLOCK");
                Field(u, "-e err_file", "/tmp/err.txt");
                Field(u, "-m max_errors", "5");
                Field(u, "-F first_row", "1");
                Field(u, "-L last_row", "3");
                admin.Task!.Statements[0].ShouldBe($"docker cp {Path.Combine(folder, "src.dat")} {Server.ContainerName}:/tmp/in.dat");
                admin.Task!.Statements[1].ShouldEndWith($"in /tmp/in.dat -f /tmp/src.fmt -b 1 -m 5 -F 1 -L 3 -e /tmp/err.txt -E -k -h TABLOCK -S localhost -U sa -u");
                await Run(u, admin);
                admin.Results.Rows.ShouldContain(r => r[0].Contains("3 rows copied", StringComparison.Ordinal));
                var rows = await Server.RowsAsync("SELECT id, name, note FROM dbo.dst ORDER BY id", db);
                rows.Select(r => ((int)r[0]!, (string)r[1]!, (string?)r[2])).ShouldBe([(10, "pen", "blue"), (15, "ink", null), (20, "pad", "é ü")], "identity values and NULLs kept");

                // A query's rows as text, fields split by a bar, copied to this computer.
                await u.Act(admin, "Ms.A.BcpQuery");
                InContainer(u);
                u.TypeInto(u.Find<TextBox>(T("Ms.F.Query")), $"SELECT id, name FROM dbo.src WHERE id > 10 ORDER BY id");
                admin.Task!["query"].ShouldBe("SELECT id, name FROM dbo.src WHERE id > 10 ORDER BY id");
                Field(u, T("Backup.File"), "/tmp/q.txt");
                Field(u, T("Backup.CopyOut"), Path.Combine(folder, "q.txt"));
                u.Pick(T("Ms.F.BcpFormat"), "-c");
                Field(u, "-t field_term", "|");
                Field(u, "-C code_page", "65001");
                admin.Task!.Statements[0].ShouldContain("queryout /tmp/q.txt -c -t ");
                admin.Task!.Statements[0].ShouldEndWith($" -C 65001 -S localhost -d {db} -U sa -u");
                await Run(u, admin);
                File.ReadAllLines(Path.Combine(folder, "q.txt")).ShouldBe(["15|ink", "20|pad"]);

                // bcp's own refusal (no such table): its output is shown and the status says it stopped.
                await u.Act(admin, "Ms.A.BcpQuery");
                InContainer(u);
                u.TypeInto(u.Find<TextBox>(T("Ms.F.Query")), "SELECT * FROM dbo.missing");
                Field(u, T("Backup.File"), "/tmp/m.txt");
                await Run(u, admin, succeeds: false);
                admin.Status.ShouldBe(Format("Backup.ToolFailed", "bcp", 1));
                admin.Results.Rows.ShouldContain(r => r[0].Contains("missing", StringComparison.Ordinal));
                u.Click(u.Find<Button>(T("Common.Cancel")));

                // On this computer without bcp on PATH, and in WSL (the command for the distribution): nothing can start.
                u.Select(admin, "dbo.src");
                await u.Act(admin, "Ms.A.BcpExport");
                u.Pick(T("Backup.RunIn"), T("Backup.Host.Wsl"));
                Field(u, T("Backup.Distribution"), "Ubuntu");
                admin.Task!.Statements[0].ShouldStartWith("wsl.exe -d Ubuntu --exec env bcp ");
                u.Pick(T("Backup.RunIn"), T("Backup.Host.Local"));
                Field(u, T("Backup.ToolsFolder"), Path.Combine(folder, "no-tools"));
                Field(u, T("Backup.File"), Path.Combine(folder, "local.dat"));
                await Run(u, admin, succeeds: false);
                admin.Status.ShouldNotBeNull().ShouldContain("could not be started");
                admin.Results.Rows.ShouldHaveSingleItem()[0].ShouldStartWith("$ ");
                Field(u, T("Backup.File"), string.Empty);
                admin.Task!.Statements.ShouldBeEmpty("no data file");
                u.Click(u.Find<Button>(T("Common.Cancel")));
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
            await Server.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("BKUP-0014")]
    public void Bcp_command_lines_follow_the_options()
    {
        // Windows authentication: -T, no password on stdin; the format falls back to native; a character run's terminators.
        var trusted = Bcp.Command(new BcpOptions { Source = "[d].[dbo].[t]", DataFile = "t.dat", Server = "srv", Format = "-z", RowTerminator = "\\n", FieldTerminator = "," }, "secret");
        trusted.Arguments.ShouldBe(["[d].[dbo].[t]", "out", "t.dat", "-n", "-t", ",", "-r", "\\n", "-S", "srv", "-T"]);
        trusted.Input.ShouldBeNull();
        trusted.PathArguments.ShouldBe([2]);
        var login = Bcp.Command(new BcpOptions { Source = "q", Direction = BcpDirection.QueryOut, DataFile = "q.dat", Server = "srv", User = "u", Database = "d", ErrorFile = "e.txt" }, null);
        login.Arguments.ShouldBe(["q", "queryout", "q.dat", "-n", "-e", "e.txt", "-S", "srv", "-d", "d", "-U", "u"]);
        login.Input.ShouldBe(string.Empty);
        login.PathArguments.ShouldBe([2, 5]);
        var format = Bcp.Command(new BcpOptions { Source = "[d].[dbo].[t]", Direction = BcpDirection.Format, DataFile = "t.fmt", Server = "srv", User = "u", OnWindows = true }, "pw");
        format.Arguments.ShouldBe(["[d].[dbo].[t]", "format", "nul", "-f", "t.fmt", "-n", "-S", "srv", "-U", "u"]);
        format.Input.ShouldBe("pw");

        // The form's plan on Windows: no copy outside Docker, the import's options only on an import.
        using var h = new Harness();
        var vm = new MsAdminViewModel(h.Services, new DataSource { Name = "Ms", DriverId = "sqlserver", Host = "db", Port = 1444, User = "app" }, "shop");
        var export = MsCategories.BcpForm(vm, BcpDirection.Out, "dbo.t");
        export["server"].ShouldBe("db,1444");
        export.Field("copy").Text = "ignored";
        var steps = MsCategories.BcpPlan(export, BcpDirection.Out, "dbo.t", "shop", windows: true, "app", "pw");
        steps.ShouldHaveSingleItem().Plan.Input.ShouldBe("pw");
        steps[0].Text.ShouldStartWith("& bcp ");
        steps[0].Text.ShouldEndWith(" out dbo.t.dat -n -S db,1444 -U app -u");
        export.Field("make_format").IsChecked = true;
        MsCategories.BcpPlan(export, BcpDirection.Out, "dbo.t", "shop", windows: false, "app", "pw").Count.ShouldBe(1, "no format file named");
        var query = MsCategories.BcpForm(new MsAdminViewModel(h.Services, new DataSource { Name = "Ms", DriverId = "sqlserver" }), BcpDirection.QueryOut, null);
        (query["server"], query["file"], query["query"]).ShouldBe(("localhost", "query.dat", "SELECT * FROM [dbo].[t]"));
        MsCategories.BcpForm(new MsAdminViewModel(h.Services, new DataSource { Name = "Ms", DriverId = "sqlserver", Host = string.Empty }), BcpDirection.In, "dbo.t")["server"].ShouldBe("localhost");

        // The login given to bcp: the data source's, none with Windows authentication.
        MsCategories.BcpUser(new SqlConnectionStringBuilder("User ID=app;Password=pw")).ShouldBe("app");
        MsCategories.BcpUser(new SqlConnectionStringBuilder("Integrated Security=true")).ShouldBeEmpty();
        query.Field("query").Text = " ";
        query.Statements.ShouldBeEmpty("no query");
    }
}
