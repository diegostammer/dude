using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>The assessment's checks and baselines (the checks run on a server in the App's assessment test).</summary>
public sealed class SqlAssessmentTests
{
    [Fact]
    public void Baselines_are_sorted_json_and_unreadable_ones_approve_nothing()
    {
        SqlAssessment.SerializeBaseline(["b", "a", "b"]).ShouldBe("[\n  \"a\",\n  \"b\"\n]".Replace("\n", Environment.NewLine, StringComparison.Ordinal));
        SqlAssessment.ParseBaseline("[\"a\"]").ShouldBe(["a"]);
        SqlAssessment.ParseBaseline("null").ShouldBeEmpty();
        SqlAssessment.ParseBaseline("{").ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => SqlAssessment.QueryFor(null!, "db"));
        SqlAssessment.QueryFor(SqlAssessment.Rules.First(r => r.PerDatabase), "a]b").ShouldStartWith("USE [a]]b];\n");
        SqlAssessment.QueryFor(SqlAssessment.Rules.First(r => !r.PerDatabase), "db").ShouldNotStartWith("USE");
        (SqlAssessment.Of(security: true).Count + SqlAssessment.Of(security: false).Count).ShouldBe(SqlAssessment.Rules.Count);
        new AssessmentFinding("R", "t", "d").Key.ShouldBe("R|t|d");
    }
}
