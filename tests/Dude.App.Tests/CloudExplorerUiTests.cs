using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Connections.Cloud;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>The cloud explorer: accounts, their databases by region and service, and adding them as data sources.</summary>
public class CloudExplorerUiTests
{
    private const string Clusters = """
        <DescribeDBClustersResponse xmlns="http://rds.amazonaws.com/doc/2014-10-31/"><DescribeDBClustersResult><DBClusters>
        <DBCluster><DBClusterIdentifier>orders</DBClusterIdentifier><Engine>aurora-postgresql</Engine><Endpoint>orders.cluster-abc.eu-west-1.rds.amazonaws.com</Endpoint>
        <Port>5432</Port><MasterUsername>app</MasterUsername><DatabaseName>orders</DatabaseName><IAMDatabaseAuthenticationEnabled>true</IAMDatabaseAuthenticationEnabled></DBCluster>
        <DBCluster><DBClusterIdentifier>legacy</DBClusterIdentifier><Engine>aurora-mysql</Engine><Endpoint>legacy.example</Endpoint><Port>3306</Port></DBCluster>
        </DBClusters></DescribeDBClustersResult></DescribeDBClustersResponse>
        """;

    private const string InstancesPage1 = """
        <DescribeDBInstancesResponse><DescribeDBInstancesResult><Marker>page-2</Marker><DBInstances>
        <DBInstance><DBInstanceIdentifier>orders-1</DBInstanceIdentifier><Engine>aurora-postgresql</Engine><DBClusterIdentifier>orders</DBClusterIdentifier></DBInstance>
        <DBInstance><DBInstanceIdentifier>billing</DBInstanceIdentifier><Engine>postgres</Engine><Endpoint><Address>billing.abc.eu-west-1.rds.amazonaws.com</Address><Port>5433</Port></Endpoint>
        <MasterUsername>postgres</MasterUsername><IAMDatabaseAuthenticationEnabled>false</IAMDatabaseAuthenticationEnabled></DBInstance>
        </DBInstances></DescribeDBInstancesResult></DescribeDBInstancesResponse>
        """;

    private const string InstancesPage2 = """
        <DescribeDBInstancesResponse><DescribeDBInstancesResult><DBInstances>
        <DBInstance><DBInstanceIdentifier>shop</DBInstanceIdentifier><Engine>mysql</Engine><Endpoint><Address>shop.example</Address><Port>3306</Port></Endpoint></DBInstance>
        </DBInstances></DescribeDBInstancesResult></DescribeDBInstancesResponse>
        """;

    private static (int, string) Answer(HttpRequestMessage request, string body)
    {
        var url = request.RequestUri!.ToString();
        return url switch
        {
            _ when url.Contains("rds.", StringComparison.Ordinal) && body.Contains("DescribeDBClusters", StringComparison.Ordinal) => (200, Clusters),
            _ when url.Contains("rds.", StringComparison.Ordinal) => (200, body.Contains("Marker=page-2", StringComparison.Ordinal) ? InstancesPage2 : InstancesPage1),
            _ when url.Contains("oauth2", StringComparison.Ordinal) => (200, """{"access_token":"ya29.admin","expires_in":3600}"""),
            _ when url.Contains("sqladmin", StringComparison.Ordinal) => (200, """
                {"items":[{"name":"reports","databaseVersion":"POSTGRES_16","region":"europe-west1","ipAddresses":[{"type":"PRIVATE","ipAddress":"10.0.0.1"},{"type":"PRIMARY","ipAddress":"34.1.2.3"}],
                 "settings":{"databaseFlags":[{"name":"cloudsql.iam_authentication","value":"on"}]}},
                 {"name":"wordpress","databaseVersion":"MYSQL_8_0","region":"europe-west1","ipAddresses":[{"type":"PRIMARY","ipAddress":"34.9.9.9"}]}]}
                """),
            _ when url.Contains("alloydb", StringComparison.Ordinal) => (200, """
                {"instances":[{"name":"projects/acme/locations/us-central1/clusters/analytics/instances/primary","ipAddress":"10.1.0.5"}]}
                """),
            _ when url.EndsWith("subscriptions?api-version=2022-12-01", StringComparison.Ordinal) => (200, """{"value":[{"subscriptionId":"sub-1"}]}"""),
            _ when url.Contains("flexibleServers", StringComparison.Ordinal) => (200, """
                {"value":[{"name":"payments","location":"westeurope","properties":{"fullyQualifiedDomainName":"payments.postgres.database.azure.com",
                 "administratorLogin":"pgadmin","authConfig":{"activeDirectoryAuth":"Enabled","passwordAuth":"Disabled"}}}]}
                """),
            _ => (404, "unknown " + url),
        };
    }

