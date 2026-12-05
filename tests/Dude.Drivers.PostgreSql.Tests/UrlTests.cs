using Dude.Sdk.Connections;

namespace Dude.Drivers.PostgreSql.Tests;

public class UrlTests
{
    [Fact]
    [Feature("CONN-0032", "CONN-0199")]
    public void Parses_postgresql_urls()
    {
        var s = PostgresUrl.Parse("postgresql://app:p%40ss@db.example.com:6543/shop?sslmode=verify-full&sslrootcert=~/ca.pem&application_name=etl&connect_timeout=5&search_path=sales");
        s.DriverId.ShouldBe("postgresql");
        s.Host.ShouldBe("db.example.com");
        s.Port.ShouldBe(6543);
        s.User.ShouldBe("app");
        s.Password.ShouldBe("p@ss");
        s.Database.ShouldBe("shop");
        s.Tls.Mode.ShouldBe(TlsMode.VerifyFull);
        s.Tls.RootCertificate.ShouldBe("~/ca.pem");
        s.ApplicationName.ShouldBe("etl");
        s.ConnectTimeoutSeconds.ShouldBe(5);
        s.Property("search_path").ShouldBe("sales");

        var minimal = PostgresUrl.Parse("postgres://localhost");
        minimal.Host.ShouldBe("localhost");
        minimal.Port.ShouldBeNull();
        minimal.Database.ShouldBeNull();
        PostgresUrl.Parse("postgres://u@/db").Host.ShouldBe("localhost");
    }

    [Fact]
    [Feature("CONN-0046")]
    public void Parses_jdbc_urls()
    {
        var s = PostgresUrl.Parse("jdbc:postgresql://pg1:5433/inventory?user=ops&password=x&ssl=true&ApplicationName=report&currentSchema=stock&loginTimeout=7");
        s.Host.ShouldBe("pg1");
        s.Port.ShouldBe(5433);
        s.Database.ShouldBe("inventory");
        s.User.ShouldBe("ops");
        s.Password.ShouldBe("x");
        s.Tls.Mode.ShouldBe(TlsMode.Require);
        s.ApplicationName.ShouldBe("report");
        s.Property("search_path").ShouldBe("stock");
        s.ConnectTimeoutSeconds.ShouldBe(7);

        PostgresUrl.Parse("jdbc:postgresql:inventory").Database.ShouldBe("inventory");
        PostgresUrl.Parse("jdbc:postgresql://h/db?ssl=false").Tls.Mode.ShouldBe(TlsMode.Disable);
        PostgresUrl.Parse("jdbc:postgresql://h/db?ssl=true&sslmode=verify-ca").Tls.Mode.ShouldBe(TlsMode.VerifyCa);
        PostgresUrl.Parse("jdbc:postgresql://h/db?sslfactory=org.postgresql.ssl.NonValidatingFactory").Property("sslfactory").ShouldNotBeNull();
    }

    [Fact]
    public void Parses_libpq_key_value_strings()
    {
        var s = PostgresUrl.Parse("host=/var/run/postgresql port=5434 dbname='my db' user=me password='it\\'s' sslmode=require target_session_attrs=read-write");
        s.Transport.ShouldBe(Transport.Socket);
        s.SocketPath.ShouldBe("/var/run/postgresql");
        s.Port.ShouldBe(5434);
        s.Database.ShouldBe("my db");
        s.Password.ShouldBe("it's");
        s.Tls.Mode.ShouldBe(TlsMode.Require);
        s.Property("target_session_attrs").ShouldBe("read-write");

        var spaced = PostgresUrl.Parse("  host = h1   user=a\\ b  sslcert=c.pem sslkey=k.pem sslpassword=kp ssl_min_protocol_version=TLSv1.3 hostaddr=10.0.0.1 ");
        spaced.Host.ShouldBe("10.0.0.1");
        spaced.User.ShouldBe("a b");
        spaced.Tls.ClientCertificate.ShouldBe("c.pem");
        spaced.Tls.ClientKey.ShouldBe("k.pem");
        spaced.Tls.ClientKeyPassword.ShouldBe("kp");
        spaced.Tls.MinimumProtocol.ShouldBe("1.3");

        Should.Throw<FormatException>(() => PostgresUrl.Parse("host"));
        Should.Throw<FormatException>(() => PostgresUrl.Parse("host=a password='open"));
        Should.Throw<FormatException>(() => PostgresUrl.Parse("mysql-ish text"));
        Should.Throw<FormatException>(() => PostgresUrl.Parse("postgres://h/db?sslmode=sometimes"));
        Should.Throw<ArgumentNullException>(() => PostgresUrl.Parse(null!));
    }

