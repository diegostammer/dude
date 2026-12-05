using System.Net.Security;
using Dude.Sdk.Connections;
using MySqlConnector;

namespace Dude.Drivers.MySql.Tests;

/// <summary>URLs, connection strings and the MySqlConnector settings they become (no server needed).</summary>
public sealed class UrlTests
{
    [Fact]
    [Feature("CONN-0225")]
    public void Parses_mysql_urls()
    {
        var settings = MySqlUrl.Parse(" mysql://ann:p%40ss@db.example.com:3307/shop?ssl-mode=VERIFY_IDENTITY&ssl-ca=/ca.pem&ssl-cert=/c.pem&ssl-key=/k.pem" +
            "&tls-version=TLSv1.3,TLSv1.2&connect-timeout=9&command-timeout=30&application-name=etl&compress&flag&sql_mode=ANSI ");
        settings.DriverId.ShouldBe("mysql");
        settings.User.ShouldBe("ann");
        settings.Password.ShouldBe("p@ss");
        settings.Host.ShouldBe("db.example.com");
        settings.Port.ShouldBe(3307);
        settings.Database.ShouldBe("shop");
        settings.Tls.Mode.ShouldBe(TlsMode.VerifyFull);
        settings.Tls.RootCertificate.ShouldBe("/ca.pem");
        settings.Tls.ClientCertificate.ShouldBe("/c.pem");
        settings.Tls.ClientKey.ShouldBe("/k.pem");
        settings.Tls.MinimumProtocol.ShouldBe("1.2");
        settings.ConnectTimeoutSeconds.ShouldBe(9);
        settings.CommandTimeoutSeconds.ShouldBe(30);
        settings.ApplicationName.ShouldBe("etl");
        settings.Properties["compression"].ShouldBe("true");
        settings.Properties["flag"].ShouldBe(string.Empty);
        settings.Properties["sql_mode"].ShouldBe("ANSI");

        var bare = MySqlUrl.Parse("mariadb://[::1]:3310");
        bare.Host.ShouldBe("::1");
        bare.Port.ShouldBe(3310);
        bare.User.ShouldBeNull();
        bare.Database.ShouldBeNull();
        MySqlUrl.Parse("mysql://[fe80::1]/db").Port.ShouldBeNull();
        MySqlUrl.Parse("mysql://bob@h/").Database.ShouldBeNull();
        MySqlUrl.Parse("mysql:///db").Host.ShouldBe("localhost");
        MySqlUrl.Parse("mysql://h:/db").Port.ShouldBeNull();
        MySqlUrl.Parse("mysql://localhost/db?socket=%2Ftmp%2Fmy.sock").ShouldSatisfyAllConditions(
            s => s.Transport.ShouldBe(Transport.Socket),
            s => s.SocketPath.ShouldBe("/tmp/my.sock"));
        MySqlUrl.Parse("mysql://h/db?a+b=c+d").Properties["a+b"].ShouldBe("c d");
        Should.Throw<FormatException>(() => MySqlUrl.Parse("mysql://[::1/db"));
        Should.Throw<FormatException>(() => MySqlUrl.Parse("postgres://h/db"));
        Should.Throw<ArgumentNullException>(() => MySqlUrl.Parse(null!));
    }

