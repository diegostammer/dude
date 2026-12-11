using Dude.Sdk.Connections;
using Microsoft.Extensions.Logging;

namespace Dude.Drivers.MySql.Tests;

/// <summary>The cleartext policy, the authentication guard and the Kerberos settings without a server.</summary>
public sealed class AuthenticationUnitTests
{
    private static readonly ConnectionSettings Plain = new() { DriverId = "mysql", Host = "db.example.com" };

    [Fact]
    [Feature("CONN-0221")]
    public void The_cleartext_policy_is_read_from_the_property()
    {
        MySqlCleartext.PolicyOf(Plain).ShouldBe(CleartextPolicy.Never);
        MySqlCleartext.PolicyOf(Plain.WithProperty(MySqlCleartext.Property, " ")).ShouldBe(CleartextPolicy.Never);
        MySqlCleartext.PolicyOf(Plain.WithProperty(MySqlCleartext.Property, "never")).ShouldBe(CleartextPolicy.Never);
        MySqlCleartext.PolicyOf(Plain.WithProperty(MySqlCleartext.Property, "Secure")).ShouldBe(CleartextPolicy.Secure);
        MySqlCleartext.PolicyOf(Plain.WithProperty(MySqlCleartext.Property, "ALWAYS")).ShouldBe(CleartextPolicy.Always);
        Should.Throw<ArgumentException>(() => MySqlCleartext.PolicyOf(Plain.WithProperty(MySqlCleartext.Property, "sometimes"))).Message.ShouldContain("sometimes");
        MySqlDriver.Instance.Info.Properties.Single(p => p.Name == MySqlCleartext.Property).ConfirmChoices.ShouldBe(["always"]);
    }

    [Fact]
    [Feature("CONN-0221")]
    public void A_relay_is_needed_only_for_tcp_to_another_computer_without_a_verified_certificate()
    {
        MySqlCleartext.NeedsRelay(Plain).ShouldBeTrue();
        MySqlCleartext.NeedsRelay(Plain with { Tls = new TlsSettings { Mode = TlsMode.Require } }).ShouldBeTrue();
        MySqlCleartext.NeedsRelay(Plain with { Tls = new TlsSettings { Mode = TlsMode.VerifyCa } }).ShouldBeFalse();
        MySqlCleartext.NeedsRelay(Plain with { Tls = new TlsSettings { Mode = TlsMode.VerifyFull } }).ShouldBeFalse();
        MySqlCleartext.NeedsRelay(Plain with { Transport = Transport.Socket }).ShouldBeFalse();
        MySqlCleartext.NeedsRelay(Plain with { Host = "LOCALHOST" }).ShouldBeFalse();
        MySqlCleartext.NeedsRelay(Plain with { Host = "127.0.0.2" }).ShouldBeFalse();
        MySqlCleartext.NeedsRelay(Plain with { Host = "[::1]" }).ShouldBeFalse();
        MySqlCleartext.NeedsRelay(Plain with { Host = "10.0.0.1" }).ShouldBeTrue();
    }

    [Fact]
    [Feature("CONN-0221")]
    public void The_guard_stops_only_a_switch_to_the_cleartext_plugin_when_it_is_not_allowed()
    {
        var guard = new MySqlAuthenticationGuard(allowCleartext: false, "pam");
        using var factory = (ILoggerFactory)guard;
        factory.AddProvider(null!);
        var logger = factory.CreateLogger("MySqlConnector.MySqlConnection");
        logger.IsEnabled(LogLevel.Trace).ShouldBeTrue();
        logger.BeginScope("scope").ShouldBeNull();

        void Switch(ILogger target, string method) => target.Log(LogLevel.Trace, new EventId(2000, MySqlAuthenticationGuard.SwitchEvent),
            new List<KeyValuePair<string, object?>> { new("SessionId", "1"), new("AuthenticationMethod", method) }, null, (_, _) => string.Empty);

        logger.Log(LogLevel.Trace, new EventId(1, "Other"), "text", null, (s, _) => s);
        logger.Log(LogLevel.Trace, new EventId(2000, MySqlAuthenticationGuard.SwitchEvent), "not a list", null, (s, _) => s);
        logger.Log(LogLevel.Trace, new EventId(2000, MySqlAuthenticationGuard.SwitchEvent), new List<KeyValuePair<string, object?>>(), null, (_, _) => string.Empty);
        Switch(logger, "caching_sha2_password");
        Should.Throw<CleartextRefusedException>(() => Switch(logger, MySqlCleartext.Plugin)).Message.ShouldContain("pam");
        guard.Methods.ShouldBe([string.Empty, "caching_sha2_password", MySqlCleartext.Plugin]);

        var allowed = new MySqlAuthenticationGuard(allowCleartext: true, "pam");
        Switch(allowed, MySqlCleartext.Plugin);
        allowed.Methods.ShouldBe([MySqlCleartext.Plugin]);

        new CleartextRefusedException().Message.ShouldContain("cleartext");
        new CleartextRefusedException("m", new InvalidOperationException()).InnerException.ShouldBeOfType<InvalidOperationException>();
    }