    [Fact]
    public void Parses_several_hosts_ipv6_and_sockets_in_urls()
    {
        var multi = PostgresUrl.Parse("postgresql://u@a:5432,b:5433,c/db?target_session_attrs=primary");
        multi.Host.ShouldBe("a,b,c");
        multi.Property("port").ShouldBe("5432,5433,5432");
        var builder = PostgresDriver.ConnectionString(multi);
        builder.Host.ShouldBe("a:5432,b:5433,c:5432");
        builder.TargetSessionAttributes.ShouldBe("primary");

        var v6 = PostgresUrl.Parse("postgresql://[::1]:5555/db");
        v6.Host.ShouldBe("::1");
        v6.Port.ShouldBe(5555);
        PostgresUrl.Parse("postgresql://[fe80::1]/db").Port.ShouldBeNull();
        Should.Throw<FormatException>(() => PostgresUrl.Parse("postgresql://[::1/db"));

        var socket = PostgresUrl.Parse("postgresql://%2Fvar%2Frun%2Fpostgresql/db");
        socket.Transport.ShouldBe(Transport.Socket);
        socket.SocketPath.ShouldBe("/var/run/postgresql");
        PostgresUrl.Parse("postgresql:///db?host=/tmp").SocketPath.ShouldBe("/tmp");
        PostgresUrl.Parse("postgresql://h/db?flag").Property("flag").ShouldBe("");
    }

    [Fact]
    public void Builds_urls_without_the_password()
    {
        var settings = new ConnectionSettings
        {
            DriverId = "postgresql",
            Host = "db",
            Port = 6543,
            Database = "shop",
            User = "app user",
            Password = "secret",
            Tls = new TlsSettings { Mode = TlsMode.VerifyCa, RootCertificate = "/ca.pem", ClientCertificate = "/c.pem", ClientKey = "/k.pem" },
            ConnectTimeoutSeconds = 3,
            ApplicationName = "etl",
            Properties = new Dictionary<string, string> { ["search_path"] = "a,b" },
        };
        var url = PostgresUrl.Build(settings);
        url.ShouldBe("postgresql://app%20user@db:6543/shop?sslmode=verify-ca&sslrootcert=%2Fca.pem&sslcert=%2Fc.pem&sslkey=%2Fk.pem&connect_timeout=3&application_name=etl&search_path=a%2Cb");
        url.ShouldNotContain("secret");
        var back = PostgresUrl.Parse(url);
        back.User.ShouldBe("app user");
        back.Property("search_path").ShouldBe("a,b");

        PostgresUrl.Build(new ConnectionSettings { DriverId = "postgresql" }).ShouldBe("postgresql://localhost/");
        PostgresUrl.Build(new ConnectionSettings { DriverId = "postgresql", Port = 5432, ApplicationName = null }).ShouldBe("postgresql://localhost/");
        PostgresUrl.Build(new ConnectionSettings { DriverId = "postgresql", Host = "::1" }).ShouldBe("postgresql://[::1]/");
        PostgresUrl.Build(new ConnectionSettings { DriverId = "postgresql", Transport = Transport.Socket, SocketPath = "/tmp" }).ShouldBe("postgresql:///?host=%2Ftmp");
        PostgresUrl.Build(new ConnectionSettings { DriverId = "postgresql", Transport = Transport.Socket }).ShouldContain("host=%2Fvar%2Frun%2Fpostgresql");
        PostgresDriver.Instance.BuildUrl(settings).ShouldBe(url);
        Should.Throw<ArgumentNullException>(() => PostgresUrl.Build(null!));
    }

