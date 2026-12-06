using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>
/// The Integration Services catalog's statements and rows: the catalog.* procedures with their parameters as SSISDB
/// takes them (values declared as sql_variant first, references relative or absolute, executions with their system
/// parameters), and the rows of its views read back.
/// </summary>
public sealed class SsisCatalogTests
{
    private static readonly SsisParameter ProjectParameter = new(1, SsisCatalog.ProjectObject, "Sales", "Server'Name", "String", true, false, "localhost", null, "V", null);

    [Fact]
    [Feature("ADMN-0140")]
    public void Folders_projects_and_environments_are_made_and_deleted()
    {
        SsisCatalog.CreateFolder("Fin'ance").ShouldBe("EXEC SSISDB.catalog.create_folder @folder_name = N'Fin''ance';");
        SsisCatalog.FolderDescription("F", "Month-end").ShouldBe("EXEC SSISDB.catalog.set_folder_description @folder_name = N'F', @folder_description = N'Month-end';");
        SsisCatalog.DeleteFolder("F").ShouldBe("EXEC SSISDB.catalog.delete_folder @folder_name = N'F';");
        SsisCatalog.DeleteProject("F", "P").ShouldBe("EXEC SSISDB.catalog.delete_project @folder_name = N'F', @project_name = N'P';");
        SsisCatalog.Deploy("F", "P", SsisCatalog.Hex([0x50, 0x4B, 0x03, 0x04])).ShouldBe(
            "DECLARE @operation_id bigint;\nEXEC SSISDB.catalog.deploy_project @folder_name = N'F', @project_name = N'P', @project_stream = 0x504B0304, @operation_id = @operation_id OUTPUT;");
        SsisCatalog.CreateEnvironment("F", "Prod", "d").ShouldBe("EXEC SSISDB.catalog.create_environment @folder_name = N'F', @environment_name = N'Prod', @environment_description = N'd';");
        SsisCatalog.DeleteEnvironment("F", "Prod").ShouldBe("EXEC SSISDB.catalog.delete_environment @folder_name = N'F', @environment_name = N'Prod';");
        SsisCatalog.Configure("RETENTION_WINDOW", "30").ShouldBe("EXEC SSISDB.catalog.configure_catalog @property_name = N'RETENTION_WINDOW', @property_value = N'30';");
        SsisCatalog.Stop(7).ShouldBe("EXEC SSISDB.catalog.stop_operation @operation_id = 7;");
    }

