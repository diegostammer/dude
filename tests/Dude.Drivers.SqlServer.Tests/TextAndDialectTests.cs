using Dude.Sdk.Editing;
using Dude.Sdk.Servers;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>Lexical checks on T-SQL, the dialect's literals and quoting, and the edit statements.</summary>
public sealed class TextAndDialectTests
{
    [Fact]
    public void Leading_words_skip_comments_parentheses_and_semicolons()
    {
        SqlServerText.LeadingWords("  -- note\n/* a /* nested */ comment */ ;(SELECT @x, #t", 4).ShouldBe(["select", "@x"]);
        SqlServerText.LeadingWords("-- only a comment").ShouldBeEmpty();
        SqlServerText.LeadingWords("/* unterminated").ShouldBeEmpty();
        SqlServerText.LeadingWords("/* a */UPDATE t", 1).ShouldBe(["update"]);
        SqlServerText.LeadingWords("exec sp_rename$x 'a'").ShouldBe(["exec", "sp_rename$x"]);
        SqlServerText.LeadingWords("/").ShouldBeEmpty();
        SqlServerText.LeadingWords("-").ShouldBeEmpty();
        SqlServerText.LeadingWords("/*/").ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => SqlServerText.LeadingWords(null!));
    }

    [Theory]
    [InlineData("BEGIN TRAN", true)]
    [InlineData("begin transaction t1", true)]
    [InlineData("BEGIN DISTRIBUTED TRANSACTION", true)]
    [InlineData("SAVE TRAN s", true)]
    [InlineData("COMMIT", true)]
    [InlineData("ROLLBACK TRANSACTION", true)]
    [InlineData("BEGIN", false)]
    [InlineData("BEGIN TRY SELECT 1 END TRY BEGIN CATCH END CATCH", false)]
    [InlineData("SELECT 1", false)]
    [InlineData("", false)]
    public void Recognises_transaction_control(string sql, bool expected) => SqlServerText.IsTransactionControl(sql).ShouldBe(expected);

    [Theory]
    [InlineData("INSERT t VALUES (1)", true)]
    [InlineData("merge t using s on 1 = 1 when matched then delete;", true)]
    [InlineData("EXEC dbo.p", true)]
    [InlineData("DROP TABLE t", true)]
    [InlineData("SELECT 1", false)]
    [InlineData("WITH c AS (SELECT 1 AS a) SELECT a FROM c", false)]
    [InlineData("  ", false)]
    public void Recognises_changes(string sql, bool expected) => SqlServerText.IsModifying(sql).ShouldBe(expected);

    [Theory]
    [InlineData("BACKUP DATABASE x TO DISK = 'x'", true)]
    [InlineData("RESTORE DATABASE x FROM DISK = 'x'", true)]
    [InlineData("RECONFIGURE", true)]
    [InlineData("DBCC CHECKDB", true)]
    [InlineData("CHECKPOINT", true)]
    [InlineData("KILL 55", true)]
    [InlineData("SHUTDOWN", true)]
    [InlineData("CREATE FULLTEXT CATALOG c", true)]
    [InlineData("ALTER AVAILABILITY GROUP g FAILOVER", true)]
    [InlineData("CREATE ENDPOINT e", true)]
    [InlineData("ALTER SERVER CONFIGURATION SET PROCESS AFFINITY CPU = AUTO", true)]
    [InlineData("DROP VIEW v", false)]
    [InlineData("CREATE DATABASE x", true)]
    [InlineData("ALTER DATABASE x SET RECOVERY SIMPLE", true)]
    [InlineData("drop login l", true)]
    [InlineData("CREATE TABLE t (a int)", false)]
    [InlineData("CREATE", false)]
    [InlineData("USE master", true)]
    [InlineData("SET NOCOUNT ON", true)]
    [InlineData("-- nothing", true)]
    [InlineData("SELECT 1", false)]
    public void Recognises_statements_that_must_run_outside_a_transaction(string sql, bool expected) =>
        SqlServerText.StartsNoTransaction(sql).ShouldBe(expected);

    [Theory]
    [InlineData("SELECT 1", true)]
    [InlineData("(SELECT 1)", true)]
    [InlineData("with x as (select 1 as a) select * from x", true)]
    [InlineData("EXEC p", false)]
    [InlineData("", false)]
    public void Recognises_queries(string sql, bool expected) => SqlServerText.IsQuery(sql).ShouldBe(expected);

    [Fact]
    public void Finds_transaction_words_anywhere()
    {
        SqlServerText.TouchesTransactions("SELECT 1; commit").ShouldBeTrue();
        SqlServerText.TouchesTransactions("SET XACT_ABORT ON").ShouldBeTrue();
        SqlServerText.TouchesTransactions("SELECT transactions FROM t").ShouldBeFalse();
    }

    [Fact]
    public void Finds_where_lines_start()
    {
        const string sql = "SELECT 1;\nSELECT 2;\n\nSELECT 3";
        SqlServerText.LineStart(sql, 1).ShouldBe(1);
        SqlServerText.LineStart(sql, 2).ShouldBe(11);
        SqlServerText.LineStart(sql, 4).ShouldBe(22);
        SqlServerText.LineStart(sql, 5).ShouldBeNull();
        SqlServerText.LineStart(sql, 0).ShouldBeNull();
    }

    [Fact]
    public void The_dialect_writes_t_sql_literals_and_identifiers()
    {
        var d = SqlServerDialect.Instance;
        d.StringLiteral("it's").ShouldBe("N'it''s'");
        d.Literal(true).ShouldBe("1");
        d.Literal(false).ShouldBe("0");
        d.Literal(new DateTime(2024, 2, 3)).ShouldBe("N'2024-02-03'");
        d.Literal(new DateTime(2024, 2, 3, 4, 5, 6, 700)).ShouldBe("N'2024-02-03T04:05:06.7'");
        d.Literal(new DateTime(2024, 2, 3, 0, 0, 0, DateTimeKind.Utc)).ShouldBe("N'2024-02-03T00:00:00'");
        d.Literal(new DateTimeOffset(2024, 2, 3, 4, 5, 6, TimeSpan.FromHours(-3))).ShouldBe("N'2024-02-03T04:05:06-03:00'");
        d.Literal(42).ShouldBe("42");
        d.Literal(null).ShouldBe("NULL");
        d.BinaryLiteral([0xCA, 0xFE]).ShouldBe("0xCAFE");
        d.ParameterPlaceholder(3).ShouldBe("@p3");
        d.LimitClause(10, 20).ShouldBe("OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY");
        d.LimitClause(5).ShouldBe("OFFSET 0 ROWS FETCH NEXT 5 ROWS ONLY");
        d.Quote("a]b").ShouldBe("[a]]b]");
        d.QuoteIfNeeded("plain").ShouldBe("plain");
        d.QuoteIfNeeded("select").ShouldBe("[select]");
        d.BatchSeparator.ShouldBe("GO");
        d.Keywords.ShouldContain("MERGE");
        Should.Throw<ArgumentNullException>(() => d.StringLiteral(null!));
        Should.Throw<ArgumentNullException>(() => d.BinaryLiteral(null!));
        Should.Throw<ArgumentNullException>(() => d.ForServer(null!));
        var forServer = d.ForServer(new ServerProfile { Product = "SQL Server", Version = new Version(16, 0) });
        forServer.ShouldBeOfType<SqlServerDialect>().ServerVersion.ShouldBe(new Version(16, 0));
    }

    [Fact]
    public void Edits_of_rows_without_a_unique_key_change_one_row_only()
    {
        var builder = new SqlServerDmlBuilder();
        var table = new TableRef("dbo", "t");
        var update = builder.Build(new RowChange(ChangeKind.Update, table) { Key = [new("a", 1)], KeyIsUnique = false, Values = [new("b", "x")] });
        update.Sql.ShouldStartWith("UPDATE TOP (1) ");
        update.Preview.ShouldStartWith("UPDATE TOP (1) ");
        update.Parameters.Select(p => p.Name).ShouldAllBe(n => n!.StartsWith("@p", StringComparison.Ordinal));
        var delete = builder.Build(new RowChange(ChangeKind.Delete, table) { Key = [new("a", 1)], KeyIsUnique = false });
        delete.Sql.ShouldStartWith("DELETE TOP (1) ");
        builder.Build(new RowChange(ChangeKind.Delete, table) { Key = [new("a", 1)] }).Sql.ShouldStartWith("DELETE FROM ");
        builder.Build(new RowChange(ChangeKind.Insert, table) { KeyIsUnique = false, Values = [new("a", 1)] }).Sql.ShouldStartWith("INSERT INTO ");
        Should.Throw<ArgumentNullException>(() => builder.Build(null!));
    }

    [Fact]
    public void Null_into_a_binary_column_is_sent_as_a_binary_null()
    {
        var builder = new SqlServerDmlBuilder();
        var change = new RowChange(ChangeKind.Update, new TableRef("dbo", "t"))
        {
            Key = [new("id", 1)],
            Values =
            [
                new("photo", null) { TypeName = "varbinary" },
                new("thumb", null) { TypeName = "IMAGE" },
                new("note", null) { TypeName = "nvarchar" },
                new("raw", new byte[] { 1 }) { TypeName = "binary" },
                new("other", null),
                CellAssignment.Default("stamp") with { TypeName = "varbinary" },
                CellAssignment.Sql("hash", "HASHBYTES('MD5', N'x')") with { TypeName = "varbinary" },
            ],
        };
        var statement = builder.Build(change);
        statement.Parameters.Select(p => p.Value).ShouldBe([System.Data.SqlTypes.SqlBinary.Null, System.Data.SqlTypes.SqlBinary.Null, null, new byte[] { 1 }, null, 1]);
        statement.Preview.ShouldStartWith("UPDATE dbo.t SET photo = NULL, thumb = NULL, note = NULL, raw = 0x01, other = NULL, stamp = DEFAULT, hash = HASHBYTES");
        SqlServerDmlBuilder.IsBinary("rowversion").ShouldBeTrue();
        SqlServerDmlBuilder.IsBinary("timestamp").ShouldBeTrue();
        SqlServerDmlBuilder.IsBinary(null).ShouldBeFalse();
        SqlServerDialect.Instance.Literal(new System.Data.SqlTypes.SqlBinary([2])).ShouldNotBe("NULL");
    }
}