    [Fact]
    [Feature("CONN-0225", "CONN-0232", "CONN-0241")]
    public void Parses_jdbc_urls_with_their_spellings_and_milliseconds()
    {
        var jdbc = MySqlUrl.Parse("jdbc:mysql://h:3306/db?useSSL=true&requireSSL&connectTimeout=2500&socketTimeout=60000&useCompression=TRUE" +
            "&sessionVariables=sql_mode='ANSI'&allowPublicKeyRetrieval=True&serverRsaPublicKeyFile=/rsa.pem&enabledTLSProtocols=TLSv1.2" +
            "&enabledSslCipherSuites=TLS_AES_128_GCM_SHA256&serverSslCert=/ca.pem&user=u&password=p");
        jdbc.Tls.Mode.ShouldBe(TlsMode.Require);
        jdbc.ConnectTimeoutSeconds.ShouldBe(3, "2500 ms round up");
        jdbc.CommandTimeoutSeconds.ShouldBe(60);
        jdbc.Properties["compression"].ShouldBe("true");
        jdbc.Properties["init_command"].ShouldBe("SET sql_mode='ANSI'");
        jdbc.Properties["allow_public_key_retrieval"].ShouldBe("true");
        jdbc.Properties["server_rsa_public_key_file"].ShouldBe("/rsa.pem");
        jdbc.Properties["tls_cipher_list"].ShouldBe("TLS_AES_128_GCM_SHA256");
        jdbc.Tls.MinimumProtocol.ShouldBe("1.2");
        jdbc.Tls.RootCertificate.ShouldBe("/ca.pem");
        jdbc.User.ShouldBe("u");
        jdbc.Password.ShouldBe("p");
        MySqlUrl.Parse("jdbc:mariadb://h/db?useSSL=false").Tls.Mode.ShouldBe(TlsMode.Disable);
        MySqlUrl.Parse("jdbc:mysql://h/db?sslMode=VERIFY_CA&useSSL=false").Tls.Mode.ShouldBe(TlsMode.VerifyCa, "an explicit mode wins");
        MySqlUrl.Parse("jdbc:mysql://h/db?loginTimeout=1").ConnectTimeoutSeconds.ShouldBe(1);
    }

    [Fact]
    [Feature("CONN-0094", "CONN-0237")]
    public void Parses_key_value_connection_strings()
    {
        var settings = MySqlUrl.Parse("Server=db; Port=3308; Database=shop; Uid=ann; Pwd='it''s'; SslMode=Required; SslCa=/ca.pem; SslCert=/c.pem; " +
            "SslKey=/k.pem; CertificatePassword=\"k;ey\"; TlsVersion=1.3; TlsCipherSuites=A,B; Connection Timeout=5; Default Command Timeout=7; " +
            "Application Name=x; Compress=; Keepalive=10");
        settings.Host.ShouldBe("db");
        settings.Port.ShouldBe(3308);
        settings.Password.ShouldBe("it's");
        settings.Tls.Mode.ShouldBe(TlsMode.Require);
        settings.Tls.ClientKeyPassword.ShouldBe("k;ey");
        settings.Tls.MinimumProtocol.ShouldBe("1.3");
        settings.Properties["tls_cipher_list"].ShouldBe("A,B");
        settings.ConnectTimeoutSeconds.ShouldBe(5);
        settings.CommandTimeoutSeconds.ShouldBe(7);
        settings.ApplicationName.ShouldBe("x");
        settings.Properties["compression"].ShouldBe("true");
        settings.Properties["Keepalive"].ShouldBe("10");

        MySqlUrl.Parse("Host=/var/run/mysqld/mysqld.sock;User Id=root").ShouldSatisfyAllConditions(
            s => s.Transport.ShouldBe(Transport.Socket),
            s => s.SocketPath.ShouldBe("/var/run/mysqld/mysqld.sock"),
            s => s.User.ShouldBe("root"));
        MySqlUrl.Parse("Pipe=MYSQL;Data Source=.").SocketPath.ShouldBe(@"\\.\pipe\MYSQL");
        MySqlUrl.Parse("Address=a;dbname=d;username=u").ShouldSatisfyAllConditions(s => s.Host.ShouldBe("a"), s => s.Database.ShouldBe("d"), s => s.User.ShouldBe("u"));
        MySqlUrl.Parse("addr=a;Initial Catalog=d;user=u;password=p;ssl=true").Tls.Mode.ShouldBe(TlsMode.Require);
        MySqlUrl.Parse("server=a;socket=/s;sslmode=prefer;ssl-ca=/x;").SocketPath.ShouldBe("/s");
        MySqlUrl.Parse("server=a;localsocket=/s;pipename=p").SocketPath.ShouldBe(@"\\.\pipe\p");
        MySqlUrl.Parse("server=a;sslcert=/c;sslkey=/k;cacertificatefile=/ca;certificatefile=/c2").Tls.ClientCertificate.ShouldBe("/c2");
        MySqlUrl.Parse(" ;; server = a ;").Host.ShouldBe("a");
        MySqlUrl.Parse("database=").Database.ShouldBeEmpty();
        MySqlUrl.Parse("password='x'").Password.ShouldBe("x");
        MySqlUrl.Parse("server=a;usecompression=False;compression=TRUE").Properties["compression"].ShouldBe("true");
        Should.Throw<FormatException>(() => MySqlUrl.Parse("server=a;oops"));
        Should.Throw<FormatException>(() => MySqlUrl.Parse("server=a;password='open"));
        Should.Throw<FormatException>(() => MySqlUrl.Parse("server=a;ssl-mode=sometimes"));
    }

