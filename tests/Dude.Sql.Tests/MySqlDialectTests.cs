using Dude.Drivers.MySql;
using Dude.Sdk.Dialects;
using Dude.Sdk.Metadata;
using Dude.Sdk.Servers;
using Dude.Sql.Analysis;
using Dude.Sql.Completion;
using Dude.Sql.Editing;
using Dude.Sql.Formatting;
using Dude.Sql.Lexing;
using Dude.Sql.Scripts;

namespace Dude.Sql.Tests;

/// <summary>MySQL and MariaDB dialects (with a session's product, version and sql_mode) for the tests.</summary>
internal static class MySqlDialects
{
    public static SqlDialect Any => MySqlDialect.Instance;

    public static SqlDialect MySql(string version = "8.4.3", string sqlMode = "ONLY_FULL_GROUP_BY,STRICT_TRANS_TABLES") => For("MySQL", version, sqlMode);

    public static SqlDialect MariaDb(string version = "11.8.2", string sqlMode = "STRICT_TRANS_TABLES") => For("MariaDB", version, sqlMode);

    public static SqlDialect For(string product, string version, string sqlMode) =>
        MySqlDialect.Instance.ForServer(new ServerProfile
        {
            Product = product,
            Version = ServerProfile.ParseVersion(version),
            Settings = new Dictionary<string, string> { ["sql_mode"] = sqlMode },
        });
}

public class MySqlLexerTests
{
    private static List<(TokenKind Kind, string Text)> Lex(string sql, SqlDialect? dialect = null) =>
        [.. SqlLexer.Tokenize(sql, dialect ?? MySqlDialects.Any).Where(t => t.Kind != TokenKind.Whitespace).Select(t => (t.Kind, t.Text))];

    [Fact]
    [Feature("EDIT-0145")]
    public void Reads_mysql_literals_quotes_comments_and_variables()
    {
        const string sql = "SELECT `a``b`, \"dq \\\" \"\"x\", 'it\\'s', N'n', X'1F', b'101', 0x1F, 0b11, _utf8mb4'ü', _binary 0x41, @v, @'q v', @`b`, @\"d\", @@global.max_connections, @@sql_mode, @x := 1 # hash\n-- dash\n1--1 \\G";
        var tokens = SqlLexer.Tokenize(sql, MySqlDialects.Any);
        string.Concat(tokens.Select(t => t.Text)).ShouldBe(sql);
        var lexed = Lex(sql);
        lexed.ShouldContain((TokenKind.QuotedIdentifier, "`a``b`"));
        lexed.ShouldContain((TokenKind.String, "\"dq \\\" \"\"x\""));
        lexed.ShouldContain((TokenKind.String, "'it\\'s'"));
        lexed.ShouldContain((TokenKind.String, "N'n'"));
        lexed.ShouldContain((TokenKind.String, "X'1F'"));
        lexed.ShouldContain((TokenKind.String, "b'101'"));
        lexed.ShouldContain((TokenKind.Number, "0x1F"));
        lexed.ShouldContain((TokenKind.Number, "0b11"));
        lexed.ShouldContain((TokenKind.String, "_utf8mb4'ü'"));
        lexed.ShouldContain((TokenKind.Keyword, "_binary"));
        lexed.ShouldContain((TokenKind.ServerVariable, "@v"));
        lexed.ShouldContain((TokenKind.ServerVariable, "@'q v'"));
        lexed.ShouldContain((TokenKind.ServerVariable, "@`b`"));
        lexed.ShouldContain((TokenKind.ServerVariable, "@\"d\""));
        lexed.ShouldContain((TokenKind.ServerVariable, "@@global.max_connections"));
        lexed.ShouldContain((TokenKind.ServerVariable, "@@sql_mode"));
        lexed.ShouldContain((TokenKind.Operator, ":="));
        lexed.ShouldContain((TokenKind.LineComment, "# hash"));
        lexed.ShouldContain((TokenKind.LineComment, "-- dash"));
        lexed.ShouldContain((TokenKind.Operator, "--"), "\"--\" without a space after it is two minus signs");
        lexed.ShouldContain((TokenKind.Punctuation, "\\G"));
        Lex("SELECT 1 --").Last().ShouldBe((TokenKind.LineComment, "--"), "\"--\" at the end is a comment");
        Lex("@ ").Single().ShouldBe((TokenKind.Operator, "@"));
        Lex("SELECT @").Last().ShouldBe((TokenKind.Operator, "@"));
        Lex("@@a$b.c @x$y").Select(t => t.Text).ShouldBe(["@@a$b.c", "@x$y"]);
        Lex("@@").Single().ShouldBe((TokenKind.ServerVariable, "@@"), "a system variable being typed");
        Lex("@'open").Single().ShouldBe((TokenKind.ServerVariable, "@'open"));
        SqlLexer.Tokenize("@'open", MySqlDialects.Any).Single().Unterminated.ShouldBeTrue();
        Lex("_utf8mb4\"x\"").Single().Kind.ShouldBe(TokenKind.String);
        Lex("_nocharset'x'").Select(t => t.Kind).ShouldBe([TokenKind.Identifier, TokenKind.String]);
        Lex("_latin1").Single().ShouldBe((TokenKind.Keyword, "_latin1"));
        Lex("\\gx").Select(t => t.Kind).ShouldBe([TokenKind.Unknown, TokenKind.Identifier], "\\g only ends a statement on its own");
    }

