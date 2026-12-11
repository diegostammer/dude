using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>The SQL Server side of a Managed Instance link, on SQL Server 2022 with Always On enabled.</summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class ManagedInstanceLinkTests(SqlServerTestServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LinkSetup Setup(string database, string tag) => new()
    {
        Databases = [database],
        AvailabilityGroup = $"AG_{tag}",
        DistributedGroup = $"DAG_{tag}",
        InstanceAvailabilityGroup = $"MI_AG_{tag}",
        InstanceName = "contoso-mi",
        InstanceHost = "contoso-mi.abc123.database.windows.net",
        SourceEndpoint = "TCP://sql.contoso.local:5022",
        Certificate = $"link_cert_{tag}",
        InstanceCertificate = "0x3082ABCDEF",
        MasterKeyPassword = "Link-Key-2026!",
    };

    [Fact]
    [Feature("XFER-0051")]
    public async Task Readiness_checks_report_the_server_the_endpoint_and_each_database()
    {
        var simple = await server.NewDatabaseAsync("mil_simple");
        await server.ExecuteAsync($"ALTER DATABASE [{simple}] SET RECOVERY SIMPLE");
        var ready = await server.NewDatabaseAsync("mil_ready");
        await server.ExecuteAsync($"ALTER DATABASE [{ready}] SET RECOVERY FULL; BACKUP DATABASE [{ready}] TO DISK = N'/tmp/{ready}.bak' WITH INIT");

        var checks = await ManagedInstanceLink.CheckAsync(server.ConnectionString(), [simple, ready, "missing_db"], Ct);
        checks.Single(c => c.Name == "version").ShouldSatisfyAllConditions(c => c.Passed.ShouldBeTrue(), c => c.Detail.ShouldStartWith("16."));
        checks.Single(c => c.Name == "always-on").Passed.ShouldBeTrue("the test server runs with MSSQL_ENABLE_HADR=1");
        checks.Single(c => c.Name == "master-key").Passed.ShouldBeTrue();
        checks.Single(c => c.Name == "endpoint").Detail.ShouldNotBeEmpty();
        checks.Single(c => c.Name == $"database:{simple}").ShouldSatisfyAllConditions(c => c.Passed.ShouldBeFalse(), c => c.Detail.ShouldContain("SIMPLE"), c => c.Detail.ShouldContain("no full backup"));
        checks.Single(c => c.Name == $"database:{ready}").ShouldSatisfyAllConditions(c => c.Passed.ShouldBeTrue(), c => c.Detail.ShouldStartWith("FULL"));
        checks.Single(c => c.Name == "database:missing_db").Detail.ShouldBe("not found");
        (await ManagedInstanceLink.CheckAsync(server.ConnectionString(), [], Ct)).Single(c => c.Name == "databases").Passed.ShouldBeFalse();
        await Should.ThrowAsync<ArgumentNullException>(() => ManagedInstanceLink.CheckAsync(server.ConnectionString(), null!, Ct));
    }

    [Fact]
    [Feature("XFER-0051")]
    public async Task The_certificate_endpoint_and_availability_groups_are_created_and_the_link_fails_over()
    {
        var database = await server.NewDatabaseAsync("mil_link");
        await server.ExecuteAsync($"ALTER DATABASE [{database}] SET RECOVERY FULL; BACKUP DATABASE [{database}] TO DISK = N'/tmp/{database}.bak' WITH INIT");
        var tag = database[^8..];
        var setup = Setup(database, tag);

        var blob = await ManagedInstanceLink.CreateCertificateAsync(server.ConnectionString(), setup, Ct);
        blob.ShouldStartWith("0x");
        (await ManagedInstanceLink.CreateCertificateAsync(server.ConnectionString(), setup, Ct)).ShouldBe(blob, "a second run keeps the certificate");

        // The instance's certificate must be a real one for SQL Server to load it.
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        using var certificate = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=contoso-mi", rsa, System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        setup = setup with { InstanceCertificate = "0x" + Convert.ToHexString(certificate.RawData), InstanceName = $"mi{tag}" };
        await ManagedInstanceLink.CreateGroupsAsync(server.ConnectionString(), setup, Ct);
        var groups = await server.RowsAsync($"SELECT name, is_distributed FROM sys.availability_groups WHERE name IN (N'AG_{tag}', N'DAG_{tag}') ORDER BY name");
        groups.Select(g => ((string)g[0]!, (bool)g[1]!)).ShouldBe([($"AG_{tag}", false), ($"DAG_{tag}", true)]);
        (await server.ScalarAsync($"SELECT COUNT(*) FROM sys.certificates WHERE name = N'mi{tag}_certificate'")).ShouldBe(1);
        (await server.ScalarAsync("SELECT COUNT(*) FROM sys.database_mirroring_endpoints")).ShouldBe(1);

        var again = await ManagedInstanceLink.CheckAsync(server.ConnectionString(), [database], Ct);
        again.Single(c => c.Name == "endpoint").Detail.ShouldContain(" · ");
        again.Single(c => c.Name == $"database:{database}").Detail.ShouldContain("already in an availability group");

        // The planned failover's T-SQL step: the distributed group's role here becomes secondary.
        await ManagedInstanceLink.DemoteAsync(server.ConnectionString(), $"DAG_{tag}", Ct);

        await server.ExecuteAsync($"DROP AVAILABILITY GROUP [DAG_{tag}]; DROP AVAILABILITY GROUP [AG_{tag}];");
    }

    [Fact]
    [Feature("XFER-0051")]
    public void The_script_shows_every_step_with_quoted_names_and_only_hexadecimal_certificates()
    {
        var setup = Setup("sales]db", "x") with { Synchronous = true };
        var script = ManagedInstanceLink.Script(setup, "SQL01");
        script.ShouldContain("CREATE MASTER KEY ENCRYPTION BY PASSWORD = N'Link-Key-2026!'");
        script.ShouldContain("CREATE CERTIFICATE [contoso-mi_certificate] FROM BINARY = 0x3082ABCDEF;");
        script.ShouldContain("FOR DATABASE [sales]]db]");
        script.ShouldContain("REPLICA ON N'SQL01'");
        script.ShouldContain("AVAILABILITY_MODE = SYNCHRONOUS_COMMIT, FAILOVER_MODE = MANUAL, SEEDING_MODE = AUTOMATIC);");
        script.ShouldContain("Server=[contoso-mi]', AVAILABILITY_MODE = ASYNCHRONOUS_COMMIT", Case.Sensitive, "the distributed group starts asynchronous");
        script.ShouldContain("LISTENER_URL = N'tcp://contoso-mi.abc123.database.windows.net:5022;Server=[contoso-mi]'");
        ManagedInstanceLink.Script(setup with { InstanceCertificate = null, Synchronous = false }).ShouldSatisfyAllConditions(
            s => s.ShouldNotContain("FROM BINARY"),
            s => s.ShouldContain("ASYNCHRONOUS_COMMIT"),
            s => s.ShouldContain("REPLICA ON N'<this server>'"));
        ManagedInstanceLink.Script(setup with { InstanceCertificate = "ABCD" }).ShouldContain("FROM BINARY = 0xABCD;");
        Should.Throw<FormatException>(() => ManagedInstanceLink.Script(setup with { InstanceCertificate = "0x12; DROP TABLE t" }));
        Should.Throw<FormatException>(() => ManagedInstanceLink.Script(setup with { InstanceCertificate = "0x" }));
        Should.Throw<ArgumentNullException>(() => ManagedInstanceLink.Script(null!));
        ManagedInstanceLink.FailoverScript("D]AG").ShouldBe("ALTER AVAILABILITY GROUP [D]]AG] SET (ROLE = SECONDARY);");
    }

    [Fact]
    [Feature("XFER-0051")]
    public void Each_check_says_what_stands_in_the_way()
    {
        ManagedInstanceLink.ServerChecks(12, "12.0.6024.0", "Enterprise Edition", false, false).Select(c => (c.Name, c.Passed, c.Detail)).ShouldBe(
            [("version", false, "12.0.6024.0 · Enterprise Edition"), ("always-on", false, "disabled"), ("master-key", true, "created by the setup")]);
        ManagedInstanceLink.ServerChecks(16, "16.0", "Express Edition (64-bit)", true, true).Select(c => c.Passed).ShouldBe([false, true, true]);
        ManagedInstanceLink.ServerChecks(16, "16.0", "Developer Edition (64-bit)", true, true).First().Passed.ShouldBeTrue();
        ManagedInstanceLink.EndpointCheck([]).ShouldBe(new LinkCheck("endpoint", true, "created by the setup (port 5022)"));
        ManagedInstanceLink.EndpointCheck(["Hadr", "STARTED", 5022, "WINDOWS NEGOTIATE", ""]).ShouldBe(new LinkCheck("endpoint", false, "Hadr · STARTED · 5022 · WINDOWS NEGOTIATE"));
        ManagedInstanceLink.EndpointCheck(["Hadr", "STOPPED", 5022, "CERTIFICATE", "c"]).Passed.ShouldBeFalse();
        ManagedInstanceLink.EndpointCheck(["Hadr", "STARTED", 5022, "WINDOWS NEGOTIATE, CERTIFICATE", "c"]).ShouldBe(new LinkCheck("endpoint", true, "Hadr · STARTED · 5022 · WINDOWS NEGOTIATE, CERTIFICATE · c"));
        ManagedInstanceLink.DatabaseCheck("d", "FULL", "ONLINE", true, true).ShouldBe(new LinkCheck("database:d", false, "already in an availability group"));
    }

    [Fact]
    [Feature("XFER-0051")]
    public async Task Missing_setups_are_refused()
    {
        await Should.ThrowAsync<ArgumentNullException>(() => ManagedInstanceLink.CreateCertificateAsync(server.ConnectionString(), null!, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => ManagedInstanceLink.CreateGroupsAsync(server.ConnectionString(), null!, Ct));
    }
}