    [Theory]
    [InlineData("disable", TlsMode.Disable)]
    [InlineData("allow", TlsMode.Allow)]
    [InlineData("prefer", TlsMode.Prefer)]
    [InlineData("require", TlsMode.Require)]
    [InlineData("verify-ca", TlsMode.VerifyCa)]
    [InlineData("verify-full", TlsMode.VerifyFull)]
    public void Ssl_modes_round_trip(string name, TlsMode mode)
    {
        PostgresUrl.ParseSslMode(name.ToUpperInvariant()).ShouldBe(mode);
        PostgresUrl.SslModeName(mode).ShouldBe(name);
    }

    [Fact]
    [Feature("CONN-0030", "CONN-0069", "CONN-0217", "CONN-0093")]
    public void Maps_settings_to_the_npgsql_connection_string()
    {
        var settings = new ConnectionSettings
        {
            DriverId = "postgresql",
            Host = "db",
            Database = "shop",
            User = "app",
            Password = "pw",
            Tls = new TlsSettings { Mode = TlsMode.VerifyFull, RootCertificate = "/ca.pem", ClientCertificate = "/c.pem", ClientKey = "/k.pem", ClientKeyPassword = "kp" },
            ConnectTimeoutSeconds = 2000,
            CommandTimeoutSeconds = 30,
            ApplicationName = "DUDE",
            Properties = new Dictionary<string, string>
            {
                ["options"] = "-c statement_timeout=5min",
                ["keepalives_idle"] = "30",
                ["krbsrvname"] = "pgsvc",
                ["gssencmode"] = "require",
                ["sslnegotiation"] = "direct",
                ["pgbouncer"] = "true",
                ["read_buffer_size"] = "16384",
                ["Host Recheck Seconds"] = "42",
            },
        };
        var b = PostgresDriver.ConnectionString(settings);
        b.Pooling.ShouldBeFalse();
        b.Host.ShouldBe("db");
        b.Port.ShouldBe(5432);
        b.SslMode.ShouldBe(Npgsql.SslMode.VerifyFull);
        b.RootCertificate.ShouldBe("/ca.pem");
        b.SslCertificate.ShouldBe("/c.pem");
        b.SslKey.ShouldBe("/k.pem");
        b.SslPassword.ShouldBe("kp");
        b.Timeout.ShouldBe(1024);
        b.CommandTimeout.ShouldBe(30);
        b.Options.ShouldBe("-c statement_timeout=5min");
        b.KeepAlive.ShouldBe(30);
        b.KerberosServiceName.ShouldBe("pgsvc");
        b.GssEncryptionMode.ShouldBe(Npgsql.GssEncryptionMode.Require);
        b.SslNegotiation.ShouldBe(Npgsql.SslNegotiation.Direct);
        b.NoResetOnClose.ShouldBeTrue();
        b.MaxAutoPrepare.ShouldBe(0);
        b.ReadBufferSize.ShouldBe(16384);
        b.HostRecheckSeconds.ShouldBe(42);

        foreach (var (mode, expected) in new[] { (TlsMode.Disable, Npgsql.SslMode.Disable), (TlsMode.Allow, Npgsql.SslMode.Allow), (TlsMode.Prefer, Npgsql.SslMode.Prefer), (TlsMode.Require, Npgsql.SslMode.Require), (TlsMode.VerifyCa, Npgsql.SslMode.VerifyCA) })
        {
            PostgresDriver.ConnectionString(settings with { Tls = new TlsSettings { Mode = mode }, Properties = new Dictionary<string, string>() }).SslMode.ShouldBe(expected);
        }

        PostgresDriver.ConnectionString(settings with { Properties = new Dictionary<string, string> { ["gssencmode"] = "disable", ["sslnegotiation"] = "postgres", ["pgbouncer"] = "false" } }).GssEncryptionMode.ShouldBe(Npgsql.GssEncryptionMode.Disable);
        PostgresDriver.ConnectionString(settings with { Properties = new Dictionary<string, string> { ["gssencmode"] = "prefer" } }).GssEncryptionMode.ShouldBe(Npgsql.GssEncryptionMode.Prefer);
        PostgresDriver.ConnectionString(settings with { Properties = new Dictionary<string, string> { ["application_name"] = "etl" } }).ApplicationName.ShouldBe("etl");
        var socket = PostgresDriver.ConnectionString(settings with { Transport = Transport.Socket, SocketPath = "/run/pg", Port = 5433, Properties = new Dictionary<string, string>() });
        socket.Host.ShouldBe("/run/pg");
        socket.Port.ShouldBe(5433);
        Should.Throw<ArgumentException>(() => PostgresDriver.ConnectionString(settings with { Properties = new Dictionary<string, string> { ["no_such_option"] = "1" } }))
            .Message.ShouldContain("no_such_option");
        Should.Throw<ArgumentNullException>(() => PostgresDriver.ConnectionString(null!));
    }

