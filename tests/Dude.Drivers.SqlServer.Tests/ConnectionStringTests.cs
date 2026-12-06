using Dude.Sdk.Connections;
using Dude.Sdk.Drivers;
using Microsoft.Data.SqlClient;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>Connection settings into SqlClient connection strings: sign-in methods, TLS, properties, data sources.</summary>
public sealed class ConnectionStringTests
{
    private static readonly ConnectionSettings Base = new()
    {
        DriverId = "sqlserver",
        Host = "db.example.com",
        Port = 1433,
        User = "ana",
        Password = "secret",
        Database = "sales",
    };

    private static SqlConnectionStringBuilder Build(ConnectionSettings settings) => SqlServerDriver.ConnectionString(settings);

    [Fact]
    public void Named_pipes_and_shared_memory_cannot_connect_from_outside_windows()
    {
        var pipe = Base with { Transport = Transport.Socket, SocketPath = @"\\box\pipe\sql\query" };
        var memory = Base with { Properties = new Dictionary<string, string> { [SqlServerDriver.SharedMemory] = "true" } };
        var network = Base with { Properties = new Dictionary<string, string> { [SqlServerDriver.SharedMemory] = "false" } };
        SqlServerDriver.CannotConnectFrom(pipe, windows: false).ShouldBe("named pipes connect only from Windows; on this computer connect over TCP (host and port).");
        SqlServerDriver.CannotConnectFrom(memory, windows: false).ShouldBe("shared memory connects only from Windows; on this computer connect over TCP (host and port).");
        SqlServerDriver.CannotConnectFrom(network, windows: false).ShouldBeNull();
        SqlServerDriver.CannotConnectFrom(Base, windows: false).ShouldBeNull();
        SqlServerDriver.CannotConnectFrom(pipe, windows: true).ShouldBeNull();
        SqlServerDriver.CannotConnectFrom(memory, windows: true).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => SqlServerDriver.CannotConnectFrom(null!, windows: false));
        ((IDriver)new SqlServerDriver()).CannotConnectHere(pipe).ShouldBe(OperatingSystem.IsWindows() ? null : SqlServerDriver.CannotConnectFrom(pipe, windows: false));
    }

    [Fact]
    public void A_sql_login_session_is_one_connection_without_pooling_retries_or_timeouts_of_its_own()
    {
        var b = Build(Base with { ConnectTimeoutSeconds = 0, ApplicationName = null });
        b.DataSource.ShouldBe("db.example.com,1433");
        b.UserID.ShouldBe("ana");
        b.Password.ShouldBe("secret");
        b.InitialCatalog.ShouldBe("sales");
        b.Pooling.ShouldBeFalse();
        b.MultipleActiveResultSets.ShouldBeFalse();
        b.ConnectRetryCount.ShouldBe(0);
        b.ConnectTimeout.ShouldBe(1);
        b.CommandTimeout.ShouldBe(0);
        b.ApplicationName.ShouldBeEmpty();
        b.IntegratedSecurity.ShouldBeFalse();
        b.Authentication.ShouldBe(SqlAuthenticationMethod.NotSpecified);
        Build(Base with { Database = null, User = null, Password = null }).InitialCatalog.ShouldBeEmpty();
        Build(Base with { Password = null }).Password.ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => SqlServerDriver.ConnectionString(null!));
    }

    [Fact]
    [Feature("CONN-0006")]
    public void Windows_sign_in_uses_the_operating_system_account_and_the_server_spn()
    {
        var b = Build(Base.WithProperty(SqlServerDriver.Authentication, "Windows").WithProperty(SqlServerDriver.ServerSpn, "MSSQLSvc/db.example.com:1433"));
        b.IntegratedSecurity.ShouldBeTrue();
        b.UserID.ShouldBeEmpty();
        b.Password.ShouldBeEmpty();
        b.ServerSPN.ShouldBe("MSSQLSvc/db.example.com:1433");
        Build(Base.WithProperty(SqlServerDriver.Authentication, "")).IntegratedSecurity.ShouldBeFalse();
    }

    [Theory]
    [Feature("CONN-0091")]
#pragma warning disable CS0618 // the deprecated password flow is one of the offered methods
    [InlineData(SqlServerAuth.EntraPassword, SqlAuthenticationMethod.ActiveDirectoryPassword, true)]
