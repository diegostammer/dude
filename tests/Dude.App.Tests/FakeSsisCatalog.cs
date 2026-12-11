namespace Dude.App.Tests;

/// <summary>
/// An SSISDB database with the catalog's public surface (the catalog.* views as tables and the stored procedures the
/// catalog tab calls, with the same names and parameters) on a Linux SQL Server, where Integration Services cannot be
/// installed: what the procedures did is checked in its tables. The real catalog is tested on Windows
/// (DUDE_TEST_MSSQL_WINDOWS).
/// </summary>
public static class FakeSsisCatalog
{
    public const string Database = "SSISDB";

    public static async Task CreateAsync(SqlServerTestServer server)
    {
        await DropAsync(server);
        await server.ExecuteAsync($"CREATE DATABASE [{Database}]");
        await server.ExecuteAsync(Script, Database);
    }

    public static Task DropAsync(SqlServerTestServer server) => server.DropDatabaseAsync(Database);

    private const string Script = """
        CREATE SCHEMA catalog;
        GO
        CREATE TABLE catalog.folders (folder_id bigint IDENTITY PRIMARY KEY, name sysname NOT NULL UNIQUE, description nvarchar(1024) NULL);
        CREATE TABLE catalog.projects (project_id bigint IDENTITY PRIMARY KEY, folder_id bigint NOT NULL, name sysname NOT NULL, description nvarchar(1024) NULL,
            deployed_by_name nvarchar(128) NULL, last_deployed_time datetimeoffset NULL, stream_length int NOT NULL);
        CREATE TABLE catalog.packages (package_id bigint IDENTITY PRIMARY KEY, project_id bigint NOT NULL, name nvarchar(260) NOT NULL, description nvarchar(1024) NULL);
        CREATE TABLE catalog.environments (environment_id bigint IDENTITY PRIMARY KEY, folder_id bigint NOT NULL, name sysname NOT NULL, description nvarchar(1024) NULL);
        CREATE TABLE catalog.environment_variables (variable_id bigint IDENTITY PRIMARY KEY, environment_id bigint NOT NULL, name sysname NOT NULL, type nvarchar(128) NOT NULL,
            sensitive bit NOT NULL, value sql_variant NULL, description nvarchar(1024) NULL);
        CREATE TABLE catalog.environment_references (reference_id bigint IDENTITY PRIMARY KEY, project_id bigint NOT NULL, reference_type char(1) NOT NULL,
            environment_folder_name sysname NULL, environment_name sysname NOT NULL);
        CREATE TABLE catalog.object_parameters (parameter_id bigint IDENTITY PRIMARY KEY, project_id bigint NOT NULL, object_type smallint NOT NULL, object_name nvarchar(260) NOT NULL,
            parameter_name sysname NOT NULL, data_type nvarchar(128) NOT NULL, required bit NOT NULL, sensitive bit NOT NULL, design_default_value sql_variant NULL,
            default_value sql_variant NULL, value_type char(1) NOT NULL, referenced_variable_name nvarchar(128) NULL);
        CREATE TABLE catalog.executions (execution_id bigint IDENTITY PRIMARY KEY, folder_name sysname NOT NULL, project_name sysname NOT NULL, package_name nvarchar(260) NOT NULL,
            reference_id bigint NULL, use32bitruntime bit NOT NULL, status int NOT NULL, start_time datetimeoffset NULL, end_time datetimeoffset NULL, executed_as_name nvarchar(128) NOT NULL);
        CREATE TABLE catalog.execution_parameter_values (execution_id bigint NOT NULL, object_type smallint NOT NULL, parameter_name sysname NOT NULL, parameter_value sql_variant NULL);
        CREATE TABLE catalog.operation_messages (operation_message_id bigint IDENTITY PRIMARY KEY, operation_id bigint NOT NULL, message_time datetimeoffset NOT NULL,
            message_type smallint NOT NULL, message nvarchar(max) NOT NULL);
        CREATE TABLE catalog.catalog_properties (property_name nvarchar(256) PRIMARY KEY, property_value sql_variant NULL);
        INSERT catalog.catalog_properties VALUES (N'MAX_PROJECT_VERSIONS', 10), (N'OPERATION_CLEANUP_ENABLED', CAST(1 AS bit)), (N'RETENTION_WINDOW', 365), (N'SERVER_LOGGING_LEVEL', 1);
        GO
        CREATE FUNCTION catalog.folder_of (@folder_name sysname) RETURNS bigint AS BEGIN RETURN (SELECT folder_id FROM catalog.folders WHERE name = @folder_name); END;
        GO
        CREATE FUNCTION catalog.project_of (@folder_name sysname, @project_name sysname) RETURNS bigint AS
        BEGIN RETURN (SELECT p.project_id FROM catalog.projects p JOIN catalog.folders f ON f.folder_id = p.folder_id WHERE f.name = @folder_name AND p.name = @project_name); END;
        GO
        CREATE FUNCTION catalog.environment_of (@folder_name sysname, @environment_name sysname) RETURNS bigint AS
        BEGIN RETURN (SELECT e.environment_id FROM catalog.environments e JOIN catalog.folders f ON f.folder_id = e.folder_id WHERE f.name = @folder_name AND e.name = @environment_name); END;
        GO
        CREATE PROCEDURE catalog.create_folder @folder_name sysname, @folder_id bigint = NULL OUTPUT AS
        BEGIN
            IF catalog.folder_of(@folder_name) IS NOT NULL THROW 50000, 'The folder already exists.', 1;
            INSERT catalog.folders (name) VALUES (@folder_name);
            SET @folder_id = SCOPE_IDENTITY();
        END;
        GO
        CREATE PROCEDURE catalog.set_folder_description @folder_name sysname, @folder_description nvarchar(1024) AS
            UPDATE catalog.folders SET description = @folder_description WHERE name = @folder_name;
        GO
        CREATE PROCEDURE catalog.delete_folder @folder_name sysname AS
        BEGIN
            DECLARE @id bigint = catalog.folder_of(@folder_name);
            IF EXISTS (SELECT 1 FROM catalog.projects WHERE folder_id = @id) OR EXISTS (SELECT 1 FROM catalog.environments WHERE folder_id = @id)
                THROW 50000, 'The folder is not empty.', 1;
            DELETE catalog.folders WHERE folder_id = @id;
        END;
        GO
        CREATE PROCEDURE catalog.delete_project @folder_name sysname, @project_name sysname AS
        BEGIN
            DECLARE @id bigint = catalog.project_of(@folder_name, @project_name);
            DELETE catalog.object_parameters WHERE project_id = @id;
            DELETE catalog.packages WHERE project_id = @id;
            DELETE catalog.environment_references WHERE project_id = @id;
            DELETE catalog.projects WHERE project_id = @id;
        END;
        GO
        CREATE PROCEDURE catalog.deploy_project @folder_name sysname, @project_name sysname, @project_stream varbinary(max), @operation_id bigint = NULL OUTPUT AS
        BEGIN
            IF SUBSTRING(@project_stream, 1, 4) <> 0x504B0304 THROW 50000, 'The project file is not valid.', 1;
            DECLARE @folder bigint = catalog.folder_of(@folder_name);
            IF @folder IS NULL THROW 50000, 'The folder does not exist.', 1;
            EXEC catalog.delete_project @folder_name, @project_name;
            INSERT catalog.projects (folder_id, name, description, deployed_by_name, last_deployed_time, stream_length)
                VALUES (@folder, @project_name, N'', SUSER_SNAME(), SYSDATETIMEOFFSET(), DATALENGTH(@project_stream));
            DECLARE @project bigint = SCOPE_IDENTITY();
            INSERT catalog.packages (project_id, name, description) VALUES (@project, N'Load.dtsx', N'Loads the day.');
            INSERT catalog.object_parameters (project_id, object_type, object_name, parameter_name, data_type, required, sensitive, design_default_value, value_type)
                VALUES (@project, 20, @project_name, N'ServerName', N'String', 1, 0, CAST(N'localhost' AS sql_variant), 'V'),
                       (@project, 20, @project_name, N'CM.Source.ConnectionString', N'String', 0, 0, CAST(N'Data Source=.' AS sql_variant), 'V'),
                       (@project, 30, N'Load.dtsx', N'BatchSize', N'Int32', 0, 0, CAST(100 AS sql_variant), 'V');
            SET @operation_id = 0;
        END;
        GO
        CREATE PROCEDURE catalog.create_environment @folder_name sysname, @environment_name sysname, @environment_description nvarchar(1024) = NULL AS
            INSERT catalog.environments (folder_id, name, description) VALUES (catalog.folder_of(@folder_name), @environment_name, @environment_description);
        GO
        CREATE PROCEDURE catalog.delete_environment @folder_name sysname, @environment_name sysname AS
        BEGIN
            DECLARE @id bigint = catalog.environment_of(@folder_name, @environment_name);
            DELETE catalog.environment_variables WHERE environment_id = @id;
            DELETE catalog.environments WHERE environment_id = @id;
        END;
        GO
        CREATE PROCEDURE catalog.create_environment_variable @folder_name sysname, @environment_name sysname, @variable_name sysname, @data_type nvarchar(128),
            @sensitive bit, @value sql_variant, @description nvarchar(1024) = NULL AS
            INSERT catalog.environment_variables (environment_id, name, type, sensitive, value, description)
                VALUES (catalog.environment_of(@folder_name, @environment_name), @variable_name, @data_type, @sensitive, @value, @description);
        GO
        CREATE PROCEDURE catalog.delete_environment_variable @folder_name sysname, @environment_name sysname, @variable_name sysname AS
            DELETE catalog.environment_variables WHERE environment_id = catalog.environment_of(@folder_name, @environment_name) AND name = @variable_name;
        GO
        CREATE PROCEDURE catalog.create_environment_reference @folder_name sysname, @project_name sysname, @environment_name sysname, @reference_type char(1),
            @environment_folder_name sysname = NULL, @reference_id bigint = NULL OUTPUT AS
        BEGIN
            IF catalog.environment_of(CASE @reference_type WHEN 'R' THEN @folder_name ELSE @environment_folder_name END, @environment_name) IS NULL
                THROW 50000, 'The environment does not exist.', 1;
            INSERT catalog.environment_references (project_id, reference_type, environment_folder_name, environment_name)
                VALUES (catalog.project_of(@folder_name, @project_name), @reference_type, @environment_folder_name, @environment_name);
            SET @reference_id = SCOPE_IDENTITY();
        END;
        GO
        CREATE PROCEDURE catalog.delete_environment_reference @reference_id bigint AS
            DELETE catalog.environment_references WHERE reference_id = @reference_id;
        GO
        CREATE PROCEDURE catalog.set_object_parameter_value @object_type smallint, @folder_name sysname, @project_name sysname, @parameter_name sysname,
            @parameter_value sql_variant, @object_name nvarchar(260) = NULL, @value_type char(1) = 'V' AS
        BEGIN
            UPDATE catalog.object_parameters
            SET default_value = CASE @value_type WHEN 'V' THEN @parameter_value END, value_type = @value_type,
                referenced_variable_name = CASE @value_type WHEN 'R' THEN CAST(@parameter_value AS nvarchar(128)) END
            WHERE project_id = catalog.project_of(@folder_name, @project_name) AND object_type = @object_type AND object_name = @object_name AND parameter_name = @parameter_name;
            IF @@ROWCOUNT = 0 THROW 50000, 'The parameter does not exist.', 1;
        END;
        GO
        CREATE PROCEDURE catalog.clear_object_parameter_value @folder_name sysname, @project_name sysname, @object_type smallint, @object_name nvarchar(260), @parameter_name sysname AS
            UPDATE catalog.object_parameters SET default_value = NULL, value_type = 'V', referenced_variable_name = NULL
            WHERE project_id = catalog.project_of(@folder_name, @project_name) AND object_type = @object_type AND object_name = @object_name AND parameter_name = @parameter_name;
        GO
        CREATE PROCEDURE catalog.create_execution @folder_name sysname, @project_name sysname, @package_name nvarchar(260), @reference_id bigint = NULL,
            @use32bitruntime bit = 0, @execution_id bigint OUTPUT AS
        BEGIN
            INSERT catalog.executions (folder_name, project_name, package_name, reference_id, use32bitruntime, status, executed_as_name)
                VALUES (@folder_name, @project_name, @package_name, @reference_id, @use32bitruntime, 1, SUSER_SNAME());
            SET @execution_id = SCOPE_IDENTITY();
        END;
        GO
        CREATE PROCEDURE catalog.set_execution_parameter_value @execution_id bigint, @object_type smallint, @parameter_name nvarchar(128), @parameter_value sql_variant AS
            INSERT catalog.execution_parameter_values VALUES (@execution_id, @object_type, @parameter_name, @parameter_value);
        GO
        CREATE PROCEDURE catalog.start_execution @execution_id bigint AS
        BEGIN
            UPDATE catalog.executions SET status = 2, start_time = SYSDATETIMEOFFSET() WHERE execution_id = @execution_id;
            INSERT catalog.operation_messages (operation_id, message_time, message_type, message) VALUES (@execution_id, SYSDATETIMEOFFSET(), 70, N'Load.dtsx: package started.');
            IF EXISTS (SELECT 1 FROM catalog.execution_parameter_values WHERE execution_id = @execution_id AND parameter_name = N'SYNCHRONIZED' AND CAST(parameter_value AS int) = 1)
            BEGIN
                UPDATE catalog.executions SET status = 7, end_time = SYSDATETIMEOFFSET() WHERE execution_id = @execution_id;
                INSERT catalog.operation_messages (operation_id, message_time, message_type, message) VALUES (@execution_id, SYSDATETIMEOFFSET(), 70, N'Load.dtsx: package finished.');
            END;
        END;
        GO
        CREATE PROCEDURE catalog.stop_operation @operation_id bigint, @server_name nvarchar(128) = NULL AS
        BEGIN
            IF NOT EXISTS (SELECT 1 FROM catalog.executions WHERE execution_id = @operation_id AND status IN (1, 2, 5, 8)) THROW 50000, 'The operation is not running.', 1;
            UPDATE catalog.executions SET status = 3, end_time = SYSDATETIMEOFFSET() WHERE execution_id = @operation_id;
            INSERT catalog.operation_messages (operation_id, message_time, message_type, message) VALUES (@operation_id, SYSDATETIMEOFFSET(), 110, N'Load.dtsx: stopped by the user.');
        END;
        GO
        CREATE PROCEDURE catalog.configure_catalog @property_name nvarchar(255), @property_value nvarchar(255) AS
        BEGIN
            UPDATE catalog.catalog_properties SET property_value = @property_value WHERE property_name = @property_name;
            IF @@ROWCOUNT = 0 THROW 50000, 'The property is not valid.', 1;
        END;
        """;
}