    [Fact]
    public void Describes_the_driver()
    {
        var driver = PostgresDriver.Instance;
        driver.Info.Id.ShouldBe("postgresql");
        driver.Info.DefaultPort.ShouldBe(5432);
        driver.Info.Accepts("jdbc:postgresql://h/db").ShouldBeTrue();
        driver.Info.CompatibleProducts.ShouldContain("TimescaleDB");
        driver.Info.ClientVersion.ShouldNotBeNullOrEmpty();
        driver.Info.Properties.ShouldContain(p => p.Name == "sslnegotiation" && p.Category == "Security");
        driver.Dialect.ShouldBeSameAs(PostgresDialect.Instance);
        driver.ParseUrl("postgres://h/d").Database.ShouldBe("d");
    }

    [Fact]
    public void Dialect_quotes_literals_and_limits_the_postgres_way()
    {
        var d = PostgresDialect.Instance;
        d.NeedsQuotes("user").ShouldBeTrue();
        d.NeedsQuotes("name").ShouldBeFalse("non-reserved keywords work unquoted");
        d.Keywords.ShouldContain("vacuum");
        d.DataTypes.ShouldContain("jsonb");
        d.Functions.ShouldContain("gen_random_uuid");
        d.BinaryLiteral([0xCA, 0xFE]).ShouldBe("'\\xCAFE'::bytea");
        d.LimitClause(10).ShouldBe("LIMIT 10");
        d.LimitClause(10, 30).ShouldBe("LIMIT 10 OFFSET 30");
        d.DollarQuotedStrings.ShouldBeTrue();
        Should.Throw<ArgumentNullException>(() => d.BinaryLiteral(null!));
    }

    [Theory]
    [InlineData("BEGIN", true)]
    [InlineData("  -- c\n start transaction", true)]
    [InlineData("/* a /* nested */ b */ COMMIT", true)]
    [InlineData("prepare transaction 'x'", true)]
    [InlineData("prepare q as select 1", false)]
    [InlineData("prepare", false)]
    [InlineData("select 1", false)]
    [InlineData("", false)]
    public void Recognises_transaction_control(string sql, bool expected) => SqlText.IsTransactionControl(sql).ShouldBe(expected);

    [Theory]
    [InlineData("insert into t values (1)", true)]
    [InlineData("WITH x AS (DELETE FROM t RETURNING *) SELECT * FROM x", true)]
    [InlineData("with x as (select 1) select * from x", false)]
    [InlineData("SELECT * INTO new_t FROM t", true)]
    [InlineData("select intoxicated from t", false)]
    [InlineData("(select 1)", false)]
    [InlineData("call p()", true)]
    [InlineData("show all", false)]
    [InlineData("  ", false)]
    [InlineData("123", false)]
    public void Recognises_changing_statements(string sql, bool expected) => SqlText.IsModifying(sql).ShouldBe(expected);

