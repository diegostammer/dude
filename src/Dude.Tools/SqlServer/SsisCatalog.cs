using System.Globalization;

namespace Dude.Tools.SqlServer;

/// <summary>A folder of the Integration Services catalog.</summary>
public sealed record SsisFolder(long Id, string Name, string Description);

/// <summary>A project deployed to a folder of the catalog.</summary>
public sealed record SsisProject(long Id, string Folder, string Name, string Description, string DeployedBy, DateTime? Deployed);

/// <summary>A package of a deployed project.</summary>
public sealed record SsisCatalogPackage(long Id, string Folder, string Project, string Name, string Description);

/// <summary>An environment of a folder: variables projects reference.</summary>
public sealed record SsisEnvironment(long Id, string Folder, string Name, string Description)
{
    public override string ToString() => $"{Folder}\\{Name}";
}

/// <summary>A variable of an environment (a sensitive one's value is not shown).</summary>
public sealed record SsisVariable(long Id, string Name, string Type, bool Sensitive, string? Value, string Description);

/// <summary>A project's reference to an environment: relative (R, the project's folder) or absolute (A, another folder).</summary>
public sealed record SsisReference(long Id, string Type, string EnvironmentFolder, string Environment)
{
    public override string ToString() => EnvironmentFolder.Length == 0 ? $".\\{Environment}" : $"{EnvironmentFolder}\\{Environment}";
}

/// <summary>
/// A parameter of a project (object type 20) or a package (30): its design default, the value set on the server
/// (V, a literal) or the environment variable it reads (R).
/// </summary>
public sealed record SsisParameter(long Id, int ObjectType, string ObjectName, string Name, string DataType, bool Required, bool Sensitive,
    string? DesignDefault, string? Default, string ValueType, string? Variable)
{
    /// <summary>What the parameter's value is: the variable it reads, the value set, or the design default.</summary>
    public string Value => ValueType == "R" ? "@" + Variable : Default ?? DesignDefault ?? string.Empty;
}

/// <summary>A run of a package (catalog.executions).</summary>
public sealed record SsisExecution(long Id, string Folder, string Project, string Package, int Status, DateTimeOffset? Start, DateTimeOffset? End, string ExecutedAs)
{
    /// <summary>Created, running, pending or stopping: it can be stopped.</summary>
    public bool IsActive => Status is 1 or 2 or 5 or 8;
}

/// <summary>
/// The SSIS catalog (SSISDB) through its public T-SQL API, the catalog.* views and stored procedures: folders,
/// projects deployed from .ispac files, packages, environments and their variables, references, parameter values,
/// executions started and stopped, and the operations' messages.
/// </summary>
public static class SsisCatalog
{
    /// <summary>The catalog's object types: a project's parameter, a package's, and an execution's system parameter.</summary>
    public const int ProjectObject = 20;

    public const int PackageObject = 30;

    public const int SystemObject = 50;

    /// <summary>One row: 1 when the server has the SSIS catalog.</summary>
    public const string PresentQuery = "SELECT CASE WHEN DB_ID(N'SSISDB') IS NOT NULL AND OBJECT_ID(N'SSISDB.catalog.folders') IS NOT NULL THEN 1 ELSE 0 END";

    public const string FoldersQuery = "SELECT folder_id, name, ISNULL(CAST(description AS nvarchar(1024)), N'') FROM SSISDB.catalog.folders ORDER BY name";

    public const string ProjectsQuery = """
        SELECT p.project_id, f.name, p.name, ISNULL(CAST(p.description AS nvarchar(1024)), N''), ISNULL(p.deployed_by_name, N''), CAST(p.last_deployed_time AS datetime2)
        FROM SSISDB.catalog.projects p JOIN SSISDB.catalog.folders f ON f.folder_id = p.folder_id ORDER BY f.name, p.name
        """;

    public const string PackagesQuery = """
        SELECT k.package_id, f.name, p.name, k.name, ISNULL(CAST(k.description AS nvarchar(1024)), N'')
        FROM SSISDB.catalog.packages k JOIN SSISDB.catalog.projects p ON p.project_id = k.project_id JOIN SSISDB.catalog.folders f ON f.folder_id = p.folder_id
        ORDER BY f.name, p.name, k.name
        """;