    [Fact]
    [Feature("ADMN-0140")]
    public void Variables_and_parameter_values_are_typed_as_the_catalog_declares_them()
    {
        SsisCatalog.Value("Int32", "3").ShouldBe("CAST(N'3' AS int)");
        SsisCatalog.Value("Object", "x").ShouldBe("CAST(N'x' AS nvarchar(4000))"); // a type without a SQL Server equivalent: text
        SsisCatalog.Types.Count.ShouldBe(13);
        SsisCatalog.LoggingLevels.ShouldBe([0, 1, 2, 3]);
        SsisCatalog.CreateVariable("F", "Prod", new SsisVariable(0, "Retries", "Int32", true, null, "How often"), "3").ShouldBe(
            "DECLARE @value sql_variant = CAST(N'3' AS int);\nEXEC SSISDB.catalog.create_environment_variable @folder_name = N'F', @environment_name = N'Prod', "
            + "@variable_name = N'Retries', @data_type = N'Int32', @sensitive = 1, @value = @value, @description = N'How often';");
        SsisCatalog.CreateVariable("F", "Prod", new SsisVariable(0, "Retries", "Int32", false, null, "How often"), "3").ShouldContain("@sensitive = 0,");
        SsisCatalog.DeleteVariable("F", "Prod", "Retries").ShouldBe("EXEC SSISDB.catalog.delete_environment_variable @folder_name = N'F', @environment_name = N'Prod', @variable_name = N'Retries';");
        SsisCatalog.SetParameter("F", "Sales", ProjectParameter, "sql01", null).ShouldBe(
            "DECLARE @value sql_variant = CAST(N'sql01' AS nvarchar(4000));\nEXEC SSISDB.catalog.set_object_parameter_value @object_type = 20, @folder_name = N'F', @project_name = N'Sales', "
            + "@parameter_name = N'Server''Name', @parameter_value = @value, @object_name = N'Sales', @value_type = 'V';");
        SsisCatalog.SetParameter("F", "Sales", ProjectParameter, null, null).ShouldStartWith("DECLARE @value sql_variant = CAST(N'' AS nvarchar(4000));");
        SsisCatalog.SetParameter("F", "Sales", ProjectParameter with { ObjectType = SsisCatalog.PackageObject, ObjectName = "Load.dtsx" }, null, "Server").ShouldBe(
            "DECLARE @value sql_variant = N'Server';\nEXEC SSISDB.catalog.set_object_parameter_value @object_type = 30, @folder_name = N'F', @project_name = N'Sales', "
            + "@parameter_name = N'Server''Name', @parameter_value = @value, @object_name = N'Load.dtsx', @value_type = 'R';");
        SsisCatalog.ClearParameter("F", "Sales", ProjectParameter).ShouldBe(
            "EXEC SSISDB.catalog.clear_object_parameter_value @folder_name = N'F', @project_name = N'Sales', @object_type = 20, @object_name = N'Sales', @parameter_name = N'Server''Name';");
        Should.Throw<ArgumentNullException>(() => SsisCatalog.CreateVariable("F", "E", null!, "x"));
        Should.Throw<ArgumentNullException>(() => SsisCatalog.SetParameter("F", "P", null!, "x", null));
        Should.Throw<ArgumentNullException>(() => SsisCatalog.ClearParameter("F", "P", null!));
    }

    [Fact]
    [Feature("ADMN-0140")]
    public void References_are_relative_in_the_projects_folder_and_absolute_elsewhere()
    {
        SsisCatalog.CreateReference("F", "Sales", new SsisEnvironment(1, "F", "Prod", string.Empty)).ShouldBe(
            "DECLARE @reference_id bigint;\nEXEC SSISDB.catalog.create_environment_reference @folder_name = N'F', @project_name = N'Sales', @environment_name = N'Prod', @reference_type = 'R', @reference_id = @reference_id OUTPUT;");
        SsisCatalog.CreateReference("F", "Sales", new SsisEnvironment(2, "Shared", "Common", string.Empty)).ShouldContain(
            "@environment_name = N'Common', @reference_type = 'A', @environment_folder_name = N'Shared', @reference_id");
        SsisCatalog.DeleteReference(4).ShouldBe("EXEC SSISDB.catalog.delete_environment_reference @reference_id = 4;");
        Should.Throw<ArgumentNullException>(() => SsisCatalog.CreateReference("F", "P", null!));
        new SsisReference(1, "R", string.Empty, "Prod").ToString().ShouldBe(@".\Prod");
        new SsisReference(2, "A", "Shared", "Common").ToString().ShouldBe(@"Shared\Common");
        new SsisEnvironment(1, "F", "Prod", string.Empty).ToString().ShouldBe(@"F\Prod");
    }

