using Dude.Sdk.Dialects;
using Dude.Sdk.Servers;
using Dude.Sql.Analysis;
using Dude.Sql.Lexing;
using Dude.Sql.Scripts;

namespace Dude.Sql.Tests;

/// <summary>Transact-SQL dialects for the tests: any server, a SQL Server version, Azure SQL Database.</summary>
internal static class TSqlDialects
{
    public static SqlDialect Any => TSqlDialect.Instance;

    /// <summary>SQL Server of <paramref name="version"/> (17.0 is 2025, 13.0 is 2016).</summary>
    public static SqlDialect Server(string version = "16.0.4135", string? edition = "3", string? quotedIdentifier = null)
    {
        var settings = new Dictionary<string, string>();
        if (edition is not null)
        {
            settings["engine_edition"] = edition;
        }

        if (quotedIdentifier is not null)
        {
            settings["quoted_identifier"] = quotedIdentifier;
        }

        return TSqlDialect.Instance.ForServer(new ServerProfile { Product = "Microsoft SQL Server", Version = ServerProfile.ParseVersion(version), Settings = settings });
    }

    public static SqlDialect AzureSqlDatabase => TSqlDialect.Instance.ForServer(new ServerProfile { Product = "Azure SQL Database", Version = new Version(12, 0, 2000) });
}

public class TSqlLexerTests
{
    private static List<(TokenKind Kind, string Text)> Lex(string sql, SqlDialect? dialect = null) =>
        [.. SqlLexer.Tokenize(sql, dialect ?? TSqlDialects.Any).Where(t => t.Kind != TokenKind.Whitespace).Select(t => (t.Kind, t.Text))];

    [Fact]
    [Feature("EDIT-0195")]
    public void Reads_brackets_quotes_unicode_binary_money_variables_and_temp_names()
    {
        const string sql = "SELECT [a]]b], \"q\"\"x\", N'ünï''c', 'plain', 0x1F, 0x, $12.50, £3, ¥.5, -$1, @local, @@ROWCOUNT, #temp, ##global, a#b@c$d, $IDENTITY, $(Folder) /* outer /* inner */ still */ -- line\n";
        var tokens = SqlLexer.Tokenize(sql, TSqlDialects.Any);
        string.Concat(tokens.Select(t => t.Text)).ShouldBe(sql);
        var lexed = Lex(sql);
        lexed.ShouldContain((TokenKind.QuotedIdentifier, "[a]]b]"));
        lexed.ShouldContain((TokenKind.QuotedIdentifier, "\"q\"\"x\""));
        lexed.ShouldContain((TokenKind.String, "N'ünï''c'"));
        lexed.ShouldContain((TokenKind.String, "'plain'"));
        lexed.ShouldContain((TokenKind.Number, "0x1F"));
        lexed.ShouldContain((TokenKind.Number, "0x"));
        lexed.ShouldContain((TokenKind.Number, "$12.50"));
        lexed.ShouldContain((TokenKind.Number, "£3"));
        lexed.ShouldContain((TokenKind.Number, "¥.5"));
        lexed.ShouldContain((TokenKind.Number, "$1"));
        lexed.ShouldContain((TokenKind.ServerVariable, "@local"));
        lexed.ShouldContain((TokenKind.ServerVariable, "@@ROWCOUNT"));
        lexed.ShouldContain((TokenKind.Identifier, "#temp"));
        lexed.ShouldContain((TokenKind.Identifier, "##global"));
        lexed.ShouldContain((TokenKind.Identifier, "a#b@c$d"));
        lexed.ShouldContain((TokenKind.Keyword, "$IDENTITY"));
        lexed.ShouldContain((TokenKind.Variable, "$(Folder)"));
        lexed.ShouldContain((TokenKind.BlockComment, "/* outer /* inner */ still */"));
        lexed.ShouldContain((TokenKind.LineComment, "-- line"));
        Lex("SELECT [open").Last().Kind.ShouldBe(TokenKind.QuotedIdentifier);
        SqlLexer.Tokenize("[open", TSqlDialects.Any).Single().Unterminated.ShouldBeTrue();
        Lex("@ x").First().ShouldBe((TokenKind.Operator, "@"));
        Lex("$(open").First().ShouldBe((TokenKind.Unknown, "$"));
        Lex("$ 1").First().ShouldBe((TokenKind.Unknown, "$"), "a currency symbol alone is no money");
        Lex("€x").Select(t => t.Kind).ShouldBe([TokenKind.Unknown, TokenKind.Identifier]);
        Lex("# x").First().ShouldBe((TokenKind.Operator, "#"));
        Lex("int nvarchar datetime2 json vector").ShouldAllBe(t => t.Kind == TokenKind.Keyword, "data types read as keywords");
    }