    [Fact]
    public void Knows_every_ssl_mode_spelling()
    {
        string[] names = ["disabled", "DISABLE", "none", "allow", "preferred", "prefer", "trust", "required", "require", "verify_ca", "verify-ca", "VerifyCA",
            "verify_identity", "verify-identity", "verify-full", "VerifyFull"];
        names.Select(MySqlUrl.ParseSslMode).ShouldBe([
            TlsMode.Disable, TlsMode.Disable, TlsMode.Disable, TlsMode.Allow, TlsMode.Prefer, TlsMode.Prefer, TlsMode.Require, TlsMode.Require, TlsMode.Require,
            TlsMode.VerifyCa, TlsMode.VerifyCa, TlsMode.VerifyCa, TlsMode.VerifyFull, TlsMode.VerifyFull, TlsMode.VerifyFull, TlsMode.VerifyFull,
        ]);
        new[] { TlsMode.Disable, TlsMode.Allow, TlsMode.Prefer, TlsMode.Require, TlsMode.VerifyCa, TlsMode.VerifyFull }.Select(MySqlUrl.SslModeName)
            .ShouldBe(["DISABLED", "PREFERRED", "PREFERRED", "REQUIRED", "VERIFY_CA", "VERIFY_IDENTITY"]);
    }

    [Fact]
    public void Builds_urls_without_the_password_and_round_trips_them()
    {
        var settings = new ConnectionSettings
        {
            DriverId = "mysql",
            Host = "db",
            Port = 3307,
            Database = "my shop",
            User = "ann@corp",
            Password = "secret",
            ConnectTimeoutSeconds = 20,
            CommandTimeoutSeconds = 40,
            ApplicationName = "etl",
            Tls = new TlsSettings { Mode = TlsMode.VerifyCa, RootCertificate = "/ca.pem", ClientCertificate = "/c.pem", ClientKey = "/k.pem", MinimumProtocol = "1.2" },
        }.WithProperty("sql_mode", "ANSI,STRICT_ALL_TABLES");
        var url = MySqlUrl.Build(settings);
        url.ShouldBe("mysql://ann%40corp@db:3307/my%20shop?ssl-mode=VERIFY_CA&ssl-ca=%2Fca.pem&ssl-cert=%2Fc.pem&ssl-key=%2Fk.pem&tls-version=1.2" +
            "&connect-timeout=20&command-timeout=40&application-name=etl&sql_mode=ANSI%2CSTRICT_ALL_TABLES");
        url.ShouldNotContain("secret");
        var back = MySqlUrl.Parse(url);
        back.Database.ShouldBe("my shop");
        back.User.ShouldBe("ann@corp");
        back.Tls.Mode.ShouldBe(TlsMode.VerifyCa);
        back.Tls.RootCertificate.ShouldBe("/ca.pem");
        back.Tls.ClientKey.ShouldBe("/k.pem");
        back.Tls.MinimumProtocol.ShouldBe("1.2");
        back.Properties["sql_mode"].ShouldBe("ANSI,STRICT_ALL_TABLES");
        MySqlUrl.Build(new ConnectionSettings { DriverId = "mysql", Host = "::1" }).ShouldBe("mysql://[::1]/");
        MySqlUrl.Build(new ConnectionSettings { DriverId = "mysql", Host = "h", Port = 3306, ApplicationName = null }).ShouldBe("mysql://h/");
        MySqlUrl.Build(new ConnectionSettings { DriverId = "mysql", Transport = Transport.Socket }).ShouldBe("mysql://localhost/?socket=%2Fvar%2Frun%2Fmysqld%2Fmysqld.sock");
        MySqlUrl.Build(new ConnectionSettings { DriverId = "mysql", Transport = Transport.Socket, SocketPath = "/s" }).ShouldBe("mysql://localhost/?socket=%2Fs");
        Should.Throw<ArgumentNullException>(() => MySqlUrl.Build(null!));
        var driver = MySqlDriver.Instance;
        driver.ParseUrl("mysql://h/db").Database.ShouldBe("db");
        driver.BuildUrl(new ConnectionSettings { DriverId = "mysql", Host = "h" }).ShouldBe("mysql://h/");
        driver.Dialect.ShouldBe(MySqlDialect.Instance);
        driver.CreateDmlBuilder().ShouldBeOfType<MySqlDmlBuilder>();
    }