    [Fact]
    [Feature("EDIT-0145")]
    public void Follows_the_sessions_sql_mode()
    {
        var ansi = MySqlDialects.MySql(sqlMode: "ANSI_QUOTES,NO_BACKSLASH_ESCAPES");
        Lex("SELECT \"Name\" FROM t", ansi).ShouldContain((TokenKind.QuotedIdentifier, "\"Name\""));
        Lex("SELECT 'a\\' FROM t", ansi).ShouldContain((TokenKind.String, "'a\\'"), "a backslash is plain text with NO_BACKSLASH_ESCAPES");
        Lex("@\"v\"", ansi).Single().ShouldBe((TokenKind.ServerVariable, "@\"v\""));
        Lex("_utf8mb4\"x\"", ansi).First().ShouldBe((TokenKind.Keyword, "_utf8mb4"));
        ansi.StringLiteral("a\\b").ShouldBe("'a\\b'");
        ansi.Modes.ShouldContain("ANSI_QUOTES");
        MySqlDialects.MySql().StringLiteral("a\\b").ShouldBe("'a\\\\b'");
        Lex("SELECT \"Name\"", MySqlDialects.MySql()).ShouldContain((TokenKind.String, "\"Name\""));
        MySqlDialect.Instance.ForServer(new ServerProfile { Product = "MySQL", Version = new Version(8, 0) }).Modes.ShouldBeEmpty();
    }

    [Fact]
    [Feature("CODE-0155")]
    public void Reads_executable_comments_as_code_when_the_server_runs_them()
    {
        static List<(TokenKind Kind, string Text)> Code(string sql, SqlDialect dialect) => [.. Lex(sql, dialect).Where(t => t.Kind != TokenKind.BlockComment)];

        var mysql = MySqlDialects.MySql("8.0.36");
        var maria = MySqlDialects.MariaDb("10.6.4");
        const string sql = "SELECT 1 /*!80013 + 2 */ /*!80040 + 3 */ /*M!100301 + 4 */ /*!50700 + 5 */ /*! + 6 */ /*!123 + 7 */";
        Code(sql, mysql).Select(t => t.Text).ShouldBe(["SELECT", "1", "+", "2", "+", "5", "+", "6", "123", "+", "7"]);
        Code(sql, maria).Select(t => t.Text).ShouldBe(["SELECT", "1", "+", "4", "+", "6", "123", "+", "7"], "MariaDB skips MySQL 5.7+ versions and runs /*M!");
        Code(sql, MySqlDialects.Any).Count(t => t.Text == "+").ShouldBe(6, "without a server every executable comment counts");
        Lex("/*!40101 SET x */", mysql).ShouldBe([(TokenKind.BlockComment, "/*!40101"), (TokenKind.Keyword, "SET"), (TokenKind.Identifier, "x"), (TokenKind.BlockComment, "*/")]);
        Lex("/*!40101 SET x", mysql).Last().ShouldBe((TokenKind.Identifier, "x"), "an unclosed executable comment runs to the end");
        Lex("/*M!100301 x */", mysql).Single().Kind.ShouldBe(TokenKind.BlockComment);
        Lex("/*M x */", mysql).Single().Kind.ShouldBe(TokenKind.BlockComment);
        Lex("/*!*/", mysql).ShouldBe([(TokenKind.BlockComment, "/*!"), (TokenKind.BlockComment, "*/")]);
        Lex("/*!50700 /* inner */ x */", mysql).Select(t => t.Text).ShouldBe(["/*!50700", "/* inner */", "x", "*/"]);
        Lex("/*!", MySqlDialects.Any).Single().ShouldBe((TokenKind.BlockComment, "/*!"));
        SqlLexer.IsExecutableOpener(SqlLexer.Tokenize("/* plain", MySqlDialects.Any).Single()).ShouldBeFalse();
        SqlLexer.IsExecutableOpener(SqlLexer.Tokenize("/*", MySqlDialects.Any).Single()).ShouldBeFalse();
        Lex("/*!40101 SET x */", Dialects.Pg).Single().Kind.ShouldBe(TokenKind.BlockComment, "PostgreSQL has no executable comments");
    }
}

