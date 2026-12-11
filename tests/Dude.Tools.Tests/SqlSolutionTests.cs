using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>The SQL projects of Visual Studio solutions (.sln text and .slnx XML), opened from the command line.</summary>
public sealed class SqlSolutionTests
{
    [Fact]
    [Feature("CONN-0305")]
    public void A_solution_lists_its_existing_sql_projects_relative_to_its_folder()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder["Shop"]);
        File.WriteAllText(folder[Path.Combine("Shop", "Shop.sqlproj")], "<Project />");
        File.WriteAllText(folder["Root.sqlproj"], "<Project />");
        var sln = folder["All.sln"];
        File.WriteAllText(sln, """
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{00D1A9C2-B5F0-4AF3-8072-F6C62B433612}") = "Shop", "Shop\Shop.sqlproj", "{9A3C1E2B-4C5D-4E6F-8A9B-0C1D2E3F4A5B}"
            EndProject
            Project("{00D1A9C2-B5F0-4AF3-8072-F6C62B433612}") = "Again", "Shop\Shop.sqlproj", "{8A3C1E2B-4C5D-4E6F-8A9B-0C1D2E3F4A5B}"
            EndProject
            Project("{00D1A9C2-B5F0-4AF3-8072-F6C62B433612}") = "Gone", "Gone\Gone.sqlproj", "{7A3C1E2B-4C5D-4E6F-8A9B-0C1D2E3F4A5B}"
            EndProject
            Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "App", "App\App.csproj", "{1B2C3D4E-5F60-4718-92A3-B4C5D6E7F809}"
            EndProject
            Project("{00D1A9C2-B5F0-4AF3-8072-F6C62B433612}") = "Root", "Root.sqlproj", "{6A3C1E2B-4C5D-4E6F-8A9B-0C1D2E3F4A5B}"
            EndProject
            """);
        SqlSolution.Handles(sln).ShouldBeTrue();
        SqlSolution.Projects(sln).ShouldBe([folder[Path.Combine("Shop", "Shop.sqlproj")], folder["Root.sqlproj"]]);

        var slnx = folder["All.SLNX"];
        File.WriteAllText(slnx, """<Solution><Folder Name="/db/"><Project Path="Shop/Shop.sqlproj" /></Folder><Project Path="App/App.csproj" /><Project /></Solution>""");
        SqlSolution.Handles(slnx).ShouldBeTrue();
        SqlSolution.Projects(slnx).ShouldBe([folder[Path.Combine("Shop", "Shop.sqlproj")]]);
        SqlSolution.Handles(folder["Shop.sqlproj"]).ShouldBeFalse();
    }
}