    [Fact]
    [Feature("EDIT-0195")]
    public void Double_quotes_are_strings_when_quoted_identifier_is_off()
    {
        Lex("SELECT \"text\"", TSqlDialects.Server(quotedIdentifier: "OFF")).Last().ShouldBe((TokenKind.String, "\"text\""));
        Lex("SELECT \"name\"", TSqlDialects.Server(quotedIdentifier: "ON")).Last().ShouldBe((TokenKind.QuotedIdentifier, "\"name\""));
        ((TSqlDialect)TSqlDialects.Server(quotedIdentifier: "0")).QuotedIdentifier.ShouldBeFalse();
        ((TSqlDialect)TSqlDialects.Server(quotedIdentifier: "false")).QuotedIdentifier.ShouldBeFalse();
        var off = ((TSqlDialect)TSqlDialects.Server()).WithQuotedIdentifier(false);
        off.QuotedIdentifier.ShouldBeFalse();
        off.ServerVersion!.Major.ShouldBe(16);
        off.WithQuotedIdentifier(true).QuotedIdentifier.ShouldBeTrue();
    }

    [Fact]
    public void Sqlcmd_command_lines_are_one_token()
    {
        var lexed = Lex(":setvar Db shop\n  :r \"other.sql\"\r\n!! dir\nSELECT 1 :on error exit\n:nonsense\n:ON ERROR ignore");
        lexed.ShouldContain((TokenKind.ClientCommand, ":setvar Db shop"));
        lexed.ShouldContain((TokenKind.ClientCommand, ":r \"other.sql\"\r"));
        lexed.ShouldContain((TokenKind.ClientCommand, "!! dir"));
        lexed.ShouldContain((TokenKind.ClientCommand, ":ON ERROR ignore"));
        lexed.Count(t => t.Kind == TokenKind.ClientCommand).ShouldBe(4, "commands stand at the start of a line, and only sqlcmd's");
        Lex(":!! dir\n:! x").Count(t => t.Kind == TokenKind.ClientCommand).ShouldBe(1, ":!! runs a command, :! does not");
        Lex(":setvar x 1", Dialects.Pg).ShouldNotContain(t => t.Kind == TokenKind.ClientCommand);
    }
}

public class TSqlSplitterTests
{
    private static IReadOnlyList<ScriptStatement> Split(string script, SplitOptions? options = null) => ScriptSplitter.Split(script, TSqlDialects.Any, options);

    [Fact]
    [Feature("EXEC-0160", "EDIT-0226")]
    public void Splits_batches_at_go_lines_with_repeat_counts()
    {
        var batches = Split("SELECT 1; SELECT 2\ngo\nINSERT INTO t VALUES (1)\n  GO 3  \nSELECT 'GO'\n/*\nGO\n*/\nSELECT 4\nGO -- done\nGOTO x\nGO;\nGO 0\nGO 2 -- twice\n");
        batches.Select(b => b.Text).ShouldBe(["SELECT 1; SELECT 2", "INSERT INTO t VALUES (1)", "SELECT 'GO'\n/*\nGO\n*/\nSELECT 4", "GOTO x\nGO;\nGO 0"]);
        batches.Select(b => b.Repeat).ShouldBe([1, 3, 1, 2]);
        Split("SELECT go_on FROM t").Single().Repeat.ShouldBe(1);
    }

