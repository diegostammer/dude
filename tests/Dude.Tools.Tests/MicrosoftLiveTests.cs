using Dude.Tools.SqlServer;
using Microsoft.Data.SqlClient;

namespace Dude.Tools.Tests;

/// <summary>
/// The statements of features only Windows SQL Server or Azure SQL have, run against a real one. They run only when a
/// variable holds a connection string (with a login allowed to make databases, Agent objects and catalog folders):
/// DUDE_TEST_MSSQL_WINDOWS for SQL Server on Windows (Agent, WMI, Integration Services and its catalog, the data
/// collector), DUDE_TEST_AZURE_SQL for an Azure SQL Database logical server's master, DUDE_TEST_AZURE_SQL_MI for a
/// managed instance (with DUDE_TEST_AZURE_ENTRA_USER, a Microsoft Entra user of its tenant). Without them they skip,
/// naming the variable.
/// </summary>
public sealed class MicrosoftLiveTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Need(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(value), $"Live test: set {variable} to a connection string to run it.");
        return value!.Trim();
    }

    private static string Unique(string prefix) => prefix + "_" + Guid.NewGuid().ToString("N")[..8];

    private static async Task<SqlConnection> OpenAsync(string connection, string? database = null)
    {
        var builder = new SqlConnectionStringBuilder(connection);
        if (database is not null)
        {
            builder.InitialCatalog = database;
        }

        var open = new SqlConnection(builder.ConnectionString);
        await open.OpenAsync(Ct);
        return open;
    }

    private static async Task RunAsync(string connection, string sql, string? database = null, int seconds = 600)
    {
        await using var open = await OpenAsync(connection, database);
        foreach (var batch in TSqlt.Batches(sql))
        {
            await using var command = open.CreateCommand();
            command.CommandText = batch;
            command.CommandTimeout = seconds;
            await command.ExecuteNonQueryAsync(Ct);
        }
    }

    /// <summary>Seconds a query may take: the Windows test server is a VM sharing the host with Docker, at times slow.</summary>
    private const int QueryTimeout = 300;

    private static async Task<object?> ScalarAsync(string connection, string sql, string? database = null)
    {
        await using var open = await OpenAsync(connection, database);
        await using var command = open.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = QueryTimeout;
        var value = await command.ExecuteScalarAsync(Ct);
        return value is DBNull ? null : value;
    }

    private static async Task<List<object?[]>> RowsAsync(string connection, string sql, string? database = null)
    {
        await using var open = await OpenAsync(connection, database);
        await using var command = open.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = QueryTimeout;
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<object?[]>();
        while (await reader.ReadAsync(Ct))
        {
            var row = new object?[reader.FieldCount];
            reader.GetValues(row);
            rows.Add([.. row.Select(v => v is DBNull ? null : v)]);
        }

        return rows;
    }

    private static async Task UntilAsync(Func<Task<bool>> done, string what, int seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!await done())
        {
            if (DateTime.UtcNow > until)
            {
                throw new TimeoutException("Timed out waiting for " + what);
            }

            await Task.Delay(2000, Ct);
        }
    }

    /// <summary>Runs a statement that starts an Agent job, again while the job refuses it as busy (error 22022).</summary>
    private static Task WhenAgentTakesItAsync(string connection, string sql) => UntilAsync(
        async () =>
        {
            try
            {
                await RunAsync(connection, sql);
                return true;
            }
            catch (SqlException e) when (e.Number == 22022)
            {
                return false;
            }
        },
        "the Agent job to take: " + sql,
        600);

    [Fact]
    [Feature("ADMN-0004")]
    public async Task An_azure_sql_database_is_created_with_its_tier_size_and_backup_redundancy()
    {
        var server = Need("DUDE_TEST_AZURE_SQL");
        var name = Unique("dude_live");
        try
        {
            await RunAsync(server, AzureSqlDatabase.Create(new AzureDatabasePlan { Name = name, Edition = "Basic", Objective = "Basic", MaxSizeGb = 1, BackupRedundancy = "LOCAL" }), "master");
            await UntilAsync(async () => await ScalarAsync(server, $"SELECT state_desc FROM sys.databases WHERE name = N'{name}'", "master") as string == "ONLINE", "the database", 600);
            (await ScalarAsync(server, $"SELECT CAST(DATABASEPROPERTYEX(N'{name}', 'Edition') AS nvarchar(60))", "master")).ShouldBe("Basic");
            (await ScalarAsync(server, $"SELECT CAST(DATABASEPROPERTYEX(N'{name}', 'ServiceObjective') AS nvarchar(60))", "master")).ShouldBe("Basic");
            (await ScalarAsync(server, "SELECT CAST(DATABASEPROPERTYEX(DB_NAME(), 'MaxSizeInBytes') AS bigint)", name)).ShouldBe(1L << 30);
        }
        finally
        {
            await RunAsync(server, $"DROP DATABASE IF EXISTS [{name}];", "master");
        }
    }

    [Fact]
    [Feature("ADMN-0131")]
    public async Task An_azure_sql_databases_time_zone_is_set_and_read_back()
    {
        var server = Need("DUDE_TEST_AZURE_SQL");
        var database = new SqlConnectionStringBuilder(server).InitialCatalog;
        Assert.SkipWhen(string.IsNullOrEmpty(database) || database == "master", "Live test: DUDE_TEST_AZURE_SQL must name a user database (Initial Catalog) for the time zone test.");
        var before = await ScalarAsync(server, "SELECT CAST(value AS nvarchar(128)) FROM sys.database_scoped_configurations WHERE name = 'TIME_ZONE'", database);
        try
        {
            await RunAsync(server, "ALTER DATABASE SCOPED CONFIGURATION SET TIME_ZONE = N'E. South America Standard Time';", database);
            (await ScalarAsync(server, "SELECT CAST(value AS nvarchar(128)) FROM sys.database_scoped_configurations WHERE name = 'TIME_ZONE'", database)).ShouldBe("E. South America Standard Time");
        }
        finally
        {
            await RunAsync(server, $"ALTER DATABASE SCOPED CONFIGURATION SET TIME_ZONE = {(before is string zone && zone.Length > 0 ? TSql.Literal(zone) : "LOCAL")};", database);
        }
    }

    [Fact]
    [Feature("ADMN-0130")]
    public async Task A_managed_instance_makes_an_entra_login()
    {
        var server = Need("DUDE_TEST_AZURE_SQL_MI");
        var user = Need("DUDE_TEST_AZURE_ENTRA_USER");
        (await ScalarAsync(server, "SELECT CAST(SERVERPROPERTY('EngineEdition') AS int)")).ShouldBe(8);
        try
        {
            await RunAsync(server, $"CREATE LOGIN [{user}] FROM EXTERNAL PROVIDER WITH DEFAULT_DATABASE = [master];");
            (await ScalarAsync(server, $"SELECT type_desc FROM sys.server_principals WHERE name = N'{user}'")).ShouldBe("EXTERNAL_LOGIN");
        }
        finally
        {
            await RunAsync(server, $"IF SUSER_ID(N'{user}') IS NOT NULL DROP LOGIN [{user}];");
        }
    }

    [Fact]
    [Feature("AUTO-0069")]
    public async Task A_wmi_alert_is_added_and_deleted()
    {
        var server = Need("DUDE_TEST_MSSQL_WINDOWS");
        var alert = new AgentAlert { Name = Unique("dude_wmi"), Kind = AlertKind.Wmi, WmiQuery = "SELECT * FROM DEADLOCK_GRAPH" };
        try
        {
            await RunAsync(server, SqlAgent.SaveAlert(alert), "msdb");

            // msdb keeps a WMI alert (event_id 8) with its namespace in database_name and its query in
            // performance_condition; DUDE's own query reads it back as a WMI alert.
            var row = (await RowsAsync(server, SqlAgent.AlertsQuery)).Single(r => (string?)r[0] == alert.Name);
            var read = SqlAgent.Alert(row, [], []);
            read.Kind.ShouldBe(AlertKind.Wmi);
            read.WmiNamespace.ShouldBe(AgentAlert.DefaultWmiNamespace);
            read.WmiQuery.ShouldBe(alert.WmiQuery);
        }
        finally
        {
            await RunAsync(server, $"IF EXISTS (SELECT * FROM msdb.dbo.sysalerts WHERE name = N'{alert.Name}') {SqlAgent.DeleteAlert(alert.Name)};", "msdb");
        }
    }

    [Fact]
    [Feature("AUTO-0054")]
    public async Task Integration_services_and_analysis_services_job_steps_are_saved()
    {
        var server = Need("DUDE_TEST_MSSQL_WINDOWS");
        var job = new JobDefinition { Name = Unique("dude_steps"), Enabled = false };
        var ssis = new JobStep { Name = "package", Subsystem = SsisStep.Subsystem };
        ssis.Command = SsisStep.Command(new SsisPackage { Source = SsisPackageSource.FileSystem, Path = @"C:\packages\load.dtsx" });
        job.Steps.Add(ssis);
        job.Steps.Add(new JobStep { Name = "cube", Subsystem = "ANALYSISCOMMAND", Server = "localhost", Database = "Sales", Command = "<Process xmlns=\"http://schemas.microsoft.com/analysisservices/2003/engine\" />" });
        try
        {
            await RunAsync(server, SqlAgent.SaveJob(job), "msdb");
            var steps = await RowsAsync(server, $"SELECT s.subsystem, s.command, s.server, s.database_name FROM msdb.dbo.sysjobsteps s JOIN msdb.dbo.sysjobs j ON j.job_id = s.job_id WHERE j.name = N'{job.Name}' ORDER BY s.step_id");
            steps.Select(s => (string?)s[0]).ShouldBe(["SSIS", "ANALYSISCOMMAND"]);
            SsisStep.Parse((string)steps[0][1]!).Path.ShouldBe(@"C:\packages\load.dtsx");
            ((string?)steps[1][2]).ShouldBe("localhost");
            ((string?)steps[1][3]).ShouldBe("Sales");
        }
        finally
        {
            await RunAsync(server, $"IF EXISTS (SELECT * FROM msdb.dbo.sysjobs WHERE name = N'{job.Name}') EXEC msdb.dbo.sp_delete_job @job_name = N'{job.Name}';", "msdb");
        }
    }

    [Fact]
    [Feature("ADMN-0140")]
    public async Task The_ssis_catalog_takes_folders_environments_and_typed_variables()
    {
        var server = Need("DUDE_TEST_MSSQL_WINDOWS");
        Assert.SkipWhen(await ScalarAsync(server, "SELECT DB_ID(N'SSISDB')") is null, "Live test: the server of DUDE_TEST_MSSQL_WINDOWS has no SSIS catalog (SSISDB).");
        Assert.SkipUnless(
            new SqlConnectionStringBuilder(server).IntegratedSecurity,
            "Live test: the SSIS catalog's procedures refuse SQL Server logins; set DUDE_TEST_MSSQL_WINDOWS with Integrated Security=true (scripts/windows-live.sh runs this test inside the Windows server).");
        var folder = Unique("dude_folder");
        try
        {
            await RunAsync(server, SsisCatalog.CreateFolder(folder), "SSISDB");
            await RunAsync(server, SsisCatalog.FolderDescription(folder, "made by the live test"), "SSISDB");
            await RunAsync(server, SsisCatalog.CreateEnvironment(folder, "prod", "production"), "SSISDB");
            await RunAsync(server, SsisCatalog.CreateVariable(folder, "prod", new SsisVariable(0, "Server", "String", false, null, "the server"), "prod-sql"), "SSISDB");
            await RunAsync(server, SsisCatalog.CreateVariable(folder, "prod", new SsisVariable(0, "Retries", "Int32", false, null, string.Empty), "3"), "SSISDB");
            var environment = (long)(await ScalarAsync(server, $"SELECT e.environment_id FROM catalog.environments e JOIN catalog.folders f ON f.folder_id = e.folder_id WHERE f.name = N'{folder}'", "SSISDB"))!;
            var variables = (await RowsAsync(server, SsisCatalog.VariablesQuery(environment), "SSISDB")).Select(SsisCatalog.Variable).ToList();
            variables.Select(v => (v.Name, v.Type, v.Value)).ShouldBe([("Retries", "Int32", "3"), ("Server", "String", "prod-sql")], ignoreOrder: true);
            await RunAsync(server, SsisCatalog.DeleteVariable(folder, "prod", "Retries"), "SSISDB");
            await RunAsync(server, SsisCatalog.DeleteEnvironment(folder, "prod"), "SSISDB");
        }
        finally
        {
            await RunAsync(server, $"IF EXISTS (SELECT * FROM catalog.environments e JOIN catalog.folders f ON f.folder_id = e.folder_id WHERE f.name = N'{folder}') {SsisCatalog.DeleteEnvironment(folder, "prod")}", "SSISDB");
            await RunAsync(server, $"IF EXISTS (SELECT * FROM catalog.folders WHERE name = N'{folder}') {SsisCatalog.DeleteFolder(folder)}", "SSISDB");
        }
    }

    [Fact]
    [Feature("MONI-0118")]
    public async Task The_data_collector_collects_disk_usage_into_a_new_warehouse()
    {
        var server = Need("DUDE_TEST_MSSQL_WINDOWS");
        var warehouse = Unique("dude_mdw");
        var jobs = (await RowsAsync(server, "SELECT name FROM msdb.dbo.sysjobs")).Select(r => (string)r[0]!).ToHashSet();
        var config = CollectorConfig.From(await RowsAsync(server, DataCollector.ConfigQuery));
        Assert.SkipWhen(config.Enabled || config.HasWarehouse, "Live test: the data collector of DUDE_TEST_MSSQL_WINDOWS is in use; the test needs it unconfigured.");
        try
        {
            await RunAsync(server, DataCollector.CreateDatabase(warehouse));
            var script = (string)(await ScalarAsync(server, DataCollector.ScriptQuery))!;

            // One session, as DUDE runs it: the script keeps state in temporary tables from batch to batch, and puts
            // the database in single-user mode until its last batch.
            await using (var session = await OpenAsync(server, warehouse))
            {
                foreach (var statement in DataCollector.Install(warehouse, script))
                {
                    await using var command = session.CreateCommand();
                    command.CommandText = statement;
                    command.CommandTimeout = 600;
                    await command.ExecuteNonQueryAsync(Ct);
                }
            }

            var instance = (string)(await ScalarAsync(server, DataCollector.ServerNameQuery))!;
            foreach (var statement in DataCollector.Configure(instance, warehouse, null, 1))
            {
                await RunAsync(server, statement);
            }

            await RunAsync(server, DataCollector.Enable);
            var disk = (await RowsAsync(server, DataCollector.SetsQuery)).Select(DataCollector.Set).Single(s => s.Id == 1);
            await RunAsync(server, DataCollector.Run(disk.Id));
            await UntilAsync(async () => (await RowsAsync(server, DataCollector.LogQuery(disk.Id))).Any(r => Convert.ToString(r[2], System.Globalization.CultureInfo.InvariantCulture) is "1" or "2"), "the collection", 600);
            (await RowsAsync(server, DataCollector.LogQuery(disk.Id)))[0][3].ShouldBe(string.Empty);

            // A non-cached set's job collects, then uploads in its next step: the warehouse fills a little later.
            await UntilAsync(async () => (await RowsAsync(server, DataCollector.DiskQuery(warehouse, 24))).Count > 0, "the upload", 600);

            // A cached set: started, its cache uploaded on demand, stopped.
            await RunAsync(server, DataCollector.Start(2));
            await UntilAsync(async () => (await RowsAsync(server, DataCollector.SetsQuery)).Select(DataCollector.Set).Single(s => s.Id == 2).IsRunning, "the running set", 120);

            // Starting a cached set queues its upload job, and stopping it runs that job once more; the job refuses a
            // request while another is pending or running (SQL Server Agent error 22022), so each waits for its turn.
            await WhenAgentTakesItAsync(server, DataCollector.Upload(2));
            await WhenAgentTakesItAsync(server, DataCollector.Stop(2));
            (await RowsAsync(server, DataCollector.SetsQuery)).Select(DataCollector.Set).Single(s => s.Id == 2).IsRunning.ShouldBeFalse();
        }
        finally
        {
            SqlConnection.ClearAllPools(); // no pooled connection may keep the warehouse in use
            await RunAsync(server, "EXEC msdb.dbo.sp_syscollector_disable_collector; EXEC msdb.dbo.sp_syscollector_cleanup_collector;");
            foreach (var job in (await RowsAsync(server, "SELECT name FROM msdb.dbo.sysjobs")).Select(r => (string)r[0]!).Where(j => !jobs.Contains(j)))
            {
                await RunAsync(server, $"EXEC msdb.dbo.sp_delete_job @job_name = {TSql.Literal(job)};");
            }

            await RunAsync(server, $"IF DB_ID(N'{warehouse}') IS NOT NULL BEGIN ALTER DATABASE [{warehouse}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{warehouse}]; END");
        }
    }
}
