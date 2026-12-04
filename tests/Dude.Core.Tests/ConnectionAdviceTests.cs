using Dude.Core.Connections;

namespace Dude.Core.Tests;

public class ConnectionAdviceTests
{
    [Theory]
    [Feature("PLAT-0018")]
    [InlineData("28P01: password authentication failed for user \"dude\"", ConnectionAdvice.Password)]
    [InlineData("28000: no pg_hba.conf entry for host \"10.0.0.1\"", ConnectionAdvice.Hba)]
    [InlineData("3D000: database \"shop\" does not exist", ConnectionAdvice.Database)]
    [InlineData("The remote certificate is invalid according to the validation procedure", ConnectionAdvice.Tls)]
    [InlineData("Name or service not known", ConnectionAdvice.Host)]
    [InlineData("Connection refused 127.0.0.1:1", ConnectionAdvice.Refused)]
    [InlineData("The operation has timed out.", ConnectionAdvice.Timeout)]
    [InlineData("Received unexpected backend message; protocol violation", ConnectionAdvice.Compatibility)]
    [InlineData("Something odd", ConnectionAdvice.General)]
    [InlineData("the database is locked", ConnectionAdvice.General)]
    public void Errors_map_to_what_to_check(string error, string advice) => ConnectionAdvice.For(error)[0].ShouldBe(advice);

    [Fact]
    [Feature("PLAT-0018")]
    public void The_whole_chain_of_causes_is_read()
    {
        var error = new InvalidOperationException("Failed to connect", new System.Security.Authentication.AuthenticationException("handshake", new TimeoutException("slow")));
        ConnectionAdvice.For(error).ShouldBe([ConnectionAdvice.Tls, ConnectionAdvice.Timeout]);
        Should.Throw<ArgumentNullException>(() => ConnectionAdvice.For((Exception)null!));
        Should.Throw<ArgumentNullException>(() => ConnectionAdvice.For((string)null!));
        new ConnectionTestResult(true, "ok", "log").Advice.ShouldBeEmpty();
    }
}