    [Fact]
    [Feature("EDIT-0228")]
    public void A_custom_batch_separator_replaces_go()
    {
        Split("SELECT 1\nRUN\nSELECT 2\nGO\nSELECT 3", new SplitOptions { BatchSeparator = "RUN" }).Select(b => b.Text).ShouldBe(["SELECT 1", "SELECT 2\nGO\nSELECT 3"]);
    }

    [Fact]
    [Feature("EXEC-0018")]
    public void The_batch_at_the_caret_is_the_go_delimited_one()
    {
        const string script = "DECLARE @a int = 1\nSELECT @a\nGO\nSELECT 2\nSELECT 3\nGO";
        ScriptSplitter.StatementAt(script, script.IndexOf("@a", StringComparison.Ordinal), TSqlDialects.Any)!.Text.ShouldBe("DECLARE @a int = 1\nSELECT @a");
        ScriptSplitter.StatementAt(script, script.IndexOf("3", StringComparison.Ordinal), TSqlDialects.Any)!.Text.ShouldBe("SELECT 2\nSELECT 3");
    }

    [Fact]
    public void Sqlcmd_commands_are_client_commands_also_inside_a_batch()
    {
        var pieces = Split(":setvar Table orders\n:ON Error exit\nSELECT * FROM $(Table)\n:r part.sql\nWHERE id = 1\nGO\n:out results.txt\n:error errors.txt\n!! echo hi\n:connect other -U sa\n:quit");
        pieces.Select(p => (p.ClientCommand, p.Arguments)).ShouldBe([
            ("setvar", "Table orders"), ("on error", "exit"), ("r", "part.sql"), (null, string.Empty), ("out", "results.txt"),
            ("error", "errors.txt"), ("!!", "echo hi"), ("connect", "other -U sa"), ("quit", string.Empty)]);
        pieces[3].Text.ShouldBe("SELECT * FROM $(Table)\n\nWHERE id = 1", "a command inside a batch runs before it and leaves its text (its line stays, empty)");
        pieces[2].Line.ShouldBe(4);
        Split(":setvar a 1\nSELECT 1", new SplitOptions { SqlCmdMode = false }).Single().Text.ShouldBe(":setvar a 1\nSELECT 1", "without SQLCMD mode the lines go to the server");
        Split("SELECT 1\n:setvar a 1\nSELECT 2", new SplitOptions { StripComments = true }).Last().Text.ShouldBe("SELECT 1\n\nSELECT 2");
        Split("SELECT 1 -- one\n:setvar a 1\nSELECT 2", new SplitOptions { StripComments = true, SqlCmdMode = false }).Single().Text
            .ShouldBe("SELECT 1  \n:setvar a 1\nSELECT 2", "without SQLCMD mode the command lines stay while comments go");
    }
}

public class TSqlStatementTests
{
    private static List<string> S(string batch) => [.. TSqlStatements.Split(batch, TSqlDialects.Any).Select(s => s.Text)];

    [Fact]
    public void Statements_need_no_terminators()
    {
        S("SELECT 1 SELECT 2; SELECT 3").ShouldBe(["SELECT 1", "SELECT 2;", "SELECT 3"]);
        S("DECLARE @x int = 1 SET @x = 2 IF @x > 1 PRINT 'big' ELSE IF @x = 1 PRINT 'one' ELSE PRINT 'small'")
            .ShouldBe(["DECLARE @x int = 1", "SET @x = 2", "IF @x > 1", "PRINT 'big'", "ELSE", "IF @x = 1", "PRINT 'one'", "ELSE", "PRINT 'small'"]);
        S("BEGIN TRY BEGIN TRAN UPDATE t SET a = 1 WHERE id = 2 COMMIT END TRY BEGIN CATCH ROLLBACK; THROW END CATCH")
            .ShouldBe(["BEGIN TRY", "BEGIN TRAN", "UPDATE t SET a = 1 WHERE id = 2", "COMMIT", "END TRY", "BEGIN CATCH", "ROLLBACK;", "THROW", "END CATCH"]);
        S("WHILE @i < 10 BEGIN SET @i += 1 IF @i = 5 BREAK ELSE CONTINUE END").ShouldBe(["WHILE @i < 10", "BEGIN", "SET @i += 1", "IF @i = 5", "BREAK", "ELSE", "CONTINUE", "END"]);
        S(string.Empty).ShouldBeEmpty();
        TSqlStatements.At(string.Empty, 0, TSqlDialects.Any).ShouldBeNull();
    }

