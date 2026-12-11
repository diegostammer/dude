using Dude.Drivers.PostgreSql;
using Dude.Sdk.Dialects;
using Dude.Sql.Analysis;
using Dude.Sql.Lexing;
using Dude.Sql.Scripts;

namespace Dude.Sql.Tests;

internal static class Dialects
{
    public static SqlDialect Pg => PostgresDialect.Instance;

    public static readonly SqlDialect MySqlLike = new()
    {
        Name = "MySQL",
        IdentifierOpenQuote = '`',
        IdentifierCloseQuote = '`',
        IdentifierCase = IdentifierCase.Preserve,
        BackslashEscapes = true,
        ExtraLineComments = ["#"],
        ProceduralBlocks = true,
        Keywords = SqlDialect.Words("select from where begin end if loop case declare"),
    };
}

public class LexerTests
{
    private static List<(TokenKind Kind, string Text)> Lex(string sql, SqlDialect? dialect = null) =>
        [.. SqlLexer.Tokenize(sql, dialect ?? Dialects.Pg).Where(t => t.Kind != TokenKind.Whitespace).Select(t => (t.Kind, t.Text))];

    [Fact]
    [Feature("EDIT-0049")]
    public void Tokenizes_postgres_sql_and_round_trips()
    {
        const string sql = "SELECT \"Name\", e'it\\'s', $$a;b$$, $fn$ x $fn$, 1.5e3, .5, 0xFF, a::int -- note\n/* outer /* inner */ still */ FROM t WHERE x = $1 AND y = :name AND z = ? ${var} U&'d\\0061t' u&\"x\" B'101' X'1F' N'n' @param";
        var tokens = SqlLexer.Tokenize(sql, Dialects.Pg);
        string.Concat(tokens.Select(t => t.Text)).ShouldBe(sql);
        var significant = Lex(sql);
        significant.ShouldContain((TokenKind.Keyword, "SELECT"));
        significant.ShouldContain((TokenKind.QuotedIdentifier, "\"Name\""));
        significant.ShouldContain((TokenKind.String, "e'it\\'s'"));
        significant.ShouldContain((TokenKind.String, "$$a;b$$"));
        significant.ShouldContain((TokenKind.String, "$fn$ x $fn$"));
        significant.ShouldContain((TokenKind.Number, "1.5e3"));
        significant.ShouldContain((TokenKind.Number, ".5"));
        significant.ShouldContain((TokenKind.Number, "0xFF"));
        significant.ShouldContain((TokenKind.Operator, "::"));
        significant.ShouldContain((TokenKind.LineComment, "-- note"));
        significant.ShouldContain((TokenKind.BlockComment, "/* outer /* inner */ still */"));
        significant.ShouldContain((TokenKind.Parameter, "$1"));
        significant.ShouldContain((TokenKind.Parameter, ":name"));
        significant.ShouldContain((TokenKind.Parameter, "?"));
        significant.ShouldContain((TokenKind.Parameter, "@param"));
        significant.ShouldContain((TokenKind.Variable, "${var}"));
        significant.ShouldContain((TokenKind.String, "U&'d\\0061t'"));
        significant.ShouldContain((TokenKind.QuotedIdentifier, "u&\"x\""));
        significant.ShouldContain((TokenKind.String, "B'101'"));
        significant.ShouldContain((TokenKind.String, "X'1F'"));
        significant.ShouldContain((TokenKind.String, "N'n'"));
        significant.ShouldContain((TokenKind.Identifier, "t"));
        SqlLexer.Significant(sql, Dialects.Pg).ShouldAllBe(t => !t.IsTrivia);
    }