    public const string EnvironmentsQuery = """
        SELECT e.environment_id, f.name, e.name, ISNULL(CAST(e.description AS nvarchar(1024)), N'')
        FROM SSISDB.catalog.environments e JOIN SSISDB.catalog.folders f ON f.folder_id = e.folder_id ORDER BY f.name, e.name
        """;

    public const string ExecutionsQuery = """
        SELECT TOP (200) execution_id, ISNULL(folder_name, N''), ISNULL(project_name, N''), ISNULL(package_name, N''), status, start_time, end_time, ISNULL(executed_as_name, N'')
        FROM SSISDB.catalog.executions ORDER BY execution_id DESC
        """;

    public const string PropertiesQuery = "SELECT property_name, CAST(property_value AS nvarchar(256)) FROM SSISDB.catalog.catalog_properties ORDER BY property_name";

    /// <summary>The SSIS data types of environment variables and parameters, with the SQL Server type a value is cast to.</summary>
    public static IReadOnlyDictionary<string, string> Types { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Boolean"] = "bit",
        ["Byte"] = "tinyint",
        ["DateTime"] = "datetime2",
        ["Decimal"] = "decimal(38, 18)",
        ["Double"] = "float",
        ["Int16"] = "smallint",
        ["Int32"] = "int",
        ["Int64"] = "bigint",
        ["SByte"] = "smallint",
        ["Single"] = "real",
        ["String"] = "nvarchar(4000)",
        ["UInt32"] = "bigint",
        ["UInt64"] = "decimal(20, 0)",
    };

    /// <summary>The logging levels of an execution (LOGGING_LEVEL): None, Basic, Performance, Verbose.</summary>
    public static IReadOnlyList<int> LoggingLevels { get; } = [0, 1, 2, 3];

    public static string VariablesQuery(long environment) =>
        $"SELECT variable_id, name, type, sensitive, CASE WHEN sensitive = 1 THEN NULL ELSE CAST(value AS nvarchar(4000)) END, ISNULL(CAST(description AS nvarchar(1024)), N'') FROM SSISDB.catalog.environment_variables WHERE environment_id = {environment} ORDER BY name";

    public static string ReferencesQuery(long project) =>
        $"SELECT reference_id, reference_type, ISNULL(environment_folder_name, N''), environment_name FROM SSISDB.catalog.environment_references WHERE project_id = {project} ORDER BY environment_name";

    /// <summary>A project's own parameters, or a package's.</summary>
    public static string ParametersQuery(long project, string? package) =>
        "SELECT parameter_id, object_type, object_name, parameter_name, data_type, required, sensitive, CAST(design_default_value AS nvarchar(4000)), "
        + "CAST(default_value AS nvarchar(4000)), value_type, referenced_variable_name FROM SSISDB.catalog.object_parameters "
        + $"WHERE project_id = {project} AND "
        + (package is null ? $"object_type = {ProjectObject}" : $"object_type = {PackageObject} AND object_name = {TSql.Literal(package)}")
        + " AND parameter_name NOT LIKE N'CM.%' ORDER BY parameter_name";

    public static string MessagesQuery(long operation) =>
        $"SELECT message_time AS [time], message_type AS [type], message FROM SSISDB.catalog.operation_messages WHERE operation_id = {operation} ORDER BY operation_message_id";

    public static SsisFolder Folder(object?[] row) => new(Long(row[0]), Text(row[1]), Text(row[2]));

    public static SsisProject Project(object?[] row) => new(Long(row[0]), Text(row[1]), Text(row[2]), Text(row[3]), Text(row[4]), row[5] as DateTime?);

    public static SsisCatalogPackage Package(object?[] row) => new(Long(row[0]), Text(row[1]), Text(row[2]), Text(row[3]), Text(row[4]));

    public static SsisEnvironment Environment(object?[] row) => new(Long(row[0]), Text(row[1]), Text(row[2]), Text(row[3]));

    public static SsisVariable Variable(object?[] row) => new(Long(row[0]), Text(row[1]), Text(row[2]), Convert.ToBoolean(row[3], CultureInfo.InvariantCulture), TSql.Text(row[4]), Text(row[5]));

