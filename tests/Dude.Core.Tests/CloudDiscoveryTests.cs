using System.Net;
using Azure.Core;
using Dude.Core.Connections;
using Dude.Core.Connections.Cloud;
using Dude.Sdk.Connections;

namespace Dude.Core.Tests;

/// <summary>Finding PostgreSQL databases in AWS, Google Cloud and Azure accounts.</summary>
public class CloudDiscoveryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Http(Func<HttpRequestMessage, string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<(Uri Url, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!, body));
            var (status, text) = answer(request, body);
            return new HttpResponseMessage(status) { Content = new StringContent(text) };
        }
    }

    private sealed class Credential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => throw new NotSupportedException();

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new AccessToken("arm", DateTimeOffset.UtcNow.AddHours(1)));
    }

    private sealed class NoCommands : ICommandRunner
    {
        public Task<CommandResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IRunningCommand Start(string command, Action<string> onOutput) => throw new NotSupportedException();
    }

    private static Func<string, CancellationToken, Task<string?>> NoCode => (_, _) => Task.FromResult<string?>(null);

    private static (CloudDiscovery Discovery, Http Http, FakePlatform Platform) Discovery(Func<HttpRequestMessage, string, (HttpStatusCode, string)> answer)
    {
        var platform = new FakePlatform();
        var http = new Http(answer);
        var tokens = new CloudTokens(platform, new NoCommands()) { Handler = http, AzureCredential = _ => new Credential() };
        return (new CloudDiscovery(tokens), http, platform);
    }

    [Fact]
    [Feature("CONN-0316", "CONN-0084")]
    public async Task Aws_accounts_list_aurora_clusters_and_rds_instances_in_their_regions()
    {
        var (discovery, http, platform) = Discovery((request, body) => body.Contains("DescribeDBClusters", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, "<R><DBCluster><DBClusterIdentifier>c</DBClusterIdentifier><Engine>aurora-postgresql</Engine><Endpoint>c.host</Endpoint></DBCluster></R>")
            : (HttpStatusCode.OK, "<R><DBInstance><DBInstanceIdentifier>i</DBInstanceIdentifier><Engine>postgres</Engine><Endpoint><Address>i.host</Address></Endpoint></DBInstance>"
                + "<DBInstance><DBInstanceIdentifier>no-endpoint</DBInstanceIdentifier><Engine>postgres</Engine></DBInstance></R>"));
        var account = new CloudAccount { Name = "a", Provider = CloudProvider.Aws, SignIn = new CloudSignIn { AwsCredentials = AwsCredentialSource.Keys, AwsAccessKeyId = "AKIA", AwsRegion = "eu-north-1" } };
        var found = await discovery.DiscoverAsync(account, _ => "secret", NoCode, Ct);
        found.Select(d => (d.Name, d.Host, d.Port, d.Region)).ShouldBe([("c", "c.host", 5432, "eu-north-1"), ("i", "i.host", 5432, "eu-north-1")]);
        http.Requests[0].Url.Host.ShouldBe("rds.eu-north-1.amazonaws.com");

        // Regions from the environment; an endpoint override; no region at all.
        platform.Environment["AWS_REGION"] = "ap-east-1";
        platform.Environment["AWS_ENDPOINT_URL_RDS"] = "https://rds.local/";
        await discovery.DiscoverAsync(account with { SignIn = account.SignIn with { AwsRegion = null } }, _ => "secret", NoCode, Ct);
        http.Requests[^1].Url.Host.ShouldBe("rds.local");
        platform.Environment.Remove("AWS_REGION");
        platform.Environment.Remove("AWS_ENDPOINT_URL_RDS");
        platform.Environment["AWS_ENDPOINT_URL"] = "https://aws.local/";
        await discovery.DiscoverAsync(account with { Regions = "us-east-1, us-east-1" }, _ => "secret", NoCode, Ct);
        http.Requests[^1].Url.Host.ShouldBe("aws.local");
        (await Should.ThrowAsync<ConnectionException>(() => discovery.DiscoverAsync(account with { SignIn = account.SignIn with { AwsRegion = null } }, _ => "secret", NoCode, Ct)))
            .Message.ShouldContain("name the AWS regions");

        // The data sources they become.
        var source = found[0].ToDataSource("c (2)");
        source.ShouldSatisfyAllConditions(
            d => d.Name.ShouldBe("c (2)"),
            d => d.Database.ShouldBe("postgres"),
            d => d.Tls.Mode.ShouldBe(TlsMode.Require),
            d => d.PasswordSource.ShouldBe(PasswordSource.Saved),
            d => d.Cloud.AwsRegion.ShouldBe("eu-north-1"),
            d => d.Folder.ShouldBe("Cloud/a"),
            d => d.Comment.ShouldBe("Aurora PostgreSQL · eu-north-1"));
        new DiscoveredDatabase(account with { Name = "x/y" }, "r", "s", "n", "h", 1) { CloudSignIn = true }.ToDataSource("n").ShouldSatisfyAllConditions(
            d => d.PasswordSource.ShouldBe(PasswordSource.AwsIam), d => d.Folder.ShouldBe("Cloud/x-y"));
        new CloudAccount().SecretKey.ShouldStartWith("cloud-account:");
        await Should.ThrowAsync<ArgumentNullException>(() => discovery.DiscoverAsync(null!, _ => null, NoCode, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => discovery.DiscoverAsync(account, null!, NoCode, Ct));
    }

    [Fact]
    [Feature("CONN-0086", "CONN-0084")]
    public async Task Google_accounts_list_cloud_sql_and_alloydb_instances_page_by_page()
    {
        using var dir = new TempDir();
        var adc = dir.Combine("adc.json");
        File.WriteAllText(adc, """{"type":"authorized_user","client_id":"c","client_secret":"s","refresh_token":"r","token_uri":"https://token.local/"}""");
        var (discovery, http, _) = Discovery((request, _) => request.RequestUri!.ToString() switch
        {
            var u when u.StartsWith("https://token.local", StringComparison.Ordinal) => (HttpStatusCode.OK, """{"access_token":"t"}"""),
            var u when u.Contains("sqladmin", StringComparison.Ordinal) && !u.Contains("pageToken", StringComparison.Ordinal) =>
                (HttpStatusCode.OK, """{"items":[{"name":"a","databaseVersion":"POSTGRES_15","ipAddresses":[{"type":"PRIMARY","ipAddress":"1.1.1.1"}]}],"nextPageToken":"n"}"""),
            var u when u.Contains("sqladmin", StringComparison.Ordinal) =>
                (HttpStatusCode.OK, """{"items":[{"name":"b","databaseVersion":"POSTGRES_15","settings":{"databaseFlags":[{"name":"other","value":"on"}]},"ipAddresses":[{"type":"PRIMARY","ipAddress":"2.2.2.2"}]},{"name":"no-ip","databaseVersion":"POSTGRES_15"}]}"""),
            _ => (HttpStatusCode.OK, """{"instances":[{"name":"projects/p/locations/r/clusters/c/instances/i","ipAddress":""},{"name":"x/i","ipAddress":"3.3.3.3"}]}"""),
        });
        var account = new CloudAccount { Name = "g", Provider = CloudProvider.Google, Projects = "p", SignIn = new CloudSignIn { GoogleCredentialsFile = adc } };
        var found = await discovery.DiscoverAsync(account, _ => null, NoCode, Ct);
        found.Select(d => (d.Name, d.Host, d.Region, d.CloudSignIn)).ShouldBe([("a", "1.1.1.1", string.Empty, false), ("b", "2.2.2.2", string.Empty, false), ("x/i", "3.3.3.3", string.Empty, true)]);
        http.Requests.Count(r => r.Url.ToString().Contains("pageToken=n", StringComparison.Ordinal)).ShouldBe(1);
        found[2].ToDataSource("x").PasswordSource.ShouldBe(PasswordSource.GoogleCloud);
        (await Should.ThrowAsync<ConnectionException>(() => discovery.DiscoverAsync(account with { Projects = " " }, _ => null, NoCode, Ct))).Message.ShouldContain("projects");
    }

    [Fact]
    [Feature("CONN-0087", "CONN-0084")]
    public async Task Azure_accounts_list_flexible_servers_of_every_subscription()
    {
        var (discovery, _, _) = Discovery((request, _) => request.RequestUri!.ToString() switch
        {
            var u when u.Contains("flexibleServers", StringComparison.Ordinal) => (HttpStatusCode.OK, """
                {"value":[{"name":"s","properties":{"fullyQualifiedDomainName":"s.example"}},
                          {"name":"t","location":"l","properties":{"fullyQualifiedDomainName":"t.example","authConfig":{"activeDirectoryAuth":"Enabled"}}}]}
                """),
            var u when u.Contains("page2", StringComparison.Ordinal) => (HttpStatusCode.OK, """{"value":[]}"""),
            _ => (HttpStatusCode.OK, """{"value":[{"subscriptionId":"1"}],"nextLink":"https://management.azure.com/page2"}"""),
        });
        var found = await discovery.DiscoverAsync(new CloudAccount { Name = "z", Provider = CloudProvider.Azure }, _ => null, NoCode, Ct);
        found.Select(d => (d.Name, d.Region, d.CloudSignIn)).ShouldBe([("s", string.Empty, false), ("t", "l", false)]);
        found[0].ToDataSource("s").PasswordSource.ShouldBe(PasswordSource.Saved);
        new DiscoveredDatabase(new CloudAccount { Provider = CloudProvider.Azure }, "r", "s", "n", "h", 1) { CloudSignIn = true }.ToDataSource("n").PasswordSource.ShouldBe(PasswordSource.AzureEntra);
    }

    [Fact]
    [Feature("CONN-0084")]
    public async Task Refusals_unreachable_services_and_bad_answers_are_reported()
    {
        var account = new CloudAccount { Name = "z", Provider = CloudProvider.Azure };
        var (refused, _, _) = Discovery((_, _) => (HttpStatusCode.Forbidden, "no"));
        (await Should.ThrowAsync<ConnectionException>(() => refused.DiscoverAsync(account, _ => null, NoCode, Ct))).Message.ShouldContain("Azure refused the request (403): no");
        var (offline, _, _) = Discovery((_, _) => throw new HttpRequestException("offline"));
        (await Should.ThrowAsync<ConnectionException>(() => offline.DiscoverAsync(account, _ => null, NoCode, Ct))).Message.ShouldContain("Azure cannot be reached: offline");
        var (broken, _, _) = Discovery((_, _) => (HttpStatusCode.OK, "<not json"));
        (await Should.ThrowAsync<ConnectionException>(() => broken.DiscoverAsync(account, _ => null, NoCode, Ct))).Message.ShouldContain("z: cloud sign-in failed");
        var aws = new CloudAccount { Name = "a", Provider = CloudProvider.Aws, Regions = "r", SignIn = new CloudSignIn { AwsCredentials = AwsCredentialSource.Keys, AwsAccessKeyId = "A" } };
        (await Should.ThrowAsync<ConnectionException>(() => broken.DiscoverAsync(aws, _ => "s", NoCode, Ct))).Message.ShouldContain("a: cloud sign-in failed");
    }

    [Fact]
    [Feature("CONN-0316", "CONN-0086", "CONN-0084")]
    public async Task Only_reachable_postgresql_databases_are_listed_across_every_page()
    {
        // AWS: clusters and instances of other engines, Aurora members, and a second page.
        var (aws, awsHttp, _) = Discovery((_, body) => body switch
        {
            _ when body.Contains("DescribeDBClusters", StringComparison.Ordinal) && !body.Contains("Marker", StringComparison.Ordinal) =>
                (HttpStatusCode.OK, "<R><DBCluster><DBClusterIdentifier>m</DBClusterIdentifier><Engine>aurora-mysql</Engine></DBCluster><DBCluster><DBClusterIdentifier>x</DBClusterIdentifier></DBCluster><Marker>p 2</Marker></R>"),
            _ when body.Contains("DescribeDBClusters", StringComparison.Ordinal) =>
                (HttpStatusCode.OK, "<R><DBCluster><DBClusterIdentifier>c</DBClusterIdentifier><Engine>aurora-postgresql</Engine><Endpoint>c.host</Endpoint><Port>6432</Port><IAMDatabaseAuthenticationEnabled>true</IAMDatabaseAuthenticationEnabled></DBCluster><Marker></Marker></R>"),
            _ => (HttpStatusCode.OK, "<R><DBInstance><DBInstanceIdentifier>my</DBInstanceIdentifier><Engine>mysql</Engine><Endpoint><Address>my.host</Address></Endpoint></DBInstance>"
                + "<DBInstance><DBInstanceIdentifier>member</DBInstanceIdentifier><Engine>postgres</Engine><DBClusterIdentifier>c</DBClusterIdentifier><Endpoint><Address>m.host</Address></Endpoint></DBInstance>"
                + "<DBInstance><DBInstanceIdentifier>i</DBInstanceIdentifier><Engine>postgres</Engine><Endpoint><Address>i.host</Address><Port>5433</Port></Endpoint></DBInstance></R>"),
        });
        var account = new CloudAccount { Name = "a", Provider = CloudProvider.Aws, SignIn = new CloudSignIn { AwsCredentials = AwsCredentialSource.Keys, AwsAccessKeyId = "AKIA", AwsRegion = "eu-north-1" } };
        var found = await aws.DiscoverAsync(account, _ => "secret", NoCode, Ct);
        found.Select(d => (d.Name, d.Host, d.Port, d.CloudSignIn)).ShouldBe([("c", "c.host", 6432, true), ("i", "i.host", 5433, false)]);
        awsHttp.Requests.Count(r => r.Body.Contains("Marker=p%202", StringComparison.Ordinal)).ShouldBe(1, "the second page is asked for with the first one's marker");

        // Google: other engines, instances without a primary address, lists left out of an answer, and full AlloyDB names.
        using var dir = new TempDir();
        var adc = dir.Combine("adc.json");
        File.WriteAllText(adc, """{"type":"authorized_user","client_id":"c","client_secret":"s","refresh_token":"r","token_uri":"https://token.local/"}""");
        var (google, _, _) = Discovery((request, _) => request.RequestUri!.ToString() switch
        {
            var u when u.StartsWith("https://token.local", StringComparison.Ordinal) => (HttpStatusCode.OK, """{"access_token":"t"}"""),
            var u when u.Contains("sqladmin", StringComparison.Ordinal) && u.Contains("/q/", StringComparison.Ordinal) => (HttpStatusCode.OK, "{}"),
            var u when u.Contains("sqladmin", StringComparison.Ordinal) => (HttpStatusCode.OK, """
                {"items":[{"name":"my","databaseVersion":"MYSQL_8_0","ipAddresses":[{"type":"PRIMARY","ipAddress":"9.9.9.9"}]},{"name":"old"},
                          {"name":"private","databaseVersion":"POSTGRES_16","ipAddresses":[{"type":"PRIVATE","ipAddress":"10.0.0.1"}]},
                          {"name":"iam","region":"europe-west1","databaseVersion":"POSTGRES_16","settings":{"databaseFlags":[{"name":"cloudsql.iam_authentication","value":"on"}]},"ipAddresses":[{"type":"PRIMARY","ipAddress":"4.4.4.4"}]}]}
                """),
            var u when u.Contains("/q/", StringComparison.Ordinal) => (HttpStatusCode.OK, "{}"),
            _ => (HttpStatusCode.OK, """{"instances":[{"name":"projects/p/locations/r/clusters/c/instances/i","ipAddress":"5.5.5.5"},{"name":"no-address"}]}"""),
        });
        var googleAccount = new CloudAccount { Name = "g", Provider = CloudProvider.Google, Projects = "p, q", SignIn = new CloudSignIn { GoogleCredentialsFile = adc } };
        (await google.DiscoverAsync(googleAccount, _ => null, NoCode, Ct)).Select(d => (d.Name, d.Region, d.CloudSignIn))
            .ShouldBe([("iam", "europe-west1", true), ("c/i", "r", true)]);
    }
}