    [Fact]
    public void Words_inside_a_statement_do_not_start_another()
    {
        S("INSERT INTO t (a) SELECT a FROM u UNION ALL SELECT b FROM v EXCEPT SELECT c FROM w INTERSECT SELECT d FROM x SELECT 2")
            .ShouldBe(["INSERT INTO t (a) SELECT a FROM u UNION ALL SELECT b FROM v EXCEPT SELECT c FROM w INTERSECT SELECT d FROM x", "SELECT 2"]);
        S("INSERT INTO t EXEC p INSERT INTO t DEFAULT VALUES INSERT @t VALUES (1) SELECT 1").ShouldBe(["INSERT INTO t EXEC p", "INSERT INTO t DEFAULT VALUES", "INSERT @t VALUES (1)", "SELECT 1"]);
        S("WITH c AS (SELECT 1 a) UPDATE t SET a = c.a FROM c SET NOCOUNT ON").ShouldBe(["WITH c AS (SELECT 1 a) UPDATE t SET a = c.a FROM c", "SET NOCOUNT ON"]);
        S("WITH c (a) AS (SELECT 1) INSERT INTO t SELECT a FROM c WITH XMLNAMESPACES ('u' AS x) SELECT 1").ShouldBe(["WITH c (a) AS (SELECT 1) INSERT INTO t SELECT a FROM c", "WITH XMLNAMESPACES ('u' AS x) SELECT 1"]);
        S("SELECT * FROM t WITH (NOLOCK) WHERE a = 1 SELECT 2").ShouldBe(["SELECT * FROM t WITH (NOLOCK) WHERE a = 1", "SELECT 2"]);
        S("MERGE t USING s ON t.id = s.id WHEN MATCHED THEN UPDATE SET a = s.a WHEN NOT MATCHED THEN INSERT (a) VALUES (s.a) WHEN NOT MATCHED BY SOURCE THEN DELETE; SELECT 1")
            .ShouldBe(["MERGE t USING s ON t.id = s.id WHEN MATCHED THEN UPDATE SET a = s.a WHEN NOT MATCHED THEN INSERT (a) VALUES (s.a) WHEN NOT MATCHED BY SOURCE THEN DELETE;", "SELECT 1"]);
        S("SELECT a FROM t INNER MERGE JOIN u ON 1 = 1 MERGE v USING w ON 1 = 0 WHEN MATCHED THEN DELETE;").Count.ShouldBe(2);
        S("ALTER TABLE t ALTER COLUMN a int ALTER TABLE t DROP COLUMN IF EXISTS b DROP TABLE IF EXISTS u ALTER TABLE t ADD CONSTRAINT f FOREIGN KEY (a) REFERENCES u (a) ON DELETE CASCADE ON UPDATE SET NULL DROP VIEW v")
            .ShouldBe(["ALTER TABLE t ALTER COLUMN a int", "ALTER TABLE t DROP COLUMN IF EXISTS b", "DROP TABLE IF EXISTS u", "ALTER TABLE t ADD CONSTRAINT f FOREIGN KEY (a) REFERENCES u (a) ON DELETE CASCADE ON UPDATE SET NULL", "DROP VIEW v"]);
        S("ALTER DATABASE d SET SINGLE_USER WITH ROLLBACK IMMEDIATE ALTER INDEX i ON t DISABLE ENABLE TRIGGER tr ON t ALTER TABLE t DISABLE TRIGGER ALL")
            .ShouldBe(["ALTER DATABASE d SET SINGLE_USER WITH ROLLBACK IMMEDIATE", "ALTER INDEX i ON t DISABLE", "ENABLE TRIGGER tr ON t", "ALTER TABLE t DISABLE TRIGGER ALL"]);
        S("GRANT SELECT, INSERT, UPDATE, DELETE, EXECUTE, ALTER, CREATE TABLE ON SCHEMA::dbo TO u SELECT 1 REVOKE SELECT ON t FROM u DENY EXEC ON p TO u")
            .ShouldBe(["GRANT SELECT, INSERT, UPDATE, DELETE, EXECUTE, ALTER, CREATE TABLE ON SCHEMA::dbo TO u", "SELECT 1", "REVOKE SELECT ON t FROM u", "DENY EXEC ON p TO u"]);
        S("DECLARE c CURSOR FOR SELECT a FROM t FOR UPDATE OPEN c FETCH NEXT FROM c INTO @a CLOSE c DEALLOCATE c")
            .ShouldBe(["DECLARE c CURSOR FOR SELECT a FROM t FOR UPDATE", "OPEN c", "FETCH NEXT FROM c INTO @a", "CLOSE c", "DEALLOCATE c"]);
        S("SELECT a FROM t ORDER BY a OFFSET 5 ROWS FETCH NEXT 5 ROWS ONLY SELECT CASE WHEN 1 = 1 THEN 1 ELSE 2 END END").ShouldBe(["SELECT a FROM t ORDER BY a OFFSET 5 ROWS FETCH NEXT 5 ROWS ONLY", "SELECT CASE WHEN 1 = 1 THEN 1 ELSE 2 END", "END"]);
        S("IF UPDATE(a) PRINT 1 BULK INSERT t FROM 'f' EXECUTE AS USER = 'u' REVERT").ShouldBe(["IF UPDATE(a)", "PRINT 1", "BULK INSERT t FROM 'f'", "EXECUTE AS USER = 'u'", "REVERT"]);
        S("UPDATE t SET a = 1 SET @b = 2 DELETE t WHERE a = (SELECT 1) SELECT 2").ShouldBe(["UPDATE t SET a = 1", "SET @b = 2", "DELETE t WHERE a = (SELECT 1)", "SELECT 2"]);
        S("SET IDENTITY_INSERT t ON INSERT INTO t (id) VALUES (1) SET IDENTITY_INSERT t OFF").ShouldBe(["SET IDENTITY_INSERT t ON", "INSERT INTO t (id) VALUES (1)", "SET IDENTITY_INSERT t OFF"]);
        S("SELECT 1 a, 2 b WITH x AS (SELECT 1 y) SELECT * FROM x").ShouldBe(["SELECT 1 a, 2 b", "WITH x AS (SELECT 1 y) SELECT * FROM x"]);
        S("CREATE TABLE t (a int) INSERT INTO t VALUES (1) CREATE INDEX i ON t (a) WITH (ONLINE = ON)").ShouldBe(["CREATE TABLE t (a int)", "INSERT INTO t VALUES (1)", "CREATE INDEX i ON t (a) WITH (ONLINE = ON)"]);
        S("WITH c AS (SELECT 1 a) DELETE FROM t WHERE a IN (SELECT a FROM c) WITH d AS (SELECT 2 b) MERGE t USING d ON 1 = 1 WHEN MATCHED THEN DELETE;").Count.ShouldBe(2);
    }