public class MySqlScriptTests
{
    private static List<string> Texts(string script, SqlDialect? dialect = null) => [.. ScriptSplitter.Split(script, dialect ?? MySqlDialects.Any).Select(s => s.Text)];

    [Fact]
    [Feature("EDIT-0045", "EXEC-0125")]
    public void Splits_like_the_mysql_client()
    {
        const string script = """
            DELIMITER $$ -- routines below
            CREATE PROCEDURE p(IN n INT)
            BEGIN
              DECLARE i INT DEFAULT 0;
              lbl: REPEAT SET i = i + 1; UNTIL i >= n END REPEAT lbl;
              CASE n WHEN 1 THEN SELECT 'one'; ELSE SELECT 'many'; END CASE;
            END$$
            CREATE TRIGGER t BEFORE INSERT ON x FOR EACH ROW SET NEW.a = 1$$
            DELIMITER ;
            SELECT 1\G
            SELECT 2\g SELECT 3;
            BEGIN NOT ATOMIC SELECT 4; SELECT 5; END;
            /*!40101 SET NAMES utf8mb4 */;
            SELECT 'a;\G' AS `b;`;
            """;
        var statements = ScriptSplitter.Split(script, MySqlDialects.MariaDb());
        statements.Select(s => s.Text[..Math.Min(14, s.Text.Length)]).ShouldBe(
            ["CREATE PROCEDU", "CREATE TRIGGER", "SELECT 1", "SELECT 2", "SELECT 3", "BEGIN NOT ATOM", "/*!40101 SET N", "SELECT 'a;\\G' "]);
        statements[0].Text.ShouldEndWith("END CASE;\nEND");
        statements[2].Vertical.ShouldBeTrue();
        statements[3].Vertical.ShouldBeFalse();
        statements[6].Text.ShouldBe("/*!40101 SET NAMES utf8mb4 */");
        statements[6].LeadingComment.ShouldBeNull();
        Texts("DELIMITER //\nSELECT 1; SELECT 2//\nDELIMITER\nSELECT 3//").ShouldBe(["SELECT 1; SELECT 2", "SELECT 3"], "DELIMITER without a word keeps the delimiter");
        Texts("SELECT 1 /*!40101 , 2 */; SELECT 3", MySqlDialects.MySql()).ShouldBe(["SELECT 1 /*!40101 , 2 */", "SELECT 3"]);
        ScriptSplitter.Split("SELECT 1 # x\n;", MySqlDialects.Any, new SplitOptions { StripComments = true }).Single().Text.ShouldBe("SELECT 1");
        ScriptSplitter.Split("/*!40101 SET x = 1 */ /* note */;", MySqlDialects.Any, new SplitOptions { StripComments = true }).Single().Text.ShouldBe("/*!40101 SET x = 1 */");
        ScriptSplitter.Split("SELECT 1\\G", MySqlDialects.Any, new SplitOptions { BatchSeparator = "GO" }).Single().Text.ShouldBe("SELECT 1\\G", "batches end only at the separator");
        Texts("-- @block\nSELECT 1\\G\n-- @endblock").ShouldBe(["SELECT 1\\G"], "a marked block is sent whole");
        Texts("CREATE PROCEDURE p() BEGIN SELECT 1\\G END; SELECT 2;").ShouldBe(["CREATE PROCEDURE p() BEGIN SELECT 1\\G END", "SELECT 2"]);
    }

