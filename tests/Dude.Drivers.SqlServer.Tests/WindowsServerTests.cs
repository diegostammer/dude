using Dude.Sdk.Connections;
using static Dude.Drivers.SqlServer.Tests.SqlServerFixture;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>
/// What only SQL Server on Windows does, against a live Windows server named by DUDE_TEST_MSSQL_WINDOWS (a connection
/// string); skipped, with a message naming the variable, when it is not set.
/// </summary>
public sealed class WindowsServerTests
{
    /// <summary>The variable that names a Windows SQL Server for the live tests.</summary>
    public const string Variable = "DUDE_TEST_MSSQL_WINDOWS";

    /// <summary>The Windows server's settings, or the test skipped with the variable's name.</summary>
    internal static ConnectionSettings Server()
    {
        var text = Environment.GetEnvironmentVariable(Variable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(text), $"Set {Variable} to the connection string of a SQL Server on Windows to run this test.");
        return SqlServerUrl.Parse(text!);
    }

    [Fact]
    [Feature("CONN-0112")]
    public async Task Shared_memory_reaches_the_instance_of_this_computer()
    {
        var server = Server();
        Assert.SkipUnless(OperatingSystem.IsWindows(), $"Shared memory works only on the Windows computer that runs the server of {Variable}.");
        var settings = server.WithProperty(SqlServerDriver.SharedMemory, "true") with { Host = "localhost", Port = null };
        await using var session = await SqlServerDriver.Instance.OpenAsync(settings, TestContext.Current.CancellationToken);
        (await RowsAsync(session, "SELECT net_transport FROM sys.dm_exec_connections WHERE session_id = @@SPID"))[0][0].ShouldBe("Shared memory");
    }
}