    [Fact]
    [Feature("ADMN-0140")]
    public void A_package_runs_with_an_environment_bitness_logging_level_and_optionally_waits()
    {
        var package = new SsisCatalogPackage(3, "F", "Sales", "Load.dtsx", string.Empty);
        SsisCatalog.Execute(package, 4, use32Bit: true, loggingLevel: 3, synchronized: true).ShouldBe(
            "DECLARE @execution_id bigint;\n"
            + "EXEC SSISDB.catalog.create_execution @folder_name = N'F', @project_name = N'Sales', @package_name = N'Load.dtsx', @use32bitruntime = 1, @reference_id = 4, @execution_id = @execution_id OUTPUT;\n"
            + "EXEC SSISDB.catalog.set_execution_parameter_value @execution_id, @object_type = 50, @parameter_name = N'LOGGING_LEVEL', @parameter_value = 3;\n"
            + "EXEC SSISDB.catalog.set_execution_parameter_value @execution_id, @object_type = 50, @parameter_name = N'SYNCHRONIZED', @parameter_value = 1;\n"
            + "EXEC SSISDB.catalog.start_execution @execution_id;\nSELECT @execution_id;");
        var plain = SsisCatalog.Execute(package, null, use32Bit: false, loggingLevel: 1, synchronized: false);
        plain.ShouldContain("@use32bitruntime = 0, @reference_id = NULL");
        plain.ShouldNotContain("SYNCHRONIZED");
        Should.Throw<ArgumentNullException>(() => SsisCatalog.Execute(null!, null, false, 1, false));
    }

    [Fact]
    [Feature("ADMN-0140")]
    public void The_catalogs_rows_are_read_back()
    {
        var when = new DateTime(2026, 12, 6, 10, 0, 0);
        SsisCatalog.Folder([1L, "F", null]).ShouldBe(new SsisFolder(1, "F", string.Empty));
        SsisCatalog.Project([2L, "F", "P", "", "sa", when]).ShouldBe(new SsisProject(2, "F", "P", string.Empty, "sa", when));
        SsisCatalog.Project([2L, "F", "P", "", "", null]).Deployed.ShouldBeNull();
        SsisCatalog.Package([3L, "F", "P", "Load.dtsx", "d"]).Name.ShouldBe("Load.dtsx");
        SsisCatalog.Environment([4L, "F", "Prod", ""]).Name.ShouldBe("Prod");
        SsisCatalog.Variable([5L, "Password", "String", true, null, ""]).ShouldBe(new SsisVariable(5, "Password", "String", true, null, string.Empty));
        SsisCatalog.Reference([6L, "A", "Shared", "Common"]).ToString().ShouldBe(@"Shared\Common");
        var parameter = SsisCatalog.Parameter([7L, (short)20, "P", "ServerName", "String", true, false, "localhost", null, "V", null]);
        parameter.Value.ShouldBe("localhost");
        (parameter with { Default = "sql01" }).Value.ShouldBe("sql01");
        (parameter with { DesignDefault = null }).Value.ShouldBeEmpty();
        (parameter with { ValueType = "R", Variable = "Server" }).Value.ShouldBe("@Server");
        var started = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.FromHours(-3));
        var running = SsisCatalog.Execution([8L, "F", "P", "Load.dtsx", 2, started, null, "sa"]);
        running.Start.ShouldBe(started);
        running.End.ShouldBeNull();
        running.IsActive.ShouldBeTrue();
        var ended = SsisCatalog.Execution([9L, "F", "P", "Load.dtsx", 7, when, when, "sa"]);
        ended.End.ShouldBe(new DateTimeOffset(when, TimeSpan.Zero));
        ended.IsActive.ShouldBeFalse();
        Enumerable.Range(1, 9).Where(s => (running with { Status = s }).IsActive).ShouldBe([1, 2, 5, 8]);
    }

    [Fact]
    [Feature("ADMN-0140")]
    public void The_queries_read_the_catalogs_views()
    {
        SsisCatalog.PresentQuery.ShouldContain("DB_ID(N'SSISDB')");
        SsisCatalog.VariablesQuery(4).ShouldContain("WHERE environment_id = 4");
        SsisCatalog.ReferencesQuery(2).ShouldContain("WHERE project_id = 2");
        SsisCatalog.ParametersQuery(2, null).ShouldContain("WHERE project_id = 2 AND object_type = 20 AND parameter_name NOT LIKE N'CM.%'");
        SsisCatalog.ParametersQuery(2, "Lo'ad.dtsx").ShouldContain("object_type = 30 AND object_name = N'Lo''ad.dtsx'");
        SsisCatalog.MessagesQuery(9).ShouldContain("WHERE operation_id = 9");
    }
}