    [Fact]
    public void Handles_unterminated_and_odd_input()
    {
        SqlLexer.Tokenize("'open", Dialects.Pg).Single().Unterminated.ShouldBeTrue();
        SqlLexer.Tokenize("\"open", Dialects.Pg).Single().Unterminated.ShouldBeTrue();
        SqlLexer.Tokenize("$$ open", Dialects.Pg).Single().Unterminated.ShouldBeTrue();
        SqlLexer.Tokenize("/* open", Dialects.Pg).Single().Unterminated.ShouldBeTrue();
        SqlLexer.Tokenize("e'\\", Dialects.Pg).Single().Unterminated.ShouldBeTrue();
        Lex("${unclosed").ShouldBe([(TokenKind.Unknown, "$"), (TokenKind.Punctuation, "{"), (TokenKind.Identifier, "unclosed")]);
        Lex("$ x").First().Kind.ShouldBe(TokenKind.Unknown);
        Lex("a::b").ShouldBe([(TokenKind.Identifier, "a"), (TokenKind.Operator, "::"), (TokenKind.Identifier, "b")]);
        Lex("x ?| y").ShouldContain((TokenKind.Operator, "?|"));
        Lex("'it''s'").Single().ShouldBe((TokenKind.String, "'it''s'"));
        Lex("\"a\"\"b\"").Single().ShouldBe((TokenKind.QuotedIdentifier, "\"a\"\"b\""));
        Lex("1..2").ShouldBe([(TokenKind.Number, "1"), (TokenKind.Punctuation, "."), (TokenKind.Punctuation, "."), (TokenKind.Number, "2")]);
        Lex("1e+5 2e 3E-2").Select(t => t.Item2).ShouldBe(["1e+5", "2", "e", "3E-2"]);
        Lex("0o17 0b101 1_000").Select(t => t.Item2).ShouldBe(["0o17", "0b101", "1_000"]);
        Lex("€").Single().Kind.ShouldBe(TokenKind.Unknown);
        Lex("U&x").First().ShouldBe((TokenKind.Identifier, "U"));
        Lex("a.b").Select(t => t.Kind).ShouldBe([TokenKind.Identifier, TokenKind.Punctuation, TokenKind.Identifier]);
        Lex("0XFF 0O7 0B1 1.").Select(t => t.Text).ShouldBe(["0XFF", "0O7", "0B1", "1."]);
        Lex(".5").Single().ShouldBe((TokenKind.Number, ".5"));
        Lex("0").Single().ShouldBe((TokenKind.Number, "0"));
        Lex("$2 $3").Select(t => t.Kind).ShouldBe([TokenKind.Parameter, TokenKind.Parameter]);
        Lex("/* a /* b */").Single().Kind.ShouldBe(TokenKind.BlockComment);
        SqlLexer.DollarTag("$1$", 0).ShouldBeNull();
        SqlLexer.DollarTag("$abc", 0).ShouldBeNull();
        SqlLexer.DollarTag("$t$", 0).ShouldBe("$t$");
        var token = SqlLexer.Tokenize("select", Dialects.Pg)[0];
        token.Is("SELECT").ShouldBeTrue();
        token.Is("from").ShouldBeFalse();
        token.IsSymbol("select").ShouldBeFalse();
        token.End.ShouldBe(6);
        Should.Throw<ArgumentNullException>(() => SqlLexer.Tokenize(null!, Dialects.Pg));
        Should.Throw<ArgumentNullException>(() => SqlLexer.Tokenize("x", null!));
    }

    [Fact]
    public void Follows_other_dialects_rules()
    {
        Lex("# hash comment\nselect `a``b` from t where s = 'x\\'y'", Dialects.MySqlLike).ShouldBe(
        [
            (TokenKind.LineComment, "# hash comment"), (TokenKind.Keyword, "select"), (TokenKind.QuotedIdentifier, "`a``b`"),
            (TokenKind.Keyword, "from"), (TokenKind.Identifier, "t"), (TokenKind.Keyword, "where"), (TokenKind.Identifier, "s"),
            (TokenKind.Operator, "="), (TokenKind.String, "'x\\'y'"),
        ]);
        Lex("/* a /* b */ c */", Dialects.MySqlLike).First().ShouldBe((TokenKind.BlockComment, "/* a /* b */"), "no nesting outside PostgreSQL");
        Lex("$$x$$", Dialects.MySqlLike).First().Kind.ShouldBe(TokenKind.Unknown);
        Lex("\"double\"", Dialects.MySqlLike).Single().Kind.ShouldBe(TokenKind.QuotedIdentifier);
        Lex("$1", Dialects.MySqlLike).Single().ShouldBe((TokenKind.Parameter, "$1"));
        Lex("E'a\\'b'", Dialects.MySqlLike).Single().ShouldBe((TokenKind.String, "E'a\\'b'"));
    }
}