    public static SsisReference Reference(object?[] row) => new(Long(row[0]), Text(row[1]), Text(row[2]), Text(row[3]));

    public static SsisParameter Parameter(object?[] row) => new(Long(row[0]), Convert.ToInt32(row[1], CultureInfo.InvariantCulture), Text(row[2]), Text(row[3]), Text(row[4]),
        Convert.ToBoolean(row[5], CultureInfo.InvariantCulture), Convert.ToBoolean(row[6], CultureInfo.InvariantCulture), TSql.Text(row[7]), TSql.Text(row[8]), Text(row[9]), TSql.Text(row[10]));

    public static SsisExecution Execution(object?[] row) => new(Long(row[0]), Text(row[1]), Text(row[2]), Text(row[3]), Convert.ToInt32(row[4], CultureInfo.InvariantCulture),
        Moment(row[5]), Moment(row[6]), Text(row[7]));

    public static string CreateFolder(string name) => $"EXEC SSISDB.catalog.create_folder @folder_name = {TSql.Literal(name)};";

    public static string FolderDescription(string name, string description) =>
        $"EXEC SSISDB.catalog.set_folder_description @folder_name = {TSql.Literal(name)}, @folder_description = {TSql.Literal(description)};";

    public static string DeleteFolder(string name) => $"EXEC SSISDB.catalog.delete_folder @folder_name = {TSql.Literal(name)};";

    public static string DeleteProject(string folder, string project) =>
        $"EXEC SSISDB.catalog.delete_project @folder_name = {TSql.Literal(folder)}, @project_name = {TSql.Literal(project)};";

    /// <summary>Deploys a project from the bytes of its .ispac file; <paramref name="stream"/> is what stands for them (the bytes as hex, or a short description to show).</summary>
    public static string Deploy(string folder, string project, string stream) =>
        $"DECLARE @operation_id bigint;\nEXEC SSISDB.catalog.deploy_project @folder_name = {TSql.Literal(folder)}, @project_name = {TSql.Literal(project)}, @project_stream = {stream}, @operation_id = @operation_id OUTPUT;";

    /// <summary>The bytes of an .ispac file as a varbinary literal.</summary>
    public static string Hex(byte[] bytes) => "0x" + Convert.ToHexString(bytes);

    public static string CreateEnvironment(string folder, string name, string description) =>
        $"EXEC SSISDB.catalog.create_environment @folder_name = {TSql.Literal(folder)}, @environment_name = {TSql.Literal(name)}, @environment_description = {TSql.Literal(description)};";

    public static string DeleteEnvironment(string folder, string name) =>
        $"EXEC SSISDB.catalog.delete_environment @folder_name = {TSql.Literal(folder)}, @environment_name = {TSql.Literal(name)};";

    /// <summary>
    /// A value as the catalog takes it: sql_variant of the SQL Server type of the SSIS type (declared in a variable first,
    /// as EXEC takes no expressions).
    /// </summary>
    public static string Value(string type, string value) => $"CAST({TSql.Literal(value)} AS {(Types.TryGetValue(type, out var sql) ? sql : "nvarchar(4000)")})";

    public static string CreateVariable(string folder, string environment, SsisVariable variable, string value)
    {
        ArgumentNullException.ThrowIfNull(variable);
        return $"DECLARE @value sql_variant = {Value(variable.Type, value)};\nEXEC SSISDB.catalog.create_environment_variable @folder_name = {TSql.Literal(folder)}, @environment_name = {TSql.Literal(environment)}, "
            + $"@variable_name = {TSql.Literal(variable.Name)}, @data_type = {TSql.Literal(variable.Type)}, @sensitive = {(variable.Sensitive ? 1 : 0)}, "
            + $"@value = @value, @description = {TSql.Literal(variable.Description)};";
    }

    public static string DeleteVariable(string folder, string environment, string variable) =>
        $"EXEC SSISDB.catalog.delete_environment_variable @folder_name = {TSql.Literal(folder)}, @environment_name = {TSql.Literal(environment)}, @variable_name = {TSql.Literal(variable)};";