    [Fact]
    [Feature("CONN-0232", "CONN-0094", "CONN-0237", "CONN-0241")]
    public void Maps_settings_to_mysqlconnector()
    {
        var settings = new ConnectionSettings
        {
            DriverId = "mysql",
            Host = "db",
            User = "ann",
            Password = "p",
            Database = "shop",
            ConnectTimeoutSeconds = 0,
            Tls = new TlsSettings { Mode = TlsMode.VerifyFull, RootCertificate = "/ca.pem", ClientCertificate = "/c.pem", ClientKey = "/k.pem", ClientKeyPassword = "kp", MinimumProtocol = "1.1" },
        };
        settings = settings.WithProperty("compression", "true").WithProperty("keepalive", "15").WithProperty("interactive", "true")
            .WithProperty("allow_public_key_retrieval", "true").WithProperty("server_rsa_public_key_file", "/rsa.pem").WithProperty("tls_cipher_list", "A")
            .WithProperty("server_spn", "mysql/db").WithProperty("allow_load_local_infile", "true").WithProperty("sql_mode", "ANSI").WithProperty("Use Affected Rows", "true");
        var b = MySqlDriver.ConnectionString(settings);
        b.Server.ShouldBe("db");
        b.Port.ShouldBe(3306u);
        b.Database.ShouldBe("shop");
        b.ConnectionTimeout.ShouldBe(1u);
        b.SslMode.ShouldBe(MySqlSslMode.VerifyFull);
        b.SslCa.ShouldBe("/ca.pem");
        b.SslCert.ShouldBe("/c.pem");
        b.SslKey.ShouldBe("/k.pem");
        b.CertificatePassword.ShouldBe("kp");
        b.TlsVersion.ShouldBe("TLS 1.1, TLS 1.2", "the cipher list has no TLS 1.3 suite");
        b.UseCompression.ShouldBeTrue();
        b.Keepalive.ShouldBe(15u);
        b.InteractiveSession.ShouldBeTrue();
        b.AllowPublicKeyRetrieval.ShouldBeTrue();
        b.ServerRsaPublicKeyFile.ShouldBe("/rsa.pem");
        b.TlsCipherSuites.ShouldBe("A");
        b.ServerSPN.ShouldBe("mysql/db");
        b.AllowLoadLocalInfile.ShouldBeTrue();
        b.UseAffectedRows.ShouldBeTrue("MySqlConnector's own options pass through");
        b.Pooling.ShouldBeFalse();
        b.AllowUserVariables.ShouldBeTrue();
        b.TreatTinyAsBoolean.ShouldBeFalse();
        b.AllowZeroDateTime.ShouldBeTrue();
        b.GuidFormat.ShouldBe(MySqlGuidFormat.None);

        var own = MySqlDriver.ConnectionString(settings with { Tls = settings.Tls with { UseSystemTrustStore = false } });
        own.SslMode.ShouldBe(MySqlSslMode.Required, "DUDE checks the certificate itself");
        own.SslCa.ShouldBeEmpty();

        new[] { TlsMode.Disable, TlsMode.Allow, TlsMode.Prefer, TlsMode.Require, TlsMode.VerifyCa }
            .Select(m => MySqlDriver.ConnectionString(new ConnectionSettings { DriverId = "mysql", Tls = new TlsSettings { Mode = m } }).SslMode)
            .ShouldBe([MySqlSslMode.None, MySqlSslMode.Preferred, MySqlSslMode.Preferred, MySqlSslMode.Required, MySqlSslMode.VerifyCA]);
        // Without a list of its own, DHE suites are offered beside .NET's ECDHE ones (old servers have only DHE); where
        // .NET cannot set a list, the system's applies.
        MySqlTls.CipherPolicySupported = true;
        try
        {
            MySqlDriver.ConnectionString(new ConnectionSettings { DriverId = "mysql" }).TlsCipherSuites.ShouldBe(MySqlTls.DefaultCipherSuites);
            MySqlTls.CipherPolicySupported = false;
            MySqlDriver.ConnectionString(new ConnectionSettings { DriverId = "mysql" }).TlsCipherSuites.ShouldBeNullOrEmpty();
        }
        finally
        {
            MySqlTls.CipherPolicySupported = OperatingSystem.IsLinux();
        }

        var empty = MySqlDriver.ConnectionString(new ConnectionSettings { DriverId = "mysql", Database = string.Empty });
        empty.Database.ShouldBeEmpty();
        empty.UserID.ShouldBeEmpty();
        empty.TlsVersion.ShouldBeEmpty();

        var socket = MySqlDriver.ConnectionString(new ConnectionSettings { DriverId = "mysql", Transport = Transport.Socket });
        socket.ConnectionProtocol.ShouldBe(MySqlConnectionProtocol.UnixSocket);
        socket.Server.ShouldBe(MySqlUrl.DefaultSocket);
        var pipe = MySqlDriver.ConnectionString(new ConnectionSettings { DriverId = "mysql", Transport = Transport.Socket, SocketPath = @"\\.\pipe\MYSQL80" });
        pipe.ConnectionProtocol.ShouldBe(MySqlConnectionProtocol.Pipe);
        pipe.Server.ShouldBe(".");
        pipe.PipeName.ShouldBe("MYSQL80");
        MySqlDriver.ConnectionString(new ConnectionSettings { DriverId = "mysql", Transport = Transport.Socket, SocketPath = @"\\server" }).PipeName.ShouldBe("MYSQL");

        var unknown = Should.Throw<ArgumentException>(() => MySqlDriver.ConnectionString(new ConnectionSettings { DriverId = "mysql" }.WithProperty("no_such_option", "1")));
        unknown.Message.ShouldContain("no_such_option");
        Should.Throw<ArgumentNullException>(() => MySqlDriver.ConnectionString(null!));
    }