public class SplitterTests
{
    [Fact]
    [Feature("EXEC-0099")]
    public void Block_markers_send_their_lines_as_one_statement()
    {
        const string sql = "select 1;\n-- @block\ncreate table t (a int);\ninsert into t values (1);\n--@EndBlock\nselect 2;\n-- @endblock\n-- @block\nselect 3; select 4;";
        var statements = ScriptSplitter.Split(sql, Dialects.Pg);
        statements.Select(s => s.Text).ShouldBe(["select 1", "create table t (a int);\ninsert into t values (1);", "select 2", "select 3; select 4;"]);
        statements[1].Line.ShouldBe(3);
        ScriptSplitter.Split("-- @other\nselect 1", Dialects.Pg).Single().Text.ShouldBe("select 1");
    }

    [Fact]
    [Feature("EXEC-0016", "EXEC-0161", "EXEC-0153")]
    public void Splits_on_semicolons_outside_strings_comments_and_dollar_quotes()
    {
        const string script = """
            SELECT 1;  -- first; not a split
            SELECT ';' AS semi, $$ ; $$;
            CREATE FUNCTION f() RETURNS int LANGUAGE plpgsql AS $body$
            BEGIN
              RETURN 1;
            END
            $body$;

            /* block ; comment */ SELECT 2
            """;
        var statements = ScriptSplitter.Split(script, Dialects.Pg);
        statements.Select(s => s.Text).ShouldBe(
        [
            "SELECT 1",
            "SELECT ';' AS semi, $$ ; $$",
            "CREATE FUNCTION f() RETURNS int LANGUAGE plpgsql AS $body$\nBEGIN\n  RETURN 1;\nEND\n$body$",
            "SELECT 2",
        ]);
        statements[2].Line.ShouldBe(3);
        statements[1].LeadingComment.ShouldBeNull("the comment trails the first statement");
        statements[3].LeadingComment.ShouldBe("block ; comment");
        statements[0].IsClientCommand.ShouldBeFalse();
        ScriptSplitter.Split(";;  ;", Dialects.Pg).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => ScriptSplitter.Split(null!, Dialects.Pg));
        Should.Throw<ArgumentNullException>(() => ScriptSplitter.Split("x", null!));
    }

    [Fact]
    [Feature("EXEC-0053")]
    public void Keeps_the_comment_above_a_statement_for_result_titles()
    {
        var statements = ScriptSplitter.Split("-- Orders this month\n# not a comment in PostgreSQL\nSELECT 1;\n\n-- Top customers\n-- by revenue\nSELECT 2;", Dialects.Pg);
        statements[^1].LeadingComment.ShouldBe("Top customers\nby revenue");
        ScriptSplitter.Split("-- Revenue\nSELECT 1;", Dialects.MySqlLike).Single().LeadingComment.ShouldBe("Revenue");
        ScriptSplitter.Split("# Hash title\nSELECT 1;", Dialects.MySqlLike).Single().LeadingComment.ShouldBe("Hash title");
    }

    [Fact]
    public void Keeps_begin_atomic_bodies_whole()
    {
        const string script = """
            CREATE FUNCTION add(a int, b int) RETURNS int LANGUAGE sql
            BEGIN ATOMIC
              SELECT CASE WHEN a > 0 THEN a ELSE 0 END + b;
              SELECT 1;
            END;
            SELECT add(1, 2);
            BEGIN;
            COMMIT;
            """;
        ScriptSplitter.Split(script, Dialects.Pg).Select(s => s.Text.Split('\n')[0]).ShouldBe(
            ["CREATE FUNCTION add(a int, b int) RETURNS int LANGUAGE sql", "SELECT add(1, 2)", "BEGIN", "COMMIT"]);
    }

    [Fact]
    [Feature("EXEC-0087", "EXEC-0120", "EXEC-0017")]
    public void Honours_delimiter_commands_batch_separators_and_procedural_blocks()
    {
        const string mysql = """
            DELIMITER //
            CREATE PROCEDURE p() BEGIN DECLARE x INT; IF x THEN SELECT 1; END IF; LOOP SELECT 2; END LOOP; END //
            DELIMITER ;
            SELECT 3;
            DELIMITER
            """;
        ScriptSplitter.Split(mysql, Dialects.MySqlLike).Select(s => s.Text).ShouldBe(
            ["CREATE PROCEDURE p() BEGIN DECLARE x INT; IF x THEN SELECT 1; END IF; LOOP SELECT 2; END LOOP; END", "SELECT 3"]);
        ScriptSplitter.Split("BEGIN select 1; end; select 2;", Dialects.MySqlLike).Select(s => s.Text).ShouldBe(["BEGIN select 1; end", "select 2"],
            "a block that starts the statement is still a block in procedural dialects");
        ScriptSplitter.Split("CREATE PROCEDURE p() BEGIN IF x THEN SELECT IF(a, 1, 2); END IF; lbl: LOOP SELECT 1; END LOOP; WHILE y DO SET a = 1; END WHILE; SELECT CASE WHEN a THEN 1 END; END; SELECT 9;", Dialects.MySqlLike)
            .Select(s => s.Text[..Math.Min(8, s.Text.Length)]).ShouldBe(["CREATE P", "SELECT 9"], "blocks with END IF/LOOP/WHILE and CASE stay whole");
        ScriptSplitter.Split("BEGIN; select 1; COMMIT; BEGIN WORK; BEGIN TRANSACTION;", Dialects.MySqlLike).Select(s => s.Text).ShouldBe(["BEGIN", "select 1", "COMMIT", "BEGIN WORK", "BEGIN TRANSACTION"]);

        const string tsql = "SELECT 1; SELECT 2\nGO\nSELECT 3\n  go  \n";
        ScriptSplitter.Split(tsql, Dialects.Pg, new SplitOptions { BatchSeparator = "GO" }).Select(s => s.Text).ShouldBe(["SELECT 1; SELECT 2", "SELECT 3"]);
        ScriptSplitter.Split("SELECT go_column FROM t", Dialects.Pg, new SplitOptions { BatchSeparator = "GO" }).Single().Text.ShouldBe("SELECT go_column FROM t");

        ScriptSplitter.Split("DELIMITER //\nSELECT 1//", Dialects.Pg, new SplitOptions { AllowDelimiterCommand = false }).Single().Text.ShouldBe("DELIMITER //\nSELECT 1//");
        ScriptSplitter.Split("select 1 $$ select 2 $$", Dialects.MySqlLike, new SplitOptions { Delimiter = "$$" }).Select(s => s.Text).ShouldBe(["select 1", "select 2"]);
    }

    [Fact]
    [Feature("EXEC-0090")]
    public void The_mysql_clients_source_lines_include_files_on_mysql_only()
    {
        var statements = ScriptSplitter.Split("source setup.sql\nSELECT 1;\n\\. 'more data.sql';\nSOURCE  x.sql ;", Dialects.MySqlLike);
        statements.Select(s => (s.ClientCommand, s.Arguments)).ShouldBe([("include", "setup.sql"), (null, string.Empty), ("include", "'more data.sql'"), ("include", "x.sql")]);
        ScriptSplitter.Split("source setup.sql", Dialects.Pg).Single().IsClientCommand.ShouldBeFalse("PostgreSQL has no source command");
    }

    [Fact]
    [Feature("EXEC-0088", "EXEC-0081")]
    public void Recognises_client_commands()
    {
        const string script = "@set limit = 10\nSELECT * FROM t LIMIT ${limit};\n  @include other.sql\n\\echo done\n@@version is not a command;\n@ alone;";
        var statements = ScriptSplitter.Split(script, Dialects.Pg);
        statements[0].ClientCommand.ShouldBe("set");
        statements[0].Arguments.ShouldBe("limit = 10");
        statements[1].Text.ShouldBe("SELECT * FROM t LIMIT ${limit}");
        statements[2].ClientCommand.ShouldBe("include");
        statements[2].Arguments.ShouldBe("other.sql");
        statements[3].ClientCommand.ShouldBe("echo");
        statements[4].IsClientCommand.ShouldBeFalse();
        statements[5].IsClientCommand.ShouldBeFalse();
        ScriptSplitter.Split("\\echo x", Dialects.Pg, new SplitOptions { PsqlCommands = false }).Single().IsClientCommand.ShouldBeFalse();
        ScriptSplitter.Split("@set a = 1", Dialects.Pg, new SplitOptions { ClientCommandPrefix = "" }).Single().IsClientCommand.ShouldBeFalse();
        ScriptSplitter.Split("@my_cmd2 args", Dialects.Pg).Single().ClientCommand.ShouldBe("my_cmd2");
        var bare = ScriptSplitter.Split("@echo", Dialects.Pg).Single();
        bare.ClientCommand.ShouldBe("echo");
        bare.Arguments.ShouldBeEmpty();
        ScriptSplitter.Split("\\echo hi", Dialects.Pg, new SplitOptions { ClientCommandPrefix = "" }).Single().ClientCommand.ShouldBe("echo");
        ScriptSplitter.Split("\\echo hi", Dialects.Pg, new SplitOptions { ClientCommandPrefix = "", PsqlCommands = false }).Single().IsClientCommand.ShouldBeFalse();
    }

    [Fact]
    [Feature("EXEC-0101")]
    public void Strips_comments_when_asked()
    {
        ScriptSplitter.Split("SELECT 1 -- note\n, /* c */ 2;", Dialects.Pg, new SplitOptions { StripComments = true }).Single().Text.ShouldBe("SELECT 1  \n,   2");
    }

    [Fact]
    [Feature("EXEC-0014", "EXEC-0015", "EDIT-0115")]
    public void Finds_the_statement_at_the_caret()
    {
        const string script = "SELECT 1;\n\nSELECT 2;   \n";
        ScriptSplitter.StatementAt(script, 3, Dialects.Pg)!.Text.ShouldBe("SELECT 1");
        ScriptSplitter.StatementAt(script, script.IndexOf("2", StringComparison.Ordinal), Dialects.Pg)!.Text.ShouldBe("SELECT 2");
        ScriptSplitter.StatementAt(script, script.Length, Dialects.Pg)!.Text.ShouldBe("SELECT 2", "after the last statement: the one before");
        ScriptSplitter.StatementAt(script, 10, Dialects.Pg)!.Text.ShouldBe("SELECT 1", "on the blank line between: the one before");
        ScriptSplitter.StatementAt("   SELECT 9", 0, Dialects.Pg)!.Text.ShouldBe("SELECT 9", "before the first statement: the first one");
        ScriptSplitter.StatementAt("", 0, Dialects.Pg).ShouldBeNull();
        ScriptSplitter.StatementAt(script, 999, Dialects.Pg)!.Text.ShouldBe("SELECT 2");
        Should.Throw<ArgumentNullException>(() => ScriptSplitter.StatementAt(null!, 0, Dialects.Pg));

        const string noSemicolons = "select a\nfrom t\n\nselect b\nfrom u;\n\n";
        ScriptSplitter.StatementAt(noSemicolons, 3, Dialects.Pg, CaretStatementMode.BlankLines)!.Text.ShouldBe("select a\nfrom t");
        var second = ScriptSplitter.StatementAt(noSemicolons, noSemicolons.IndexOf("from u", StringComparison.Ordinal), Dialects.Pg, CaretStatementMode.BlankLines)!;
        second.Text.ShouldBe("select b\nfrom u");
        second.Line.ShouldBe(4);
        ScriptSplitter.StatementAt(noSemicolons, noSemicolons.Length, Dialects.Pg, CaretStatementMode.BlankLines)!.Text.ShouldBe("select b\nfrom u");
        ScriptSplitter.StatementAt("\n\n", 1, Dialects.Pg, CaretStatementMode.BlankLines).ShouldBeNull();
        ScriptSplitter.StatementAt("select 1\nfrom t", 2, Dialects.Pg, CaretStatementMode.BlankLines)!.Text.ShouldBe("select 1\nfrom t");
        ScriptSplitter.LineOf("a\nb", 99).ShouldBe(2);
    }
}

