using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>Integration Services and Analysis Services job steps and WMI alerts as the Agent's T-SQL writes and reads them.</summary>
public sealed class SsisStepTests
{
    [Fact]
    [Feature("AUTO-0054")]
    public void Package_commands_are_built_and_read_back()
    {
        var catalog = new SsisPackage
        {
            Source = SsisPackageSource.Catalog,
            Server = "etl",
            Path = @"\SSISDB\f\p\a.dtsx",
            Environment = 2,
            Parameters = [KeyValuePair.Create("$Project::x", "1")],
            X86 = true,
        };
        var command = SsisStep.Command(catalog);
        command.ShouldBe("""/ISSERVER "\"\SSISDB\f\p\a.dtsx\"" /SERVER "\"etl\"" /X86 /ENVREFERENCE 2 /Par "\"$Project::x\"";"\"1\"" /CALLERINFO SQLAGENT /REPORTING E""");
        var parsed = SsisStep.Parse(command);
        parsed.Parameters.ShouldBe(catalog.Parameters);
        (parsed with { Parameters = catalog.Parameters }).ShouldBe(catalog);
        var file = new SsisPackage { Source = SsisPackageSource.FileSystem, Path = "/p.dtsx" };
        (SsisStep.Parse(SsisStep.Command(file)) with { Parameters = file.Parameters }).ShouldBe(file);
        var msdb = new SsisPackage { Source = SsisPackageSource.SqlServer, Server = "s", Path = @"\p" };
        (SsisStep.Parse(SsisStep.Command(msdb)) with { Parameters = msdb.Parameters }).ShouldBe(msdb);
        var unknown = SsisStep.Parse("dtexec /DECRYPT x");
        (unknown.Source, unknown.Path, unknown.Server, unknown.Environment, unknown.X86).ShouldBe((SsisPackageSource.Catalog, string.Empty, string.Empty, (int?)null, false));
        SsisStep.ParameterLines("a=1\n=2\nnone\n b = c=d ").ShouldBe([KeyValuePair.Create("a", "1"), KeyValuePair.Create("b", "c=d")]);
        SsisStep.IsAnalysis("ANALYSISQUERY").ShouldBeTrue();
        SsisStep.IsAnalysis("TSQL").ShouldBeFalse();
    }

    [Fact]
    [Feature("AUTO-0054")]
    public void A_step_writes_its_package_and_analysis_server()
    {
        var step = new JobStep { Name = "s" };
        (step.IsTsql, step.IsSsis, step.IsAnalysis).ShouldBe((true, false, false));
        step.PackagePath = "ignored while the step is T-SQL";
        step.Command.ShouldBe(string.Empty);
        var changed = new List<string?>();
        step.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        step.Subsystem = "SSIS";
        changed.ShouldContain(nameof(JobStep.IsSsis));
        step.Command.ShouldStartWith("/ISSERVER");
        step.PackageSource = SsisPackageSource.Catalog;
        step.PackageSource = SsisPackageSource.FileSystem;
        step.IsCatalogPackage.ShouldBeFalse();
        step.Server = "x";
        step.EnvironmentReference = "not a number";
        step.PackageParameters = "a=b";
        step.Use32Bit = true;
        step.Command.ShouldBe("""/FILE "\"ignored while the step is T-SQL\"" /X86 /CHECKPOINTING OFF /REPORTING E""");
        step.PackageSource = SsisPackageSource.Catalog;
        step.Command.ShouldBe("""/ISSERVER "\"ignored while the step is T-SQL\"" /SERVER "\"x\"" /X86 /Par "\"a\"";"\"b\"" /CALLERINFO SQLAGENT /REPORTING E""");
        SqlAgent.AddStep(step, 1).ShouldNotContain("@server");
        step.EnvironmentReference = "4";
        step.Command.ShouldContain(" /ENVREFERENCE 4 ");
        var withEnvironment = new JobStep();
        withEnvironment.Load("SSIS", step.Command, null);
        withEnvironment.EnvironmentReference.ShouldBe("4");
        step.Server = null;
        step.Command.ShouldContain("""/SERVER "\"\"" """);

        var loaded = new JobStep();
        loaded.Load("SSIS", """/SQL "\"\p\"" /SERVER "\"m\"" /REPORTING E""", null);
        (loaded.PackageSource, loaded.Server, loaded.PackagePath, loaded.EnvironmentReference, loaded.PackageParameters, loaded.Use32Bit)
            .ShouldBe((SsisPackageSource.SqlServer, "m", @"\p", string.Empty, string.Empty, false));
        loaded.Command.ShouldBe("""/SQL "\"\p\"" /SERVER "\"m\"" /REPORTING E""");
        var olap = new JobStep { Name = "o", Database = "cube" };
        olap.Load("ANALYSISQUERY", "SELECT 1", "olap");
        SqlAgent.AddStep(olap, 2).ShouldContain("@database_name=N'cube', @server=N'olap'");
        olap.Server = null;
        SqlAgent.AddStep(olap, 2).ShouldContain("@server=N''");
        var cmd = new JobStep { Name = "c", Database = "master" };
        cmd.Load("CmdExec", "dir", null);
        SqlAgent.AddStep(cmd, 3).ShouldNotContain("@database_name");
    }

    [Fact]
    [Feature("AUTO-0069")]
    public void Wmi_alerts_are_written_and_read_back()
    {
        var alert = new AgentAlert { Name = "w", Kind = AlertKind.Wmi, WmiQuery = "SELECT * FROM DEADLOCK_GRAPH" };
        alert.IsWmi.ShouldBeTrue();
        alert.WmiNamespace.ShouldBe(AgentAlert.DefaultWmiNamespace);
        SqlAgent.SaveAlert(alert).ShouldContain(@"@wmi_namespace=N'\\.\root\Microsoft\SqlServer\ServerEvents\MSSQLSERVER', @wmi_query=N'SELECT * FROM DEADLOCK_GRAPH';");
        alert.Kind = AlertKind.Wmi;
        alert.Kind = AlertKind.Event;
        alert.IsWmi.ShouldBeFalse();
        var read = SqlAgent.Alert(["w", 1, 0, 0, null, null, null, @"\\.\root\x", "SELECT * FROM Y", null, null, 0, null], [], []);
        (read.Kind, read.WmiNamespace, read.WmiQuery).ShouldBe((AlertKind.Wmi, @"\\.\root\x", "SELECT * FROM Y"));
        SqlAgent.Alert(["v", 1, 0, 0, null, null, null, null, "SELECT * FROM Z", null, null, 0, null], [], []).WmiNamespace.ShouldBe(string.Empty);
    }
}
