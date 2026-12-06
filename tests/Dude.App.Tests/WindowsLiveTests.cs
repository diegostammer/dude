using Dude.Core.Connections;
using Dude.Core.Platform;
using Dude.Tools.SqlServer;
using Microsoft.Data.SqlClient;

namespace Dude.App.Tests;

/// <summary>
/// The Windows parts against a real SQL Server on Windows named by DUDE_TEST_MSSQL_WINDOWS (a connection string), run
/// on a Windows computer: the registry's client aliases, the instance's service state through WMI and its error logs
/// read through the administrative share; and the server's own policy job (its PowerShell step runs on Windows only)
/// writing the health state DUDE marks the tree with. Skipped, with a message naming the variable, when it is not set.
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

    /// <summary>The Windows server's connection string from any computer, or the test skipped.</summary>
    internal static SqlConnectionStringBuilder AnyClient()
    {
        var text = Environment.GetEnvironmentVariable(Variable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(text), $"Set {Variable} to the connection string of a SQL Server on Windows to run this test.");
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

    [Fact]
    [Feature("EXPL-0208")]
    public async Task The_servers_own_policy_job_writes_the_health_state_dude_reads()
    {
        var server = AnyClient();
        var database = PolicyManagement.Facet("Database")!;
        var condition = new PolicyComparison("AutoClose", "EQ", "False");
        var db = $"pbmwin_{Guid.NewGuid():N}"[..15];
        async Task Run(string sql, string catalog)
        {
            await using var connection = new SqlConnection(new SqlConnectionStringBuilder(server.ConnectionString) { InitialCatalog = catalog }.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new SqlCommand(sql, connection) { CommandTimeout = 120 };
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await Run($"CREATE DATABASE [{db}]; ALTER DATABASE [{db}] SET AUTO_CLOSE ON;", "master");
        try
        {
            await Run(PolicyManagement.AddCondition("dude_win_condition", database, condition, string.Empty), "msdb");
            await Run(PolicyManagement.AddPolicy("dude_win_policy", "dude_win_condition", database, string.Empty, string.Empty), "msdb");
            await Run(PolicyManagement.UpdatePolicy("dude_win_policy", "dude_win_condition", string.Empty, string.Empty, PolicyManagement.OnSchedule, PolicyManagement.NewSchedule, enabled: true).Single(), "msdb");
            var job = await ScalarAsync(server, """
                SELECT j.name FROM msdb.dbo.sysjobs j JOIN msdb.dbo.syspolicy_policies p ON j.job_id = p.job_id WHERE p.name = N'dude_win_policy'
                """);
            await Run($"EXEC msdb.dbo.sp_start_job @job_name = N'{job}';", "msdb");
            var target = string.Empty;
            for (var tries = 0; tries < 120 && target.Length == 0; tries++)
            {
                await Task.Delay(1000, TestContext.Current.CancellationToken);
                target = await ScalarAsync(server, $"""
                    SELECT TOP (1) h.target_query_expression_with_id FROM msdb.dbo.syspolicy_system_health_state h
                    JOIN msdb.dbo.syspolicy_policies p ON p.policy_id = h.policy_id WHERE p.name = N'dude_win_policy' AND h.target_query_expression_with_id LIKE N'%{db}%'
                    """);
            }

            PolicyManagement.HealthTarget(target).ShouldBe(("Database", db), "the server's own target expression names the database");
        }
        finally
        {
            await Run("""
                IF EXISTS (SELECT 1 FROM msdb.dbo.syspolicy_policies WHERE name = N'dude_win_policy')
                BEGIN
                  EXEC msdb.dbo.sp_syspolicy_update_policy @name = N'dude_win_policy', @execution_mode = 0, @schedule_uid = '00000000-0000-0000-0000-000000000000', @is_enabled = 0;
                  EXEC msdb.dbo.sp_syspolicy_delete_policy @name = N'dude_win_policy';
                END;
                IF EXISTS (SELECT 1 FROM msdb.dbo.syspolicy_object_sets WHERE object_set_name = N'dude_win_policy_ObjectSet') EXEC msdb.dbo.sp_syspolicy_delete_object_set @object_set_name = N'dude_win_policy_ObjectSet';
                IF EXISTS (SELECT 1 FROM msdb.dbo.syspolicy_conditions WHERE name = N'dude_win_condition') EXEC msdb.dbo.sp_syspolicy_delete_condition @name = N'dude_win_condition';
                WHILE EXISTS (SELECT 1 FROM msdb.dbo.sysschedules WHERE name = N'dude_win_policy_Schedule')
                BEGIN
                  DECLARE @id int = (SELECT TOP (1) schedule_id FROM msdb.dbo.sysschedules WHERE name = N'dude_win_policy_Schedule');
                  EXEC msdb.dbo.sp_delete_schedule @schedule_id = @id, @force_delete = 1;
                END;
                """, "msdb");
            await Run($"IF DB_ID(N'{db}') IS NOT NULL BEGIN ALTER DATABASE [{db}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{db}]; END;", "master");
        }
    }
}
