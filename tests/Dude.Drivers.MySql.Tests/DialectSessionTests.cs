using Dude.Sdk.Servers;

namespace Dude.Drivers.MySql.Tests;

/// <summary>The MySQL dialect adapted to a session: product, version and sql_mode.</summary>
public class DialectSessionTests
{
    [Fact]
    [Feature("EDIT-0145")]
    public void Follows_the_sessions_product_version_and_sql_mode()
    {
        var plain = MySqlDialect.Instance;
        plain.DoubleQuotedStrings.ShouldBeTrue();
        plain.BackslashEscapes.ShouldBeTrue();
        plain.ExecutableComments.ShouldBeTrue();
        plain.ServerVariables.ShouldBeTrue();
        plain.Product.ShouldBeNull();
        plain.ParameterPlaceholder(2).ShouldBe("?");
        var server = new ServerProfile
        {
            Product = "MariaDB",
            Version = new Version(10, 6, 4),
            Settings = new Dictionary<string, string> { ["sql_mode"] = "ANSI_QUOTES, NO_BACKSLASH_ESCAPES,STRICT_TRANS_TABLES" },
        };
        var session = plain.ForServer(server);
        session.ShouldBeOfType<MySqlDialect>();
        session.Product.ShouldBe("MariaDB");
        session.ServerVersion.ShouldBe(new Version(10, 6, 4));
        session.DoubleQuotedStrings.ShouldBeFalse();
        session.BackslashEscapes.ShouldBeFalse();
        session.Modes.ShouldBe(["ANSI_QUOTES", "NO_BACKSLASH_ESCAPES", "STRICT_TRANS_TABLES"], ignoreOrder: true);
        session.StringLiteral("a\\'b").ShouldBe("'a\\''b'");
        session.LimitClause(5).ShouldBe("LIMIT 5");
        var defaults = plain.ForServer(new ServerProfile { Product = "MySQL", Version = new Version(8, 4) });
        defaults.DoubleQuotedStrings.ShouldBeTrue();
        defaults.Modes.ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => plain.ForServer(null!));
    }
}