    [Fact]
    public void Routines_take_the_rest_of_the_batch()
    {
        S("CREATE OR ALTER PROCEDURE p @a int AS BEGIN SELECT @a; SELECT 2 END").Single().ShouldStartWith("CREATE OR ALTER PROCEDURE");
        S("ALTER VIEW v AS SELECT 1 a SELECT 2").Count.ShouldBe(1);
        S("CREATE TRIGGER tr ON t AFTER INSERT, UPDATE AS SELECT 1").Count.ShouldBe(1);
        TSqlStatements.MustStartBatch(SqlLexer.Significant("CREATE SCHEMA s", TSqlDialects.Any)).ShouldBeTrue();
        TSqlStatements.MustStartBatch(SqlLexer.Significant("CREATE TABLE t (a int)", TSqlDialects.Any)).ShouldBeFalse();
        TSqlStatements.MustStartBatch(SqlLexer.Significant("ALTER SCHEMA s TRANSFER t", TSqlDialects.Any)).ShouldBeFalse();
        TSqlStatements.MustStartBatch(SqlLexer.Significant("CREATE", TSqlDialects.Any)).ShouldBeFalse();
        TSqlStatements.MustStartBatch(SqlLexer.Significant("CREATE OR", TSqlDialects.Any)).ShouldBeFalse();
        TSqlStatements.At("SELECT 1\n\nSELECT 2", 9, TSqlDialects.Any)!.Text.ShouldBe("SELECT 1", "between statements: the one before");
        TSqlStatements.At("  SELECT 1", 0, TSqlDialects.Any)!.Text.ShouldBe("SELECT 1", "before the first: the first");
    }
}

