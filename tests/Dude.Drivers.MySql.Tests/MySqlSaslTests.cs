using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using Dude.Sdk.Connections;

namespace Dude.Drivers.MySql.Tests;

/// <summary>
/// The client plugins of MySQL Enterprise's LDAP SASL and Kerberos sign-in, round by round, with SCRAM checked against the
/// RFCs' examples and Kerberos through a scripted security context.
/// </summary>
public sealed class MySqlSaslTests
{
    /// <summary>A Kerberos context that answers from a script and records what it was given.</summary>
    private sealed class ScriptedContext(params (byte[]? Token, bool Complete)[] steps) : IGssContext
    {
        private int _step;

        public List<string?> Seen { get; } = [];

        public bool Disposed { get; private set; }

        public Func<byte[], byte[]> Unwrapper { get; init; } = data => data;

        public byte[]? Step(byte[]? server, out bool complete)
        {
            Seen.Add(server is null ? null : Encoding.UTF8.GetString(server));
            var (token, done) = steps[_step++];
            complete = done;
            return token;
        }

        public byte[] Unwrap(byte[] data) => Unwrapper(data);

        public byte[] Wrap(byte[] data) => [.. "wrapped:"u8, .. data];

        public void Dispose() => Disposed = true;
    }

    private static ConnectionSettings Settings(string? user = "user", string? password = "pencil", string? spn = null)
    {
        var settings = new ConnectionSettings { DriverId = "mysql", Host = "db", User = user, Password = password };
        return spn is null ? settings : settings.WithProperty("server_spn", spn);
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static string Text(byte[]? data) => Encoding.UTF8.GetString(data!);

    // ---- SCRAM -------------------------------------------------------------------------------------------

    [Fact]
    public void Scram_sha_256_follows_rfc_7677()
    {
        var scram = new ScramClient(HashAlgorithmName.SHA256, "user", "pencil") { Nonce = "rOprNGfwEbeRWgbNEkqO" };
        Text(scram.First()).ShouldBe("n,,n=user,r=rOprNGfwEbeRWgbNEkqO");
        Text(scram.Next(Bytes("r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096")))
            .ShouldBe("c=biws,r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,p=dHzbZapWIk4jUhN+Ute9ytag9zjfMHgsqmmiz7AndVQ=");
        scram.Next(Bytes("v=6rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G4=")).ShouldBeNull();
    }

    [Fact]
    public void Scram_sha_1_follows_rfc_5802()
    {
        var scram = new ScramClient(HashAlgorithmName.SHA1, "user", "pencil") { Nonce = "fyko+d2lbbFgONRv9qkxdawL" };
        Text(scram.First()).ShouldBe("n,,n=user,r=fyko+d2lbbFgONRv9qkxdawL");
        Text(scram.Next(Bytes("r=fyko+d2lbbFgONRv9qkxdawL3rfcNHYJY1ZVvWVs7j,s=QSXCR+Q6sek8bf92,i=4096")))
            .ShouldBe("c=biws,r=fyko+d2lbbFgONRv9qkxdawL3rfcNHYJY1ZVvWVs7j,p=v0X8v3Bz2T0CJGbJQyF0X+HI4Ts=");
        scram.Next(Bytes("v=rmF9pqV8S7suAoZWja4dJRkFsKQ=")).ShouldBeNull();
    }

    [Fact]
    public void Scram_refuses_errors_foreign_nonces_and_servers_that_do_not_know_the_password()
    {
        var scram = new ScramClient(HashAlgorithmName.SHA256, "a=b,c", "pencil") { Nonce = "abc" };
        Text(scram.First()).ShouldBe("n,,n=a=3Db=2Cc,r=abc");
        Should.Throw<AuthenticationException>(() => scram.Next(Bytes("e=unknown-user"))).Message.ShouldContain("unknown-user");
        Should.Throw<AuthenticationException>(() => scram.Next(Bytes("r=xyz,s=QSXCR+Q6sek8bf92,i=1"))).Message.ShouldContain("nonce");

        scram.Next(Bytes("r=abcdef,s=QSXCR+Q6sek8bf92,i=1,x")).ShouldNotBeNull();
        Should.Throw<AuthenticationException>(() => scram.Next(Bytes("v=AAAA"))).Message.ShouldContain("signature");
        Should.Throw<AuthenticationException>(() => scram.Next(Bytes("x=1"))).Message.ShouldContain("signature");
        Should.Throw<AuthenticationException>(() => scram.Next(Bytes("e=other-error"))).Message.ShouldContain("other-error");
    }

    [Fact]
    public void The_scram_nonce_is_random_unless_set()
    {
        var first = new ScramClient(HashAlgorithmName.SHA1, "u", "p");
        var second = new ScramClient(HashAlgorithmName.SHA1, "u", "p");
        first.Nonce.ShouldNotBe(second.Nonce);
        first.Nonce.Length.ShouldBe(24);
    }

    // ---- LDAP SASL ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("SCRAM-SHA-256", "SCRAM-SHA-256", "")]
    [InlineData("GSSAPI\0ldap.example.com\0", "GSSAPI", "ldap.example.com")]
    [InlineData(" GSSAPI \0 host ", "GSSAPI", "host")]
    public void The_ldap_sasl_server_names_the_mechanism_and_maybe_its_host(string data, string mechanism, string host) =>
        MySqlLdapSaslExchange.Parse(Bytes(data)).ShouldBe((mechanism, host));

    [Theory]
    [InlineData("SCRAM-SHA-1", "n,,n=user,r=")]
    [InlineData("scram-sha-256", "n,,n=user,r=")]
    public void Ldap_sasl_signs_in_with_scram_from_the_data_sources_password(string mechanism, string start)
    {
        using var exchange = new MySqlLdapSaslExchange(Settings(), _ => throw new InvalidOperationException());
        exchange.Plugin.ShouldBe("authentication_ldap_sasl_client");
        var first = Text(exchange.Next(Bytes(mechanism)));
        first.ShouldStartWith(start);
        var nonce = first[(first.IndexOf("r=", StringComparison.Ordinal) + 2)..];
        exchange.Next(Bytes($"r={nonce}server,s=QSXCR+Q6sek8bf92,i=1")).ShouldNotBeNull();
    }

    [Fact]
    public void Ldap_sasl_without_a_user_or_password_still_answers()
    {
        using var exchange = new MySqlLdapSaslExchange(Settings(user: null, password: null), _ => throw new InvalidOperationException());
        Text(exchange.Next(Bytes("SCRAM-SHA-256"))).ShouldStartWith("n,,n=,r=");
    }

    [Fact]
    public void Ldap_sasl_gssapi_finds_the_ldap_servers_principal()
    {
        // From server_spn, else from the host the server named; the realm is not part of the target.
        foreach (var (settings, data, target) in new[]
        {
            (Settings(spn: "ldap/ldap.dude.test@DUDE.TEST"), "GSSAPI", "ldap/ldap.dude.test"),
            (Settings(), "GSSAPI\0directory.example.com", "ldap/directory.example.com"),
        })
        {
            ScriptedContext? context = null;
            string? asked = null;
            var exchange = new MySqlLdapSaslExchange(settings, t =>
            {
                asked = t;
                return context = new ScriptedContext((Bytes("token"), true));
            });
            Text(exchange.Next(Bytes(data))).ShouldBe("token");
            asked.ShouldBe(target);
            exchange.Dispose();
            context!.Disposed.ShouldBeTrue();
        }

        using var nowhere = new MySqlLdapSaslExchange(Settings(), _ => throw new InvalidOperationException());
        Should.Throw<AuthenticationException>(() => nowhere.Next(Bytes("GSSAPI"))).Message.ShouldContain("server_spn");
    }

    [Fact]
    public void Ldap_sasl_refuses_mechanisms_dude_does_not_speak()
    {
        using var exchange = new MySqlLdapSaslExchange(Settings(), _ => throw new InvalidOperationException());
        Should.Throw<AuthenticationException>(() => exchange.Next(Bytes("DIGEST-MD5"))).Message.ShouldContain("DIGEST-MD5");
    }

    // ---- SASL GSSAPI ---------------------------------------------------------------------------------------

    [Fact]
    public void Sasl_gssapi_takes_no_security_layer_once_kerberos_is_done()
    {
        var context = new ScriptedContext((Bytes("ap-req"), false), (null, false), (null, true));
        using var gss = new SaslGssapi(context);
        Text(gss.First()).ShouldBe("ap-req");
        gss.Next(Bytes("challenge")).ShouldBe([]); // no token, but SASL wants an answer
        gss.Next(Bytes("ap-rep")).ShouldBe([]);
        Text(gss.Next([0x01, 0x00, 0x10, 0x00])).ShouldBe("wrapped:\u0001\0\0\0");
        gss.Next([]).ShouldBeNull(); // the bind's outcome follows
        context.Seen.ShouldBe([null, "challenge", "ap-rep"]);
    }

    [Theory]
    [InlineData(new byte[] { 0x01, 0x00 })]
    [InlineData(new byte[] { 0x04, 0x00, 0x10, 0x00 })]
    public void Sasl_gssapi_refuses_servers_that_insist_on_a_security_layer(byte[] offer)
    {
        using var gss = new SaslGssapi(new ScriptedContext((null, true)));
        gss.First().ShouldBe([]);
        Should.Throw<AuthenticationException>(() => gss.Next(offer)).Message.ShouldContain("security layer");
    }

    // ---- Kerberos --------------------------------------------------------------------------------------------

    private static byte[] PrincipalAndRealm(string principal, string realm)
    {
        var p = Bytes(principal);
        var r = Bytes(realm);
        return [(byte)p.Length, (byte)(p.Length >> 8), .. p, (byte)r.Length, (byte)(r.Length >> 8), .. r];
    }

    [Fact]
    public void Kerberos_asks_for_a_ticket_to_the_principal_the_server_names()
    {
        MySqlKerberosExchange.Parse(PrincipalAndRealm("mysql/db.example.com@EXAMPLE.COM", "EXAMPLE.COM"))
            .ShouldBe(("mysql/db.example.com@EXAMPLE.COM", "EXAMPLE.COM"));
        string? asked = null;
        var context = new ScriptedContext((Bytes("ap-req"), false), (Bytes("more"), false), (null, true), (Array.Empty<byte>(), true));
        var exchange = new MySqlKerberosExchange(Settings(), t =>
        {
            asked = t;
            return context;
        });
        exchange.Plugin.ShouldBe("authentication_kerberos_client");
        Text(exchange.Next(PrincipalAndRealm("mysql/db.example.com@EXAMPLE.COM", "EXAMPLE.COM"))).ShouldBe("ap-req");
        asked.ShouldBe("mysql/db.example.com");
        Text(exchange.Next(Bytes("ap-rep"))).ShouldBe("more");
        exchange.Next(Bytes("x")).ShouldBeNull();
        exchange.Next(Bytes("y")).ShouldBeNull();
        exchange.Dispose();
        context.Disposed.ShouldBeTrue();
    }

    [Fact]
    public void Kerberos_uses_server_spn_when_set_and_starts_without_a_token_when_the_library_has_none()
    {
        string? asked = null;
        using var exchange = new MySqlKerberosExchange(Settings(spn: "mysql/other.example.com"), t =>
        {
            asked = t;
            return new ScriptedContext((null, false));
        });
        exchange.Next(PrincipalAndRealm("mysql/db@R", "R")).ShouldBe([]);
        asked.ShouldBe("mysql/other.example.com");

        // Nothing to dispose before the first round.
        new MySqlKerberosExchange(Settings(), _ => throw new InvalidOperationException()).Dispose();
        new MySqlLdapSaslExchange(Settings(), _ => throw new InvalidOperationException()).Dispose();
    }

    [Fact]
    public void Without_a_ticket_the_operating_systems_library_says_kerberos_failed()
    {
        var cache = Path.Combine(Path.GetTempPath(), $"dude-none-{Guid.NewGuid():N}.cc");
        var previous = Environment.GetEnvironmentVariable("KRB5CCNAME");
        Environment.SetEnvironmentVariable("KRB5CCNAME", "FILE:" + cache);
        try
        {
            using var context = new NegotiateGssContext("mysql@nowhere.invalid");
            Should.Throw<AuthenticationException>(() => context.Step(null, out _)).Message.ShouldContain("Kerberos sign-in failed");
        }
        finally
        {
            Environment.SetEnvironmentVariable("KRB5CCNAME", previous);
        }
    }

    // ---- The authentication property ---------------------------------------------------------------------------

    [Theory]
    [InlineData(null, MySqlSignIn.Auto)]
    [InlineData("", MySqlSignIn.Auto)]
    [InlineData(" Auto ", MySqlSignIn.Auto)]
    [InlineData("ldap_simple", MySqlSignIn.LdapSimple)]
    [InlineData("LDAP_SASL", MySqlSignIn.LdapSasl)]
    [InlineData("kerberos", MySqlSignIn.Kerberos)]
    public void The_authentication_property_names_the_method(string? value, MySqlSignIn method)
    {
        MySqlAuthentication.MethodOf(Settings().WithProperty(MySqlAuthentication.Property, value)).ShouldBe(method);
        MySqlAuthentication.UsesProxy(method).ShouldBe(method is MySqlSignIn.LdapSasl or MySqlSignIn.Kerberos);
    }

    [Fact]
    public void Unknown_methods_and_ldap_without_tls_are_refused()
    {
        Should.Throw<ArgumentException>(() => MySqlAuthentication.MethodOf(Settings().WithProperty(MySqlAuthentication.Property, "pam"))).Message.ShouldContain("'pam'");
        Should.Throw<ArgumentNullException>(() => MySqlAuthentication.MethodOf(null!));
        Should.Throw<ArgumentNullException>(() => MySqlAuthentication.CheckLdapSimple(null!));
        Should.Throw<CleartextRefusedException>(() => MySqlAuthentication.CheckLdapSimple(Settings() with { Tls = new TlsSettings { Mode = TlsMode.Prefer } }))
            .Message.ShouldContain("authentication_ldap_simple");
        MySqlAuthentication.CheckLdapSimple(Settings() with { Tls = new TlsSettings { Mode = TlsMode.Require } });
        MySqlAuthentication.Choices.ShouldBe(["auto", "ldap_simple", "ldap_sasl", "kerberos"]);
    }
}