public class AnalyzerTests
{
    private static StatementInfo A(string sql) => StatementAnalyzer.Analyze(sql, Dialects.Pg);

    [Theory]
    [InlineData("SELECT 1", StatementKind.Query)]
    [InlineData("  (SELECT 1)", StatementKind.Query)]
    [InlineData("VALUES (1)", StatementKind.Query)]
    [InlineData("SHOW work_mem", StatementKind.Query)]
    [InlineData("EXPLAIN SELECT 1", StatementKind.Query)]
    [InlineData("EXPLAIN (ANALYZE) DELETE FROM t", StatementKind.Other)]
    [InlineData("SELECT * INTO copy FROM t", StatementKind.DataChange)]
    [InlineData("INSERT INTO t VALUES (1)", StatementKind.DataChange)]
    [InlineData("COPY t FROM STDIN", StatementKind.DataChange)]
    [InlineData("COPY t TO STDOUT", StatementKind.Query)]
    [InlineData("CREATE TABLE t (a int)", StatementKind.Structure)]
    [InlineData("GRANT SELECT ON t TO r", StatementKind.Structure)]
    [InlineData("BEGIN", StatementKind.Transaction)]
    [InlineData("PREPARE TRANSACTION 'x'", StatementKind.Transaction)]
    [InlineData("PREPARE q AS SELECT 1", StatementKind.Other)]
    [InlineData("SET search_path = a", StatementKind.Other)]
    [InlineData("WITH x AS (SELECT 1) SELECT * FROM x", StatementKind.Query)]
    [InlineData("WITH d AS (DELETE FROM t RETURNING *) SELECT * FROM d", StatementKind.DataChange)]
    [InlineData("WITH x AS (SELECT 1) INSERT INTO t SELECT * FROM x", StatementKind.DataChange)]
    [InlineData("WITH x", StatementKind.Other)]
    [InlineData("WITH d AS (DELETE FROM t RETURNING *) INSERT INTO u SELECT * FROM d", StatementKind.DataChange)]
    [InlineData("WITH a AS (SELECT (1)) SELECT * FROM a", StatementKind.Query)]
    [InlineData("-- nothing", StatementKind.Empty)]
    public void Classifies_statements(string sql, StatementKind kind) => A(sql).Kind.ShouldBe(kind);