public class TSqlAnalyzerTests
{
    private static StatementInfo A(string sql) => StatementAnalyzer.Analyze(sql, TSqlDialects.Any);

    [Fact]
    public void A_batch_is_as_dangerous_as_its_statements()
    {
        var info = A("DECLARE @n int SELECT @n = COUNT(*) FROM t DELETE FROM t PRINT @n");
        (info.Kind, info.Verb, info.Target).ShouldBe((StatementKind.DataChange, "delete", "t"));
        info.Dangers.ShouldBe([Danger.NoWhere]);
        A("SET NOCOUNT ON SELECT 1").Kind.ShouldBe(StatementKind.Query);
        A("SET NOCOUNT ON DECLARE @a int").Verb.ShouldBe("set");
        A("EXEC p SELECT 1").Verb.ShouldBe("exec");
        A("BEGIN TRAN UPDATE t SET a = 1 WHERE b = 2 COMMIT").Verb.ShouldBe("update");
        A("BEGIN TRAN SELECT 1").Kind.ShouldBe(StatementKind.Transaction);
        A("INSERT INTO t VALUES (1) CREATE TABLE u (a int) SELECT 1").Verb.ShouldBe("create");
        A("SELECT 1; (").Kind.ShouldBe(StatementKind.Query, "a statement of nothing but a parenthesis weighs least");
        A("BEGIN SELECT 1 END").Kind.ShouldBe(StatementKind.Query);
        A("BEGIN").Kind.ShouldBe(StatementKind.Other);
        A("BEGIN DISTRIBUTED TRANSACTION").Kind.ShouldBe(StatementKind.Transaction);
        A("END").Kind.ShouldBe(StatementKind.Other);
        A("SAVE TRAN s").Kind.ShouldBe(StatementKind.Transaction);
        A("BULK INSERT t FROM 'f'").Kind.ShouldBe(StatementKind.DataChange);
        A("CREATE TABLE #t (a int) DROP TABLE #t").Dangers.ShouldBe([Danger.Drop]);
        A("SELECT a INTO #t FROM u").Kind.ShouldBe(StatementKind.DataChange);
    }

    [Fact]
    public void Finds_server_and_database_dangers()
    {
        var alter = A("ALTER DATABASE shop SET OFFLINE");
        (alter.Dangers.Single(), alter.Target, alter.Kind).ShouldBe((Danger.AlterDatabase, "shop", StatementKind.Structure));
        A("ALTER DATABASE SCOPED CONFIGURATION SET MAXDOP = 1").Dangers.ShouldBeEmpty();
        A("SHUTDOWN WITH NOWAIT").Dangers.ShouldBe([Danger.Shutdown]);
        var kill = A("KILL 53");
        (kill.Dangers.Single(), kill.Target).ShouldBe((Danger.Kill, "53"));
        A("KILL").Target.ShouldBeNull();
        A("TRUNCATE TABLE dbo.t").Dangers.ShouldBe([Danger.Truncate]);
        A("UPDATE t SET a = (SELECT b FROM u WHERE u.id = 1)").Dangers.ShouldBe([Danger.NoWhere], "a subquery's WHERE is not the statement's");
        A("UPDATE TOP (10) t SET a = 1").Target.ShouldBe("t");
        A("UPDATE TOP (10) PERCENT t SET a = 1").Target.ShouldBe("t");
        A("DELETE TOP 5 orders").Target.ShouldBe("orders");
        A("DELETE t WHERE 1 = 1").Dangers.ShouldBe([Danger.AlwaysTrueWhere]);
        A("DELETE FROM t WHERE id = 1").Dangers.ShouldBeEmpty();
    }
}