#pragma warning restore CS0618
    [InlineData(SqlServerAuth.EntraInteractive, SqlAuthenticationMethod.ActiveDirectoryInteractive, false)]
    [InlineData(SqlServerAuth.EntraDeviceCode, SqlAuthenticationMethod.ActiveDirectoryDeviceCodeFlow, false)]
    [InlineData(SqlServerAuth.EntraServicePrincipal, SqlAuthenticationMethod.ActiveDirectoryServicePrincipal, true)]
    [InlineData(SqlServerAuth.EntraManagedIdentity, SqlAuthenticationMethod.ActiveDirectoryManagedIdentity, false)]
    [InlineData(SqlServerAuth.EntraDefault, SqlAuthenticationMethod.ActiveDirectoryDefault, false)]
    [InlineData(SqlServerAuth.EntraIntegrated, SqlAuthenticationMethod.ActiveDirectoryIntegrated, false)]
    [InlineData(SqlServerAuth.EntraWorkloadIdentity, SqlAuthenticationMethod.ActiveDirectoryWorkloadIdentity, false)]
    public void Entra_id_methods_set_the_authentication_keyword(string name, SqlAuthenticationMethod method, bool password)
    {
        var b = Build(Base.WithProperty(SqlServerDriver.Authentication, name.ToUpperInvariant()));
        b.Authentication.ShouldBe(method);
        b.UserID.ShouldBe(name is SqlServerAuth.EntraDeviceCode or SqlServerAuth.EntraIntegrated ? string.Empty : "ana",
            "the user is the Entra account, client id or managed identity id; device code and integrated sign-in take none");
        b.Password.ShouldBe(password ? "secret" : string.Empty);
        b.IntegratedSecurity.ShouldBeFalse();

        // SqlClient accepts the string it makes (the Azure extension provides the token flows).
        Should.NotThrow(() => new SqlConnection(b.ConnectionString).Dispose());
    }

    [Fact]
    [Feature("CONN-0286")]
    public async Task A_token_of_a_linked_account_signs_in_as_the_access_token_not_in_the_connection_string()
    {
        var token = Base.WithProperty(SqlServerDriver.Authentication, SqlServerAuth.EntraToken.ToUpperInvariant());
        SqlServerDriver.IsTokenSignIn(token).ShouldBeTrue();
        SqlServerDriver.IsTokenSignIn(Base).ShouldBeFalse();
        var b = Build(token);
        b.Authentication.ShouldBe(SqlAuthenticationMethod.NotSpecified);
        b.UserID.ShouldBeEmpty();
        b.Password.ShouldBeEmpty("the token goes to SqlConnection.AccessToken");

        var driver = new SqlServerDriver();
        (await Should.ThrowAsync<ArgumentException>(() => driver.OpenAsync(token with { Password = null }, TestContext.Current.CancellationToken))).Message.ShouldContain("Azure Entra");

        // With a token the connection is tried (no server listens here).
        await Should.ThrowAsync<SqlException>(() => driver.OpenAsync(token with { Host = "127.0.0.1", Port = 1, ConnectTimeoutSeconds = 1 }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Unknown_authentication_fails() =>
        Should.Throw<ArgumentException>(() => Build(Base.WithProperty(SqlServerDriver.Authentication, "pigeon"))).Message.ShouldContain("entra-default");

    [Theory]
    [InlineData(TlsMode.Disable, "Optional", true)]
    [InlineData(TlsMode.Allow, "Optional", true)]
    [InlineData(TlsMode.Prefer, "Optional", true)]
    [InlineData(TlsMode.Require, "Mandatory", true)]
    [InlineData(TlsMode.VerifyCa, "Mandatory", false)]
    [InlineData(TlsMode.VerifyFull, "Mandatory", false)]
    [Feature("CONN-0004")]
    [Feature("CONN-0290")]
    public void Tls_modes_become_encrypt_and_trust(TlsMode mode, string encrypt, bool trust)
    {
        var b = Build(Base with { Tls = new TlsSettings { Mode = mode } });
        b.Encrypt.ShouldBe(SqlConnectionEncryptOption.Parse(encrypt));
        b.TrustServerCertificate.ShouldBe(trust);
        b.HostNameInCertificate.ShouldBeEmpty();
        b.ServerCertificate.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("optional", "Optional")]
    [InlineData("Mandatory", "Mandatory")]
    [InlineData("STRICT", "Strict")]
    [Feature("CONN-0289")]
    public void The_encrypt_property_overrides_the_tls_mode(string value, string encrypt) =>
        Build(Base.WithProperty(SqlServerDriver.Encrypt, value)).Encrypt.ShouldBe(SqlConnectionEncryptOption.Parse(encrypt));

    [Fact]
    [Feature("CONN-0291")]
    public void Certificate_host_name_and_pinned_certificate_are_passed_on()
    {
        var b = Build((Base with { Tls = new TlsSettings { Mode = TlsMode.VerifyFull } })
            .WithProperty(SqlServerDriver.HostNameInCertificate, "sql.internal.example")
            .WithProperty(SqlServerDriver.ServerCertificate, "/certs/server.pem")
            .WithProperty(SqlServerDriver.Encrypt, ""));
        b.HostNameInCertificate.ShouldBe("sql.internal.example");
        b.ServerCertificate.ShouldBe("/certs/server.pem");
        b.Encrypt.ShouldBe(SqlConnectionEncryptOption.Mandatory);
        Should.Throw<ArgumentException>(() => Build(Base.WithProperty(SqlServerDriver.Encrypt, "maybe")));
    }

    [Fact]
    [Feature("CONN-0294")]
    [Feature("CONN-0005")]
    public void Always_encrypted_and_enclave_attestation_settings_are_passed_on()
    {
        var b = Build(Base.WithProperty(SqlServerDriver.ColumnEncryption, "true")
            .WithProperty(SqlServerDriver.AttestationProtocol, "aas")
            .WithProperty(SqlServerDriver.AttestationUrl, "https://att.example/attest/SgxEnclave"));
        b.ColumnEncryptionSetting.ShouldBe(SqlConnectionColumnEncryptionSetting.Enabled);
        b.AttestationProtocol.ShouldBe(SqlConnectionAttestationProtocol.AAS);
        b.EnclaveAttestationUrl.ShouldBe("https://att.example/attest/SgxEnclave");
        Build(Base.WithProperty(SqlServerDriver.ColumnEncryption, "false")).ColumnEncryptionSetting.ShouldBe(SqlConnectionColumnEncryptionSetting.Disabled);
    }

    [Fact]
    [Feature("CONN-0293")]
    public void Driver_properties_and_client_keywords_are_passed_on()
    {
        var b = Build(Base
            .WithProperty(SqlServerDriver.ApplicationIntent, "read-only")
            .WithProperty(SqlServerDriver.MultiSubnetFailover, "true")
            .WithProperty(SqlServerDriver.FailoverPartner, "mirror")
            .WithProperty(SqlServerDriver.PacketSize, "16384")
            .WithProperty(SqlServerDriver.Workstation, "box")
            .WithProperty(SqlServerDriver.ApplicationName, "nightly-report")
            .WithProperty(SqlServerDriver.Language, "Deutsch")
            .WithProperty(SqlServerDriver.LockTimeout, "500")
            .WithProperty(SqlServerDriver.InitCommand, "SET ARITHABORT ON")
            .WithProperty("Connect Retry Count", "3")
            .WithProperty("Load Balance Timeout", "5"));
        b.ApplicationIntent.ShouldBe(ApplicationIntent.ReadOnly);
        b.MultiSubnetFailover.ShouldBeTrue();
        b.FailoverPartner.ShouldBe("mirror");
        b.PacketSize.ShouldBe(16384);
        b.WorkstationID.ShouldBe("box");
        b.ApplicationName.ShouldBe("nightly-report", "a pasted URL's application name overrides DUDE's");
        b.CurrentLanguage.ShouldBe("Deutsch");
        b.ConnectRetryCount.ShouldBe(3);
        b.LoadBalanceTimeout.ShouldBe(5);
        b.ConnectionString.ShouldNotContain("ARITHABORT");
        Build(Base.WithProperty(SqlServerDriver.ApplicationIntent, "read-write")).ApplicationIntent.ShouldBe(ApplicationIntent.ReadWrite);
        Should.Throw<ArgumentException>(() => Build(Base.WithProperty("no such keyword", "1"))).Message.ShouldContain("no such keyword");
    }

    [Fact]
    public void Data_sources_name_the_instance_port_pipe_and_admin_connection()
    {
        SqlServerDriver.DataSource(Base with { Port = null }).ShouldBe("db.example.com");
        SqlServerDriver.DataSource(Base.WithProperty(SqlServerDriver.InstanceName, "PROD") with { Port = null }).ShouldBe(@"db.example.com\PROD");
        SqlServerDriver.DataSource(Base.WithProperty(SqlServerDriver.InstanceName, "PROD")).ShouldBe(@"db.example.com\PROD,1433");
        SqlServerDriver.DataSource(Base with { Host = "fe80::1" }).ShouldBe("[fe80::1],1433");
        SqlServerDriver.DataSource(Base.WithProperty(SqlServerDriver.AdminConnection, "true")).ShouldBe("admin:db.example.com,1433");
        SqlServerDriver.DataSource(Base.WithProperty(SqlServerDriver.AdminConnection, "false")).ShouldBe("db.example.com,1433");
        SqlServerDriver.DataSource(Base with { Transport = Transport.Socket }).ShouldBe(@"np:\\.\pipe\sql\query");
        SqlServerDriver.DataSource(Base with { Transport = Transport.Socket, SocketPath = @"\\db\pipe\MSSQL$X\sql\query" }).ShouldBe(@"np:\\db\pipe\MSSQL$X\sql\query");
    }

    [Fact]
    [Feature("CONN-0112")]
    public void Shared_memory_connects_with_lpc_to_the_local_instance_without_a_port()
    {
        var shared = Base.WithProperty(SqlServerDriver.SharedMemory, "true") with { Host = "localhost" };
        SqlServerDriver.DataSource(shared).ShouldBe("lpc:localhost");
        SqlServerDriver.DataSource(shared.WithProperty(SqlServerDriver.InstanceName, "SQLEXPRESS")).ShouldBe(@"lpc:localhost\SQLEXPRESS");
        SqlServerDriver.DataSource(Base.WithProperty(SqlServerDriver.SharedMemory, "false")).ShouldBe("db.example.com,1433");
        var builder = Build(shared);
        builder.DataSource.ShouldBe("lpc:localhost");
        builder.ConnectionString.ShouldNotContain("shared_memory");
        SqlServerDriver.Instance.Info.Properties.Single(p => p.Name == SqlServerDriver.SharedMemory).WindowsOnly.ShouldBeTrue();
    }

    [Fact]
    public void Session_setup_runs_the_lock_timeout_and_init_command()
    {
        SqlServerDriver.SessionSetup(Base).ShouldBeEmpty();
        SqlServerDriver.SessionSetup(Base.WithProperty(SqlServerDriver.LockTimeout, "2500").WithProperty(SqlServerDriver.InitCommand, "SET DATEFIRST 1"))
            .ShouldBe(["SET LOCK_TIMEOUT 2500", "SET DATEFIRST 1"]);
        Should.Throw<FormatException>(() => SqlServerDriver.SessionSetup(Base.WithProperty(SqlServerDriver.LockTimeout, "1; DROP TABLE x")));
    }

    [Fact]
    public void Describes_the_driver()
    {
        IDriver driver = SqlServerDriver.Instance;
        driver.Info.Id.ShouldBe("sqlserver");
        driver.Info.DefaultPort.ShouldBe(1433);
        driver.Info.UrlSchemes.ShouldContain("jdbc:sqlserver");
        driver.Info.Properties.Select(p => p.Name).ShouldBeUnique();
        driver.Info.Properties.Single(p => p.Name == SqlServerDriver.Authentication).Choices.ShouldBe(SqlServerAuth.All);
        driver.Info.ClientVersion!.ShouldStartWith("8.");
        driver.Dialect.ShouldBeSameAs(SqlServerDialect.Instance);
        driver.CreateDmlBuilder().ShouldBeOfType<SqlServerDmlBuilder>();
    }

    [Fact]
    [Feature("CONN-0014")]
    public void The_pooling_property_keeps_server_connections_for_reuse_and_the_pool_can_be_cleared()
    {
        Build(Base with { Properties = new Dictionary<string, string> { ["pooling"] = "true" } }).Pooling.ShouldBeTrue();
        Build(Base with { Properties = new Dictionary<string, string> { ["pooling"] = "false" } }).Pooling.ShouldBeFalse();
        SqlServerDriver.Instance.Info.Properties.ShouldContain(p => p.Name == SqlServerDriver.Pooling && p.DefaultValue == "false");
        Should.NotThrow(SqlServerDriver.Instance.ClearPools);
    }
}