    /// <summary>References an environment: relative when it is in the project's folder, absolute otherwise.</summary>
    public static string CreateReference(string folder, string project, SsisEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var where = environment.Folder == folder ? "@reference_type = 'R'" : $"@reference_type = 'A', @environment_folder_name = {TSql.Literal(environment.Folder)}";
        return $"DECLARE @reference_id bigint;\nEXEC SSISDB.catalog.create_environment_reference @folder_name = {TSql.Literal(folder)}, @project_name = {TSql.Literal(project)}, "
            + $"@environment_name = {TSql.Literal(environment.Name)}, {where}, @reference_id = @reference_id OUTPUT;";
    }

    public static string DeleteReference(long reference) => $"EXEC SSISDB.catalog.delete_environment_reference @reference_id = {reference};";

    /// <summary>Sets a parameter to a value (V) or to the environment variable it reads (R, <paramref name="variable"/>).</summary>
    public static string SetParameter(string folder, string project, SsisParameter parameter, string? value, string? variable)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        var declared = variable is not null ? TSql.Literal(variable) : Value(parameter.DataType, value ?? string.Empty);
        return $"DECLARE @value sql_variant = {declared};\nEXEC SSISDB.catalog.set_object_parameter_value @object_type = {parameter.ObjectType}, @folder_name = {TSql.Literal(folder)}, @project_name = {TSql.Literal(project)}, "
            + $"@parameter_name = {TSql.Literal(parameter.Name)}, @parameter_value = @value, @object_name = {TSql.Literal(parameter.ObjectName)}, @value_type = '{(variable is null ? 'V' : 'R')}';";
    }

    public static string ClearParameter(string folder, string project, SsisParameter parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        return $"EXEC SSISDB.catalog.clear_object_parameter_value @folder_name = {TSql.Literal(folder)}, @project_name = {TSql.Literal(project)}, "
            + $"@object_type = {parameter.ObjectType}, @object_name = {TSql.Literal(parameter.ObjectName)}, @parameter_name = {TSql.Literal(parameter.Name)};";
    }

    /// <summary>Creates an execution of a package, sets its logging level (and waits for it when <paramref name="synchronized"/>), starts it, and returns its id.</summary>
    public static string Execute(SsisCatalogPackage package, long? reference, bool use32Bit, int loggingLevel, bool synchronized)
    {
        ArgumentNullException.ThrowIfNull(package);
        var text = "DECLARE @execution_id bigint;\n"
            + $"EXEC SSISDB.catalog.create_execution @folder_name = {TSql.Literal(package.Folder)}, @project_name = {TSql.Literal(package.Project)}, @package_name = {TSql.Literal(package.Name)}, "
            + $"@use32bitruntime = {(use32Bit ? 1 : 0)}, @reference_id = {(reference is { } id ? id.ToString(CultureInfo.InvariantCulture) : "NULL")}, @execution_id = @execution_id OUTPUT;\n"
            + $"EXEC SSISDB.catalog.set_execution_parameter_value @execution_id, @object_type = {SystemObject}, @parameter_name = N'LOGGING_LEVEL', @parameter_value = {loggingLevel};\n";
        if (synchronized)
        {
            text += $"EXEC SSISDB.catalog.set_execution_parameter_value @execution_id, @object_type = {SystemObject}, @parameter_name = N'SYNCHRONIZED', @parameter_value = 1;\n";
        }

        return text + "EXEC SSISDB.catalog.start_execution @execution_id;\nSELECT @execution_id;";
    }

    public static string Stop(long operation) => $"EXEC SSISDB.catalog.stop_operation @operation_id = {operation};";

    public static string Configure(string property, string value) =>
        $"EXEC SSISDB.catalog.configure_catalog @property_name = {TSql.Literal(property)}, @property_value = {TSql.Literal(value)};";

    private static long Long(object? value) => Convert.ToInt64(value, CultureInfo.InvariantCulture);

    private static string Text(object? value) => TSql.Text(value) ?? string.Empty;

    private static DateTimeOffset? Moment(object? value) => value switch
    {
        DateTimeOffset moment => moment,
        DateTime time => new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)),
        _ => null,
    };
}
