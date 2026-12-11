using Dude.Sdk.Connections;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>sqlserver://, jdbc:sqlserver:// and ADO.NET strings into connection settings, and settings back to a URL.</summary>
public sealed class UrlTests
{
    private static ConnectionSettings Parse(string text) => SqlServerDriver.Instance.ParseUrl(text);

    [Fact]
    public void Parses_sqlserver_urls()
    {
        var s = Parse("sqlserver://ana%40corp:p%3Ass@db.example.com:1500/sales%20db?tls=verify-full&connect-timeout=7&command-timeout=30&application-name=My+App&packet_size=4096&flag");
        s.DriverId.ShouldBe("sqlserver");
        s.User.ShouldBe("ana@corp");
        s.Password.ShouldBe("p:ss");
        s.Host.ShouldBe("db.example.com");
        s.Port.ShouldBe(1500);
        s.Database.ShouldBe("sales db");
        s.Tls.Mode.ShouldBe(TlsMode.VerifyFull);
        s.ConnectTimeoutSeconds.ShouldBe(7);
        s.CommandTimeoutSeconds.ShouldBe(30);
        s.ApplicationName.ShouldBe("My App");
        s.Property(SqlServerDriver.PacketSize).ShouldBe("4096");
        s.Property("flag").ShouldBe(string.Empty);

        var instance = Parse(@"mssql://sa@db\SQLEXPRESS/master");
        instance.Host.ShouldBe("db");
        instance.Port.ShouldBeNull();
        instance.Property(SqlServerDriver.InstanceName).ShouldBe("SQLEXPRESS");
        instance.Tls.Mode.ShouldBe(TlsMode.Prefer);
        instance.Password.ShouldBeNull();

        var ipv6 = Parse("sqlserver://[::1]:1444");
        ipv6.Host.ShouldBe("::1");
        ipv6.Port.ShouldBe(1444);
        ipv6.Database.ShouldBeNull();
        Parse("sqlserver://[fe80::1]").Host.ShouldBe("fe80::1");
        Parse("sqlserver://[fe80::2").Host.ShouldBe("fe80::2");
        Parse("SQLSERVER://host/").Database.ShouldBeNull();
        Parse("sqlserver://").Host.ShouldBe("localhost");
        Parse("sqlserver://h?application-name=").ApplicationName.ShouldBeNull();
        Parse("sqlserver://h?pipe=%5C%5C.%5Cpipe%5Cmssql%5Cquery").SocketPath.ShouldBe(@"\\.\pipe\mssql\query");
        Should.Throw<FormatException>(() => Parse("sqlserver://h?tls=sometimes"));
    }

    [Fact]
    public void Parses_ado_net_connection_strings()
    {
        var s = Parse("Server=tcp:db.example.com\\PROD,1501;Initial Catalog=Sales;User ID=ana;Password='a;b';Encrypt=True;TrustServerCertificate=False;" +
            "Connection Timeout=9;Application Name=Reports;MultiSubnetFailover=Yes;ApplicationIntent=ReadOnly;Column Encryption Setting=Enabled;" +
            "Enclave Attestation Url=https://att.example/attest;Attestation Protocol=AAS;Workstation ID=box;Current Language=Deutsch;" +
            "Failover Partner=mirror;Server SPN=MSSQLSvc/db:1501;Packet Size=4096;Persist Security Info=False");
        s.Host.ShouldBe("db.example.com");
        s.Port.ShouldBe(1501);
        s.Database.ShouldBe("Sales");
        s.User.ShouldBe("ana");
        s.Password.ShouldBe("a;b");
        s.Tls.Mode.ShouldBe(TlsMode.VerifyFull);
        s.ConnectTimeoutSeconds.ShouldBe(9);
        s.ApplicationName.ShouldBe("Reports");
        s.Properties.ShouldBe(new Dictionary<string, string>
        {
            [SqlServerDriver.InstanceName] = "PROD",
            [SqlServerDriver.MultiSubnetFailover] = "true",
            [SqlServerDriver.ApplicationIntent] = "read-only",
            [SqlServerDriver.ColumnEncryption] = "true",
            [SqlServerDriver.AttestationUrl] = "https://att.example/attest",
            [SqlServerDriver.AttestationProtocol] = "AAS",
            [SqlServerDriver.Workstation] = "box",
            [SqlServerDriver.Language] = "Deutsch",
            [SqlServerDriver.FailoverPartner] = "mirror",
            [SqlServerDriver.ServerSpn] = "MSSQLSvc/db:1501",
            [SqlServerDriver.PacketSize] = "4096",
            ["persist security info"] = "False",
        }, ignoreOrder: true);

        var local = Parse("Data Source=.;Integrated Security=SSPI;Encrypt=Optional;ApplicationIntent=ReadWrite;MultiSubnetFailover=no;Column Encryption Setting=Disabled");
        local.Host.ShouldBe("localhost");
        local.Port.ShouldBeNull();
        local.Tls.Mode.ShouldBe(TlsMode.Prefer);
        local.Property(SqlServerDriver.Authentication).ShouldBe(SqlServerAuth.Windows);
        local.Property(SqlServerDriver.ApplicationIntent).ShouldBe("read-write");
        local.Property(SqlServerDriver.MultiSubnetFailover).ShouldBe("false");
        local.Property(SqlServerDriver.ColumnEncryption).ShouldBe("false");

        Parse("Server=(local);Trusted_Connection=true").Host.ShouldBe("localhost");
        Parse("Server=(local);Trusted_Connection=no").Property(SqlServerDriver.Authentication).ShouldBeNull();
        Parse(@"Server=(localdb)\MSSQLLocalDB").Host.ShouldBe(@"(localdb)\MSSQLLocalDB");
        Parse("Server=[::1],1433").Host.ShouldBe("::1");
        Parse("Server=lpc:.").Host.ShouldBe("localhost");
        Parse("Server=lpc:.").Property(SqlServerDriver.SharedMemory).ShouldBe("true");
        Parse("Server=tcp:db1").Property(SqlServerDriver.SharedMemory).ShouldBeNull();
        var admin = Parse("Server=admin:db1");
        admin.Host.ShouldBe("db1");
        admin.Property(SqlServerDriver.AdminConnection).ShouldBe("true");
        var pipe = Parse(@"Server=np:\\db1\pipe\sql\query;Database=x");
        pipe.Transport.ShouldBe(Transport.Socket);
        pipe.SocketPath.ShouldBe(@"\\db1\pipe\sql\query");
        Parse("Server=h;TrustServerCertificate=true").Tls.Mode.ShouldBe(TlsMode.Require);
        Parse("Server=h").Tls.Mode.ShouldBe(TlsMode.Prefer);
        Should.Throw<FormatException>(() => Parse("Server=h;Encrypt=perhaps"));
        Should.Throw<FormatException>(() => Parse("Server=h;=x;'"));
        Should.Throw<FormatException>(() => Parse("db.example.com"));
    }