    [Theory]
    [InlineData("VACUUM ANALYZE t", true)]
    [InlineData("create database x", true)]
    [InlineData("drop tablespace x", true)]
    [InlineData("create index concurrently i on t(a)", true)]
    [InlineData("create index i on t(a)", false)]
    [InlineData("create subscription s connection '' publication p", true)]
    [InlineData("alter system set work_mem = '64MB'", true)]
    [InlineData("alter database d set tablespace x", true)]
    [InlineData("alter database d rename to e", false)]
    [InlineData("reindex table concurrently t", true)]
    [InlineData("reindex database d", true)]
    [InlineData("reindex table t", false)]
    [InlineData("create", false)]
    [InlineData("alter", false)]
    [InlineData("reindex", false)]
    [InlineData("select 1", false)]
    [InlineData("", false)]
    public void Recognises_statements_that_cannot_run_in_a_transaction(string sql, bool expected) => SqlText.CannotRunInTransaction(sql).ShouldBe(expected);

    [Theory]
    [InlineData("SET search_path TO a", true)]
    [InlineData("set schema 'a'", true)]
    [InlineData("reset schema", true)]
    [InlineData("select 'schema'", false)]
    [InlineData("select 1", false)]
    public void Recognises_schema_changes(string sql, bool expected) => SqlText.ChangesSchema(sql).ShouldBe(expected);

    [Fact]
    public void Leading_words_skip_comments_and_stop_at_symbols()
    {
        SqlText.LeadingWords("-- only a comment").ShouldBeEmpty();
        SqlText.LeadingWords("/* unterminated").ShouldBeEmpty();
        SqlText.LeadingWords("select * from t").ShouldBe(["select"]);
        SqlText.LeadingWords("create unique index", 2).ShouldBe(["create", "unique"]);
        Should.Throw<ArgumentNullException>(() => SqlText.LeadingWords(null!));
    }