    [AvaloniaFact]
    [Feature("CONN-0157", "CONN-0084", "CONN-0316", "CONN-0086", "CONN-0087")]
    public async Task Cloud_accounts_list_their_databases_by_region_and_service_and_add_them_as_data_sources()
    {
        var http = new FakeCloudHandler(Answer);
        var azure = new FakeAzureCredential("arm-token");
        using var h = new Harness(s =>
        {
            s.Cloud.Handler = http;
            s.Cloud.AzureCredential = _ => azure;
        });
        var adc = Path.Combine(h.Root, "adc.json");
        await File.WriteAllTextAsync(adc, """{"type":"authorized_user","client_id":"c","client_secret":"s","refresh_token":"r","token_uri":"https://oauth2.example/token"}""", TestContext.Current.CancellationToken);
        var u = new User(h);
        u.RunCommand("Cmd.CloudExplorer");
        var cloud = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<CloudExplorerViewModel>();
        u.Find<TextBlock>(T("Cloud.NoAccounts")).ShouldNotBeNull();

        // AWS: an access key, the regions to look in; Aurora clusters and RDS instances, page after page.
        u.Click(T("Cloud.AddAws"));
        u.FillField(T("Cloud.AccountName"), "Production AWS");
        u.Pick(T("Cloud.AwsCredentials"), T("Aws.Credentials.Keys"));
        u.FillField(T("Cloud.AwsAccessKeyId"), "AKIAPROD");
        u.FillField(T("Cloud.AwsSecretKey"), "prod-secret");
        u.FillField(T("Cloud.AwsRole"), string.Empty);
        u.FillField(T("Cloud.Regions"), "eu-west-1");
        u.Click(T("Cloud.Discover"));
        var aws = cloud.Accounts.Single();
        await Until(() => !aws.IsBusy, "the AWS databases");
        aws.StatusIsError.ShouldBeFalse(aws.Status);
        aws.Groups.Select(g => g.Title).ShouldBe(["eu-west-1 · Aurora PostgreSQL", "eu-west-1 · RDS for PostgreSQL"]);
        http.Requests.Count(r => r.Body.Contains("DescribeDBInstances", StringComparison.Ordinal)).ShouldBe(2);
        http.Requests[0].Request.Headers.GetValues("Authorization").Single().ShouldContain("Credential=AKIAPROD/");
        h.Services.Settings.Current.Connectivity.CloudAccounts.Single().Name.ShouldBe("Production AWS");
        h.Services.Secrets.Get(aws.Account.SecretKey).ShouldBe("prod-secret");

        // Google Cloud: projects from Application Default Credentials; Cloud SQL and AlloyDB.
        u.Click(T("Cloud.AddGoogle"));
        var google = cloud.Accounts[1];
        u.TypeInto(u.All<TextBox>(h, T("Cloud.AccountName"))[1], "Analytics GCP");
        u.FillField(T("Cloud.Projects"), "acme");
        u.FillField(T("Cloud.GoogleFile"), adc);
        u.Click(u.All<Button>(h, T("Cloud.Discover"))[1]);
        await Until(() => !google.IsBusy, "the Google databases");
        google.StatusIsError.ShouldBeFalse(google.Status);
        google.Groups.SelectMany(g => g.Instances).Select(i => i.Name).ShouldBe(["analytics/primary", "reports"], ignoreOrder: true);

        // Azure: the subscriptions the Entra sign-in sees, and their flexible servers.
        u.Click(T("Cloud.AddAzure"));
        var azureAccount = cloud.Accounts[2];
        u.FillField(T("Cloud.AzureTenant"), "contoso.onmicrosoft.com");
        u.Check(T("Cloud.AzureBrowser"));
        u.Click(u.All<Button>(h, T("Cloud.Discover"))[2]);
        await Until(() => !azureAccount.IsBusy, "the Azure servers");
        azureAccount.Groups.Single().Title.ShouldBe("westeurope · Azure Database for PostgreSQL");
        azure.Scopes.ShouldContain(CloudDiscovery.AzureManagementScope);
        h.Screenshot("97-cloud-explorer");

        // Ticked databases become data sources that sign in the way the server allows.
        u.Check("orders");
        u.Check("billing");
        u.Check("reports");
        u.Check("payments");
        u.Click(T("Cloud.AddSelected"));
        cloud.Status.ShouldBe(Localization.Loc.Instance.Format("Cloud.Added", 4));
        var orders = h.Services.DataSources.FindByName("orders").ShouldNotBeNull();
        orders.ShouldSatisfyAllConditions(
            d => d.Host.ShouldBe("orders.cluster-abc.eu-west-1.rds.amazonaws.com"),
            d => d.User.ShouldBe("app"),
            d => d.Database.ShouldBe("orders"),
            d => d.PasswordSource.ShouldBe(PasswordSource.AwsIam),
            d => d.Cloud.AwsRegion.ShouldBe("eu-west-1"),
            d => d.Cloud.AwsAccessKeyId.ShouldBe("AKIAPROD"),
            d => d.Folder.ShouldBe("Cloud/Production AWS"));
        h.Services.DataSources.FindByName("billing")!.ShouldSatisfyAllConditions(d => d.Port.ShouldBe(5433), d => d.PasswordSource.ShouldBe(PasswordSource.Saved));
        h.Services.DataSources.FindByName("reports")!.PasswordSource.ShouldBe(PasswordSource.GoogleCloud);
        h.Services.DataSources.FindByName("payments")!.ShouldSatisfyAllConditions(d => d.PasswordSource.ShouldBe(PasswordSource.AzureEntra), d => d.User.ShouldBe("pgadmin"));
        u.TreeRow("orders").ShouldNotBeNull();

        // An account without a name is called after its provider.
        u.TypeInto(u.All<TextBox>(h, T("Cloud.AccountName"))[2], "  ");
        u.Click(u.All<Button>(h, T("Cloud.SaveAccount"))[2]);
        h.Services.Settings.Current.Connectivity.CloudAccounts.ShouldContain(a => a.Name == T("Cloud.Provider.Azure"));

        // Saving and removing accounts.
        u.Click(u.All<Button>(h, T("Cloud.SaveAccount"))[0]);
        aws.Status.ShouldBe(T("Cloud.Saved"));
        u.Click(u.All<Button>(h, T("Cloud.RemoveAccount"))[2]);
        cloud.Accounts.Count.ShouldBe(2);
        h.Services.Settings.Current.Connectivity.CloudAccounts.Count.ShouldBe(2);
    }