    [Fact]
    [Feature("EXEC-0128")]
    public void Classifies_mysql_statements()
    {
        StatementInfo A(string sql) => StatementAnalyzer.Analyze(sql, MySqlDialects.Any);
        A("REPLACE INTO t VALUES (1)").ShouldBe(new StatementInfo(StatementKind.DataChange, "replace") { Target = "t", Dangers = [] }, StatementInfoComparer());
        A("REPLACE INTO t VALUES (1)").Target.ShouldBe("t");
        A("LOAD DATA INFILE 'x' INTO TABLE t").Kind.ShouldBe(StatementKind.DataChange);
        A("SHOW TABLES").Kind.ShouldBe(StatementKind.Query);
        A("DESC t").Kind.ShouldBe(StatementKind.Query);
        A("SELECT a INTO @x FROM t").Kind.ShouldBe(StatementKind.Query, "INTO @variable only sets a variable");
        A("SELECT a INTO OUTFILE '/tmp/x' FROM t").Kind.ShouldBe(StatementKind.DataChange);
        A("SELECT a INTO").Kind.ShouldBe(StatementKind.DataChange);
        A("BEGIN NOT ATOMIC SELECT 1; END").Kind.ShouldBe(StatementKind.Other);
        A("BEGIN").Kind.ShouldBe(StatementKind.Transaction);
        A("START TRANSACTION").Kind.ShouldBe(StatementKind.Transaction);
        A("START").Kind.ShouldBe(StatementKind.Transaction);
        A("START REPLICA").Kind.ShouldBe(StatementKind.Other);
        A("XA START 'x'").Kind.ShouldBe(StatementKind.Transaction);
        A("/*!40101 SET NAMES utf8 */").Kind.ShouldBe(StatementKind.Other);
        A("/*!50003 CREATE*/ /*!50003 TRIGGER t BEFORE INSERT ON x FOR EACH ROW SET NEW.a = 1 */").Kind.ShouldBe(StatementKind.Structure);
        A("DROP TEMPORARY TABLE IF EXISTS tmp").Target.ShouldBe("tmp");
        A("DROP TEMPORARY TABLE tmp").Target.ShouldBe("tmp");
        A("DROP TEMPORARY").Target.ShouldBeNull();
        A("DROP DATABASE shop").Dangers.ShouldBe([Danger.Drop]);
        A("DELETE t1 FROM t1 JOIN t2 ON t1.id = t2.id").Dangers.ShouldBe([Danger.NoWhere]);
        A("UPDATE `t` SET a = 1 WHERE 1").Dangers.ShouldBe([Danger.AlwaysTrueWhere]);
        A("UPDATE `t` SET a = 1 WHERE 1").Target.ShouldBe("`t`");
        A("EXPLAIN ANALYZE SELECT 1").Kind.ShouldBe(StatementKind.Other);
    }

    private static IEqualityComparer<StatementInfo> StatementInfoComparer() => EqualityComparer<StatementInfo>.Create((a, b) => a!.Kind == b!.Kind && a.Verb == b.Verb && a.Target == b.Target, i => i.Kind.GetHashCode());

    [Fact]
    [Feature("EXEC-0017")]
    public void Leaves_user_variables_alone_and_binds_with_question_marks()
    {
        var markers = Parameters.Find("SET @a := ?; SELECT @a, @@sql_mode, :name, '%:in%'", MySqlDialects.Any, new ParameterStyle { At = true, InsideStrings = true });
        markers.Select(m => m.Name).ShouldBe(["1", "name", "in"], "@ variables are the server's, not parameters");
        var (sql, values) = Parameters.Bind("SELECT ? + :n", Parameters.Find("SELECT ? + :n", MySqlDialects.Any), new Dictionary<string, object?> { ["1"] = 1, ["n"] = 2 }, MySqlDialects.Any.ParameterPlaceholder);
        sql.ShouldBe("SELECT ? + ?");
        values.Count.ShouldBe(2);
        Dialects.Pg.ParameterPlaceholder(2).ShouldBe("$2");
        new ScriptVariables { ["t"] = "orders" }.Expand("SELECT @x FROM ${t}", MySqlDialects.Any).ShouldBe("SELECT @x FROM orders");
    }
}