    [Fact]
    [Feature("CONN-0236", "CONN-0235")]
    public void Session_setup_statements_come_from_the_properties()
    {
        var plain = new ConnectionSettings { DriverId = "mysql" };
        MySqlDriver.SessionSetup(plain).ShouldBeEmpty();
        MySqlDriver.SessionSetup(plain.WithProperty("sql_mode", "TRADITIONAL")).ShouldBe(["SET SESSION sql_mode = 'TRADITIONAL'"]);
        MySqlDriver.SessionSetup(plain.WithProperty("sql_mode", "STRICT_ALL_TABLES, ANSI_QUOTES").WithProperty("ansi_quotes", "true"))
            .ShouldBe(["SET SESSION sql_mode = 'STRICT_ALL_TABLES,ANSI_QUOTES'"]);
        MySqlDriver.SessionSetup(plain.WithProperty("ansi_quotes", "false").WithProperty("time_zone", string.Empty).WithProperty("init_command", string.Empty)).ShouldBeEmpty();
        MySqlDriver.SessionSetup(plain.WithProperty("ansi_quotes", "true").WithProperty("time_zone", "UTC").WithProperty("init_command", "SET NAMES utf8mb4"))
            .ShouldBe(["SET SESSION sql_mode = CONCAT_WS(',', NULLIF(@@SESSION.sql_mode, ''), 'ANSI_QUOTES')", "SET SESSION time_zone = 'UTC'", "SET NAMES utf8mb4"]);
    }

