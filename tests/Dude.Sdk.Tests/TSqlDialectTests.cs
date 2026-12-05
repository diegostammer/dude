using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;

namespace Dude.Sdk.Tests;

public class TSqlDialectTests
{
    private sealed class FakeDriver(DriverInfo info, SqlDialect dialect) : IDriver
    {
        public DriverInfo Info { get; } = info;

        public SqlDialect Dialect { get; } = dialect;

        public ConnectionSettings ParseUrl(string url) => throw new NotSupportedException();

        public string BuildUrl(ConnectionSettings settings) => throw new NotSupportedException();

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static readonly TSqlDialect T = TSqlDialect.Instance;

    [Fact]
    public void Quotes_names_with_brackets()
    {
        T.Name.ShouldBe(TSqlDialect.DialectName);
        T.Quote("a]b").ShouldBe("[a]]b]");
        T.Unquote("[a]]b]").ShouldBe("a]b");
        T.NeedsQuotes("#work").ShouldBeFalse();
        T.NeedsQuotes("##shared").ShouldBeFalse();
        T.NeedsQuotes("Order#1").ShouldBeFalse();
        T.NeedsQuotes("a@b").ShouldBeFalse();
        T.NeedsQuotes("select").ShouldBeTrue();
        T.NeedsQuotes("CamelCase").ShouldBeFalse("SQL Server keeps the case of names");
        T.NeedsQuotes("@x").ShouldBeTrue();
        T.NeedsQuotes("a-b").ShouldBeTrue();
        new SqlDialect { Name = "pg" }.NeedsQuotes("#t").ShouldBeTrue();
        new SqlDialect { Name = "pg" }.NeedsQuotes("a#b").ShouldBeTrue();
        T.ReservedWords.ShouldContain("transaction");
        T.DataTypes.ShouldContain("nvarchar");
        T.Functions.ShouldContain("string_agg");
        T.Keywords.ShouldContain("nolock");
    }

    [Fact]
    public void Writes_literals_sql_server_reads_alike_everywhere()
    {
        T.StringLiteral("it's").ShouldBe("'it''s'");
        T.StringLiteral("café").ShouldBe("N'café'");
        T.Literal(true).ShouldBe("1");
        T.Literal(false).ShouldBe("0");
        T.Literal(new DateTime(2024, 1, 31)).ShouldBe("'20240131'");
        T.Literal(new DateTime(2024, 1, 31, 0, 0, 0, DateTimeKind.Utc)).ShouldBe("'2024-01-31T00:00:00'");
        T.Literal(new DateTime(2024, 1, 31, 10, 20, 30, 500)).ShouldBe("'2024-01-31T10:20:30.5'");
        T.Literal(new DateTimeOffset(2024, 1, 31, 10, 20, 30, TimeSpan.FromHours(-3))).ShouldBe("'2024-01-31T10:20:30-03:00'");
        T.Literal(new DateOnly(2024, 1, 31)).ShouldBe("'20240131'");
        T.Literal(42).ShouldBe("42");
        T.Literal(null).ShouldBe("NULL");
        T.BinaryLiteral([0xCA, 0xFE]).ShouldBe("0xCAFE");
        T.BinaryLiteral([]).ShouldBe("0x");
        Should.Throw<ArgumentNullException>(() => T.BinaryLiteral(null!));
        Should.Throw<ArgumentNullException>(() => T.StringLiteral(null!));
        T.ParameterPlaceholder(2).ShouldBe("@p2");
        T.LimitClause(10, 20).ShouldBe("OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY");
        T.LimitClause(10).ShouldBe("OFFSET 0 ROWS FETCH NEXT 10 ROWS ONLY");
    }

