using Dude.Sdk.Dialects;
using Dude.Sdk.Servers;

namespace Dude.Sdk.Tests;

/// <summary>Dialect facts that depend on the server: executable comments, placeholders, the default ForServer.</summary>
public class DialectServerTests
{
    private static SqlDialect D(string? product, Version? version) => new() { Name = "MySQL", Product = product, ServerVersion = version };

    [Fact]
    [Feature("CODE-0155")]
    public void Decides_which_executable_comments_run()
    {
        var mysql = D("MySQL", new Version(8, 0, 36));
        mysql.RunsExecutableComment(false, string.Empty).ShouldBeTrue();
        mysql.RunsExecutableComment(false, "80013").ShouldBeTrue();
        mysql.RunsExecutableComment(false, "80040").ShouldBeFalse();
        mysql.RunsExecutableComment(false, "090000").ShouldBeFalse();
        mysql.RunsExecutableComment(true, string.Empty).ShouldBeFalse("/*M! is MariaDB's");
        var maria = D("MariaDB", new Version(11, 8));
        maria.RunsExecutableComment(true, "100301").ShouldBeTrue();
        maria.RunsExecutableComment(true, "120000").ShouldBeFalse();
        maria.RunsExecutableComment(false, "50600").ShouldBeTrue();
        maria.RunsExecutableComment(false, "50700").ShouldBeFalse("MariaDB skips MySQL 5.7 and later");
        maria.RunsExecutableComment(false, "110000").ShouldBeTrue();
        maria.RunsExecutableComment(true, "50700").ShouldBeTrue();
        D(null, null).RunsExecutableComment(true, "99999").ShouldBeTrue("an unknown server runs them all");
        D(null, new Version(5, 7)).RunsExecutableComment(true, "50700").ShouldBeTrue();
        D("MySQL", null).RunsExecutableComment(false, "99999").ShouldBeTrue();
        Should.Throw<ArgumentNullException>(() => mysql.RunsExecutableComment(false, null!));
    }

    [Fact]
    public void Defaults_ignore_the_server()
    {
        var dialect = D(null, null);
        dialect.ForServer(new ServerProfile { Product = "X", Version = new Version(1, 0) }).ShouldBeSameAs(dialect);
        Should.Throw<ArgumentNullException>(() => dialect.ForServer(null!));
        dialect.ParameterPlaceholder(3).ShouldBe("$3");
        dialect.Modes.ShouldBeEmpty();
        new SqlDialect { Name = "x", DoubleQuotedStrings = true, DashCommentNeedsSpace = true, ExecutableComments = true, ServerVariables = true, CharsetIntroducers = true, ColonAssignment = true, ClientTerminators = true }
            .ShouldSatisfyAllConditions(d => d.DoubleQuotedStrings.ShouldBeTrue(), d => d.DashCommentNeedsSpace.ShouldBeTrue(), d => d.ExecutableComments.ShouldBeTrue(),
                d => d.ServerVariables.ShouldBeTrue(), d => d.CharsetIntroducers.ShouldBeTrue(), d => d.ColonAssignment.ShouldBeTrue(), d => d.ClientTerminators.ShouldBeTrue());
    }
}