    [Fact]
    public void Server_messages_activity_columns_times_and_truncated_values()
    {
        var notice = PostgresSession.ToMessage(new Npgsql.PostgresNotice("NOTICE", "NOTICE", "00000", "hi"));
        (notice.Text, notice.Position).ShouldBe(("hi", (int?)null));
        PostgresSession.ToMessage(new Npgsql.PostgresNotice("hi", "WARNING", "WARNING", "01000", position: 7)).Position.ShouldBe(7);
        PostgresSession.ToMessage(new Npgsql.PostgresException("bad", "ERROR", "ERROR", "42601", position: 3)).Position.ShouldBe(3);
        PostgresSession.ToMessage(new Npgsql.PostgresException("bad", "ERROR", "ERROR", "42601", internalPosition: 5)).Position.ShouldBe(5);
        PostgresSession.ToMessage(new Npgsql.PostgresException("bad", "ERROR", "ERROR", "42601")).Position.ShouldBeNull();
        PostgresSession.ActivityColumns(new Dude.Sdk.Servers.ServerProfile { Product = "PostgreSQL", Version = new Version(9, 1) }).Pid.ShouldBe("a.procpid");
        PostgresSession.ActivityColumns(new Dude.Sdk.Servers.ServerProfile { Product = "PostgreSQL", Version = new Version(9, 2) }).Pid.ShouldBe("a.pid");
        // Sequences before PostgreSQL 10: the settings come from the sequence itself, and CREATE SEQUENCE takes no type.
        var seq = new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Schema, "s").Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Sequence, "n"));
        var old = PostgresSession.SequenceQuery(new Dude.Sdk.Servers.ServerProfile { Product = "PostgreSQL", Version = new Version(9, 6) }, seq);
        old.Query.ShouldBe("SELECT NULL::text, start_value, increment_by, min_value, max_value, cache_value, is_cycled FROM s.n");
        old.Parameters.ShouldBeEmpty();
        PostgresSession.SequenceQuery(new Dude.Sdk.Servers.ServerProfile { Product = "PostgreSQL", Version = new Version(10, 0) }, seq).Parameters.ShouldBe(["s", "n"]);
        PostgresSession.SequenceQuery(new Dude.Sdk.Servers.ServerProfile { Product = "PostgreSQL", Version = new Version(10, 0) },
            new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Sequence, "loose")).Parameters.ShouldBe(["public", "loose"], "a sequence outside a schema is looked up in public");
        PostgresSession.SequenceDdl("s.n", null, 1L, 1L, 1L, 9L, 1L, cycle: true).ShouldBe("CREATE SEQUENCE s.n INCREMENT BY 1 MINVALUE 1 MAXVALUE 9 START WITH 1 CACHE 1 CYCLE;\n");
        PostgresSession.SequenceDdl("s.n", "integer", 1L, 1L, 1L, 9L, 1L, cycle: false).ShouldBe("CREATE SEQUENCE s.n AS integer INCREMENT BY 1 MINVALUE 1 MAXVALUE 9 START WITH 1 CACHE 1;\n");
        var now = DateTimeOffset.UtcNow;
        PostgresSession.Time(now).ShouldBe(now);
        PostgresSession.Time(now.UtcDateTime).ShouldBe(now);
        PostgresSession.Time(null).ShouldBeNull();
        ValueReader.Truncate("abc", 0).ShouldBe("abc");
        ValueReader.Truncate("abc", 5).ShouldBe("abc");
        ValueReader.Truncate("abcdef", 2).ShouldBeOfType<Dude.Sdk.Sessions.TruncatedValue>().Length.ShouldBe(6);
        ValueReader.Truncate(new byte[] { 1, 2 }, 5).ShouldBeOfType<byte[]>();
        ValueReader.Truncate(new byte[] { 1, 2, 3 }, 1).ShouldBeOfType<Dude.Sdk.Sessions.TruncatedValue>().Length.ShouldBe(3);
        ValueReader.Truncate(42, 1).ShouldBe(42);
    }

    [Fact]
    public void Maps_server_severities_and_flavors()
    {
        PostgresSession.Severity("DEBUG").ShouldBe(Dude.Sdk.Sessions.MessageSeverity.Debug);
        PostgresSession.Severity("log").ShouldBe(Dude.Sdk.Sessions.MessageSeverity.Info);
        PostgresSession.Severity("INFO").ShouldBe(Dude.Sdk.Sessions.MessageSeverity.Info);
        PostgresSession.Severity("NOTICE").ShouldBe(Dude.Sdk.Sessions.MessageSeverity.Notice);
        PostgresSession.Severity("WARNING").ShouldBe(Dude.Sdk.Sessions.MessageSeverity.Warning);
        PostgresSession.Severity("FATAL").ShouldBe(Dude.Sdk.Sessions.MessageSeverity.Error);
        ServerProbe.DetectFlavor("PostgreSQL 13.0 on x86_64, compiled by gcc, CockroachDB CCL v23.1").ShouldBe("CockroachDB");
        ServerProbe.DetectFlavor("PostgreSQL 11.2-YB-2.20.0.0-b0").ShouldBe("YugabyteDB");
        ServerProbe.DetectFlavor("PostgreSQL 8.0.2 on i686-pc-linux-gnu, Redshift 1.0.77467").ShouldBe("Amazon Redshift");
        ServerProbe.DetectFlavor("PostgreSQL 17.2").ShouldBeNull();
        ServerProbe.DetectFlavor("(openGauss 5.0.1 build 33b035fd) compiled at 2023-12-15").ShouldBe("openGauss");
        ServerProbe.DetectFlavor("PostgreSQL 9.2.4 (GaussDB Kernel 505.1.0 build)").ShouldBe("GaussDB");
        ServerProbe.DetectFlavor("PostgreSQL 14.9 (PolarDB 14.9.13.0 build)").ShouldBe("PolarDB for PostgreSQL");
        ServerProbe.DetectFlavor("PostgreSQL 15.5 on x86_64, Fujitsu Enterprise Postgres 15").ShouldBe("Fujitsu Enterprise Postgres");
        ValueReaderTruncates();
    }

    private static void ValueReaderTruncates()
    {
        ValueReader.Truncate("abc", 0).ShouldBe("abc");
        ValueReader.Truncate("abc", 5).ShouldBe("abc");
        ValueReader.Truncate(42, 1).ShouldBe(42);
        ValueReader.Truncate("abcdef", 2).ShouldBeOfType<Dude.Sdk.Sessions.TruncatedValue>().Length.ShouldBe(6);
    }
}