public class MySqlFormatterTests
{
    [Fact]
    [Feature("EDIT-0139")]
    public void Formats_scripts_with_delimiters_and_routines()
    {
        const string script = "delimiter //\ncreate procedure p() begin select 1; select 2; end//\ndelimiter ;\nselect a, b from t where x = 1 and y = 2;\nselect 3\\G\ninsert into t (a) values (1) on duplicate key update a = values(a);";
        SqlFormatter.Format(script, MySqlDialects.Any).ShouldBe("""
            delimiter //
            CREATE PROCEDURE p() BEGIN SELECT 1; SELECT 2; END//

            delimiter ;
            SELECT a,
                b
            FROM t
            WHERE x = 1
                AND y = 2;

            SELECT 3\G

            INSERT INTO t (a)
            VALUES (1)
            ON DUPLICATE KEY UPDATE a = VALUES (a);

            """);
        SqlFormatter.Format("DELIMITER $$\nCREATE PROCEDURE p() BEGIN SELECT a$$x; end$$", MySqlDialects.Any).ShouldBe("DELIMITER $$\nCREATE PROCEDURE p() BEGIN SELECT a$$x; END$$\n");
        SqlFormatter.Format("/* c */ delimiter //", MySqlDialects.Any).ShouldBe("/* c */ delimiter //\n", "DELIMITER after a comment on its line is not the command");
        SqlFormatter.Format("/* c */delimiter //", MySqlDialects.Any).ShouldBe("/* c */delimiter //\n");
        SqlFormatter.Format("SELECT `a` FROM `t`;", MySqlDialects.Any).ShouldBe("SELECT `a`\nFROM `t`;\n");
        SqlFormatter.Format("select 1\\g select 2", MySqlDialects.Any).ShouldBe("SELECT 1\\g\n\nSELECT 2\n");
        SqlFormatter.Format("replace into t values (1);\n-- @formatter:off\nselect   1;\n-- @formatter:on\nselect 2", MySqlDialects.Any)
            .ShouldBe("REPLACE INTO t\nVALUES (1);\n-- @formatter:off\nselect   1;\n-- @formatter:on\n\nSELECT 2\n");
        SqlFormatter.Format("select 1 ;\n\n\nselect 2;", MySqlDialects.Any, new FormatOptions { BlankLineBetweenStatements = false }).ShouldBe("SELECT 1;\nSELECT 2;\n");
        SqlFormatter.Format("SELECT 'x//' //", MySqlDialects.Any).ShouldBe("SELECT 'x//' //\n", "the delimiter is ; until DELIMITER changes it");
        SqlFormatter.Format("x DELIMITER //", MySqlDialects.Any).ShouldBe("x DELIMITER //\n", "DELIMITER only counts at the start of a line");
        SqlFormatter.Format("DELIMITER", MySqlDialects.Any).ShouldBe("DELIMITER\n");
        SqlFormatter.Format("  DELIMITER $$\nSELECT 1$$", MySqlDialects.Any).ShouldBe("DELIMITER $$\nSELECT 1$$\n");
        SqlFormatter.Minify("/*!40101 SET NAMES utf8 */; SELECT 1 /* c */ /*!+1*/", MySqlDialects.Any).ShouldBe("/*!40101 SET NAMES utf8 */;SELECT 1 /*! + 1 */");
    }

    [Fact]
    [Feature("EDIT-0139")]
    public void Lays_out_compound_statements_when_the_style_asks()
    {
        var style = new FormatOptions { FormatProceduralBodies = true, ParametersOnePerLine = true };
        const string routine = "DELIMITER //\nCREATE DEFINER=`root`@`%` PROCEDURE p(IN a INT, OUT b INT)\nBEGIN\nDECLARE i INT DEFAULT 0;\nDECLARE CONTINUE HANDLER FOR NOT FOUND BEGIN\nSET b = 0;\nEND;\nIF a > 0 THEN\nSET b = 1;\nELSEIF a < 0 THEN\nSET b = -1;\nELSE\nSET b = 0;\nEND IF;\nWHILE i < 3 DO\nSET i = i + 1;\nEND WHILE;\nrepeat\nset i = i - 1;\nuntil i = 0\nend repeat;\nCASE a\nWHEN 1 THEN\nSET b = 2;\nWHEN 2 THEN\nSET b = 3;\nELSE\nSET b = 4;\nEND CASE;\nSET b = CASE WHEN a THEN 1 ELSE 2 END;\nSET b = CASE\nWHEN a THEN 1\nEND;\nlbl: LOOP\nLEAVE lbl;\nEND LOOP lbl;\nSET b = CASE a\nWHEN 1 THEN 2 END;\nEND//";
        SqlFormatter.Format(routine, MySqlDialects.Any, style).ShouldBe("""
            DELIMITER //
            CREATE DEFINER=`root`@`%` PROCEDURE p(
                IN  a INT,
                OUT b INT
            )
            BEGIN
                DECLARE i INT DEFAULT 0;
                DECLARE CONTINUE HANDLER FOR NOT FOUND BEGIN
                    SET b = 0;
                END;
                IF a > 0 THEN
                    SET b = 1;
                ELSEIF a < 0 THEN
                    SET b = -1;
                ELSE
                    SET b = 0;
                END IF;
                WHILE i < 3 DO
                    SET i = i + 1;
                END WHILE;
                REPEAT
                    SET i = i - 1;
                UNTIL i = 0
                END REPEAT;
                CASE a
                    WHEN 1 THEN
                        SET b = 2;
                    WHEN 2 THEN
                        SET b = 3;
                    ELSE
                        SET b = 4;
                END CASE;
                SET b = CASE WHEN a THEN 1 ELSE 2 END;
                SET b = CASE
                    WHEN a THEN 1
                END;
                lbl: LOOP
                    LEAVE lbl;
                END LOOP lbl;
                SET b = CASE a
                WHEN 1 THEN 2 END;
            END//

            """);
        SqlFormatter.Format("CREATE TRIGGER t BEFORE INSERT ON x FOR EACH ROW BEGIN\nSET NEW.a = 1;\nEND;", MySqlDialects.Any, style)
            .ShouldBe("CREATE TRIGGER t BEFORE INSERT ON x FOR EACH ROW\nBEGIN\n    SET NEW.a = 1;\nEND;\n");
        SqlFormatter.Format("BEGIN NOT ATOMIC\nSELECT 1;\nEND;", MySqlDialects.MariaDb(), style).ShouldBe("BEGIN NOT ATOMIC\n    SELECT 1;\nEND;\n");
        SqlFormatter.Format("CREATE EVENT e ON SCHEDULE EVERY 1 DAY DO DELETE FROM t;", MySqlDialects.Any, style).ShouldBe("CREATE EVENT e ON SCHEDULE EVERY 1 DAY DO DELETE FROM t;\n");
        SqlFormatter.Format("CREATE TABLE t (a INT);", MySqlDialects.Any, style).ShouldBe("CREATE TABLE t (a INT);\n");
    }
}