    [Fact]
    [Feature("EXEC-0021", "EXEC-0072", "EXEC-0077", "ADMN-0042", "ADMN-0146", "ADMN-0152", "ADMN-0016")]
    public void Finds_dangerous_statements()
    {
        A("DELETE FROM orders").Dangers.ShouldBe([Danger.NoWhere]);
        A("DELETE FROM orders").Target.ShouldBe("orders");
        A("UPDATE ONLY sales.orders SET x = 1").Dangers.ShouldBe([Danger.NoWhere]);
        A("UPDATE ONLY sales.orders SET x = 1").Target.ShouldBe("sales.orders");
        A("DELETE FROM t WHERE true").Dangers.ShouldBe([Danger.AlwaysTrueWhere]);
        A("DELETE FROM t WHERE 1 = 1").Dangers.ShouldBe([Danger.AlwaysTrueWhere]);
        A("UPDATE t SET a = 1 WHERE id = id RETURNING *").Dangers.ShouldBe([Danger.AlwaysTrueWhere]);
        A("DELETE FROM t WHERE NOT FALSE").Dangers.ShouldBe([Danger.AlwaysTrueWhere]);
        A("DELETE FROM t WHERE 1").Dangers.ShouldBe([Danger.AlwaysTrueWhere]);
        A("DELETE FROM t WHERE 0").IsDangerous.ShouldBeFalse();
        A("DELETE FROM t WHERE id = 1").IsDangerous.ShouldBeFalse();
        A("DELETE FROM t WHERE NOT active").IsDangerous.ShouldBeFalse();
        A("DELETE FROM t WHERE CURRENT OF c").IsDangerous.ShouldBeFalse();
        A("UPDATE t SET current = 1").Dangers.ShouldBe([Danger.NoWhere], "a column named current is not WHERE CURRENT OF");
        A("DELETE FROM t WHERE current").IsDangerous.ShouldBeFalse();
        A("DELETE FROM t WHERE active").IsDangerous.ShouldBeFalse();
        A("TRUNCATE 123").Target.ShouldBeNull();
        A("DELETE FROM a.123").Target.ShouldBe("a");
        A("DELETE FROM a.\"B\".order").Target.ShouldBe("a.\"B\".order");
        A("DELETE t").Target.ShouldBeNull();
        A("DELETE FROM").Target.ShouldBeNull();
        A("DROP TABLE IF EXISTS a.b").Target.ShouldBe("a.b");
        A("DROP TABLE x").Dangers.ShouldBe([Danger.Drop]);
        A("DROP INDEX i").Target.ShouldBeNull();
        A("TRUNCATE TABLE t").Dangers.ShouldBe([Danger.Truncate]);
        A("TRUNCATE t").Target.ShouldBe("t");
        A("ALTER TABLE t DROP COLUMN c").Dangers.ShouldBe([Danger.AlterDrop]);
        A("ALTER TABLE t ADD COLUMN c int").IsDangerous.ShouldBeFalse();
        A("INSERT INTO \"Orders\" VALUES (1)").Target.ShouldBe("\"Orders\"");
        A("MERGE INTO t USING s ON true WHEN MATCHED THEN DELETE").Target.ShouldBe("t");
        A("INSERT").Target.ShouldBeNull();
        A("UPDATE t SET a = 1").Modifies.ShouldBeTrue();
        A("SELECT 1").Modifies.ShouldBeFalse();
        A("SELECT 1").Verb.ShouldBe("select");
        Should.Throw<ArgumentNullException>(() => StatementAnalyzer.Analyze(null!, Dialects.Pg));
        Should.Throw<ArgumentNullException>(() => StatementAnalyzer.Analyze("x", null!));
    }
}

