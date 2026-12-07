using Dude.Sdk.Dialects;
using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

public class TSqlSyntaxTests
{
    private static TSqlDialect Server(int? level = null, Version? version = null, bool quoted = true) =>
        new TSqlDialect { CompatibilityLevel = level, ServerVersion = version }.WithQuotedIdentifier(quoted);

    [Fact]
    [Feature("CODE-0184")]
    public void Syntax_errors_are_found_where_they_are()
    {
        var errors = TSqlSyntax.Check("SELECT 1;\nSELEC name FROM t;", TSqlDialect.Instance);
        var error = errors.ShouldHaveSingleItem();
        (error.Start, error.Length).ShouldBe((10, 5));
        error.Message.ShouldNotBeEmpty();
        TSqlSyntax.Check("SELECT 1 FROM", TSqlDialect.Instance).Single().Length.ShouldBe(1);
        TSqlSyntax.Check("SELECT name FROM t WHERE a = 1;", TSqlDialect.Instance).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => TSqlSyntax.Check(null!, TSqlDialect.Instance));
        Should.Throw<ArgumentNullException>(() => TSqlSyntax.Check(string.Empty, null!));
    }

    [Fact]
    [Feature("CODE-0184")]
    public void Sqlcmd_lines_variables_and_a_custom_separator_are_not_errors()
    {
        const string script = ":setvar db shop\nUSE $(db);\nSELECT 1\n  RUN\nSELECT 'RUN' AS RUN\nRUN";
        TSqlSyntax.Check(script, TSqlDialect.Instance.WithBatchSeparator("RUN")).ShouldBeEmpty();
        TSqlSyntax.Check(script, TSqlDialect.Instance).ShouldNotBeEmpty();
        TSqlSyntax.Check("SELECT 1\nR", TSqlDialect.Instance.WithBatchSeparator("R")).ShouldBeEmpty();
        TSqlSyntax.Check("SELECT 1\nGO", TSqlDialect.Instance.WithBatchSeparator("go")).ShouldBeEmpty();
        TSqlSyntax.Check("RUN\nSELECT 1", TSqlDialect.Instance.WithBatchSeparator("RUN")).ShouldBeEmpty("a separator on the first line");
    }

    [Theory]
    [Feature("CODE-0184")]
    [InlineData(120, null)]
    [InlineData(140, null)]
    [InlineData(150, null)]
    [InlineData(160, null)]
    [InlineData(null, 17)]
    [InlineData(null, null)]
    public void The_parser_follows_the_compatibility_level_and_quoted_identifier(int? level, int? major)
    {
        var dialect = Server(level, major is { } m ? new Version(m, 0) : null);
        TSqlSyntax.Check("SELECT \"name\" FROM t;", dialect).ShouldBeEmpty();
        TSqlSyntax.Check("SELECT \"name\" FROM t;", Server(level, null, quoted: false)).ShouldBeEmpty();
        TSqlSyntax.Check("CREATE TABLE \"t\" (id int);", Server(level, null, quoted: false)).ShouldNotBeEmpty();
    }
}