public class MySqlCompletionTests
{
    private static readonly DbObject Database = Build();

    private static DbObject Build()
    {
        var server = new DbObject(ObjectKind.Database, "server");
        var shop = server.Add(new DbObject(ObjectKind.Schema, "shop"));
        var orders = shop.Add(new DbObject(ObjectKind.Table, "orders"));
        orders.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) });
        orders.Add(new DbObject(ObjectKind.Column, "total") { Column = new ColumnDetails("decimal(10,2)", true, 2) });
        shop.Add(new DbObject(ObjectKind.Procedure, "tidy"));
        var hr = server.Add(new DbObject(ObjectKind.Schema, "hr"));
        hr.Add(new DbObject(ObjectKind.Table, "staff")).Add(new DbObject(ObjectKind.Column, "name"));
        hr.Add(new DbObject(ObjectKind.Procedure, "hire"));
        server.Add(new DbObject(ObjectKind.Schema, "mysql") { IsSystem = true });
        return server;
    }

    /// <summary>Completes at the "‸" marker.</summary>
    private static List<string> C(string textWithCaret, SqlDialect? dialect = null)
    {
        var caret = textWithCaret.IndexOf('‸', StringComparison.Ordinal);
        return [.. new CompletionEngine(dialect ?? MySqlDialects.MySql()).Complete(textWithCaret.Remove(caret, 1), caret, Database, "shop").Items.Select(i => i.Label)];
    }

    [Fact]
    [Feature("CODE-0003", "CODE-0155")]
    public void Completes_mysql_statements_functions_and_types_by_version()
    {
        C("‸").ShouldContain("REPLACE INTO");
        C("‸").ShouldContain("EXPLAIN ANALYZE");
        C("‸").ShouldNotContain("VACUUM");
        C("‸", MySqlDialects.MySql("5.7.44")).ShouldNotContain("WITH");
        C("‸", MySqlDialects.MariaDb()).ShouldContain("BEGIN NOT ATOMIC");
        C("‸", MySqlDialects.MariaDb()).ShouldNotContain("EXPLAIN ANALYZE");
        C("‸", MySqlDialects.Any).ShouldContain("BEGIN NOT ATOMIC", "without a server, both products' statements");
        C("SELECT json_‸").ShouldContain("json_table");
        C("SELECT json_‸", MySqlDialects.MySql("5.6.51")).ShouldNotContain("json_extract");
        C("SELECT json_‸", MySqlDialects.MariaDb()).ShouldContain("json_detailed");
        C("SELECT ‸", MySqlDialects.MariaDb()).ShouldContain("nextval");
        C("SELECT ‸", MySqlDialects.MariaDb()).ShouldNotContain("regexp_like");
        C("SELECT pass‸", MySqlDialects.MySql()).ShouldNotContain("password");
        C("SELECT pass‸", MySqlDialects.MySql("5.7.40")).ShouldContain("password");
        C("SELECT ‸ FROM orders").ShouldContain("REGEXP");
        C("SELECT ‸ FROM orders").ShouldNotContain("ILIKE");
        C("SELECT ‸ FROM orders", MySqlDialects.MySql("8.0.30")).ShouldNotContain("EXCEPT");
        C("CREATE TABLE t (id ‸").ShouldContain("INT");
        C("CREATE TABLE t (id INT, doc ‸").ShouldContain("JSON");
        C("CREATE TABLE t (id INT, doc ‸", MySqlDialects.MySql("5.6.51")).ShouldNotContain("JSON");
        C("CREATE TABLE t (id INT, ip ‸", MySqlDialects.MariaDb()).ShouldContain("INET6");
        C("CREATE TABLE t (id INT, ip ‸").ShouldNotContain("INET6");
        C("CREATE TABLE t (id INT, PRIMARY ‸").ShouldNotContain("INT");
        C("CREATE TABLE t (id INT, KEY ‸").ShouldNotContain("INT");
        C("CREATE TABLE t AS SELECT a, b ‸").ShouldNotContain("INT");
        C("ALTER TABLE t ADD c ‸").ShouldContain("VARCHAR");
        C("ALTER TABLE t ADD COLUMN c ‸").ShouldContain("VARCHAR");
        C("ALTER TABLE t MODIFY c ‸").ShouldContain("VARCHAR");
        C("ALTER TABLE t MODIFY COLUMN c ‸").ShouldContain("VARCHAR");
        C("ALTER TABLE t CHANGE a b ‸").ShouldContain("VARCHAR");
        C("ALTER TABLE t CHANGE COLUMN a b ‸").ShouldContain("VARCHAR");
        C("ALTER TABLE t ADD INDEX ‸").ShouldNotContain("VARCHAR");
        C("ALTER TABLE t RENAME x ‸").ShouldNotContain("VARCHAR");
        C("SELECT CAST(total AS ‸").ShouldContain("DECIMAL");
        C("SELECT x AS ‸").ShouldNotContain("DECIMAL");
        C("CREATE FUNCTION f() RETURNS ‸").ShouldContain("BIGINT");
        C("CREATE PROCEDURE p() BEGIN DECLARE i ‸").ShouldContain("INT");
        C("SELECT 1, ‸").ShouldNotContain("INT");
    }

    [Fact]
    [Feature("CODE-0003")]
    public void Completes_databases_tables_columns_routines_and_variables()
    {
        C("USE ‸").ShouldBe(["hr", "shop"]);
        C("SELECT * FROM hr.‸").ShouldContain("staff");
        C("SELECT * FROM ‸").ShouldContain("orders");
        C("SELECT t‸ FROM orders").ShouldContain("total");
        C("SELECT `orders`.‸ FROM `orders`").ShouldContain("total");
        C("CALL ‸").ShouldContain("tidy");
        C("CALL ‸").ShouldContain("hire");
        new CompletionEngine(MySqlDialects.MySql()).Complete("CALL ", 5, Database, "shop").Items.Single(i => i.Label == "hire").InsertText.ShouldBe("hr.hire(");
        C("SHOW ‸").ShouldContain("FULL PROCESSLIST");
        C("SHOW ‸").ShouldContain("REPLICA STATUS");
        C("SHOW ‸", MySqlDialects.MySql("5.7.44")).ShouldNotContain("REPLICA STATUS");
        C("SHOW ‸", MySqlDialects.MariaDb("10.4.30")).ShouldContain("SLAVE STATUS");
        C("SET ‸").ShouldContain("GLOBAL");
        C("SET ‸").ShouldContain("sql_mode");
        C("SET GLOBAL max_c‸").ShouldBe(["max_connections"]);
        C("SET x = 1, ‸").ShouldNotContain("GLOBAL");
        C("SELECT @@‸").ShouldContain("@@sql_mode");
        C("SELECT @@tx_‸").ShouldBe([]);
        C("SELECT @@tx_‸", MySqlDialects.MySql("5.7.44")).ShouldBe(["@@tx_isolation", "@@tx_read_only"]);
        C("SELECT @@session.sql_m‸").ShouldBe(["@@session.sql_mode"]);
        C("SELECT @@other.sql_m‸").ShouldBeEmpty("not a scope: component variables are typed in full");
        C("SELECT @@max_s‸", MySqlDialects.MariaDb()).ShouldBe(["@@max_statement_time"]);
        C("SET @total = 1, @tax := 2; SELECT @t‸").ShouldBe(["@tax", "@total"]);
        C("INSERT INTO orders (id) VALUES (1) ON DUPLICATE KEY UPDATE t‸").ShouldBe(["total"]);
        C("INSERT INTO orders (id) VALUES (1) ON DUPLICATE KEY UPDATE id = 1, t‸").ShouldBe(["total"]);
        C("INSERT orders (id) VALUES (1) ON DUPLICATE KEY UPDATE ‸").ShouldNotContain("total");
        C("INSERT INTO (id) VALUES (1) ON DUPLICATE KEY UPDATE ‸").ShouldNotContain("total");
        C("INSERT INTO orders (id) VALUES (1) ON DUPLICATE ‸").ShouldContain("abs", "not yet the UPDATE list");
        C("SELECT duplicate, ‸").ShouldNotContain("total");
    }

    [Fact]
    [Feature("CODE-0155")]
    public void Tells_versions_apart()
    {
        MySqlLanguage.Applies(MySqlDialects.Any).ShouldBeTrue();
        MySqlLanguage.Applies(Dialects.Pg).ShouldBeFalse();
        MySqlLanguage.StatementStarts(MySqlDialects.MySql("8.0.18")).ShouldContain("EXPLAIN ANALYZE");
        MySqlLanguage.StatementStarts(MySqlDialects.MySql("8.0.17")).ShouldNotContain("EXPLAIN ANALYZE");
        MySqlLanguage.Variables(MySqlDialects.MySql("8.4.0")).ShouldNotContain("default_authentication_plugin");
        MySqlLanguage.Variables(MySqlDialects.MySql("8.0.40")).ShouldContain("default_authentication_plugin");
        MySqlLanguage.Variables(MySqlDialects.MySql("5.6.5")).ShouldNotContain("default_authentication_plugin");
        MySqlLanguage.DataTypes(MySqlDialects.MariaDb("10.7.1")).ShouldContain("uuid");
        MySqlLanguage.DataTypes(MySqlDialects.MariaDb("10.6.1")).ShouldNotContain("uuid");
        MySqlLanguage.Functions(MySqlDialects.MySql("8.0")).ShouldContain("row_number");
        MySqlLanguage.Functions(MySqlDialects.MariaDb("10.1.48")).ShouldNotContain("row_number");
        Should.Throw<ArgumentNullException>(() => MySqlLanguage.Applies(null!));
        Should.Throw<ArgumentNullException>(() => MySqlLanguage.Available(null!, MySqlDialects.Any).ToList());
        Should.Throw<ArgumentNullException>(() => MySqlLanguage.Available([], null!).ToList());
        Should.Throw<ArgumentNullException>(() => MySqlLanguage.Functions(null!).ToList());
        Should.Throw<ArgumentNullException>(() => MySqlLanguage.DataTypes(null!).ToList());
    }
}