    [Fact]
    [Feature("CONN-0232")]
    public void Verifies_against_the_trusted_authorities_and_the_system_store()
    {
        static TlsSettings Verify(TlsMode mode = TlsMode.VerifyFull) => new() { Mode = mode };
        MySqlTls.VersionsFor("TLS 1.2, TLS 1.3", "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256").ShouldBe("TLS 1.2", "no TLS 1.3 suite: no TLS 1.3");
        MySqlTls.VersionsFor("", "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256").ShouldBe("TLS 1.0, TLS 1.1, TLS 1.2");
        MySqlTls.VersionsFor("TLS 1.2, TLS 1.3", "TLS_DHE_RSA_WITH_AES_128_GCM_SHA256, tls_aes_128_gcm_sha256").ShouldBe("TLS 1.2, TLS 1.3");
        MySqlTls.VersionsFor("TLS 1.3", "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256").ShouldBe("TLS 1.3", "the user's own conflict, reported by the connection");
        MySqlTls.NeedsOwnVerification(Verify()).ShouldBeFalse();
        MySqlTls.NeedsOwnVerification(Verify() with { RootCertificate = "/ca.pem" }).ShouldBeFalse("MySqlConnector checks a CA file itself");
        MySqlTls.NeedsOwnVerification(Verify(TlsMode.VerifyCa) with { TrustedCertificates = ["/corp.pem"] }).ShouldBeTrue();
        MySqlTls.NeedsOwnVerification(Verify() with { UseSystemTrustStore = false }).ShouldBeTrue();
        MySqlTls.NeedsOwnVerification(new TlsSettings { Mode = TlsMode.Require, TrustedCertificates = ["/corp.pem"] }).ShouldBeFalse();
        new[] { null, "1.0", "1.1", " 1.2 ", "1.3", "2" }.Select(MySqlTls.Versions)
            .ShouldBe([string.Empty, "TLS 1.0, TLS 1.1, TLS 1.2, TLS 1.3", "TLS 1.1, TLS 1.2, TLS 1.3", "TLS 1.2, TLS 1.3", "TLS 1.3", string.Empty]);

        using var pki = new TestPki();
        using var other = new TestPki("Other CA");
        using var server = pki.Issue("db.example.com").Certificate;
        var ours = Verify(TlsMode.VerifyCa) with { RootCertificate = other.AuthorityFile, TrustedCertificates = [pki.AuthorityFile] };
        var roots = MySqlTls.Roots(ours);
        roots.Count.ShouldBe(2);
        MySqlTls.Verify(server, SslPolicyErrors.RemoteCertificateChainErrors, ours, roots).ShouldBeTrue();
        MySqlTls.Verify(server, SslPolicyErrors.RemoteCertificateChainErrors, Verify(), MySqlTls.Roots(Verify() with { RootCertificate = other.AuthorityFile })).ShouldBeFalse();
        MySqlTls.Verify(server, SslPolicyErrors.RemoteCertificateChainErrors, Verify(), []).ShouldBeFalse();
        MySqlTls.Verify(server, SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors, ours, roots).ShouldBeTrue();
        MySqlTls.Verify(server, SslPolicyErrors.RemoteCertificateNameMismatch, Verify(), roots).ShouldBeFalse();
        MySqlTls.Verify(server, SslPolicyErrors.None, Verify(), []).ShouldBeTrue();
        MySqlTls.Verify(server, SslPolicyErrors.None, Verify() with { UseSystemTrustStore = false }, []).ShouldBeFalse();
        MySqlTls.Verify(null, SslPolicyErrors.None, Verify(), roots).ShouldBeFalse();
        MySqlTls.Verify(server, SslPolicyErrors.RemoteCertificateNotAvailable, Verify(), roots).ShouldBeFalse();
    }
}