    [Fact]
    [Feature("CONN-0289")]
    public void Strict_encryption_keeps_the_encrypt_property()
    {
        var s = Parse("Server=h;Encrypt=Strict;HostNameInCertificate=cert.example;ServerCertificate=/etc/server.pem");
        s.Tls.Mode.ShouldBe(TlsMode.VerifyFull);
        s.Property(SqlServerDriver.Encrypt).ShouldBe("strict");
        s.Property(SqlServerDriver.HostNameInCertificate).ShouldBe("cert.example");
        s.Property(SqlServerDriver.ServerCertificate).ShouldBe("/etc/server.pem");
        var builder = SqlServerDriver.ConnectionString(s);
        builder.Encrypt.ShouldBe(Microsoft.Data.SqlClient.SqlConnectionEncryptOption.Strict);
        builder.HostNameInCertificate.ShouldBe("cert.example");
        builder.ServerCertificate.ShouldBe("/etc/server.pem");
    }

    [Fact]
    public void Parses_jdbc_urls()
    {
        var s = Parse(@"jdbc:sqlserver://db.example.com\PROD:1502;databaseName=Sales;user=ana;password={a;b}}c};encrypt=true;trustServerCertificate=true;" +
            "loginTimeout=8;queryTimeout=60;applicationName=Batch;sendStringParametersAsUnicode=false;authentication=ActiveDirectoryPassword;hostNameInCertificate=*.example.com");
        s.Host.ShouldBe("db.example.com");
        s.Port.ShouldBe(1502);
        s.Property(SqlServerDriver.InstanceName).ShouldBe("PROD");
        s.Database.ShouldBe("Sales");
        s.User.ShouldBe("ana");
        s.Password.ShouldBe("a;b}c");
        s.Tls.Mode.ShouldBe(TlsMode.Require);
        s.ConnectTimeoutSeconds.ShouldBe(8);
        s.CommandTimeoutSeconds.ShouldBe(60);
        s.ApplicationName.ShouldBe("Batch");
        s.Property("sendStringParametersAsUnicode").ShouldBeNull();
        s.Property(SqlServerDriver.Authentication).ShouldBe(SqlServerAuth.EntraPassword);
        s.Property(SqlServerDriver.HostNameInCertificate).ShouldBe("*.example.com");

        var bare = Parse("jdbc:sqlserver://;serverName=db2;portNumber=1600;integratedSecurity=true;authenticationScheme=JavaKerberos;flag");
        bare.Host.ShouldBe("db2");
        bare.Port.ShouldBe(1600);
        bare.Tls.Mode.ShouldBe(TlsMode.VerifyFull, "JDBC encrypts and verifies by default");
        bare.Property(SqlServerDriver.Authentication).ShouldBe(SqlServerAuth.Windows);
        bare.Property("flag").ShouldBe(string.Empty);
        Parse("jdbc:sqlserver://").Host.ShouldBe("localhost");
        Parse("jdbc:sqlserver://h;encrypt=false").Tls.Mode.ShouldBe(TlsMode.Prefer);
        Parse("jdbc:sqlserver://h;encrypt=mandatory").Tls.Mode.ShouldBe(TlsMode.VerifyFull);
    }