    [Fact]
    public void Follows_the_server_it_talks_to()
    {
        static TSqlDialect On(string product, Version version, Dictionary<string, string>? settings = null) =>
            (TSqlDialect)T.ForServer(new ServerProfile { Product = product, Version = version, Settings = settings ?? [] });

        var boxed = On("Microsoft SQL Server", new Version(15, 0), new() { ["engine_edition"] = "3", ["compatibility_level"] = "130", ["quoted_identifier"] = "ON" });
        (boxed.EngineEdition, boxed.CompatibilityLevel, boxed.QuotedIdentifier, boxed.LanguageVersion, boxed.IsAzureSqlDatabase, boxed.IsManagedInstance)
            .ShouldBe((3, 130, true, 15, false, false));
        boxed.Product.ShouldBe("Microsoft SQL Server");
        On("Azure SQL Database", new Version(12, 0)).IsAzureSqlDatabase.ShouldBeTrue();
        On("Azure SQL Database", new Version(12, 0)).LanguageVersion.ShouldBe(TSqlDialect.Latest);
        On("Azure SQL Managed Instance", new Version(12, 0)).IsManagedInstance.ShouldBeTrue();
        On("x", new Version(12, 0), new() { ["engine_edition"] = "6" }).LanguageVersion.ShouldBe(13);
        On("x", new Version(12, 0), new() { ["engine_edition"] = "11" }).IsAzureSqlDatabase.ShouldBeTrue();
        On("x", new Version(12, 0), new() { ["engine_edition"] = "12" }).LanguageVersion.ShouldBe(TSqlDialect.Latest);
        On("x", new Version(12, 0), new() { ["engine_edition"] = "nope", ["compatibility_level"] = "?" }).EngineEdition.ShouldBeNull();
        On("x", new Version(16, 0), new() { ["quoted_identifier"] = "off" }).QuotedIdentifier.ShouldBeFalse();
        On("x", new Version(16, 0), new() { ["quoted_identifier"] = "FALSE" }).DoubleQuotedStrings.ShouldBeTrue();
        On("x", new Version(16, 0), new() { ["quoted_identifier"] = "0" }).QuotedIdentifier.ShouldBeFalse();
        T.LanguageVersion.ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => T.ForServer(null!));
        var off = boxed.WithQuotedIdentifier(false);
        (off.QuotedIdentifier, off.EngineEdition, off.CompatibilityLevel, off.ServerVersion).ShouldBe((false, 3, 130, new Version(15, 0)));
        off.SqlCmdCommands.ShouldBeTrue("QUOTED_IDENTIFIER leaves sqlcmd mode alone");
        var plain = off.WithSqlCmdMode(false);
        (plain.SqlCmdCommands, plain.QuotedIdentifier, plain.CompatibilityLevel, plain.ServerVersion).ShouldBe((false, false, 130, new Version(15, 0)));
        plain.WithQuotedIdentifier(true).SqlCmdCommands.ShouldBeFalse();
        var batches = plain.WithBatchSeparator("RUN");
        (batches.BatchSeparator, batches.SqlCmdCommands, batches.QuotedIdentifier, batches.CompatibilityLevel).ShouldBe(("RUN", false, false, 130));
        (batches.WithSqlCmdMode(true).BatchSeparator, batches.WithQuotedIdentifier(true).BatchSeparator).ShouldBe(("RUN", "RUN"));
        T.LimitNeedsOrderBy.ShouldBeTrue();
    }

    [Fact]
    public void Sql_server_drivers_speak_transact_sql()
    {
        var generic = new SqlDialect { Name = "generic" };
        SqlDialects.For(new FakeDriver(new DriverInfo { Id = "sqlserver", Name = "SQL Server" }, generic)).ShouldBeSameAs(T);
        SqlDialects.For(new FakeDriver(new DriverInfo { Id = "other", Name = "x", UrlSchemes = ["jdbc:sqlserver"] }, generic)).ShouldBeSameAs(T);
        SqlDialects.For(new FakeDriver(new DriverInfo { Id = "azuresql", Name = "Azure SQL" }, generic)).ShouldBeSameAs(T);
        var own = new TSqlDialect();
        SqlDialects.For(new FakeDriver(new DriverInfo { Id = "mssql", Name = "x" }, own)).ShouldBeSameAs(own);
        SqlDialects.For(new FakeDriver(new DriverInfo { Id = "postgresql", Name = "PostgreSQL", UrlSchemes = ["postgresql"] }, generic)).ShouldBeSameAs(generic);
        Should.Throw<ArgumentNullException>(() => SqlDialects.For(null!));
        Should.Throw<ArgumentNullException>(() => SqlDialects.IsSqlServer(null!));
    }
}
