using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Testing.Azure;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The Azure wizards that change a SQL Server, against SQL Server 2022 (Always On enabled): Deploy to Azure SQL (a
/// server alias makes the test server stand in for the Azure SQL server), the Managed Instance link, and a Power BI
/// datamart's TDS endpoint.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class AzureSqlServerUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string MiPath = "/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.Sql/managedInstances/contoso-mi";

    private static string F(string key, params object[] args) => Localization.Loc.Instance.Format(key, args);

    private void StandIn(Harness h, string host) =>
        h.Services.Settings.Current.Connectivity.ServerAliases.Add(new ServerAlias { Name = host, Host = Server.Host, Port = Server.Port });

    [AvaloniaFact]
    [Feature("XFER-0049")]
    public async Task A_database_is_deployed_to_an_azure_sql_server_through_a_bacpac_after_the_firewall_lets_this_computer_in()
    {
        using var stub = new AzureStub();
        var database = await Server.NewDatabaseAsync("toazure", """
            CREATE TABLE dbo.Items (Id INT NOT NULL PRIMARY KEY, Name NVARCHAR(20) NOT NULL);
            GO
            INSERT dbo.Items VALUES (1, N'one'), (2, N'two');
            """);
        var target = database + "_azure";
        var library = SqlServerTools.Library;
        var (h, u, _) = Open();
        using var _h = h;
        try
        {
            h.Services.UseStub(stub);
            StandIn(h, "contoso-sql.database.windows.net");
            foreach (var (name, host) in new[] { ("Contoso", "contoso-sql.database.windows.net"), ("Ghost", "ghost.database.windows.net") })
            {
                var azure = h.Services.DataSources.Save(new DataSource { Name = name, DriverId = "sqlserver", Host = host, Database = "sales", User = "sa", PasswordSource = PasswordSource.Saved });
                h.Services.Secrets.Set(azure.SecretKey, SqlServerTestServer.SaPassword);
            }

            await h.Services.LinkAsync();
            u.RunCommand("Cmd.DeployToAzure");
            var wizard = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DeployToAzureViewModel>();
            wizard.Target!.Name.ShouldBe("Contoso", "the first data source on an Azure server");
            u.TextOf(T("ToAzure.SourceDatabase")).ShouldBe("sales"); // the data source's database

            // What to deploy, where, and through which file.
            u.Pick(T("ToAzure.Source"), "Ms");
            u.FillField(T("ToAzure.SourceDatabase"), string.Empty);
            u.Click(T("ToAzure.Run"));
            wizard.Status.ShouldBe(T("ToAzure.Incomplete"));
            u.FillField(T("ToAzure.SourceDatabase"), database);
            u.FillField(T("ToAzure.TargetDatabase"), target);
            u.FillField(T("ToAzure.Bacpac"), Path.Combine(h.Root, "deploy", database + ".bacpac"));

            // The firewall rule first: a real address, on a server one of the account's subscriptions has.
            u.Check(T("ToAzure.AddFirewallRule"));
            u.FillField(T("ToAzure.ClientIp"), "not an address");
            u.Click(T("ToAzure.Run"));
            await Until(() => !wizard.IsBusy, "the refusal");
            wizard.Status.ShouldBe(T("Firewall.BadRange"));
            u.Pick(T("ToAzure.Target"), "Ghost");
            u.FillField(T("ToAzure.ClientIp"), "203.0.113.7");
            u.Click(T("ToAzure.Run"));
            await Until(() => !wizard.IsBusy, "the refusal");
            wizard.Status.ShouldBe(F("Firewall.NotFound", "ghost.database.windows.net"));
            u.Pick(T("ToAzure.Target"), "Contoso");

            // DacFx is needed: declining Microsoft's licence stops after the rule.
            SqlServerTools.Library = new DacFxLibrary(Path.Combine(h.Root, "vendor"), Path.Combine(h.Root, "feed"), useBundled: false);
            u.Click(T("ToAzure.Run"));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the licence question");
            u.Click(u.Find<Button>("ConfirmNo"));
            await Until(() => !wizard.IsBusy, "the declined licence");
            wizard.Status.ShouldBe(T("SqlTools.Declined"));
            wizard.Output.ShouldBe(F("ToAzure.FirewallDone", "contoso-sql", "203.0.113.7"));
            stub.Resource("/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.Sql/servers/contoso-sql/firewallRules/DUDE-deploy").ShouldNotBeNull();
            SqlServerTools.Library = library;

            // Exported to a BACPAC, imported as a new database.
            u.Check(T("ToAzure.AddFirewallRule"), false);
            u.Click(T("ToAzure.Run"));
            await Until(() => !wizard.IsBusy, "the deployment", 600);
            wizard.Status.ShouldBe(F("ToAzure.Done", database, "Contoso"), wizard.Output);
            wizard.Output.ShouldContain(F("ToAzure.Imported", target, "Contoso"));
            h.Screenshot("deploy-to-azure");
            (await Server.ScalarAsync("SELECT COUNT(*) FROM dbo.Items", target)).ShouldBe(2);

            // A database that is not there fails the export, and says so.
            u.FillField(T("ToAzure.SourceDatabase"), "no_such_database");
            u.Click(T("ToAzure.Run"));
            await Until(() => !wizard.IsBusy, "the failed export", 300);
            wizard.StatusIsError.ShouldBeTrue();
        }
        finally
        {
            SqlServerTools.Library = library;
            await Server.DropDatabaseAsync(database);
            await Server.ExecuteAsync($"IF DB_ID(N'{target}') IS NOT NULL BEGIN ALTER DATABASE [{target}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{target}]; END");
        }
    }

    [AvaloniaFact]
    [Feature("XFER-0051")]
    public async Task The_managed_instance_link_checks_the_server_shows_its_t_sql_creates_the_link_and_fails_over()
    {
        using var stub = new AzureStub();
        var database = await Server.NewDatabaseAsync("milink");
        await Server.ExecuteAsync($"ALTER DATABASE [{database}] SET RECOVERY FULL; BACKUP DATABASE [{database}] TO DISK = N'/tmp/{database}.bak' WITH INIT");
        var link = "link" + database[^8..];
        var (h, u, _) = Open();
        using var _h = h;
        try
        {
            h.Services.UseStub(stub);
            await h.Services.LinkAsync();

            // Without a SQL Server data source there is nothing to check.
            var ms = h.Services.DataSources.FindByName("Ms")!;
            h.Services.DataSources.Remove(ms.Id);
            u.RunCommand("Cmd.ManagedInstanceLink");
            var wizard = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ManagedInstanceLinkViewModel>();
            u.Click(T("MiLink.Check"));
            await Until(() => !wizard.IsBusy, "the refusal");
            wizard.Status.ShouldBe(T("MiLink.NoSource"));
            foreach (var command in new[] { "MiLink.Create", "MiLink.Failover" })
            {
                u.Click(T(command));
                await Until(() => !wizard.IsBusy, "the refusal");
                wizard.Status.ShouldBe(T("MiLink.NoInstance"));
            }

            u.Click(T("MiLink.LoadInstances"));
            await Until(() => !wizard.IsBusy, "the instances");
            u.Click(T("MiLink.ShowScript"));
            await Until(() => !wizard.IsBusy, "the script");
            u.TextOf(T("MiLink.Script"))!.ShouldContain("REPLICA ON N'<this server>'");
            h.ViewModel.Factory.CloseDockable(wizard);
            h.Services.DataSources.Save(ms with { Database = database });
            h.Services.DataSources.Save(new DataSource { Name = "Other", DriverId = "sqlserver", Host = "sql.example", User = "sa" });
            u.RunCommand("Cmd.ManagedInstanceLink");
            wizard = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ManagedInstanceLinkViewModel>();
            u.TextOf(T("MiLink.Databases")).ShouldBe(database); // the data source's database
            u.Pick(T("MiLink.Source"), "Other");
            (u.TextOf(T("MiLink.Databases")), u.TextOf(T("MiLink.Endpoint"))).ShouldBe((string.Empty, "TCP://sql.example:5022"));
            u.Pick(T("MiLink.Source"), "Ms");
            u.TextOf(T("MiLink.Endpoint")).ShouldBe($"TCP://{Server.Host}:5022");
            u.FillField(T("MiLink.Endpoint"), $"TCP://{Server.Host}:5022 "); // trimmed when used

            // The instance comes from the account's subscriptions.
            u.Click(T("MiLink.ShowScript"));
            await Until(() => !wizard.IsBusy, "the refusal");
            wizard.Status.ShouldBe(T("MiLink.NoInstance"));
            u.Click(T("MiLink.LoadInstances"));
            await Until(() => !wizard.IsBusy, "the instances");
            wizard.Status.ShouldBe(F("MiLink.InstancesListed", 1));
            u.Pick(T("MiLink.Instance"), "contoso-mi");

            // Readiness: the server, its endpoint and each database.
            u.FillField(T("MiLink.Databases"), $"{database}, missing_db");
            u.FillField(T("MiLink.LinkName"), link);
            u.FillField(T("MiLink.MasterKey"), "Link-Key-2026!");
            u.Click(T("MiLink.Check"));
            await Until(() => !wizard.IsBusy, "the checks");
            wizard.Status.ShouldBe(F("MiLink.NotReady", 1));
            wizard.StatusIsError.ShouldBeTrue();
            u.Find<TextBlock>(F("MiLink.Check.Database", "missing_db")).ShouldNotBeNull();
            u.Find<TextBlock>(T("MiLink.Check.always-on")).ShouldNotBeNull();
            u.FillField(T("MiLink.Databases"), database);
            u.Click(T("MiLink.Check"));
            await Until(() => !wizard.IsBusy, "the checks");
            wizard.Status.ShouldBe(T("MiLink.Ready"));
            h.Screenshot("mi-link");

            // The T-SQL, with the instance's mirroring certificate from Resource Manager.
            using var rsa = RSA.Create(2048);
            using var certificate = new CertificateRequest("CN=contoso-mi", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            var blob = "0x" + Convert.ToHexString(certificate.RawData);
            stub.Put(MiPath + "/endpointCertificates/DATABASE_MIRRORING", new JsonObject { ["name"] = "DATABASE_MIRRORING", ["properties"] = new JsonObject { ["publicBlob"] = blob } });
            u.Check(T("MiLink.Synchronous"));
            u.Click(T("MiLink.ShowScript"));
            await Until(() => !wizard.IsBusy, "the script");
            u.TextOf(T("MiLink.Script"))!.ShouldSatisfyAllConditions(
                s => s!.ShouldContain($"CREATE CERTIFICATE [contoso-mi_certificate] FROM BINARY = {blob};"),
                s => s!.ShouldContain("SYNCHRONOUS_COMMIT"),
                s => s!.ShouldContain($"FOR DATABASE [{database}]"));
            var script = u.Find<TextBox>(T("MiLink.Script")); // the user selects the T-SQL to copy it
            u.Click(script);
            u.Press(PhysicalKey.A, RawInputModifiers.Control);
            script.SelectedText.ShouldBe(script.Text);

            // Created: first Azure's side alone (the T-SQL run by hand), then both.
            u.FillField(T("MiLink.Databases"), " ");
            u.Click(T("MiLink.Create"));
            await Until(() => !wizard.IsBusy, "the refusal");
            wizard.Status.ShouldBe(T("MiLink.Incomplete"));
            u.FillField(T("MiLink.Databases"), database);
            u.Check(T("MiLink.RunSql"), false);
            u.Click(T("MiLink.Create"));
            await Until(() => !wizard.IsBusy, "Azure's side");
            wizard.Status.ShouldBe(F("MiLink.Created", link, "contoso-mi"));
            (await Server.ScalarAsync($"SELECT COUNT(*) FROM sys.availability_groups WHERE name = N'{link}'")).ShouldBe(0);
            u.Check(T("MiLink.RunSql"));
            u.Click(T("MiLink.Create"));
            await Until(() => !wizard.IsBusy, "the link", 180);
            wizard.Status.ShouldBe(F("MiLink.Created", link, "contoso-mi"));
            (await Server.ScalarAsync($"SELECT COUNT(*) FROM sys.availability_groups WHERE name IN (N'{link}', N'{link}_ag')")).ShouldBe(2);
            stub.Resource(MiPath + "/serverTrustCertificates/DUDE_link_certificate")!["properties"]!["publicBlob"]!.GetValue<string>().ShouldStartWith("0x");
            stub.Resource(MiPath + "/distributedAvailabilityGroups/" + link)!["properties"]!["databases"]!.AsArray().Count.ShouldBe(1);

            // Failover: forced (Azure alone), planned without the T-SQL, then planned with SQL Server's side made secondary.
            u.Check(T("MiLink.Forced"));
            u.Click(T("MiLink.Failover"));
            await Until(() => !wizard.IsBusy, "the forced failover");
            wizard.Status.ShouldBe(F("MiLink.FailedOver", "contoso-mi"));
            stub.Requests.ShouldContain(r => r.Method == "POST" && r.Path.Contains("/failover", StringComparison.Ordinal) && r.Body.Contains("ForcedAllowDataLoss", StringComparison.Ordinal));
            u.Check(T("MiLink.Forced"), false);
            u.Check(T("MiLink.RunSql"), false);
            u.Click(T("MiLink.Failover"));
            await Until(() => !wizard.IsBusy, "the planned failover");
            u.Check(T("MiLink.RunSql"));
            u.Click(T("MiLink.Failover"));
            await Until(() => !wizard.IsBusy, "the planned failover with T-SQL", 120);
            wizard.Status.ShouldBe(F("MiLink.FailedOver", "contoso-mi"));
        }
        finally
        {
            foreach (var group in new[] { link, link + "_ag" })
            {
                await Server.ExecuteAsync($"IF EXISTS (SELECT 1 FROM sys.availability_groups WHERE name = N'{group}') DROP AVAILABILITY GROUP [{group}];")
                    .ContinueWith(t => Console.WriteLine($"cleanup {group}: {t.Exception?.GetBaseException().Message}"), TaskScheduler.Default);
            }

            await Server.DropDatabaseAsync(database).ContinueWith(t => Console.WriteLine($"cleanup {database}: {t.Exception?.GetBaseException().Message}"), TaskScheduler.Default);
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0016")]
    public async Task A_power_bi_datamart_found_by_the_explorer_opens_a_tds_session_with_its_connection_string()
    {
        using var stub = new AzureStub();
        var database = await Server.NewDatabaseAsync("datamart", "CREATE TABLE dbo.Budget (Year INT NOT NULL, Amount DECIMAL(10, 2) NOT NULL);");
        var (h, u, _) = Open();
        using var _h = h;
        try
        {
            h.Services.UseStub(stub);
            StandIn(h, "abc123.datamart.pbidedicated.windows.net");
            stub.Put("/v1.0/myorg/groups/grp-1/datamarts/dm-1", new JsonObject
            {
                ["id"] = "dm-1",
                ["name"] = "Budget",
                ["sqlConnectionString"] = $"Data Source=abc123.datamart.pbidedicated.windows.net;Initial Catalog={database}",
            });
            await h.Services.LinkAsync();
            u.RunCommand("Cmd.AzureExplorer");
            var explorer = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<AzureExplorerViewModel>();
            u.Click(T("AzureX.Load"));
            await Until(() => !explorer.IsBusy, "the resources");
            u.AzureExpand(T("AzureX.PowerBi"));
            u.AzureExpand("Finance");
            u.AzureMenu("Budget", T("AzureX.AddDataSource"));
            var source = h.Services.DataSources.FindByName("Budget")!;
            (source.Host, source.Database, source.ReadOnly).ShouldBe(("abc123.datamart.pbidedicated.windows.net", database, true));

            // SQL Server 2022 stands in for the endpoint: a SQL login instead of the token, the same host and database.
            var editor = h.ViewModel.OpenDataSourceEditor(source);
            u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Saved"));
            u.FillField(T("DataSource.User"), "sa");
            u.FillField(T("DataSource.Password"), SqlServerTestServer.SaPassword);
            u.Click(T("DataSource.Save"));
            h.ViewModel.Factory.CloseDockable(editor);
            h.ViewModel.OpenConsole(h.Services.DataSources.FindByName("Budget")!);
            var console = await u.RunInConsole(h, "SELECT DB_NAME() AS name");
            console.Results.Single().Rows[0][0].ShouldBe(database);
        }
        finally
        {
            await Server.DropDatabaseAsync(database);
        }
    }
}