    [Theory]
    [Feature("CONN-0091")]
    [InlineData("SqlPassword", SqlServerAuth.Sql)]
    [InlineData("Sql Password", SqlServerAuth.Sql)]
    [InlineData("NotSpecified", SqlServerAuth.Sql)]
    [InlineData("ActiveDirectoryPassword", SqlServerAuth.EntraPassword)]
    [InlineData("Active Directory Interactive", SqlServerAuth.EntraInteractive)]
    [InlineData("ActiveDirectoryDeviceCodeFlow", SqlServerAuth.EntraDeviceCode)]
    [InlineData("ActiveDirectoryServicePrincipal", SqlServerAuth.EntraServicePrincipal)]
    [InlineData("ActiveDirectoryManagedIdentity", SqlServerAuth.EntraManagedIdentity)]
    [InlineData("Active Directory MSI", SqlServerAuth.EntraManagedIdentity)]
    [InlineData("ActiveDirectoryDefault", SqlServerAuth.EntraDefault)]
    [InlineData("ActiveDirectoryIntegrated", SqlServerAuth.EntraIntegrated)]
    [InlineData("ActiveDirectoryWorkloadIdentity", SqlServerAuth.EntraWorkloadIdentity)]
    [InlineData("ENTRA-DEFAULT", SqlServerAuth.EntraDefault)]
    [InlineData("windows", SqlServerAuth.Windows)]
    public void Reads_every_authentication_spelling(string spelling, string method) =>
        Parse($"Server=h;Authentication={spelling}").Property(SqlServerDriver.Authentication).ShouldBe(method);

    [Fact]
    public void Rejects_unknown_authentication() =>
        Should.Throw<FormatException>(() => Parse("Server=h;Authentication=Carrier Pigeon"));

    [Fact]
    public void Builds_urls_without_the_password()
    {
        var settings = new ConnectionSettings
        {
            DriverId = "sqlserver",
            Host = "db.example.com",
            Port = 1500,
            User = "ana@corp",
            Password = "secret",
            Database = "sales db",
            Tls = new TlsSettings { Mode = TlsMode.Require },
            ConnectTimeoutSeconds = 7,
            CommandTimeoutSeconds = 30,
            ApplicationName = "My App",
        }.WithProperty(SqlServerDriver.InstanceName, "PROD").WithProperty(SqlServerDriver.ApplicationIntent, "read-only");
        var url = SqlServerDriver.Instance.BuildUrl(settings);
        url.ShouldBe("sqlserver://ana%40corp@db.example.com:1500/sales%20db?tls=require&connect-timeout=7&command-timeout=30&application-name=My%20App&application_intent=read-only&instance=PROD");
        var back = Parse(url);
        back.Host.ShouldBe(settings.Host);
        back.Port.ShouldBe(1500);
        back.User.ShouldBe("ana@corp");
        back.Database.ShouldBe("sales db");
        back.Tls.Mode.ShouldBe(TlsMode.Require);
        back.ApplicationName.ShouldBe("My App");
        back.Properties.ShouldBe(settings.Properties, ignoreOrder: true);

        SqlServerDriver.Instance.BuildUrl(new ConnectionSettings { DriverId = "sqlserver", Host = "::1", Port = 1433 }).ShouldBe("sqlserver://[::1]/");
        SqlServerDriver.Instance.BuildUrl(new ConnectionSettings { DriverId = "sqlserver", ApplicationName = null }).ShouldBe("sqlserver://localhost/?application-name=");
        SqlServerDriver.Instance.BuildUrl(new ConnectionSettings { DriverId = "sqlserver", Transport = Transport.Socket })
            .ShouldBe("sqlserver://localhost/?pipe=%5C%5C.%5Cpipe%5Csql%5Cquery");
        SqlServerDriver.Instance.BuildUrl(new ConnectionSettings { DriverId = "sqlserver", Transport = Transport.Socket, SocketPath = @"\\h\pipe\p" })
            .ShouldBe("sqlserver://localhost/?pipe=%5C%5Ch%5Cpipe%5Cp");
        Should.Throw<ArgumentNullException>(() => SqlServerUrl.Build(null!));
        Should.Throw<ArgumentNullException>(() => SqlServerUrl.Parse(null!));
    }

    [Theory]
    [InlineData(TlsMode.Disable, "disable")]
    [InlineData(TlsMode.Allow, "allow")]
    [InlineData(TlsMode.Prefer, "prefer")]
    [InlineData(TlsMode.Require, "require")]
    [InlineData(TlsMode.VerifyCa, "verify-ca")]
    [InlineData(TlsMode.VerifyFull, "verify-full")]
    public void Tls_modes_round_trip(TlsMode mode, string name)
    {
        SqlServerUrl.TlsName(mode).ShouldBe(name);
        Parse("sqlserver://h?tls=" + name).Tls.Mode.ShouldBe(mode);
    }
}