    [Fact]
    [Feature("CONN-0007")]
    public async Task Kerberos_settings_apply_only_when_given_and_the_service_principal_loses_its_realm()
    {
        MySqlKerberos.Applies(Plain).ShouldBeFalse();
        MySqlKerberos.Applies(Plain.WithProperty(MySqlKerberos.KinitProperty, "false")).ShouldBeFalse();
        MySqlKerberos.Applies(Plain.WithProperty(MySqlKerberos.KinitProperty, "true")).ShouldBeTrue();
        MySqlKerberos.Applies(Plain.WithProperty(MySqlKerberos.ConfigProperty, "/etc/krb5.conf")).ShouldBeTrue();
        MySqlKerberos.Applies(Plain.WithProperty(MySqlKerberos.CacheProperty, "/tmp/cc")).ShouldBeTrue();
        (await MySqlKerberos.PrepareAsync(Plain, TestContext.Current.CancellationToken)).ShouldBeNull();

        MySqlKerberos.ServicePrincipal("mariadb/db.example.com@EXAMPLE.COM").ShouldBe("mariadb/db.example.com");
        MySqlKerberos.ServicePrincipal("mariadb/db.example.com").ShouldBe("mariadb/db.example.com");
        MySqlKerberos.ServicePrincipal("user@EXAMPLE.COM").ShouldBe("user@EXAMPLE.COM", "a user principal is not a service");
        MySqlKerberos.ServicePrincipal("@/x").ShouldBe("@/x");
        MySqlDriver.ConnectionString(Plain.WithProperty("server_spn", "mariadb/db@REALM")).ServerSPN.ShouldBe("mariadb/db");
        foreach (var name in new[] { MySqlCleartext.Property, MySqlKerberos.ConfigProperty, MySqlKerberos.CacheProperty, MySqlKerberos.KinitProperty, MySqlKerberos.KinitProgramProperty })
        {
            MySqlDriver.ConnectionString(Plain.WithProperty(name, name == MySqlKerberos.KinitProperty ? "false" : "x")).ShouldNotBeNull($"{name} is DUDE's own");
        }
    }

    [Fact]
    [Feature("CONN-0007")]
    public async Task Without_the_native_environment_only_dotnet_sees_the_variables()
    {
        MySqlKerberos.SetNativeEnvironment = false;
        try
        {
            var settings = Plain.WithProperty(MySqlKerberos.ConfigProperty, "/nowhere/krb5.conf");
            await using (await MySqlKerberos.PrepareAsync(settings, TestContext.Current.CancellationToken))
            {
                Environment.GetEnvironmentVariable("KRB5_CONFIG").ShouldBe("/nowhere/krb5.conf");
            }

            Environment.GetEnvironmentVariable("KRB5_CONFIG").ShouldBeNull();
        }
        finally
        {
            MySqlKerberos.SetNativeEnvironment = !OperatingSystem.IsWindows();
        }
    }

    [Fact]
    [Feature("CONN-0007")]
    public async Task Kinit_runs_the_kinit_on_the_path_unless_a_program_is_named_and_an_empty_config_is_left_unset()
    {
        var cache = Path.Combine(Path.GetTempPath(), $"dude-cc-{Guid.NewGuid():N}");
        var settings = (Plain with { User = "nobody", Password = "secret" })
            .WithProperty(MySqlKerberos.KinitProperty, "true")
            .WithProperty(MySqlKerberos.ConfigProperty, string.Empty)
            .WithProperty(MySqlKerberos.CacheProperty, cache);
        var (config, cacheBefore) = (Environment.GetEnvironmentVariable("KRB5_CONFIG"), Environment.GetEnvironmentVariable("KRB5CCNAME"));
        foreach (var program in new string?[] { null, string.Empty })
        {
            // The first run has no configuration at all, the second an empty one.
            var named = program is null
                ? (Plain with { User = "nobody", Password = "secret" }).WithProperty(MySqlKerberos.KinitProperty, "true").WithProperty(MySqlKerberos.CacheProperty, cache)
                : settings.WithProperty(MySqlKerberos.KinitProgramProperty, program);
            // Without kinit installed it cannot start; with it, it finds no KDC for the user: either way kinit was run.
            var error = await Should.ThrowAsync<InvalidOperationException>(() => MySqlKerberos.PrepareAsync(named, TestContext.Current.CancellationToken));
            error.Message.ShouldMatch(@"^kinit (could not start \(kinit\)|failed for nobody)");
            Environment.GetEnvironmentVariable("KRB5CCNAME").ShouldBe(cacheBefore, "the failed preparation put the cache back");
            Environment.GetEnvironmentVariable("KRB5_CONFIG").ShouldBe(config, "an empty configuration is not set");
        }
    }

    [Fact]
    [Feature("CONN-0007")]
    public void A_kerberos_refusal_names_the_cause_given_or_itself()
    {
        var bare = new System.Security.Authentication.AuthenticationException("refused");
        MySqlDriver.KerberosFailure("ann", bare).ShouldStartWith("Kerberos sign-in of ann failed (refused): check the ticket (kinit)");
        var caused = new System.Security.Authentication.AuthenticationException("refused", new InvalidOperationException("no ticket"));
        MySqlDriver.KerberosFailure("ann", caused).ShouldStartWith("Kerberos sign-in of ann failed (no ticket):");
    }
}