public class TSqlParameterTests
{
    [Fact]
    public void Undeclared_variables_are_parameters_to_ask_for()
    {
        const string sql = "DECLARE @a int = @start, @b varchar(10), @t TABLE (x int) SET @b = 'x' SELECT @a, @b, @end, @@ROWCOUNT, '@inside' FROM @t";
        var markers = Parameters.Find(sql, TSqlDialects.Any, new ParameterStyle { At = true });
        Parameters.Names(markers).ShouldBe(["start", "end"]);
        Parameters.Find(sql, TSqlDialects.Any, new ParameterStyle()).ShouldBeEmpty("@ markers are off by default");
        Parameters.DeclaredVariables(sql, TSqlDialects.Any).ShouldBe(["@a", "@b", "@t"], ignoreOrder: true);
    }

    [Fact]
    public void Routine_parameters_are_declared()
    {
        Parameters.DeclaredVariables("CREATE PROCEDURE dbo.p @a int, @b int = NULL OUTPUT WITH EXECUTE AS OWNER AS SELECT @a, @c", TSqlDialects.Any).ShouldBe(["@a", "@b"], ignoreOrder: true);
        Parameters.DeclaredVariables("CREATE OR ALTER PROC p (@a int, @b nvarchar(5)) AS DECLARE @c int; SELECT @c", TSqlDialects.Any).ShouldBe(["@a", "@b", "@c"], ignoreOrder: true);
        Parameters.DeclaredVariables("CREATE FUNCTION f (@a int) RETURNS @r TABLE (x int) AS BEGIN RETURN END", TSqlDialects.Any).ShouldBe(["@a", "@r"], ignoreOrder: true);
        Parameters.DeclaredVariables("ALTER PROCEDURE p @a int AS SELECT @x", TSqlDialects.Any).ShouldBe(["@a"]);
        Parameters.DeclaredVariables("SELECT @a", TSqlDialects.Any).ShouldBeEmpty();
        Parameters.DeclaredVariables("CREATE TABLE t (a int)", TSqlDialects.Any).ShouldBeEmpty();
        Parameters.DeclaredVariables("DECLARE @a int; SELECT 1, @b", TSqlDialects.Any).ShouldBe(["@a"]);
    }

    [Fact]
    [Feature("EDIT-0220")]
    public void Sqlcmd_variables_expand_from_setvar_or_the_environment()
    {
        var variables = new ScriptVariables { ["Table"] = "orders" };
        Environment.SetEnvironmentVariable("DUDE_TEST_SQLCMD_VAR", "from-env");
        try
        {
            variables.Expand("SELECT * FROM $(Table) WHERE note = '$(DUDE_TEST_SQLCMD_VAR) $(Missing)' -- $(Table)", TSqlDialects.Any)
                .ShouldBe("SELECT * FROM orders WHERE note = 'from-env $(Missing)' -- $(Table)");
            variables.Expand("SELECT $(DUDE_TEST_SQLCMD_VAR), $(Nope), ${Table}", TSqlDialects.Any).ShouldBe("SELECT from-env, $(Nope), orders");
            variables.Expand("SELECT '$(Table)'", Dialects.Pg).ShouldBe("SELECT '$(Table)'", "other dialects have no $(…) variables");
            variables.Expand("SELECT 1", TSqlDialects.Any).ShouldBe("SELECT 1");
        }
        finally
        {
            Environment.SetEnvironmentVariable("DUDE_TEST_SQLCMD_VAR", null);
        }
    }
}
