using Dude.Sdk.Connections;

namespace Dude.Drivers.PostgreSql.Tests;

/// <summary>libpq key/value text and connection settings at their edges.</summary>
public class ConnectionStringEdgeTests
{
    [Fact]
    [Feature("CONN-0045")]
    public void Key_value_text_tolerates_spaces_and_reports_what_is_missing()
    {
        PostgresUrl.ParseKeyValue("  host = db   dbname='a b'  ").ShouldBe([new("host", "db"), new("dbname", "a b")]);
        PostgresUrl.ParseKeyValue("host=db\t").ShouldBe([new("host", "db")]);
        PostgresUrl.ParseKeyValue("password='it\\'s'").Single().Value.ShouldBe("it's");
        PostgresUrl.ParseKeyValue("user=a\\ b").Single().Value.ShouldBe("a b");
        PostgresUrl.ParseKeyValue(string.Empty).ShouldBeEmpty();
        PostgresUrl.ParseKeyValue("host=").Single().Value.ShouldBeEmpty();
        Should.Throw<FormatException>(() => PostgresUrl.ParseKeyValue("host")).Message.ShouldContain("Missing '=' after 'host'");
        Should.Throw<FormatException>(() => PostgresUrl.ParseKeyValue("host db")).Message.ShouldContain("Missing '='");
        Should.Throw<FormatException>(() => PostgresUrl.ParseKeyValue("host   ")).Message.ShouldContain("Missing '='");
        Should.Throw<FormatException>(() => PostgresUrl.ParseKeyValue("password='open")).Message.ShouldContain("Unterminated");
    }

    [Theory]
    [Feature("CONN-0045")]
    [InlineData("disable", TlsMode.Disable)]
    [InlineData(" Allow ", TlsMode.Allow)]
    [InlineData("prefer", TlsMode.Prefer)]
    [InlineData("require", TlsMode.Require)]
    [InlineData("verify-ca", TlsMode.VerifyCa)]
    [InlineData("VerifyCa", TlsMode.VerifyCa)]
    [InlineData("verify-full", TlsMode.VerifyFull)]
    [InlineData("verifyfull", TlsMode.VerifyFull)]
    public void Every_sslmode_spelling_is_read(string text, TlsMode mode) => PostgresUrl.ParseSslMode(text).ShouldBe(mode);

    [Fact]
    [Feature("CONN-0045")]
    public void Unknown_sslmodes_are_refused() => Should.Throw<FormatException>(() => PostgresUrl.ParseSslMode("sometimes")).Message.ShouldContain("sometimes");

    [Fact]
    [Feature("CONN-0045", "CONN-0024")]
    public void Several_hosts_take_the_default_port_and_the_search_path_is_passed_on()
    {
        var settings = new ConnectionSettings
        {
            DriverId = "postgresql",
            Host = "a,b",
            Port = 6000,
            Properties = new Dictionary<string, string> { ["search_path"] = "sales,public" },
        };
        var builder = PostgresDriver.ConnectionString(settings);
        builder.Host.ShouldBe("a:6000,b:6000");
        builder.SearchPath.ShouldBe("sales,public");
        PostgresDriver.ConnectionString(settings with { Properties = new Dictionary<string, string> { ["port"] = "7000" } }).Host.ShouldBe("a:7000,b:6000");
        PostgresDriver.Instance.Info.ClientVersion.ShouldNotBeNullOrEmpty();
    }
}