    [AvaloniaFact]
    [Feature("CONN-0316", "CONN-0084")]
    public async Task An_aws_profile_account_finds_its_regions_and_reports_what_goes_wrong()
    {
        var http = new FakeCloudHandler((_, _) => (403, "<Error><Message>not authorized</Message></Error>"));
        using var h = new Harness(s => s.Cloud.Handler = http);
        h.Services.Settings.Current.Connectivity.CloudAccounts.Add(new CloudAccount { Provider = CloudProvider.Aws, Name = "Old", Regions = "us-east-1" });
        var u = new User(h);
        u.RunCommand("Cmd.CloudExplorer");
        var cloud = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<CloudExplorerViewModel>();
        var account = cloud.Accounts.Single();
        u.Pick(T("Cloud.AwsCredentials"), T("Aws.Credentials.Keys"));
        u.FillField(T("Cloud.AwsAccessKeyId"), "AKIA");
        u.FillField(T("Cloud.AwsSecretKey"), "s");
        u.Click(T("Cloud.Discover"));
        await Until(() => !account.IsBusy, "the refused request");
        account.StatusIsError.ShouldBeTrue();
        account.Status.ShouldNotBeNull().ShouldContain("refused the request (403)");

        u.Pick(T("Cloud.AwsCredentials"), T("Aws.Credentials.Profile"));
        u.FillField(T("Cloud.AwsProfile"), "nowhere-" + Guid.NewGuid().ToString("N"));
        u.Click(T("Cloud.Discover"));
        await Until(() => !account.IsBusy, "the missing profile");
        account.Status.ShouldNotBeNull().ShouldContain("no AWS profile named nowhere-");
    }

    [AvaloniaFact]
    [Feature("CONN-0316")]
    public async Task A_sign_in_code_the_cloud_explorer_needs_is_asked_in_the_window()
    {
        using var h = new Harness();
        var u = new User(h);
        u.RunCommand("Cmd.CloudExplorer");
        var cloud = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<CloudExplorerViewModel>();
        var code = cloud.AskCode("Enter the code", TestContext.Current.CancellationToken);
        await Until(() => h.ViewModel.Prompt.IsOpen, "the code question");
        h.ViewModel.Prompt.Title.ShouldBe("Enter the code");
        u.Answer("123456");
        (await code).ShouldBe("123456");
    }
}
