using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>A schema comparison without a server: a database side that cannot be reached is an error, with no differences.</summary>
public sealed class SqlSchemaComparisonEdgeTests
{
    [Fact]
    [Feature("CMPR-0001")]
    public async Task A_side_that_cannot_be_read_is_reported_as_an_error_with_no_differences()
    {
        using var temp = new TempFolder();
        var project = SqlProject.Create(temp["Shop"], "Shop", SqlPlatform.Default);
        project.Save();
        var unreachable = "Server=127.0.0.1,1;Database=gone;User ID=sa;Password=none;Connect Timeout=1;TrustServerCertificate=true";
        var comparison = new SqlSchemaComparison(new SqlEndpoint(SqlEndpointKind.Project, project.FilePath), new SqlEndpoint(SqlEndpointKind.Database, unreachable));
        await comparison.CompareAsync(TestContext.Current.CancellationToken);
        comparison.Errors.ShouldNotBeEmpty();
        comparison.Differences.ShouldBeEmpty();
    }
}
