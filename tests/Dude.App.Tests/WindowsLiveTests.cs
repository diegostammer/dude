using Dude.Core.Connections;
using Dude.Core.Platform;
using Dude.Tools.SqlServer;
using Microsoft.Data.SqlClient;

namespace Dude.App.Tests;

/// <summary>
/// The Windows parts against a real SQL Server on Windows named by DUDE_TEST_MSSQL_WINDOWS (a connection string), run
/// on a Windows computer: the registry's client aliases, the instance's service state through WMI and its error logs
/// read through the administrative share; and the server's own policy job (its PowerShell step runs on Windows only)
/// writing the health state DUDE marks the tree with; and Machine Learning Services (installed with Python) running a
/// script and scoring a RevoScale model with PREDICT. Skipped, with a message naming the variable, when it is not set.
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

    [Fact]
    [Feature("AI-0002")]
    public async Task A_python_script_runs_and_a_revoscale_model_is_scored_with_predict()
    {
        var server = AnyClient();
        var db = $"mlwin_{Guid.NewGuid():N}"[..14];
        async Task<List<object[]>> Rows(string sql, string catalog)
        {
            await using var connection = new SqlConnection(new SqlConnectionStringBuilder(server.ConnectionString) { InitialCatalog = catalog }.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new SqlCommand(sql, connection) { CommandTimeout = 300 };
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            var rows = new List<object[]>();
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                var row = new object[reader.FieldCount];
                reader.GetValues(row);
                rows.Add(row);
            }

            return rows;
        }

        var was = await ScalarAsync(server, MachineLearning.SettingQuery);
        await Rows($"CREATE DATABASE [{db}]; {MachineLearning.Enable(true)}", "master");
        try
        {
            var doubled = await Rows(MachineLearning.Execute("Python", "OutputDataSet = InputDataSet * 2", "SELECT 21 AS x", "InputDataSet", "OutputDataSet", "x int"), db);
            doubled.ShouldHaveSingleItem()[0].ShouldBe(42);

            foreach (var statement in MachineLearning.ImportModel("[dbo].[models]", "line", new ExternalContent(null, [0x00])))
            {
                await Rows(statement, db);
            }

            await Rows("""
                DECLARE @model varbinary(max);
                EXEC sp_execute_external_script @language = N'Python', @script = N'
                from revoscalepy import rx_lin_mod, rx_serialize_model
                model = rx_serialize_model(rx_lin_mod("y ~ x", data = InputDataSet), realtime_scoring_only = True)',
                  @input_data_1 = N'SELECT CAST(x AS float) AS x, CAST(2 * x AS float) AS y FROM (VALUES (1), (2), (3), (4)) AS v(x)',
                  @params = N'@model varbinary(max) OUTPUT', @model = @model OUTPUT;
                UPDATE dbo.models SET model = @model WHERE name = N'line';
                """, db);
            var scored = await Rows(MachineLearning.Predict("SELECT model FROM dbo.models WHERE name = N'line'", "SELECT CAST(10 AS float) AS x", "y_Pred float"), db);
            Convert.ToDouble(scored.ShouldHaveSingleItem()[1], System.Globalization.CultureInfo.InvariantCulture).ShouldBe(20, 0.001);
        }
        finally
        {
            await Rows($"{MachineLearning.Enable(was == "1")} IF DB_ID(N'{db}') IS NOT NULL BEGIN ALTER DATABASE [{db}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{db}]; END;", "master");
        }
    }
}