public class MySqlEditingTests
{
    [Fact]
    [Feature("CODE-0003")]
    public void Editor_services_work_on_mysql()
    {
        var dialect = MySqlDialects.MySql();
        Resolution.SchemaAt("USE `hr`;\nSELECT 1;\n", 18, dialect).ShouldBe("hr");
        Resolution.SchemaAt("USE", 3, dialect).ShouldBeNull();
        Breadcrumbs.At("REPLACE INTO t SELECT a FROM b WHERE x", 38, dialect).Select(c => c.Label).ShouldBe(["REPLACE", "WHERE"]);
        SqlEditing.StripComments("/*!40101 SET x = 1 */ # note\nSELECT 1 -- c", dialect).ShouldBe("/*!40101 SET x = 1 */\nSELECT 1");
        SqlEditing.MatchingBracket("SELECT IF(a, `(`, ')')", 9, dialect).ShouldBe((9, 21));
        SqlEditing.Recase("select `select` from t", dialect, WordCase.Upper).ShouldBe("SELECT `select` FROM t");
        SqlEditing.ToInList("a\\b\n2", dialect).ShouldBe("('a\\\\b', 2)");
        SqlEditing.DmlPreview("DELETE FROM `orders` WHERE id = 1", dialect).ShouldNotBeNull();
        Todos.Find("# TODO tidy\nSELECT 1", dialect, ["TODO"]).Single().Text.ShouldBe("TODO tidy");
        SpellChecker.English.Check("SELECT 1 # recieve", dialect, new HashSet<string>()).ShouldNotBeEmpty();
    }
}