public class ParameterTests
{
    [Fact]
    [Feature("EXEC-0023", "EXEC-0007", "EXEC-0109")]
    public void Finds_positional_and_named_markers()
    {
        var markers = Parameters.Find("SELECT ?, $2, :name, @other, ?, a::int, ':quoted' FROM t", Dialects.Pg);
        markers.Select(m => m.Name).ShouldBe(["1", "2", "name", "2"]);
        markers.Where(m => m.IsPositional).Count().ShouldBe(3);
        Parameters.Names(markers).ShouldBe(["1", "2", "name"]);
        Parameters.Find("SELECT @a, :b", Dialects.Pg, new ParameterStyle { At = true, Colon = false }).Select(m => m.Name).ShouldBe(["a"]);
        Parameters.Find("SELECT ?, $1", Dialects.Pg, new ParameterStyle { QuestionMark = false, Dollar = false }).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => Parameters.Find(null!, Dialects.Pg));
        Should.Throw<ArgumentNullException>(() => Parameters.Find("x", null!));
        Should.Throw<ArgumentNullException>(() => Parameters.Names(null!));
    }

    [Fact]
    [Feature("EXEC-0024", "EXEC-0025")]
    public void Supports_custom_patterns_and_markers_inside_strings()
    {
        var style = new ParameterStyle { CustomPatterns = [@"#\{(\w+)\}", @"%%\w+%%"], InsideStrings = true, At = true };
        var sql = "SELECT * FROM t WHERE a = #{id} AND b LIKE '%:term%' AND c = '@who' AND d = %%raw%% AND e = :name";
        var markers = Parameters.Find(sql, Dialects.Pg, style);
        markers.Select(m => (m.Name, m.InString)).ShouldBe([("id", false), ("term", true), ("who", true), ("%%raw%%", false), ("name", false)]);
        Parameters.Find("SELECT ':a'", Dialects.Pg, new ParameterStyle { InsideStrings = true, Colon = false }).ShouldBeEmpty();
        Parameters.Find("SELECT :x", Dialects.Pg, new ParameterStyle { CustomPatterns = [":x"] }).Count.ShouldBe(1, "overlapping custom matches are ignored");
    }

    /// <summary>A value whose text is null.</summary>
    private sealed class Textless
    {
        public override string? ToString() => null;
    }

    [Fact]
    [Feature("EXEC-0022", "EXEC-0026", "EXEC-0121")]
    public void Binds_and_inlines_values_including_lists()
    {
        const string sql = "SELECT * FROM t WHERE id = :id AND tag IN :tags AND note LIKE '%:term%' AND x = :id";
        var markers = Parameters.Find(sql, Dialects.Pg, new ParameterStyle { InsideStrings = true });
        var values = new Dictionary<string, object?> { ["id"] = 7, ["tags"] = new[] { "a", "b" }, ["term"] = "it's" };
        var (bound, parameters) = Parameters.Bind(sql, markers, values, i => "$" + i);
        bound.ShouldBe("SELECT * FROM t WHERE id = $1 AND tag IN ($2, $3) AND note LIKE '%it''s%' AND x = $4");
        parameters.Select(p => p.Value).ShouldBe([7, "a", "b", 7]);
        Parameters.Inline(sql, markers, values, Dialects.Pg).ShouldBe("SELECT * FROM t WHERE id = 7 AND tag IN ('a', 'b') AND note LIKE '%it''s%' AND x = 7");
        Parameters.Inline("SELECT :b", Parameters.Find("SELECT :b", Dialects.Pg), new Dictionary<string, object?> { ["b"] = new byte[] { 1 } }, Dialects.Pg).ShouldBe("SELECT '\\x01'::bytea");
        var nullInString = Parameters.Find("SELECT ':n'", Dialects.Pg, new ParameterStyle { InsideStrings = true });
        Parameters.Inline("SELECT ':n'", nullInString, new Dictionary<string, object?> { ["n"] = null }, Dialects.Pg).ShouldBe("SELECT ''");
        Parameters.Bind("SELECT ':n'", nullInString, new Dictionary<string, object?> { ["n"] = null }, i => "?").Sql.ShouldBe("SELECT ''");
        Parameters.Inline("SELECT ':n'", nullInString, new Dictionary<string, object?> { ["n"] = new Textless() }, Dialects.Pg).ShouldBe("SELECT ''", "a value without text");
        Parameters.Bind("SELECT ':n'", nullInString, new Dictionary<string, object?> { ["n"] = new Textless() }, i => "?").Sql.ShouldBe("SELECT ''");
        Should.Throw<KeyNotFoundException>(() => Parameters.Bind(sql, markers, new Dictionary<string, object?>(), i => "?"));
        Should.Throw<ArgumentNullException>(() => Parameters.Bind(null!, markers, values, i => "?"));
        Should.Throw<ArgumentNullException>(() => Parameters.Bind(sql, null!, values, i => "?"));
        Should.Throw<ArgumentNullException>(() => Parameters.Bind(sql, markers, null!, i => "?"));
        Should.Throw<ArgumentNullException>(() => Parameters.Bind(sql, markers, values, null!));
        Should.Throw<ArgumentNullException>(() => Parameters.Inline(sql, markers, values, null!));
        Should.Throw<ArgumentNullException>(() => Parameters.Inline(sql, markers, null!, Dialects.Pg));
    }

    [Fact]
    [Feature("EXEC-0108", "EXEC-0082")]
    public void Script_variables_set_and_expand()
    {
        var variables = new ScriptVariables();
        var changes = 0;
        variables.Changed += (_, _) => changes++;
        variables.Set("limit = 10");
        variables.Set("name = 'Ann Lee'");
        variables.Set("q=\"x\"");
        variables["limit"].ShouldBe("10");
        variables["NAME"].ShouldBe("Ann Lee");
        variables["q"].ShouldBe("x");
        variables.All.Count.ShouldBe(3);
        variables.Expand("SELECT * FROM t LIMIT ${limit} -- ${limit}\n/* ${limit} */ WHERE n = '${name}' AND m = ${missing}", Dialects.Pg)
            .ShouldBe("SELECT * FROM t LIMIT 10 -- ${limit}\n/* ${limit} */ WHERE n = 'Ann Lee' AND m = ${missing}");
        variables.Expand("SELECT '${missing} and ${limit}'", Dialects.Pg).ShouldBe("SELECT '${missing} and 10'");
        variables.Expand("no variables", Dialects.Pg).ShouldBe("no variables");
        variables["limit"] = null;
        variables["limit"].ShouldBeNull();
        changes.ShouldBe(4);
        Should.Throw<FormatException>(() => variables.Set("novalue"));
        Should.Throw<FormatException>(() => variables.Set("= 1"));
        Should.Throw<ArgumentNullException>(() => variables.Set(null!));
        Should.Throw<ArgumentNullException>(() => variables.Expand(null!, Dialects.Pg));
        Should.Throw<ArgumentNullException>(() => variables.Expand("x", null!));
        variables.Set("v = '");
        variables["v"].ShouldBe("'");
        variables.Set("w = aba");
        variables["w"].ShouldBe("aba");
        new ScriptVariables().Set("quiet = 1");
    }
}
