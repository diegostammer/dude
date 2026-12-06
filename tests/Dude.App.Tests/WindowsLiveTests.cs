using Dude.Core.Connections;
using Dude.Core.Platform;
using Microsoft.Data.SqlClient;

namespace Dude.App.Tests;

/// <summary>
/// The Windows parts against a real SQL Server on Windows named by DUDE_TEST_MSSQL_WINDOWS (a connection string), run
/// on a Windows computer: the registry's client aliases, the instance's service state through WMI and its error logs
/// read through the administrative share. Skipped, with a message naming the variable, when it is not set.
/// </summary>
public sealed class WindowsLiveTests
{
    /// <summary>The variable that names a Windows SQL Server for the live tests.</summary>
    public const string Variable = "DUDE_TEST_MSSQL_WINDOWS";

    /// <summary>The Windows server's connection string, or the test skipped (also when this computer is not Windows).</summary>
    internal static SqlConnectionStringBuilder Server()
    {
        var text = Environment.GetEnvironmentVariable(Variable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(text), $"Set {Variable} to the connection string of a SQL Server on Windows to run this test.");
        Assert.SkipUnless(OperatingSystem.IsWindows(), $"The registry, WMI and shares of {Variable} are read from a Windows computer.");
        return new SqlConnectionStringBuilder(text);
    }

    private static async Task<string> ScalarAsync(SqlConnectionStringBuilder server, string sql)
    {
        await using var connection = new SqlConnection(server.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new SqlCommand(sql, connection);
        return $"{await command.ExecuteScalarAsync(TestContext.Current.CancellationToken)}";
    }

    [Fact]
    [Feature("CONN-0012")]
    public void The_registry_client_aliases_are_read_in_both_views()
    {
        Server();
        var reader = ClientAliases.ForThisMachine().ShouldNotBeNull();
        var values = reader.Read();
        ClientAliases.Read(reader).Count.ShouldBeLessThanOrEqualTo(values.Count, "each alias once, only the libraries DUDE speaks");
    }

    [Fact]
    [Feature("EXPL-0216")]
    public async Task The_instance_service_state_comes_from_wmi()
    {
        var server = Server();
        var instance = await ScalarAsync(server, "SELECT CAST(SERVERPROPERTY('InstanceName') AS nvarchar(128))");
        var machine = await ScalarAsync(server, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(128))");
        var status = (await SqlServerServices.ForThisMachine().ShouldNotBeNull().ReadAsync(machine, SqlServerServices.ServiceName(instance), TestContext.Current.CancellationToken)).ShouldNotBeNull();
        status.State.ShouldBe("Running", "the server answered the query");
    }

    [Fact]
    [Feature("EXPL-0217")]
    public async Task The_error_logs_are_listed_through_the_administrative_share()
    {
        var server = Server();
        var log = await ScalarAsync(server, "SELECT CAST(SERVERPROPERTY('ErrorLogFileName') AS nvarchar(4000))");
        var machine = await ScalarAsync(server, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(128))");
        var folder = SharePaths.FolderOn(machine, log);
        new HostFileSystem().Files(folder, "errorlog*").ShouldContain(f => Path.GetFileName(f).Equals("ERRORLOG", StringComparison.OrdinalIgnoreCase));
    }
}
