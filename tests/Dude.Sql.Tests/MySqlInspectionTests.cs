using Dude.Sql.Analysis;

namespace Dude.Sql.Tests;

public class MySqlInspectionTests
{
    private static List<(string Id, string Subject, string? Fix)> Inspect(string script, Sdk.Dialects.SqlDialect? dialect = null) =>
        [.. SqlInspections.Inspect(script, dialect ?? MySqlDialects.MySql(), null).Select(f => (f.Id, f.Subject, f.Fix))];

    [Fact]
    [Feature("CODE-0121")]
    public void Load_paths_with_backslashes_or_relative_without_local_are_flagged()
    {
        Inspect(@"LOAD DATA INFILE 'C:\temp\orders.csv' INTO TABLE orders").ShouldBe([(SqlInspections.LoadBackslash, @"'C:\temp\orders.csv'", "'C:/temp/orders.csv'")]);
        Inspect(@"LOAD DATA LOCAL INFILE 'C:\\temp\\a.csv' INTO TABLE t").ShouldBeEmpty("doubled backslashes are fine");
        Inspect(@"LOAD DATA LOCAL INFILE N'x\y.csv' INTO TABLE t").ShouldBe([(SqlInspections.LoadBackslash, @"N'x\y.csv'", "N'x/y.csv'")]);
        Inspect("LOAD DATA INFILE 'orders.csv' INTO TABLE orders").ShouldBe([(SqlInspections.LoadRelative, "'orders.csv'", null)]);
        Inspect("LOAD XML LOW_PRIORITY LOCAL INFILE \"rows.xml\" INTO TABLE t").ShouldBeEmpty();
        Inspect("LOAD DATA INFILE '/var/lib/mysql-files/a.csv' INTO TABLE t").ShouldBeEmpty();
        Inspect(@"LOAD DATA INFILE '\\\\server\\share\\a.csv' INTO TABLE t").ShouldBeEmpty();
        Inspect("LOAD DATA INFILE 'D:/a.csv' INTO TABLE t").ShouldBeEmpty();
        Inspect("LOAD DATA INFILE 'a' INTO TABLE t").ShouldBe([(SqlInspections.LoadRelative, "'a'", null)], "too short for a drive");
        Inspect("LOAD DATA INFILE '1:/a.csv' INTO TABLE t").ShouldBe([(SqlInspections.LoadRelative, "'1:/a.csv'", null)], "no drive letter");
        Inspect(@"LOAD DATA INFILE 'C:\a.csv' INTO TABLE t", MySqlDialects.MySql(sqlMode: "NO_BACKSLASH_ESCAPES")).ShouldBeEmpty();
        Inspect("LOAD DATA INFILE @path INTO TABLE t").ShouldBeEmpty();
        Inspect("LOAD INDEX INTO CACHE t1, t2").ShouldBeEmpty();
        Inspect("LOAD DATA").ShouldBeEmpty();
        Inspect("LOAD DATA LOCAL INFILE").ShouldBeEmpty();

        // Where the fix goes: the literal in the script.
        const string script = "SELECT 1;\nLOAD DATA INFILE 'a\\b.csv' INTO TABLE t;";
        var found = SqlInspections.Inspect(script, MySqlDialects.MySql(), null);
        script.Substring(found[0].Start, found[0].Length).ShouldBe("'a\\b.csv'");
    }

    [Fact]
    [Feature("CODE-0121")]
    public void Syntax_of_mysql_8_is_flagged_on_older_mysql_servers_only()
    {
        const string script = """
            WITH t AS (SELECT 1 AS a) SELECT a, ROW_NUMBER() OVER (ORDER BY a), SUM(a) OVER w FROM t WINDOW w AS ();
            SELECT * FROM a JOIN LATERAL (SELECT 1) x;
            SELECT 1 INTERSECT SELECT 1 EXCEPT SELECT 2;
            SELECT * FROM t FOR UPDATE SKIP LOCKED;
            SELECT * FROM t FOR UPDATE NOWAIT;
            SELECT * FROM JSON_TABLE('[]', '$[*]' COLUMNS (a INT PATH '$')) j;
            CREATE ROLE reader;
            DROP ROLE reader;
            SET PERSIST max_connections = 10;
            SET PERSIST_ONLY back_log = 10;
            SELECT over, skip, role FROM persist;
            SET @role = 1;
            """;
        var old = MySqlDialects.MySql("5.7.44");
        Inspect(script, old).Where(f => f.Id == SqlInspections.MySql8Syntax).Select(f => f.Subject).ShouldBe(
            ["WITH", "OVER", "OVER", "LATERAL", "INTERSECT", "EXCEPT", "SKIP LOCKED", "NOWAIT", "JSON_TABLE", "CREATE ROLE", "DROP ROLE", "SET PERSIST", "SET PERSIST_ONLY"]);
        Inspect(script).ShouldNotContain(f => f.Id == SqlInspections.MySql8Syntax);
        Inspect(script, MySqlDialects.MariaDb("10.1.48")).ShouldNotContain(f => f.Id == SqlInspections.MySql8Syntax);
        Inspect(script, MySqlDialects.Any).ShouldNotContain(f => f.Id == SqlInspections.MySql8Syntax, "no server: no version to check");
    }

    [Fact]
    [Feature("CODE-0121")]
    public void A_space_before_a_function_parenthesis_is_flagged_unless_sql_mode_ignores_it()
    {
        const string script = "SELECT COUNT (*), max(a), sum\t(b), t.count (1), my_func (2), now() FROM t;\nINSERT INTO sum (a) VALUES (1);\nCREATE TABLE count (a int);\nSELECT trim /* c */ (a)";
        var found = SqlInspections.Inspect(script, MySqlDialects.MySql(), null);
        found.Select(f => (f.Id, f.Subject, f.Fix)).ShouldBe([(SqlInspections.FunctionSpace, "COUNT", string.Empty), (SqlInspections.FunctionSpace, "sum", string.Empty)]);
        script.Substring(found[1].Start, found[1].Length).ShouldBe("\t");
        Inspect("SELECT COUNT (*) FROM t", MySqlDialects.MySql(sqlMode: "IGNORE_SPACE")).ShouldBeEmpty();
        Inspect("SELECT COUNT (*) FROM t", MySqlDialects.MySql(sqlMode: "ANSI")).ShouldBeEmpty();
        Inspect("COUNT (*)").ShouldHaveSingleItem();
        SqlInspections.Inspect("SELECT COUNT (*) FROM t", Dialects.Pg, null).ShouldBeEmpty("PostgreSQL allows the space");
    }
}
